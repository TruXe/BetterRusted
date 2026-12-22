using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterRusted.Logging;
using BetterRusted.Plugins;
using BetterRusted.Threading;

namespace BetterRusted.Timers
{
    /// <summary>A scheduled callback. Destroy it to stop it.</summary>
    public sealed class BRTimer : IDisposable
    {
        internal BRTimer(IBRPluginOwner owner, double intervalSeconds, int repetitions, Action callback, long dueTicks)
        {
            Owner = owner;
            IntervalSeconds = intervalSeconds;
            RemainingRepetitions = repetitions;
            Callback = callback;
            DueTicks = dueTicks;
        }

        /// <summary>Owning plugin.</summary>
        public IBRPluginOwner Owner { get; }

        /// <summary>Interval in seconds.</summary>
        public double IntervalSeconds { get; }

        /// <summary>Remaining runs; 0 means unlimited for repeating timers.</summary>
        public int RemainingRepetitions { get; internal set; }

        /// <summary>True once destroyed or finished.</summary>
        public bool Destroyed { get; internal set; }

        internal Action Callback { get; }

        internal long DueTicks { get; set; }

        internal bool Repeats { get; set; }

        /// <summary>Stops the timer.</summary>
        public void Destroy() => Destroyed = true;

        /// <inheritdoc />
        public void Dispose() => Destroy();
    }

    /// <summary>Main-thread timers driven by the server tick.</summary>
    public sealed class BRTimerService
    {
        private readonly List<BRTimer> _timers = new List<BRTimer>();
        private readonly List<BRTimer> _added = new List<BRTimer>();
        private readonly object _gate = new object();
        private readonly Func<long> _clock;

        /// <summary>Creates the service using <see cref="Stopwatch"/> time.</summary>
        public BRTimerService() : this(Stopwatch.GetTimestamp)
        {
        }

        internal BRTimerService(Func<long> clock)
        {
            _clock = clock;
        }

        /// <summary>Active timer count.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count + _added.Count;
                }
            }
        }

        /// <summary>Runs <paramref name="callback"/> once after <paramref name="seconds"/>.</summary>
        public BRTimer Once(IBRPluginOwner owner, double seconds, Action callback) => Add(owner, seconds, 1, false, callback);

        /// <summary>Runs <paramref name="callback"/> every <paramref name="seconds"/>; <paramref name="times"/> 0 means forever.</summary>
        public BRTimer Every(IBRPluginOwner owner, double seconds, Action callback, int times = 0) => Add(owner, seconds, times, true, callback);

        /// <summary>Destroys every timer of an owner.</summary>
        public int RemoveAll(IBRPluginOwner owner)
        {
            var n = 0;
            lock (_gate)
            {
                foreach (var t in _timers)
                {
                    if (ReferenceEquals(t.Owner, owner) && !t.Destroyed)
                    {
                        t.Destroyed = true;
                        n++;
                    }
                }
                foreach (var t in _added)
                {
                    if (ReferenceEquals(t.Owner, owner) && !t.Destroyed)
                    {
                        t.Destroyed = true;
                        n++;
                    }
                }
            }
            return n;
        }

        /// <summary>Runs due timers. Called once per frame on the main thread.</summary>
        internal void Tick()
        {
            lock (_gate)
            {
                if (_added.Count > 0)
                {
                    _timers.AddRange(_added);
                    _added.Clear();
                }
            }
            var now = _clock();
            for (var i = 0; i < _timers.Count; i++)
            {
                var t = _timers[i];
                if (t.Destroyed || now < t.DueTicks)
                {
                    continue;
                }
                var started = Hooks.BRProfiler.Begin();
                var failed = false;
                try
                {
                    t.Callback();
                }
                catch (Exception ex)
                {
                    failed = true;
                    BRLog.Error(t.Owner.Name, "Timer callback threw", ex);
                }
                Hooks.BRProfiler.For(t.Owner, "timers").Record(started, failed);
                if (!t.Repeats || (t.RemainingRepetitions > 0 && --t.RemainingRepetitions == 0))
                {
                    t.Destroyed = true;
                }
                else
                {
                    t.DueTicks = now + ToTicks(t.IntervalSeconds);
                }
            }
            _timers.RemoveAll(t => t.Destroyed);
        }

        private BRTimer Add(IBRPluginOwner owner, double seconds, int times, bool repeats, Action callback)
        {
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            {
                throw new ArgumentOutOfRangeException(nameof(seconds));
            }
            if (repeats && seconds < 0.01)
            {
                throw new ArgumentOutOfRangeException(nameof(seconds), "Repeating timers need an interval of at least 0.01 s");
            }
            var t = new BRTimer(owner, seconds, times, callback ?? throw new ArgumentNullException(nameof(callback)), _clock() + ToTicks(seconds))
            {
                Repeats = repeats
            };
            lock (_gate)
            {
                _added.Add(t);
            }
            return t;
        }

        private static long ToTicks(double seconds) => (long)(seconds * Stopwatch.Frequency);
    }
}
