// BetterLoot: server rates (x2, x5, x100 ...) for gathering, pickups and loot containers.
//
// Config (betterrusted/config/plugins/BetterLoot.json, editable in the admin panel; reload the plugin after saving):
//   Rate                  base multiplier for everything below that is 0, e.g. 2, 5, 100
//   Gather / GatherBonus  multiplier for hitting trees, ore and corpses / for the finishing-hit bonus (0 = Rate)
//   Pickup                multiplier for hemp, stones, mushrooms, wood piles (0 = Rate)
//   Loot                  multiplier for stackable items in crates and barrels (0 = Rate)
//   ItemMultipliers       { "<shortname>": multiplier } overrides for one item everywhere (gather, pickup and loot)
//   LootCategoryMultipliers { "<category>": multiplier } e.g. Weapon, Attire, Tool, Ammunition, Component, Resources
//   LootExcludedContainers  container prefab substrings left vanilla, e.g. "supply_drop"
//
// Commands:
//   /rates                         shows the current rates (everyone)
//   betterloot.setrate <n|reset>   console or chat (permission betterloot.admin): sets a live Rate override (saved),
//                                  e.g. betterloot.setrate 100. New loot uses it at the next container refresh.
#include "br_util.hpp"

#include <cmath>
#include <unordered_map>
#include <vector>

namespace br = betterrusted;
using brutil::json;

class BetterLoot final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        const json defaults = {
            {"Rate", 2.0},
            {"Gather", 0.0},
            {"GatherBonus", 0.0},
            {"Pickup", 0.0},
            {"Loot", 0.0},
            {"ItemMultipliers", json::object()},
            {"LootCategoryMultipliers", {{"Weapon", 1.0}, {"Attire", 1.0}, {"Tool", 1.0}}},
            {"LootExcludedContainers", json::array()},
        };
        const json cfg = brutil::LoadConfig(host, defaults);
        configRate_ = brutil::Get<double>(cfg, "Rate", 2.0);
        gather_ = brutil::Get<double>(cfg, "Gather", 0.0);
        bonus_ = brutil::Get<double>(cfg, "GatherBonus", 0.0);
        pickup_ = brutil::Get<double>(cfg, "Pickup", 0.0);
        loot_ = brutil::Get<double>(cfg, "Loot", 0.0);
        ReadMap(cfg, "ItemMultipliers", items_);
        ReadMap(cfg, "LootCategoryMultipliers", categories_);
        if (cfg.contains("LootExcludedContainers") && cfg["LootExcludedContainers"].is_array()) {
            for (const auto& e : cfg["LootExcludedContainers"]) {
                if (e.is_string() && !e.get<std::string>().empty()) {
                    excluded_.push_back(e.get<std::string>());
                }
            }
        }
        if (const auto saved = host.Get("rate_override")) {
            const double v = std::atof(saved->c_str());
            if (v > 0) {
                override_ = v;
            }
        }

        host.RegisterPermission("betterloot.admin");
        if (!host.Subscribe(br::Hook::Gather) || !host.Subscribe(br::Hook::LootSpawned)) {
            host.Log(br::LogLevel::Error, "This BetterRusted host does not support gather/loot hooks (ABI 1.1 required)");
            return false;
        }
        host.RegisterCommand("rates", true, [this](const br::CommandCall& call) { call.Reply(Describe()); });
        auto setRate = [this, &host](const br::CommandCall& call) {
            if (call.Args().empty()) {
                call.Reply(Describe() + "\nUsage: betterloot.setrate <multiplier|reset>");
                return;
            }
            const std::string arg(call.Args()[0]);
            if (arg == "reset") {
                override_ = 0;
                host.Delete("rate_override");
            } else {
                const double v = std::atof(arg.c_str());
                if (!(v > 0) || v > 100000) {
                    call.Reply("Rate must be a number between 0 and 100000, e.g. 2, 5 or 100");
                    return;
                }
                override_ = v;
                host.Set("rate_override", arg);
            }
            host.SendChat(0, "<color=#ffb347>Server rates changed:</color> " + Describe());
            call.Reply(Describe());
        };
        host.RegisterCommand("betterloot.setrate", false, setRate, "betterloot.admin");
        host.RegisterCommand("setrate", true, setRate, "betterloot.admin");
        host.Log(br::LogLevel::Info, "BetterLoot ready: " + Describe());
        return true;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        switch (args.Id()) {
            case br::Hook::Gather:
                OnGather(host, args);
                break;
            case br::Hook::LootSpawned:
                OnLoot(host, args);
                break;
            default:
                break;
        }
        return br::HookResult::Continue;
    }

