using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterRusted.Native
{
    /// <summary>Managed mirrors of the structs and function pointer types in betterrusted_api.h.</summary>
    internal static class Interop
    {
        public const uint ApiVersion = 1;
        public const int MaxStringBytes = 64 * 1024;
        public const int MaxValueBytes = 1024 * 1024;

        public const int Ok = 0;
        public const int ErrInvalidArgument = -1;
        public const int ErrNotFound = -2;
        public const int ErrUnavailable = -3;
        public const int ErrConflict = -4;
        public const int ErrInternal = -5;
        public const int ErrWrongThread = -6;
        public const int ErrUnknownHandle = -7;

        [StructLayout(LayoutKind.Sequential)]
        public struct BrString
        {
            public IntPtr Data;
            public UIntPtr Len;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BrBuffer
        {
            public IntPtr Data;
            public UIntPtr Len;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BrHookArgs
        {
            public uint StructSize;
            public int Hook;
            public ulong SteamId;
            public BrString PlayerName;
            public BrString Text;
            public int Channel;
            public uint Reserved0;
            public ulong OtherSteamId;
            public ulong EntityNetId;
            public BrString EntityPrefab;
            public float X;
            public float Y;
            public float Z;
            public uint Reserved1;
            public long Amount;
            public int Kind;
            public uint Reserved2;
            public ulong OwnerId;
            public float AttackerX;
            public float AttackerY;
            public float AttackerZ;
            public uint Reserved3;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BrPluginMeta
        {
            public uint StructSize;
            public uint ApiVersion;
            public IntPtr Name;
            public IntPtr Version;
            public IntPtr Author;
            public IntPtr Description;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BrHostApi
        {
            public uint StructSize;
            public uint ApiVersion;
            public IntPtr Log;
            public IntPtr RegisterCommand;
            public IntPtr CommandReply;
            public IntPtr SubscribeHook;
            public IntPtr RegisterPermission;
            public IntPtr HasPermission;
            public IntPtr SendChat;
            public IntPtr RunConsole;
            public IntPtr KvGet;
            public IntPtr KvSet;
            public IntPtr KvDelete;
            public IntPtr FreeBuffer;
            public IntPtr HookSetString;
            public IntPtr HookSetAmount;
            public IntPtr ConfigLoad;
            public IntPtr PlayerGroups;
            public IntPtr GiveItem;
            public IntPtr CuiAdd;
            public IntPtr CuiDestroy;
            public IntPtr ContainerItems;
            public IntPtr ContainerSetAmount;
            public IntPtr ContainerAdd;
            public IntPtr SpawnEntity;
            public IntPtr KillEntity;
            public IntPtr Monuments;
            public IntPtr PlayerState;
            public IntPtr TerrainHeight;
            public IntPtr EntitiesInRadius;
            public IntPtr VendingSetup;
            public IntPtr VendingOrders;
            public IntPtr VendingAddOrders;
            public IntPtr Items;
            public IntPtr ItemSetStack;
            public IntPtr TeamShareConfigure;
            public IntPtr TeamShareSetPlayer;
            public IntPtr TimerStart;
            public IntPtr TimerStop;
            public IntPtr OnlinePlayers;
            public IntPtr MapMarkerAdd;
            public IntPtr MapMarkerUpdate;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr PluginInfoFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int PluginInitFn(IntPtr host, ulong self);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void PluginShutdownFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int PluginOnHookFn(IntPtr args);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void CommandFn(IntPtr userData, ulong self, ulong invocation, ulong callerSteamId, IntPtr args, uint argCount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void LogFn(ulong self, int level, IntPtr message, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int RegisterCommandFn(ulong self, int isChat, IntPtr name, UIntPtr nameLen, IntPtr permission, UIntPtr permissionLen, IntPtr fn, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int CommandReplyFn(ulong self, ulong invocation, IntPtr text, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int SubscribeHookFn(ulong self, int hook, int priority);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int RegisterPermissionFn(ulong self, IntPtr permission, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int HasPermissionFn(ulong self, ulong steamId, IntPtr permission, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int SendChatFn(ulong self, ulong steamId, IntPtr text, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int RunConsoleFn(ulong self, IntPtr command, UIntPtr len, IntPtr outBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int KvGetFn(ulong self, IntPtr key, UIntPtr keyLen, IntPtr outBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int KvSetFn(ulong self, IntPtr key, UIntPtr keyLen, IntPtr value, UIntPtr valueLen);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int KvDeleteFn(ulong self, IntPtr key, UIntPtr keyLen);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void FreeBufferFn(IntPtr buffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int HookSetStringFn(ulong self, int field, IntPtr text, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int HookSetAmountFn(ulong self, long amount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int StringOutFn(ulong self, IntPtr text, UIntPtr len, IntPtr outBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int IdOutFn(ulong self, ulong id, IntPtr outBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int OutFn(ulong self, IntPtr outBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GiveItemFn(ulong self, ulong steamId, IntPtr shortname, UIntPtr len, int amount, ulong skin, int container);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int IdStringFn(ulong self, ulong id, IntPtr text, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int ContainerSetAmountFn(ulong self, ulong netId, int slot, int amount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int ContainerAddFn(ulong self, ulong netId, IntPtr shortname, UIntPtr len, int amount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int SpawnEntityFn(ulong self, IntPtr prefab, UIntPtr len, float x, float y, float z, float rotY, IntPtr outNetId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int IdFn(ulong self, ulong id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int TerrainHeightFn(ulong self, float x, float z, IntPtr outY);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void TimerFn(IntPtr userData, ulong self, ulong timerId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int TimerStartFn(ulong self, double seconds, int repeat, IntPtr fn, IntPtr userData, IntPtr outId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int MapMarkerAddFn(ulong self, float x, float z, float radius, uint rgb, float alpha, IntPtr outId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int MapMarkerUpdateFn(ulong self, ulong netId, float radius, uint rgb, float alpha);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int TeamShareConfigureFn(ulong self, uint kinds, int defaultEnabled);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int TeamShareSetPlayerFn(ulong self, ulong steamId, int enabled);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int ItemSetStackFn(ulong self, IntPtr shortname, UIntPtr len, int size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int EntitiesInRadiusFn(ulong self, float x, float y, float z, float radius, IntPtr outBuffer);

        /// <summary>Reads a length-delimited UTF-8 string from native memory, validating pointer and length.</summary>
        public static bool TryReadString(IntPtr data, UIntPtr len, int maxBytes, out string value)
        {
            value = string.Empty;
            var n = len.ToUInt64();
            if (n == 0)
            {
                return true;
            }
            if (data == IntPtr.Zero || n > (ulong)maxBytes)
            {
                return false;
            }
            var bytes = new byte[(int)n];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            value = Encoding.UTF8.GetString(bytes);
            return true;
        }

        /// <summary>Reads a NUL-terminated UTF-8 string of at most <paramref name="maxBytes"/> bytes.</summary>
        public static bool TryReadCString(IntPtr data, int maxBytes, out string value)
        {
            value = string.Empty;
            if (data == IntPtr.Zero)
            {
                return false;
            }
            var len = 0;
            while (len <= maxBytes && Marshal.ReadByte(data, len) != 0)
            {
                len++;
            }
            if (len > maxBytes)
            {
                return false;
            }
            var bytes = new byte[len];
            Marshal.Copy(data, bytes, 0, len);
            value = Encoding.UTF8.GetString(bytes);
            return true;
        }
    }
}
