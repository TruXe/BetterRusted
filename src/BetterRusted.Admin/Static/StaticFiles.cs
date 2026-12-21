using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BetterRusted.Admin.Http;

namespace BetterRusted.Admin.Static
{
    /// <summary>Serves the frontend from embedded resources, so the panel cannot be altered by files on disk.</summary>
    internal sealed class StaticFiles
    {
        private const string Prefix = "BetterRusted.wwwroot.";
        private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".svg"] = "image/svg+xml",
            [".png"] = "image/png",
            [".ico"] = "image/x-icon",
            [".woff2"] = "font/woff2"
        };

        private readonly Dictionary<string, (byte[] Body, string Type, string ETag)> _files =
            new Dictionary<string, (byte[], string, string)>(StringComparer.Ordinal);

        public StaticFiles(Assembly assembly)
        {
            foreach (var name in assembly.GetManifestResourceNames())
            {
                if (!name.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    continue;
                }
                var file = name.Substring(Prefix.Length).Replace('\\', '/');
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var bytes = ms.ToArray();
                using var sha = SHA256.Create();
                var etag = "\"" + BitConverter.ToString(sha.ComputeHash(bytes), 0, 12).Replace("-", string.Empty).ToLowerInvariant() + "\"";
                _files["/" + file] = (bytes, Types.TryGetValue(Path.GetExtension(file), out var t) ? t : "application/octet-stream", etag);
            }
        }

        public int Count => _files.Count;

        /// <summary>Returns the file for a path; unknown paths without an extension get index.html (client-side routes).</summary>
        public HttpResponse? Serve(HttpRequest request)
        {
            if (request.Method != "GET" && request.Method != "HEAD")
            {
                return HttpResponse.Error(405, "method_not_allowed", "Method not allowed");
            }
            var path = request.Path == "/" ? "/index.html" : request.Path;
            if (!_files.TryGetValue(path, out var f))
            {
                if (Path.HasExtension(path) || !_files.TryGetValue("/index.html", out f))
                {
                    return null;
                }
                path = "/index.html";
            }
            var cache = path == "/index.html" ? "no-cache" : "private, max-age=300";
            if (request.Header("If-None-Match") == f.ETag)
            {
                return new HttpResponse { Status = 304 }.With("ETag", f.ETag).With("Cache-Control", cache);
            }
            return new HttpResponse { Body = f.Body }
                .With("Content-Type", f.Type).With("ETag", f.ETag).With("Cache-Control", cache);
        }
    }
}
