using System;
using System.Linq;
using BetterRusted.Game;
using BetterRusted.Rust.Hooks;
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
            if (DerivedHooks.PlayerChat.HasSubscribers && arg.Player() is BasePlayer speaker && arg.Args != null && arg.Args.Length > 0 &&
                DerivedHooks.Raise(DerivedHooks.PlayerChat, speaker, arg.Args[0].ToString() ?? string.Empty, targetChannel) != null)
            {
                return false;
            }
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
    /// Framework console commands. Verified against release#133097: ConsoleSystem.RunWithResult(Option, string, object[]) returns
    /// "Command not found" without calling Internal when the game has no such command (Arg.Invalid = cmd == null), so commands
    /// registered only with BetterRusted (plugin console commands, CUI button commands) are dispatched here. The client
    /// receives CommandResult.Output as the reply, as for game commands.
    /// </summary>
    [HarmonyPatch(typeof(ConsoleSystem), nameof(ConsoleSystem.RunWithResult))]
    internal static class FrameworkConsoleCommandPatch
    {
        // ConsoleNetwork.OnClientCommand reads CommandResult.Command.ServerAdmin for players with auth level 0, so a null
        // Command throws and the game kicks the player ("Invalid Packet: Client Command"). Describe framework commands as
        // user commands instead.
        private static readonly System.Collections.Generic.Dictionary<string, ConsoleSystem.Command> Descriptors =
            new System.Collections.Generic.Dictionary<string, ConsoleSystem.Command>(StringComparer.OrdinalIgnoreCase);

        private static ConsoleSystem.Command Describe(string name)
        {
            if (!Descriptors.TryGetValue(name, out var cmd))
            {
                var dot = name.IndexOf('.');
                cmd = new ConsoleSystem.Command
                {
                    Name = dot < 0 ? name : name.Substring(dot + 1),
                    Parent = dot < 0 ? "global" : name.Substring(0, dot),
                    FullName = name,
                    ServerUser = true,
                    ServerAdmin = false,
                    Variable = false
                };
                Descriptors[name] = cmd;
            }
            return cmd;
        }

        private static bool Prefix(ConsoleSystem.Option options, string strCommand, object[] args, ref ConsoleSystem.CommandResult __result)
        {
            if (!options.IsServer || string.IsNullOrEmpty(strCommand))
            {
                return true;
            }
            var space = strCommand.IndexOf(' ');
            var head = (space < 0 ? strCommand : strCommand.Substring(0, space)).Trim();
            if (head.Length == 0 || !BRServices.Commands.HasConsole(head))
            {
                return true;
            }
            var handled = false;
            var output = new System.Text.StringBuilder();
            RustIntegration.Safe("FrameworkConsoleCommand", () =>
            {
                var text = ConsoleSystem.BuildCommand(strCommand, args);
                var parts = BetterRusted.Commands.BRCommandRegistry.Tokenize(text);
                if (parts.Count == 0)
                {
                    return;
                }
                var conn = options.Connection;
                var caller = conn == null ? null : BRGameObjects.TryGetPlayer(conn.userid);
                var call = BRGameObjects.ConsoleCall(parts[0].ToLowerInvariant(), parts.GetRange(1, parts.Count - 1).ToArray(), text, caller);
                handled = BRGamePipeline.ConsoleCommand(call, reply =>
                {
                    if (output.Length > 0)
                    {
                        output.Append('\n');
                    }
                    output.Append(reply);
                });
            });
            if (!handled)
            {
                return true;
            }
            var result = output.ToString();
            if (options.PrintOutput && result.Length > 0)
            {
                UnityEngine.Debug.Log(result);
            }
            __result = new ConsoleSystem.CommandResult(ConsoleSystem.CommandResultType.Success, result, Describe(head.ToLowerInvariant()));
            return false;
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
            if (DerivedHooks.ServerCommand.HasSubscribers && arg.cmd != null && DerivedHooks.Raise(DerivedHooks.ServerCommand, arg) != null)
            {
                __result = true;
                return false;
            }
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
