// MIT License - BetterRusted sample. CUI panel with a label and a close button.
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Simple UI", "BetterRusted", "1.0.0")]
    public class SimpleUI : RustPlugin
    {
        private const string Panel = "simpleui.panel";

        [ChatCommand("ui")]
        private void CmdUi(BasePlayer player, string command, string[] args)
        {
            CuiHelper.DestroyUi(player, Panel);
            var c = new CuiElementContainer();
            c.Add(new CuiPanel
            {
                Image = { Color = "0.1 0.1 0.1 0.85" },
                RectTransform = { AnchorMin = "0.35 0.4", AnchorMax = "0.65 0.6" },
                CursorEnabled = true
            }, "Overlay", Panel);
            c.Add(new CuiLabel
            {
                Text = { Text = "Hello from an Oxide plugin on BetterRusted", FontSize = 16, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 0.4", AnchorMax = "1 1" }
            }, Panel);
            c.Add(new CuiButton
            {
                Button = { Command = "simpleui.close", Color = "0.8 0.2 0.2 1" },
                RectTransform = { AnchorMin = "0.35 0.1", AnchorMax = "0.65 0.3" },
                Text = { Text = "Close", FontSize = 14, Align = TextAnchor.MiddleCenter }
            }, Panel);
            CuiHelper.AddUi(player, c);
        }

        [ConsoleCommand("simpleui.close")]
        private void CmdClose(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player != null) CuiHelper.DestroyUi(player, Panel);
        }

        private void Unload()
        {
            foreach (var p in BasePlayer.activePlayerList) CuiHelper.DestroyUi(p, Panel);
        }
    }
}
