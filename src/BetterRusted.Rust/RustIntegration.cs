using System;
using System.Linq;
using BetterRusted.Logging;
using BetterRusted.Rust.Hooks;
using BetterRusted.Rust.Patches;
using HarmonyLib;
using UnityEngine;

namespace BetterRusted.Rust
{
    /// <summary>
    /// Installs the game integration: a per-frame driver object and the Harmony patches. Each patch class is applied on its
    /// own, so a target that changed in a game update disables only that hook and is reported in the log.
    /// </summary>
    public static class RustIntegration
    {
        private const string Tag = "Rust";
        private static Harmony? _harmony;
        private static GameObject? _driver;

        internal static Action Tick { get; private set; } = () => { };

        internal static Action Shutdown { get; private set; } = () => { };

        /// <summary>Patch classes, in application order.</summary>
        internal static readonly Type[] PatchTypes =
        {
            typeof(ServerInitializePatch),
            typeof(ServerOpenConnectionPatch),
            typeof(ServerShutdownPatch),
            typeof(ConnectionApprovalPatch),
            typeof(PlayerInitPatch),
            typeof(PlayerDisconnectPatch),
            typeof(ChatPatch),
            typeof(ConsoleCommandPatch),
            typeof(FrameworkConsoleCommandPatch),
            typeof(EntitySpawnPatch),
            typeof(EntityKillPatch),
            typeof(PlayerDeathPatch),
            typeof(ChatFormatPatch),
            typeof(GatherDispenserPatch),
            typeof(GatherBonusPatch),
            typeof(GatherPickupPatch),
            typeof(GatherSplitGuardPatch),
            typeof(GatherCreatePatch),
            typeof(LootSpawnedPatch),
            typeof(PlayerRespawnPatch),
            typeof(WorldPrefabPatch),
            typeof(VendingTransactionPatch),
            typeof(WorldGenSpawnPatch),
            typeof(WorldGenPriorityPatch),
            typeof(TeamShareCupboardIdPatch),
            typeof(TeamShareCupboardPlayerPatch),
            typeof(TeamShareTurretIdPatch),
            typeof(TeamShareTurretPlayerPatch),
            typeof(TeamShareCodeLockOpenPatch),
            typeof(TeamShareCodeLockClosePatch),
            typeof(TeamShareCodeLockPermissionPatch),
            typeof(TeamShareCodeLockSavePatch),
            typeof(TeamShareKeyLockPatch),
            typeof(TeamShareTeamAddPatch),
            typeof(TeamShareTeamRemovePatch),
            typeof(TeamShareTeamDisbandPatch),
            typeof(EntityDamagePatch),
            typeof(PlayerDamagePatch)
        };

        /// <summary>
        /// Registers the manifest and derived hooks so plugins can subscribe by name. Must run before the framework loads
        /// plugins; game methods are patched lazily when a hook gets its first subscriber. Main thread.
        /// </summary>
        public static void PrepareHooks(string harmonyId, string rootDirectory)
        {
            _harmony ??= new Harmony(harmonyId);
            DerivedHooks.Register();
            ManifestHooks.Prepare(_harmony, rootDirectory);
        }

        /// <summary>Installs the driver and patches. Main thread.</summary>
        public static void Install(string harmonyId, Action tick, Action shutdown)
        {
            Tick = tick;
            Shutdown = shutdown;

            _driver = new GameObject("BetterRusted.Driver");
            UnityEngine.Object.DontDestroyOnLoad(_driver);
            _driver.AddComponent<BRDriver>();

            _harmony ??= new Harmony(harmonyId);
            int ok = 0, failed = 0;
            foreach (var type in PatchTypes.Concat(DerivedHooks.PatchTypes))
            {
                try
                {
                    _harmony.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    BRLog.Error(Tag, "Patch " + type.Name + " could not be applied; its hook is inactive until BetterRusted is updated for this game build", ex);
                }
            }
            BRLog.Info(Tag, "Game integration installed: " + ok + " patches applied, " + failed + " failed");
            ManifestHooks.LogSummary();
        }

        /// <summary>Removes patches and the driver.</summary>
        public static void Uninstall()
        {
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
            if (_driver != null)
            {
                UnityEngine.Object.Destroy(_driver);
                _driver = null;
            }
        }

        /// <summary>Runs patch code with exception isolation: a framework bug must never break the game method.</summary>
        internal static void Safe(string where, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, where + " failed", ex);
            }
        }
    }

    /// <summary>Drives per-frame work and measures FPS. Metric samples are taken by the admin panel sampler.</summary>
    internal sealed class BRDriver : MonoBehaviour
    {
        private float _fpsWindow;
        private int _fpsFrames;

        private void Update()
        {
            RustIntegration.Safe("Tick", RustIntegration.Tick);
            if (DerivedHooks.Frame != null && DerivedHooks.Frame.HasSubscribers)
            {
                DerivedHooks.Raise(DerivedHooks.Frame, Time.deltaTime);
            }
            _fpsFrames++;
            _fpsWindow += Time.unscaledDeltaTime;
            if (_fpsWindow >= 1f)
            {
                RustGameServer.Fps = _fpsFrames / _fpsWindow;
                _fpsFrames = 0;
                _fpsWindow = 0f;
            }
        }

        private void OnApplicationQuit() => RustIntegration.Safe("Shutdown", RustIntegration.Shutdown);
    }
}
