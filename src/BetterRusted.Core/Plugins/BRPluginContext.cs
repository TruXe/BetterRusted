using System;
using System.Collections.Generic;
using BetterRusted.Hooks;
using BetterRusted.Logging;

namespace BetterRusted.Plugins
{
    /// <summary>
    /// Tracks everything one plugin instance registered. Disposing it detaches the instance from every framework registry,
    /// which is how unload and hot reload guarantee no stale hook, command, timer or route survives.
    /// </summary>
    public sealed class BRPluginContext : IBRPluginOwner, IDisposable
    {
        private readonly List<IDisposable> _tracked = new List<IDisposable>();
        private bool _disposed;

        /// <summary>Creates a context for a plugin name.</summary>
        public BRPluginContext(string name)
        {
            Name = name;
        }

        /// <inheritdoc />
        public string Name { get; }

        /// <summary>True after disposal.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>Registers an extra resource to dispose on unload.</summary>
        public T Track<T>(T disposable) where T : IDisposable
        {
            if (_disposed)
            {
                disposable.Dispose();
                throw new ObjectDisposedException(Name, "Plugin is unloaded");
            }
            _tracked.Add(disposable);
            return disposable;
        }

        /// <summary>Detaches everything. Never throws.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Safe(() => BRHooks.RemoveAll(this));
            Safe(() => BRServices.Commands.RemoveAll(this));
            Safe(() => BRServices.Timers.RemoveAll(this));
            Safe(() => BRServices.Permissions.UnregisterAll(this));
            Safe(() => BRServices.WebRoutes?.RemoveAll(this));
            Safe(() => Hooks.BRProfiler.Forget(this));
            for (var i = _tracked.Count - 1; i >= 0; i--)
            {
                var d = _tracked[i];
                Safe(d.Dispose);
            }
            _tracked.Clear();
        }

        private void Safe(Action a)
        {
            try
            {
                a();
            }
            catch (Exception ex)
            {
                BRLog.Error(Name, "Error while detaching plugin", ex);
            }
        }

        private void Safe(Func<int> f) => Safe(() => { f(); });

        private void Safe(Func<int?> f) => Safe(() => { f(); });
    }
}
