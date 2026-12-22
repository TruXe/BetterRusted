using System;
using System.Diagnostics;

namespace BetterRusted.Hooks
{
    /// <summary>
    /// Timing, allocation and failure counters of one subscription (or one plugin's timers or commands), with totals and a
    /// 60-second rolling window of one-second buckets. Written on the main thread, read anywhere (values may be a frame stale).
    /// </summary>
    public sealed class HookStats
    {
        /// <summary>Consecutive failures after which a subscription is suspended.</summary>
        public const int SuspendAfterConsecutiveFailures = 50;

        /// <summary>Length of the rolling window.</summary>
        public const int WindowSeconds = 60;

        private long _calls;
        private long _totalTicks;
        private long _maxTicks;
        private long _bytes;
        private long _failures;
        private long _overruns;
        private int _consecutiveFailures;
        private readonly long[] _bucketSecond = new long[WindowSeconds];
        private readonly long[] _bucketTicks = new long[WindowSeconds];
        private readonly long[] _bucketMax = new long[WindowSeconds];
        private readonly long[] _bucketBytes = new long[WindowSeconds];
        private readonly int[] _bucketCalls = new int[WindowSeconds];

        /// <summary>Completed calls (including failures).</summary>
        public long Calls => _calls;

        /// <summary>Total milliseconds spent in the subscriber.</summary>
        public double TotalMs => _totalTicks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Slowest single call in milliseconds.</summary>
        public double MaxMs => _maxTicks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Mean milliseconds per call.</summary>
        public double AverageMs => _calls == 0 ? 0 : TotalMs / _calls;

        /// <summary>Managed bytes allocated during calls (0 when the runtime does not report allocations).</summary>
        public long AllocatedBytes => _bytes;

        /// <summary>Calls that threw.</summary>
        public long Failures => _failures;

        /// <summary>Calls longer than <see cref="BRWatchdog.OverrunMs"/>.</summary>
        public long Overruns => _overruns;

        /// <summary>Consecutive failures since the last success.</summary>
        public int ConsecutiveFailures => _consecutiveFailures;

        /// <summary>True when the subscription stopped receiving calls after repeated failures.</summary>
        public bool Suspended { get; private set; }

        /// <summary>Records a call measured from <paramref name="start"/> to now.</summary>
        public void Record(ProfileStart start, bool failed)
        {
            var now = Stopwatch.GetTimestamp();
            var bytes = BRProfiler.TrackAllocations ? Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - start.Bytes) : 0;
            Record(now - start.Ticks, failed, bytes, now);
        }

        internal void Record(long ticks, bool failed, long bytes = 0, long now = 0)
        {
            _calls++;
            _totalTicks += ticks;
            _bytes += bytes;
            if (ticks > _maxTicks)
            {
                _maxTicks = ticks;
            }
            if (ticks > BRWatchdog.OverrunTicks)
            {
                _overruns++;
            }
            var second = (now == 0 ? Stopwatch.GetTimestamp() : now) / Stopwatch.Frequency;
            var i = (int)(second % WindowSeconds);
            if (_bucketSecond[i] != second)
            {
                _bucketSecond[i] = second;
                _bucketTicks[i] = 0;
                _bucketMax[i] = 0;
                _bucketBytes[i] = 0;
                _bucketCalls[i] = 0;
            }
            _bucketTicks[i] += ticks;
            _bucketBytes[i] += bytes;
            _bucketCalls[i]++;
            if (ticks > _bucketMax[i])
            {
                _bucketMax[i] = ticks;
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

        /// <summary>Sums the last <see cref="WindowSeconds"/> seconds.</summary>
        public void Recent(out long calls, out double ms, out double maxMs, out long bytes)
        {
            var current = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            long c = 0, t = 0, m = 0, b = 0;
            for (var i = 0; i < WindowSeconds; i++)
            {
                if (current - _bucketSecond[i] >= WindowSeconds)
                {
                    continue;
                }
                c += _bucketCalls[i];
                t += _bucketTicks[i];
                b += _bucketBytes[i];
                if (_bucketMax[i] > m)
                {
                    m = _bucketMax[i];
                }
            }
            calls = c;
            ms = t * 1000.0 / Stopwatch.Frequency;
            maxMs = m * 1000.0 / Stopwatch.Frequency;
            bytes = b;
        }

        /// <summary>Re-enables a suspended subscription.</summary>
        public void Resume()
        {
            _consecutiveFailures = 0;
            Suspended = false;
        }

        /// <summary>Clears every counter (suspension is kept).</summary>
        public void Reset()
        {
            _calls = _totalTicks = _maxTicks = _bytes = _failures = _overruns = 0;
            _consecutiveFailures = 0;
            Array.Clear(_bucketSecond, 0, WindowSeconds);
            Array.Clear(_bucketTicks, 0, WindowSeconds);
            Array.Clear(_bucketMax, 0, WindowSeconds);
            Array.Clear(_bucketBytes, 0, WindowSeconds);
            Array.Clear(_bucketCalls, 0, WindowSeconds);
        }
    }
}
