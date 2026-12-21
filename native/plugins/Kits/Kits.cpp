// Kits: claimable item kits (starter, pvp, build, ...) with an in-game GUI, cooldowns, use limits and permissions.
//
// Players: /kit opens the GUI, /kit <name> claims directly, /kit list prints the kits.
// Config (betterrusted/config/plugins/Kits.json, editable in the admin panel; reload the plugin after saving):
//   Kits[]: Name (id, lower case), Title, Description, Cooldown (seconds, 0 = none), MaxUses (0 = unlimited),
//           Permission ("" = everyone; e.g. "kits.pvp", grant it to a group in the admin panel),
//           Items[]: Item (shortname), Amount, Skin, Container ("main", "belt" or "wear")
//   AutoKit: kit name given on every respawn without cooldown ("" = off)
// Usage per player is stored in the plugin's key-value data (MySQL), so cooldowns survive restarts.
#include "br_util.hpp"

#include <map>
#include <vector>

namespace br = betterrusted;
using brutil::json;
namespace cui = brutil::cui;

namespace {

struct KitItem {
    std::string item;
    int amount = 1;
    uint64_t skin = 0;
    br::ItemContainer container = br::ItemContainer::Main;
};

struct Kit {
    std::string name, title, description, permission;
    int64_t cooldown = 0;
    int maxUses = 0;
    std::vector<KitItem> items;
};

const char* kUi = "kits.ui";

json DefaultConfig() {
    auto item = [](const char* shortname, int amount, const char* container = "main") {
        return json{{"Item", shortname}, {"Amount", amount}, {"Skin", 0}, {"Container", container}};
    };
    return {
        {"AutoKit", ""},
        {"Kits",
         json::array({
             {{"Name", "starter"},
              {"Title", "Starter"},
              {"Description", "Basic tools, food and bandages to get going."},
              {"Cooldown", 600},
              {"MaxUses", 0},
              {"Permission", ""},
              {"Items", json::array({item("stonehatchet", 1, "belt"), item("stone.pickaxe", 1, "belt"), item("spear.wooden", 1, "belt"),
                                     item("torch", 1, "belt"), item("bandage", 5), item("chicken.cooked", 5)})}},
             {{"Name", "pvp"},
              {"Title", "PvP"},
              {"Description", "Semi-auto pistol, ammo, armor and meds."},
              {"Cooldown", 3600},
              {"MaxUses", 0},
              {"Permission", "kits.pvp"},
              {"Items", json::array({item("pistol.semiauto", 1, "belt"), item("ammo.pistol", 64), item("syringe.medical", 5, "belt"),
                                     item("bandage", 5), item("metal.facemask", 1, "wear"), item("metal.plate.torso", 1, "wear"),
                                     item("roadsign.kilt", 1, "wear"), item("hoodie", 1, "wear"), item("pants", 1, "wear"),
                                     item("shoes.boots", 1, "wear"), item("tactical.gloves", 1, "wear")})}},
             {{"Name", "build"},
              {"Title", "Build"},
              {"Description", "Building plan, hammer, materials and a tool cupboard."},
              {"Cooldown", 1800},
              {"MaxUses", 0},
              {"Permission", "kits.build"},
              {"Items", json::array({item("building.planner", 1, "belt"), item("hammer", 1, "belt"), item("wood", 3000), item("stones", 2000),
                                     item("metal.fragments", 500), item("cupboard.tool", 1), item("door.hinged.metal", 1), item("lock.code", 1),
                                     item("box.wooden.large", 1)})}},
         })},
    };
}

br::ItemContainer ParseContainer(const std::string& s) {
    const auto l = brutil::Lower(s);
    if (l == "belt") return br::ItemContainer::Belt;
    if (l == "wear") return br::ItemContainer::Wear;
    return br::ItemContainer::Main;
}

}  // namespace

