using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Commands;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Storage;
using BetterRusted.Permissions;
using BetterRusted.Threading;

namespace BetterRusted.Native
{
    /// <summary>
    /// The br_host_api function table and its implementations. Every entry validates the plugin handle, the calling thread,
    /// every pointer and every length before acting; nothing from native code is trusted.
    /// </summary>
    internal static class NativeHost
    {
        private static readonly Dictionary<ulong, NativePlugin> Plugins = new Dictionary<ulong, NativePlugin>();
        private static readonly object Gate = new object();
        private static readonly HashSet<IntPtr> Allocations = new HashSet<IntPtr>();
        private static ulong _nextHandle;
        private static ulong _nextInvocation;
        private static IntPtr _table;

        private static readonly Interop.LogFn LogDelegate = Log;
        private static readonly Interop.RegisterCommandFn RegisterCommandDelegate = RegisterCommand;
        private static readonly Interop.CommandReplyFn CommandReplyDelegate = CommandReply;
        private static readonly Interop.SubscribeHookFn SubscribeHookDelegate = SubscribeHook;
        private static readonly Interop.RegisterPermissionFn RegisterPermissionDelegate = RegisterPermission;
        private static readonly Interop.HasPermissionFn HasPermissionDelegate = HasPermission;
        private static readonly Interop.SendChatFn SendChatDelegate = SendChat;
        private static readonly Interop.RunConsoleFn RunConsoleDelegate = RunConsole;
        private static readonly Interop.KvGetFn KvGetDelegate = KvGet;
        private static readonly Interop.KvSetFn KvSetDelegate = KvSet;
        private static readonly Interop.KvDeleteFn KvDeleteDelegate = KvDelete;
        private static readonly Interop.FreeBufferFn FreeBufferDelegate = FreeBuffer;
        private static readonly Interop.HookSetStringFn HookSetStringDelegate = HookSetString;
        private static readonly Interop.HookSetAmountFn HookSetAmountDelegate = HookSetAmount;
        private static readonly Interop.StringOutFn ConfigLoadDelegate = ConfigLoad;
        private static readonly Interop.IdOutFn PlayerGroupsDelegate = PlayerGroups;
        private static readonly Interop.GiveItemFn GiveItemDelegate = GiveItem;
        private static readonly Interop.IdStringFn CuiAddDelegate = CuiAdd;
        private static readonly Interop.IdStringFn CuiDestroyDelegate = CuiDestroy;
        private static readonly Interop.IdOutFn ContainerItemsDelegate = ContainerItems;
        private static readonly Interop.ContainerSetAmountFn ContainerSetAmountDelegate = ContainerSetAmount;
        private static readonly Interop.ContainerAddFn ContainerAddDelegate = ContainerAdd;
        private static readonly Interop.SpawnEntityFn SpawnEntityDelegate = SpawnEntity;
        private static readonly Interop.IdFn KillEntityDelegate = KillEntity;
        private static readonly Interop.OutFn MonumentsDelegate = Monuments;
        private static readonly Interop.IdOutFn PlayerStateDelegate = PlayerState;
        private static readonly Interop.TerrainHeightFn TerrainHeightDelegate = TerrainHeight;
        private static readonly Interop.EntitiesInRadiusFn EntitiesInRadiusDelegate = EntitiesInRadius;
        private static readonly Interop.IdStringFn VendingSetupDelegate = VendingSetup;
        private static readonly Interop.IdOutFn VendingOrdersDelegate = VendingOrders;
        private static readonly Interop.IdStringFn VendingAddOrdersDelegate = VendingAddOrders;
        private static readonly Interop.OutFn ItemsDelegate = Items;
        private static readonly Interop.ItemSetStackFn ItemSetStackDelegate = ItemSetStack;
        private static readonly Interop.TeamShareConfigureFn TeamShareConfigureDelegate = TeamShareConfigure;
        private static readonly Interop.TeamShareSetPlayerFn TeamShareSetPlayerDelegate = TeamShareSetPlayer;
        private static readonly Interop.TimerStartFn TimerStartDelegate = TimerStart;
        private static readonly Interop.IdFn TimerStopDelegate = TimerStop;
        private static readonly Interop.OutFn OnlinePlayersDelegate = OnlinePlayers;
        private static readonly Interop.MapMarkerAddFn MapMarkerAddDelegate = MapMarkerAdd;
        private static readonly Interop.MapMarkerUpdateFn MapMarkerUpdateDelegate = MapMarkerUpdate;
        private static ulong _nextTimer;

        /// <summary>Outputs a plugin may set while one hook call is dispatched to it.</summary>
        internal sealed class HookOutputs
        {
            public HookOutputs(int hook)
            {
                Hook = hook;
            }

            public int Hook { get; }
            public string? Text;
            public string? Name;
            public string? NameColor;
            public long? Amount;
        }

        // The hook call in progress (main thread only): which plugin may set outputs, and where they go.
        private static NativePlugin? _hookPlugin;
        private static HookOutputs? _hookOutputs;

