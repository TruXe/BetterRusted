// MIT License - BetterRusted sample. Cross-game command with permission and a data file.
using System.Collections.Generic;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Plugins
{
    [Info("Covalence Hello", "BetterRusted", "1.1.0")]
    public class CovalenceHello : CovalencePlugin
    {
        private Dictionary<string, int> counts;

        private void Loaded() => counts = Interface.Oxide.DataFileSystem.ReadObject<Dictionary<string, int>>(Name) ?? new Dictionary<string, int>();

        private void Unload() => Interface.Oxide.DataFileSystem.WriteObject(Name, counts);

        [Command("hello"), Permission("covalencehello.use")]
        private void CmdHello(IPlayer player, string command, string[] args)
        {
            counts.TryGetValue(player.Id, out var n);
            counts[player.Id] = ++n;
            player.Reply($"Hello {player.Name}, you said hello {n} time(s). Players online: {players.Connected.Count()}");
        }

        private void OnUserConnected(IPlayer player) => Puts($"{player.Name} connected ({player.Id})");
    }

    internal static class Ext
    {
        public static int Count(this IEnumerable<IPlayer> list) { var c = 0; foreach (var _ in list) c++; return c; }
    }
}
