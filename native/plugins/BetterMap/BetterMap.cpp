// BetterMap: map customization without a custom map file.
//  - Removes monuments while the world loads (default: Bandit Camp; the Outpost stays).
//  - Adds Airwolf helicopter vendors (NPC + landing pad that sells minicopters and scrap helis) next to ranches.
//
// Config (betterrusted/config/plugins/BetterMap.json, editable in the admin panel; removals need a server restart,
// vendor changes need a plugin reload):
//   RemoveMonuments        prefab path substrings, e.g. "bandit_town": excluded when a new map is generated (new seed or
//                          size: the map is made without them, no roads lead there) and not spawned on existing maps
//   CleanupRadius          after the save loads, map entities (owner 0) within this many metres of a removed monument are
//                          destroyed, so a save made while the monument existed leaves nothing behind (trees, ores and
//                          other autospawned resources are kept). 0 disables.
//   HeliVendors.Enabled    add heli vendors
//   HeliVendors.Monuments  monument prefab substrings that get one, e.g. "stables_a" (Ranch), "stables_b" (Large Barn)
//   HeliVendors.Offsets    { "<monument substring>": [x, z, yaw] } fixed pad position relative to the monument (its
//                          rotation applied); without one, the flattest dry spot 35-70 m from the monument is chosen
//   HeliVendors.VendorDistance  metres from the pad to the vendor NPC (must stay under 40)
//
// Console: bettermap.monuments  lists the map's monuments with positions (to set Offsets).
//          bettermap.respawn    removes and re-creates the heli vendors.
#include "br_util.hpp"

#include <cmath>
#include <vector>

namespace br = betterrusted;
using brutil::json;

namespace {
constexpr float kPi = 3.14159265358979f;
const char* kSpawnerPrefab = "assets/prefabs/npc/bandit/airwolfspawner.prefab";
const char* kVendorPrefab = "assets/prefabs/npc/bandit/shopkeepers/bandit_conversationalist.prefab";

struct Point {
    float x = 0, y = 0, z = 0, yaw = 0;
};
}  // namespace

class BetterMap final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"RemoveMonuments", json::array({"bandit_town"})},
            {"CleanupRadius", 110.0},
            {"HeliVendors",
             {{"Enabled", true},
              {"Monuments", json::array({"stables_a"})},
              {"Offsets", json::object()},
              {"VendorDistance", 14.0}}},
        };
        const json cfg = brutil::LoadConfig(host, defaults);
        for (const auto& r : cfg.value("RemoveMonuments", json::array())) {
            if (r.is_string() && !r.get<std::string>().empty()) {
                remove_.push_back(r.get<std::string>());
            }
        }
        cleanupRadius_ = std::min(500.0f, std::max(0.0f, brutil::Get<float>(cfg, "CleanupRadius", 110.0f)));
        const json heli = cfg.value("HeliVendors", json::object());
        heliEnabled_ = brutil::Get<bool>(heli, "Enabled", true);
        for (const auto& m : heli.value("Monuments", json::array())) {
            if (m.is_string() && !m.get<std::string>().empty()) {
                heliMonuments_.push_back(m.get<std::string>());
            }
        }
        offsets_ = heli.value("Offsets", json::object());
        vendorDistance_ = std::min(35.0f, std::max(6.0f, brutil::Get<float>(heli, "VendorDistance", 14.0f)));

        host.Subscribe(br::Hook::WorldGenMonument);
        if (!host.Subscribe(br::Hook::WorldPrefab) || !host.Subscribe(br::Hook::ServerReady) || !host.Subscribe(br::Hook::ServerInit)) {
            host.Log(br::LogLevel::Error, "This BetterRusted host does not support world hooks (ABI 1.1 required)");
            return false;
        }
        host.RegisterCommand("bettermap.monuments", false, [this](const br::CommandCall& call) {
            const json list = brutil::ParseOr(host_->Monuments(), json::array());
            std::string out;
            for (const auto& m : list) {
                char line[512];
                std::snprintf(line, sizeof(line), "%s (%s) at %.0f %.0f %.0f yaw %.0f\n", brutil::Get<std::string>(m, "name", "").c_str(),
                              brutil::Get<std::string>(m, "display", "").c_str(), brutil::Get<double>(m, "x", 0), brutil::Get<double>(m, "y", 0),
                              brutil::Get<double>(m, "z", 0), brutil::Get<double>(m, "rotY", 0));
                out += line;
            }
            call.Reply(out.empty() ? "No monuments (world not loaded yet?)" : out);
        });
        host.RegisterCommand("bettermap.respawn", false, [this](const br::CommandCall& call) {
            Despawn();
            call.Reply("Heli vendors placed: " + std::to_string(SpawnVendors()));
        });
        // After a plugin reload the server is already running: place vendors now.
        if (host.Monuments() && !brutil::ParseOr(host.Monuments(), json::array()).empty()) {
            SpawnVendors();
        }
        return true;
    }

    void OnShutdown(br::Host&) override {
        Despawn();
        host_ = nullptr;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::WorldGenMonument) {
            for (const auto& r : remove_) {
                if (args.EntityPrefab().find(r) != std::string_view::npos) {
                    return br::HookResult::Cancel;
                }
            }
        } else if (args.Id() == br::Hook::WorldPrefab) {
            const auto path = args.EntityPrefab();
            for (const auto& r : remove_) {
                if (path.find(r) != std::string_view::npos) {
                    host.Log(br::LogLevel::Info, "Removed from the map: " + std::string(path));
                    removed_.push_back(Point{args.X(), args.Y(), args.Z(), 0});
                    return br::HookResult::Cancel;
                }
            }
        } else if (args.Id() == br::Hook::ServerInit) {
            CleanupRemoved();
        } else if (args.Id() == br::Hook::ServerReady && spawned_.empty()) {
            SpawnVendors();
        }
        return br::HookResult::Continue;
    }

