// BetterPVEZ: Safe, PVP and PVE zones.
//  - Safe zones (green): Ranches, Large Barns, fishing villages, the Outpost. Players cannot hurt players there.
//  - PVP zones (red): every other monument, oil rigs and underwater labs included. Vanilla PvP and raiding.
//  - PVE everywhere else (blue): no damage to other players and no damage to other players' buildings and deployables.
//    Animals, NPCs, decay and the environment work as usual; players can always damage their own things.
// Zones are drawn on the map as translucent circles, players see their current zone on screen and get a chat message
// when it changes.
//
// Rules: player vs player damage is allowed only when attacker and victim both stand in a PVP zone; damage to another
// player's entity only when that entity is in a PVP zone. Damage through owned entities (turrets, traps, fire) counts as
// the owner's.
//
// Config (betterrusted/config/plugins/BetterPVEZ.json, editable in the admin panel; reload the plugin after saving):
//   SafeZones / PvpZones: Monuments (prefab substrings; PvpZones.AllOtherMonuments takes every monument that is not safe
//     or excluded), Exclude, Color, Alpha, ExtraRadius (metres added to the monument size), MinRadius
//   PveTint: Color/Alpha of a map-wide tint for the PVE area (Enabled false to hide it)
//   CustomZones[]: {"Type": "safe"|"pvp", "X", "Z", "Radius", "Name"}
//   Hud, ChatOnZoneChange, CheckSeconds, Messages
// Commands: /zone (your zone), pvez.zones (console: list of zones)
#include "br_util.hpp"

#include <cmath>
#include <unordered_map>
#include <vector>

namespace br = betterrusted;
using brutil::json;
namespace cui = brutil::cui;

namespace {
enum class ZoneType { Pve = 0, Safe = 1, Pvp = 2 };

struct Zone {
    ZoneType type;
    std::string name;
    float x, z, radius;
};

uint32_t ParseRgb(const std::string& hex, uint32_t fallback) {
    if (!brutil::IsColor(hex)) {
        return fallback;
    }
    if (hex.size() == 4) {
        const auto d = [&](int i) { return static_cast<uint32_t>(std::stoul(std::string(2, hex[i]), nullptr, 16)); };
        return (d(1) << 16) | (d(2) << 8) | d(3);
    }
    return static_cast<uint32_t>(std::stoul(hex.substr(1), nullptr, 16));
}

const char* kHud = "pvez.hud";
}  // namespace

