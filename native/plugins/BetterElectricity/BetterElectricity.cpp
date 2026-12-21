// BetterElectricity: keeps the Power Plant running so powerline poles and the Drone Marketplace (delivery terminals)
// always have power, and players cannot switch it off by pulling the heavy fuses.
//
// How: the power plant counts "inserted fuses + powergrid.simulatePowerPlantFuses". Simulating enough fuses keeps the
// grid at its top stage whatever players do with the real fuses. Optionally real fuses never decay and the marketplace
// accepts orders without waiting for its charge.
//
// Config (betterrusted/config/plugins/BetterElectricity.json, editable in the admin panel; reload the plugin after saving):
//   AlwaysOn                  simulate fuses so the power plant always runs at full power
//   SimulatedFuses            how many fuses to simulate (anything at or above the plant's socket count means full power)
//   FusesNeverDecay           heavy fuses players insert never burn out
//   MarketplaceAlwaysPowered  drone marketplace terminals accept orders at any charge level
// Unloading the plugin restores the previous values.
//
// Console: betterelectricity.status
#include "br_util.hpp"

#include <vector>

namespace br = betterrusted;
using brutil::json;

namespace {
struct ConVar {
    std::string name;
    std::string value;     // value this plugin enforces
    std::string original;  // value before the plugin changed it
    std::string fallback;  // Rust's default, used when the console cannot be read yet (plugins load before it is ready)
};

// "powergrid.fuselifespanseconds: \"9600\"" -> "9600"
std::string ParseValue(const std::string& reply) {
    const auto first = reply.find('"');
    const auto last = reply.rfind('"');
    if (first == std::string::npos || last <= first) {
        return {};
    }
    return reply.substr(first + 1, last - first - 1);
}
}  // namespace

class BetterElectricity final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"AlwaysOn", true},
            {"SimulatedFuses", 100},
            {"FusesNeverDecay", true},
            {"MarketplaceAlwaysPowered", true},
        };
        const json cfg = brutil::LoadConfig(host, defaults);
        if (brutil::Get<bool>(cfg, "AlwaysOn", true)) {
            const int fuses = std::max(1, brutil::Get<int>(cfg, "SimulatedFuses", 100));
            vars_.push_back({"powergrid.simulatePowerPlantFuses", std::to_string(fuses), {}, "0"});
        }
        if (brutil::Get<bool>(cfg, "FusesNeverDecay", true)) {
            vars_.push_back({"powergrid.fuseLifespanSeconds", "0", {}, "9600"});
        }
        if (brutil::Get<bool>(cfg, "MarketplaceAlwaysPowered", true)) {
            vars_.push_back({"powergrid.marketplaceRequiredChargeFraction", "0", {}, "0.5"});
        }
        vars_.push_back({"powergrid.enabled", "True", {}, "True"});

        for (auto& v : vars_) {
            v.original = ParseValue(host.RunConsole(v.name).value_or(""));
            // Empty: console not ready yet. Equal to our value: left over from a previous load of this plugin.
            if (v.original.empty() || brutil::Lower(v.original) == brutil::Lower(v.value)) {
                v.original = v.fallback;
            }
        }
        Apply();

        host.Subscribe(br::Hook::ServerInit);
        host.Subscribe(br::Hook::ServerReady);
        host.RegisterCommand("betterelectricity.status", false, [this](const br::CommandCall& call) { call.Reply(Status()); });
        // At server start the console answers only later; the status is logged once the server is ready.
        const auto status = Status();
        if (status.find("=,") == std::string::npos && status.back() != '=') {
            host.Log(br::LogLevel::Info, "BetterElectricity ready: " + status);
        }
        return true;
    }

    void OnShutdown(br::Host& host) override {
        for (const auto& v : vars_) {
            if (!v.original.empty()) {
                host.RunConsole(v.name + " " + v.original);
            }
        }
        host_ = nullptr;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        // server.cfg runs after plugins load; enforce again once the world is up.
        Apply();
        if (args.Id() == br::Hook::ServerReady) {
            host.Log(br::LogLevel::Info, "BetterElectricity active: " + Status());
            const json list = brutil::ParseOr(host.Monuments(), json::array());
            bool plant = false;
            for (const auto& m : list) {
                if (brutil::Get<std::string>(m, "name", "").find("powerplant") != std::string::npos) {
                    plant = true;
                }
            }
            if (!plant) {
                host.Log(br::LogLevel::Warning, "This map has no Power Plant; powerline poles stay unpowered, the marketplace setting still applies");
            }
        }
        return br::HookResult::Continue;
    }

private:
    void Apply() {
        if (host_ == nullptr) {
            return;
        }
        for (const auto& v : vars_) {
            host_->RunConsole(v.name + " " + v.value);
        }
    }

    std::string Status() const {
        if (host_ == nullptr) {
            return {};
        }
        std::string out;
        for (const auto& v : vars_) {
            if (!out.empty()) {
                out += ", ";
            }
            out += v.name.substr(v.name.find('.') + 1) + "=" + ParseValue(host_->RunConsole(v.name).value_or(""));
        }
        return out;
    }

    br::Host* host_ = nullptr;
    std::vector<ConVar> vars_;
};

BR_PLUGIN(BetterElectricity, "BetterElectricity", "1.0.0", "BetterRusted", "Power Plant always on; delivery terminals always powered")
