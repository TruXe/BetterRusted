using System;
using System.Linq;
using BetterRusted.Game;
using HarmonyLib;
using UnityEngine;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Player chat: chat commands, mutes and the OnBetterPlayerChat hook.
    /// Verified against the installed server build: static void ConVar.Chat.sayImpl(ChatChannel, ConsoleSystem.Arg);
    /// UnityEngine.ArgEx.Player(Arg); Arg.Args is Facepunch.StringView[] with the message at index 0.
    /// </summary>
    [HarmonyPatch(typeof(ConVar.Chat), "sayImpl")]
    internal static class ChatPatch
    {
        private static bool Prefix(ConVar.Chat.ChatChannel targetChannel, ConsoleSystem.Arg arg)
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
                var text = args[0].ToString() ?? string.Empty;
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
                var call = BRGameObjects.ConsoleCall(name!, arg.Args?.Select(a => a.ToString()).ToArray() ?? Array.Empty<string>(), arg.FullString.ToString() ?? name!, caller);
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
