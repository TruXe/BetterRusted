using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using BetterRusted.Logging;

namespace BetterRusted.Native
{
    /// <summary>
    /// Crash-loop protection for native plugins. A crash inside native code (access violation, stack overflow) kills the server
    /// process and cannot be caught in-process. Instead, before every call into a plugin the guard writes the plugin's slot and
    /// the hook id into a memory-mapped file; the operating system flushes that page to disk even when the process dies. On the
    /// next start a non-zero slot names the plugin that was running when the server crashed, and the runtime does not load it
    /// again until an admin re-enables it. Cost per call: two memory writes.
    /// </summary>
    internal static class NativeCrashGuard
    {
        private const int Magic = 0x42524347; // "BRCG"
        private const int OffMagic = 0;
        private const int OffSlot = 4;
        private const int OffHook = 8;
        private const long Size = 4096;

        private static MemoryMappedFile? _file;
        private static MemoryMappedViewAccessor? _view;
        private static string _slotsPath = string.Empty;
        private static string _disabledPath = string.Empty;
        private static readonly Dictionary<string, int> Slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> Disabled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The plugin and hook a crash happened in, read at startup; null after a clean run.</summary>
        internal static (string plugin, int hook)? LastCrash { get; private set; }

        /// <summary>
        /// Opens the guard file in <paramref name="stateDirectory"/>, reads the previous run's state and arms the guard.
        /// A plugin found in a crash is added to the disabled list. Never throws: without the guard, plugins still load.
        /// </summary>
        internal static void Start(string stateDirectory)
        {
            LastCrash = null;
            try
            {
                Directory.CreateDirectory(stateDirectory);
                var path = Path.Combine(stateDirectory, "native-crash-guard.bin");
                _slotsPath = Path.Combine(stateDirectory, "native-crash-slots.txt");
                _disabledPath = Path.Combine(stateDirectory, "native-disabled.txt");
                LoadDisabled();
                var previousSlots = File.Exists(_slotsPath) ? ReadSlots(_slotsPath) : new Dictionary<int, string>();
                if (File.Exists(path))
                {
                    var bytes = File.ReadAllBytes(path);
                    if (bytes.Length >= 12 && BitConverter.ToInt32(bytes, OffMagic) == Magic)
                    {
                        var slot = BitConverter.ToInt32(bytes, OffSlot);
                        var hook = BitConverter.ToInt32(bytes, OffHook);
                        if (slot != 0 && previousSlots.TryGetValue(slot, out var name))
                        {
                            LastCrash = (name, hook);
                            var reason = "The server crashed while running this plugin (" + HookName(hook) + ") on " +
                                         File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm") + ". Disabled to stop a crash loop; load it from the panel to re-enable.";
                            Disabled[name] = reason;
                            SaveDisabled();
                            BRLog.Error("NativePlugins", name + ": " + reason);
                        }
                    }
                }
                File.WriteAllText(_slotsPath, string.Empty);
                _file = MemoryMappedFile.CreateFromFile(path, FileMode.Create, null, Size, MemoryMappedFileAccess.ReadWrite);
                _view = _file.CreateViewAccessor(0, Size);
                _view.Write(OffMagic, Magic);
                _view.Write(OffSlot, 0);
                _view.Write(OffHook, 0);
                _view.Flush();
            }
            catch (Exception ex)
            {
                BRLog.Warning("NativePlugins", "Native crash guard unavailable: " + ex.Message);
                _view = null;
            }
        }

        /// <summary>Clears the state on a clean shutdown.</summary>
        internal static void Stop()
        {
            Slots.Clear();
            try
            {
                _view?.Write(OffSlot, 0);
                _view?.Flush();
                _view?.Dispose();
                _file?.Dispose();
            }
            catch (Exception)
            {
                // Shutdown must not fail because of the guard.
            }
            _view = null;
            _file = null;
        }

        /// <summary>Drops the mapping without clearing it, as if the process died. Tests only.</summary>
        internal static void SimulateCrashForTests()
        {
            _view?.Flush();
            _view?.Dispose();
            _file?.Dispose();
            _view = null;
            _file = null;
            Slots.Clear();
            LastCrash = null;
        }

        /// <summary>True when the plugin was disabled after a crash; <paramref name="reason"/> explains why.</summary>
        internal static bool IsDisabled(string plugin, out string reason) => Disabled.TryGetValue(plugin, out reason!);

        /// <summary>Re-enables a plugin (explicit load from the panel or console).</summary>
        internal static void Enable(string plugin)
        {
            if (Disabled.Remove(plugin))
            {
                SaveDisabled();
            }
        }

        /// <summary>Marks the start of a call into <paramref name="plugin"/>. Returns the state to restore (calls can nest).</summary>
        internal static long Enter(string plugin, int hook)
        {
            var view = _view;
            if (view == null)
            {
                return 0;
            }
            var previous = ((long)view.ReadInt32(OffSlot) << 32) | (uint)view.ReadInt32(OffHook);
            view.Write(OffSlot, SlotOf(plugin));
            view.Write(OffHook, hook);
            return previous;
        }

        /// <summary>Restores the state returned by <see cref="Enter"/>.</summary>
        internal static void Exit(long previous)
        {
            var view = _view;
            if (view == null)
            {
                return;
            }
            view.Write(OffSlot, (int)(previous >> 32));
            view.Write(OffHook, (int)(previous & 0xffffffff));
        }

        private static int SlotOf(string plugin)
        {
            if (Slots.TryGetValue(plugin, out var slot))
            {
                return slot;
            }
            slot = Slots.Count + 1;
            Slots[plugin] = slot;
            try
            {
                File.AppendAllText(_slotsPath, slot + "=" + plugin + Environment.NewLine);
            }
            catch (IOException)
            {
                // Attribution for this plugin is lost; the call itself proceeds.
            }
            return slot;
        }

        internal static string HookName(int hook) => hook switch
        {
            -1 => "br_plugin_init",
            -2 => "br_plugin_shutdown",
            -3 => "a command",
            -4 => "a timer",
            _ => "hook " + hook
        };

        private static Dictionary<int, string> ReadSlots(string path)
        {
            var map = new Dictionary<int, string>();
            foreach (var line in File.ReadAllLines(path))
            {
                var i = line.IndexOf('=');
                if (i > 0 && int.TryParse(line.Substring(0, i), out var n))
                {
                    map[n] = line.Substring(i + 1).Trim();
                }
            }
            return map;
        }

        private static void LoadDisabled()
        {
            Disabled.Clear();
            if (!File.Exists(_disabledPath))
            {
                return;
            }
            foreach (var line in File.ReadAllLines(_disabledPath))
            {
                var i = line.IndexOf('\t');
                if (i > 0)
                {
                    Disabled[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
        }

        private static void SaveDisabled() =>
            File.WriteAllLines(_disabledPath, Disabled.Select(kv => kv.Key + "\t" + kv.Value.Replace('\t', ' ').Replace('\n', ' ')));
    }
}