        /// <summary>Pointer to the immutable host table, created on first use and never freed.</summary>
        public static IntPtr Table
        {
            get
            {
                if (_table != IntPtr.Zero)
                {
                    return _table;
                }
                var api = new Interop.BrHostApi
                {
                    StructSize = (uint)Marshal.SizeOf<Interop.BrHostApi>(),
                    ApiVersion = Interop.ApiVersion,
                    Log = Marshal.GetFunctionPointerForDelegate(LogDelegate),
                    RegisterCommand = Marshal.GetFunctionPointerForDelegate(RegisterCommandDelegate),
                    CommandReply = Marshal.GetFunctionPointerForDelegate(CommandReplyDelegate),
                    SubscribeHook = Marshal.GetFunctionPointerForDelegate(SubscribeHookDelegate),
                    RegisterPermission = Marshal.GetFunctionPointerForDelegate(RegisterPermissionDelegate),
                    HasPermission = Marshal.GetFunctionPointerForDelegate(HasPermissionDelegate),
                    SendChat = Marshal.GetFunctionPointerForDelegate(SendChatDelegate),
                    RunConsole = Marshal.GetFunctionPointerForDelegate(RunConsoleDelegate),
                    KvGet = Marshal.GetFunctionPointerForDelegate(KvGetDelegate),
                    KvSet = Marshal.GetFunctionPointerForDelegate(KvSetDelegate),
                    KvDelete = Marshal.GetFunctionPointerForDelegate(KvDeleteDelegate),
                    FreeBuffer = Marshal.GetFunctionPointerForDelegate(FreeBufferDelegate),
                    HookSetString = Marshal.GetFunctionPointerForDelegate(HookSetStringDelegate),
                    HookSetAmount = Marshal.GetFunctionPointerForDelegate(HookSetAmountDelegate),
                    ConfigLoad = Marshal.GetFunctionPointerForDelegate(ConfigLoadDelegate),
                    PlayerGroups = Marshal.GetFunctionPointerForDelegate(PlayerGroupsDelegate),
                    GiveItem = Marshal.GetFunctionPointerForDelegate(GiveItemDelegate),
                    CuiAdd = Marshal.GetFunctionPointerForDelegate(CuiAddDelegate),
                    CuiDestroy = Marshal.GetFunctionPointerForDelegate(CuiDestroyDelegate),
                    ContainerItems = Marshal.GetFunctionPointerForDelegate(ContainerItemsDelegate),
                    ContainerSetAmount = Marshal.GetFunctionPointerForDelegate(ContainerSetAmountDelegate),
                    ContainerAdd = Marshal.GetFunctionPointerForDelegate(ContainerAddDelegate),
                    SpawnEntity = Marshal.GetFunctionPointerForDelegate(SpawnEntityDelegate),
                    KillEntity = Marshal.GetFunctionPointerForDelegate(KillEntityDelegate),
                    Monuments = Marshal.GetFunctionPointerForDelegate(MonumentsDelegate),
                    PlayerState = Marshal.GetFunctionPointerForDelegate(PlayerStateDelegate),
                    TerrainHeight = Marshal.GetFunctionPointerForDelegate(TerrainHeightDelegate),
                    EntitiesInRadius = Marshal.GetFunctionPointerForDelegate(EntitiesInRadiusDelegate),
                    VendingSetup = Marshal.GetFunctionPointerForDelegate(VendingSetupDelegate),
                    VendingOrders = Marshal.GetFunctionPointerForDelegate(VendingOrdersDelegate),
                    VendingAddOrders = Marshal.GetFunctionPointerForDelegate(VendingAddOrdersDelegate),
                    Items = Marshal.GetFunctionPointerForDelegate(ItemsDelegate),
                    ItemSetStack = Marshal.GetFunctionPointerForDelegate(ItemSetStackDelegate),
                    TeamShareConfigure = Marshal.GetFunctionPointerForDelegate(TeamShareConfigureDelegate),
                    TeamShareSetPlayer = Marshal.GetFunctionPointerForDelegate(TeamShareSetPlayerDelegate),
                    TimerStart = Marshal.GetFunctionPointerForDelegate(TimerStartDelegate),
                    TimerStop = Marshal.GetFunctionPointerForDelegate(TimerStopDelegate),
                    OnlinePlayers = Marshal.GetFunctionPointerForDelegate(OnlinePlayersDelegate),
                    MapMarkerAdd = Marshal.GetFunctionPointerForDelegate(MapMarkerAddDelegate),
                    MapMarkerUpdate = Marshal.GetFunctionPointerForDelegate(MapMarkerUpdateDelegate)
                };
                var mem = Marshal.AllocHGlobal(Marshal.SizeOf<Interop.BrHostApi>());
                Marshal.StructureToPtr(api, mem, false);
                _table = mem;
                return mem;
            }
        }

        public static ulong Register(NativePlugin plugin)
        {
            lock (Gate)
            {
                var h = ++_nextHandle;
                Plugins[h] = plugin;
                plugin.Handle = h;
                return h;
            }
        }

        public static void Unregister(NativePlugin plugin)
        {
            lock (Gate)
            {
                Plugins.Remove(plugin.Handle);
            }
            plugin.Handle = 0;
        }

