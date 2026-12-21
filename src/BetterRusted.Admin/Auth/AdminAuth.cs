using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Data.Repositories;
using BetterRusted.Logging;

namespace BetterRusted.Admin.Auth
{
    /// <summary>Outcome of a login attempt.</summary>
    public enum LoginStatus
    {
        /// <summary>Logged in.</summary>
        Success,
        /// <summary>Wrong username or password (deliberately indistinguishable).</summary>
        InvalidCredentials,
        /// <summary>Account locked after repeated failures.</summary>
        Locked,
        /// <summary>Address blocked by the rate limiter.</summary>
        RateLimited,
        /// <summary>Database unavailable.</summary>
        Unavailable
    }

    /// <summary>Login result.</summary>
    public sealed class LoginResult
    {
        internal LoginResult(LoginStatus status, string? token = null, BRAdminUser? user = null)
        {
            Status = status;
            Token = token;
            User = user;
        }

        /// <summary>Status.</summary>
        public LoginStatus Status { get; }

        /// <summary>Raw session token for the cookie. Never logged or stored.</summary>
        public string? Token { get; }

        /// <summary>User on success.</summary>
        public BRAdminUser? User { get; }
    }

    /// <summary>Password login, session tokens and CSRF tokens.</summary>
    public sealed class AdminAuth
    {
        /// <summary>Session cookie name.</summary>
        public const string CookieName = "br_session";

        /// <summary>Idle timeout.</summary>
        public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

        /// <summary>Absolute session lifetime.</summary>
        public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromHours(12);

        private static readonly string DummyHash = BRPasswordHasher.Hash("timing-equalizer-" + Guid.NewGuid().ToString("N"));
        private readonly AdminRepository _repo;

        /// <summary>Creates the service.</summary>
        public AdminAuth(AdminRepository repo, LoginRateLimiter limiter)
        {
            _repo = repo;
            Limiter = limiter;
        }

        /// <summary>Per-IP limiter.</summary>
        public LoginRateLimiter Limiter { get; }

        /// <summary>Validates credentials and creates a session.</summary>
        public async Task<LoginResult> LoginAsync(string username, string password, string ip, string userAgent)
        {
            if (Limiter.IsBlocked(ip))
            {
                return new LoginResult(LoginStatus.RateLimited);
            }
            BRAdminUser? user;
            try
            {
                user = await _repo.FindByUsernameAsync(username ?? string.Empty).ConfigureAwait(false);
            }
            catch (BRDataUnavailableException)
            {
                return new LoginResult(LoginStatus.Unavailable);
            }
            if (user == null || user.Disabled)
            {
                BRPasswordHasher.Verify(password ?? string.Empty, DummyHash);
                Limiter.RecordFailure(ip);
                return new LoginResult(LoginStatus.InvalidCredentials);
            }
            if (user.LockedUntilUtc != null && user.LockedUntilUtc > DateTime.UtcNow)
            {
                Limiter.RecordFailure(ip);
                return new LoginResult(LoginStatus.Locked);
            }
            if (!BRPasswordHasher.Verify(password ?? string.Empty, user.PasswordHash))
            {
                await _repo.RecordFailedLoginAsync(user.Id).ConfigureAwait(false);
                if (Limiter.RecordFailure(ip))
                {
                    BRLog.Warning("AdminAuth", "Login attempts from " + ip + " blocked for 15 minutes");
                }
                return new LoginResult(LoginStatus.InvalidCredentials);
            }
            Limiter.RecordSuccess(ip);
            await _repo.RecordSuccessfulLoginAsync(user.Id, ip).ConfigureAwait(false);
            if (BRPasswordHasher.NeedsRehash(user.PasswordHash))
            {
                await _repo.SetPasswordAsync(user.Id, BRPasswordHasher.Hash(password!), user.MustChangePassword).ConfigureAwait(false);
            }
            var token = NewToken();
            await _repo.CreateSessionAsync(HashToken(token), NewCsrfToken(), user.Id, ip, userAgent ?? string.Empty, DateTime.UtcNow + IdleTimeout).ConfigureAwait(false);
            return new LoginResult(LoginStatus.Success, token, user);
        }

        /// <summary>Resolves a session from a raw token, enforcing idle and absolute expiry and sliding the idle window.</summary>
        public async Task<BRAdminSession?> AuthenticateAsync(string? token)
        {
            if (string.IsNullOrEmpty(token) || token!.Length > 128)
            {
                return null;
            }
            var session = await _repo.FindSessionAsync(HashToken(token)).ConfigureAwait(false);
            if (session == null)
            {
                return null;
            }
            var now = DateTime.UtcNow;
            if (session.User.Disabled || now - session.CreatedAtUtc > AbsoluteLifetime)
            {
                await _repo.DeleteSessionAsync(session.Id).ConfigureAwait(false);
                return null;
            }
            if (now - session.LastSeenAtUtc > TimeSpan.FromMinutes(1))
            {
                await _repo.TouchSessionAsync(session.Id, now + IdleTimeout).ConfigureAwait(false);
            }
            return session;
        }

        /// <summary>Ends a session.</summary>
        public Task LogoutAsync(ulong sessionId) => _repo.DeleteSessionAsync(sessionId);

        /// <summary>
        /// Changes the caller's password after verifying the current one, clears must_change_password and ends the user's other
        /// sessions. Returns null on success, otherwise a user-facing reason.
        /// </summary>
        public async Task<string?> ChangePasswordAsync(BRAdminSession session, string current, string next)
        {
            if (!BRPasswordHasher.Verify(current ?? string.Empty, session.User.PasswordHash))
            {
                return "Current password is incorrect";
            }
            var policy = BRPasswordHasher.CheckPolicy(next, session.User.Username);
            if (policy != null)
            {
                return policy;
            }
            if (BRPasswordHasher.Verify(next, session.User.PasswordHash))
            {
                return "New password must differ from the current one";
            }
            await _repo.SetPasswordAsync(session.User.Id, BRPasswordHasher.Hash(next), false).ConfigureAwait(false);
            await _repo.DeleteUserSessionsAsync(session.User.Id, session.Id).ConfigureAwait(false);
            return null;
        }

        /// <summary>Builds the Set-Cookie value for a token.</summary>
        public static string SessionCookie(string token, bool secure) =>
            CookieName + "=" + token + "; Path=/; HttpOnly; SameSite=Strict; Max-Age=" + (int)AbsoluteLifetime.TotalSeconds + (secure ? "; Secure" : "");

        /// <summary>Set-Cookie value that clears the session cookie.</summary>
        public static string ClearCookie(bool secure) =>
            CookieName + "=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0" + (secure ? "; Secure" : "");

        /// <summary>SHA-256 of a token, as stored.</summary>
        public static byte[] HashToken(string token)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(Encoding.UTF8.GetBytes(token));
        }

        /// <summary>Constant-time comparison of two strings.</summary>
        public static bool FixedTimeEquals(string? a, string? b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            var x = Encoding.UTF8.GetBytes(a);
            var y = Encoding.UTF8.GetBytes(b);
            var diff = x.Length ^ y.Length;
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                diff |= x[i] ^ y[i];
            }
            return diff == 0;
        }

        /// <summary>256-bit URL-safe random token.</summary>
        public static string NewToken()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>256-bit hex CSRF token.</summary>
        public static string NewCsrfToken()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(64);
            foreach (var b in bytes)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
