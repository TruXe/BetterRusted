using System.IO;

namespace BetterRusted.Config
{
    /// <summary>Filesystem layout of a BetterRusted installation.</summary>
    public sealed class BRPaths
    {
        /// <summary>Creates the layout rooted at <paramref name="root"/> (normally &lt;server dir&gt;/betterrusted).</summary>
        public BRPaths(string root)
        {
            Root = Path.GetFullPath(root);
            ConfigDir = Path.Combine(Root, "config");
            PluginConfigDir = Path.Combine(ConfigDir, "plugins");
            Plugins = Path.Combine(Root, "plugins");
            Native = Path.Combine(Root, "native");
            Logs = Path.Combine(Root, "logs");
            Lib = Path.Combine(Root, "lib");
            ConfigFile = Path.Combine(ConfigDir, "betterrusted.json");
        }

        /// <summary>Root directory.</summary>
        public string Root { get; }

        /// <summary>Framework config directory.</summary>
        public string ConfigDir { get; }

        /// <summary>Per-plugin JSON configs.</summary>
        public string PluginConfigDir { get; }

        /// <summary>C# plugins (.cs and .dll).</summary>
        public string Plugins { get; }

        /// <summary>Native plugins (.dll / .so).</summary>
        public string Native { get; }

        /// <summary>Rolling log files.</summary>
        public string Logs { get; }

        /// <summary>Framework dependency assemblies and the compiler.</summary>
        public string Lib { get; }

        /// <summary>betterrusted.json path.</summary>
        public string ConfigFile { get; }

        /// <summary>Creates every directory that does not exist.</summary>
        public void EnsureCreated()
        {
            foreach (var dir in new[] { Root, ConfigDir, PluginConfigDir, Plugins, Native, Logs, Lib })
            {
                Directory.CreateDirectory(dir);
            }
        }

        /// <summary>Resolves a path relative to <see cref="Root"/>; absolute paths are returned unchanged.</summary>
        public string Resolve(string path) => System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, path));
    }
}
