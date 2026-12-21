using System;
using System.Runtime.InteropServices;

namespace BetterRusted.Native
{
    /// <summary>
    /// Loads shared libraries through the OS loader. System.Runtime.InteropServices.NativeLibrary is not available on Unity
    /// Mono, so this calls LoadLibraryW/GetProcAddress/FreeLibrary on Windows and dlopen/dlsym/dlclose on Linux.
    /// </summary>
    internal static class NativeLibraryLoader
    {
        private const int RtldNow = 2;

        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        /// <summary>Shared library extension of the current OS.</summary>
        public static string Extension => IsWindows ? ".dll" : ".so";

        /// <summary>Opens a library. Throws <see cref="DllNotFoundException"/> with the loader's message on failure.</summary>
        public static IntPtr Open(string path)
        {
            if (IsWindows)
            {
                var h = Win.LoadLibraryW(path);
                if (h == IntPtr.Zero)
                {
                    throw new DllNotFoundException("LoadLibrary failed for " + path + " (error " + Marshal.GetLastWin32Error() + ")");
                }
                return h;
            }
            var handle = Dl.Open(path, RtldNow);
            if (handle == IntPtr.Zero)
            {
                throw new DllNotFoundException("dlopen failed: " + Dl.LastError());
            }
            return handle;
        }

        /// <summary>Resolves an exported symbol, or returns IntPtr.Zero.</summary>
        public static IntPtr Symbol(IntPtr library, string name) =>
            IsWindows ? Win.GetProcAddress(library, name) : Dl.Sym(library, name);

        /// <summary>Releases a library handle.</summary>
        public static void Close(IntPtr library)
        {
            if (library == IntPtr.Zero)
            {
                return;
            }
            if (IsWindows)
            {
                Win.FreeLibrary(library);
            }
            else
            {
                Dl.Close(library);
            }
        }

        private static class Win
        {
            [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr LoadLibraryW(string path);

            [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
            public static extern IntPtr GetProcAddress(IntPtr module, string name);

            [DllImport("kernel32", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool FreeLibrary(IntPtr module);
        }

        /// <summary>glibc before 2.34 exports dl* from libdl.so.2; later versions from libc.so.6 (libdl.so.2 remains as a stub on most distros).</summary>
        private static class Dl
        {
            private static int _variant;

            public static IntPtr Open(string path, int flags)
            {
                if (_variant == 0)
                {
                    try
                    {
                        var h = Libdl.dlopen(path, flags);
                        _variant = 1;
                        return h;
                    }
                    catch (DllNotFoundException)
                    {
                        _variant = 2;
                    }
                }
                return _variant == 1 ? Libdl.dlopen(path, flags) : Libc.dlopen(path, flags);
            }

            public static IntPtr Sym(IntPtr handle, string name) => _variant == 2 ? Libc.dlsym(handle, name) : Libdl.dlsym(handle, name);

            public static int Close(IntPtr handle) => _variant == 2 ? Libc.dlclose(handle) : Libdl.dlclose(handle);

            public static string LastError()
            {
                var p = _variant == 2 ? Libc.dlerror() : Libdl.dlerror();
                return p == IntPtr.Zero ? "unknown error" : Marshal.PtrToStringAnsi(p) ?? "unknown error";
            }

            private static class Libdl
            {
                [DllImport("libdl.so.2")]
                public static extern IntPtr dlopen(string path, int flags);

                [DllImport("libdl.so.2")]
                public static extern IntPtr dlsym(IntPtr handle, string name);

                [DllImport("libdl.so.2")]
                public static extern int dlclose(IntPtr handle);

                [DllImport("libdl.so.2")]
                public static extern IntPtr dlerror();
            }

            private static class Libc
            {
                [DllImport("libc.so.6")]
                public static extern IntPtr dlopen(string path, int flags);

                [DllImport("libc.so.6")]
                public static extern IntPtr dlsym(IntPtr handle, string name);

                [DllImport("libc.so.6")]
                public static extern int dlclose(IntPtr handle);

                [DllImport("libc.so.6")]
                public static extern IntPtr dlerror();
            }
        }
    }
}
