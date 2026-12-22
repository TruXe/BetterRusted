using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using Code = Mono.Cecil.Cil.Code;
using OpCode = Mono.Cecil.Cil.OpCode;
using OpCodes = Mono.Cecil.Cil.OpCodes;

namespace BetterRusted.Compat.Oxide
{
    /// <summary>
    /// Run-time side of the access bridge: field references built by Harmony (dynamic methods that skip visibility checks, which
    /// the game's Mono runtime allows). Rewritten plugin code calls these instead of touching non-public game fields directly.
    /// </summary>
    public static class OxideAccess
    {
        private static readonly Dictionary<string, Delegate> Cache = new Dictionary<string, Delegate>(StringComparer.Ordinal);

        /// <summary>Reference to an instance field. <paramref name="key"/> is "AssemblyName|Namespace.Type+Nested|field".</summary>
        public static ref TField Ref<TField>(object owner, string key)
        {
            Delegate d;
            lock (Cache)
            {
                if (!Cache.TryGetValue(key, out d))
                {
                    d = AccessTools.FieldRefAccess<object, TField>(Field(key));
                    Cache[key] = d;
                }
            }
            return ref ((AccessTools.FieldRef<object, TField>)d)(owner);
        }

        /// <summary>Reference to a static field.</summary>
        public static ref TField StaticRef<TField>(string key)
        {
            Delegate d;
            lock (Cache)
            {
                if (!Cache.TryGetValue(key, out d))
                {
                    d = AccessTools.StaticFieldRefAccess<TField>(Field(key));
                    Cache[key] = d;
                }
            }
            return ref ((AccessTools.FieldRef<TField>)d)();
        }

        private static FieldInfo Field(string key)
        {
            var parts = key.Split('|');
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == parts[0])
                      ?? throw new MissingFieldException("Assembly " + parts[0] + " is not loaded (" + key + ")");
            var type = asm.GetType(parts[1], true);
            return type.GetField(parts[2], BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                   ?? throw new MissingFieldException(parts[1], parts[2]);
        }
    }

    /// <summary>
    /// Compile-time side: rewrites a compiled plugin so that reads, writes and address-of operations on non-public fields of game
    /// assemblies go through <see cref="OxideAccess"/>. Oxide compiles plugins against a publicized game, so plugins use private
    /// fields freely; the real (non-publicized) game would throw FieldAccessException. Fields of value-type owners and fields
    /// whose own type is not public are left unchanged (rare); everything else is semantically identical.
    /// </summary>
    internal static class AccessRewriter
    {
        internal static byte[] Rewrite(byte[] image, byte[] symbols, IEnumerable<string> searchDirectories, Func<string, bool> isGameAssembly,
            out int rewritten, out byte[] newSymbols)
        {
            rewritten = 0;
            newSymbols = symbols;
            var resolver = new DefaultAssemblyResolver();
            foreach (var d in searchDirectories)
            {
                resolver.AddSearchDirectory(d);
            }
            var readerParams = new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate };
            if (symbols != null)
            {
                readerParams.SymbolStream = new MemoryStream(symbols);
                readerParams.ReadSymbols = true;
            }
            using var module = ModuleDefinition.ReadModule(new MemoryStream(image), readerParams);
            var refMethod = module.ImportReference(typeof(OxideAccess).GetMethod(nameof(OxideAccess.Ref)));
            var staticRefMethod = module.ImportReference(typeof(OxideAccess).GetMethod(nameof(OxideAccess.StaticRef)));

            foreach (var type in module.Types.SelectMany(All))
            {
                foreach (var method in type.Methods.Where(m => m.HasBody))
                {
                    rewritten += RewriteBody(module, method, refMethod, staticRefMethod, isGameAssembly);
                }
            }
            if (rewritten == 0)
            {
                return image;
            }
            var output = new MemoryStream();
            var pdb = symbols != null ? new MemoryStream() : null;
            var writerParams = new WriterParameters();
            if (pdb != null)
            {
                writerParams.WriteSymbols = true;
                writerParams.SymbolStream = pdb;
                writerParams.SymbolWriterProvider = new PortablePdbWriterProvider();
            }
            module.Write(output, writerParams);
            newSymbols = pdb?.ToArray();
            return output.ToArray();
        }

        private static IEnumerable<TypeDefinition> All(TypeDefinition t) => new[] { t }.Concat(t.NestedTypes.SelectMany(All));

