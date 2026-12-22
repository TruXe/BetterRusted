using System;
using BetterRusted.Hooks;
using HarmonyLib;
using UnityEngine;

namespace BetterRusted.Rust.Hooks
{
    /// <summary>
    /// Manifest-style hooks (raw game arguments, Oxide names and result semantics) that cannot be generated from data because
    /// their arguments only exist inside the game method. They are raised from hand-written patches: some from the existing
    /// patches in <c>Patches/</c>, the rest from the patch classes below. All game members used here were checked with
    /// <c>BetterRusted.HookVerify sig</c> against release#133097 (build 27502668).
    /// </summary>
    internal static class DerivedHooks
    {
        internal static GameHookSlot ServerInitialized = null!;
        internal static GameHookSlot ServerShutdown = null!;
        internal static GameHookSlot PlayerConnected = null!;
        internal static GameHookSlot PlayerDisconnected = null!;
        internal static GameHookSlot PlayerChat = null!;
        internal static GameHookSlot ServerCommand = null!;
        internal static GameHookSlot ClientLogin = null!;
        internal static GameHookSlot UserLogin = null!;
        internal static GameHookSlot UserApproved = null!;
        internal static GameHookSlot LootEntity = null!;
        internal static GameHookSlot CanBuild = null!;
        internal static GameHookSlot EntityBuilt = null!;
        internal static GameHookSlot DispenserGather = null!;
        internal static GameHookSlot DispenserBonus = null!;
        internal static GameHookSlot Frame = null!;

        /// <summary>Patch classes that exist only to raise derived hooks.</summary>
        internal static readonly Type[] PatchTypes = { typeof(LootEntityPatch), typeof(PlannerBuildPatch) };

        /// <summary>Registers the derived hooks. Runs with the manifest, before plugins load.</summary>
        internal static void Register()
        {
            ServerInitialized = GameHooks.Register("OnServerInitialized", "Server");
            ServerShutdown = GameHooks.Register("OnServerShutdown", "Server");
            PlayerConnected = GameHooks.Register("OnPlayerConnected", "Player");
            PlayerDisconnected = GameHooks.Register("OnPlayerDisconnected", "Player");
            PlayerChat = GameHooks.Register("OnPlayerChat", "Player");
            ServerCommand = GameHooks.Register("OnServerCommand", "Server");
            ClientLogin = GameHooks.Register("CanClientLogin", "Player");
            UserLogin = GameHooks.Register("CanUserLogin", "Player");
            UserApproved = GameHooks.Register("OnUserApproved", "Player");
            LootEntity = GameHooks.Register("OnLootEntity", "Player");
            CanBuild = GameHooks.Register("CanBuild", "Structure");
            EntityBuilt = GameHooks.Register("OnEntityBuilt", "Structure");
            DispenserGather = GameHooks.Register("OnDispenserGather", "Item");
            DispenserBonus = GameHooks.Register("OnDispenserBonus", "Item");
            Frame = GameHooks.Register("OnFrame", "Server");
        }

        /// <summary>Raises a derived hook if it has subscribers. Returns the first non-null subscriber result.</summary>
        internal static object? Raise(GameHookSlot? slot, params object?[] args)
        {
            if (slot == null || !slot.HasSubscribers)
            {
                return null;
            }
            object? r = null;
            RustIntegration.Safe(slot.Name, () => r = slot.Invoke(args));
            return r;
        }

        /// <summary>Oxide login result: a string rejects with that reason, false rejects, anything else allows.</summary>
        internal static string? LoginRejection(object? result) => result switch
        {
            string s => s,
            bool b when !b => "Connection was rejected",
            _ => null
        };
    }

    /// <summary>OnLootEntity(BasePlayer, BaseEntity) after looting started. Verified: public bool PlayerLoot.StartLootingEntity(BaseEntity, bool).</summary>
    [HarmonyPatch(typeof(PlayerLoot), nameof(PlayerLoot.StartLootingEntity))]
    internal static class LootEntityPatch
    {
        private static void Postfix(PlayerLoot __instance, BaseEntity targetEntity, bool __result)
        {
            if (__result && DerivedHooks.LootEntity.HasSubscribers)
            {
                DerivedHooks.Raise(DerivedHooks.LootEntity, __instance.GetComponent<BasePlayer>(), targetEntity);
            }
        }
    }

    /// <summary>
    /// CanBuild(Planner, Construction, Construction.Target) before and OnEntityBuilt(Planner, GameObject) after placing a building
    /// part. Verified: public virtual BaseEntity Planner.DoBuild(Construction.Target, Construction).
    /// </summary>
    [HarmonyPatch(typeof(Planner), nameof(Planner.DoBuild), typeof(Construction.Target), typeof(Construction))]
    internal static class PlannerBuildPatch
    {
        private static bool Prefix(Planner __instance, Construction.Target target, Construction component, ref BaseEntity? __result)
        {
            if (!DerivedHooks.CanBuild.HasSubscribers)
            {
                return true;
            }
            if (DerivedHooks.Raise(DerivedHooks.CanBuild, __instance, component, target) != null)
            {
                __result = null;
                return false;
            }
            return true;
        }

        private static void Postfix(Planner __instance, BaseEntity? __result)
        {
            if (__result != null && DerivedHooks.EntityBuilt.HasSubscribers)
            {
                DerivedHooks.Raise(DerivedHooks.EntityBuilt, __instance, __result.gameObject);
            }
        }
    }
}
