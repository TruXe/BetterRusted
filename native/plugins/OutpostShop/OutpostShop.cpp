// OutpostShop: extra NPC vending machines at the Outpost with fixed prices and infinite stock, e.g. a buyback machine where
// players sell fertilizer, cloth or crops for scrap.
//
// Config (betterrusted/config/plugins/OutpostShop.json, editable in the admin panel; reload the plugin after saving):
//   Machines[]:
//     Name      shop name shown on the machine and the map
//     Prefab    NPC vending machine prefab (look), any of .../vendingmachine/npcvendingmachines/npcvendingmachine_*.prefab
//     Anchor    an Outpost vending machine to stand next to (prefab name part, e.g. "npcvendingmachine_farming")
//     Slot      place in that machine's row: 1 = right next to it, -1 = on the other side, 2 = two places away, ...
//     Infinite  stock never runs out (refilled after every trade)
//     Orders[] (1-7): Give / GiveAmount = what the player pays, Receive / ReceiveAmount = what the player gets
//   Spacing     metres between machines in a row
//   AddToMachines[]: orders added to an existing Outpost vending machine, keeping its own offer and prices
//     Target        "category:Electrical" = the machine selling most items of that category, or a prefab name part
//     Orders[]      as above; added orders restock after every trade
//     FallbackName  when the target already has 7 orders (the game maximum), a machine with this name and the orders is
//                   placed next to it instead
//
// Admin (permission outpostshop.admin, or the server console):
//   /outpostshop place <n>   puts machine n (1 = first) where you stand, facing you; saved across restarts and wipes
//   /outpostshop reset <n>   back to the automatic spot next to its anchor
//   outpostshop.respawn      rebuilds all machines
//   outpostshop.list         lists the Outpost vending machines and what they sell
#include "br_util.hpp"

#include <cmath>
#include <vector>

namespace br = betterrusted;
using brutil::json;

namespace {
constexpr float kPi = 3.14159265358979f;

json Order(const char* give, int giveAmount, const char* receive, int receiveAmount) {
    return {{"Give", give}, {"GiveAmount", giveAmount}, {"Receive", receive}, {"ReceiveAmount", receiveAmount}};
}

json DefaultConfig() {
    return {
        {"Spacing", 2.18},
        {"Machines",
         json::array({{{"Name", "Výkup - farma"},
                       {"Prefab", "assets/prefabs/deployable/vendingmachine/npcvendingmachines/npcvendingmachine_farming.prefab"},
                       {"Anchor", "npcvendingmachine_farming"},
                       {"Slot", 1},
                       {"Infinite", true},
                       {"Orders", json::array({Order("fertilizer", 20, "scrap", 10), Order("cloth", 50, "scrap", 5),
                                               Order("leather", 50, "scrap", 5), Order("fat.animal", 50, "scrap", 5),
                                               Order("pumpkin", 10, "scrap", 5), Order("corn", 10, "scrap", 5),
                                               Order("potato", 10, "scrap", 5)})}}})},
        {"AddToMachines",
         json::array({{{"Target", "npcvendingmachine_building"},
                       {"FallbackName", "Elektro"},
                       {"Orders", json::array({Order("scrap", 6000, "electric.generator.small", 1)})}}})},
    };
}

struct Pose {
    float x = 0, y = 0, z = 0, yaw = 0;
};
}  // namespace

class OutpostShop final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        cfg_ = brutil::LoadConfig(host, DefaultConfig());
        spacing_ = brutil::Get<float>(cfg_, "Spacing", 2.18f);
        host.RegisterPermission("outpostshop.admin");
        host.Subscribe(br::Hook::ServerReady);
        host.RegisterCommand("outpostshop", true, [this](const br::CommandCall& call) { Command(call); }, "outpostshop.admin");
        host.RegisterCommand("outpostshop.list", false, [this](const br::CommandCall& call) { call.Reply(List()); }, "outpostshop.admin");
        host.RegisterCommand("outpostshop.respawn", false, [this](const br::CommandCall& call) {
            call.Reply("Machines placed: " + std::to_string(Respawn()));
        }, "outpostshop.admin");
        // After a plugin reload the world is already up.
        if (!brutil::ParseOr(host.Monuments(), json::array()).empty()) {
            Respawn();
        }
        return true;
    }

    void OnShutdown(br::Host&) override {
        Despawn();
        host_ = nullptr;
    }

    br::HookResult OnHook(br::Host&, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::ServerReady && spawned_.empty()) {
            Respawn();
        }
        return br::HookResult::Continue;
    }

