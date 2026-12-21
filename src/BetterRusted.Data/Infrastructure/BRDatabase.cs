using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Config;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Storage;
using MySqlConnector;

namespace BetterRusted.Data.Infrastructure
{
    /// <summary>Connection state shown in the admin panel.</summary>
    public enum BRDatabaseState
    {
        /// <summary>Not reachable; retried periodically.</summary>
        Offline,
        /// <summary>Applying migrations.</summary>
        Migrating,
        /// <summary>Reachable and migrated.</summary>
        Online,
        /// <summary>Migrations cannot be applied (for example a checksum mismatch). Requires operator action.</summary>
        Failed
    }

    /// <summary>Thrown when a data operation is attempted while MySQL is not usable.</summary>
    public sealed class BRDataUnavailableException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public BRDataUnavailableException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>MySQL connection pool and health state. Every method runs off the main thread.</summary>
    public sealed class BRDatabase : IBRDatabase, IDisposable
    {
        private volatile bool _disposed;
        private int _state = (int)BRDatabaseState.Offline;

        /// <summary>Creates the pool from config. No connection is opened yet.</summary>
        public BRDatabase(FrameworkConfig config)
        {
            var csb = new MySqlConnectionStringBuilder
            {
                Server = config.MySqlHost,
                Port = (uint)config.MySqlPort,
                Database = config.MySqlDatabase,
                UserID = config.MySqlUser,
                Password = config.MySqlPassword,
                Pooling = true,
                MinimumPoolSize = 0,
                MaximumPoolSize = (uint)config.MySqlMaxPoolSize,
                ConnectionTimeout = 5,
                DefaultCommandTimeout = 15,
                CharacterSet = "utf8mb4",
                AllowUserVariables = false,
                ConvertZeroDateTime = true,
                AllowPublicKeyRetrieval = false
            };
            ConnectionString = csb.ConnectionString;
            Endpoint = config.MySqlHost + ":" + config.MySqlPort + "/" + config.MySqlDatabase;
        }

        /// <summary>Creates a pool from a raw connection string. Used by tests.</summary>
        internal BRDatabase(string connectionString)
        {
            ConnectionString = connectionString;
            Endpoint = new MySqlConnectionStringBuilder(connectionString).Server;
        }

        internal string ConnectionString { get; }

        /// <summary>host:port/database for display (no credentials).</summary>
        public string Endpoint { get; }

        /// <summary>Current state.</summary>
        public BRDatabaseState State => (BRDatabaseState)Volatile.Read(ref _state);

        /// <summary>Last connection or migration error, without credentials.</summary>
        public string? LastError { get; private set; }

        /// <inheritdoc />
        public bool IsOnline => State == BRDatabaseState.Online;

        /// <summary>Raised when the state changes.</summary>
        public event Action<BRDatabaseState>? StateChanged;

        internal void SetState(BRDatabaseState state, string? error = null)
        {
            var previous = (BRDatabaseState)Interlocked.Exchange(ref _state, (int)state);
            LastError = error;
            if (previous == state)
            {
                return;
            }
            if (state == BRDatabaseState.Online)
            {
                BRLog.Info("Database", "MySQL online (" + Endpoint + ")");
            }
            else if (state != BRDatabaseState.Migrating)
            {
                BRLog.Error("Database", "MySQL " + state.ToString().ToLowerInvariant() + " (" + Endpoint + "): " + (error ?? "unknown error") +
                                        ". The game server keeps running; data features are unavailable until it recovers.");
            }
            try
            {
                StateChanged?.Invoke(state);
            }
            catch (Exception ex)
            {
                BRLog.Error("Database", "State listener failed", ex);
            }
        }

        /// <summary>Opens a pooled connection regardless of state (used by migrations and the health probe).</summary>
        internal async Task<MySqlConnection> OpenRawAsync(CancellationToken ct = default)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(BRDatabase));
            }
            // Plain pooled connections rather than MySqlDataSource: the data source type is a polyfill in the netstandard2.1
            // asset and fails to load when a newer runtime resolves a different MySqlConnector asset.
            var conn = new MySqlConnection(ConnectionString);
            try
            {
                await conn.OpenAsync(ct).ConfigureAwait(false);
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        /// <summary>Opens a pooled connection; throws <see cref="BRDataUnavailableException"/> unless online.</summary>
        public async Task<MySqlConnection> OpenAsync(CancellationToken ct = default)
        {
            if (!IsOnline)
            {
                throw new BRDataUnavailableException("Database is " + State.ToString().ToLowerInvariant());
            }
            try
            {
                return await OpenRawAsync(ct).ConfigureAwait(false);
            }
            catch (MySqlException ex)
            {
                SetState(BRDatabaseState.Offline, ex.Message);
                throw new BRDataUnavailableException("Database connection failed", ex);
            }
        }

        /// <summary>Creates a command with parameters bound from a dictionary.</summary>
        public static MySqlCommand Command(MySqlConnection connection, string sql, IDictionary<string, object?>? parameters = null, MySqlTransaction? tx = null)
        {
            var cmd = new MySqlCommand(sql, connection, tx);
            if (parameters != null)
            {
                foreach (var kv in parameters)
                {
                    var name = kv.Key.StartsWith("@", StringComparison.Ordinal) ? kv.Key : "@" + kv.Key;
                    cmd.Parameters.AddWithValue(name, kv.Value ?? DBNull.Value);
                }
            }
            return cmd;
        }

        /// <inheritdoc />
        public async Task<List<BRRow>> QueryAsync(string sql, IDictionary<string, object?>? parameters = null)
        {
            using var conn = await OpenAsync().ConfigureAwait(false);
            using var cmd = Command(conn, sql, parameters);
            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            var rows = new List<BRRow>();
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var row = new BRRow();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = ReadValue(reader, i);
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <inheritdoc />
        public async Task<int> ExecuteAsync(string sql, IDictionary<string, object?>? parameters = null)
        {
            using var conn = await OpenAsync().ConfigureAwait(false);
            using var cmd = Command(conn, sql, parameters);
            return await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        /// <summary>Runs a query and maps every row to a JSON object (DATETIME values are UTC).</summary>
        public async Task<List<object?>> QueryJsonAsync(string sql, IDictionary<string, object?>? parameters = null)
        {
            using var conn = await OpenAsync().ConfigureAwait(false);
            using var cmd = Command(conn, sql, parameters);
            using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            var rows = new List<object?>();
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var row = new JsonObject();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = ReadValue(reader, i);
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>Runs a scalar query.</summary>
        public async Task<object?> ScalarAsync(string sql, IDictionary<string, object?>? parameters = null)
        {
            using var conn = await OpenAsync().ConfigureAwait(false);
            using var cmd = Command(conn, sql, parameters);
            var v = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
            return v is DBNull ? null : v;
        }

        internal static object? ReadValue(DbDataReader reader, int i)
        {
            if (reader.IsDBNull(i))
            {
                return null;
            }
            var v = reader.GetValue(i);
            return v switch
            {
                DateTime dt => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
                byte[] bytes => Convert.ToBase64String(bytes),
                sbyte sb => (long)sb,
                byte b => (long)b,
                short s => (long)s,
                ushort us => (long)us,
                int n => (long)n,
                uint un => (long)un,
                float f => (double)f,
                decimal m => (double)m,
                _ => v
            };
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            using var conn = new MySqlConnection(ConnectionString);
            MySqlConnection.ClearPool(conn);
        }
    }
}