        private static bool IsPublicChain(TypeDefinition t)
        {
            for (; t != null; t = t.DeclaringType)
            {
                if (!(t.IsPublic || t.IsNestedPublic))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsPublicType(TypeReference t)
        {
            if (t is GenericInstanceType git)
            {
                return IsPublicType(git.ElementType) && git.GenericArguments.All(IsPublicType);
            }
            if (t is TypeSpecification spec)
            {
                return IsPublicType(spec.ElementType);
            }
            if (t is GenericParameter)
            {
                return true;
            }
            TypeDefinition def;
            try
            {
                def = t.Resolve();
            }
            catch (AssemblyResolutionException)
            {
                return true;
            }
            return def == null || IsPublicChain(def);
        }

        private static int RewriteBody(ModuleDefinition module, MethodDefinition method, MethodReference refMethod, MethodReference staticRefMethod,
            Func<string, bool> isGameAssembly)
        {
            var count = 0;
            // Long branch forms first: inserted instructions may push short branches out of range.
            method.Body.SimplifyMacros();
            var il = method.Body.GetILProcessor();
            foreach (var ins in method.Body.Instructions.ToList())
            {
                if (!(ins.Operand is FieldReference fr) || !IsFieldOp(ins.OpCode))
                {
                    continue;
                }
                FieldDefinition fd;
                try
                {
                    fd = fr.Resolve();
                }
                catch (AssemblyResolutionException)
                {
                    continue;
                }
                if (fd == null || fd.Module == module || !isGameAssembly(fd.Module.Assembly.Name.Name))
                {
                    continue;
                }
                if (fd.IsPublic && IsPublicChain(fd.DeclaringType))
                {
                    continue;
                }
                // FieldReference.FieldType is already closed over the declaring generic instance.
                var fieldType = module.ImportReference(fr.FieldType);
                if (!IsPublicType(fr.FieldType) || (!fd.IsStatic && fd.DeclaringType.IsValueType) || fd.DeclaringType.HasGenericParameters)
                {
                    continue;
                }
                var key = fd.Module.Assembly.Name.Name + "|" + ReflectionName(fd.DeclaringType) + "|" + fd.Name;
                var accessor = new GenericInstanceMethod(fd.IsStatic ? staticRefMethod : refMethod);
                accessor.GenericArguments.Add(fieldType);
                var code = ins.OpCode.Code;
                switch (code)
                {
                    case Code.Ldflda:
                    case Code.Ldsflda:
                        Replace(il, ins, Il(il, OpCodes.Ldstr, key), Il(il, OpCodes.Call, accessor));
                        break;
                    case Code.Ldfld:
                    case Code.Ldsfld:
                        Replace(il, ins, Il(il, OpCodes.Ldstr, key), Il(il, OpCodes.Call, accessor), il.Create(OpCodes.Ldobj, fieldType));
                        break;
                    case Code.Stfld:
                    case Code.Stsfld:
                        var temp = new VariableDefinition(fieldType);
                        method.Body.Variables.Add(temp);
                        method.Body.InitLocals = true;
                        Replace(il, ins, il.Create(OpCodes.Stloc, temp), Il(il, OpCodes.Ldstr, key), Il(il, OpCodes.Call, accessor),
                            il.Create(OpCodes.Ldloc, temp), il.Create(OpCodes.Stobj, fieldType));
                        break;
                }
                count++;
            }
            method.Body.OptimizeMacros();
            return count;
        }

        private static Instruction Il(ILProcessor il, OpCode op, string s) => il.Create(op, s);

        private static Instruction Il(ILProcessor il, OpCode op, MethodReference m) => il.Create(op, m);

        /// <summary>Replaces an instruction with a sequence, keeping branch targets and handlers pointing at the first new instruction.</summary>
        private static void Replace(ILProcessor il, Instruction old, params Instruction[] sequence)
        {
            var first = sequence[0];
            // Reuse the old instruction object as the first one so every branch and exception handler keeps pointing at it.
            old.OpCode = first.OpCode;
            old.Operand = first.Operand;
            var prev = old;
            for (var i = 1; i < sequence.Length; i++)
            {
                il.InsertAfter(prev, sequence[i]);
                prev = sequence[i];
            }
        }

        private static bool IsFieldOp(OpCode op) =>
            op.Code == Code.Ldfld || op.Code == Code.Ldflda || op.Code == Code.Stfld ||
            op.Code == Code.Ldsfld || op.Code == Code.Ldsflda || op.Code == Code.Stsfld;

        private static string ReflectionName(TypeDefinition t) =>
            t.DeclaringType != null ? ReflectionName(t.DeclaringType) + "+" + t.Name : (string.IsNullOrEmpty(t.Namespace) ? t.Name : t.Namespace + "." + t.Name);
    }
}