        /// <summary>Calls br_plugin_on_hook with arguments marshalled for the duration of the call.</summary>
        public static unsafe BRHookResult Dispatch(NativePlugin plugin, int hook, ulong steamId, string? playerName, string? text, int channel,
            ulong otherSteamId, ulong entityNetId, string? prefab, float x, float y, float z, long amount = 0, int kind = 0,
            HookOutputs? outputs = null, ulong ownerId = 0, float ax = 0, float ay = 0, float az = 0)
        {
            var onHook = plugin.OnHook;
            if (onHook == null || !plugin.IsLoaded)
            {
                return BRHookResult.Continue;
            }
            var nameBytes = Utf8(playerName);
            var textBytes = Utf8(text);
            var prefabBytes = Utf8(prefab);
            int result;
            fixed (byte* pName = nameBytes)
            fixed (byte* pText = textBytes)
            fixed (byte* pPrefab = prefabBytes)
            {
                var args = new Interop.BrHookArgs
                {
                    StructSize = (uint)sizeof(Interop.BrHookArgs),
                    Hook = hook,
                    SteamId = steamId,
                    PlayerName = new Interop.BrString { Data = (IntPtr)pName, Len = (UIntPtr)nameBytes.Length },
                    Text = new Interop.BrString { Data = (IntPtr)pText, Len = (UIntPtr)textBytes.Length },
                    Channel = channel,
                    OtherSteamId = otherSteamId,
                    EntityNetId = entityNetId,
                    EntityPrefab = new Interop.BrString { Data = (IntPtr)pPrefab, Len = (UIntPtr)prefabBytes.Length },
                    X = x,
                    Y = y,
                    Z = z,
                    Amount = amount,
                    Kind = kind,
                    OwnerId = ownerId,
                    AttackerX = ax,
                    AttackerY = ay,
                    AttackerZ = az
                };
                var prevPlugin = _hookPlugin;
                var prevOutputs = _hookOutputs;
                _hookPlugin = plugin;
                _hookOutputs = outputs;
                var guard = NativeCrashGuard.Enter(plugin.Info.Name, hook);
                try
                {
                    result = onHook((IntPtr)(&args));
                }
                finally
                {
                    NativeCrashGuard.Exit(guard);
                    _hookPlugin = prevPlugin;
                    _hookOutputs = prevOutputs;
                }
            }
            return result == 1 ? BRHookResult.Cancel : BRHookResult.Continue;
        }

        private static byte[] Utf8(string? s) => string.IsNullOrEmpty(s) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(s);

        private static bool TryGet(ulong self, bool requireMainThread, out NativePlugin plugin, out int error)
        {
            lock (Gate)
            {
                if (!Plugins.TryGetValue(self, out plugin!))
                {
                    error = Interop.ErrUnknownHandle;
                    return false;
                }
            }
            if (requireMainThread && MainThread.IsInitialized && !MainThread.IsMainThread)
            {
                error = Interop.ErrWrongThread;
                return false;
            }
            error = Interop.Ok;
            return true;
        }

        /// <summary>
        /// Capability check for host functions that change the game. Plugins without a manifest are unrestricted; a refused call
        /// returns BR_ERR_UNAVAILABLE and is logged once per function.
        /// </summary>
        private static bool Allowed(NativePlugin plugin, string capability, string function)
        {
            var caps = plugin.Info.Capabilities;
            if (caps == null || caps.Contains(capability))
            {
                return true;
            }
            if (plugin.DeniedLogged.Add(function))
            {
                BRLog.Warning(plugin.Info.Name, "Host call " + function + " refused: the plugin manifest does not declare the '" + capability + "' capability");
            }
            return false;
        }

        private static int Guard(Func<int> body, NativePlugin plugin, string operation)
        {
            try
            {
                return body();
            }
            catch (Exception ex)
            {
                BRLog.Error(plugin.Info.Name, "Host call " + operation + " failed", ex);
                return Interop.ErrInternal;
            }
        }

        private static void Log(ulong self, int level, IntPtr message, UIntPtr len)
        {
            if (!TryGet(self, false, out var p, out _))
            {
                return;
            }
            if (!Interop.TryReadString(message, len, Interop.MaxStringBytes, out var text))
            {
                text = "(invalid log message pointer or length)";
            }
            var lvl = level < 0 || level > 3 ? BRLogLevel.Info : (BRLogLevel)level;
            BRLog.Write(lvl, p.Info.Name, text);
        }

