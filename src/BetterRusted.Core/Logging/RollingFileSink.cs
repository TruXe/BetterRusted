using System;
using System.IO;
using System.Text;

namespace BetterRusted.Logging
{
    /// <summary>Writes log entries to daily files, rolling over when a file exceeds a size limit.</summary>
    internal sealed class RollingFileSink : IBRLogSink, IDisposable
    {
        private readonly string _directory;
        private readonly long _maxBytes;
        private readonly int _retainDays;
        private StreamWriter? _writer;
        private string _currentDate = string.Empty;
        private int _part;

        public RollingFileSink(string directory, long maxBytes = 20 * 1024 * 1024, int retainDays = 14)
        {
            _directory = directory;
            _maxBytes = maxBytes;
            _retainDays = retainDays;
            Directory.CreateDirectory(directory);
        }

        public void Write(BRLogEntry entry)
        {
            var date = entry.TimestampUtc.ToString("yyyy-MM-dd");
            if (_writer == null || date != _currentDate || _writer.BaseStream.Length > _maxBytes)
            {
                Open(date);
            }
            _writer!.WriteLine(entry.ToString());
            _writer.Flush();
        }

        private void Open(string date)
        {
            _writer?.Dispose();
            if (date != _currentDate)
            {
                _part = 0;
                _currentDate = date;
                Cleanup();
            }
            else
            {
                _part++;
            }
            var name = _part == 0 ? "betterrusted-" + date + ".log" : "betterrusted-" + date + "." + _part + ".log";
            var stream = new FileStream(Path.Combine(_directory, name), FileMode.Append, FileAccess.Write, FileShare.Read);
            _writer = new StreamWriter(stream, new UTF8Encoding(false));
        }

        private void Cleanup()
        {
            var cutoff = DateTime.UtcNow.AddDays(-_retainDays);
            foreach (var file in Directory.GetFiles(_directory, "betterrusted-*.log"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }

        public void Dispose() => _writer?.Dispose();
    }
}