private:
    const json& Machines() const {
        static const json empty = json::array();
        return cfg_.contains("Machines") && cfg_["Machines"].is_array() ? cfg_["Machines"] : empty;
    }

    void Command(const br::CommandCall& call) {
        const auto& a = call.Args();
        if (a.size() < 2) {
            call.Reply("Usage: /outpostshop place <n> | /outpostshop reset <n>   (n = 1.." + std::to_string(Machines().size()) + ")");
            return;
        }
        const int n = std::atoi(std::string(a[1]).c_str());
        if (n < 1 || n > static_cast<int>(Machines().size())) {
            call.Reply("No machine " + std::string(a[1]) + "; there are " + std::to_string(Machines().size()));
            return;
        }
        const auto sub = brutil::Lower(a[0]);
        if (sub == "place") {
            if (call.IsServer()) {
                call.Reply("Run this in game where the machine should stand.");
                return;
            }
            const json st = brutil::ParseOr(host_->PlayerState(call.CallerSteamId()), json::object());
            const json pose = {{"x", brutil::Get<float>(st, "x", 0)}, {"y", brutil::Get<float>(st, "y", 0)}, {"z", brutil::Get<float>(st, "z", 0)},
                               {"yaw", std::fmod(brutil::Get<float>(st, "yaw", 0) + 180.0f, 360.0f)}};
            host_->Set("place." + std::to_string(n), pose.dump());
        } else if (sub == "reset") {
            host_->Delete("place." + std::to_string(n));
        } else {
            call.Reply("Unknown subcommand; use place or reset");
            return;
        }
        call.Reply("Done. Machines placed: " + std::to_string(Respawn()));
    }

    int Respawn() {
        Despawn();
        if (host_ == nullptr) {
            return 0;
        }
        // Outpost vending machines, to anchor the new ones in their rows.
        json outpostMachines = json::array();
        for (const auto& m : brutil::ParseOr(host_->Monuments(), json::array())) {
            if (brutil::Get<std::string>(m, "name", "").find("/compound.prefab") != std::string::npos) {
                outpostMachines = brutil::ParseOr(host_->EntitiesInRadius(brutil::Get<float>(m, "x", 0), brutil::Get<float>(m, "y", 0),
                                                                          brutil::Get<float>(m, "z", 0), 150.0f),
                                                  json::array());
                break;
            }
        }
        int placed = 0;
        int index = 0;
        for (const auto& machine : Machines()) {
            ++index;
            const auto name = brutil::Get<std::string>(machine, "Name", "Shop");
            Pose pose;
            if (!PoseFor(index, machine, outpostMachines, pose)) {
                host_->Log(br::LogLevel::Warning, "No spot for '" + name + "': no Outpost on this map or anchor not found. Use /outpostshop place " +
                                                      std::to_string(index));
                continue;
            }
            const auto prefab = brutil::Get<std::string>(
                machine, "Prefab", "assets/prefabs/deployable/vendingmachine/npcvendingmachines/npcvendingmachine_farming.prefab");
            const auto id = host_->SpawnEntity(prefab, pose.x, pose.y, pose.z, pose.yaw);
            if (!id) {
                host_->Log(br::LogLevel::Error, "Could not spawn '" + prefab + "' for '" + name + "'");
                continue;
            }
            spawned_.push_back(*id);
            json orders = json::array();
            for (const auto& o : machine.value("Orders", json::array())) {
                orders.push_back({{"sell", brutil::Get<std::string>(o, "Receive", "scrap")},
                                  {"sellAmount", brutil::Get<int>(o, "ReceiveAmount", 1)},
                                  {"currency", brutil::Get<std::string>(o, "Give", "")},
                                  {"currencyAmount", brutil::Get<int>(o, "GiveAmount", 1)}});
            }
            const json spec = {{"name", name}, {"infinite", brutil::Get<bool>(machine, "Infinite", true)}, {"orders", orders}};
            if (!host_->VendingSetup(*id, spec.dump())) {
                host_->Log(br::LogLevel::Error, "Orders of '" + name + "' were rejected (1-7 orders with valid item shortnames needed); see the warning above");
                continue;
            }
            ++placed;
        }
        host_->Log(br::LogLevel::Info, "Outpost shop machines placed: " + std::to_string(placed));
        ExtendMachines(outpostMachines);
        return placed;
    }

    // Vanilla NPC vending machines of the Outpost (map entities only).
    static std::vector<json> VanillaMachines(const json& outpostEntities) {
        std::vector<json> out;
        for (const auto& e : outpostEntities) {
            if (brutil::Get<uint64_t>(e, "owner", 0) == 0 &&
                brutil::Get<std::string>(e, "prefab", "").find("/npcvendingmachines/npcvendingmachine_") != std::string::npos) {
                out.push_back(e);
            }
        }
        return out;
    }

    void ExtendMachines(const json& outpostEntities) {
        const auto machines = VanillaMachines(outpostEntities);
        for (const auto& add : cfg_.value("AddToMachines", json::array())) {
            const auto target = brutil::Get<std::string>(add, "Target", "");
            json orders = json::array();
            for (const auto& o : add.value("Orders", json::array())) {
                orders.push_back({{"sell", brutil::Get<std::string>(o, "Receive", "")},
                                  {"sellAmount", brutil::Get<int>(o, "ReceiveAmount", 1)},
                                  {"currency", brutil::Get<std::string>(o, "Give", "scrap")},
                                  {"currencyAmount", brutil::Get<int>(o, "GiveAmount", 1)}});
            }
            if (orders.empty()) {
                continue;
            }
            const json* best = nullptr;
            int bestScore = 0;
            for (const auto& m : machines) {
                int score = 0;
                if (target.rfind("category:", 0) == 0) {
                    const auto category = target.substr(9);
                    for (const auto& o : brutil::ParseOr(host_->VendingOrders(brutil::Get<uint64_t>(m, "id", 0)), json::array())) {
                        score += brutil::Get<std::string>(o, "category", "") == category ? 1 : 0;
                    }
                } else if (!target.empty() && brutil::Get<std::string>(m, "prefab", "").find(target) != std::string::npos) {
                    score = 1;
                }
                if (score > bestScore) {
                    bestScore = score;
                    best = &m;
                }
            }
            if (best == nullptr) {
                host_->Log(br::LogLevel::Warning, "AddToMachines: no Outpost vending machine matches '" + target + "'");
                continue;
            }
            const auto id = brutil::Get<uint64_t>(*best, "id", 0);
            const auto prefab = brutil::Get<std::string>(*best, "prefab", "");
            const int rc = host_->VendingAddOrders(id, json{{"orders", orders}}.dump());
            if (rc == BR_OK) {
                host_->Log(br::LogLevel::Info, "Added " + std::to_string(orders.size()) + " order(s) to " + prefab);
                continue;
            }
            if (rc != BR_VENDING_FULL) {
                host_->Log(br::LogLevel::Error, "Could not add orders to " + prefab + " (unknown item shortname?)");
                continue;
            }
            // The target is full: stand a machine with these orders next to it.
            const float yaw = brutil::Get<float>(*best, "rotY", 0), r = yaw * kPi / 180.0f;
            const float slot = -spacing_;
            const auto spawned = host_->SpawnEntity(prefab, brutil::Get<float>(*best, "x", 0) + std::cos(r) * slot, brutil::Get<float>(*best, "y", 0),
                                                    brutil::Get<float>(*best, "z", 0) - std::sin(r) * slot, yaw);
            if (!spawned) {
                continue;
            }
            spawned_.push_back(*spawned);
            const json spec = {{"name", brutil::Get<std::string>(add, "FallbackName", "Shop")}, {"infinite", true}, {"orders", orders}};
            host_->VendingSetup(*spawned, spec.dump());
            host_->Log(br::LogLevel::Info, prefab + " already has 7 orders; placed a separate machine next to it");
        }
    }

    std::string List() const {
        json outpost = json::array();
        for (const auto& m : brutil::ParseOr(host_->Monuments(), json::array())) {
            if (brutil::Get<std::string>(m, "name", "").find("/compound.prefab") != std::string::npos) {
                outpost = brutil::ParseOr(host_->EntitiesInRadius(brutil::Get<float>(m, "x", 0), brutil::Get<float>(m, "y", 0),
                                                                  brutil::Get<float>(m, "z", 0), 150.0f),
                                          json::array());
            }
        }
        std::string out;
        for (const auto& e : outpost) {
            const auto prefab = brutil::Get<std::string>(e, "prefab", "");
            if (prefab.find("/npcvendingmachines/") == std::string::npos) {
                continue;
            }
            out += prefab.substr(prefab.rfind('/') + 1) + ":";
            for (const auto& o : brutil::ParseOr(host_->VendingOrders(brutil::Get<uint64_t>(e, "id", 0)), json::array())) {
                out += " " + std::to_string(brutil::Get<int>(o, "sellAmount", 0)) + "x " + brutil::Get<std::string>(o, "sell", "") +
                       (brutil::Get<bool>(o, "blueprint", false) ? " (BP)" : "") + " for " + std::to_string(brutil::Get<int>(o, "currencyAmount", 0)) +
                       " " + brutil::Get<std::string>(o, "currency", "") + " [" + brutil::Get<std::string>(o, "category", "") + "];";
            }
            out += "\n";
        }
        return out.empty() ? "No Outpost vending machines found" : out;
    }

    bool PoseFor(int index, const json& machine, const json& outpostMachines, Pose& out) const {
        const json saved = brutil::ParseOr(host_->Get("place." + std::to_string(index)), json());
        if (saved.is_object()) {
            out = Pose{brutil::Get<float>(saved, "x", 0), brutil::Get<float>(saved, "y", 0), brutil::Get<float>(saved, "z", 0),
                       brutil::Get<float>(saved, "yaw", 0)};
            return true;
        }
        const auto anchor = brutil::Get<std::string>(machine, "Anchor", "npcvendingmachine_farming");
        for (const auto& e : outpostMachines) {
            if (brutil::Get<uint64_t>(e, "owner", 0) != 0 || brutil::Get<std::string>(e, "prefab", "").find(anchor) == std::string::npos) {
                continue;
            }
            const float yaw = brutil::Get<float>(e, "rotY", 0);
            const float r = yaw * kPi / 180.0f;
            const float slot = static_cast<float>(brutil::Get<int>(machine, "Slot", 1)) * spacing_;
            // Unity: right = (cos yaw, -sin yaw) on the XZ plane; Outpost machines stand side by side along it.
            out = Pose{brutil::Get<float>(e, "x", 0) + std::cos(r) * slot, brutil::Get<float>(e, "y", 0),
                       brutil::Get<float>(e, "z", 0) - std::sin(r) * slot, yaw};
            return true;
        }
        return false;
    }

    void Despawn() {
        if (host_ != nullptr) {
            for (const auto id : spawned_) {
                host_->KillEntity(id);
            }
        }
        spawned_.clear();
    }

    br::Host* host_ = nullptr;
    json cfg_;
    float spacing_ = 2.18f;
    std::vector<uint64_t> spawned_;
};

BR_PLUGIN(OutpostShop, "OutpostShop", "1.0.0", "BetterRusted", "Outpost buyback vending machines with infinite stock")
