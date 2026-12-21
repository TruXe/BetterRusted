using System;
using System.Collections.Generic;

namespace BetterRusted.Admin.Auth
{
    /// <summary>Per-IP failed-login limiter: too many failures in a window block the address for a while.</summary>
    public sealed class LoginRateLimiter
    {
        private readonly int _maxFailures;
        private readonly TimeSpan _window;
        private readonly TimeSpan _block;
        private readonly Func<DateTime> _clock;
        private readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);
        private readonly object _gate = new object();

        /// <summary>Creates a limiter (defaults: 10 failures in 15 minutes block for 15 minutes).</summary>
        public LoginRateLimiter(int maxFailures = 10, TimeSpan? window = null, TimeSpan? block = null, Func<DateTime>? clock = null)
        {
            _maxFailures = maxFailures;
            _window = window ?? TimeSpan.FromMinutes(15);
            _block = block ?? TimeSpan.FromMinutes(15);
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>True when the address is currently blocked.</summary>
        public bool IsBlocked(string ip)
        {
            lock (_gate)
            {
                return _states.TryGetValue(ip, out var s) && s.BlockedUntil > _clock();
            }
        }

        /// <summary>Records a failure; returns true when this failure triggered a block.</summary>
        public bool RecordFailure(string ip)
        {
            lock (_gate)
            {
                var now = _clock();
                if (!_states.TryGetValue(ip, out var s))
                {
                    s = new State();
                    _states[ip] = s;
                }
                while (s.Failures.Count > 0 && now - s.Failures.Peek() > _window)
                {
                    s.Failures.Dequeue();
                }
                s.Failures.Enqueue(now);
                if (s.Failures.Count >= _maxFailures)
                {
                    s.BlockedUntil = now + _block;
                    s.Failures.Clear();
                    return true;
                }
                Prune(now);
                return false;
            }
        }

        /// <summary>Clears failures after a successful login.</summary>
        public void RecordSuccess(string ip)
        {
            lock (_gate)
            {
                _states.Remove(ip);
            }
        }

        private void Prune(DateTime now)
        {
            if (_states.Count < 10000)
            {
                return;
            }
            var stale = new List<string>();
            foreach (var kv in _states)
            {
                if (kv.Value.BlockedUntil < now && (kv.Value.Failures.Count == 0 || now - kv.Value.Failures.Peek() > _window))
                {
                    stale.Add(kv.Key);
                }
            }
            foreach (var k in stale)
            {
                _states.Remove(k);
            }
        }

        private sealed class State
        {
            public Queue<DateTime> Failures { get; } = new Queue<DateTime>();

            public DateTime BlockedUntil { get; set; }
        }
    }
}
