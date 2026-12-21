using System.Diagnostics;

namespace BetterRusted.Hooks
{
    /// <summary>Timing and failure counters of one subscription. Written on the main thread, read anywhere.</summary>
    public sealed class HookStats
    {
        /// <summary>Consecutive failures after which a subscription is suspended.</summary>
        public const int SuspendAfterConsecutiveFailures = 50;

        private long _calls;
        private long _totalTicks;
        private long _maxTicks;
        private long _failures;
        private int _consecutiveFailures;

        /// <summary>Completed calls (including failures).</summary>
        public long Calls => _calls;

        /// <summary>Total milliseconds spent in the subscriber.</summary>
        public double TotalMs => _totalTicks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Slowest single call in milliseconds.</summary>
        public double MaxMs => _maxTicks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Mean milliseconds per call.</summary>
        public double AverageMs => _calls == 0 ? 0 : TotalMs / _calls;

        /// <summary>Calls that threw.</summary>
        public long Failures => _failures;

        /// <summary>True when the subscription stopped receiving calls after repeated failures.</summary>
        public bool Suspended { get; private set; }

        internal void Record(long ticks, bool failed)
        {
            _calls++;
            _totalTicks += ticks;
            if (ticks > _maxTicks)
            {
                _maxTicks = ticks;
            }
            if (failed)
            {
                _failures++;
                if (++_consecutiveFailures >= SuspendAfterConsecutiveFailures)
                {
                    Suspended = true;
                }
            }
            else
            {
                _consecutiveFailures = 0;
            }
        }

        /// <summary>Re-enables a suspended subscription.</summary>
        public void Resume()
        {
            _consecutiveFailures = 0;
            Suspended = false;
        }
    }
}
