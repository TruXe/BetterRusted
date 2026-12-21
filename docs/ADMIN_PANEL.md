# Admin panel

The panel is served by BetterRusted's own HTTP/1.1 server inside the RustDedicated process, on TCP 8777 by default (`admin.bind`, `admin.port`). The frontend is plain HTML, CSS and JavaScript embedded in `BetterRusted.Admin.dll`; there is no build step and nothing is loaded from other hosts. All data lives in MySQL. Every request runs off the game's main thread; game actions are queued to the main thread and time out after 10 s with `503 game_busy` rather than block.

## First login

1. On an empty `admin_users` table the server creates `admin` with password `admin`, role owner, flagged "must change password", and logs a warning.
2. After login every API call except `GET /api/session`, `POST /api/auth/change-password` and `POST /api/auth/logout` returns `403 password_change_required`. The frontend shows only the password form.
3. The server logs a warning 30 s after start and every 10 minutes while the initial password is unchanged.

The account is never recreated once any admin exists. To recover from a lost owner password, delete all rows from `admin_users` with the server stopped; the next start seeds `admin/admin` again.

## Pages

| Page | Minimum role | Contents |
|---|---|---|
| Dashboard | viewer | players online and max, FPS, entities, memory, uptime, main-thread queue, write queue, history chart, recent errors |
| Players | viewer | online and all players, search by name, SteamID or IP; profile with sessions, names, IPs, groups, permissions, bans, mutes, vanilla Rust admin level (owner: make owner / moderator / remove) |
| Bans, Mutes | viewer | filter by active, expired, revoked; edit reason and expiry, expire now; ban export and import as JSON (admin) |
| Groups | viewer | groups with parent, title, rank, chat prefix and prefix color (used by BetterChat); permissions and members; create, edit, delete (admin) |
| Plugins | viewer | C# and native plugins, state, version, load errors, hook statistics, commands; load, unload, reload and JSON config editor (admin) |
| Console | viewer | live server console; command input (admin) |
| Chat | viewer | live chat and history |
| Audit | admin | every state change with user, IP, target and payload; filter by user, action, text, time |
| Admins | owner | create, change role, disable, reset password, delete |
| Settings | admin (edit: owner) | framework config; keys that need a restart are marked until the restart |
| Account | viewer | own password change |

Navigation hides pages the role cannot open; the server enforces the same rules independently.

## Roles

Roles are ordered owner > admin > moderator > viewer. A role can do everything the roles below it can.

| Action | viewer | moderator | admin | owner |
|---|---|---|---|---|
| Read dashboard, players, bans, mutes, groups, plugins, console, chat | yes | yes | yes | yes |
| Kick, ban, unban, mute, unmute, edit or expire bans and mutes | | yes | yes | yes |
| Teleport, give items, player groups and permissions | | | yes | yes |
| Groups and permissions, ban import and export | | | yes | yes |
| Plugin load, unload, reload, config | | | yes | yes |
| Console commands, read audit log, read settings | | | yes | yes |
| Plugin endpoints under `/api/ext/` that change state | | | yes | yes |
| Edit settings, manage admin accounts | | | | yes |

Safeguards: an admin cannot change their own role or disable themselves, and the last active owner cannot be demoted, disabled or deleted.

## Security model

- Passwords: bcrypt, work factor 12, with SHA-384 pre-hashing so passwords over 72 bytes are not truncated. Policy: 12 to 128 characters, at least 5 distinct characters, not equal to the username or `admin`, not containing `password`.
- Sessions: 32 random bytes in cookie `br_session` (`HttpOnly`, `SameSite=Strict`, `Secure` when TLS is on). The database stores only the SHA-256 hash of the token. Idle timeout 30 minutes, absolute lifetime 12 hours.
- Session revocation: changing your own password ends your other sessions; an owner resetting a password or disabling an account ends that account's sessions; logout deletes the session row.
- CSRF: every state-changing request needs header `X-BR-CSRF` matching the session's token (returned by `GET /api/session`) and an `Origin` or `Referer` whose host matches `Host`.
- Login throttling: 10 failures from one IP within 15 minutes block that IP for 15 minutes. Unknown usernames take the same time as wrong passwords.
- Audit: every state-changing route records user, IP, action, target and a payload in `admin_audit`. A request is rejected with 503 when the database is offline, so no change happens unaudited.
- Headers: `Content-Security-Policy` (`default-src 'self'`, no inline script), `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`.
- Frontend: all text is inserted with `textContent`; no HTML strings are parsed.
- Logs: passwords, tokens, cookies and authorization headers are redacted before any log write.
- HTTP limits: 32 KiB of headers, 64 headers, 4 MiB body, 15 s to receive a request, 64 concurrent connections. Plugin config bodies are capped at 1 MiB.

## TLS

Set `admin.tls.pfxPath` (and `admin.tls.pfxPassword`) to a PKCS#12 file and restart. Without it the server logs a warning when bound to a non-loopback address. The alternative is `admin.bind = 127.0.0.1` behind a reverse proxy that terminates TLS and passes `Host` through unchanged (the Origin check compares against it). A reverse proxy must not buffer `text/event-stream` responses.

