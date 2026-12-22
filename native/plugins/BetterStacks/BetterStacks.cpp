// BetterStacks: larger item stacks (x2, x5 ...), per category or per item.
//
// Config (betterrusted/config/plugins/BetterStacks.json, editable in the admin panel; reload the plugin after saving):
//   Multiplier   stack multiplier for every stackable item (items that do not stack, like weapons and tools, stay at 1)
//   Categories   { "<category>": multiplier } e.g. "Resources": 5, "Ammunition": 2, "Component": 2, "Medical": 1
//   Items        { "<shortname>": stack size } exact stack size for one item, overrides everything else
//   Exclude      shortnames left at the game's stack size
// Sizes are always computed from the game's original stack size, so changing the multiplier never compounds. Unloading the
// plugin restores the original sizes.
//
// Console: betterstacks.info <shortname>   current and original stack size
#include "br_util.hpp"

#include <cmath>
#include <unordered_map>
#include <unordered_set>

namespace br = betterrusted;
using brutil::json;

class BetterStacks final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"Multiplier", 2.0},
            {"Categories", json::object()},
            {"Items", json::object()},
            {"Exclude", json::array()},
        };
        const json cfg = brutil::LoadConfig(host, defaults);
        multiplier_ = brutil::Get<double>(cfg, "Multiplier", 2.0);
        // Keep the objects alive: items() on a temporary would dangle inside the loop.
        const json categories = cfg.value("Categories", json::object());
        const json items = cfg.value("Items", json::object());
        for (auto& [k, v] : categories.items()) {
            if (v.is_number() && v.get<double>() > 0) {
                categories_[k] = v.get<double>();
            }
        }
        for (auto& [k, v] : items.items()) {
            if (v.is_number_integer() && v.get<int>() > 0) {
                items_[k] = v.get<int>();
            }
        }
        for (const auto& e : cfg.value("Exclude", json::array())) {
            if (e.is_string()) {
                exclude_.insert(e.get<std::string>());
            }
        }
        host.Subscribe(br::Hook::ServerInit);
        host.RegisterCommand("betterstacks.info", false, [this](const br::CommandCall& call) {
            if (call.Args().empty()) {
                call.Reply("Usage: betterstacks.info <shortname>");
                return;
            }
            const std::string name(call.Args()[0]);
            for (const auto& i : brutil::ParseOr(host_->Items(), json::array())) {
                if (brutil::Get<std::string>(i, "item", "") == name) {
                    call.Reply(name + ": stack " + std::to_string(brutil::Get<int>(i, "stack", 0)) + " (game default " +
                               std::to_string(brutil::Get<int>(i, "originalStack", 0)) + ")");
                    return;
                }
            }
            call.Reply("Unknown item " + name);
        });
        Apply();  // items are already loaded when the plugin is reloaded on a running server
        return true;
    }

    void OnShutdown(br::Host& host) override {
        for (const auto& i : brutil::ParseOr(host.Items(), json::array())) {
            const int original = brutil::Get<int>(i, "originalStack", 0);
            if (original > 0 && original != brutil::Get<int>(i, "stack", 0)) {
                host.SetItemStack(brutil::Get<std::string>(i, "item", ""), original);
            }
        }
        host_ = nullptr;
    }

    br::HookResult OnHook(br::Host&, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::ServerInit) {
            Apply();
        }
        return br::HookResult::Continue;
    }

private:
    void Apply() {
        const json list = brutil::ParseOr(host_->Items(), json::array());
        if (list.empty()) {
            return;  // not loaded yet; applied at server init
        }
        int changed = 0;
        for (const auto& i : list) {
            const auto name = brutil::Get<std::string>(i, "item", "");
            const int original = brutil::Get<int>(i, "originalStack", 1);
            int target = original;
            if (const auto it = items_.find(name); it != items_.end()) {
                target = it->second;
            } else if (original > 1 && exclude_.count(name) == 0) {
                double m = multiplier_;
                if (const auto c = categories_.find(brutil::Get<std::string>(i, "category", "")); c != categories_.end()) {
                    m = c->second;
                }
                target = static_cast<int>(std::max<long long>(1, std::min<long long>(1000000, std::llround(original * m))));
            }
            if (target != brutil::Get<int>(i, "stack", original) && host_->SetItemStack(name, target)) {
                ++changed;
            }
        }
        char buf[96];
        std::snprintf(buf, sizeof(buf), "Stack sizes applied (x%g): %d items changed", multiplier_, changed);
        host_->Log(br::LogLevel::Info, buf);
    }

    br::Host* host_ = nullptr;
    double multiplier_ = 2.0;
    std::unordered_map<std::string, double> categories_;
    std::unordered_map<std::string, int> items_;
    std::unordered_set<std::string> exclude_;
};

BR_PLUGIN(BetterStacks, "BetterStacks", "1.0.0", "BetterRusted", "Item stack sizes x2 (or any multiplier)")
