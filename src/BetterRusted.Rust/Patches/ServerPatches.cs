using BetterRusted.Game;
using BetterRusted.Rust.Hooks;
using HarmonyLib;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Server lifecycle.
    /// UNVERIFIED: ServerMgr.Initialize, ServerMgr.OpenConnection and ServerMgr.Shutdown exist as instance methods with these
    /// names; overloads, if any, are not distinguished.
    /// </summary>
    [HarmonyPatch(typeof(ServerMgr), "Initialize")]
    internal static class ServerInitializePatch
    {
        private static void Postfix() => RustIntegration.Safe("ServerInit", BRGamePipeline.ServerInit);
    }

    /// <summary>Server starts accepting connections. UNVERIFIED target, see <see cref="ServerInitializePatch"/>.</summary>
    [HarmonyPatch(typeof(ServerMgr), "OpenConnection")]
    internal static class ServerOpenConnectionPatch
    {
        private static void Postfix()
        {
            RustIntegration.Safe("ServerReady", BRGamePipeline.ServerReady);
            DerivedHooks.Raise(DerivedHooks.ServerInitialized, true);
        }
    }

    /// <summary>Server shutdown: unload plugins and flush data while the game is still intact. UNVERIFIED target.</summary>
    [HarmonyPatch(typeof(ServerMgr), "Shutdown")]
    internal static class ServerShutdownPatch
    {
        private static void Prefix()
        {
            DerivedHooks.Raise(DerivedHooks.ServerShutdown);
            RustIntegration.Safe("Shutdown", RustIntegration.Shutdown);
        }
    }

    /// <summary>
    /// Connection approval: bans and the OnBetterPlayerConnecting hook.
    /// UNVERIFIED: ConnectionAuth.OnNewConnection(Network.Connection) and ConnectionAuth.Reject(Connection, string, string);
    /// Connection.userid, Connection.username, Connection.ipaddress.
    /// </summary>
    [HarmonyPatch(typeof(ConnectionAuth), "OnNewConnection")]
    internal static class ConnectionApprovalPatch
    {
        private static bool Prefix(Network.Connection connection)
        {
            string? reject = null;
            RustIntegration.Safe("PlayerConnecting", () =>
                reject = BRGamePipeline.PlayerConnecting(connection.userid, connection.username ?? string.Empty, StripPort(connection.ipaddress)));
            if (reject == null)
            {
                var ip = StripPort(connection.ipaddress);
                reject = DerivedHooks.LoginRejection(DerivedHooks.Raise(DerivedHooks.ClientLogin, connection)) ??
                         DerivedHooks.LoginRejection(DerivedHooks.Raise(DerivedHooks.UserLogin, connection.username ?? string.Empty, connection.userid.ToString(), ip));
                if (reject == null)
                {
                    DerivedHooks.Raise(DerivedHooks.UserApproved, connection.username ?? string.Empty, connection.userid.ToString(), ip);
                }
            }
            if (reject == null)
            {
                return true;
            }
            ConnectionAuth.Reject(connection, reject, null);
            return false;
        }

        internal static string StripPort(string? address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return string.Empty;
            }
            var i = address!.LastIndexOf(':');
            return i > 0 && address.IndexOf(':') == i ? address.Substring(0, i) : address;
        }
    }

    /// <summary>
    /// Player fully joined.
    /// UNVERIFIED: BasePlayer.PlayerInit(Network.Connection) and BasePlayer.displayName.
    /// </summary>
    [HarmonyPatch(typeof(BasePlayer), "PlayerInit")]
    internal static class PlayerInitPatch
    {
        private static void Postfix(BasePlayer __instance, Network.Connection c)
        {
            RustIntegration.Safe("PlayerConnected", () =>
            {
                var p = BRGameObjects.GetOrCreatePlayer(c.userid, __instance.displayName ?? string.Empty, ConnectionApprovalPatch.StripPort(c.ipaddress), __instance);
                BRGamePipeline.PlayerConnected(p);
            });
            DerivedHooks.Raise(DerivedHooks.PlayerConnected, __instance);
        }
    }

    /// <summary>
    /// Player left.
    /// UNVERIFIED: ServerMgr.OnDisconnected(string strReason, Network.Connection connection).
    /// </summary>
    [HarmonyPatch(typeof(ServerMgr), "OnDisconnected")]
    internal static class PlayerDisconnectPatch
    {
        private static void Prefix(string strReason, Network.Connection connection)
        {
            if (connection.player is BasePlayer leaving)
            {
                DerivedHooks.Raise(DerivedHooks.PlayerDisconnected, leaving, strReason ?? string.Empty);
            }
            RustIntegration.Safe("PlayerDisconnected", () =>
            {
                var p = BRGameObjects.TryGetPlayer(connection.userid);
                if (p != null && p.IsConnected)
                {
                    BRGamePipeline.PlayerDisconnected(p, strReason ?? string.Empty);
                }
            });
        }
    }
}
