using System;
using System.Collections.Generic;

namespace BetterRusted.Moderation
{
    /// <summary>An active ban or mute.</summary>
    public sealed class BRSanction
    {
        /// <summary>Creates a sanction.</summary>
        public BRSanction(long id, ulong steamId, string reason, DateTime? expiresAtUtc)
        {
            Id = id;
            SteamId = steamId;
            Reason = reason;
            ExpiresAtUtc = expiresAtUtc;
        }

        /// <summary>Database id.</summary>
        public long Id { get; }

        /// <summary>Target player.</summary>
        public ulong SteamId { get; }

        /// <summary>Reason shown to the player.</summary>
        public string Reason { get; }

        /// <summary>Expiry, or null for permanent.</summary>
        public DateTime? ExpiresAtUtc { get; }

        /// <summary>True when not expired at <paramref name="nowUtc"/>.</summary>
        public bool IsActive(DateTime nowUtc) => ExpiresAtUtc == null || ExpiresAtUtc.Value > nowUtc;
    }

    /// <summary>In-memory set of active sanctions (bans or mutes) for main-thread checks. Replaced wholesale by the data layer.</summary>
    public sealed class BRSanctionCache
    {
        private Dictionary<ulong, BRSanction> _active = new Dictionary<ulong, BRSanction>();

        /// <summary>Replaces the whole set.</summary>
        public void Replace(IEnumerable<BRSanction> sanctions)
        {
            var map = new Dictionary<ulong, BRSanction>();
            foreach (var s in sanctions)
            {
                map[s.SteamId] = s;
            }
            _active = map;
        }

        /// <summary>Adds or replaces one entry.</summary>
        public void Set(BRSanction sanction)
        {
            var map = new Dictionary<ulong, BRSanction>(_active) { [sanction.SteamId] = sanction };
            _active = map;
        }

        /// <summary>Removes one entry.</summary>
        public void Remove(ulong steamId)
        {
            var map = new Dictionary<ulong, BRSanction>(_active);
            if (map.Remove(steamId))
            {
                _active = map;
            }
        }

        /// <summary>Returns the active sanction of a player, or null.</summary>
        public BRSanction? Find(ulong steamId) =>
            _active.TryGetValue(steamId, out var s) && s.IsActive(DateTime.UtcNow) ? s : null;

        /// <summary>Number of entries.</summary>
        public int Count => _active.Count;
    }
}
