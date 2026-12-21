using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Plugins;
using MySqlConnector;

namespace BetterRusted.Data.Repositories
{
    /// <summary>An admin panel account.</summary>
    public sealed class BRAdminUser
    {
        /// <summary>Id.</summary>
        public ulong Id { get; set; }

        /// <summary>Login name.</summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>bcrypt hash.</summary>
        public string PasswordHash { get; set; } = string.Empty;

        /// <summary>Role.</summary>
        public BRAdminRole Role { get; set; }

        /// <summary>Must change the password before any other action.</summary>
        public bool MustChangePassword { get; set; }

        /// <summary>Account cannot log in.</summary>
        public bool Disabled { get; set; }

        /// <summary>Consecutive failed logins.</summary>
        public int FailedAttempts { get; set; }

        /// <summary>Locked until this UTC time.</summary>
        public DateTime? LockedUntilUtc { get; set; }

        /// <summary>Last successful login.</summary>
        public DateTime? LastLoginAtUtc { get; set; }

        /// <summary>IP of the last successful login.</summary>
        public string? LastLoginIp { get; set; }

        /// <summary>Creation time.</summary>
        public DateTime CreatedAtUtc { get; set; }
    }

    /// <summary>A session joined with its user.</summary>
    public sealed class BRAdminSession
    {
        /// <summary>Session id.</summary>
        public ulong Id { get; set; }

        /// <summary>CSRF token bound to the session.</summary>
        public string CsrfToken { get; set; } = string.Empty;

        /// <summary>Client IP at creation.</summary>
        public string Ip { get; set; } = string.Empty;

        /// <summary>Creation time.</summary>
        public DateTime CreatedAtUtc { get; set; }

        /// <summary>Last request time.</summary>
        public DateTime LastSeenAtUtc { get; set; }

        /// <summary>Idle expiry.</summary>
        public DateTime ExpiresAtUtc { get; set; }

        /// <summary>Owner.</summary>
        public BRAdminUser User { get; set; } = new BRAdminUser();
    }

    /// <summary>admin_users and admin_sessions.</summary>
    public sealed class AdminRepository
    {
        /// <summary>Failed attempts that lock an account.</summary>
        public const int LockoutThreshold = 5;

        /// <summary>Lock duration.</summary>
        public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

        private const string UserColumns =
            "u.id, u.username, u.password_hash, u.role, u.must_change_password, u.disabled, u.failed_attempts, u.locked_until, u.last_login_at, u.last_login_ip, u.created_at";

        private readonly BRDatabase _db;

        /// <summary>Creates the repository.</summary>
        public AdminRepository(BRDatabase db)
        {
            _db = db;
        }

        /// <summary>Inserts the default admin/admin owner only when admin_users is empty. Returns true when it was inserted.</summary>
        public async Task<bool> SeedDefaultAdminAsync(string passwordHash)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand(
                "INSERT INTO admin_users (username, password_hash, role, must_change_password, created_at, updated_at) " +
                "SELECT 'admin', @hash, 'owner', 1, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3) FROM DUAL " +
                "WHERE NOT EXISTS (SELECT 1 FROM admin_users)", conn);
            cmd.Parameters.AddWithValue("@hash", passwordHash);
            return await cmd.ExecuteNonQueryAsync().ConfigureAwait(false) == 1;
        }

        /// <summary>True when an enabled account still has must_change_password set and is named admin.</summary>
        public async Task<bool> DefaultAdminPendingAsync()
        {
            var v = await _db.ScalarAsync("SELECT COUNT(*) FROM admin_users WHERE username = 'admin' AND must_change_password = 1 AND disabled = 0").ConfigureAwait(false);
            return Convert.ToInt64(v) > 0;
        }

        /// <summary>Finds a user by name.</summary>
        public Task<BRAdminUser?> FindByUsernameAsync(string username) =>
            SingleUserAsync("SELECT " + UserColumns + " FROM admin_users u WHERE u.username = @p", username);

        /// <summary>Finds a user by id.</summary>
        public Task<BRAdminUser?> FindByIdAsync(ulong id) =>
            SingleUserAsync("SELECT " + UserColumns + " FROM admin_users u WHERE u.id = @p", id);

