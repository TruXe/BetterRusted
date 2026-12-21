namespace BetterRusted.Plugins
{
    /// <summary>Identifies who registered a hook subscription, command, timer or route, so it can be removed on unload.</summary>
    public interface IBRPluginOwner
    {
        /// <summary>Unique plugin name.</summary>
        string Name { get; }
    }

    /// <summary>Owner used for registrations made by the framework itself.</summary>
    public sealed class BRFrameworkOwner : IBRPluginOwner
    {
        /// <summary>Shared instance.</summary>
        public static readonly BRFrameworkOwner Instance = new BRFrameworkOwner();

        private BRFrameworkOwner()
        {
        }

        /// <inheritdoc />
        public string Name => "BetterRusted";
    }
}
