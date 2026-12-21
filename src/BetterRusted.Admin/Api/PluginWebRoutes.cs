using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>
    /// Exposes plugin endpoints under /api/ext/&lt;plugin&gt;/. Each endpoint goes through the same router pipeline as built-in
    /// routes, so session, role, CSRF and audit rules apply unchanged.
    /// </summary>
    internal sealed class PluginWebRoutes : IBRWebRoutes
    {
        private static readonly Regex PathPattern = new Regex("^(/[a-z0-9_-]{1,40}){1,6}$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Methods = new HashSet<string> { "GET", "POST", "PUT", "DELETE" };
        private readonly ApiRouter _router;

        public PluginWebRoutes(ApiRouter router) => _router = router;

        public IDisposable Register(IBRPluginOwner owner, string method, string path, BRAdminRole minimumRole, BRWebHandler handler)
        {
            method = (method ?? string.Empty).ToUpperInvariant();
            if (!Methods.Contains(method))
            {
                throw new ArgumentException("Unsupported method " + method);
            }
            if (path == null || !PathPattern.IsMatch(path))
            {
                throw new ArgumentException("Plugin route paths are lowercase segments such as /stats");
            }
            var prefix = "/api/ext/" + owner.Name.ToLowerInvariant();
            var pattern = prefix + path;
            Func<ApiContext, Task<object?>> wrapped = async ctx =>
            {
                var body = ctx.Request.Body.Length > 0 ? ctx.Body() : null;
                var request = new BRWebRequest(method, path, ctx.Request.Query, body, ctx.User.Username, ctx.User.Role);
                try
                {
                    var result = await handler(request).ConfigureAwait(false);
                    if (method != "GET")
                    {
                        ctx.AuditTarget = owner.Name + path;
                    }
                    return result;
                }
                catch (ApiException)
                {
                    throw;
                }
                catch (ArgumentException ex)
                {
                    throw ApiException.BadRequest(ex.Message);
                }
                catch (Exception ex)
                {
                    BRLog.Error(owner.Name, "Admin endpoint " + method + " " + path + " failed", ex);
                    throw new ApiException(500, "plugin_error", "The plugin endpoint failed; see the console log");
                }
            };
            var route = method == "GET"
                ? new ApiRoute("GET", pattern, minimumRole, null, wrapped)
                : new ApiRoute(method, pattern, minimumRole, "plugin.endpoint", wrapped);
            _router.AddOwned(route, owner);
            return new Registration(_router, route);
        }

        public int RemoveAll(IBRPluginOwner owner) => _router.RemoveOwned(owner);

        private sealed class Registration : IDisposable
        {
            private readonly ApiRouter _router;
            private ApiRoute? _route;

            public Registration(ApiRouter router, ApiRoute route)
            {
                _router = router;
                _route = route;
            }

            public void Dispose()
            {
                var r = _route;
                _route = null;
                if (r != null)
                {
                    _router.RemoveRoute(r);
                }
            }
        }
    }
}
