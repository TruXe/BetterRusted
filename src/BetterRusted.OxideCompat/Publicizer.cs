using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterRusted.Logging;
using Mono.Cecil;

namespace BetterRusted.Compat.Oxide
{
    /// <summary>
    /// Oxide compiles plugins against game assemblies with every type and member made public, and many plugins rely on that
    /// (for example <c>item._condition</c> or <c>BaseOven.cookingTemperature</c>). This writes such reference copies of the game
    /// assemblies to betterrusted/oxide/.publicized once per game build (Mono.Cecil from RustDedicated_Data/Managed). They are
    /// only compiler references; at run time plugins use the real assemblies, and every plugin carries
    /// [IgnoresAccessChecksTo] for them.
    /// </summary>
    internal static class Publicizer
    {
        // Only the game's own assemblies, like Oxide: publicizing Facepunch.* exposes internal extension methods that clash with
        // UnityEngine's (e.g. Contains(string, string, CompareOptions)).
        private const string Version = "2";

        /// <summary>True for the game assemblies that get public reference copies.</summary>
        internal static bool Applies(string fileName) =>
            fileName.Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("Assembly-CSharp-firstpass.dll", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Maps original assembly paths to their public reference copies, creating missing or stale copies. Assemblies that fail
        /// to publicize keep their original path.
        /// </summary>
        internal static Dictionary<string, string> Ensure(IEnumerable<string> assemblyPaths, string outDir)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(outDir);
            foreach (var path in assemblyPaths.Where(p => Applies(Path.GetFileName(p))))
            {
                var target = Path.Combine(outDir, Path.GetFileName(path));
                var info = new FileInfo(path);
                var stamp = Version + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
                var stampFile = target + ".stamp";
                try
                {
                    if (!File.Exists(target) || !File.Exists(stampFile) || File.ReadAllText(stampFile) != stamp)
                    {
                        Write(path, target);
                        File.WriteAllText(stampFile, stamp);
                        BRLog.Info("Oxide", "Created public reference copy of " + Path.GetFileName(path));
                    }
                    map[path] = target;
                }
                catch (Exception ex)
                {
                    BRLog.Warning("Oxide", "Could not publicize " + Path.GetFileName(path) + "; plugins see its original visibility: " + ex.Message);
                }
            }
            return map;
        }

        /// <summary>Generated source that lets the runtime skip access checks for the publicized assemblies.</summary>
        internal static string AccessSource(IEnumerable<string> publicizedPaths)
        {
            var lines = new List<string>
            {
                "namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }",
                "namespace System.Runtime.CompilerServices",
                "{",
                "    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]",
                "    internal sealed class IgnoresAccessChecksToAttribute : System.Attribute",
                "    {",
                "        public IgnoresAccessChecksToAttribute(string assemblyName) { AssemblyName = assemblyName; }",
                "        public string AssemblyName { get; }",
                "    }",
                "}"
            };
            lines.InsertRange(0, publicizedPaths.Select(p => "[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo(\"" + Path.GetFileNameWithoutExtension(p) + "\")]"));
            return string.Join("\n", lines);
        }

        private static void Write(string source, string target)
        {
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(source));
            using (var asm = AssemblyDefinition.ReadAssembly(source, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate }))
            {
                foreach (var type in asm.MainModule.Types.SelectMany(All))
                {
                    Publicize(type);
                }
                var tmp = target + ".tmp";
                asm.Write(tmp);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }
                File.Move(tmp, target);
            }
        }

        private static IEnumerable<TypeDefinition> All(TypeDefinition t) => new[] { t }.Concat(t.NestedTypes.SelectMany(All));

        internal static void Publicize(TypeDefinition type)
        {
            type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | (type.IsNested ? TypeAttributes.NestedPublic : TypeAttributes.Public);
            var events = new HashSet<string>(type.Events.Select(e => e.Name), StringComparer.Ordinal);
            foreach (var f in type.Fields)
            {
                // A public field next to an event of the same name would make the name ambiguous for the compiler.
                if (!events.Contains(f.Name))
                {
                    f.Attributes = (f.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
                }
            }
            foreach (var m in type.Methods)
            {
                // Explicit interface implementations (I.Method) must stay private.
                if (!m.Name.Contains('.') || m.IsConstructor)
                {
                    m.Attributes = (m.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
                }
            }
        }
    }
}