class BetterPVEZ final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"SafeZones",
             {{"Monuments", json::array({"stables_a", "stables_b", "fishing_village", "/compound.prefab"})},
              {"Color", "#2ecc71"},
              {"Alpha", 0.45},
              {"ExtraRadius", 25.0},
              {"MinRadius", 50.0}}},
            {"PvpZones",
             {{"AllOtherMonuments", true},
              {"Monuments", json::array()},
              {"Exclude", json::array({"power substations", "/tunnel", "tunnel_entrance", "cave_", "/ice_lakes", "swamp_", "water_well",
                                       "/roadside", "/lighthouse", "jungle_ruins"})},
              {"Color", "#e74c3c"},
              {"Alpha", 0.45},
              {"ExtraRadius", 40.0},
              {"MinRadius", 70.0}}},
            {"PveTint", {{"Enabled", true}, {"Color", "#3498db"}, {"Alpha", 0.12}}},
            {"CustomZones", json::array()},
            {"Hud", true},
            {"ChatOnZoneChange", true},
            {"CheckSeconds", 2.0},
            {"MarkerRefreshSeconds", 30.0},
            {"Messages",
             {{"EnterSafe", "Vstoupil jsi do <color=#2ecc71>SAFE ZÓNY</color> - tady ti nikdo neublíží."},
              {"EnterPvp", "Vstoupil jsi do <color=#e74c3c>PVP ZÓNY</color> - hráči na tebe můžou útočit!"},
              {"EnterPve", "Jsi v <color=#3498db>PVE ZÓNĚ</color> - PvP a raidy jsou vypnuté."},
              {"BlockedPvp", "Tady nemůžeš útočit na hráče. PvP je jen v PVP zónách (červené na mapě)."},
              {"BlockedRaid", "Cizí stavby a věci můžeš ničit jen v PVP zónách (červené na mapě)."},
              {"HudSafe", "SAFE ZÓNA"},
              {"HudPvp", "PVP ZÓNA"},
              {"HudPve", "PVE ZÓNA"}}},
        };
        cfg_ = brutil::LoadConfig(host, defaults);
        if (!host.Subscribe(br::Hook::EntityDamage)) {
            host.Log(br::LogLevel::Error, "This BetterRusted host does not support the damage hook (ABI 1.1 with hook 18 required)");
            return false;
        }
        host.Subscribe(br::Hook::ServerReady);
        host.Subscribe(br::Hook::PlayerDisconnected);
        host.RegisterCommand("zone", true, [this](const br::CommandCall& call) {
            if (call.IsServer()) {
                call.Reply("Players use /zone in game.");
                return;
            }
            const json st = brutil::ParseOr(host_->PlayerState(call.CallerSteamId()), json::object());
            call.Reply(EnterMessage(ZoneAt(brutil::Get<float>(st, "x", 0), brutil::Get<float>(st, "z", 0))));
        });
        host.RegisterCommand("pvez.zones", false, [this](const br::CommandCall& call) {
            std::string out;
            for (const auto& z : zones_) {
                char line[256];
                std::snprintf(line, sizeof(line), "%s %s at %.0f %.0f radius %.0f\n", z.type == ZoneType::Safe ? "SAFE" : "PVP", z.name.c_str(), z.x, z.z,
                              z.radius);
                out += line;
            }
            call.Reply(out.empty() ? "No zones yet (world not loaded?)" : out);
        });
        if (!brutil::ParseOr(host.Monuments(), json::array()).empty()) {
            Build();
        }
        const double check = std::max(0.5, brutil::Get<double>(cfg_, "CheckSeconds", 2.0));
        host.StartTimer(check, true, [this] { CheckPlayers(); });
        const double refresh = std::max(5.0, brutil::Get<double>(cfg_, "MarkerRefreshSeconds", 30.0));
        host.StartTimer(refresh, true, [this] { RefreshMarkers(); });
        return true;
    }

    void OnShutdown(br::Host& host) override {
        for (const auto& m : markers_) {
            host.KillEntity(m.id);
        }
        for (const auto& [id, zone] : lastZone_) {
            host.CuiDestroy(id, kHud);
        }
        host_ = nullptr;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        switch (args.Id()) {
            case br::Hook::EntityDamage:
                return OnDamage(host, args);
            case br::Hook::ServerReady:
                if (zones_.empty()) {
                    Build();
                }
                break;
            case br::Hook::PlayerDisconnected:
                lastZone_.erase(args.SteamId());
                break;
            default:
                break;
        }
        return br::HookResult::Continue;
    }