        private static int RegisterCommand(ulong self, int isChat, IntPtr name, UIntPtr nameLen, IntPtr permission, UIntPtr permissionLen, IntPtr fn, IntPtr userData)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "commands", "RegisterCommand"))
            {
                return Interop.ErrUnavailable;
            }
            if (fn == IntPtr.Zero ||
                !Interop.TryReadString(name, nameLen, 64, out var cmdName) || cmdName.Length == 0 ||
                !Interop.TryReadString(permission, permissionLen, 96, out var perm))
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                var callback = Marshal.GetDelegateForFunctionPointer<Interop.CommandFn>(fn);
                BRCommandHandler handler = ctx => InvokeCommand(p, callback, userData, ctx);
                try
                {
                    var reg = isChat != 0
                        ? BRServices.Commands.RegisterChat(p.Context!, cmdName, handler, perm.Length == 0 ? null : perm)
                        : BRServices.Commands.RegisterConsole(p.Context!, cmdName, handler, perm.Length == 0 ? null : perm);
                    p.Context!.Track(reg);
                    p.CommandCallbacks.Add(callback);
                    return Interop.Ok;
                }
                catch (InvalidOperationException)
                {
                    return Interop.ErrConflict;
                }
                catch (ArgumentException)
                {
                    return Interop.ErrInvalidArgument;
                }
            }, p, "register_command");
        }

        private static void InvokeCommand(NativePlugin p, Interop.CommandFn callback, IntPtr userData, BRCommandContext ctx)
        {
            if (!p.IsLoaded)
            {
                return;
            }
            var invocation = ++_nextInvocation;
            var allocations = new List<IntPtr>(ctx.Args.Length + 1);
            var argv = IntPtr.Zero;
            p.Invocations[invocation] = ctx.Reply;
            try
            {
                var size = Marshal.SizeOf<Interop.BrString>();
                if (ctx.Args.Length > 0)
                {
                    argv = Marshal.AllocHGlobal(size * ctx.Args.Length);
                    for (var i = 0; i < ctx.Args.Length; i++)
                    {
                        var bytes = Encoding.UTF8.GetBytes(ctx.Args[i]);
                        var mem = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
                        allocations.Add(mem);
                        Marshal.Copy(bytes, 0, mem, bytes.Length);
                        Marshal.StructureToPtr(new Interop.BrString { Data = mem, Len = (UIntPtr)bytes.Length }, argv + i * size, false);
                    }
                }
                var guard = NativeCrashGuard.Enter(p.Info.Name, -3);
                try
                {
                    callback(userData, p.Handle, invocation, ctx.Player?.SteamId ?? 0, argv, (uint)ctx.Args.Length);
                }
                finally
                {
                    NativeCrashGuard.Exit(guard);
                }
            }
            finally
            {
                p.Invocations.Remove(invocation);
                foreach (var a in allocations)
                {
                    Marshal.FreeHGlobal(a);
                }
                if (argv != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(argv);
                }
            }
        }

        private static int CommandReply(ulong self, ulong invocation, IntPtr text, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!p.Invocations.TryGetValue(invocation, out var reply))
            {
                return Interop.ErrNotFound;
            }
            if (!Interop.TryReadString(text, len, Interop.MaxStringBytes, out var s))
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                reply(s);
                return Interop.Ok;
            }, p, "command_reply");
        }

        private static int SubscribeHook(ulong self, int hook, int priority)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            return Guard(() =>
            {
                var ctx = p.Context!;
                IDisposable reg;
                switch (hook)
                {
                    case 1: reg = BRHooks.ServerInit.Subscribe(ctx, () => Dispatch(p, 1, 0, null, null, 0, 0, 0, null, 0, 0, 0), priority); break;
                    case 2: reg = BRHooks.ServerReady.Subscribe(ctx, () => Dispatch(p, 2, 0, null, null, 0, 0, 0, null, 0, 0, 0), priority); break;
                    case 3: reg = BRHooks.ServerShutdown.Subscribe(ctx, () => Dispatch(p, 3, 0, null, null, 0, 0, 0, null, 0, 0, 0), priority); break;
                    case 4:
                        reg = BRHooks.PlayerConnecting.Subscribe(ctx, c => Dispatch(p, 4, c.SteamId, c.Name, c.Address, 0, 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 5:
                        reg = BRHooks.PlayerConnected.Subscribe(ctx, pl => Dispatch(p, 5, pl.SteamId, pl.Name, pl.Address, 0, 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 6:
                        reg = BRHooks.PlayerDisconnected.Subscribe(ctx, (pl, why) => Dispatch(p, 6, pl.SteamId, pl.Name, why, 0, 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 7:
                        reg = BRHooks.PlayerChat.Subscribe(ctx, (pl, text, ch) =>
                        {
                            var o = new HookOutputs(7);
                            var r = Dispatch(p, 7, pl.SteamId, pl.Name, text, (int)ch, 0, 0, null, 0, 0, 0, 0, 0, o);
                            if (r.Action == BRHookAction.Cancel)
                            {
                                return r;
                            }
                            return o.Text != null ? BRHookResult.Override(o.Text) : BRHookResult.Continue;
                        }, priority);
                        break;
                    case 8:
                        reg = BRHooks.ConsoleCommand.Subscribe(ctx, c => Dispatch(p, 8, c.Caller?.SteamId ?? 0, c.Caller?.Name, c.FullText, 0, 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 9:
                        reg = BRHooks.EntitySpawned.Subscribe(ctx, e => Dispatch(p, 9, 0, null, null, 0, 0, e.NetId, e.PrefabName, e.X, e.Y, e.Z), priority);
                        break;
                    case 10:
                        reg = BRHooks.EntityKilled.Subscribe(ctx, e => Dispatch(p, 10, 0, null, null, 0, 0, e.NetId, e.PrefabName, e.X, e.Y, e.Z), priority);
                        break;
                    case 11:
                        reg = BRHooks.PlayerDeath.Subscribe(ctx,
                            (v, d) => Dispatch(p, 11, v.SteamId, v.Name, d.Weapon, 0, d.Attacker?.SteamId ?? 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 12:
                        reg = BRHooks.PlayerChatFormat.Subscribe(ctx, f =>
                        {
                            var o = new HookOutputs(12);
                            Dispatch(p, 12, f.Player.SteamId, f.Name, f.Message, (int)f.Channel, 0, 0, null, 0, 0, 0, 0, 0, o);
                            if (o.Text != null)
                            {
                                f.Message = o.Text;
                            }
                            if (o.Name != null)
                            {
                                f.Name = o.Name;
                            }
                            if (o.NameColor != null)
                            {
                                f.NameColor = o.NameColor;
                            }
                            return BRHookResult.Continue;
                        }, priority);
                        break;
                    case 13:
                        reg = BRHooks.GatherItem.Subscribe(ctx, g =>
                        {
                            var o = new HookOutputs(13);
                            Dispatch(p, 13, g.Player?.SteamId ?? 0, g.Player?.Name, g.Item, 0, 0, g.SourceNetId, g.SourcePrefab, 0, 0, 0,
                                g.Amount, (int)g.Kind, o);
                            if (o.Amount.HasValue)
                            {
                                g.Amount = (int)Math.Max(0, Math.Min(int.MaxValue, o.Amount.Value));
                            }
                            return BRHookResult.Continue;
                        }, priority);
                        break;
                    case 14:
                        reg = BRHooks.LootSpawned.Subscribe(ctx, e => Dispatch(p, 14, 0, null, null, 0, 0, e.NetId, e.PrefabName, e.X, e.Y, e.Z), priority);
                        break;
                    case 15:
                        reg = BRHooks.PlayerRespawned.Subscribe(ctx, pl => Dispatch(p, 15, pl.SteamId, pl.Name, null, 0, 0, 0, null, 0, 0, 0), priority);
                        break;
                    case 16:
                        reg = BRHooks.WorldPrefabSpawn.Subscribe(ctx, w => Dispatch(p, 16, 0, null, w.Category, 0, 0, 0, w.Path, w.X, w.Y, w.Z), priority);
                        break;
                    case 18:
                        reg = BRHooks.EntityDamage.Subscribe(ctx, d => Dispatch(p, 18, d.VictimPlayerId, null, d.DamageType, 0, d.AttackerId,
                            d.VictimNetId, d.VictimPrefab, d.X, d.Y, d.Z, (long)Math.Round(d.Amount), (int)d.VictimKind, null,
                            d.VictimOwnerId, d.AttackerX, d.AttackerY, d.AttackerZ), priority);
                        break;
                    case 17:
                        reg = BRHooks.WorldGenMonument.Subscribe(ctx, w => Dispatch(p, 17, 0, null, w.Category, 0, 0, 0, w.Path, 0, 0, 0), priority);
                        break;
                    default:
                        return Interop.ErrInvalidArgument;
                }
                ctx.Track(reg);
                return Interop.Ok;
            }, p, "subscribe_hook");
        }

        private static int RegisterPermission(ulong self, IntPtr permission, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "permissions", "RegisterPermission"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(permission, len, 96, out var perm))
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                try
                {
                    BRServices.Permissions.Register(p.Context!, perm);
                    return Interop.Ok;
                }
                catch (ArgumentException)
                {
                    return Interop.ErrInvalidArgument;
                }
            }, p, "register_permission");
        }

        private static int HasPermission(ulong self, ulong steamId, IntPtr permission, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Interop.TryReadString(permission, len, 96, out var perm) || perm.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() => BRServices.Permissions.HasPermission(steamId, perm) ? 1 : 0, p, "has_permission");
        }

        private static int SendChat(ulong self, ulong steamId, IntPtr text, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "chat", "SendChat"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(text, len, 4096, out var s))
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                if (steamId == 0)
                {
                    BRServices.Game.Broadcast(s);
                    return Interop.Ok;
                }
                var player = BRServices.Game.FindPlayer(steamId);
                if (player == null || !player.IsConnected)
                {
                    return Interop.ErrNotFound;
                }
                BRServices.Game.SendChat(player, s);
                return Interop.Ok;
            }, p, "send_chat");
        }

        private static int RunConsole(ulong self, IntPtr command, UIntPtr len, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "console", "RunConsole"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(command, len, 4096, out var cmd) || cmd.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                var output = BRServices.Game.RunConsoleCommand(cmd);
                if (outBuffer != IntPtr.Zero)
                {
                    WriteBuffer(outBuffer, output);
                }
                return Interop.Ok;
            }, p, "run_console");
        }

        private static int KvGet(ulong self, IntPtr key, UIntPtr keyLen, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero || !Interop.TryReadString(key, keyLen, 190, out var k) || k.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            if (!p.Kv.TryGetValue(k, out var value))
            {
                return Interop.ErrNotFound;
            }
            return Guard(() =>
            {
                WriteBuffer(outBuffer, value);
                return Interop.Ok;
            }, p, "kv_get");
        }

        private static int KvSet(ulong self, IntPtr key, UIntPtr keyLen, IntPtr value, UIntPtr valueLen)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "storage", "KvSet"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(key, keyLen, 190, out var k) || k.Length == 0 ||
                !Interop.TryReadString(value, valueLen, Interop.MaxValueBytes, out var v))
            {
                return Interop.ErrInvalidArgument;
            }
            p.Kv[k] = v;
            var store = BRServices.DataStore;
            if (store == null)
            {
                return Interop.ErrUnavailable;
            }
            var name = p.Info.Name;
            Task.Run(async () =>
            {
                try
                {
                    await store.SetAsync(name, k, v).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    BRLog.Error(name, "Persisting key '" + k + "' failed", ex);
                }
            });
            return Interop.Ok;
        }

        private static int KvDelete(ulong self, IntPtr key, UIntPtr keyLen)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "storage", "KvDelete"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(key, keyLen, 190, out var k) || k.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            if (!p.Kv.Remove(k))
            {
                return Interop.ErrNotFound;
            }
            var store = BRServices.DataStore;
            var name = p.Info.Name;
            if (store != null)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        await store.DeleteAsync(name, k).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        BRLog.Error(name, "Deleting key '" + k + "' failed", ex);
                    }
                });
            }
            return Interop.Ok;
        }

        // ---- 1.1 ----

        private static int HookSetString(ulong self, int field, IntPtr text, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            var o = _hookOutputs;
            if (o == null || !ReferenceEquals(_hookPlugin, p))
            {
                return Interop.ErrNotFound;
            }
            if (!Interop.TryReadString(text, len, 4096, out var s))
            {
                return Interop.ErrInvalidArgument;
            }
            switch (field)
            {
                case 1 when o.Hook == 7 || o.Hook == 12:
                    o.Text = s;
                    return Interop.Ok;
                case 2 when o.Hook == 12:
                    o.Name = s;
                    return Interop.Ok;
                case 3 when o.Hook == 12:
                    if (!Permissions.BRGroup.IsValidColor(s) || s.Length == 0)
                    {
                        return Interop.ErrInvalidArgument;
                    }
                    o.NameColor = s;
                    return Interop.Ok;
                default:
                    return Interop.ErrInvalidArgument;
            }
        }

        private static int HookSetAmount(ulong self, long amount)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            var o = _hookOutputs;
            if (o == null || !ReferenceEquals(_hookPlugin, p))
            {
                return Interop.ErrNotFound;
            }
            if (o.Hook != 13)
            {
                return Interop.ErrInvalidArgument;
            }
            o.Amount = amount;
            return Interop.Ok;
        }

        private static int ConfigLoad(ulong self, IntPtr defaults, UIntPtr len, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero || !Interop.TryReadString(defaults, len, Interop.MaxValueBytes, out var json))
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                JsonObject defaultsObj;
                try
                {
                    defaultsObj = json.Length == 0 ? new JsonObject() : BRJson.ParseObject(json);
                }
                catch (JsonParseException ex)
                {
                    BRLog.Error(p.Info.Name, "config_load: defaults are not a JSON object: " + ex.Message);
                    return Interop.ErrInvalidArgument;
                }
                var cfg = new BRPluginConfig(BRServices.Paths.PluginConfigDir, p.Info.Name);
                try
                {
                    WriteBuffer(outBuffer, BRJson.Serialize(cfg.Load(defaultsObj)));
                }
                catch (JsonParseException ex)
                {
                    BRLog.Error(p.Info.Name, "Config file " + cfg.FilePath + " is not valid JSON; fix it in the admin panel: " + ex.Message);
                    return Interop.ErrInvalidArgument;
                }
                return Interop.Ok;
            }, p, "config_load");
        }

        private static int PlayerGroups(ulong self, ulong steamId, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                var perms = BRServices.Permissions;
                var names = new HashSet<string>(perms.PlayerGroups(steamId), StringComparer.Ordinal) { Permissions.BRPermissionService.DefaultGroup };
                var list = new List<object?>();
                foreach (var g in perms.Groups())
                {
                    if (names.Contains(g.Name))
                    {
                        list.Add(new JsonObject
                        {
                            ["name"] = g.Name,
                            ["title"] = g.Title,
                            ["rank"] = g.Rank,
                            ["chatPrefix"] = g.ChatPrefix,
                            ["chatColor"] = g.ChatColor
                        });
                    }
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            }, p, "player_groups");
        }

        private static int GiveItem(ulong self, ulong steamId, IntPtr shortname, UIntPtr len, int amount, ulong skin, int container)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "items", "GiveItem"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(shortname, len, 64, out var item) || item.Length == 0 || amount < 1 || container < 0 || container > 2)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "give_item", w => w.GiveItem(steamId, item, amount, skin, (BRItemContainer)container) ? Interop.Ok : 1);
        }

        private static int CuiAdd(ulong self, ulong steamId, IntPtr json, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "ui", "CuiAdd"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(json, len, Interop.MaxValueBytes, out var s) || s.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "cui_add", w =>
            {
                w.CuiAdd(steamId, s);
                return Interop.Ok;
            });
        }

        private static int CuiDestroy(ulong self, ulong steamId, IntPtr name, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "ui", "CuiDestroy"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(name, len, 256, out var s) || s.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "cui_destroy", w =>
            {
                w.CuiDestroy(steamId, s);
                return Interop.Ok;
            });
        }

        private static int ContainerItems(ulong self, ulong netId, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "container_items", w =>
            {
                var items = w.GetContainerItems(netId);
                if (items == null)
                {
                    return Interop.ErrNotFound;
                }
                var list = new List<object?>(items.Count);
                foreach (var i in items)
                {
                    list.Add(new JsonObject
                    {
                        ["slot"] = i.Slot,
                        ["item"] = i.Shortname,
                        ["amount"] = i.Amount,
                        ["category"] = i.Category,
                        ["maxStack"] = i.MaxStack,
                        ["skin"] = i.Skin
                    });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            });
        }

        private static int ContainerSetAmount(ulong self, ulong netId, int slot, int amount)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "items", "ContainerSetAmount"))
            {
                return Interop.ErrUnavailable;
            }
            if (slot < 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "container_set_amount", w =>
            {
                w.SetContainerItemAmount(netId, slot, amount);
                return Interop.Ok;
            });
        }

        private static int ContainerAdd(ulong self, ulong netId, IntPtr shortname, UIntPtr len, int amount)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "items", "ContainerAdd"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(shortname, len, 64, out var item) || item.Length == 0 || amount < 1)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "container_add", w => w.AddContainerItem(netId, item, amount) ? Interop.Ok : 1);
        }

        private static int SpawnEntity(ulong self, IntPtr prefab, UIntPtr len, float x, float y, float z, float rotY, IntPtr outNetId)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "entities", "SpawnEntity"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(prefab, len, 512, out var path) || path.Length == 0 ||
                float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsNaN(rotY))
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "spawn_entity", w =>
            {
                var id = w.SpawnEntity(path, x, y, z, rotY);
                if (outNetId != IntPtr.Zero)
                {
                    Marshal.WriteInt64(outNetId, (long)id);
                }
                return Interop.Ok;
            });
        }

        private static int KillEntity(ulong self, ulong netId)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "entities", "KillEntity"))
            {
                return Interop.ErrUnavailable;
            }
            return World(p, "kill_entity", w => w.KillEntity(netId) ? Interop.Ok : Interop.ErrNotFound);
        }

        private static int Monuments(ulong self, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "monuments", w =>
            {
                var list = new List<object?>();
                foreach (var m in w.Monuments())
                {
                    list.Add(new JsonObject
                    {
                        ["name"] = m.Name,
                        ["display"] = m.Display,
                        ["x"] = m.X,
                        ["y"] = m.Y,
                        ["z"] = m.Z,
                        ["rotY"] = m.RotationY,
                        ["radius"] = m.Radius
                    });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            });
        }

        private static int PlayerState(ulong self, ulong steamId, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "player_state", w =>
            {
                var st = w.PlayerState(steamId);
                if (st == null)
                {
                    return Interop.ErrNotFound;
                }
                WriteBuffer(outBuffer, BRJson.Serialize(new JsonObject
                {
                    ["x"] = st.X,
                    ["y"] = st.Y,
                    ["z"] = st.Z,
                    ["alive"] = st.Alive,
                    ["authLevel"] = st.AuthLevel,
                    ["yaw"] = st.Yaw
                }));
                return Interop.Ok;
            });
        }

        private static int TerrainHeight(ulong self, float x, float z, IntPtr outY)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outY == IntPtr.Zero || float.IsNaN(x) || float.IsNaN(z))
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "terrain_height", w =>
            {
                var y = w.TerrainHeight(x, z);
                Marshal.WriteInt32(outY, BitConverter.ToInt32(BitConverter.GetBytes(y), 0));
                return Interop.Ok;
            });
        }

        private static int EntitiesInRadius(ulong self, float x, float y, float z, float radius, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero || float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || !(radius > 0) || radius > 2000)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "entities_in_radius", w =>
            {
                var list = new List<object?>();
                foreach (var e in w.FindEntities(x, y, z, radius))
                {
                    list.Add(new JsonObject
                    {
                        ["id"] = e.NetId,
                        ["prefab"] = e.Prefab,
                        ["owner"] = e.OwnerId,
                        ["x"] = e.X,
                        ["y"] = e.Y,
                        ["z"] = e.Z,
                        ["rotY"] = e.RotationY
                    });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            });
        }

        private static int VendingOrders(ulong self, ulong netId, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "vending_orders", w =>
            {
                var list = new List<object?>();
                foreach (var o in w.GetVendingOrders(netId))
                {
                    list.Add(new JsonObject
                    {
                        ["sell"] = o.Order.SellItem,
                        ["sellAmount"] = o.Order.SellAmount,
                        ["currency"] = o.Order.CurrencyItem,
                        ["currencyAmount"] = o.Order.CurrencyAmount,
                        ["category"] = o.SellCategory,
                        ["blueprint"] = o.SellsBlueprint
                    });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            });
        }

        private static int VendingAddOrders(ulong self, ulong netId, IntPtr json, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "vending", "VendingAddOrders"))
            {
                return Interop.ErrUnavailable;
            }
            if (!TryParseOrders(p, json, len, out var spec, out var orders))
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "vending_add_orders", w => w.AddVendingOrders(netId, orders) ? Interop.Ok : 1);
        }

        private static int Items(ulong self, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "items", w =>
            {
                var list = new List<object?>();
                foreach (var i in w.Items())
                {
                    list.Add(new JsonObject
                    {
                        ["item"] = i.Shortname,
                        ["name"] = i.Name,
                        ["category"] = i.Category,
                        ["stack"] = i.Stack,
                        ["originalStack"] = i.OriginalStack
                    });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            });
        }

        private static int ItemSetStack(ulong self, IntPtr shortname, UIntPtr len, int size)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "items", "ItemSetStack"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(shortname, len, 64, out var item) || item.Length == 0 || size < 1 || size > 1000000)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "item_set_stack", w =>
            {
                w.SetItemStack(item, size);
                return Interop.Ok;
            });
        }

        private static int TimerStart(ulong self, double seconds, int repeat, IntPtr fn, IntPtr userData, IntPtr outId)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (fn == IntPtr.Zero || double.IsNaN(seconds) || seconds < 0.05 || seconds > 86400)
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                var callback = Marshal.GetDelegateForFunctionPointer<Interop.TimerFn>(fn);
                var id = ++_nextTimer;
                var generation = p.Generation;
                Action tick = () =>
                {
                    if (p.IsLoaded && p.Generation == generation)
                    {
                        var guard = NativeCrashGuard.Enter(p.Info.Name, -4);
                        try
                        {
                            callback(userData, p.Handle, id);
                        }
                        finally
                        {
                            NativeCrashGuard.Exit(guard);
                        }
                    }
                };
                var timer = repeat != 0 ? BRServices.Timers.Every(p.Context!, seconds, tick) : BRServices.Timers.Once(p.Context!, seconds, tick);
                p.TimerCallbacks.Add(callback);
                p.Timers[id] = timer;
                if (outId != IntPtr.Zero)
                {
                    Marshal.WriteInt64(outId, (long)id);
                }
                return Interop.Ok;
            }, p, "timer_start");
        }

        private static int TimerStop(ulong self, ulong id)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!p.Timers.TryGetValue(id, out var timer))
            {
                return Interop.ErrNotFound;
            }
            timer.Destroy();
            p.Timers.Remove(id);
            return Interop.Ok;
        }

        private static int OnlinePlayers(ulong self, IntPtr outBuffer)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (outBuffer == IntPtr.Zero)
            {
                return Interop.ErrInvalidArgument;
            }
            return Guard(() =>
            {
                var list = new List<object?>();
                foreach (var pl in BRServices.Game.OnlinePlayers)
                {
                    list.Add(new JsonObject { ["id"] = pl.SteamId, ["name"] = pl.Name });
                }
                WriteBuffer(outBuffer, BRJson.Serialize(list));
                return Interop.Ok;
            }, p, "online_players");
        }

        private static int MapMarkerAdd(ulong self, float x, float z, float radius, uint rgb, float alpha, IntPtr outId)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "map", "MapMarkerAdd"))
            {
                return Interop.ErrUnavailable;
            }
            if (float.IsNaN(x) || float.IsNaN(z) || !(radius > 0) || radius > 10000 || rgb > 0xFFFFFF)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "map_marker_add", w =>
            {
                var id = w.AddMapMarker(x, z, radius, rgb, alpha);
                if (outId != IntPtr.Zero)
                {
                    Marshal.WriteInt64(outId, (long)id);
                }
                return Interop.Ok;
            });
        }

        private static int MapMarkerUpdate(ulong self, ulong netId, float radius, uint rgb, float alpha)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "map", "MapMarkerUpdate"))
            {
                return Interop.ErrUnavailable;
            }
            if (!(radius > 0) || radius > 10000 || rgb > 0xFFFFFF)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "map_marker_update", w =>
            {
                w.UpdateMapMarker(netId, radius, rgb, alpha);
                return Interop.Ok;
            });
        }

        private static int TeamShareConfigure(ulong self, uint kinds, int defaultEnabled)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "teams", "TeamShareConfigure"))
            {
                return Interop.ErrUnavailable;
            }
            if ((kinds & ~15u) != 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "team_share_configure", w =>
            {
                w.ConfigureTeamShare((BRTeamShareKinds)kinds, defaultEnabled != 0);
                return Interop.Ok;
            });
        }

        private static int TeamShareSetPlayer(ulong self, ulong steamId, int enabled)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "teams", "TeamShareSetPlayer"))
            {
                return Interop.ErrUnavailable;
            }
            if (steamId == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            return World(p, "team_share_set_player", w =>
            {
                w.SetTeamShare(steamId, enabled != 0);
                return Interop.Ok;
            });
        }

        /// <summary>Parses {"orders":[{"sell","sellAmount","currency","currencyAmount"}], ...}.</summary>
        private static bool TryParseOrders(NativePlugin p, IntPtr json, UIntPtr len, out JsonObject spec, out List<BRVendingOrder> orders)
        {
            spec = new JsonObject();
            orders = new List<BRVendingOrder>();
            if (!Interop.TryReadString(json, len, 65536, out var text) || text.Length == 0)
            {
                return false;
            }
            try
            {
                spec = BRJson.ParseObject(text);
            }
            catch (JsonParseException ex)
            {
                BRLog.Warning(p.Info.Name, "vending orders: invalid JSON: " + ex.Message);
                return false;
            }
            if (spec["orders"] is List<object?> list)
            {
                foreach (var o in list)
                {
                    if (o is JsonObject j)
                    {
                        orders.Add(new BRVendingOrder
                        {
                            SellItem = j.GetString("sell") ?? string.Empty,
                            SellAmount = j.GetInt("sellAmount", 1),
                            CurrencyItem = j.GetString("currency") ?? string.Empty,
                            CurrencyAmount = j.GetInt("currencyAmount", 1)
                        });
                    }
                }
            }
            return true;
        }

        private static int VendingSetup(ulong self, ulong netId, IntPtr json, UIntPtr len)
        {
            if (!TryGet(self, true, out var p, out var err))
            {
                return err;
            }
            if (!Allowed(p, "vending", "VendingSetup"))
            {
                return Interop.ErrUnavailable;
            }
            if (!Interop.TryReadString(json, len, 65536, out var text) || text.Length == 0)
            {
                return Interop.ErrInvalidArgument;
            }
            JsonObject spec;
            try
            {
                spec = BRJson.ParseObject(text);
            }
            catch (JsonParseException ex)
            {
                BRLog.Warning(p.Info.Name, "vending_setup: invalid JSON: " + ex.Message);
                return Interop.ErrInvalidArgument;
            }
            var orders = new List<BRVendingOrder>();
            if (spec["orders"] is List<object?> list)
            {
                foreach (var o in list)
                {
                    if (o is JsonObject j)
                    {
                        orders.Add(new BRVendingOrder
                        {
                            SellItem = j.GetString("sell") ?? string.Empty,
                            SellAmount = j.GetInt("sellAmount", 1),
                            CurrencyItem = j.GetString("currency") ?? string.Empty,
                            CurrencyAmount = j.GetInt("currencyAmount", 1)
                        });
                    }
                }
            }
            var name = spec.GetString("name") ?? string.Empty;
            var infinite = spec.GetBool("infinite", true);
            return World(p, "vending_setup", w =>
            {
                w.SetupVendingMachine(netId, name, orders, infinite);
                return Interop.Ok;
            });
        }

        /// <summary>Runs a game-world call, mapping offline players to NOT_FOUND and bad items or prefabs to INVALID_ARGUMENT.</summary>
        private static int World(NativePlugin p, string operation, Func<IGameWorld, int> body)
        {
            var world = BRServices.World;
            if (world == null)
            {
                return Interop.ErrUnavailable;
            }
            return Guard(() =>
            {
                try
                {
                    return body(world);
                }
                catch (InvalidOperationException ex)
                {
                    BRLog.Debug(p.Info.Name, operation + ": " + ex.Message);
                    return Interop.ErrNotFound;
                }
                catch (ArgumentException ex)
                {
                    BRLog.Warning(p.Info.Name, operation + ": " + ex.Message);
                    return Interop.ErrInvalidArgument;
                }
            }, p, operation);
        }

        private static void WriteBuffer(IntPtr outBuffer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var mem = Marshal.AllocHGlobal(bytes.Length + 1);
            Marshal.Copy(bytes, 0, mem, bytes.Length);
            Marshal.WriteByte(mem, bytes.Length, 0);
            lock (Gate)
            {
                Allocations.Add(mem);
            }
            Marshal.StructureToPtr(new Interop.BrBuffer { Data = mem, Len = (UIntPtr)bytes.Length }, outBuffer, false);
        }

        private static void FreeBuffer(IntPtr buffer)
        {
            if (buffer == IntPtr.Zero)
            {
                return;
            }
            var b = Marshal.PtrToStructure<Interop.BrBuffer>(buffer);
            if (b.Data == IntPtr.Zero)
            {
                return;
            }
            bool owned;
            lock (Gate)
            {
                owned = Allocations.Remove(b.Data);
            }
            if (!owned)
            {
                BRLog.Error("NativeHost", "free_buffer called with a pointer the host did not allocate; ignored");
                return;
            }
            Marshal.FreeHGlobal(b.Data);
            Marshal.StructureToPtr(new Interop.BrBuffer(), buffer, false);
        }
    }
}
