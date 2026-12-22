using BetterRusted.Game;
using BetterRusted.Hooks;
using HarmonyLib;

namespace BetterRusted.Rust.Patches
{
    /// <summary>Builds OnBetterEntityDamage arguments and applies a cancel.</summary>
    internal static class DamageHook
    {
        /// <summary>Returns false when a subscriber cancelled the damage (the damage is then zeroed).</summary>
        public static bool Allow(BaseCombatEntity victim, HitInfo info)
        {
            if (!BRHooks.EntityDamage.HasSubscribers || victim == null || info == null)
            {
                return true;
            }
            var initiator = info.Initiator;
            ulong attacker = 0;
            if (initiator is BasePlayer ip)
            {
                attacker = ip.IsNpc ? 0 : ip.userID;
            }
            else if (initiator != null)
            {
                attacker = initiator.OwnerID;
            }
            if (attacker < 70000000000000000UL)
            {
                return true;  // no player behind it (or a bot/NPC id)
            }
            var allow = true;
            RustIntegration.Safe("EntityDamage", () =>
            {
                var kind = BRVictimKind.Other;
                ulong victimPlayer = 0;
                if (victim is BasePlayer vp)
                {
                    if (vp.IsNpc || vp.userID < 70000000000000000UL)
                    {
                        kind = BRVictimKind.Npc;
                    }
                    else
                    {
                        kind = BRVictimKind.Player;
                        victimPlayer = vp.userID;
                    }
                }
                else if (victim is BuildingBlock)
                {
                    kind = BRVictimKind.Building;
                }
                else if (victim is BaseNpc)
                {
                    kind = BRVictimKind.Animal;
                }
                var pos = victim.transform.position;
                var apos = initiator != null ? initiator.transform.position : info.PointStart;
                var d = BRWorldObjects.Damage(attacker, apos.x, apos.y, apos.z, victimPlayer, victim.OwnerID,
                    victim.net != null ? victim.net.ID.Value : 0, victim.PrefabName ?? string.Empty, kind, pos.x, pos.y, pos.z,
                    info.damageTypes.GetMajorityDamageType().ToString(), info.damageTypes.Total());
                allow = BRHooks.EntityDamage.Invoke(d).Action == BRHookAction.Continue;
            });
            if (!allow)
            {
                info.damageTypes.ScaleAll(0f);
                info.DoHitEffects = false;
            }
            return allow;
        }
    }

    /// <summary>Verified: public virtual void BaseCombatEntity.Hurt(HitInfo); players are handled by <see cref="PlayerDamagePatch"/>.</summary>
    [HarmonyPatch(typeof(BaseCombatEntity), nameof(BaseCombatEntity.Hurt), typeof(HitInfo))]
    internal static class EntityDamagePatch
    {
        private static bool Prefix(BaseCombatEntity __instance, HitInfo info) =>
            __instance is BasePlayer || DamageHook.Allow(__instance, info);
    }

    /// <summary>Verified: public override void BasePlayer.Hurt(HitInfo) (it calls the base method after its own checks).</summary>
    [HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.Hurt), typeof(HitInfo))]
    internal static class PlayerDamagePatch
    {
        private static bool Prefix(BasePlayer __instance, HitInfo info) => DamageHook.Allow(__instance, info);
    }
}
