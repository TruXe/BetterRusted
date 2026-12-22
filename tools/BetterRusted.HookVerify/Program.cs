using System.Text;
using System.Text.Json;
using BetterRusted.Hooks;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace BetterRusted.HookVerify;

/// <summary>
/// Commands:
///   verify  &lt;ManagedDir&gt; &lt;manifest.json&gt;... [--patches &lt;BetterRusted.Rust.dll&gt;]
///   import-oxide &lt;Rust.opj&gt; &lt;ManagedDir&gt; &lt;out manifest.json&gt; [&lt;gaps.md&gt;]
///   docs &lt;manifest.json&gt; &lt;out HOOKS.md&gt; [--patches &lt;BetterRusted.Rust.dll&gt;]
/// verify exits 1 when any hook or hand-written patch target is missing from the game build.
/// </summary>
internal static class Program
{
    /// <summary>Methods at or below this IL size that are not virtual can be inlined by the Mono JIT; a Harmony patch would miss inlined call sites.</summary>
    internal const int InlineRiskIlBytes = 20;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                return Usage();
            }
            return args[0] switch
            {
                "verify" when args.Length >= 3 => Verify(args),
                "import-oxide" when args.Length >= 4 => ImportOxide(args[1], args[2], args[3], args.Length > 4 ? args[4] : null),
                "docs" when args.Length >= 3 => Docs(args),
                "sig" when args.Length >= 4 => Signatures(args[1], args[2], args[3]),
                "oxide-check" when args.Length >= 6 => OxideCheck.Run(args[1], args[2], args[3], args[4], args[5], args.Length > 6 ? args[6] : null),
                _ => Usage()
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("HookVerify failed: " + ex);
            return 2;
        }
    }

    /// <summary>Prints every overload of Type::Method (any assembly in ManagedDir), for writing patches without guessing.</summary>
    private static int Signatures(string managedDir, string typeName, string methodName)
    {
        var game = new GameAssemblies(managedDir);
        var type = game.FindTypeAnywhere(typeName);
        if (type == null)
        {
            Console.WriteLine("type " + typeName + " not found");
            return 1;
        }
        var found = 0;
        foreach (var m in type.Methods.Where(m => m.Name == methodName || methodName == "*"))
        {
            found++;
            Console.WriteLine((m.IsStatic ? "static " : "") + (m.IsVirtual ? "virtual " : "") + (m.IsPublic ? "public " : "nonpublic ") +
                              m.ReturnType.FullName + " " + type.FullName + "::" + m.Name + "(" +
                              string.Join(", ", m.Parameters.Select(p => p.ParameterType.FullName + " " + p.Name)) + ")" +
                              (m.HasBody ? " IL=" + m.Body.CodeSize : ""));
        }
        foreach (var f in type.Fields.Where(f => f.Name == methodName))
        {
            found++;
            Console.WriteLine("field " + f.FieldType.FullName + " " + f.Name);
        }
        foreach (var p in type.Properties.Where(p => p.Name == methodName))
        {
            found++;
            Console.WriteLine("property " + p.PropertyType.FullName + " " + p.Name);
        }
        return found > 0 ? 0 : 1;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: verify <ManagedDir> <manifest.json>... [--patches <BetterRusted.Rust.dll>]");
        Console.Error.WriteLine("       import-oxide <Rust.opj> <ManagedDir> <out.json> [<gaps.md>]");
        Console.Error.WriteLine("       docs <manifest.json> <out.md> [--patches <BetterRusted.Rust.dll>]");
        Console.Error.WriteLine("       sig <ManagedDir> <Type> <Method|*>");
        Console.Error.WriteLine("       oxide-check <ManagedDir> <BetterRustedBinDir> <compiler.exe> <pluginDir> <manifestDir> [report.md]");
        return 2;
    }

    private static (List<string> files, string? patches) SplitPatches(IEnumerable<string> rest)
    {
        var files = new List<string>();
        string? patches = null;
        var list = rest.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == "--patches" && i + 1 < list.Count)
            {
                patches = list[++i];
            }
            else
            {
                files.Add(list[i]);
            }
        }
        return (files, patches);
    }

    private static int Verify(string[] args)
    {
        var game = new GameAssemblies(args[1]);
        var (files, patches) = SplitPatches(args.Skip(2));
        int ok = 0, failed = 0, warned = 0;
        foreach (var file in files)
        {
            var manifest = HookManifest.Parse(File.ReadAllText(file));
            foreach (var e in manifest.Errors)
            {
                Console.WriteLine("FAIL  manifest " + Path.GetFileName(file) + ": " + e);
                failed++;
            }
            foreach (var h in manifest.Hooks)
            {
                var problem = game.Check(h, out var warning);
                if (problem != null)
                {
                    Console.WriteLine("FAIL  " + h.Hook + " -> " + h.TargetKey + ": " + problem);
                    failed++;
                    continue;
                }
                if (warning != null)
                {
                    Console.WriteLine("WARN  " + h.Hook + " -> " + h.TargetKey + ": " + warning);
                    warned++;
                }
                ok++;
            }
        }
        if (patches != null)
        {
            foreach (var p in HandwrittenPatches.Read(patches))
            {
                var problem = game.CheckPatch(p);
                if (problem != null)
                {
                    Console.WriteLine("FAIL  patch " + p.PatchClass + " -> " + p.Describe() + ": " + problem);
                    failed++;
                }
                else
                {
                    ok++;
                }
            }
        }
        Console.WriteLine("Hook verification: " + ok + " ok, " + failed + " failed, " + warned + " warnings");
        return failed == 0 ? 0 : 1;
    }

    private static int ImportOxide(string opjPath, string managedDir, string outPath, string? gapsPath)
    {
        var game = new GameAssemblies(managedDir);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(opjPath));
        var manifest = new HookManifest();
        var gaps = new List<(string hook, string target, string reason)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in doc.RootElement.GetProperty("Manifests").EnumerateArray())
        {
            foreach (var wrapper in m.GetProperty("Hooks").EnumerateArray())
            {
                var kind = wrapper.GetProperty("Type").GetString();
                var h = wrapper.GetProperty("Hook");
                var name = h.GetProperty("HookName").GetString() ?? "";
                var sig = h.GetProperty("Signature");
                var typeName = h.GetProperty("TypeName").GetString() ?? "";
                var methodName = sig.GetProperty("Name").GetString() ?? "";
                var target = typeName + "::" + methodName;
                if (kind != "Simple")
                {
                    gaps.Add((name, target, kind + " hook (IL modification), not expressible as prefix/postfix"));
                    continue;
                }
                var def = new HookDefinition
                {
                    Hook = name,
                    Assembly = h.GetProperty("AssemblyName").GetString() ?? "Assembly-CSharp.dll",
                    Type = typeName,
                    Method = methodName,
                    Returns = sig.GetProperty("ReturnType").GetString() ?? "System.Void",
                    Category = h.TryGetProperty("HookCategory", out var cat) ? cat.GetString() ?? "General" : "General",
                    Source = "oxide"
                };
                foreach (var p in sig.GetProperty("Parameters").EnumerateArray())
                {
                    def.Parameters.Add(p.GetString() ?? "");
                }
                var reason = Convert(h, def);
                if (reason == null && (typeName.Contains('<') || methodName.Contains('<')))
                {
                    reason = "target is compiler-generated (async/iterator/lambda); its name changes between builds";
                }
                if (reason == null)
                {
                    reason = game.Check(def, out var warning);
                    if (reason == null && warning != null && warning.StartsWith("inline", StringComparison.Ordinal))
                    {
                        reason = warning;
                    }
                }
                if (reason == null && !seen.Add(def.Hook + "|" + def.TargetKey + "|" + def.Placement))
                {
                    reason = "duplicate of an earlier entry";
                }
                if (reason != null)
                {
                    gaps.Add((name, def.TargetKey, reason));
                    continue;
                }
                manifest.Hooks.Add(def);
            }
        }
        manifest.Hooks.Sort((a, b) =>
        {
            var c = string.CompareOrdinal(a.Category, b.Category);
            return c != 0 ? c : string.CompareOrdinal(a.Hook, b.Hook);
        });
        File.WriteAllText(outPath, manifest.Serialize());
        Console.WriteLine("Imported " + manifest.Hooks.Count + " hook entries (" + manifest.Hooks.Select(x => x.Hook).Distinct().Count() +
                          " distinct hooks); " + gaps.Count + " not imported");
        if (gapsPath != null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Oxide hooks not imported");
            sb.AppendLine();
            sb.AppendLine("Generated by `BetterRusted.HookVerify import-oxide`. These Oxide hook points cannot be expressed as a Harmony prefix or");
            sb.AppendLine("postfix on the current game build. Plugins that need them get no call for that hook; each needs a hand-written patch or a transpiler.");
            sb.AppendLine();
            sb.AppendLine("| Hook | Target | Reason |");
            sb.AppendLine("|---|---|---|");
            foreach (var g in gaps.OrderBy(g => g.hook, StringComparer.Ordinal))
            {
                sb.AppendLine("| " + g.hook + " | `" + g.target.Replace("|", "\\|") + "` | " + g.reason.Replace("|", "\\|") + " |");
            }
            File.WriteAllText(gapsPath, sb.ToString());
        }
        return 0;
    }

    /// <summary>Maps Oxide's injection data onto placement, arguments and result semantics. Returns the reason when not possible.</summary>
    private static string? Convert(JsonElement h, HookDefinition def)
    {
        var index = h.GetProperty("InjectionIndex").GetInt32();
        var argBehavior = h.TryGetProperty("ArgumentBehavior", out var ab) ? ab.GetInt32() : 0;
        var retBehavior = h.TryGetProperty("ReturnBehavior", out var rb) ? rb.GetInt32() : 0;
        switch (retBehavior)
        {
            case 0: def.Return = HookReturn.None; break;
            case 1: def.Return = HookReturn.ExitWhenValidType; break;
            case 4: def.Return = HookReturn.ExitWhenNonNull; break;
            case 2: return "result modifies a ref argument (ModifyRefArg)";
            default: return "result is stored in a local (UseArgumentString return)";
        }
        var argTexts = new List<string>();
        switch (argBehavior)
        {
            case 0: break;
            case 1: argTexts.Add("this"); break;
            case 2:
                for (var i = 0; i < def.Parameters.Count; i++)
                {
                    argTexts.Add("a" + i);
                }
                break;
            case 3:
                argTexts.Add("this");
                for (var i = 0; i < def.Parameters.Count; i++)
                {
                    argTexts.Add("a" + i);
                }
                break;
            case 4:
                var s = h.TryGetProperty("ArgumentString", out var asv) ? asv.GetString() ?? "" : "";
                if (s.Contains("=>"))
                {
                    return "argument string writes a local";
                }
                argTexts.AddRange(s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                break;
            default: return "unknown argument behavior " + argBehavior;
        }
        foreach (var t in argTexts)
        {
            var a = HookArgument.Parse(t);
            if (a == null)
            {
                return "argument '" + t + "' reads a local variable; needs IL injection";
            }
            def.Arguments.Add(a);
        }
        if (index == 0)
        {
            def.Placement = HookPlacement.Prefix;
            def.Exact = true;
        }
        else if (def.Return == HookReturn.None)
        {
            def.Placement = HookPlacement.Postfix;
            def.Exact = false;
        }
        else
        {
            def.Placement = HookPlacement.Prefix;
            def.Exact = false;
        }
        return null;
    }

    private static int Docs(string[] args)
    {
        var (files, patches) = SplitPatches(args.Skip(1));
        var outPath = files[^1];
        files.RemoveAt(files.Count - 1);
        var defs = files.SelectMany(f => HookManifest.Parse(File.ReadAllText(f)).Hooks).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# Hook reference");
        sb.AppendLine();
        sb.AppendLine("Generated by `BetterRusted.HookVerify docs` from the hook manifests in `src/BetterRusted.Rust/Hooks/manifest/`. Do not edit by hand.");
        sb.AppendLine();
        sb.AppendLine("## Typed BetterRusted hooks");
        sb.AppendLine();
        sb.AppendLine("Available to C# (`BetterPlugin`, by method name or `[BetterHook]`) and, for ids 1-18, to native plugins. Arguments are BetterRusted wrapper types.");
        sb.AppendLine();
        sb.AppendLine("| Hook | Cancellable | Arguments | Description |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var slot in BRHooks.All.Values.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            sb.AppendLine("| " + slot.Name + " | " + (slot.Cancellable ? "yes" : "no") + " | " +
                          string.Join(", ", slot.ParameterTypes.Select(t => t.Name)) + " | " + slot.Description.Replace("|", "\\|") + " |");
        }
        sb.AppendLine();
        sb.AppendLine("## Manifest hooks");
        sb.AppendLine();
        sb.AppendLine("Available to C# plugins (by method name, arguments as raw game objects in the listed order) and to Oxide-compatible plugins.");
        sb.AppendLine("Return null to continue. *Cancellable* hooks skip the game method when a subscriber returns a non-null value (for non-void");
        sb.AppendLine("methods the value becomes the result when its type fits). *Approximate* means the original hook point is inside the method;");
        sb.AppendLine("BetterRusted runs it at the start (cancellable) or the end (notification) instead.");
        sb.AppendLine();
        sb.AppendLine(defs.Select(d => d.Hook).Distinct().Count() + " hooks on " + defs.Count + " game methods.");
        foreach (var group in defs.GroupBy(d => d.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.AppendLine();
            sb.AppendLine("### " + group.Key);
            sb.AppendLine();
            sb.AppendLine("| Hook | Arguments | Game method | Kind |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var d in group.OrderBy(d => d.Hook, StringComparer.Ordinal))
            {
                var kind = (d.Cancellable ? "cancellable" : "notify") + (d.Exact ? "" : ", approximate");
                sb.AppendLine("| " + d.Hook + " | " + string.Join(", ", d.Arguments.Select(a => a.Text)) + " | `" +
                              d.TargetKey.Replace("|", "\\|") + "` | " + kind + " |");
            }
        }
        if (patches != null)
        {
            sb.AppendLine();
            sb.AppendLine("## Hand-written patches");
            sb.AppendLine();
            sb.AppendLine("Patches in `src/BetterRusted.Rust/Patches` that do more than raise a hook (damage zeroing, chat re-send, world generation, team sharing).");
            sb.AppendLine();
            sb.AppendLine("| Patch class | Game method |");
            sb.AppendLine("|---|---|");
            foreach (var p in HandwrittenPatches.Read(patches).OrderBy(p => p.PatchClass, StringComparer.Ordinal))
            {
                sb.AppendLine("| " + p.PatchClass + " | `" + p.Describe() + "` |");
            }
        }
        File.WriteAllText(outPath, sb.ToString());
        Console.WriteLine("Wrote " + outPath);
        return 0;
    }
}

/// <summary>Game assemblies read with Cecil.</summary>
internal sealed class GameAssemblies
{
    private readonly string _dir;
    private readonly DefaultAssemblyResolver _resolver = new DefaultAssemblyResolver();
    private readonly Dictionary<string, AssemblyDefinition?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public GameAssemblies(string managedDir)
    {
        _dir = managedDir;
        _resolver.AddSearchDirectory(managedDir);
    }

    public AssemblyDefinition? Load(string file)
    {
        if (_cache.TryGetValue(file, out var a))
        {
            return a;
        }
        var path = Path.Combine(_dir, file);
        a = File.Exists(path) ? AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = _resolver }) : null;
        _cache[file] = a;
        return a;
    }

    public TypeDefinition? FindType(string file, string cecilName) => Load(file)?.MainModule.GetType(cecilName);

    public TypeDefinition? FindTypeAnywhere(string cecilName)
    {
        foreach (var f in Directory.GetFiles(_dir, "*.dll"))
        {
            var name = Path.GetFileName(f);
            if (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            AssemblyDefinition? asm;
            try
            {
                asm = Load(name);
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            var t = asm?.MainModule.GetType(cecilName);
            if (t != null)
            {
                return t;
            }
        }
        return null;
    }

    /// <summary>Returns null when the entry resolves; otherwise the reason. <paramref name="warning"/> reports non-fatal risks.</summary>
    public string? Check(HookDefinition h, out string? warning)
    {
        warning = null;
        var asm = Load(h.Assembly);
        if (asm == null)
        {
            return "assembly " + h.Assembly + " not found";
        }
        var type = asm.MainModule.GetType(h.Type);
        if (type == null)
        {
            return "type not found";
        }
        var candidates = type.Methods.Where(m => m.Name == h.Method).ToList();
        if (candidates.Count == 0)
        {
            return "method not found";
        }
        var method = candidates.FirstOrDefault(m => m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(h.Parameters));
        if (method == null)
        {
            return "no overload with parameters (" + string.Join(",", h.Parameters) + "); found " +
                   string.Join(" | ", candidates.Select(m => "(" + string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName)) + ")"));
        }
        if (method.ReturnType.FullName != h.Returns)
        {
            return "return type is " + method.ReturnType.FullName + ", manifest says " + h.Returns;
        }
        if (!method.HasBody)
        {
            return "method has no body (abstract or extern)";
        }
        if (method.HasGenericParameters)
        {
            return "generic methods are not supported";
        }
        foreach (var a in h.Arguments)
        {
            if (a.IsThis && method.IsStatic)
            {
                return "argument '" + a.Text + "' uses this on a static method";
            }
            TypeReference? current = a.IsThis ? type : method.Parameters[a.ParameterIndex].ParameterType;
            foreach (var member in a.Members)
            {
                current = MemberType(current, member);
                if (current == null)
                {
                    return "argument '" + a.Text + "': member '" + member + "' not found";
                }
            }
        }
        if (!method.IsVirtual && method.Body.CodeSize <= Program.InlineRiskIlBytes && !method.Body.HasExceptionHandlers)
        {
            warning = "inline risk: " + method.Body.CodeSize + " IL bytes, the JIT may inline it and bypass the patch";
        }
        return null;
    }

    private static TypeReference? MemberType(TypeReference? t, string member)
    {
        if (t is ByReferenceType br)
        {
            t = br.ElementType;
        }
        var def = SafeResolve(t);
        while (def != null)
        {
            var f = def.Fields.FirstOrDefault(x => x.Name == member);
            if (f != null)
            {
                return f.FieldType;
            }
            var p = def.Properties.FirstOrDefault(x => x.Name == member);
            if (p != null)
            {
                return p.PropertyType;
            }
            def = SafeResolve(def.BaseType);
        }
        return null;
    }

    private static TypeDefinition? SafeResolve(TypeReference? t)
    {
        if (t == null)
        {
            return null;
        }
        try
        {
            return t.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    public string? CheckPatch(HandwrittenPatch p)
    {
        if (p.TargetType == null)
        {
            return p.Dynamic ? null : "patch has no target type";
        }
        var type = FindTypeAnywhere(p.TargetType);
        if (type == null)
        {
            return "type " + p.TargetType + " not found";
        }
        if (p.Method == null)
        {
            return null;
        }
        var methods = p.Method == ".ctor" ? type.Methods.Where(m => m.IsConstructor && !m.IsStatic) : type.Methods.Where(m => m.Name == p.Method);
        methods = methods.ToList();
        if (!methods.Any())
        {
            var props = type.Properties.Where(x => x.Name == p.Method).ToList();
            if (props.Count > 0)
            {
                return null;
            }
            return "method " + p.Method + " not found";
        }
        if (p.ArgumentTypes != null &&
            !methods.Any(m => m.Parameters.Select(x => StripRef(x.ParameterType.FullName)).SequenceEqual(p.ArgumentTypes.Select(StripRef))))
        {
            return "no overload with (" + string.Join(",", p.ArgumentTypes) + ")";
        }
        if (p.ArgumentTypes == null && methods.Count() > 1)
        {
            return "ambiguous: " + methods.Count() + " overloads named " + p.Method + " and the patch does not list argument types";
        }
        return null;
    }

    private static string StripRef(string s) => s.TrimEnd('&');
}

/// <summary>A [HarmonyPatch] declaration read from BetterRusted.Rust.dll.</summary>
internal sealed class HandwrittenPatch
{
    public string PatchClass = "";
    public string? TargetType;
    public string? Method;
    public List<string>? ArgumentTypes;
    public bool Dynamic;

    public string Describe() => Dynamic && TargetType == null
        ? "(resolved at runtime by TargetMethod)"
        : TargetType + "::" + (Method ?? "?") + (ArgumentTypes == null ? "" : "(" + string.Join(",", ArgumentTypes) + ")");
}

internal static class HandwrittenPatches
{
    public static List<HandwrittenPatch> Read(string rustDll)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(rustDll))!);
        var asm = AssemblyDefinition.ReadAssembly(rustDll, new ReaderParameters { AssemblyResolver = resolver });
        var list = new List<HandwrittenPatch>();
        foreach (var t in asm.MainModule.Types.SelectMany(Flatten))
        {
            var attrs = t.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
            if (attrs.Count == 0)
            {
                continue;
            }
            var p = new HandwrittenPatch { PatchClass = t.Name };
            foreach (var a in attrs)
            {
                foreach (var arg in a.ConstructorArguments)
                {
                    switch (arg.Value)
                    {
                        case TypeReference tr: p.TargetType = tr.FullName; break;
                        case string s: p.Method = s; break;
                        case CustomAttributeArgument[] arr:
                            p.ArgumentTypes = arr.Select(x => (x.Value as TypeReference)?.FullName ?? "?").ToList();
                            break;
                    }
                }
            }
            p.Dynamic = t.Methods.Any(m => m.Name == "TargetMethod" || m.Name == "TargetMethods");
            list.Add(p);
        }
        return list;
    }

    private static IEnumerable<TypeDefinition> Flatten(TypeDefinition t) => new[] { t }.Concat(t.NestedTypes.SelectMany(Flatten));
}
