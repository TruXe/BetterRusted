using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Data;
using BetterRusted.Game;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Threading;

namespace BetterRusted.Admin.Live
{
    /// <summary>Samples server stats on the main thread at a fixed interval; keeps a memory ring and queues rows for MySQL.</summary>
    public sealed class MetricsSampler : IDisposable
    {
        private const int RingSize = 360;
        private readonly BRDataLayer _data;
        private readonly LinkedList<JsonObject> _ring = new LinkedList<JsonObject>();
        private readonly object _gate = new object();
        private readonly Timer _timer;
        private int _busy;

        /// <summary>Starts sampling every <paramref name="intervalSeconds"/>.</summary>
        public MetricsSampler(BRDataLayer data, int intervalSeconds)
        {
            _data = data;
            _timer = new Timer(_ => Sample(), null, TimeSpan.FromSeconds(intervalSeconds), TimeSpan.FromSeconds(intervalSeconds));
        }

        /// <summary>Latest stats, or null before the first sample.</summary>
        public BRServerStats? Latest { get; private set; }

        /// <summary>Changes the interval.</summary>
        public void SetInterval(int seconds) => _timer.Change(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds));

        /// <summary>Samples kept in memory, oldest first.</summary>
        public List<object?> History()
        {
            lock (_gate)
            {
                return new List<object?>(_ring);
            }
        }

        /// <inheritdoc />
        public void Dispose() => _timer.Dispose();

        private void Sample()
        {
            if (!BRServices.GameAttached || Interlocked.Exchange(ref _busy, 1) == 1)
            {
                return;
            }
            Task.Run(async () =>
            {
                try
                {
                    var task = MainThread.Run(() => BRServices.Game.GetStats());
                    if (await Task.WhenAny(task, Task.Delay(5000)).ConfigureAwait(false) != task)
                    {
                        task.Observe();
                        BRLog.Warning("Metrics", "Main thread did not answer within 5 s; sample skipped");
                        return;
                    }
                    var s = await task.ConfigureAwait(false);
                    Latest = s;
                    var point = new JsonObject
                    {
                        ["t"] = DateTime.UtcNow,
                        ["fps"] = Math.Round(s.Fps, 1),
                        ["entities"] = s.Entities,
                        ["players"] = s.Players,
                        ["memory_mb"] = s.ProcessMemoryBytes / (1024 * 1024)
                    };
                    lock (_gate)
                    {
                        _ring.AddLast(point);
                        if (_ring.Count > RingSize)
                        {
                            _ring.RemoveFirst();
                        }
                    }
                    _data.RecordMetric(s.Fps, s.Entities, s.Players, s.ProcessMemoryBytes);
                }
                catch (Exception ex)
                {
                    BRLog.Error("Metrics", "Sampling failed", ex);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            });
        }
    }
}
