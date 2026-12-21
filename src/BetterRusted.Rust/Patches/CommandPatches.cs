using System;
using System.Threading.Tasks;
using BetterRusted.Game;
using HarmonyLib;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Player chat: chat commands, mutes and the OnBetterPlayerChat hook.
    /// UNVERIFIED: ConVar.Chat.sayImpl(ConVar.Chat.ChatChannel targetChannel, ConsoleSystem.Arg arg) returning Task&lt;bool&gt;;
    /// ConsoleSystem.Arg.Player(), ConsoleSystem.Arg.Args with the message at index 0; ChatChannel member names Global and Team.
    /// </summary>
    [HarmonyPatch(typeof(ConVar.Chat), "sayImpl")]
    internal static class ChatPatch
    {
        private static bool Prefix(ConVar.Chat.ChatChannel targetChannel, ConsoleSystem.Arg arg, ref Task<bool> __result)
        {
            var allow = true;
            RustIntegration.Safe("PlayerChat", () =>
            {
                var bp = arg.Player();
                var args = arg.Args;
                if (bp == null || args == null || args.Length == 0)
                {
                    return;
                }
                var player = BRGameObjects.TryGetPlayer(bp.net?.connection?.userid ?? 0);
                if (player == null)
                {
                    return;
                }
                var text = args[0] ?? string.Empty;
                var channel = targetChannel.ToString() switch
                {
                    "Global" => BRChatChannel.Global,
                    "Team" => BRChatChannel.Team,
                    _ => BRChatChannel.Other
                };
                switch (BRGamePipeline.PlayerChat(player, ref text, channel))
                {
                    case BRChatOutcome.Allow:
                        args[0] = text;
                        break;
                    default:
                        allow = false;
                        break;
                }
            });
            if (!allow)
            {
                __result = Task.FromResult(false);
            }
            return allow;
        }
    }

    /// <summary>
    /// Console commands from the server console, RCON and clients: framework console commands and OnBetterConsoleCommand.
    /// UNVERIFIED: ConsoleSystem.Internal(ConsoleSystem.Arg) returning bool; Arg.cmd.FullName, Arg.Args, Arg.FullString,
    /// Arg.Player(), Arg.ReplyWith(string).
    /// </summary>
    [HarmonyPatch(typeof(ConsoleSystem), "Internal")]
    internal static class ConsoleCommandPatch
    {
        private static bool Prefix(ConsoleSystem.Arg arg, ref bool __result)
        {
            var handled = false;
            RustIntegration.Safe("ConsoleCommand", () =>
            {
                var name = arg.cmd?.FullName;
                if (string.IsNullOrEmpty(name) || name == "chat.say" || name == "chat.teamsay")
                {
                    return;
                }
                var bp = arg.Player();
                var caller = bp == null ? null : BRGameObjects.TryGetPlayer(bp.net?.connection?.userid ?? 0);
                var call = BRGameObjects.ConsoleCall(name!, arg.Args ?? Array.Empty<string>(), arg.FullString ?? name!, caller);
                handled = BRGamePipeline.ConsoleCommand(call, reply => arg.ReplyWith(reply));
            });
            if (handled)
            {
                __result = true;
                return false;
            }
            return true;
        }
    }
}
