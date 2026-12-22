using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>A plugin offered by a registry index.</summary>
    public sealed class RegistryPlugin
    {
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<RegistryFile> Files { get; } = new List<RegistryFile>();
    }

    /// <summary>One file of a registry plugin.</summary>
    public sealed class RegistryFile
    {
        public string Url { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
    }

    /// <summary>
    /// Plugin registry client. The index (HTTPS, JSON) lists plugins with their files; every file carries a SHA-256 that is checked
    /// before anything is written to a plugin folder. Files are staged, verified, the previous files are moved to
    /// betterrusted/backups/plugins, and the new ones are moved into place; the runtimes' file watchers then hot-load them.
    /// Index format: {"plugins":[{"name","kind":"native|csharp|oxide","version","author","description",
    /// "files":[{"url":"https://...","sha256":"hex","target":"Name.dll"}]}]}.
    /// </summary>
    public static class PluginRegistry
    {
        private const long MaxFileBytes = 64L * 1024 * 1024;
        private static readonly Regex PluginName = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled);
        private static readonly Regex TargetName = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}(\\.manifest\\.json|\\.schema\\.json|\\.dll|\\.so|\\.cs)$", RegexOptions.Compiled);
        private static readonly Regex Hex64 = new Regex("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>Parses and validates an index. Invalid entries are reported and skipped.</summary>
        public static List<RegistryPlugin> ParseIndex(string json, List<string> problems)
        {
            var list = new List<RegistryPlugin>();
            var root = BRJson.ParseObject(json);
            foreach (var item in root.GetArray("plugins") ?? new List<object?>())
            {
                if (!(item is JsonObject o))
                {
                    problems.Add("entry is not an object");
                    continue;
                }
                var p = new RegistryPlugin
                {
                    Name = o.GetString("name") ?? string.Empty,
                    Kind = o.GetString("kind") ?? string.Empty,
                    Version = o.GetString("version") ?? "0.0.0",
                    Author = o.GetString("author") ?? string.Empty,
                    Description = o.GetString("description") ?? string.Empty
                };
                var reason = !PluginName.IsMatch(p.Name) ? "invalid name '" + p.Name + "'"
                    : p.Kind != "native" && p.Kind != "csharp" && p.Kind != "oxide" ? p.Name + ": kind must be native, csharp or oxide"
                    : null;
                foreach (var f in o.GetArray("files") ?? new List<object?>())
                {
                    if (reason != null)
                    {
                        break;
                    }
                    if (!(f is JsonObject fo))
                    {
                        reason = p.Name + ": file entry is not an object";
                        break;
                    }
                    var file = new RegistryFile { Url = fo.GetString("url") ?? string.Empty, Sha256 = (fo.GetString("sha256") ?? string.Empty).ToLowerInvariant(), Target = fo.GetString("target") ?? string.Empty };
                    reason = ValidateFile(p, file);
                    p.Files.Add(file);
                }
                if (reason == null && p.Files.Count == 0)
                {
                    reason = p.Name + ": no files";
                }
                if (reason == null && !p.Files.Any(f => IsMainFile(p.Kind, f.Target)))
                {
                    reason = p.Name + ": no plugin file for kind " + p.Kind;
                }
                if (reason != null)
                {
                    problems.Add(reason);
                    continue;
                }
                list.Add(p);
            }
            return list;
        }

        private static string? ValidateFile(RegistryPlugin p, RegistryFile f)
        {
            if (!Uri.TryCreate(f.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                return p.Name + ": file URLs must be https";
            }
            if (!Hex64.IsMatch(f.Sha256))
            {
                return p.Name + ": sha256 must be 64 hex characters";
            }
            if (!TargetName.IsMatch(f.Target) || !f.Target.StartsWith(p.Name + ".", StringComparison.Ordinal))
            {
                return p.Name + ": target '" + f.Target + "' must be " + p.Name + " plus .dll, .so, .cs, .manifest.json or .schema.json";
            }
            var ext = Path.GetExtension(f.Target);
            var allowed = p.Kind == "native" ? new[] { ".dll", ".so", ".json" } : p.Kind == "csharp" ? new[] { ".cs", ".dll", ".json" } : new[] { ".cs", ".json" };
            return allowed.Contains(ext) ? null : p.Name + ": " + ext + " files are not allowed for kind " + p.Kind;
        }

        private static bool IsMainFile(string kind, string target)
        {
            var ext = Path.GetExtension(target);
            return kind == "native" ? ext == ".dll" || ext == ".so" : ext == ".cs" || (kind == "csharp" && ext == ".dll");
        }

        /// <summary>Folder a plugin kind is installed into.</summary>
        public static string FolderFor(string kind) => kind switch
        {
            "native" => BRServices.Paths.Native,
            "oxide" => Path.Combine(BRServices.Paths.Root, "oxide", "plugins"),
            _ => BRServices.Paths.Plugins
        };

        /// <summary>True when the bytes match the expected lowercase hex SHA-256.</summary>
        public static bool HashMatches(byte[] data, string sha256Hex)
        {
            using var sha = SHA256.Create();
            var actual = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", string.Empty).ToLowerInvariant();
            return string.Equals(actual, sha256Hex, StringComparison.Ordinal);
        }

        /// <summary>Downloads, verifies and installs a plugin. Throws <see cref="ApiException"/> on any failure; nothing is replaced then.</summary>
        public static async Task<List<string>> InstallAsync(RegistryPlugin p, CancellationToken token)
        {
            var staged = new List<(RegistryFile file, byte[] data)>();
            foreach (var f in p.Files)
            {
                using var resp = await Http.GetAsync(f.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new ApiException(502, "download_failed", f.Target + ": HTTP " + (int)resp.StatusCode);
                }
                if (resp.Content.Headers.ContentLength > MaxFileBytes)
                {
                    throw new ApiException(502, "download_failed", f.Target + " is larger than 64 MiB");
                }
                using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int n;
                while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > MaxFileBytes)
                    {
                        throw new ApiException(502, "download_failed", f.Target + " is larger than 64 MiB");
                    }
                }
                var data = ms.ToArray();
                if (!HashMatches(data, f.Sha256))
                {
                    throw new ApiException(502, "hash_mismatch", f.Target + ": SHA-256 does not match the registry index; nothing was installed");
                }
                staged.Add((f, data));
            }

            var folder = FolderFor(p.Kind);
            Directory.CreateDirectory(folder);
            var backup = Path.Combine(BRServices.Paths.Root, "backups", "plugins", p.Name + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
            var written = new List<string>();
            // Supporting files first, the plugin file last, so the hot reload sees a complete set.
            foreach (var (f, data) in staged.OrderBy(s => IsMainFile(p.Kind, s.file.Target) ? 1 : 0))
            {
                var target = Path.Combine(folder, f.Target);
                var tmp = target + ".download";
                File.WriteAllBytes(tmp, data);
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(backup);
                    File.Copy(target, Path.Combine(backup, f.Target), true);
                    File.Delete(target);
                }
                File.Move(tmp, target);
                written.Add(target);
            }
            BRLog.Info("Registry", "Installed " + p.Name + " " + p.Version + " (" + p.Kind + "): " + string.Join(", ", written.Select(Path.GetFileName)) +
                                   (Directory.Exists(backup) ? "; previous files in " + backup : string.Empty));
            return written;
        }

        /// <summary>Fetches an index over HTTPS.</summary>
        public static async Task<string> FetchIndexAsync(string url, CancellationToken token)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                throw ApiException.BadRequest("The registry URL must be https");
            }
            using var resp = await Http.GetAsync(uri, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                throw new ApiException(502, "registry_unavailable", "Registry returned HTTP " + (int)resp.StatusCode);
            }
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (text.Length > 4 * 1024 * 1024)
            {
                throw new ApiException(502, "registry_unavailable", "Registry index is larger than 4 MiB");
            }
            return text;
        }
    }

    /// <summary>Registry endpoints: list (with installed versions), set URL, install/update.</summary>
    internal static class RegistryEndpoints
    {
        private static string ConfigPath => Path.Combine(BRServices.Paths.ConfigDir, "registry.json");

        private static string? Url()
        {
            if (!File.Exists(ConfigPath))
            {
                return null;
            }
            var url = BRJson.ParseObject(File.ReadAllText(ConfigPath)).GetString("url");
            return string.IsNullOrWhiteSpace(url) ? null : url;
        }

        public static void Map(ApiRouter router)
        {
            router.Get("/api/registry", BRAdminRole.Admin, async ctx =>
            {
                var url = Url();
                if (url == null)
                {
                    return new JsonObject { ["url"] = null, ["plugins"] = new List<object?>() };
                }
                var problems = new List<string>();
                var plugins = PluginRegistry.ParseIndex(await PluginRegistry.FetchIndexAsync(url, CancellationToken.None).ConfigureAwait(false), problems);
                var installed = await AdminServices.Main(() => BRServices.Plugins.All()).ConfigureAwait(false);
                return new JsonObject
                {
                    ["url"] = url,
                    ["problems"] = problems.Select(x => (object?)x).ToList(),
                    ["plugins"] = plugins.Select(p =>
                    {
                        var have = installed.FirstOrDefault(i => string.Equals(i.Name, p.Name, StringComparison.OrdinalIgnoreCase));
                        return (object?)new JsonObject
                        {
                            ["name"] = p.Name,
                            ["kind"] = p.Kind,
                            ["version"] = p.Version,
                            ["author"] = p.Author,
                            ["description"] = p.Description,
                            ["installedVersion"] = have?.Version,
                            ["updateAvailable"] = have != null && !string.Equals(have.Version, p.Version, StringComparison.Ordinal)
                        };
                    }).ToList()
                };
            });

            router.Mutate("PUT", "/api/registry", BRAdminRole.Owner, "registry.url", ctx =>
            {
                var url = ctx.OptionalString("url", 500, string.Empty).Trim();
                if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw ApiException.BadRequest("The registry URL must be https");
                }
                Directory.CreateDirectory(BRServices.Paths.ConfigDir);
                File.WriteAllText(ConfigPath, BRJson.Serialize(new JsonObject { ["url"] = url }, true), new UTF8Encoding(false));
                ctx.AuditPayload = new JsonObject { ["url"] = url };
                return Task.FromResult<object?>(null);
            });

            router.Mutate("POST", "/api/registry/install", BRAdminRole.Owner, "registry.install", async ctx =>
            {
                var name = ctx.RequiredString("name", 64);
                var url = Url() ?? throw ApiException.BadRequest("No registry URL is configured");
                var problems = new List<string>();
                var plugin = PluginRegistry.ParseIndex(await PluginRegistry.FetchIndexAsync(url, CancellationToken.None).ConfigureAwait(false), problems)
                    .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? throw ApiException.NotFound("The registry has no plugin " + name);
                var files = await PluginRegistry.InstallAsync(plugin, CancellationToken.None).ConfigureAwait(false);
                ctx.AuditTarget = plugin.Name;
                ctx.AuditPayload = new JsonObject { ["version"] = plugin.Version, ["kind"] = plugin.Kind, ["files"] = files.Select(f => (object?)Path.GetFileName(f)).ToList() };
                return new JsonObject { ["installed"] = plugin.Name, ["version"] = plugin.Version };
            });
        }
    }
}
