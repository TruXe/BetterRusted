using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Json;

namespace BetterRusted.Admin.Http
{
    /// <summary>A buffered response.</summary>
    public sealed class HttpResponse
    {
        private static readonly Dictionary<int, string> Reasons = new Dictionary<int, string>
        {
            [200] = "OK", [204] = "No Content", [304] = "Not Modified", [400] = "Bad Request", [401] = "Unauthorized", [403] = "Forbidden",
            [404] = "Not Found", [405] = "Method Not Allowed", [409] = "Conflict", [411] = "Length Required", [413] = "Payload Too Large",
            [414] = "URI Too Long", [415] = "Unsupported Media Type", [429] = "Too Many Requests", [431] = "Request Header Fields Too Large",
            [500] = "Internal Server Error", [501] = "Not Implemented", [503] = "Service Unavailable"
        };

        /// <summary>Status code.</summary>
        public int Status { get; set; } = 200;

        /// <summary>Headers to send.</summary>
        public List<KeyValuePair<string, string>> Headers { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>Body.</summary>
        public byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>When set, the server hands the open stream to this callback instead of writing <see cref="Body"/> (SSE).</summary>
        public Func<Stream, CancellationToken, Task>? Stream { get; set; }

        /// <summary>Adds a header.</summary>
        public HttpResponse With(string name, string value)
        {
            Headers.Add(new KeyValuePair<string, string>(name, value));
            return this;
        }

        /// <summary>JSON response.</summary>
        public static HttpResponse Json(int status, object? value)
        {
            var r = new HttpResponse { Status = status, Body = Encoding.UTF8.GetBytes(BRJson.Serialize(value)) };
            return r.With("Content-Type", "application/json; charset=utf-8").With("Cache-Control", "no-store");
        }

        /// <summary>JSON error response with a machine-readable code.</summary>
        public static HttpResponse Error(int status, string code, string message) =>
            Json(status, new JsonObject { ["error"] = code, ["message"] = message });

        /// <summary>Serializes the status line and headers. Security headers are added here so no response can miss them.</summary>
        internal byte[] HeaderBytes(bool keepAlive, bool tls)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(Status).Append(' ').Append(Reasons.TryGetValue(Status, out var reason) ? reason : "Status").Append("\r\n");
            foreach (var h in Headers)
            {
                if (h.Key.IndexOfAny(new[] { '\r', '\n' }) >= 0 || h.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                {
                    throw new InvalidOperationException("Header injection blocked");
                }
                sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            }
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("X-Frame-Options: DENY\r\n");
            sb.Append("Referrer-Policy: no-referrer\r\n");
            sb.Append("Cross-Origin-Opener-Policy: same-origin\r\n");
            sb.Append("Cross-Origin-Resource-Policy: same-origin\r\n");
            sb.Append("Permissions-Policy: camera=(), microphone=(), geolocation=()\r\n");
            sb.Append("Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; ")
              .Append("font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'\r\n");
            if (tls)
            {
                sb.Append("Strict-Transport-Security: max-age=31536000\r\n");
            }
            if (Stream == null)
            {
                sb.Append("Content-Length: ").Append(Body.Length).Append("\r\n");
                sb.Append(keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n");
            }
            else
            {
                sb.Append("Connection: close\r\n");
            }
            sb.Append("\r\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }
    }
}
