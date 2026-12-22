// __NAME__: describe what the plugin does. Copy to betterrusted/oxide/plugins/ (hot-reloads on save); runs on Oxide as well.
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("__NAME__", "__AUTHOR__", "0.1.0")]
    [Description("Describe __NAME__ here")]
    public class __NAME__ : RustPlugin
    {
        private const string PermUse = "__LOWER__.use";
        private Configuration config;

        private class Configuration
        {
            [JsonProperty("Greeting")] public string Greeting = "Hello from __NAME__";
        }

        protected override void LoadDefaultConfig() => config = new Configuration();

        protected override void LoadConfig()
        {
            base.LoadConfig();
            config = Config.ReadObject<Configuration>() ?? new Configuration();
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(config, true);

        protected override void LoadDefaultMessages() =>
            lang.RegisterMessages(new Dictionary<string, string> { ["NoPermission"] = "You may not use this command" }, this);

        private void Init() => permission.RegisterPermission(PermUse, this);

        private void OnPlayerConnected(BasePlayer player) => SendReply(player, config.Greeting);

        [ChatCommand("__LOWER__")]
        private void Cmd(BasePlayer player, string command, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, PermUse))
            {
                SendReply(player, lang.GetMessage("NoPermission", this, player.UserIDString));
                return;
            }
            SendReply(player, config.Greeting);
        }
    }
}
