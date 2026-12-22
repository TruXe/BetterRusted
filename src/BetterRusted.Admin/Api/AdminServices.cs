using System;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Live;
using BetterRusted.Config;
using BetterRusted.Data;
using BetterRusted.Threading;

namespace BetterRusted.Admin.Api
{
    /// <summary>Dependencies shared by endpoint groups.</summary>
    public sealed class AdminServices
    {
        /// <summary>Creates the bundle.</summary>
        public AdminServices(BRDataLayer data, AdminAuth auth, SseHub sse, MetricsSampler metrics, FrameworkConfig startupConfig, bool tls)
        {
            Data = data;
            Auth = auth;
            Sse = sse;
            Metrics = metrics;
            StartupConfig = startupConfig;
            Tls = tls;
        }

        /// <summary>Data layer.</summary>
        public BRDataLayer Data { get; }

        /// <summary>Authentication.</summary>
        public AdminAuth Auth { get; }

        /// <summary>Live streams.</summary>
        public SseHub Sse { get; }

        /// <summary>Metrics.</summary>
        public MetricsSampler Metrics { get; }

        /// <summary>Config the process started with (restart-required comparison).</summary>
        public FrameworkConfig StartupConfig { get; }

        /// <summary>True when serving HTTPS.</summary>
        public bool Tls { get; }

        /// <summary>
        /// Runs game work on the main thread with a timeout so a stalled game thread cannot hang admin requests.
        /// </summary>
        public static async Task<T> Game<T>(Func<T> work)
        {
            if (!BRServices.GameAttached)
            {
                throw new ApiException(503, "game_unavailable", "Game layer is not attached");
            }
            return await Main(work).ConfigureAwait(false);
        }

        /// <summary>
        /// Runs framework work (plugin catalog, hooks, commands) on the main thread with the same timeout; does not require
        /// the game layer.
        /// </summary>
        public static async Task<T> Main<T>(Func<T> work)
        {
            var task = MainThread.Run(work);
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != task)
            {
                task.Observe();
                throw new ApiException(503, "game_busy", "The game thread did not respond within 10 seconds");
            }
            return await task.ConfigureAwait(false);
        }
    }
}
