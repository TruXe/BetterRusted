using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Hooks
{
    /// <summary>Read-only view of one subscription.</summary>
    public sealed class HookSubscriptionInfo
    {
        internal HookSubscriptionInfo(string hook, string plugin, int priority, HookStats stats)
        {
            Hook = hook;
            Plugin = plugin;
            Priority = priority;
            Stats = stats;
        }

        /// <summary>Hook name.</summary>
        public string Hook { get; }

        /// <summary>Owning plugin.</summary>
        public string Plugin { get; }

        /// <summary>Priority; higher runs first.</summary>
        public int Priority { get; }

        /// <summary>Counters.</summary>
        public HookStats Stats { get; }
    }

    /// <summary>A named hook point. Patches call the typed <c>Invoke</c> of the concrete slot; plugins subscribe through the registry.</summary>
    public abstract class HookSlot
    {
        private protected HookSlot(string name, bool cancellable, string description, Type[] parameterTypes)
        {
            Name = name;
            Cancellable = cancellable;
            Description = description;
            ParameterTypes = parameterTypes;
        }

        /// <summary>Hook name, e.g. OnBetterPlayerChat.</summary>
        public string Name { get; }

        /// <summary>True when subscribers may cancel or override the game action.</summary>
        public bool Cancellable { get; }

        /// <summary>Human-readable description including override semantics.</summary>
        public string Description { get; }

        /// <summary>Argument types in order.</summary>
        public Type[] ParameterTypes { get; }

        /// <summary>True when at least one subscription exists. Patches check this before building arguments.</summary>
        public abstract bool HasSubscribers { get; }

        /// <summary>Current subscriptions in dispatch order.</summary>
        public abstract IReadOnlyList<HookSubscriptionInfo> Subscriptions { get; }

        /// <summary>
        /// Subscribes a plugin method. The method must take either no parameters or exactly <see cref="ParameterTypes"/>,
        /// and return void or <see cref="BRHookResult"/>.
        /// </summary>
        public abstract IDisposable SubscribeMethod(IBRPluginOwner owner, MethodInfo method, object? target, int priority);

        /// <summary>Removes every subscription of <paramref name="owner"/>.</summary>
        public abstract int RemoveAll(IBRPluginOwner owner);

        /// <summary>Validates a method signature against this hook. Returns null when valid, otherwise the reason.</summary>
        public string? CheckSignature(MethodInfo method)
        {
            if (method.ReturnType != typeof(void) && method.ReturnType != typeof(BRHookResult))
            {
                return "must return void or BRHookResult";
            }
            var ps = method.GetParameters();
            if (ps.Length == 0)
            {
                return null;
            }
            if (ps.Length != ParameterTypes.Length)
            {
                return "must take no parameters or (" + string.Join(", ", Array.ConvertAll(ParameterTypes, t => t.Name)) + ")";
            }
            for (var i = 0; i < ps.Length; i++)
            {
                if (ps[i].ParameterType != ParameterTypes[i])
                {
                    return "parameter " + (i + 1) + " must be " + ParameterTypes[i].Name;
                }
            }
            return null;
        }
    }

    /// <summary>Shared subscription storage for typed slots.</summary>
    public abstract class HookSlotBase<TDelegate> : HookSlot where TDelegate : Delegate
    {
        private readonly object _gate = new object();
        private long _sequence;
        private protected Entry[] Entries = Array.Empty<Entry>();

        private protected HookSlotBase(string name, bool cancellable, string description, Type[] parameterTypes)
            : base(name, cancellable, description, parameterTypes)
        {
        }

        /// <inheritdoc />
        public override bool HasSubscribers => Entries.Length != 0;

        /// <inheritdoc />
        public override IReadOnlyList<HookSubscriptionInfo> Subscriptions
        {
            get
            {
                var e = Entries;
                var list = new List<HookSubscriptionInfo>(e.Length);
                foreach (var x in e)
                {
                    list.Add(new HookSubscriptionInfo(Name, x.Owner.Name, x.Priority, x.Stats));
                }
                return list;
            }
        }

        /// <summary>Subscribes a typed handler.</summary>
        public IDisposable Subscribe(IBRPluginOwner owner, TDelegate handler, int priority = 0)
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }
            Entry entry;
            lock (_gate)
            {
                entry = new Entry(owner, handler, priority, ++_sequence);
                var next = new Entry[Entries.Length + 1];
                Array.Copy(Entries, next, Entries.Length);
                next[Entries.Length] = entry;
                Array.Sort(next, CompareEntries);
                Entries = next;
            }
            return new Registration(this, entry);
        }

        /// <inheritdoc />
        public override IDisposable SubscribeMethod(IBRPluginOwner owner, MethodInfo method, object? target, int priority)
        {
            var problem = CheckSignature(method);
            if (problem != null)
            {
                throw new ArgumentException("Hook method " + method.DeclaringType?.Name + "." + method.Name + " " + problem);
            }
            return Subscribe(owner, BuildHandler(method, target), priority);
        }

        /// <inheritdoc />
        public override int RemoveAll(IBRPluginOwner owner)
        {
            lock (_gate)
            {
                var before = Entries.Length;
                Entries = Array.FindAll(Entries, e => !ReferenceEquals(e.Owner, owner));
                return before - Entries.Length;
            }
        }

        /// <summary>Creates a typed handler from a validated method.</summary>
        private protected abstract TDelegate BuildHandler(MethodInfo method, object? target);

        private protected static TDelegate WrapNullary(MethodInfo method, object? target, Func<Func<BRHookResult>, TDelegate> wrap)
        {
            if (method.ReturnType == typeof(void))
            {
                var a = (Action)Delegate.CreateDelegate(typeof(Action), target, method);
                return wrap(() =>
                {
                    a();
                    return BRHookResult.Continue;
                });
            }
            return wrap((Func<BRHookResult>)Delegate.CreateDelegate(typeof(Func<BRHookResult>), target, method));
        }

        private protected bool OnFailure(Entry entry, long ticks, Exception ex)
        {
            entry.Stats.Record(ticks, true);
            BRLog.Error(entry.Owner.Name, "Hook " + Name + " threw", ex);
            if (entry.Stats.Suspended)
            {
                BRLog.Error(entry.Owner.Name, "Hook " + Name + " suspended after " + HookStats.SuspendAfterConsecutiveFailures + " consecutive failures");
            }
            return false;
        }

        private protected static long Now() => Stopwatch.GetTimestamp();

        private static int CompareEntries(Entry a, Entry b)
        {
            var p = b.Priority.CompareTo(a.Priority);
            return p != 0 ? p : a.Sequence.CompareTo(b.Sequence);
        }

        private void Remove(Entry entry)
        {
            lock (_gate)
            {
                Entries = Array.FindAll(Entries, e => !ReferenceEquals(e, entry));
            }
        }

        private protected sealed class Entry
        {
            public Entry(IBRPluginOwner owner, TDelegate handler, int priority, long sequence)
            {
                Owner = owner;
                Handler = handler;
                Priority = priority;
                Sequence = sequence;
            }

            public readonly IBRPluginOwner Owner;
            public readonly TDelegate Handler;
            public readonly int Priority;
            public readonly long Sequence;
            public readonly HookStats Stats = new HookStats();
        }

        private sealed class Registration : IDisposable
        {
            private HookSlotBase<TDelegate>? _slot;
            private readonly Entry _entry;

            public Registration(HookSlotBase<TDelegate> slot, Entry entry)
            {
                _slot = slot;
                _entry = entry;
            }

            public void Dispose()
            {
                _slot?.Remove(_entry);
                _slot = null;
            }
        }
    }

    /// <summary>Hook without arguments.</summary>
    public sealed class HookSlot0 : HookSlotBase<Func<BRHookResult>>
    {
        /// <summary>Creates the slot.</summary>
        public HookSlot0(string name, bool cancellable, string description)
            : base(name, cancellable, description, Type.EmptyTypes)
        {
        }

        /// <summary>Dispatches to every subscriber. Returns the first non-Continue result of a cancellable hook.</summary>
        public BRHookResult Invoke()
        {
            var entries = Entries;
            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Stats.Suspended)
                {
                    continue;
                }
                var t0 = Now();
                BRHookResult r;
                try
                {
                    r = e.Handler();
                }
                catch (Exception ex)
                {
                    OnFailure(e, Now() - t0, ex);
                    continue;
                }
                e.Stats.Record(Now() - t0, false);
                if (Cancellable && r.StopsDispatch)
                {
                    return r;
                }
            }
            return BRHookResult.Continue;
        }

        private protected override Func<BRHookResult> BuildHandler(MethodInfo method, object? target) =>
            WrapNullary(method, target, f => f);
    }

    /// <summary>Hook with one argument.</summary>
    public sealed class HookSlot<T1> : HookSlotBase<Func<T1, BRHookResult>>
    {
        /// <summary>Creates the slot.</summary>
        public HookSlot(string name, bool cancellable, string description)
            : base(name, cancellable, description, new[] { typeof(T1) })
        {
        }

        /// <summary>Dispatches to every subscriber. Returns the first non-Continue result of a cancellable hook.</summary>
        public BRHookResult Invoke(T1 a1)
        {
            var entries = Entries;
            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Stats.Suspended)
                {
                    continue;
                }
                var t0 = Now();
                BRHookResult r;
                try
                {
                    r = e.Handler(a1);
                }
                catch (Exception ex)
                {
                    OnFailure(e, Now() - t0, ex);
                    continue;
                }
                e.Stats.Record(Now() - t0, false);
                if (Cancellable && r.StopsDispatch)
                {
                    return r;
                }
            }
            return BRHookResult.Continue;
        }

        private protected override Func<T1, BRHookResult> BuildHandler(MethodInfo method, object? target)
        {
            if (method.GetParameters().Length == 0)
            {
                return WrapNullary(method, target, f => _ => f());
            }
            if (method.ReturnType == typeof(void))
            {
                var a = (Action<T1>)Delegate.CreateDelegate(typeof(Action<T1>), target, method);
                return x =>
                {
                    a(x);
                    return BRHookResult.Continue;
                };
            }
            return (Func<T1, BRHookResult>)Delegate.CreateDelegate(typeof(Func<T1, BRHookResult>), target, method);
        }
    }

    /// <summary>Hook with two arguments.</summary>
    public sealed class HookSlot<T1, T2> : HookSlotBase<Func<T1, T2, BRHookResult>>
    {
        /// <summary>Creates the slot.</summary>
        public HookSlot(string name, bool cancellable, string description)
            : base(name, cancellable, description, new[] { typeof(T1), typeof(T2) })
        {
        }

        /// <summary>Dispatches to every subscriber. Returns the first non-Continue result of a cancellable hook.</summary>
        public BRHookResult Invoke(T1 a1, T2 a2)
        {
            var entries = Entries;
            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Stats.Suspended)
                {
                    continue;
                }
                var t0 = Now();
                BRHookResult r;
                try
                {
                    r = e.Handler(a1, a2);
                }
                catch (Exception ex)
                {
                    OnFailure(e, Now() - t0, ex);
                    continue;
                }
                e.Stats.Record(Now() - t0, false);
                if (Cancellable && r.StopsDispatch)
                {
                    return r;
                }
            }
            return BRHookResult.Continue;
        }

        private protected override Func<T1, T2, BRHookResult> BuildHandler(MethodInfo method, object? target)
        {
            if (method.GetParameters().Length == 0)
            {
                return WrapNullary(method, target, f => (_, _) => f());
            }
            if (method.ReturnType == typeof(void))
            {
                var a = (Action<T1, T2>)Delegate.CreateDelegate(typeof(Action<T1, T2>), target, method);
                return (x, y) =>
                {
                    a(x, y);
                    return BRHookResult.Continue;
                };
            }
            return (Func<T1, T2, BRHookResult>)Delegate.CreateDelegate(typeof(Func<T1, T2, BRHookResult>), target, method);
        }
    }

    /// <summary>Hook with three arguments.</summary>
    public sealed class HookSlot<T1, T2, T3> : HookSlotBase<Func<T1, T2, T3, BRHookResult>>
    {
        /// <summary>Creates the slot.</summary>
        public HookSlot(string name, bool cancellable, string description)
            : base(name, cancellable, description, new[] { typeof(T1), typeof(T2), typeof(T3) })
        {
        }

        /// <summary>Dispatches to every subscriber. Returns the first non-Continue result of a cancellable hook.</summary>
        public BRHookResult Invoke(T1 a1, T2 a2, T3 a3)
        {
            var entries = Entries;
            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Stats.Suspended)
                {
                    continue;
                }
                var t0 = Now();
                BRHookResult r;
                try
                {
                    r = e.Handler(a1, a2, a3);
                }
                catch (Exception ex)
                {
                    OnFailure(e, Now() - t0, ex);
                    continue;
                }
                e.Stats.Record(Now() - t0, false);
                if (Cancellable && r.StopsDispatch)
                {
                    return r;
                }
            }
            return BRHookResult.Continue;
        }

        private protected override Func<T1, T2, T3, BRHookResult> BuildHandler(MethodInfo method, object? target)
        {
            if (method.GetParameters().Length == 0)
            {
                return WrapNullary(method, target, f => (_, _, _) => f());
            }
            if (method.ReturnType == typeof(void))
            {
                var a = (Action<T1, T2, T3>)Delegate.CreateDelegate(typeof(Action<T1, T2, T3>), target, method);
                return (x, y, z) =>
                {
                    a(x, y, z);
                    return BRHookResult.Continue;
                };
            }
            return (Func<T1, T2, T3, BRHookResult>)Delegate.CreateDelegate(typeof(Func<T1, T2, T3, BRHookResult>), target, method);
        }
    }
}
