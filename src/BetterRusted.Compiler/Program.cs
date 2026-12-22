using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace BetterRusted.Compiler;

/// <summary>
/// Out-of-process plugin compiler. Reads one JSON request per stdin line and writes one JSON response per stdout line,
/// in order, until stdin closes. Assemblies compiled earlier in the same session can be referenced by name.
/// </summary>
internal static class Program
{
    private const int MaxDiagnostics = 50;

    private static int Main()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var session = new Dictionary<string, MetadataReference>(StringComparer.Ordinal);
        var fileRefs = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);

        string? line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Length == 0)
            {
                continue;
            }
            JsonObject response;
            try
            {
                response = Compile(JsonNode.Parse(line)!.AsObject(), session, fileRefs);
            }
            catch (Exception ex)
            {
                response = Failure("Compiler exception: " + ex.Message);
            }
            stdout.WriteLine(response.ToJsonString());
        }
        return 0;
    }

    private static JsonObject Compile(JsonObject req, Dictionary<string, MetadataReference> session, Dictionary<string, MetadataReference> fileRefs)
    {
        var assemblyName = req["assemblyName"]!.GetValue<string>();
        var sourcePath = req["sourcePath"]?.GetValue<string>() ?? assemblyName + ".cs";
        var source = req["source"]!.GetValue<string>();
        var langText = req["languageVersion"]?.GetValue<string>() ?? "9";
        if (!LanguageVersionFacts.TryParse(langText, out var lang))
        {
            return Failure("Unknown language version " + langText);
        }

        var references = new List<MetadataReference>();
        foreach (var p in req["references"]?.AsArray() ?? new JsonArray())
        {
            var path = p!.GetValue<string>();
            if (!fileRefs.TryGetValue(path, out var r))
            {
                if (!File.Exists(path))
                {
                    continue;
                }
                r = MetadataReference.CreateFromFile(path);
                fileRefs[path] = r;
            }
            references.Add(r);
        }
        foreach (var img in req["imageReferences"]?.AsArray() ?? new JsonArray())
        {
            references.Add(MetadataReference.CreateFromImage(Convert.FromBase64String(img!.GetValue<string>())));
        }
        foreach (var b in req["batchReferences"]?.AsArray() ?? new JsonArray())
        {
            if (session.TryGetValue(b!.GetValue<string>(), out var r))
            {
                references.Add(r);
            }
        }

        var defines = (req["defines"]?.AsArray() ?? new JsonArray()).Select(d => d!.GetValue<string>()).ToArray();
        var nullable = req["nullable"]?.GetValue<bool>() ?? true;
        var parse = new CSharpParseOptions(lang, DocumentationMode.None, preprocessorSymbols: defines);
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(source, parse, sourcePath, Encoding.UTF8) };
        var extra = 0;
        foreach (var x in req["extraSources"]?.AsArray() ?? new JsonArray())
        {
            trees.Add(CSharpSyntaxTree.ParseText(x!.GetValue<string>(), parse, "<generated" + (++extra) + ">.cs", Encoding.UTF8));
        }
        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            allowUnsafe: false,
            nullableContextOptions: nullable ? NullableContextOptions.Enable : NullableContextOptions.Disable,
            deterministic: true,
            concurrentBuild: false);
        var compilation = CSharpCompilation.Create(assemblyName, trees, references, options);

        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var emit = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));

        var diagnostics = new JsonArray();
        foreach (var d in emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning)
                     .OrderByDescending(d => d.Severity).Take(MaxDiagnostics))
        {
            diagnostics.Add(Format(d));
        }
        if (!emit.Success)
        {
            return new JsonObject { ["success"] = false, ["diagnostics"] = diagnostics };
        }

        var image = pe.ToArray();
        session[assemblyName] = MetadataReference.CreateFromImage(ImmutableArray.Create(image));
        return new JsonObject
        {
            ["success"] = true,
            ["assembly"] = Convert.ToBase64String(image),
            ["symbols"] = Convert.ToBase64String(pdb.ToArray()),
            ["diagnostics"] = diagnostics
        };
    }

    private static string Format(Diagnostic d)
    {
        var span = d.Location.GetLineSpan();
        var where = span.IsValid ? Path.GetFileName(span.Path) + "(" + (span.StartLinePosition.Line + 1) + "," + (span.StartLinePosition.Character + 1) + ")" : "";
        return where + " " + d.Severity.ToString().ToLowerInvariant() + " " + d.Id + ": " + d.GetMessage();
    }

    private static JsonObject Failure(string message) =>
        new() { ["success"] = false, ["diagnostics"] = new JsonArray(message) };
}