class Kits final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json cfg = brutil::LoadConfig(host, DefaultConfig());
        autoKit_ = brutil::Lower(brutil::Get<std::string>(cfg, "AutoKit", ""));
        if (cfg.contains("Kits") && cfg["Kits"].is_array()) {
            for (const auto& k : cfg["Kits"]) {
                Kit kit;
                kit.name = brutil::Lower(brutil::Get<std::string>(k, "Name", ""));
                if (kit.name.empty() || kit.name.find(' ') != std::string::npos) {
                    host.Log(br::LogLevel::Warning, "Skipping a kit without a valid Name");
                    continue;
                }
                kit.title = brutil::Get<std::string>(k, "Title", kit.name);
                kit.description = brutil::Get<std::string>(k, "Description", "");
                kit.permission = brutil::Lower(brutil::Get<std::string>(k, "Permission", ""));
                kit.cooldown = brutil::Get<int64_t>(k, "Cooldown", 0);
                kit.maxUses = brutil::Get<int>(k, "MaxUses", 0);
                if (k.contains("Items") && k["Items"].is_array()) {
                    for (const auto& i : k["Items"]) {
                        KitItem it;
                        it.item = brutil::Get<std::string>(i, "Item", "");
                        it.amount = brutil::Get<int>(i, "Amount", 1);
                        it.skin = brutil::Get<uint64_t>(i, "Skin", 0);
                        it.container = ParseContainer(brutil::Get<std::string>(i, "Container", "main"));
                        if (!it.item.empty() && it.amount > 0) {
                            kit.items.push_back(it);
                        }
                    }
                }
                if (!kit.permission.empty() && !host.RegisterPermission(kit.permission)) {
                    host.Log(br::LogLevel::Warning, "Kit '" + kit.name + "' has an invalid permission name '" + kit.permission + "'");
                }
                order_.push_back(kit.name);
                kits_[kit.name] = std::move(kit);
            }
        }
        host.RegisterPermission("kits.admin");

        host.RegisterCommand("kit", true, [this](const br::CommandCall& call) { ChatCommand(call); });
        host.RegisterCommand("kits.claim", false, [this](const br::CommandCall& call) {
            if (call.IsServer() || call.Args().empty()) {
                return;
            }
            const auto msg = Claim(call.CallerSteamId(), brutil::Lower(call.Args()[0]), false);
            host_->SendChat(call.CallerSteamId(), msg);
            ShowUi(call.CallerSteamId());
        });
        host.RegisterCommand("kits.close", false, [this](const br::CommandCall& call) {
            if (!call.IsServer()) {
                host_->CuiDestroy(call.CallerSteamId(), kUi);
            }
        });
        host.RegisterCommand("kits.reset", false, [this](const br::CommandCall& call) {
            // kits.reset <steamid>: clears cooldowns and uses of a player.
            if (call.Args().empty()) {
                call.Reply("Usage: kits.reset <steamid>");
                return;
            }
            const uint64_t id = std::strtoull(std::string(call.Args()[0]).c_str(), nullptr, 10);
            host_->Delete(Key(id));
            call.Reply("Kit usage reset for " + std::to_string(id));
        }, "kits.admin");

        host.Subscribe(br::Hook::PlayerRespawned);
        host.Subscribe(br::Hook::PlayerDisconnected);
        host.Log(br::LogLevel::Info, "Kits ready: " + std::to_string(kits_.size()) + " kits");
        return true;
    }

    void OnShutdown(br::Host&) override { host_ = nullptr; }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::PlayerRespawned && !autoKit_.empty()) {
            const auto it = kits_.find(autoKit_);
            if (it != kits_.end()) {
                Give(args.SteamId(), it->second);
            }
        } else if (args.Id() == br::Hook::PlayerDisconnected) {
            host.CuiDestroy(args.SteamId(), kUi);
        }
        return br::HookResult::Continue;
    }