private:
    double Rate() const { return override_ > 0 ? override_ : configRate_; }
    double Or(double v) const { return v > 0 ? v : Rate(); }

    double ItemOr(const std::string& item, double fallback) const {
        const auto it = items_.find(item);
        return it != items_.end() ? it->second : fallback;
    }

    void OnGather(br::Host& host, const br::HookArgs& args) {
        double m;
        switch (args.Kind()) {
            case br::GatherKind::Bonus: m = Or(bonus_ > 0 ? bonus_ : gather_); break;
            case br::GatherKind::Pickup: m = Or(pickup_); break;
            default: m = Or(gather_); break;
        }
        m = ItemOr(std::string(args.Text()), m);
        if (m == 1.0) {
            return;
        }
        const auto scaled = static_cast<int64_t>(std::llround(static_cast<double>(args.Amount()) * m));
        // Never round a non-zero gather down to nothing unless the multiplier is explicitly 0.
        host.SetHookAmount(m > 0 && args.Amount() > 0 && scaled < 1 ? 1 : scaled);
    }

    void OnLoot(br::Host& host, const br::HookArgs& args) {
        const std::string prefab(args.EntityPrefab());
        for (const auto& ex : excluded_) {
            if (prefab.find(ex) != std::string::npos) {
                return;
            }
        }
        const double base = Or(loot_);
        const json items = brutil::ParseOr(host.ContainerItems(args.EntityNetId()), json::array());
        if (!items.is_array()) {
            return;
        }
        for (const auto& it : items) {
            const int maxStack = brutil::Get<int>(it, "maxStack", 1);
            const int amount = brutil::Get<int>(it, "amount", 0);
            if (maxStack <= 1 || amount <= 0) {
                continue;  // weapons, tools and other unstackables stay single
            }
            double m = base;
            const auto cat = categories_.find(brutil::Get<std::string>(it, "category", ""));
            if (cat != categories_.end()) {
                m = cat->second;
            }
            m = ItemOr(brutil::Get<std::string>(it, "item", ""), m);
            if (m == 1.0) {
                continue;
            }
            const auto scaled = static_cast<int64_t>(std::llround(amount * m));
            const int target = static_cast<int>(std::max<int64_t>(m > 0 ? 1 : 0, std::min<int64_t>(scaled, maxStack)));
            host.ContainerSetAmount(args.EntityNetId(), brutil::Get<int>(it, "slot", 0), target);
        }
    }

    std::string Describe() const {
        auto f = [](double v) {
            char buf[32];
            std::snprintf(buf, sizeof(buf), "x%g", v);
            return std::string(buf);
        };
        return "Gather " + f(Or(gather_)) + ", bonus " + f(Or(bonus_ > 0 ? bonus_ : gather_)) + ", pickup " + f(Or(pickup_)) +
               ", loot " + f(Or(loot_)) + (override_ > 0 ? " (live override)" : "");
    }

    static void ReadMap(const json& cfg, const char* key, std::unordered_map<std::string, double>& out) {
        if (!cfg.contains(key) || !cfg[key].is_object()) {
            return;
        }
        for (auto& [k, v] : cfg[key].items()) {
            if (v.is_number() && v.get<double>() >= 0) {
                out[k] = v.get<double>();
            }
        }
    }

    double configRate_ = 2.0, gather_ = 0, bonus_ = 0, pickup_ = 0, loot_ = 0, override_ = 0;
    std::unordered_map<std::string, double> items_;
    std::unordered_map<std::string, double> categories_;
    std::vector<std::string> excluded_;
};

BR_PLUGIN(BetterLoot, "BetterLoot", "1.0.0", "BetterRusted", "Gather, pickup and loot rates (x2, x5, x100)")
