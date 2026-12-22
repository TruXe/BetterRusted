// MIT License - BetterRusted sample. Cancels decay damage with a cancellable game hook.
using Rust;

namespace Oxide.Plugins
{
    [Info("No Decay Lite", "BetterRusted", "1.0.0")]
    public class NoDecayLite : RustPlugin
    {
        private int blocked;

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || info?.damageTypes == null) return null;
            if (info.damageTypes.Get(DamageType.Decay) > 0f && entity is BuildingBlock)
            {
                blocked++;
                return true;
            }
            return null;
        }

        [ConsoleCommand("nodecay.stats")]
        private void CmdStats(ConsoleSystem.Arg arg) => SendReply(arg, "Blocked decay hits: {0}", blocked);
    }
}