private:
    static std::string Key(uint64_t steamId) { return "p." + std::to_string(steamId); }

    json Usage(uint64_t steamId) const { return brutil::ParseOr(host_->Get(Key(steamId)), json::object()); }

    // Empty when claimable, otherwise the reason.
    std::string Blocked(uint64_t steamId, const Kit& kit, const json& usage) const {
        if (!kit.permission.empty() && !host_->HasPermission(steamId, kit.permission)) {
            return "Locked";
        }
        const json u = usage.contains(kit.name) ? usage[kit.name] : json::object();
        const int uses = brutil::Get<int>(u, "uses", 0);
        if (kit.maxUses > 0 && uses >= kit.maxUses) {
            return "No uses left";
        }
        const int64_t wait = brutil::Get<int64_t>(u, "last", 0) + kit.cooldown - brutil::NowSeconds();
        if (kit.cooldown > 0 && wait > 0) {
            return "Ready in " + brutil::FormatDuration(wait);
        }
        return {};
    }

    std::string Claim(uint64_t steamId, const std::string& name, bool ignoreLimits) {
        const auto it = kits_.find(name);
        if (it == kits_.end()) {
            return "Unknown kit '" + brutil::EscapeRichText(name) + "'. Type /kit to see the kits.";
        }
        const Kit& kit = it->second;
        const auto state = brutil::ParseOr(host_->PlayerState(steamId), json::object());
        if (!brutil::Get<bool>(state, "alive", false)) {
            return "You must be alive to claim a kit.";
        }
        json usage = Usage(steamId);
        if (!ignoreLimits) {
            const auto reason = Blocked(steamId, kit, usage);
            if (!reason.empty()) {
                return "Kit " + kit.title + ": " + reason + ".";
            }
        }
        const int dropped = Give(steamId, kit);
        json& u = usage[kit.name];
        u["last"] = brutil::NowSeconds();
        u["uses"] = brutil::Get<int>(u, "uses", 0) + 1;
        host_->Set(Key(steamId), usage.dump());
        std::string msg = "<color=#8fd16a>You received the " + kit.title + " kit.</color>";
        if (dropped > 0) {
            msg += " Your inventory was full: " + std::to_string(dropped) + " item(s) were dropped at your feet.";
        }
        return msg;
    }

    // Returns how many stacks were dropped because the inventory was full.
    int Give(uint64_t steamId, const Kit& kit) {
        int dropped = 0;
        for (const auto& i : kit.items) {
            switch (host_->GiveItem(steamId, i.item, i.amount, i.skin, i.container)) {
                case br::GiveResult::Dropped:
                    ++dropped;
                    break;
                case br::GiveResult::Failed:
                    host_->Log(br::LogLevel::Warning, "Kit '" + kit.name + "': could not give '" + i.item + "' (unknown shortname?)");
                    break;
                default:
                    break;
            }
        }
        return dropped;
    }

    void ChatCommand(const br::CommandCall& call) {
        if (call.IsServer()) {
            call.Reply("Kits are claimed by players in game.");
            return;
        }
        const auto& args = call.Args();
        if (args.empty()) {
            ShowUi(call.CallerSteamId());
            return;
        }
        const auto sub = brutil::Lower(args[0]);
        if (sub == "list") {
            const json usage = Usage(call.CallerSteamId());
            std::string text = "Kits:";
            for (const auto& name : order_) {
                const auto& kit = kits_.at(name);
                const auto reason = Blocked(call.CallerSteamId(), kit, usage);
                text += "\n /kit " + kit.name + " - " + kit.title + (reason.empty() ? " (ready)" : " (" + reason + ")");
            }
            call.Reply(text);
            return;
        }
        call.Reply(Claim(call.CallerSteamId(), sub, false));
    }

    void ShowUi(uint64_t steamId) {
        const json usage = Usage(steamId);
        json ui = json::array();
        ui.push_back(cui::Panel(kUi, "Overlay", "0.08 0.08 0.08 0.94", "0.28 0.18", "0.72 0.82", true));
        ui.push_back(cui::Label("kits.ui.title", kUi, "KITS", 22, "0.03 0.9", "0.7 0.98", "MiddleLeft", "1 0.78 0.35 1",
                                "robotocondensed-bold.ttf"));
        cui::Button(ui, "kits.ui.close", kUi, "kits.close", "X", "0.7 0.2 0.2 0.9", "0.93 0.92", "0.985 0.98", 14);

        const double rowH = 0.86 / std::max<size_t>(order_.size(), 5);
        double top = 0.88;
        int index = 0;
        for (const auto& name : order_) {
            const Kit& kit = kits_.at(name);
            const auto reason = Blocked(steamId, kit, usage);
            const std::string row = "kits.ui.row" + std::to_string(index++);
            const double bottom = top - rowH + 0.01;
            auto f = [](double v) { return std::to_string(v); };
            ui.push_back(cui::Panel(row, kUi, "0.16 0.16 0.16 0.9", "0.02 " + f(bottom), "0.98 " + f(top)));
            ui.push_back(cui::Label(row + ".t", row, kit.title, 17, "0.02 0.5", "0.6 0.95", "MiddleLeft", "1 1 1 1", "robotocondensed-bold.ttf"));
            std::string details = kit.description;
            if (!kit.items.empty()) {
                details += details.empty() ? "" : "\n";
                size_t n = 0;
                for (const auto& i : kit.items) {
                    if (n == 6) {
                        details += " ...";
                        break;
                    }
                    details += (n++ ? ", " : "") + std::to_string(i.amount) + "x " + i.item;
                }
            }
            ui.push_back(cui::Label(row + ".d", row, details, 11, "0.02 0.05", "0.72 0.55", "UpperLeft", "0.8 0.8 0.8 1"));
            const bool ready = reason.empty();
            ui.push_back(cui::Label(row + ".s", row, ready ? "Ready" : reason, 12, "0.6 0.55", "0.78 0.95", "MiddleRight",
                                    ready ? "0.55 0.85 0.45 1" : "0.85 0.6 0.4 1"));
            cui::Button(ui, row + ".b", row, "kits.claim " + kit.name, ready ? "CLAIM" : "LOCKED",
                        ready ? "0.33 0.55 0.24 1" : "0.3 0.3 0.3 1", "0.8 0.2", "0.97 0.8", 14);
            top -= rowH;
        }
        host_->CuiDestroy(steamId, kUi);
        host_->CuiAdd(steamId, ui.dump());
    }

    br::Host* host_ = nullptr;
    std::string autoKit_;
    std::map<std::string, Kit> kits_;
    std::vector<std::string> order_;
};

BR_PLUGIN(Kits, "Kits", "1.0.0", "BetterRusted", "Starter, PvP and build kits with an in-game GUI")
