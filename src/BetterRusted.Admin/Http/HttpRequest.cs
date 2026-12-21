using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BetterRusted.Admin.Http
{
    /// <summary>A parsed HTTP/1.1 request.</summary>
    public sealed class HttpRequest
    {
        internal HttpRequest(string method, string path, string rawQuery, Dictionary<string, string> query, Dictionary<string, string> headers, byte[] body, bool keepAlive)
        {
            Method = method;
            Path = path;
            RawQuery = rawQuery;
            Query = query;
            Headers = headers;
            Body = body;
            KeepAlive = keepAlive;
        }

        /// <summary>Upper-case method.</summary>
        public string Method { get; }

        /// <summary>Decoded path, always starting with '/'.</summary>
        public string Path { get; }

        /// <summary>Query string without '?'.</summary>
        public string RawQuery { get; }

        /// <summary>Decoded query parameters (last value wins).</summary>
        public Dictionary<string, string> Query { get; }

        /// <summary>Headers, case-insensitive names.</summary>
        public Dictionary<string, string> Headers { get; }

        /// <summary>Raw body.</summary>
        public byte[] Body { get; }

        /// <summary>True when the connection may be reused.</summary>
        public bool KeepAlive { get; }

        /// <summary>Remote IP address (set by the server).</summary>
        public string RemoteIp { get; internal set; } = string.Empty;

        /// <summary>Returns a header value or null.</summary>
        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

        /// <summary>Returns a cookie value or null.</summary>
        public string? Cookie(string name)
        {
            var header = Header("Cookie");
            if (header == null)
            {
                return null;
            }
            foreach (var part in header.Split(';'))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }
                if (part.Substring(0, eq).Trim() == name)
                {
                    return part.Substring(eq + 1).Trim();
                }
            }
            return null;
        }
    }

    /// <summary>Limits applied while parsing.</summary>
    public sealed class HttpLimits
    {
        /// <summary>Maximum request line bytes.</summary>
        public int MaxRequestLine { get; set; } = 8 * 1024;

        /// <summary>Maximum total header bytes including the request line.</summary>
        public int MaxHeaderBytes { get; set; } = 32 * 1024;

        /// <summary>Maximum header count.</summary>
        public int MaxHeaders { get; set; } = 64;

        /// <summary>Maximum body bytes.</summary>
        public int MaxBody { get; set; } = 4 * 1024 * 1024;
    }

    /// <summary>Parse failure carrying the status to answer with.</summary>
    public sealed class HttpParseException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public HttpParseException(int status, string message) : base(message)
        {
            Status = status;
        }

        /// <summary>HTTP status code.</summary>
        public int Status { get; }
    }

    /// <summary>Reads requests from a connection stream, keeping leftover bytes for pipelined requests.</summary>
    public sealed class HttpRequestReader
    {
        private static readonly HashSet<string> Methods = new HashSet<string>(StringComparer.Ordinal) { "GET", "HEAD", "POST", "PUT", "DELETE", "PATCH", "OPTIONS" };
        private readonly Stream _stream;
        private readonly HttpLimits _limits;
        private readonly byte[] _buffer;
        private int _start;
        private int _end;

        /// <summary>Creates a reader over a connection stream.</summary>
        public HttpRequestReader(Stream stream, HttpLimits limits)
        {
            _stream = stream;
            _limits = limits;
            _buffer = new byte[limits.MaxHeaderBytes + 1];
        }

        /// <summary>Reads the next request. Returns null when the peer closed the connection cleanly between requests.</summary>
        public async Task<HttpRequest?> ReadAsync(CancellationToken ct)
        {
            var headerEnd = -1;
            while (true)
            {
                headerEnd = IndexOfHeaderEnd();
                if (headerEnd >= 0)
                {
                    break;
                }
                if (_end - _start >= _limits.MaxHeaderBytes)
                {
                    throw new HttpParseException(431, "Request headers too large");
                }
                Compact();
                var n = await _stream.ReadAsync(_buffer, _end, _buffer.Length - _end, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    if (_end == _start)
                    {
                        return null;
                    }
                    throw new HttpParseException(400, "Connection closed mid-request");
                }
                _end += n;
            }

            var headerText = Encoding.ASCII.GetString(_buffer, _start, headerEnd - _start);
            _start = headerEnd + 4;
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var requestLine = lines[0];
            if (requestLine.Length > _limits.MaxRequestLine)
            {
                throw new HttpParseException(414, "Request line too long");
            }
            var parts = requestLine.Split(' ');
            if (parts.Length != 3 || !Methods.Contains(parts[0]) || (parts[2] != "HTTP/1.1" && parts[2] != "HTTP/1.0"))
            {
                throw new HttpParseException(400, "Malformed request line");
            }
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (lines.Length - 1 > _limits.MaxHeaders)
            {
                throw new HttpParseException(431, "Too many headers");
            }
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var colon = line.IndexOf(':');
                if (colon <= 0 || line[0] == ' ' || line[0] == '\t')
                {
                    throw new HttpParseException(400, "Malformed header");
                }
                var name = line.Substring(0, colon);
                if (name.IndexOf(' ') >= 0)
                {
                    throw new HttpParseException(400, "Malformed header name");
                }
                var value = line.Substring(colon + 1).Trim();
                if (headers.ContainsKey(name))
                {
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new HttpParseException(400, "Duplicate " + name);
                    }
                    headers[name] = headers[name] + ", " + value;
                }
                else
                {
                    headers[name] = value;
                }
            }
            if (headers.ContainsKey("Transfer-Encoding"))
            {
                throw new HttpParseException(501, "Chunked request bodies are not supported");
            }
            var length = 0;
            if (headers.TryGetValue("Content-Length", out var cl))
            {
                if (!int.TryParse(cl, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out length) || length < 0)
                {
                    throw new HttpParseException(400, "Invalid Content-Length");
                }
                if (length > _limits.MaxBody)
                {
                    throw new HttpParseException(413, "Request body too large");
                }
            }
            var body = new byte[length];
            var have = Math.Min(length, _end - _start);
            Buffer.BlockCopy(_buffer, _start, body, 0, have);
            _start += have;
            while (have < length)
            {
                var n = await _stream.ReadAsync(body, have, length - have, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new HttpParseException(400, "Connection closed mid-body");
                }
                have += n;
            }

            var target = parts[1];
            if (!target.StartsWith("/", StringComparison.Ordinal))
            {
                throw new HttpParseException(400, "Only origin-form request targets are accepted");
            }
            var q = target.IndexOf('?');
            var rawPath = q < 0 ? target : target.Substring(0, q);
            var rawQuery = q < 0 ? string.Empty : target.Substring(q + 1);
            var path = DecodePath(rawPath);
            var keepAlive = parts[2] == "HTTP/1.1"
                ? !string.Equals(Header(headers, "Connection"), "close", StringComparison.OrdinalIgnoreCase)
                : string.Equals(Header(headers, "Connection"), "keep-alive", StringComparison.OrdinalIgnoreCase);
            return new HttpRequest(parts[0], path, rawQuery, ParseQuery(rawQuery), headers, body, keepAlive);
        }

        /// <summary>Parses an application/x-www-form-urlencoded style query.</summary>
        public static Dictionary<string, string> ParseQuery(string raw)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(raw))
            {
                return result;
            }
            foreach (var pair in raw.Split('&'))
            {
                if (pair.Length == 0)
                {
                    continue;
                }
                var eq = pair.IndexOf('=');
                var k = WebUtility.UrlDecode(eq < 0 ? pair : pair.Substring(0, eq));
                var v = eq < 0 ? string.Empty : WebUtility.UrlDecode(pair.Substring(eq + 1));
                result[k] = v;
            }
            return result;
        }

        /// <summary>Percent-decodes a path and rejects traversal, backslashes and control characters.</summary>
        public static string DecodePath(string raw)
        {
            var decoded = Uri.UnescapeDataString(raw);
            foreach (var c in decoded)
            {
                if (c < 0x20 || c == 0x7f || c == '\\')
                {
                    throw new HttpParseException(400, "Invalid character in path");
                }
            }
            foreach (var segment in decoded.Split('/'))
            {
                if (segment == ".." || segment == ".")
                {
                    throw new HttpParseException(400, "Path traversal rejected");
                }
            }
            return decoded;
        }

        private static string? Header(Dictionary<string, string> h, string name) => h.TryGetValue(name, out var v) ? v : null;

        private int IndexOfHeaderEnd()
        {
            for (var i = _start; i + 3 < _end; i++)
            {
                if (_buffer[i] == '\r' && _buffer[i + 1] == '\n' && _buffer[i + 2] == '\r' && _buffer[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        private void Compact()
        {
            if (_start == 0)
            {
                return;
            }
            var len = _end - _start;
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, len);
            _start = 0;
            _end = len;
        }
    }
}
