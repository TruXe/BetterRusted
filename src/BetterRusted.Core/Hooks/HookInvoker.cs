using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace BetterRusted.Hooks
{
    /// <summary>
    /// Builds manifest-hook handlers from plugin methods with Oxide's calling rules: a method may declare fewer parameters than
    /// the hook passes (extra arguments are dropped), overloads are chosen by the runtime argument types, an argument that does
    /// not fit the declared parameter type skips that method for this call, and the return value (boxed) is the hook result.
    /// </summary>
    public static class HookInvoker
    {
        /// <summary>Creates a handler that calls the best-matching overload in <paramref name="methods"/> on <paramref name="target"/>.</summary>
        public static Func<object?[], object?> ForMethods(IReadOnlyList<MethodInfo> methods, object? target)
        {
            var candidates = methods
                .Select(m => new Candidate(m))
                .OrderByDescending(c => c.Parameters.Length)
                .ToArray();
            return args =>
            {
                foreach (var c in candidates)
                {
                    if (c.TryBuild(args, out var callArgs))
                    {
                        try
                        {
                            return c.Method.Invoke(target, callArgs);
                        }
                        catch (TargetInvocationException tie) when (tie.InnerException != null)
                        {
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                            throw;
                        }
                    }
                }
                return null;
            };
        }

        /// <summary>True when the method can be bound at all (no out/ref-only quirks that Oxide also rejects).</summary>
        public static bool IsBindable(MethodInfo m) => !m.IsGenericMethodDefinition && !m.IsAbstract;

        private sealed class Candidate
        {
            public readonly MethodInfo Method;
            public readonly ParameterInfo[] Parameters;

            public Candidate(MethodInfo m)
            {
                Method = m;
                Parameters = m.GetParameters();
            }

            public bool TryBuild(object?[] args, out object?[] callArgs)
            {
                callArgs = Parameters.Length == 0 ? Array.Empty<object?>() : new object?[Parameters.Length];
                for (var i = 0; i < Parameters.Length; i++)
                {
                    var p = Parameters[i];
                    var type = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
                    if (i >= args.Length)
                    {
                        if (p.IsOptional)
                        {
                            callArgs[i] = p.DefaultValue is DBNull ? null : p.DefaultValue;
                            continue;
                        }
                        return false;
                    }
                    var a = args[i];
                    if (a == null)
                    {
                        if (type.IsValueType && Nullable.GetUnderlyingType(type) == null)
                        {
                            return false;
                        }
                    }
                    else if (!type.IsInstanceOfType(a))
                    {
                        return false;
                    }
                    callArgs[i] = a;
                }
                return true;
            }
        }
    }
}
