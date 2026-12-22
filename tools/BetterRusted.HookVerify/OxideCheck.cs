using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BetterRusted.Hooks;

namespace BetterRusted.HookVerify;

/// <summary>
/// Offline Oxide compatibility check: compiles every plugin in a folder with the real BetterRusted compiler against the game
/// assemblies plus BetterRusted's Oxide layer (exactly what the server does), and lists hook methods the plugin declares that
/// BetterRusted does not raise. Loading and running needs the game; that part is checked on the server.
/// </summary>
internal static class OxideCheck
{
    /// <summary>Hooks raised outside the manifests: derived hooks, Oxide compat hooks and plugin lifecycle.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "Init", "Loaded", "Unload", "OnServerInitialized", "OnServerShutdown", "OnPlayerConnected", "OnPlayerDisconnected", "OnPlayerChat",
        "OnServerCommand", "CanClientLogin", "CanUserLogin", "OnUserApproved", "OnLootEntity", "CanBuild", "OnEntityBuilt",
        "OnDispenserGather", "OnDispenserBonus", "OnFrame", "OnUserConnected", "OnUserDisconnected", "OnUserChat", "OnUserRespawned",
        "OnUserSleepEnded", "OnUserSleep", "OnPluginLoaded", "OnPluginUnloaded", "LoadDefaultConfig", "LoadConfig", "SaveConfig", "LoadDefaultMessages"
    };

    private static readonly Regex HookDecl = new(
        @"^[ \t]*(?:(?:private|public|protected|internal|static|override|virtual|async)\s+)*(?:void|object|bool|string|int|float|[A-Z][\w.]*(?:<[^>]*>)?(?:\[\])?\??)\s+((?:On|Can|I?On)[A-Z]\w*)\s*\(",
        RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex CalledHook = new(@"(?:CallHook|\.Call(?:<[^>]+>)?)\s*\(\s*(?:nameof\((\w+)\)|""(\w+)"")", RegexOptions.Compiled);

    public static int Run(string managedDir, string binDir, string compilerExe, string pluginDir, string manifestDir, string? reportPath)
    {
        var known = new HashSet<string>(Known, StringComparer.Ordinal) { "OnLoad", "OnUnload", "OnServerReady" };
        known.UnionWith(BRHooks.All.Keys);
        foreach (var f in Directory.GetFiles(manifestDir, "*.json"))
        {
            foreach (var h in HookManifest.Parse(File.ReadAllText(f)).Hooks)
            {
                known.Add(h.Hook);
            }
        }
        var references = Directory.GetFiles(managedDir, "*.dll").Where(IsManaged)
            .Where(p => !Path.GetFileName(p).StartsWith("BetterRusted.", StringComparison.OrdinalIgnoreCase))
            .Concat(new[] { "BetterRusted.Core.dll", "BetterRusted.CSharp.dll", "BetterRusted.OxideCompat.dll" }.Select(n => Path.Combine(binDir, n)))
            .ToList();
        // Like the server: compile against public copies of the game assemblies and allow the access at run time.
        var publicDir = Path.Combine(Path.GetTempPath(), "betterrusted-publicized");
        Directory.CreateDirectory(publicDir);
        var publicized = new List<string>();
        for (var i = 0; i < references.Count; i++)
        {
            var name = Path.GetFileName(references[i]);
            if (!PublicCopy.Applies(name))
            {
                continue;
            }
            var target = Path.Combine(publicDir, name);
            var stamp = new FileInfo(references[i]).Length + "|" + File.GetLastWriteTimeUtc(references[i]).Ticks;
            if (!File.Exists(target) || !File.Exists(target + ".stamp") || File.ReadAllText(target + ".stamp") != stamp)
            {
                PublicCopy.Write(references[i], target);
                File.WriteAllText(target + ".stamp", stamp);
            }
            references[i] = target;
            publicized.Add(name);
        }
        var accessSource = string.Join("\n", publicized.Select(n => "[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo(\"" + Path.GetFileNameWithoutExtension(n) + "\")]")) +
                           "\nnamespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }\nnamespace System.Runtime.CompilerServices { [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)] internal sealed class IgnoresAccessChecksToAttribute : System.Attribute { public IgnoresAccessChecksToAttribute(string assemblyName) { AssemblyName = assemblyName; } public string AssemblyName { get; } } }";
        var missingRef = references.Where(r => !File.Exists(r)).ToList();
        if (missingRef.Count > 0)
        {
            Console.Error.WriteLine("Missing: " + string.Join(", ", missingRef));
            return 2;
        }

        var plugins = Directory.GetFiles(pluginDir, "*.cs").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var sources = plugins.ToDictionary(p => p, File.ReadAllText);
        // "// Requires: X": compile X first and reference it, like the server does.
        var requires = new Regex(@"^\s*//\s*Requires:\s*([A-Za-z0-9_]+)", RegexOptions.Multiline);
        var byName = plugins.ToDictionary(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase);
        var deps = plugins.ToDictionary(p => p, p => requires.Matches(sources[p]).Select(m => m.Groups[1].Value).Where(byName.ContainsKey).ToList());
        var ordered = new List<string>();
        void Visit(string p, HashSet<string> seen)
        {
            if (ordered.Contains(p) || !seen.Add(p))
            {
                return;
            }
            foreach (var d in deps[p])
            {
                Visit(byName[d], seen);
            }
            ordered.Add(p);
        }
        foreach (var p in plugins)
        {
            Visit(p, new HashSet<string>());
        }
        plugins = ordered;
        // Custom hooks that the corpus itself calls (inter-plugin hooks) are not missing.
        foreach (var src in sources.Values)
        {
            foreach (Match m in CalledHook.Matches(src))
            {
                known.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            }
        }

        var psi = new ProcessStartInfo(compilerExe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi)!;
        var stderr = proc.StandardError.ReadToEndAsync();
        var stdin = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false));
        var lines = new List<string>();
        var reader = Task.Run(() =>
        {
            string? l;
            while ((l = proc.StandardOutput.ReadLine()) != null)
            {
                lines.Add(l);
            }
        });
        foreach (var p in plugins)
        {
            var req = new JsonObject
            {
                ["assemblyName"] = "OxideCheck." + Path.GetFileNameWithoutExtension(p),
                ["sourcePath"] = p,
                ["source"] = sources[p],
                ["references"] = new JsonArray(references.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                ["languageVersion"] = "latest",
                ["defines"] = new JsonArray("RUST", "OXIDE", "BETTERRUSTED"),
                ["nullable"] = false,
                ["extraSources"] = new JsonArray(accessSource),
                ["batchReferences"] = new JsonArray(deps[p].Select(d => (JsonNode)JsonValue.Create("OxideCheck." + d)!).ToArray())
            };
            stdin.WriteLine(req.ToJsonString());
        }
        stdin.Close();
        if (!reader.Wait(TimeSpan.FromMinutes(10)))
        {
            try { proc.Kill(); } catch (InvalidOperationException) { }
            Console.Error.WriteLine("Compiler timed out after 10 minutes");
            return 2;
        }
        var err = stderr.Result;
        if (err.Length > 0)
        {
            Console.Error.WriteLine("compiler stderr: " + (err.Length > 2000 ? err.Substring(0, 2000) : err));
        }

        var rows = new List<(string name, bool ok, List<string> unresolved, List<string> errors)>();
        foreach (var p in plugins)
        {
            var index = plugins.IndexOf(p);
            var line = index < lines.Count ? lines[index] : "{\"success\":false,\"diagnostics\":[\"no response\"]}";
            var resp = JsonNode.Parse(line)!.AsObject();
            var ok = resp["success"]?.GetValue<bool>() ?? false;
            var errors = (resp["diagnostics"]?.AsArray() ?? new JsonArray()).Select(d => d!.GetValue<string>())
                .Where(d => d.Contains(" error ")).ToList();
            var declared = HookDecl.Matches(sources[p]).Select(m => m.Groups[1].Value).Distinct().ToList();
            var unresolved = declared.Where(h => !known.Contains(h)).ToList();
            rows.Add((Path.GetFileNameWithoutExtension(p), ok, unresolved, errors));
        }
        proc.WaitForExit(10000);

        var sb = new StringBuilder();
        sb.AppendLine("| Plugin | Compiles | Hooks BetterRusted does not raise | First errors |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var r in rows)
        {
            sb.AppendLine("| " + r.name + " | " + (r.ok ? "yes" : "no") + " | " + (r.unresolved.Count == 0 ? "-" : string.Join(", ", r.unresolved)) + " | " +
                          (r.errors.Count == 0 ? "-" : string.Join("<br>", r.errors.Take(3).Select(e => e.Replace("|", "\\|")))) + " |");
        }
        // Which missing API blocks how many plugins: the symbol quoted in "type or namespace not found" / "no definition for" errors.
        var missing = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var symbol = new Regex(@"error (CS0246|CS0234|CS1061|CS0117|CS0103|CS0115|CS1501|CS0029|CS1503|CS7036): .*?'([^']+)'(?: does not contain a definition for '([^']+)')?");
        foreach (var r in rows)
        {
            foreach (var e in r.errors)
            {
                var m = symbol.Match(e);
                if (!m.Success)
                {
                    continue;
                }
                var key = m.Groups[1].Value + " " + (m.Groups[3].Success ? m.Groups[2].Value + "." + m.Groups[3].Value : m.Groups[2].Value);
                if (!missing.TryGetValue(key, out var set))
                {
                    missing[key] = set = new HashSet<string>(StringComparer.Ordinal);
                }
                set.Add(r.name);
            }
        }
        sb.AppendLine();
        sb.AppendLine("| Missing API (error, symbol) | Plugins |");
        sb.AppendLine("|---|---|");
        foreach (var kv in missing.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.Ordinal))
        {
            sb.AppendLine("| " + kv.Key.Replace("|", "\\|") + " | " + kv.Value.Count + ": " + string.Join(", ", kv.Value.OrderBy(x => x)) + " |");
        }
        var summary = rows.Count(r => r.ok) + "/" + rows.Count + " compile; " + rows.Count(r => r.ok && r.unresolved.Count == 0) + " compile with every declared hook available";
        sb.AppendLine();
        sb.AppendLine(summary);
        Console.Write(sb.ToString());
        if (reportPath != null)
        {
            File.WriteAllText(reportPath, sb.ToString());
        }
        return rows.All(r => r.ok) ? 0 : 1;
    }

    private static bool IsManaged(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            return pe.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}

