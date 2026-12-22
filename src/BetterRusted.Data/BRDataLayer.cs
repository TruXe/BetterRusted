using System;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Config;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Data.Repositories;
using BetterRusted.Logging;
using BetterRusted.Threading;

namespace BetterRusted.Data
{
    /// <summary>
    /// Owns the MySQL pool, migrations, repositories, caches and the write queue. Startup never blocks or fails the server:
    /// if MySQL is unreachable the layer reports offline and a background loop retries every 10 seconds.
    /// </summary>
    public sealed class BRDataLayer : IDisposable
    {
        private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(10);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly BRActivityRecorder _recorder;
        private Task? _loop;
        private DateTime _lastPurgeUtc = DateTime.MinValue;

        /// <summary>Creates the layer; call <see cref="Start"/> to connect.</summary>
        public BRDataLayer(FrameworkConfig config)
        {
            Config = config;
            Database = new BRDatabase(config);
            Admins = new AdminRepository(Database);
            Permissions = new PermissionRepository(Database);
            Bans = new SanctionRepository(Database, BRSanctionKind.Ban);
            Mutes = new SanctionRepository(Database, BRSanctionKind.Mute);
            Players = new PlayerRepository(Database);
            History = new HistoryRepository(Database);
            Plugins = new PluginRepository(Database);
            Queue = new BRWriteQueue(Database);
            _recorder = new BRActivityRecorder(Queue);
        }

        /// <summary>Configuration in use.</summary>
        public FrameworkConfig Config { get; }

        /// <summary>Connection pool and state.</summary>
        public BRDatabase Database { get; }

        /// <summary>Admin accounts and sessions.</summary>
        public AdminRepository Admins { get; }

        /// <summary>Permission persistence.</summary>
        public PermissionRepository Permissions { get; }

        /// <summary>Bans.</summary>
        public SanctionRepository Bans { get; }

        /// <summary>Mutes.</summary>
        public SanctionRepository Mutes { get; }

        /// <summary>Player history.</summary>
        public PlayerRepository Players { get; }

        /// <summary>Chat, console, metric and audit history.</summary>
        public HistoryRepository History { get; }

        /// <summary>Plugin status and key-value data.</summary>
        public PluginRepository Plugins { get; }

        internal BRWriteQueue Queue { get; }

        /// <summary>Queued writes waiting.</summary>
        public int QueuePending => Queue.Pending;

        /// <summary>Queued writes dropped because the queue was full.</summary>
        public long QueueDropped => Queue.Dropped;

        /// <summary>Wires services and starts the connect/health loop. Returns immediately.</summary>
        public void Start()
        {
            BRServices.DataStore = Plugins;
            BRServices.Database = Database;
            BRServices.Recorder = _recorder;
            BRServices.Permissions.AttachStore(Permissions);
            BRLog.AddSink(_recorder);
            _loop = Task.Run(LoopAsync);
        }

        /// <summary>
        /// Blocks up to <paramref name="timeout"/> until MySQL is online or has failed. Used once at startup so plugin data
        /// loads before plugins start; returns whether the database is online.
        /// </summary>
        public bool WaitUntilSettled(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var state = Database.State;
                var attemptFailed = state == BRDatabaseState.Offline && Database.LastError != null;
                if (state == BRDatabaseState.Online || state == BRDatabaseState.Failed || attemptFailed)
                {
                    break;
                }
                Thread.Sleep(50);
            }
            return Database.IsOnline;
        }

        /// <summary>Records a metric sample (queued).</summary>
        public void RecordMetric(double fps, int entities, int players, long memoryBytes) => _recorder.Metric(fps, entities, players, memoryBytes);

        /// <summary>Reloads ban and mute caches from MySQL.</summary>
        public async Task ReloadSanctionsAsync()
        {
            var bans = await Bans.ActiveAsync().ConfigureAwait(false);
            var mutes = await Mutes.ActiveAsync().ConfigureAwait(false);
            BRServices.Bans.Replace(bans);
            BRServices.Mutes.Replace(mutes);
        }

        /// <summary>Connects, migrates and loads caches once. Exposed for tests; normally driven by the loop.</summary>
        internal async Task<bool> TryBringOnlineAsync()
        {
            try
            {
                Database.SetState(BRDatabaseState.Migrating);
                var applied = await BRMigrationRunner.RunAsync(Database, BRMigrationPlanner.Embedded()).ConfigureAwait(false);
                if (applied > 0)
                {
                    BRLog.Info("Database", "Applied " + applied + " migration(s)");
                }
            }
            catch (InvalidOperationException ex)
            {
                Database.SetState(BRDatabaseState.Failed, ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Database.SetState(BRDatabaseState.Offline, ex.Message);
                return false;
            }

            Database.SetState(BRDatabaseState.Online);
            try
            {
                if (await Admins.SeedDefaultAdminAsync(BRPasswordHasher.Hash("admin")).ConfigureAwait(false))
                {
                    BRLog.Warning("Admin", "Created default admin panel account admin/admin. It must be changed at first login.");
                }
                await BRServices.Permissions.ReloadAsync().ConfigureAwait(false);
                await ReloadSanctionsAsync().ConfigureAwait(false);
                await Admins.DeleteExpiredSessionsAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Database.SetState(BRDatabaseState.Offline, ex.Message);
                return false;
            }
            return true;
        }

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                if (Database.State == BRDatabaseState.Offline)
                {
                    await TryBringOnlineAsync().ConfigureAwait(false);
                }
                else if (Database.State == BRDatabaseState.Online)
                {
                    await ProbeAsync().ConfigureAwait(false);
                }
                try
                {
                    await Task.Delay(ProbeInterval, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task ProbeAsync()
        {
            try
            {
                using (var conn = await Database.OpenRawAsync(_stop.Token).ConfigureAwait(false))
                {
                    await conn.PingAsync(_stop.Token).ConfigureAwait(false);
                }
                await ReloadSanctionsAsync().ConfigureAwait(false);
                await Permissions.SyncCatalogAsync(BRServices.Permissions.RegisteredPermissions()).ConfigureAwait(false);
                var snapshot = MainThread.Run(() => BRServices.Plugins.All());
                if (await Task.WhenAny(snapshot, Task.Delay(TimeSpan.FromSeconds(5), _stop.Token)).ConfigureAwait(false) == snapshot)
                {
                    await Plugins.SyncAsync(await snapshot.ConfigureAwait(false)).ConfigureAwait(false);
                }
                else
                {
                    snapshot.Observe();
                }
                if (DateTime.UtcNow - _lastPurgeUtc > TimeSpan.FromHours(6))
                {
                    _lastPurgeUtc = DateTime.UtcNow;
                    await Admins.DeleteExpiredSessionsAsync().ConfigureAwait(false);
                    var retentionDays = BRServices.Config.HistoryRetentionDays;
                    var purged = await History.PurgeAsync(retentionDays).ConfigureAwait(false);
                    if (purged > 0)
                    {
                        BRLog.Info("Database", "Purged " + purged + " history rows older than " + retentionDays + " days");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Database.SetState(BRDatabaseState.Offline, ex.Message);
            }
        }

        /// <summary>Flushes queued writes (bounded wait) and stops background work.</summary>
        public void Dispose()
        {
            _stop.Cancel();
            try
            {
                Queue.FlushAsync().Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
            Queue.Dispose();
            BRLog.RemoveSink(_recorder);
            Database.Dispose();
        }
    }
}