        /// <summary>Lists every user.</summary>
        public async Task<List<BRAdminUser>> ListAsync()
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand("SELECT " + UserColumns + " FROM admin_users u ORDER BY u.username", conn);
            using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            var list = new List<BRAdminUser>();
            while (await r.ReadAsync().ConfigureAwait(false))
            {
                list.Add(ReadUser(r, 0));
            }
            return list;
        }

        /// <summary>Counts enabled owners.</summary>
        public async Task<long> CountActiveOwnersAsync() =>
            Convert.ToInt64(await _db.ScalarAsync("SELECT COUNT(*) FROM admin_users WHERE role = 'owner' AND disabled = 0").ConfigureAwait(false));

        /// <summary>Creates a user. Throws <see cref="InvalidOperationException"/> when the name exists.</summary>
        public async Task<ulong> CreateAsync(string username, string passwordHash, BRAdminRole role, bool mustChangePassword)
        {
            try
            {
                using var conn = await _db.OpenAsync().ConfigureAwait(false);
                using var cmd = new MySqlCommand(
                    "INSERT INTO admin_users (username, password_hash, role, must_change_password, created_at, updated_at) " +
                    "VALUES (@u, @h, @r, @m, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3))", conn);
                cmd.Parameters.AddWithValue("@u", username);
                cmd.Parameters.AddWithValue("@h", passwordHash);
                cmd.Parameters.AddWithValue("@r", RoleName(role));
                cmd.Parameters.AddWithValue("@m", mustChangePassword);
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                return (ulong)cmd.LastInsertedId;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                throw new InvalidOperationException("Username already exists");
            }
        }

        /// <summary>Sets a new password hash and the must-change flag.</summary>
        public Task<int> SetPasswordAsync(ulong id, string hash, bool mustChange) =>
            _db.ExecuteAsync("UPDATE admin_users SET password_hash = @h, must_change_password = @m, failed_attempts = 0, locked_until = NULL, updated_at = UTC_TIMESTAMP(3) WHERE id = @id",
                new Dictionary<string, object?> { ["h"] = hash, ["m"] = mustChange, ["id"] = id });

        /// <summary>Changes role and disabled flag.</summary>
        public Task<int> UpdateAsync(ulong id, BRAdminRole role, bool disabled) =>
            _db.ExecuteAsync("UPDATE admin_users SET role = @r, disabled = @d, updated_at = UTC_TIMESTAMP(3) WHERE id = @id",
                new Dictionary<string, object?> { ["r"] = RoleName(role), ["d"] = disabled, ["id"] = id });

        /// <summary>Deletes a user (sessions cascade).</summary>
        public Task<int> DeleteAsync(ulong id) =>
            _db.ExecuteAsync("DELETE FROM admin_users WHERE id = @id", new Dictionary<string, object?> { ["id"] = id });

        /// <summary>Records a failed login and locks the account after <see cref="LockoutThreshold"/> failures.</summary>
        public Task<int> RecordFailedLoginAsync(ulong id) =>
            _db.ExecuteAsync(
                "UPDATE admin_users SET failed_attempts = failed_attempts + 1, " +
                "locked_until = IF(failed_attempts + 1 >= @t, DATE_ADD(UTC_TIMESTAMP(3), INTERVAL @mins MINUTE), locked_until) WHERE id = @id",
                new Dictionary<string, object?> { ["t"] = LockoutThreshold, ["mins"] = (int)LockoutDuration.TotalMinutes, ["id"] = id });

        /// <summary>Resets failure counters and records the login.</summary>
        public Task<int> RecordSuccessfulLoginAsync(ulong id, string ip) =>
            _db.ExecuteAsync("UPDATE admin_users SET failed_attempts = 0, locked_until = NULL, last_login_at = UTC_TIMESTAMP(3), last_login_ip = @ip WHERE id = @id",
                new Dictionary<string, object?> { ["ip"] = ip, ["id"] = id });

        /// <summary>Stores a session; the token itself is never stored, only its SHA-256.</summary>
        public async Task<ulong> CreateSessionAsync(byte[] tokenHash, string csrf, ulong userId, string ip, string userAgent, DateTime expiresUtc)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand(
                "INSERT INTO admin_sessions (token_hash, csrf_token, admin_user_id, ip, user_agent, created_at, last_seen_at, expires_at) " +
                "VALUES (@t, @c, @u, @ip, @ua, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3), @e)", conn);
            cmd.Parameters.AddWithValue("@t", tokenHash);
            cmd.Parameters.AddWithValue("@c", csrf);
            cmd.Parameters.AddWithValue("@u", userId);
            cmd.Parameters.AddWithValue("@ip", ip);
            cmd.Parameters.AddWithValue("@ua", userAgent.Length > 255 ? userAgent.Substring(0, 255) : userAgent);
            cmd.Parameters.AddWithValue("@e", expiresUtc);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            return (ulong)cmd.LastInsertedId;
        }

        /// <summary>Finds an unexpired session by token hash.</summary>
        public async Task<BRAdminSession?> FindSessionAsync(byte[] tokenHash)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand(
                "SELECT s.id, s.csrf_token, s.ip, s.created_at, s.last_seen_at, s.expires_at, " + UserColumns +
                " FROM admin_sessions s JOIN admin_users u ON u.id = s.admin_user_id WHERE s.token_hash = @t AND s.expires_at > UTC_TIMESTAMP(3)", conn);
            cmd.Parameters.AddWithValue("@t", tokenHash);
            using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            if (!await r.ReadAsync().ConfigureAwait(false))
            {
                return null;
            }
            return new BRAdminSession
            {
                Id = Convert.ToUInt64(r.GetValue(0)),
                CsrfToken = r.GetString(1),
                Ip = r.GetString(2),
                CreatedAtUtc = Utc(r.GetDateTime(3)),
                LastSeenAtUtc = Utc(r.GetDateTime(4)),
                ExpiresAtUtc = Utc(r.GetDateTime(5)),
                User = ReadUser(r, 6)
            };
        }

        /// <summary>Extends a session's idle expiry.</summary>
        public Task<int> TouchSessionAsync(ulong id, DateTime expiresUtc) =>
            _db.ExecuteAsync("UPDATE admin_sessions SET last_seen_at = UTC_TIMESTAMP(3), expires_at = @e WHERE id = @id",
                new Dictionary<string, object?> { ["e"] = expiresUtc, ["id"] = id });

        /// <summary>Deletes one session.</summary>
        public Task<int> DeleteSessionAsync(ulong id) =>
            _db.ExecuteAsync("DELETE FROM admin_sessions WHERE id = @id", new Dictionary<string, object?> { ["id"] = id });

        /// <summary>Deletes every session of a user except <paramref name="keepSessionId"/>.</summary>
        public Task<int> DeleteUserSessionsAsync(ulong userId, ulong keepSessionId = 0) =>
            _db.ExecuteAsync("DELETE FROM admin_sessions WHERE admin_user_id = @u AND id <> @k",
                new Dictionary<string, object?> { ["u"] = userId, ["k"] = keepSessionId });

        /// <summary>Removes expired sessions.</summary>
        public Task<int> DeleteExpiredSessionsAsync() =>
            _db.ExecuteAsync("DELETE FROM admin_sessions WHERE expires_at <= UTC_TIMESTAMP(3)");

        /// <summary>Database value of a role.</summary>
        public static string RoleName(BRAdminRole role) => role.ToString().ToLowerInvariant();

        /// <summary>Parses a role name; throws on unknown names.</summary>
        public static BRAdminRole ParseRole(string role) => role switch
        {
            "owner" => BRAdminRole.Owner,
            "admin" => BRAdminRole.Admin,
            "moderator" => BRAdminRole.Moderator,
            "viewer" => BRAdminRole.Viewer,
            _ => throw new ArgumentException("Unknown role '" + role + "'")
        };

        private async Task<BRAdminUser?> SingleUserAsync(string sql, object value)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@p", value);
            using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            return await r.ReadAsync().ConfigureAwait(false) ? ReadUser(r, 0) : null;
        }

        private static BRAdminUser ReadUser(MySqlDataReader r, int o) => new BRAdminUser
        {
            Id = Convert.ToUInt64(r.GetValue(o)),
            Username = r.GetString(o + 1),
            PasswordHash = r.GetString(o + 2),
            Role = ParseRole(r.GetString(o + 3)),
            MustChangePassword = Convert.ToBoolean(r.GetValue(o + 4)),
            Disabled = Convert.ToBoolean(r.GetValue(o + 5)),
            FailedAttempts = Convert.ToInt32(r.GetValue(o + 6)),
            LockedUntilUtc = r.IsDBNull(o + 7) ? (DateTime?)null : Utc(r.GetDateTime(o + 7)),
            LastLoginAtUtc = r.IsDBNull(o + 8) ? (DateTime?)null : Utc(r.GetDateTime(o + 8)),
            LastLoginIp = r.IsDBNull(o + 9) ? null : r.GetString(o + 9),
            CreatedAtUtc = Utc(r.GetDateTime(o + 10))
        };

        private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    }
}