/// <summary>Same rules as BetterRusted.OxideCompat's Publicizer (kept in sync by hand; both are small).</summary>
internal static class PublicCopy
{
    public static bool Applies(string fileName) =>
        fileName.Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Assembly-CSharp-firstpass.dll", StringComparison.OrdinalIgnoreCase);

    public static void Write(string source, string target)
    {
        var resolver = new Mono.Cecil.DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(source)!);
        using var asm = Mono.Cecil.AssemblyDefinition.ReadAssembly(source, new Mono.Cecil.ReaderParameters { AssemblyResolver = resolver, ReadingMode = Mono.Cecil.ReadingMode.Immediate });
        foreach (var type in asm.MainModule.Types.SelectMany(All))
        {
            type.Attributes = (type.Attributes & ~Mono.Cecil.TypeAttributes.VisibilityMask) | (type.IsNested ? Mono.Cecil.TypeAttributes.NestedPublic : Mono.Cecil.TypeAttributes.Public);
            var events = new HashSet<string>(type.Events.Select(e => e.Name), StringComparer.Ordinal);
            foreach (var f in type.Fields.Where(f => !events.Contains(f.Name)))
            {
                f.Attributes = (f.Attributes & ~Mono.Cecil.FieldAttributes.FieldAccessMask) | Mono.Cecil.FieldAttributes.Public;
            }
            foreach (var m in type.Methods.Where(m => !m.Name.Contains('.') || m.IsConstructor))
            {
                m.Attributes = (m.Attributes & ~Mono.Cecil.MethodAttributes.MemberAccessMask) | Mono.Cecil.MethodAttributes.Public;
            }
        }
        asm.Write(target);
    }

    private static IEnumerable<Mono.Cecil.TypeDefinition> All(Mono.Cecil.TypeDefinition t) => new[] { t }.Concat(t.NestedTypes.SelectMany(All));
}
