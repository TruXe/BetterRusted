using BetterRusted.Plugins;

namespace BetterRusted.Tests;

internal sealed class TestOwner : IBRPluginOwner
{
    public TestOwner(string name) => Name = name;

    public string Name { get; }
}
