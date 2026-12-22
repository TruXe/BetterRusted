using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Hooks
{
    /// <summary>
    /// A hook defined by the hook manifest (data, not code). Arguments are the raw game objects in the order of the manifest
    /// entry, so plugins written for Oxide receive exactly what they expect. Subscribers return null to continue, or a value to
    /// stop the game action (cancellable hooks) or replace the game method's result.
    /// </summary>
    public sealed class GameHookSlot
    {
        private readonly object _gate = new object();
        private long _sequence;
        private Entry[] _entries = Array.Empty<Entry>();
        private string? _lastConflict;

        internal GameHookSlot(string name, string category)
        {
            Name = name;
            Category = category;
        }

        /// <summary>Hook name, e.g. OnEntityTakeDamage.</summary>
        public string Name { get; }

        /// <summary>Manifest category (Entity, Player, Server, ...).</summary>
        public string Category { get; internal set; }

        /// <summary>True when at least one subscriber exists. The generic patches check this before building arguments.</summary>
        public bool HasSubscribers => _entries.Length != 0;

        /// <summary>True once the game patches behind this hook were requested (first subscriber ever).</summary>
        public bool Activated { get; private set; }

        /// <summary>Manifest entries bound to this hook (one name may cover several game methods).</summary>
        public int TargetCount { get; internal set; }

        /// <summary>Current subscriptions in dispatch order.</summary>
        public IReadOnlyList<HookSubscriptionInfo> Subscriptions
        {
            get
            {
                var e = _entries;
                var list = new List<HookSubscriptionInfo>(e.Length);
                foreach (var x in e)
                {
                    list.Add(new HookSubscriptionInfo(Name, x.Owner.Name, x.Priority, x.Stats));
                }
                return list;
            }
        }

        /// <summary>Subscribes a handler. The handler receives the hook arguments and returns null to continue.</summary>
        public IDisposable Subscribe(IBRPluginOwner owner, Func<object?[], object?> handler, int priority = 0)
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
            var activate = false;
            lock (_gate)
            {
                entry = new Entry(owner, handler, priority, ++_sequence);
                var next = new Entry[_entries.Length + 1];
                Array.Copy(_entries, next, _entries.Length);
                next[_entries.Length] = entry;
                Array.Sort(next, (a, b) =>
                {
                    var p = b.Priority.CompareTo(a.Priority);
                    return p != 0 ? p : a.Sequence.CompareTo(b.Sequence);
                });
                _entries = next;
                if (!Activated)
                {
                    Activated = true;
                    activate = true;
                }
            }
            if (activate)
            {
                GameHooks.RaiseActivated(this);
            }
            return new Registration(this, entry);
        }

        /// <summary>Removes every subscription of <paramref name="owner"/>.</summary>
        public int RemoveAll(IBRPluginOwner owner)
        {
            lock (_gate)
            {
                var before = _entries.Length;
                _entries = Array.FindAll(_entries, e => !ReferenceEquals(e.Owner, owner));
                return before - _entries.Length;
            }
        }

        /// <summary>
        /// Calls every subscriber (Oxide semantics: all plugins see the hook). Returns the first non-null result. When two
        /// subscribers return different non-null values a conflict warning names both plugins.
        /// </summary>
        public object? Invoke(object?[] args)
        {
            var entries = _entries;
            object? result = null;
            string? resultOwner = null;
            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Stats.Suspended)
                {
                    continue;
                }
                var t0 = BRProfiler.Begin();
                object? r;
                try
                {
                    r = e.Handler(args);
                }
                catch (Exception ex)
                {
                    e.Stats.Record(t0, true);
                    BRLog.Error(e.Owner.Name, "Hook " + Name + " threw", ex);
                    if (e.Stats.Suspended)
                    {
                        BRLog.Error(e.Owner.Name, "Hook " + Name + " suspended after " + HookStats.SuspendAfterConsecutiveFailures + " consecutive failures");
                    }
                    continue;
                }
                e.Stats.Record(t0, false);
                if (r == null)
                {
                    continue;
                }
                if (result == null)
                {
                    result = r;
                    resultOwner = e.Owner.Name;
                }
                else if (!Equals(result, r))
                {
                    var key = resultOwner + "|" + e.Owner.Name;
                    if (!string.Equals(_lastConflict, key, StringComparison.Ordinal))
                    {
                        _lastConflict = key;
                        BRLog.Warning("Hooks", "Hook " + Name + " conflict: " + resultOwner + " returned " + result + ", " + e.Owner.Name +
                                               " returned " + r + "; using " + resultOwner);
                    }
                }
            }
            return result;
        }

        private void Remove(Entry entry)
        {
            lock (_gate)
            {
                _entries = Array.FindAll(_entries, e => !ReferenceEquals(e, entry));
            }
        }

        private sealed class Entry
        {
            public Entry(IBRPluginOwner owner, Func<object?[], object?> handler, int priority, long sequence)
            {
                Owner = owner;
                Handler = handler;
                Priority = priority;
                Sequence = sequence;
            }

            public readonly IBRPluginOwner Owner;
            public readonly Func<object?[], object?> Handler;
            public readonly int Priority;
            public readonly long Sequence;
            public readonly HookStats Stats = new HookStats();
        }

        private sealed class Registration : IDisposable
        {
            private GameHookSlot? _slot;
            private readonly Entry _entry;

            public Registration(GameHookSlot slot, Entry entry)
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

    /// <summary>Registry of manifest hooks. Filled by the game integration before any plugin loads.</summary>
    public static class GameHooks
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, GameHookSlot> _byName = new Dictionary<string, GameHookSlot>(StringComparer.Ordinal);
        private static Action<GameHookSlot>? _activated;

        /// <summary>
        /// Raised (on the subscribing thread, normally the main thread) the first time a hook gets a subscriber. The game
        /// integration patches the hook's game methods here, so hooks nobody uses never touch the game code.
        /// </summary>
        public static event Action<GameHookSlot> Activated
        {
            add
            {
                lock (Gate)
                {
                    _activated += value;
                }
                foreach (var s in All)
                {
                    if (s.Activated)
                    {
                        value(s);
                    }
                }
            }
            remove
            {
                lock (Gate)
                {
                    _activated -= value;
                }
            }
        }

        /// <summary>Every registered hook.</summary>
        public static ICollection<GameHookSlot> All => _byName.Values;

        /// <summary>Number of registered hooks.</summary>
        public static int Count => _byName.Count;

        /// <summary>Gets or creates the hook named <paramref name="name"/>.</summary>
        public static GameHookSlot Register(string name, string category)
        {
            lock (Gate)
            {
                if (_byName.TryGetValue(name, out var existing))
                {
                    existing.TargetCount++;
                    return existing;
                }
                var next = new Dictionary<string, GameHookSlot>(_byName, StringComparer.Ordinal);
                var slot = new GameHookSlot(name, category) { TargetCount = 1 };
                next[name] = slot;
                _byName = next;
                return slot;
            }
        }

        /// <summary>Finds a hook by name.</summary>
        public static GameHookSlot? Find(string name) => _byName.TryGetValue(name, out var s) ? s : null;

        /// <summary>Removes every subscription of an owner across all manifest hooks.</summary>
        public static int RemoveAll(IBRPluginOwner owner)
        {
            var n = 0;
            foreach (var s in _byName.Values)
            {
                n += s.RemoveAll(owner);
            }
            return n;
        }

        /// <summary>Clears the registry. Tests only.</summary>
        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _byName = new Dictionary<string, GameHookSlot>(StringComparer.Ordinal);
                _activated = null;
            }
        }

        internal static void RaiseActivated(GameHookSlot slot)
        {
            Action<GameHookSlot>? handlers;
            lock (Gate)
            {
                handlers = _activated;
            }
            if (handlers == null)
            {
                return;
            }
            try
            {
                handlers(slot);
            }
            catch (Exception ex)
            {
                BRLog.Error("Hooks", "Activating hook " + slot.Name + " failed", ex);
            }
        }
    }
}
