// MIT License - BetterRusted sample. Plugin references, custom hooks, subscribe/unsubscribe, web requests.
using Oxide.Core;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("Plugin Ref Demo", "BetterRusted", "0.2.0")]
    public class PluginRefDemo : RustPlugin
    {
        [PluginReference] private Plugin WelcomeMessage;
        [PluginReference("NoDecayLite")] private Plugin noDecay;

        private void Init() => Unsubscribe(nameof(OnPlayerRespawned));

        private void OnServerInitialized(bool initial)
        {
            Subscribe(nameof(OnPlayerRespawned));
            Puts("Server initialized (initial={0}); WelcomeMessage loaded: {1}, NoDecayLite loaded: {2}", initial, WelcomeMessage != null, noDecay != null);
            var answer = Interface.CallHook("OnPluginRefDemoQuestion", 41);
            Puts("Custom hook answered {0}", answer);
            NextTick(() => Puts("Next tick ran"));
        }

        private object OnPluginRefDemoQuestion(int value) => value + 1;

        private void OnPlayerRespawned(BasePlayer player) => Puts("{0} respawned", player.displayName);

        private void OnPluginLoaded(Plugin plugin) => Puts("Plugin loaded: {0}", plugin.Name);

        [ConsoleCommand("refdemo.web")]
        private void CmdWeb(ConsoleSystem.Arg arg)
        {
            webrequest.Enqueue("https://example.com/", null, (code, body) => Puts("HTTP {0}, {1} bytes", code, body?.Length ?? 0), this);
        }
    }
}
