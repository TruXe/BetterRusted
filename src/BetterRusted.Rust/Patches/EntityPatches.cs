using BetterRusted.Game;
using HarmonyLib;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Entity spawned. Hot path: nothing is allocated unless a plugin subscribed.
    /// UNVERIFIED: BaseNetworkable.Spawn(), BaseNetworkable.net.ID.Value (ulong), BaseNetworkable.PrefabName.
    /// </summary>
    [HarmonyPatch(typeof(BaseNetworkable), "Spawn")]
    internal static class EntitySpawnPatch
    {
        private static void Postfix(BaseNetworkable __instance)
        {
            if (!BetterRusted.Hooks.BRHooks.EntitySpawned.HasSubscribers)
            {
                return;
            }
            RustIntegration.Safe("EntitySpawned", () => BRGamePipeline.EntitySpawned(Wrap(__instance)));
        }

        internal static BREntity Wrap(BaseNetworkable e)
        {
            var pos = e.transform.position;
            return BRGameObjects.Entity(e, e.net?.ID.Value ?? 0, e.PrefabName ?? string.Empty, pos.x, pos.y, pos.z);
        }
    }

    /// <summary>
    /// Entity about to be destroyed.
    /// UNVERIFIED: BaseNetworkable.Kill(BaseNetworkable.DestroyMode) is the single overload named Kill.
    /// </summary>
    [HarmonyPatch(typeof(BaseNetworkable), "Kill")]
    internal static class EntityKillPatch
    {
        private static void Prefix(BaseNetworkable __instance)
        {
            if (!BetterRusted.Hooks.BRHooks.EntityKilled.HasSubscribers || __instance.IsDestroyed)
            {
                return;
            }
            RustIntegration.Safe("EntityKilled", () => BRGamePipeline.EntityKilled(EntitySpawnPatch.Wrap(__instance)));
        }
    }

    /// <summary>
    /// Player death; plugins may prevent it.
    /// UNVERIFIED: BasePlayer.Die(HitInfo), BasePlayer.IsConnected, HitInfo.InitiatorPlayer, HitInfo.WeaponPrefab.ShortPrefabName.
    /// </summary>
    [HarmonyPatch(typeof(BasePlayer), "Die")]
    internal static class PlayerDeathPatch
    {
        private static bool Prefix(BasePlayer __instance, HitInfo info)
        {
            if (!BetterRusted.Hooks.BRHooks.PlayerDeath.HasSubscribers || !__instance.IsConnected)
            {
                return true;
            }
            var prevent = false;
            RustIntegration.Safe("PlayerDeath", () =>
            {
                var victim = BRGameObjects.TryGetPlayer(__instance.net?.connection?.userid ?? 0);
                if (victim == null)
                {
                    return;
                }
                var attackerNative = info?.InitiatorPlayer;
                var attacker = attackerNative == null ? null : BRGameObjects.TryGetPlayer(attackerNative.net?.connection?.userid ?? 0);
                prevent = BRGamePipeline.PlayerDeath(victim, BRGameObjects.Death(attacker, info?.WeaponPrefab?.ShortPrefabName, info));
            });
            return !prevent;
        }
    }
}
