using System;
using System.Collections.Generic;
using BetterRusted.Game;
using HarmonyLib;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Team authorization sharing (IGameWorld.ConfigureTeamShare): a player counts as authorized on a tool cupboard, code lock,
    /// key lock or auto turret when a member of their team who has sharing enabled is authorized there. Nothing is written to
    /// the entities, so it covers everything already built, ends when someone leaves the team and turns off instantly.
    /// </summary>
    internal static class TeamShare
    {
        private static readonly Dictionary<ulong, bool> Overrides = new Dictionary<ulong, bool>();

        public static BRTeamShareKinds Kinds { get; private set; }

        public static bool DefaultEnabled { get; private set; } = true;

        public static void Configure(BRTeamShareKinds kinds, bool defaultEnabled)
        {
            Kinds = kinds;
            DefaultEnabled = defaultEnabled;
            Refresh();
        }

        public static void SetPlayer(ulong steamId, bool enabled)
        {
            Overrides[steamId] = enabled;
            Refresh();
        }

        public static bool IsEnabled(ulong steamId) => Overrides.TryGetValue(steamId, out var v) ? v : DefaultEnabled;

        /// <summary>True when a team mate of <paramref name="player"/> who shares is authorized according to <paramref name="isAuthed"/>.</summary>
        public static bool Allows(BRTeamShareKinds kind, ulong player, Func<ulong, bool> isAuthed)
        {
            if ((Kinds & kind) == 0 || player == 0)
            {
                return false;
            }
            var team = RelationshipManager.ServerInstance?.FindPlayersTeam(player);
            if (team?.members == null)
            {
                return false;
            }
            foreach (var member in team.members)
            {
                if (member != player && IsEnabled(member) && isAuthed(member))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Re-sends cupboards and code locks so clients see the new authorization (building blocked, lock light).</summary>
        public static void Refresh()
        {
            RustIntegration.Safe("TeamShareRefresh", () =>
            {
                foreach (var n in BaseNetworkable.serverEntities)
                {
                    if ((n is BuildingPrivlidge || n is CodeLock) && n is BaseEntity e && !e.IsDestroyed)
                    {
                        e.SendNetworkUpdate();
                    }
                }
            });
        }
    }

    /// <summary>Verified: public bool BuildingPrivlidge.IsAuthed(ulong) and IsAuthed(BasePlayer) read authorizedPlayers.</summary>
    [HarmonyPatch(typeof(BuildingPrivlidge), nameof(BuildingPrivlidge.IsAuthed), typeof(ulong))]
    internal static class TeamShareCupboardIdPatch
    {
        private static void Postfix(BuildingPrivlidge __instance, ulong userId, ref bool __result)
        {
            if (!__result && TeamShare.Kinds != 0)
            {
                __result = TeamShare.Allows(BRTeamShareKinds.ToolCupboards, userId, __instance.authorizedPlayers.Contains);
            }
        }
    }

    /// <summary>See <see cref="TeamShareCupboardIdPatch"/>; patched too in case the JIT inlined the ulong overload.</summary>
    [HarmonyPatch(typeof(BuildingPrivlidge), nameof(BuildingPrivlidge.IsAuthed), typeof(BasePlayer))]
    internal static class TeamShareCupboardPlayerPatch
    {
        private static void Postfix(BuildingPrivlidge __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && TeamShare.Kinds != 0 && player != null)
            {
                __result = TeamShare.Allows(BRTeamShareKinds.ToolCupboards, player.userID, __instance.authorizedPlayers.Contains);
            }
        }
    }

    /// <summary>Verified: public bool AutoTurret.IsAuthed(ulong) and IsAuthed(BasePlayer); turrets do not target authorized players.</summary>
    [HarmonyPatch(typeof(AutoTurret), nameof(AutoTurret.IsAuthed), typeof(ulong))]
    internal static class TeamShareTurretIdPatch
    {
        private static void Postfix(AutoTurret __instance, ulong id, ref bool __result)
        {
            if (!__result && TeamShare.Kinds != 0)
            {
                __result = TeamShare.Allows(BRTeamShareKinds.Turrets, id, __instance.authorizedPlayers.Contains);
            }
        }
    }

    /// <summary>See <see cref="TeamShareTurretIdPatch"/>.</summary>
    [HarmonyPatch(typeof(AutoTurret), nameof(AutoTurret.IsAuthed), typeof(BasePlayer))]
    internal static class TeamShareTurretPlayerPatch
    {
        private static void Postfix(AutoTurret __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && TeamShare.Kinds != 0 && player != null)
            {
                __result = TeamShare.Allows(BRTeamShareKinds.Turrets, player.userID, __instance.authorizedPlayers.Contains);
            }
        }
    }

    internal static class CodeLockShare
    {
        public static bool Allows(CodeLock codeLock, BasePlayer? player) =>
            player != null && TeamShare.Kinds != 0 &&
            TeamShare.Allows(BRTeamShareKinds.CodeLocks, player.userID, id => codeLock.whitelistPlayers.Contains(id) || codeLock.guestPlayers.Contains(id));
    }

    /// <summary>Verified: public override bool CodeLock.OnTryToOpen(BasePlayer) checks whitelistPlayers / guestPlayers.</summary>
    [HarmonyPatch(typeof(CodeLock), nameof(CodeLock.OnTryToOpen))]
    internal static class TeamShareCodeLockOpenPatch
    {
        private static void Postfix(CodeLock __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && CodeLockShare.Allows(__instance, player))
            {
                __result = true;
            }
        }
    }

    /// <summary>Verified: public override bool CodeLock.OnTryToClose(BasePlayer).</summary>
    [HarmonyPatch(typeof(CodeLock), nameof(CodeLock.OnTryToClose))]
    internal static class TeamShareCodeLockClosePatch
    {
        private static void Postfix(CodeLock __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && CodeLockShare.Allows(__instance, player))
            {
                __result = true;
            }
        }
    }

    /// <summary>Verified: public override bool CodeLock.GetPlayerLockPermission(BasePlayer) (looting locked boxes and similar).</summary>
    [HarmonyPatch(typeof(CodeLock), nameof(CodeLock.GetPlayerLockPermission))]
    internal static class TeamShareCodeLockPermissionPatch
    {
        private static void Postfix(CodeLock __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && CodeLockShare.Allows(__instance, player))
            {
                __result = true;
            }
        }
    }

    /// <summary>Verified: CodeLock.Save sends hasAuth per connection; shared players see the lock as authorized (green).</summary>
    [HarmonyPatch(typeof(CodeLock), nameof(CodeLock.Save))]
    internal static class TeamShareCodeLockSavePatch
    {
        private static void Postfix(CodeLock __instance, BaseNetworkable.SaveInfo info)
        {
            if (info.forDisk || info.forConnection == null || info.msg?.codeLock == null || info.msg.codeLock.hasAuth || TeamShare.Kinds == 0)
            {
                return;
            }
            var player = BasePlayer.FindByID(info.forConnection.userid);
            if (CodeLockShare.Allows(__instance, player))
            {
                info.msg.codeLock.hasAuth = true;
            }
        }
    }

    /// <summary>Verified: public override bool KeyLock.HasLockPermission(BasePlayer): owner or a matching key; shared with the owner's team.</summary>
    [HarmonyPatch(typeof(KeyLock), nameof(KeyLock.HasLockPermission))]
    internal static class TeamShareKeyLockPatch
    {
        private static void Postfix(KeyLock __instance, BasePlayer player, ref bool __result)
        {
            if (!__result && player != null && !player.IsDead() && TeamShare.Kinds != 0 && __instance.OwnerID != 0)
            {
                var owner = __instance.OwnerID;
                __result = TeamShare.Allows(BRTeamShareKinds.KeyLocks, player.userID, id => id == owner);
            }
        }
    }

    /// <summary>Verified: RelationshipManager.PlayerTeam.AddPlayer(ulong, bool) / RemovePlayer(ulong) / Disband(); clients get fresh authorization.</summary>
    [HarmonyPatch(typeof(RelationshipManager.PlayerTeam), nameof(RelationshipManager.PlayerTeam.AddPlayer), typeof(ulong), typeof(bool))]
    internal static class TeamShareTeamAddPatch
    {
        private static void Postfix(bool __result)
        {
            if (__result && TeamShare.Kinds != 0)
            {
                TeamShare.Refresh();
            }
        }
    }

    /// <summary>See <see cref="TeamShareTeamAddPatch"/>.</summary>
    [HarmonyPatch(typeof(RelationshipManager.PlayerTeam), nameof(RelationshipManager.PlayerTeam.RemovePlayer))]
    internal static class TeamShareTeamRemovePatch
    {
        private static void Postfix(bool __result)
        {
            if (__result && TeamShare.Kinds != 0)
            {
                TeamShare.Refresh();
            }
        }
    }

    /// <summary>See <see cref="TeamShareTeamAddPatch"/>.</summary>
    [HarmonyPatch(typeof(RelationshipManager.PlayerTeam), nameof(RelationshipManager.PlayerTeam.Disband))]
    internal static class TeamShareTeamDisbandPatch
    {
        private static void Postfix()
        {
            if (TeamShare.Kinds != 0)
            {
                TeamShare.Refresh();
            }
        }
    }
}