## API

All responses are JSON. Errors are `{"error": "<code>", "message": "..."}` with status 400, 401, 403, 404, 409, 500 or 503. Lists accept `page` and `size` (1 to 200, default 50) and return `items`, `total`, `page`, `size`. Times are UTC ISO 8601.

| Method | Path | Role | Audit action |
|---|---|---|---|
| GET | `/api/session` | public | |
| POST | `/api/auth/login` | public | `auth.login` |
| POST | `/api/auth/logout` | viewer | `auth.logout` |
| POST | `/api/auth/change-password` | viewer | `auth.change_password` |
| GET | `/api/admins` | owner | |
| POST | `/api/admins` | owner | `admin.create` |
| PUT | `/api/admins/{id}` | owner | `admin.update` |
| POST | `/api/admins/{id}/password` | owner | `admin.reset_password` |
| DELETE | `/api/admins/{id}` | owner | `admin.delete` |
| GET | `/api/dashboard` | viewer | |
| GET | `/api/players/online` | viewer | |
| GET | `/api/players` | viewer | |
| GET | `/api/players/{id}` | viewer | |
| POST | `/api/players/{id}/kick` | moderator | `player.kick` |
| POST | `/api/players/{id}/ban` | moderator | `player.ban` |
| POST | `/api/players/{id}/unban` | moderator | `player.unban` |
| POST | `/api/players/{id}/mute` | moderator | `player.mute` |
| POST | `/api/players/{id}/unmute` | moderator | `player.unmute` |
| POST | `/api/players/{id}/teleport` | admin | `player.teleport` |
| POST | `/api/players/{id}/give` | admin | `player.give` |
| POST | `/api/players/{id}/groups` | admin | `player.group` |
| POST | `/api/players/{id}/permissions` | admin | `player.permission` |
| POST | `/api/players/{id}/authlevel` | owner | `player.authlevel` |
| GET | `/api/bans`, `/api/mutes` | viewer | |
| PUT | `/api/bans/{id}`, `/api/mutes/{id}` | moderator | `ban.update`, `mute.update` |
| POST | `/api/bans/{id}/expire`, `/api/mutes/{id}/expire` | moderator | `ban.expire`, `mute.expire` |
| GET | `/api/bans/export` | admin | |
| POST | `/api/bans/import` | admin | `ban.import` |
| GET | `/api/groups` | viewer | |
| GET | `/api/groups/{name}/members` | viewer | |
| GET | `/api/permissions` | viewer | |
| POST | `/api/groups` | admin | `group.create` |
| PUT | `/api/groups/{name}` | admin | `group.update` |
| DELETE | `/api/groups/{name}` | admin | `group.delete` |
| POST | `/api/groups/{name}/permissions` | admin | `group.permission` |
| GET | `/api/plugins` | viewer | |
| POST | `/api/plugins/{name}/load`, `/unload`, `/reload` | admin | `plugin.load`, `plugin.unload`, `plugin.reload` |
| GET | `/api/plugins/{name}/config` | admin | |
| PUT | `/api/plugins/{name}/config` | admin | `plugin.config` |
| POST | `/api/console` | admin | `console.execute` |
| GET | `/api/console/history` | viewer | |
| GET | `/api/chat` | viewer | |
| GET | `/api/stream/console` | viewer | |
| GET | `/api/stream/chat` | viewer | |
| GET | `/api/audit` | admin | |
| GET | `/api/settings` | admin | |
| PUT | `/api/settings` | owner | `settings.update` |

`{id}` is a SteamID64 for players and a numeric id for admins, bans and mutes. Ban export format is `betterrusted.bans.v1`; import accepts the same document and skips entries that already exist.

### Plugin endpoints

Plugins register routes through `WebRoutes` (PLUGIN_API_CSHARP.md). They are mounted at `/api/ext/<plugin name in lowercase><path>`, require a logged-in session with the role the plugin declares, and non-GET routes also require CSRF and are audited as `plugin.endpoint`. Unloading a plugin removes its routes. An exception in a handler returns `500 plugin_error` and is logged; it does not affect the server.

## Live streams

`/api/stream/console` and `/api/stream/chat` are Server-Sent Events. On connect the server sends `retry: 3000` and the last 200 entries, then new entries as they happen, with a keep-alive every 15 s. The session is re-checked every 60 s and the stream closes when it has expired. Each session can hold 4 streams; a client that falls 1000 messages behind is disconnected and reconnects.

## Settings and restarts

`PUT /api/settings` writes `config/betterrusted.json`. `logLevel`, `frameBudgetMs`, `metricsIntervalSeconds` and `historyRetentionDays` apply at once. `admin.*` and `mysql.*` apply after a server restart; until then `GET /api/settings` returns `restartRequired: true` and the changed keys in `restartKeys`, and the page marks them. Password fields are write-only: the API returns only whether one is set, and an empty value leaves the stored password unchanged.
