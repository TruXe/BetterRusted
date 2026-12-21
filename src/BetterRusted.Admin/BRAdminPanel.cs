using System;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Admin.Api;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Http;
using BetterRusted.Admin.Live;
using BetterRusted.Admin.Static;
using BetterRusted.Config;
using BetterRusted.Data;
using BetterRusted.Logging;

namespace BetterRusted.Admin
{
    /// <summary>
    /// Composition root of the admin panel: binds the HTTP listener, builds the API router and serves the embedded frontend.
    /// Every failure is logged and contained; the game server keeps running without the panel.
    /// </summary>
    public sealed class BRAdminPanel : IDisposable
    {
        private const string Tag = "AdminPanel";
        private readonly BRDataLayer _data;
        private readonly FrameworkConfig _config;
        private HttpServer? _server;
        private SseHub? _sse;
        private MetricsSampler? _metrics;
        private Timer? _defaultPasswordNag;
        private ApiRouter? _router;
        private StaticFiles? _static;

        /// <summary>Creates the panel for the data layer and the config the process started with.</summary>
        public BRAdminPanel(BRDataLayer data, FrameworkConfig config)
        {
            _data = data;
            _config = config.Clone();
        }

        /// <summary>True while the listener is bound.</summary>
        public bool Running => _server != null;

        /// <summary>Bound port, or 0.</summary>
        public int Port => _server?.Port ?? 0;

        /// <summary>Starts the panel. Returns false (and logs why) when it is disabled or cannot start.</summary>
        public bool Start()
        {
            if (!_config.AdminEnabled)
            {
                BRLog.Info(Tag, "Admin panel disabled in config (admin.enabled=false)");
                return false;
            }
            try
            {
                X509Certificate2? cert = null;
                if (!string.IsNullOrEmpty(_config.AdminTlsPfxPath))
                {
                    cert = new X509Certificate2(BRServices.Paths.Resolve(_config.AdminTlsPfxPath), _config.AdminTlsPfxPassword,
                        X509KeyStorageFlags.EphemeralKeySet);
                }
                var tls = cert != null;
                var auth = new AdminAuth(_data.Admins, new LoginRateLimiter());
                _sse = new SseHub(auth);
                _metrics = new MetricsSampler(_data, _config.MetricsIntervalSeconds);
                var services = new AdminServices(_data, auth, _sse, _metrics, _config, tls);
                _router = new ApiRouter(auth, _data.History, _data.Database, tls);
                AuthEndpoints.Map(_router, services);
                PlayerEndpoints.Map(_router, services);
                ServerEndpoints.Map(_router, services);
                BRServices.WebRoutes = new PluginWebRoutes(_router);
                _static = new StaticFiles(typeof(BRAdminPanel).Assembly);
                if (_static.Count == 0)
                {
                    BRLog.Warning(Tag, "No embedded frontend files found; only the API is served");
                }

                if (!IPAddress.TryParse(_config.AdminBind, out var address))
                {
                    throw new ArgumentException("admin.bind is not an IP address: " + _config.AdminBind);
                }
                _server = new HttpServer(address, _config.AdminPort, HandleAsync, new HttpLimits(), cert);
                _server.Start();
                BRLog.Info(Tag, "Listening on " + (tls ? "https" : "http") + "://" + _config.AdminBind + ":" + _server.Port + "/");
                if (!tls && !IPAddress.IsLoopback(address))
                {
                    BRLog.Warning(Tag, "The panel is served over plain HTTP on a non-loopback address. Configure admin.tls.pfxPath or put it behind a TLS proxy.");
                }
                _defaultPasswordNag = new Timer(_ => NagDefaultPassword(), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10));
                return true;
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, "Admin panel failed to start on " + _config.AdminBind + ":" + _config.AdminPort + "; the server continues without it", ex);
                Dispose();
                return false;
            }
        }

        private Task<HttpResponse> HandleAsync(HttpRequest request)
        {
            if (request.Path == "/api" || request.Path.StartsWith("/api/", StringComparison.Ordinal))
            {
                return _router!.HandleAsync(request);
            }
            var file = _static?.Serve(request);
            return Task.FromResult(file ?? HttpResponse.Error(404, "not_found", "Not found"));
        }

        private async void NagDefaultPassword()
        {
            try
            {
                if (_data.Database.IsOnline && await _data.Admins.DefaultAdminPendingAsync().ConfigureAwait(false))
                {
                    BRLog.Warning(Tag, "The default admin account still uses its initial password. Log in to the panel and change it now.");
                }
            }
            catch (Exception ex)
            {
                BRLog.Debug(Tag, "Default password check skipped: " + ex.Message);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            BRServices.WebRoutes = null;
            _defaultPasswordNag?.Dispose();
            _defaultPasswordNag = null;
            _server?.Dispose();
            _server = null;
            _sse?.Dispose();
            _sse = null;
            _metrics?.Dispose();
            _metrics = null;
        }
    }
}
