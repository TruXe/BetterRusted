// MIT License - BetterRusted sample. Typical Oxide plugin: typed config, lang, permission, chat command, timer.
using System.Collections.Generic;
using Newtonsoft.Json;
using Oxide.Core;

namespace Oxide.Plugins
{
    [Info("Welcome Message", "BetterRusted", "1.0.0")]
    [Description("Greets players and offers /welcome")]
    public class WelcomeMessage : RustPlugin
    {
        private const string PermUse = "welcomemessage.use";
        private Configuration config;

        private class Configuration
        {
            [JsonProperty("Delay (seconds)")] public float Delay = 3f;
            [JsonProperty("Show join broadcast")] public bool Broadcast = true;
        }

        protected override void LoadDefaultConfig() => config = new Configuration();

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<Configuration>();
                if (config == null) throw new JsonException();
            }
            catch
            {
                PrintWarning("Config invalid; using defaults");
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(config, true);

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Welcome"] = "Welcome, {0}!",
                ["Joined"] = "{0} joined the server",
                ["NoPermission"] = "You may not use this command"
            }, this);
        }

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
            Puts("Init done, delay {0}s", config.Delay);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            timer.Once(config.Delay, () =>
            {
                if (player == null || !player.IsConnected) return;
                SendReply(player, Msg("Welcome", player.UserIDString, player.displayName));
            });
            if (config.Broadcast) PrintToChat(Msg("Joined", null, player.displayName));
        }

        [ChatCommand("welcome")]
        private void CmdWelcome(BasePlayer player, string command, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, PermUse))
            {
                SendReply(player, Msg("NoPermission", player.UserIDString));
                return;
            }
            SendReply(player, Msg("Welcome", player.UserIDString, player.displayName));
        }

        private string Msg(string key, string userId, params object[] args) => string.Format(lang.GetMessage(key, this, userId), args);
    }
}
