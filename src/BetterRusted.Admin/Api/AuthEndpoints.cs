using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Data.Repositories;
using BetterRusted.Json;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>Login, session, password and admin-account endpoints.</summary>
    internal static class AuthEndpoints
    {
        public static void Map(ApiRouter router, AdminServices s)
        {
            router.Public("GET", "/api/session", async ctx =>
            {
                var dbOnline = s.Data.Database.IsOnline;
                var result = new JsonObject { ["authenticated"] = false, ["dbOnline"] = dbOnline };
                if (!dbOnline)
                {
                    return result;
                }
                BRAdminSession? session;
                try
                {
                    session = await s.Auth.AuthenticateAsync(ctx.Request.Cookie(AdminAuth.CookieName)).ConfigureAwait(false);
                }
                catch (BRDataUnavailableException)
                {
                    result["dbOnline"] = false;
                    return result;
                }
                if (session == null)
                {
                    return result;
                }
                result["authenticated"] = true;
                result["csrf"] = session.CsrfToken;
                result["user"] = UserJson(session.User);
                return result;
            });

            router.Public("POST", "/api/auth/login", async ctx =>
            {
                var username = ctx.RequiredString("username", 64);
                var password = ctx.Body().GetString("password") ?? string.Empty;
                var result = await s.Auth.LoginAsync(username, password, ctx.Request.RemoteIp, ctx.Request.Header("User-Agent") ?? string.Empty).ConfigureAwait(false);
                switch (result.Status)
                {
                    case LoginStatus.Success:
                        await s.Data.History.AuditAsync(result.User!.Id, result.User.Username, ctx.Request.RemoteIp, "auth.login", result.User.Username, null).ConfigureAwait(false);
                        ctx.ResponseHeaders.Add(new KeyValuePair<string, string>("Set-Cookie", AdminAuth.SessionCookie(result.Token!, s.Tls)));
                        return new JsonObject { ["ok"] = true, ["mustChangePassword"] = result.User.MustChangePassword };
                    case LoginStatus.RateLimited:
                        throw new ApiException(429, "rate_limited", "Too many failed logins from this address; try again in 15 minutes");
                    case LoginStatus.Locked:
                        await AuditFailure(s, ctx, username, "locked").ConfigureAwait(false);
                        throw new ApiException(403, "locked", "Account temporarily locked after repeated failures");
                    case LoginStatus.Unavailable:
                        throw new ApiException(503, "database_offline", "The database is offline");
                    default:
                        await AuditFailure(s, ctx, username, "invalid").ConfigureAwait(false);
                        throw new ApiException(401, "invalid_credentials", "Invalid username or password");
                }
            });

            var logout = router.Mutate("POST", "/api/auth/logout", BRAdminRole.Viewer, "auth.logout", async ctx =>
            {
                await s.Auth.LogoutAsync(ctx.Session!.Id).ConfigureAwait(false);
                ctx.AuditTarget = ctx.User.Username;
                ctx.ResponseHeaders.Add(new KeyValuePair<string, string>("Set-Cookie", AdminAuth.ClearCookie(s.Tls)));
                return null;
            });
            logout.AllowDuringPasswordChange = true;

            var change = router.Mutate("POST", "/api/auth/change-password", BRAdminRole.Viewer, "auth.change_password", async ctx =>
            {
                var current = ctx.Body().GetString("currentPassword") ?? string.Empty;
                var next = ctx.Body().GetString("newPassword") ?? string.Empty;
                var error = await s.Auth.ChangePasswordAsync(ctx.Session!, current, next).ConfigureAwait(false);
                if (error != null)
                {
                    throw ApiException.BadRequest(error);
                }
                ctx.AuditTarget = ctx.User.Username;
                return null;
            });
            change.AllowDuringPasswordChange = true;

            router.Get("/api/admins", BRAdminRole.Owner, async ctx =>
            {
                var list = new List<object?>();
                foreach (var u in await s.Data.Admins.ListAsync().ConfigureAwait(false))
                {
                    list.Add(UserJson(u));
                }
                return new JsonObject { ["items"] = list };
            });

            router.Mutate("POST", "/api/admins", BRAdminRole.Owner, "admin.create", async ctx =>
            {
                var username = ctx.RequiredString("username", 64);
                if (!System.Text.RegularExpressions.Regex.IsMatch(username, "^[A-Za-z0-9_.\\-]{3,64}$"))
                {
                    throw ApiException.BadRequest("Username must be 3-64 of A-Z a-z 0-9 _ . -");
                }
                var role = AdminRepository.ParseRole(ctx.RequiredString("role", 16));
                var password = ctx.Body().GetString("password") ?? string.Empty;
                var policy = BRPasswordHasher.CheckPolicy(password, username);
                if (policy != null)
                {
                    throw ApiException.BadRequest(policy);
                }
                var id = await s.Data.Admins.CreateAsync(username, BRPasswordHasher.Hash(password), role, true).ConfigureAwait(false);
                ctx.AuditTarget = username;
                ctx.AuditPayload = new JsonObject { ["role"] = AdminRepository.RoleName(role) };
                return new JsonObject { ["id"] = id };
            });

            router.Mutate("PUT", "/api/admins/{id}", BRAdminRole.Owner, "admin.update", async ctx =>
            {
                var target = await RequireUser(s, ctx).ConfigureAwait(false);
                var role = AdminRepository.ParseRole(ctx.RequiredString("role", 16));
                var disabled = ctx.Body().GetBool("disabled", target.Disabled);
                if (target.Id == ctx.User.Id && (role != target.Role || disabled))
                {
                    throw ApiException.BadRequest("You cannot change your own role or disable yourself");
                }
                if (target.Role == BRAdminRole.Owner && !target.Disabled && (role != BRAdminRole.Owner || disabled) &&
                    await s.Data.Admins.CountActiveOwnersAsync().ConfigureAwait(false) <= 1)
                {
                    throw ApiException.BadRequest("At least one active owner must remain");
                }
                await s.Data.Admins.UpdateAsync(target.Id, role, disabled).ConfigureAwait(false);
                if (disabled)
                {
                    await s.Data.Admins.DeleteUserSessionsAsync(target.Id).ConfigureAwait(false);
                }
                ctx.AuditTarget = target.Username;
                ctx.AuditPayload = new JsonObject { ["role"] = AdminRepository.RoleName(role), ["disabled"] = disabled };
                return null;
            });

            router.Mutate("POST", "/api/admins/{id}/password", BRAdminRole.Owner, "admin.reset_password", async ctx =>
            {
                var target = await RequireUser(s, ctx).ConfigureAwait(false);
                var password = ctx.Body().GetString("password") ?? string.Empty;
                var policy = BRPasswordHasher.CheckPolicy(password, target.Username);
                if (policy != null)
                {
                    throw ApiException.BadRequest(policy);
                }
                await s.Data.Admins.SetPasswordAsync(target.Id, BRPasswordHasher.Hash(password), true).ConfigureAwait(false);
                await s.Data.Admins.DeleteUserSessionsAsync(target.Id, target.Id == ctx.User.Id ? ctx.Session!.Id : 0).ConfigureAwait(false);
                ctx.AuditTarget = target.Username;
                return null;
            });

            router.Mutate("DELETE", "/api/admins/{id}", BRAdminRole.Owner, "admin.delete", async ctx =>
            {
                var target = await RequireUser(s, ctx).ConfigureAwait(false);
                if (target.Id == ctx.User.Id)
                {
                    throw ApiException.BadRequest("You cannot delete your own account");
                }
                if (target.Role == BRAdminRole.Owner && !target.Disabled && await s.Data.Admins.CountActiveOwnersAsync().ConfigureAwait(false) <= 1)
                {
                    throw ApiException.BadRequest("At least one active owner must remain");
                }
                await s.Data.Admins.DeleteAsync(target.Id).ConfigureAwait(false);
                ctx.AuditTarget = target.Username;
                return null;
            });
        }

        internal static JsonObject UserJson(BRAdminUser u) => new JsonObject
        {
            ["id"] = u.Id,
            ["username"] = u.Username,
            ["role"] = AdminRepository.RoleName(u.Role),
            ["mustChangePassword"] = u.MustChangePassword,
            ["disabled"] = u.Disabled,
            ["lockedUntil"] = u.LockedUntilUtc,
            ["lastLoginAt"] = u.LastLoginAtUtc,
            ["lastLoginIp"] = u.LastLoginIp,
            ["createdAt"] = u.CreatedAtUtc
        };

        private static async Task<BRAdminUser> RequireUser(AdminServices s, ApiContext ctx) =>
            await s.Data.Admins.FindByIdAsync((ulong)ctx.IdRoute()).ConfigureAwait(false) ?? throw ApiException.NotFound("No such admin user");

        private static Task AuditFailure(AdminServices s, ApiContext ctx, string username, string reason) =>
            s.Data.History.AuditAsync(null, username, ctx.Request.RemoteIp, "auth.login_failed", username, new JsonObject { ["reason"] = reason });
    }
}
