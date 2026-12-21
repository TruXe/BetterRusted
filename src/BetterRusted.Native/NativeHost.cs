using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Commands;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Logging;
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
                    FreeBuffer = Marshal.GetFunctionPointerForDelegate(FreeBufferDelegate)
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
            ulong otherSteamId, ulong entityNetId, string? prefab, float x, float y, float z)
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
                    Z = z
                };
                result = onHook((IntPtr)(&args));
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
                callback(userData, p.Handle, invocation, ctx.Player?.SteamId ?? 0, argv, (uint)ctx.Args.Length);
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
                        reg = BRHooks.PlayerChat.Subscribe(ctx, (pl, text, ch) => Dispatch(p, 7, pl.SteamId, pl.Name, text, (int)ch, 0, 0, null, 0, 0, 0), priority);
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
