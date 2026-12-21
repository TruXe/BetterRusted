using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BetterRusted.Logging;

namespace BetterRusted.Plugins
{
    /// <summary>
    /// Polls a plugin directory once per second and reports files whose size or timestamp stopped changing for the debounce
    /// period. Polling is used instead of FileSystemWatcher because Mono's inotify backend drops events under load and is
    /// unreliable on network and container filesystems.
    /// </summary>
    public sealed class PluginWatcher : IDisposable
    {
        private readonly string _directory;
        private readonly string[] _patterns;
        private readonly TimeSpan _debounce;
        private readonly Action<string, bool> _onChanged;
        private readonly Dictionary<string, Stamp> _known = new Dictionary<string, Stamp>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _pending = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Timer _timer;
        private int _running;

        /// <summary>Starts watching.</summary>
        /// <param name="directory">Directory to watch (non-recursive).</param>
        /// <param name="patterns">Search patterns such as *.cs.</param>
        /// <param name="debounce">Quiet period before a change is reported.</param>
        /// <param name="onChanged">Called on the timer thread with (path, deleted).</param>
        public PluginWatcher(string directory, string[] patterns, TimeSpan debounce, Action<string, bool> onChanged)
        {
            _directory = directory;
            _patterns = patterns;
            _debounce = debounce;
            _onChanged = onChanged;
            foreach (var f in Enumerate())
            {
                _known[f] = Stamp.Of(f);
            }
            _timer = new Timer(_ => Poll(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>Stops watching.</summary>
        public void Dispose() => _timer.Dispose();

        private IEnumerable<string> Enumerate()
        {
            if (!Directory.Exists(_directory))
            {
                yield break;
            }
            foreach (var p in _patterns)
            {
                foreach (var f in Directory.GetFiles(_directory, p, SearchOption.TopDirectoryOnly))
                {
                    yield return f;
                }
            }
        }

        private void Poll()
        {
            if (Interlocked.Exchange(ref _running, 1) == 1)
            {
                return;
            }
            try
            {
                var now = DateTime.UtcNow;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var f in Enumerate())
                {
                    seen.Add(f);
                    var stamp = Stamp.Of(f);
                    if (!_known.TryGetValue(f, out var old) || !old.Equals(stamp))
                    {
                        _known[f] = stamp;
                        _pending[f] = now;
                    }
                }
                foreach (var gone in new List<string>(_known.Keys))
                {
                    if (!seen.Contains(gone))
                    {
                        _known.Remove(gone);
                        _pending.Remove(gone);
                        Report(gone, true);
                    }
                }
                foreach (var kv in new List<KeyValuePair<string, DateTime>>(_pending))
                {
                    if (now - kv.Value >= _debounce)
                    {
                        _pending.Remove(kv.Key);
                        Report(kv.Key, false);
                    }
                }
            }
            catch (Exception ex)
            {
                BRLog.Error("PluginWatcher", "Polling " + _directory + " failed", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }

        private void Report(string path, bool deleted)
        {
            try
            {
                _onChanged(path, deleted);
            }
            catch (Exception ex)
            {
                BRLog.Error("PluginWatcher", "Change handler failed for " + path, ex);
            }
        }

        private readonly struct Stamp : IEquatable<Stamp>
        {
            private readonly long _ticks;
            private readonly long _length;

            private Stamp(long ticks, long length)
            {
                _ticks = ticks;
                _length = length;
            }

            public static Stamp Of(string path)
            {
                var fi = new FileInfo(path);
                return fi.Exists ? new Stamp(fi.LastWriteTimeUtc.Ticks, fi.Length) : default;
            }

            public bool Equals(Stamp other) => _ticks == other._ticks && _length == other._length;

            public override bool Equals(object? obj) => obj is Stamp s && Equals(s);

            public override int GetHashCode() => _ticks.GetHashCode() ^ _length.GetHashCode();
        }
    }
}