private:
    int SpawnVendors() {
        if (!heliEnabled_ || host_ == nullptr) {
            return 0;
        }
        const json list = brutil::ParseOr(host_->Monuments(), json::array());
        int placed = 0;
        for (const auto& m : list) {
            const auto name = brutil::Get<std::string>(m, "name", "");
            std::string match;
            for (const auto& h : heliMonuments_) {
                if (name.find(h) != std::string::npos) {
                    match = h;
                    break;
                }
            }
            if (match.empty()) {
                continue;
            }
            const Point mon{brutil::Get<float>(m, "x", 0), brutil::Get<float>(m, "y", 0), brutil::Get<float>(m, "z", 0),
                            brutil::Get<float>(m, "rotY", 0)};
            Point pad;
            if (!PadPosition(mon, match, pad)) {
                host_->Log(br::LogLevel::Warning, "No flat spot for a heli pad near " + name + "; set HeliVendors.Offsets for it");
                continue;
            }
            const auto spawner = host_->SpawnEntity(kSpawnerPrefab, pad.x, pad.y, pad.z, pad.yaw);
            if (!spawner) {
                host_->Log(br::LogLevel::Error, "Could not spawn " + std::string(kSpawnerPrefab));
                continue;
            }
            spawned_.push_back(*spawner);
            // Vendor stands between the pad and the monument, facing the pad.
            const float dx = mon.x - pad.x, dz = mon.z - pad.z;
            const float len = std::max(0.001f, std::sqrt(dx * dx + dz * dz));
            const float vx = pad.x + dx / len * vendorDistance_, vz = pad.z + dz / len * vendorDistance_;
            const float vy = host_->TerrainHeight(vx, vz).value_or(pad.y);
            const float facing = std::atan2(pad.x - vx, pad.z - vz) * 180.0f / kPi;
            if (const auto vendor = host_->SpawnEntity(kVendorPrefab, vx, vy, vz, facing)) {
                spawned_.push_back(*vendor);
            }
            char buf[160];
            std::snprintf(buf, sizeof(buf), "Heli vendor placed at %.0f %.0f %.0f near ", pad.x, pad.y, pad.z);
            host_->Log(br::LogLevel::Info, buf + name);
            ++placed;
        }
        return placed;
    }

    // A save written while a removed monument still existed restores its entities; destroy them.
    void CleanupRemoved() {
        if (cleanupRadius_ <= 0 || host_ == nullptr) {
            return;
        }
        for (const auto& r : removed_) {
            const json list = brutil::ParseOr(host_->EntitiesInRadius(r.x, r.y, r.z, cleanupRadius_), json::array());
            int killed = 0;
            for (const auto& e : list) {
                const auto prefab = brutil::Get<std::string>(e, "prefab", "");
                if (brutil::Get<uint64_t>(e, "owner", 0) != 0 || prefab.find("/autospawn/") != std::string::npos ||
                    prefab.find("/player/") != std::string::npos) {
                    continue;
                }
                if (host_->KillEntity(brutil::Get<uint64_t>(e, "id", 0))) {
                    ++killed;
                }
            }
            if (killed > 0) {
                char buf[160];
                std::snprintf(buf, sizeof(buf), "Removed %d saved entities of a removed monument at %.0f %.0f %.0f", killed, r.x, r.y, r.z);
                host_->Log(br::LogLevel::Info, buf);
            }
        }
    }

    void Despawn() {
        if (host_ == nullptr) {
            return;
        }
        // Vendors first so they never reference a missing spawner.
        for (auto it = spawned_.rbegin(); it != spawned_.rend(); ++it) {
            host_->KillEntity(*it);
        }
        spawned_.clear();
    }

    bool PadPosition(const Point& mon, const std::string& match, Point& out) const {
        const float yawRad = mon.yaw * kPi / 180.0f;
        if (offsets_.contains(match) && offsets_[match].is_array() && offsets_[match].size() >= 2) {
            const auto& o = offsets_[match];
            const float lx = o[0].get<float>(), lz = o[1].get<float>();
            // Rotate the local offset by the monument's yaw (Unity: x right, z forward, yaw clockwise from above).
            out.x = mon.x + lx * std::cos(yawRad) + lz * std::sin(yawRad);
            out.z = mon.z - lx * std::sin(yawRad) + lz * std::cos(yawRad);
            out.yaw = mon.yaw + (o.size() >= 3 ? o[2].get<float>() : 0.0f);
            out.y = host_->TerrainHeight(out.x, out.z).value_or(mon.y);
            return true;
        }
        // Search rings around the monument for the flattest spot above sea level.
        float best = 1e9f;
        for (float radius = 35.0f; radius <= 70.0f; radius += 7.0f) {
            for (int step = 0; step < 24; ++step) {
                const float a = step * (2.0f * kPi / 24.0f);
                const float x = mon.x + std::sin(a) * radius, z = mon.z + std::cos(a) * radius;
                const auto center = host_->TerrainHeight(x, z);
                if (!center || *center < 2.0f) {
                    continue;
                }
                float lo = *center, hi = *center;
                bool ok = true;
                for (int s = 0; s < 8 && ok; ++s) {  // pad footprint ~ 9 m radius
                    const float sa = s * (2.0f * kPi / 8.0f);
                    const auto h = host_->TerrainHeight(x + std::sin(sa) * 9.0f, z + std::cos(sa) * 9.0f);
                    if (!h || *h < 1.5f) {
                        ok = false;
                        break;
                    }
                    lo = std::min(lo, *h);
                    hi = std::max(hi, *h);
                }
                const float score = (hi - lo) + radius * 0.01f;  // prefer flat, then close
                if (ok && hi - lo < 2.5f && score < best) {
                    best = score;
                    out = Point{x, *center, z, a * 180.0f / kPi};
                }
            }
        }
        return best < 1e9f;
    }

    br::Host* host_ = nullptr;
    std::vector<std::string> remove_;
    std::vector<Point> removed_;
    float cleanupRadius_ = 110.0f;
    std::vector<std::string> heliMonuments_;
    json offsets_ = json::object();
    bool heliEnabled_ = true;
    float vendorDistance_ = 14.0f;
    std::vector<uint64_t> spawned_;
};

BR_PLUGIN(BetterMap, "BetterMap", "1.0.0", "BetterRusted", "Removes Bandit Camp and adds heli vendors at ranches")
