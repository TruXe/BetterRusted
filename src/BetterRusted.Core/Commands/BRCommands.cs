using System;
using System.Collections.Generic;
using System.Text;
using BetterRusted.Game;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Commands
{
    /// <summary>Where a command was invoked from.</summary>
    public enum BRCommandSource
    {
        /// <summary>A player typed /name in chat.</summary>
        Chat,
        /// <summary>A player or the server console ran it as a console command.</summary>
        Console,
        /// <summary>The admin panel console.</summary>
        AdminPanel
    }

    /// <summary>Context passed to a command handler.</summary>
    public sealed class BRCommandContext
    {
        private readonly Action<string> _reply;

        internal BRCommandContext(string name, string[] args, BRPlayer? player, BRCommandSource source, Action<string> reply)
        {
            Name = name;
            Args = args;
            Player = player;
            Source = source;
            _reply = reply;
        }

        /// <summary>Command name as registered.</summary>
        public string Name { get; }

        /// <summary>Arguments; quoted arguments are kept together.</summary>
        public string[] Args { get; }

        /// <summary>Invoking player, or null for the server console and admin panel.</summary>
        public BRPlayer? Player { get; }

        /// <summary>Invocation source.</summary>
        public BRCommandSource Source { get; }

        /// <summary>True when invoked by the server itself rather than a player.</summary>
        public bool IsServer => Player == null;

        /// <summary>Sends text back to the invoker.</summary>
        public void Reply(string text) => _reply(text);
    }

    /// <summary>Handler of a chat or console command.</summary>
    public delegate void BRCommandHandler(BRCommandContext context);

    /// <summary>Registered command metadata.</summary>
    public sealed class BRCommandInfo
    {
        internal BRCommandInfo(string name, bool isChat, string? permission, string description, IBRPluginOwner owner, BRCommandHandler handler)
        {
            Name = name;
            IsChat = isChat;
            Permission = permission;
            Description = description;
            Owner = owner;
            Handler = handler;
        }

        /// <summary>Lower-case name without prefix.</summary>
        public string Name { get; }

        /// <summary>True for chat commands, false for console commands.</summary>
        public bool IsChat { get; }

        /// <summary>Required permission, or null.</summary>
        public string? Permission { get; }

        /// <summary>Help text.</summary>
        public string Description { get; }

        /// <summary>Owner plugin.</summary>
        public IBRPluginOwner Owner { get; }

        internal BRCommandHandler Handler { get; }
    }

    /// <summary>Chat and console command registry. All dispatch happens on the main thread.</summary>
    public sealed class BRCommandRegistry
    {
        private readonly object _gate = new object();
        private Dictionary<string, BRCommandInfo> _chat = new Dictionary<string, BRCommandInfo>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, BRCommandInfo> _console = new Dictionary<string, BRCommandInfo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Registers a chat command invoked as /name. Throws when the name is taken.</summary>
        public IDisposable RegisterChat(IBRPluginOwner owner, string name, BRCommandHandler handler, string? permission = null, string description = "") =>
            Register(owner, name, handler, permission, description, true);

        /// <summary>Registers a console command. Names may contain a dot prefix such as "myplugin.reset".</summary>
        public IDisposable RegisterConsole(IBRPluginOwner owner, string name, BRCommandHandler handler, string? permission = null, string description = "") =>
            Register(owner, name, handler, permission, description, false);

        /// <summary>All registered commands.</summary>
        public List<BRCommandInfo> List()
        {
            var list = new List<BRCommandInfo>(_chat.Values);
            list.AddRange(_console.Values);
            return list;
        }

        /// <summary>Removes every command of an owner.</summary>
        public int RemoveAll(IBRPluginOwner owner)
        {
            lock (_gate)
            {
                var removed = 0;
                _chat = Filter(_chat, owner, ref removed);
                _console = Filter(_console, owner, ref removed);
                return removed;
            }
        }

        /// <summary>
        /// Handles a chat line. Returns true when the line was a registered /command (and must not be broadcast).
        /// Unknown /commands return false so other handlers and the game may see them.
        /// </summary>
        public bool TryDispatchChat(BRPlayer player, string message)
        {
            if (message.Length < 2 || message[0] != '/')
            {
                return false;
            }
            var parts = Tokenize(message.Substring(1));
            if (parts.Count == 0 || !_chat.TryGetValue(parts[0], out var cmd))
            {
                return false;
            }
            Invoke(cmd, parts, player, BRCommandSource.Chat, player.Message);
            return true;
        }

        /// <summary>Handles a console command. Returns true when it matched a registered command.</summary>
        public bool HasConsole(string commandName) => _console.ContainsKey(commandName);

        /// <summary>Runs a registered console command. Returns false when no such command is registered.</summary>
        public bool TryDispatchConsole(string commandName, string[] args, BRPlayer? caller, BRCommandSource source, Action<string> reply)
        {
            if (!_console.TryGetValue(commandName, out var cmd))
            {
                return false;
            }
            var parts = new List<string>(args.Length + 1) { commandName };
            parts.AddRange(args);
            Invoke(cmd, parts, caller, source, reply);
            return true;
        }

        /// <summary>Splits a command line on whitespace, keeping "quoted strings" together. Backslash escapes a quote.</summary>
        public static List<string> Tokenize(string line)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            var hasToken = false;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    hasToken = true;
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = !inQuotes;
                    hasToken = true;
                }
                else if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (hasToken)
                    {
                        result.Add(sb.ToString());
                        sb.Clear();
                        hasToken = false;
                    }
                }
                else
                {
                    sb.Append(c);
                    hasToken = true;
                }
            }
            if (hasToken)
            {
                result.Add(sb.ToString());
            }
            return result;
        }

        private IDisposable Register(IBRPluginOwner owner, string name, BRCommandHandler handler, string? permission, string description, bool chat)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { ' ', '\t', '"', '/' }) >= 0)
            {
                throw new ArgumentException("Invalid command name '" + name + "'");
            }
            var info = new BRCommandInfo(name.ToLowerInvariant(), chat, permission, description ?? string.Empty, owner, handler ?? throw new ArgumentNullException(nameof(handler)));
            lock (_gate)
            {
                var map = new Dictionary<string, BRCommandInfo>(chat ? _chat : _console, StringComparer.OrdinalIgnoreCase);
                if (map.TryGetValue(info.Name, out var existing))
                {
                    throw new InvalidOperationException("Command '" + info.Name + "' is already registered by " + existing.Owner.Name);
                }
                map[info.Name] = info;
                if (chat)
                {
                    _chat = map;
                }
                else
                {
                    _console = map;
                }
            }
            return new Registration(this, info);
        }

        private void Unregister(BRCommandInfo info)
        {
            lock (_gate)
            {
                var source = info.IsChat ? _chat : _console;
                if (!source.TryGetValue(info.Name, out var current) || !ReferenceEquals(current, info))
                {
                    return;
                }
                var map = new Dictionary<string, BRCommandInfo>(source, StringComparer.OrdinalIgnoreCase);
                map.Remove(info.Name);
                if (info.IsChat)
                {
                    _chat = map;
                }
                else
                {
                    _console = map;
                }
            }
        }

        private static void Invoke(BRCommandInfo cmd, List<string> parts, BRPlayer? player, BRCommandSource source, Action<string> reply)
        {
            if (cmd.Permission != null && player != null && !BRServices.Permissions.HasPermission(player.SteamId, cmd.Permission))
            {
                reply("You do not have permission to use this command.");
                return;
            }
            var args = parts.GetRange(1, parts.Count - 1).ToArray();
            var started = Hooks.BRProfiler.Begin();
            var failed = false;
            try
            {
                cmd.Handler(new BRCommandContext(cmd.Name, args, player, source, reply));
            }
            catch (Exception ex)
            {
                failed = true;
                BRLog.Error(cmd.Owner.Name, "Command '" + cmd.Name + "' threw", ex);
                reply("Command failed; see server log.");
            }
            Hooks.BRProfiler.For(cmd.Owner, "commands").Record(started, failed);
        }

        private static Dictionary<string, BRCommandInfo> Filter(Dictionary<string, BRCommandInfo> map, IBRPluginOwner owner, ref int removed)
        {
            var next = new Dictionary<string, BRCommandInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in map)
            {
                if (ReferenceEquals(kv.Value.Owner, owner))
                {
                    removed++;
                }
                else
                {
                    next[kv.Key] = kv.Value;
                }
            }
            return next;
        }

        private sealed class Registration : IDisposable
        {
            private BRCommandRegistry? _registry;
            private readonly BRCommandInfo _info;

            public Registration(BRCommandRegistry registry, BRCommandInfo info)
            {
                _registry = registry;
                _info = info;
            }

            public void Dispose()
            {
                _registry?.Unregister(_info);
                _registry = null;
            }
        }
    }
}
