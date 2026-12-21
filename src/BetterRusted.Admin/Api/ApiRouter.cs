using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Http;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Data.Repositories;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>Error with an HTTP status and a machine-readable code, shown to the admin.</summary>
    public sealed class ApiException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public ApiException(int status, string code, string message) : base(message)
        {
            Status = status;
            Code = code;
        }

        /// <summary>HTTP status.</summary>
        public int Status { get; }

        /// <summary>Error code.</summary>
        public string Code { get; }

        /// <summary>400 bad_request.</summary>
        public static ApiException BadRequest(string message) => new ApiException(400, "bad_request", message);

        /// <summary>404 not_found.</summary>
        public static ApiException NotFound(string message) => new ApiException(404, "not_found", message);
    }

    /// <summary>Per-request state passed to handlers.</summary>
    public sealed class ApiContext
    {
        private JsonObject? _body;

        internal ApiContext(HttpRequest request, Dictionary<string, string> routeValues, BRAdminSession? session)
        {
            Request = request;
            RouteValues = routeValues;
            Session = session;
        }

        /// <summary>The request.</summary>
        public HttpRequest Request { get; }

        /// <summary>Values captured from {placeholders}.</summary>
        public Dictionary<string, string> RouteValues { get; }

        /// <summary>Authenticated session, or null on public routes.</summary>
        public BRAdminSession? Session { get; }

        /// <summary>Authenticated user (throws on public routes).</summary>
        public BRAdminUser User => Session?.User ?? throw new ApiException(401, "unauthenticated", "Login required");

        /// <summary>Audit target; set by handlers of mutating routes.</summary>
        public string AuditTarget { get; set; } = string.Empty;

        /// <summary>Audit payload; password fields must never be put here.</summary>
        public JsonObject? AuditPayload { get; set; }

        /// <summary>Extra response headers (Set-Cookie).</summary>
        public List<KeyValuePair<string, string>> ResponseHeaders { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>Route value by name.</summary>
        public string Route(string name) => RouteValues.TryGetValue(name, out var v) ? v : throw ApiException.BadRequest("Missing " + name);

        /// <summary>Route value parsed as SteamID.</summary>
        public ulong SteamIdRoute(string name = "id") =>
            ulong.TryParse(Route(name), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : throw ApiException.BadRequest("Invalid SteamID");

        /// <summary>Route value parsed as a positive integer id.</summary>
        public long IdRoute(string name = "id") =>
            long.TryParse(Route(name), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : throw ApiException.BadRequest("Invalid id");

        /// <summary>Query string value or null.</summary>
        public string? Query(string name) => Request.Query.TryGetValue(name, out var v) && v.Length > 0 ? v : null;

        /// <summary>Optional SteamID from the query string.</summary>
        public ulong? QuerySteamId(string name)
        {
            var v = Query(name);
            if (v == null)
            {
                return null;
            }
            return ulong.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : throw ApiException.BadRequest("Invalid " + name);
        }

        /// <summary>Optional UTC timestamp from the query string (ISO 8601).</summary>
        public DateTime? QueryTime(string name)
        {
            var v = Query(name);
            if (v == null)
            {
                return null;
            }
            return DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t
                : throw ApiException.BadRequest("Invalid " + name);
        }

        /// <summary>Page size (1-200, default 50).</summary>
        public int PageSize => Math.Max(1, Math.Min(200, int.TryParse(Query("size"), out var s) ? s : 50));

        /// <summary>1-based page number.</summary>
        public int Page => Math.Max(1, int.TryParse(Query("page"), out var p) ? p : 1);

        /// <summary>Row offset for <see cref="Page"/>.</summary>
        public int Offset => (int)Math.Min(int.MaxValue, (long)(Page - 1) * PageSize);

        /// <summary>Parsed JSON body; requires Content-Type application/json.</summary>
        public JsonObject Body()
        {
            if (_body != null)
            {
                return _body;
            }
            var ct = Request.Header("Content-Type") ?? string.Empty;
            if (!ct.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(415, "unsupported_media_type", "Content-Type must be application/json");
            }
            try
            {
                _body = BRJson.ParseObject(Encoding.UTF8.GetString(Request.Body));
            }
            catch (JsonParseException ex)
            {
                throw ApiException.BadRequest("Invalid JSON: " + ex.Message);
            }
            return _body;
        }

        /// <summary>Required string field (trimmed, 1..max chars).</summary>
        public string RequiredString(string field, int max)
        {
            var s = Body().GetString(field)?.Trim();
            if (string.IsNullOrEmpty(s) || s!.Length > max)
            {
                throw ApiException.BadRequest(field + " is required (max " + max + " characters)");
            }
            return s;
        }

        /// <summary>Optional string field (max chars).</summary>
        public string OptionalString(string field, int max, string fallback = "")
        {
            var s = Body().GetString(field)?.Trim() ?? fallback;
            if (s.Length > max)
            {
                throw ApiException.BadRequest(field + " must be at most " + max + " characters");
            }
            return s;
        }

        /// <summary>A paged JSON result.</summary>
        public JsonObject Paged(List<object?> rows, long total) => new JsonObject
        {
            ["items"] = rows,
            ["total"] = total,
            ["page"] = Page,
            ["size"] = PageSize
        };
    }

    /// <summary>One endpoint.</summary>
    public sealed class ApiRoute
    {
        internal ApiRoute(string method, string pattern, BRAdminRole? minRole, string? auditAction, Func<ApiContext, Task<object?>> handler)
        {
            Method = method;
            Pattern = pattern;
            Segments = pattern.Trim('/').Split('/');
            MinRole = minRole;
            AuditAction = auditAction;
            Handler = handler;
        }

        /// <summary>HTTP method.</summary>
        public string Method { get; }

        /// <summary>Path pattern with {name} and trailing {*rest}.</summary>
        public string Pattern { get; }

        internal string[] Segments { get; }

        /// <summary>Minimum role; null means public (no session).</summary>
        public BRAdminRole? MinRole { get; }

        /// <summary>Audit action recorded after success. Required for every non-GET authenticated route.</summary>
        public string? AuditAction { get; }

        /// <summary>Reachable while the user must change the password.</summary>
        public bool AllowDuringPasswordChange { get; internal set; }

        internal Func<ApiContext, Task<object?>> Handler { get; }

        internal object? Owner { get; set; }

        internal Dictionary<string, string>? Match(string path)
        {
            var parts = path.Trim('/').Split('/');
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < Segments.Length; i++)
            {
                var seg = Segments[i];
                if (seg.StartsWith("{*", StringComparison.Ordinal))
                {
                    values[seg.Substring(2, seg.Length - 3)] = "/" + string.Join("/", parts, i, parts.Length - i);
                    return values;
                }
                if (i >= parts.Length)
                {
                    return null;
                }
                if (seg.StartsWith("{", StringComparison.Ordinal))
                {
                    if (parts[i].Length == 0)
                    {
                        return null;
                    }
                    values[seg.Substring(1, seg.Length - 2)] = parts[i];
                }
                else if (!string.Equals(seg, parts[i], StringComparison.Ordinal))
                {
                    return null;
                }
            }
            return parts.Length == Segments.Length ? values : null;
        }
    }

    /// <summary>
    /// Route table and the security pipeline every API request passes: session, forced password change, role, CSRF and origin
    /// checks, then the handler, then the audit entry for mutations.
    /// </summary>
    public sealed class ApiRouter
    {
        /// <summary>CSRF header name.</summary>
        public const string CsrfHeader = "X-BR-CSRF";

        private readonly object _gate = new object();
        private List<ApiRoute> _routes = new List<ApiRoute>();
        private readonly AdminAuth _auth;
        private readonly HistoryRepository _history;
        private readonly BRDatabase _db;
        private readonly bool _tls;

        /// <summary>Creates the router.</summary>
        public ApiRouter(AdminAuth auth, HistoryRepository history, BRDatabase db, bool tls)
        {
            _auth = auth;
            _history = history;
            _db = db;
            _tls = tls;
        }

        /// <summary>Snapshot of routes.</summary>
        public IReadOnlyList<ApiRoute> Routes => _routes;

        /// <summary>Registers a public endpoint (no session).</summary>
        public ApiRoute Public(string method, string pattern, Func<ApiContext, Task<object?>> handler) => Add(new ApiRoute(method, pattern, null, null, handler));

        /// <summary>Registers a read endpoint.</summary>
        public ApiRoute Get(string pattern, BRAdminRole minRole, Func<ApiContext, Task<object?>> handler) => Add(new ApiRoute("GET", pattern, minRole, null, handler));

        /// <summary>Registers a mutating endpoint; <paramref name="auditAction"/> is mandatory.</summary>
        public ApiRoute Mutate(string method, string pattern, BRAdminRole minRole, string auditAction, Func<ApiContext, Task<object?>> handler)
        {
            if (method == "GET" || string.IsNullOrEmpty(auditAction))
            {
                throw new ArgumentException("Mutating routes need a non-GET method and an audit action");
            }
            return Add(new ApiRoute(method, pattern, minRole, auditAction, handler));
        }

        /// <summary>Removes routes registered with a given owner tag.</summary>
        public int RemoveOwned(object owner)
        {
            lock (_gate)
            {
                var before = _routes.Count;
                _routes = _routes.FindAll(r => !ReferenceEquals(r.Owner, owner));
                return before - _routes.Count;
            }
        }

        internal void RemoveRoute(ApiRoute route)
        {
            lock (_gate)
            {
                _routes = _routes.FindAll(r => !ReferenceEquals(r, route));
            }
        }

        internal ApiRoute AddOwned(ApiRoute route, object owner)
        {
            route.Owner = owner;
            return Add(route);
        }

        /// <summary>Dispatches an /api request.</summary>
        public async Task<HttpResponse> HandleAsync(HttpRequest request)
        {
            ApiRoute? route = null;
            Dictionary<string, string>? values = null;
            var methodMismatch = false;
            foreach (var r in _routes)
            {
                var m = r.Match(request.Path);
                if (m == null)
                {
                    continue;
                }
                if (r.Method != request.Method && !(r.Method == "GET" && request.Method == "HEAD"))
                {
                    methodMismatch = true;
                    continue;
                }
                route = r;
                values = m;
                break;
            }
            if (route == null)
            {
                return methodMismatch
                    ? HttpResponse.Error(405, "method_not_allowed", "Method not allowed")
                    : HttpResponse.Error(404, "not_found", "No such endpoint");
            }

            BRAdminSession? session = null;
            if (route.MinRole != null)
            {
                if (!_db.IsOnline)
                {
                    return HttpResponse.Error(503, "database_offline", "The database is offline; the admin panel is read-only until it returns");
                }
                try
                {
                    session = await _auth.AuthenticateAsync(request.Cookie(AdminAuth.CookieName)).ConfigureAwait(false);
                }
                catch (BRDataUnavailableException)
                {
                    return HttpResponse.Error(503, "database_offline", "The database is offline");
                }
                if (session == null)
                {
                    return HttpResponse.Error(401, "unauthenticated", "Login required");
                }
                if (session.User.MustChangePassword && !route.AllowDuringPasswordChange)
                {
                    return HttpResponse.Error(403, "password_change_required", "Change your password before continuing");
                }
                if (session.User.Role < route.MinRole.Value)
                {
                    return HttpResponse.Error(403, "forbidden", "Requires role " + route.MinRole.Value.ToString().ToLowerInvariant());
                }
            }

            if (request.Method != "GET" && request.Method != "HEAD")
            {
                if (!OriginAllowed(request))
                {
                    return HttpResponse.Error(403, "bad_origin", "Cross-origin request rejected");
                }
                if (session != null && !AdminAuth.FixedTimeEquals(request.Header(CsrfHeader), session.CsrfToken))
                {
                    return HttpResponse.Error(403, "csrf", "Missing or invalid CSRF token");
                }
            }

            var ctx = new ApiContext(request, values!, session);
            object? result;
            try
            {
                result = await route.Handler(ctx).ConfigureAwait(false);
            }
            catch (ApiException ex)
            {
                return WithHeaders(HttpResponse.Error(ex.Status, ex.Code, ex.Message), ctx);
            }
            catch (BRDataUnavailableException)
            {
                return HttpResponse.Error(503, "database_offline", "The database is offline");
            }
            catch (ArgumentException ex)
            {
                return HttpResponse.Error(400, "bad_request", ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return HttpResponse.Error(409, "conflict", ex.Message);
            }

            if (route.AuditAction != null && session != null)
            {
                try
                {
                    await _history.AuditAsync(session.User.Id, session.User.Username, request.RemoteIp, route.AuditAction, ctx.AuditTarget, ctx.AuditPayload).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    BRLog.Error("Audit", "Action " + route.AuditAction + " by " + session.User.Username + " succeeded but could not be audited", ex);
                }
            }
            if (result is HttpResponse raw)
            {
                return WithHeaders(raw, ctx);
            }
            return WithHeaders(HttpResponse.Json(200, result ?? new JsonObject { ["ok"] = true }), ctx);
        }

        /// <summary>Rejects state-changing requests whose Origin (or Referer) host differs from Host.</summary>
        internal bool OriginAllowed(HttpRequest request)
        {
            var host = request.Header("Host");
            if (string.IsNullOrEmpty(host))
            {
                return false;
            }
            var origin = request.Header("Origin");
            if (origin == null)
            {
                var referer = request.Header("Referer");
                if (referer == null)
                {
                    return true;
                }
                origin = Uri.TryCreate(referer, UriKind.Absolute, out var r) ? r.GetLeftPart(UriPartial.Authority) : "invalid";
            }
            if (origin == "null")
            {
                return false;
            }
            var expected = (_tls ? "https://" : "http://") + host;
            return string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase);
        }

        private ApiRoute Add(ApiRoute route)
        {
            lock (_gate)
            {
                if (_routes.Exists(r => r.Method == route.Method && r.Pattern == route.Pattern))
                {
                    throw new InvalidOperationException("Route already registered: " + route.Method + " " + route.Pattern);
                }
                var next = new List<ApiRoute>(_routes) { route };
                _routes = next;
            }
            return route;
        }

        private static HttpResponse WithHeaders(HttpResponse response, ApiContext ctx)
        {
            foreach (var h in ctx.ResponseHeaders)
            {
                response.Headers.Add(h);
            }
            return response;
        }
    }
}
