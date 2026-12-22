using System;
using BetterRusted.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Json;

namespace BetterRusted.CSharp
{
    /// <summary>One plugin to compile.</summary>
    internal sealed class CompileRequest
    {
        public CompileRequest(string plugin, string assemblyName, string sourcePath, string sourceText)
        {
            Plugin = plugin;
            AssemblyName = assemblyName;
            SourcePath = sourcePath;
            SourceText = sourceText;
        }

        public string Plugin { get; }

        public string AssemblyName { get; }

        public string SourcePath { get; }

        public string SourceText { get; }

        /// <summary>Assembly names compiled earlier in the same batch that this one references.</summary>
        public List<string> BatchReferences { get; } = new List<string>();

        /// <summary>Raw images of already-loaded plugin assemblies this one references.</summary>
        public List<byte[]> ImageReferences { get; } = new List<byte[]>();

        /// <summary>C# language version (default 9).</summary>
        public string LanguageVersion { get; set; } = "9";

        /// <summary>Preprocessor symbols, e.g. RUST and OXIDE for Oxide plugins.</summary>
        public List<string> Defines { get; } = new List<string>();

        /// <summary>Nullable reference type analysis (Oxide plugins are written without it).</summary>
        public bool Nullable { get; set; } = true;

        /// <summary>Additional generated source files compiled with the plugin.</summary>
        public List<string> ExtraSources { get; } = new List<string>();
    }

    /// <summary>Compiler output for one plugin.</summary>
    internal sealed class CompileResult
    {
        public CompileResult(string plugin, bool success, byte[]? assembly, byte[]? symbols, List<string> diagnostics)
        {
            Plugin = plugin;
            Success = success;
            Assembly = assembly;
            Symbols = symbols;
            Diagnostics = diagnostics;
        }

        public string Plugin { get; }

        public bool Success { get; }

        public byte[]? Assembly { get; }

        public byte[]? Symbols { get; }

        public List<string> Diagnostics { get; }
    }

    /// <summary>
    /// Talks to the out-of-process Roslyn compiler (BetterRusted.Compiler). One process per batch; requests and responses are
    /// single-line JSON on stdin and stdout. Runs entirely off the main thread.
    /// </summary>
    internal sealed class CompilerClient
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
        private readonly string _compilerPath;

        public CompilerClient(string compilerPath)
        {
            _compilerPath = compilerPath;
        }

        /// <summary>Locates the compiler for the current OS under betterrusted/lib/compiler.</summary>
        public static string DefaultPath(string libDir)
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            return Path.Combine(libDir, "compiler", windows ? "win-x64" : "linux-x64", windows ? "BetterRusted.Compiler.exe" : "BetterRusted.Compiler");
        }

        public bool IsAvailable => File.Exists(_compilerPath);

        public async Task<List<CompileResult>> CompileAsync(IReadOnlyList<CompileRequest> requests, IReadOnlyList<string> referencePaths)
        {
            var results = new List<CompileResult>();
            if (requests.Count == 0)
            {
                return results;
            }
            if (!IsAvailable)
            {
                foreach (var r in requests)
                {
                    results.Add(new CompileResult(r.Plugin, false, null, null, new List<string> { "Compiler not found at " + _compilerPath }));
                }
                return results;
            }

            var psi = new ProcessStartInfo(_compilerPath)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(_compilerPath)!
            };
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start compiler");
            var stderrTask = process.StandardError.ReadToEndAsync();
            // Read responses while writing requests: a response (a whole assembly) can fill the stdout pipe, and a compiler
            // blocked on stdout stops reading stdin, which would deadlock a batch of several plugins.
            var readAll = ReadResponsesAsync(process.StandardOutput, requests.Count);
            var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = false };
            foreach (var r in requests)
            {
                await writer.WriteLineAsync(BRJson.Serialize(ToJson(r, referencePaths))).ConfigureAwait(false);
            }
            await writer.FlushAsync().ConfigureAwait(false);
            writer.Close();

            var finished = await Task.WhenAny(readAll, Task.Delay(Timeout)).ConfigureAwait(false);
            if (finished != readAll)
            {
                readAll.Observe();
                TryKill(process);
                foreach (var r in requests)
                {
                    results.Add(new CompileResult(r.Plugin, false, null, null, new List<string> { "Compiler timed out" }));
                }
                return results;
            }
            var lines = await readAll.ConfigureAwait(false);
            if (!process.WaitForExit(5000))
            {
                TryKill(process);
            }
            var stderr = await stderrTask.ConfigureAwait(false);
            for (var i = 0; i < requests.Count; i++)
            {
                if (i >= lines.Count)
                {
                    var why = string.IsNullOrWhiteSpace(stderr) ? "Compiler exited without a response" : "Compiler failed: " + Truncate(stderr, 2000);
                    results.Add(new CompileResult(requests[i].Plugin, false, null, null, new List<string> { why }));
                    continue;
                }
                results.Add(FromJson(requests[i].Plugin, lines[i]));
            }
            return results;
        }

        internal static JsonObject ToJson(CompileRequest r, IReadOnlyList<string> referencePaths)
        {
            var images = new List<object?>();
            foreach (var img in r.ImageReferences)
            {
                images.Add(Convert.ToBase64String(img));
            }
            var batch = new List<object?>();
            foreach (var b in r.BatchReferences)
            {
                batch.Add(b);
            }
            var refs = new List<object?>();
            foreach (var p in referencePaths)
            {
                refs.Add(p);
            }
            return new JsonObject
            {
                ["assemblyName"] = r.AssemblyName,
                ["sourcePath"] = r.SourcePath,
                ["source"] = r.SourceText,
                ["references"] = refs,
                ["imageReferences"] = images,
                ["batchReferences"] = batch,
                ["languageVersion"] = r.LanguageVersion,
                ["defines"] = r.Defines.ConvertAll(d => (object?)d),
                ["nullable"] = r.Nullable,
                ["extraSources"] = r.ExtraSources.ConvertAll(x => (object?)x)
            };
        }

        internal static CompileResult FromJson(string plugin, string line)
        {
            JsonObject o;
            try
            {
                o = BRJson.ParseObject(line);
            }
            catch (JsonParseException ex)
            {
                return new CompileResult(plugin, false, null, null, new List<string> { "Invalid compiler response: " + ex.Message });
            }
            var diags = new List<string>();
            foreach (var d in o.GetArray("diagnostics") ?? new List<object?>())
            {
                if (d is string s)
                {
                    diags.Add(s);
                }
            }
            var ok = o.GetBool("success");
            var asm = o.GetString("assembly");
            var pdb = o.GetString("symbols");
            return new CompileResult(plugin, ok && asm != null,
                asm == null ? null : Convert.FromBase64String(asm),
                string.IsNullOrEmpty(pdb) ? null : Convert.FromBase64String(pdb!),
                diags);
        }

        private static async Task<List<string>> ReadResponsesAsync(StreamReader reader, int expected)
        {
            var lines = new List<string>(expected);
            while (lines.Count < expected)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                {
                    break;
                }
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
            return lines;
        }

        private static void TryKill(Process p)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";
    }
}