private:
    struct Marker {
        uint64_t id;
        float radius;
        uint32_t rgb;
        float alpha;
    };

    std::string Msg(const char* key) const { return brutil::Get<std::string>(cfg_.value("Messages", json::object()), key, key); }

    ZoneType ZoneAt(float x, float z) const {
        ZoneType found = ZoneType::Pve;
        for (const auto& zone : zones_) {
            const float dx = zone.x - x, dz = zone.z - z;
            if (dx * dx + dz * dz <= zone.radius * zone.radius) {
                if (zone.type == ZoneType::Safe) {
                    return ZoneType::Safe;  // safe wins over overlapping PVP
                }
                found = ZoneType::Pvp;
            }
        }
        return found;
    }

    br::HookResult OnDamage(br::Host& host, const br::HookArgs& args) {
        const uint64_t attacker = args.OtherSteamId();
        const uint64_t victim = args.SteamId();
        if (attacker == 0) {
            return br::HookResult::Continue;
        }
        if (victim != 0) {
            if (victim == attacker) {
                return br::HookResult::Continue;
            }
            const ZoneType zv = ZoneAt(args.X(), args.Z());
            const ZoneType za = ZoneAt(args.AttackerX(), args.AttackerZ());
            if (zv == ZoneType::Pvp && za == ZoneType::Pvp) {
                return br::HookResult::Continue;
            }
            Notify(host, attacker, "BlockedPvp");
            return br::HookResult::Cancel;
        }
        const uint64_t owner = args.OwnerId();
        if (owner != 0 && owner != attacker && ZoneAt(args.X(), args.Z()) != ZoneType::Pvp) {
            Notify(host, attacker, "BlockedRaid");
            return br::HookResult::Cancel;
        }
        return br::HookResult::Continue;
    }

    void Notify(br::Host& host, uint64_t player, const char* key) {
        const int64_t now = brutil::NowSeconds();
        auto& last = lastNotice_[player];
        if (now - last >= 5) {
            last = now;
            host.SendChat(player, Msg(key));
        }
    }

    void AddZonesFrom(const json& section, ZoneType type, const json& monuments, std::vector<std::string>* claimed) {
        const auto patterns = section.value("Monuments", json::array());
        const auto exclude = section.value("Exclude", json::array());
        const bool all = brutil::Get<bool>(section, "AllOtherMonuments", false);
        const float extra = brutil::Get<float>(section, "ExtraRadius", 30.0f);
        const float minRadius = brutil::Get<float>(section, "MinRadius", 50.0f);
        for (const auto& m : monuments) {
            const auto name = brutil::Get<std::string>(m, "name", "");
            bool match = false;
            for (const auto& p : patterns) {
                if (p.is_string() && name.find(p.get<std::string>()) != std::string::npos) {
                    match = true;
                }
            }
            bool excluded = false;
            for (const auto& p : exclude) {
                if (p.is_string() && name.find(p.get<std::string>()) != std::string::npos) {
                    excluded = true;
                }
            }
            const bool taken = claimed != nullptr && std::find(claimed->begin(), claimed->end(), name + "@" + m.dump()) != claimed->end();
            if (excluded || taken || !(match || all)) {
                continue;
            }
            if (type == ZoneType::Safe && claimed != nullptr) {
                claimed->push_back(name + "@" + m.dump());
            }
            const float r = std::max(minRadius, brutil::Get<float>(m, "radius", 0) + extra);
            auto display = brutil::Get<std::string>(m, "display", "");
            zones_.push_back(Zone{type, display.empty() ? name.substr(name.rfind('/') + 1) : display, brutil::Get<float>(m, "x", 0),
                                  brutil::Get<float>(m, "z", 0), r});
        }
    }

    void Build() {
        for (const auto& m : markers_) {
            host_->KillEntity(m.id);
        }
        markers_.clear();
        zones_.clear();
        const json monuments = brutil::ParseOr(host_->Monuments(), json::array());
        std::vector<std::string> claimed;
        const json safe = cfg_.value("SafeZones", json::object());
        const json pvp = cfg_.value("PvpZones", json::object());
        AddZonesFrom(safe, ZoneType::Safe, monuments, &claimed);
        AddZonesFrom(pvp, ZoneType::Pvp, monuments, &claimed);
        for (const auto& c : cfg_.value("CustomZones", json::array())) {
            const auto type = brutil::Lower(brutil::Get<std::string>(c, "Type", "pvp"));
            zones_.push_back(Zone{type == "safe" ? ZoneType::Safe : ZoneType::Pvp, brutil::Get<std::string>(c, "Name", "custom"),
                                  brutil::Get<float>(c, "X", 0), brutil::Get<float>(c, "Z", 0), brutil::Get<float>(c, "Radius", 100)});
        }

        // Map: PVE tint under everything, then PVP, then safe on top.
        const json tint = cfg_.value("PveTint", json::object());
        if (brutil::Get<bool>(tint, "Enabled", true)) {
            AddMarker(0, 0, 4000.0f, ParseRgb(brutil::Get<std::string>(tint, "Color", "#3498db"), 0x3498db), brutil::Get<float>(tint, "Alpha", 0.12f));
        }
        const uint32_t pvpRgb = ParseRgb(brutil::Get<std::string>(pvp, "Color", "#e74c3c"), 0xe74c3c);
        const uint32_t safeRgb = ParseRgb(brutil::Get<std::string>(safe, "Color", "#2ecc71"), 0x2ecc71);
        for (int pass = 0; pass < 2; ++pass) {
            for (const auto& z : zones_) {
                if ((pass == 0) == (z.type == ZoneType::Pvp)) {
                    const bool isPvp = z.type == ZoneType::Pvp;
                    AddMarker(z.x, z.z, z.radius, isPvp ? pvpRgb : safeRgb,
                              brutil::Get<float>(isPvp ? pvp : safe, "Alpha", 0.45f));
                }
            }
        }
        int safeCount = 0;
        for (const auto& z : zones_) {
            safeCount += z.type == ZoneType::Safe ? 1 : 0;
        }
        host_->Log(br::LogLevel::Info, "Zones: " + std::to_string(safeCount) + " safe, " + std::to_string(zones_.size() - safeCount) +
                                           " PVP, PVE everywhere else; " + std::to_string(markers_.size()) + " map markers");
        lastZone_.clear();  // re-send the HUD with the new zones
    }

    void AddMarker(float x, float z, float radius, uint32_t rgb, float alpha) {
        if (const auto id = host_->AddMapMarker(x, z, radius, rgb, alpha)) {
            markers_.push_back(Marker{*id, radius, rgb, alpha});
        }
    }

    void RefreshMarkers() {
        for (const auto& m : markers_) {
            host_->UpdateMapMarker(m.id, m.radius, m.rgb, m.alpha);
        }
    }

    std::string EnterMessage(ZoneType z) const {
        return Msg(z == ZoneType::Safe ? "EnterSafe" : z == ZoneType::Pvp ? "EnterPvp" : "EnterPve");
    }

    void CheckPlayers() {
        if (zones_.empty()) {
            return;
        }
        const bool hud = brutil::Get<bool>(cfg_, "Hud", true);
        const bool chat = brutil::Get<bool>(cfg_, "ChatOnZoneChange", true);
        for (const auto& p : brutil::ParseOr(host_->OnlinePlayers(), json::array())) {
            const uint64_t id = brutil::Get<uint64_t>(p, "id", 0);
            const json st = brutil::ParseOr(host_->PlayerState(id), json::object());
            if (!st.is_object() || !brutil::Get<bool>(st, "alive", false)) {
                continue;
            }
            const ZoneType z = ZoneAt(brutil::Get<float>(st, "x", 0), brutil::Get<float>(st, "z", 0));
            const auto it = lastZone_.find(id);
            if (it != lastZone_.end() && it->second == z) {
                continue;
            }
            const bool first = it == lastZone_.end();
            lastZone_[id] = z;
            if (hud) {
                ShowHud(id, z);
            }
            if (chat && !first) {
                host_->SendChat(id, EnterMessage(z));
            }
        }
    }

    void ShowHud(uint64_t id, ZoneType z) {
        const char* color = z == ZoneType::Safe ? "0.18 0.8 0.44 0.85" : z == ZoneType::Pvp ? "0.91 0.3 0.24 0.85" : "0.2 0.6 0.86 0.85";
        json ui = json::array();
        ui.push_back(cui::Panel(kHud, "Hud", color, "0.005 0.955", "0.085 0.99"));
        ui.push_back(cui::Label(std::string(kHud) + ".t", kHud, Msg(z == ZoneType::Safe ? "HudSafe" : z == ZoneType::Pvp ? "HudPvp" : "HudPve"), 13,
                                "0 0", "1 1", "MiddleCenter", "1 1 1 1", "robotocondensed-bold.ttf"));
        host_->CuiDestroy(id, kHud);
        host_->CuiAdd(id, ui.dump());
    }

    br::Host* host_ = nullptr;
    json cfg_;
    std::vector<Zone> zones_;
    std::vector<Marker> markers_;
    std::unordered_map<uint64_t, ZoneType> lastZone_;
    std::unordered_map<uint64_t, int64_t> lastNotice_;
};

BR_PLUGIN(BetterPVEZ, "BetterPVEZ", "1.0.0", "BetterRusted", "Safe, PVP and PVE zones with map markers and HUD")
