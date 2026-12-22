// GroupShare: everything a player is authorized on (tool cupboards, code locks, key locks, auto turrets) is shared with
// their team (the in-game group players create and invite to). Applies to buildings that already exist, ends as soon as
// someone leaves the team, and each player can switch it off for their own authorizations with /groupshare.
//
// Players: /groupshare        toggles sharing of your authorizations with your team
//          /groupshare on|off sets it
// Config (betterrusted/config/plugins/GroupShare.json, editable in the admin panel; reload the plugin after saving):
//   ToolCupboards, CodeLocks, KeyLocks, Turrets   what is shared
//   DefaultEnabled                                sharing for players who never used /groupshare
//   Messages                                      texts shown to players
// Choices are stored in the plugin's key-value data (MySQL).
#include "br_util.hpp"

namespace br = betterrusted;
using brutil::json;

class GroupShare final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"ToolCupboards", true},
            {"CodeLocks", true},
            {"KeyLocks", true},
            {"Turrets", true},
            {"DefaultEnabled", true},
            {"Messages",
             {{"On", "<color=#8fd16a>Sdílení zapnuto:</color> tvůj tým má přístup k tvým Tool Cupboardům, zámkům a turretům."},
              {"Off", "<color=#ff8a65>Sdílení vypnuto:</color> tvůj tým už nemá přístup přes tvoje autorizace."},
              {"Usage", "Použití: /groupshare [on|off]"}}},
        };
        cfg_ = brutil::LoadConfig(host, defaults);
        uint32_t kinds = 0;
        if (brutil::Get<bool>(cfg_, "ToolCupboards", true)) kinds |= BR_SHARE_TOOL_CUPBOARDS;
        if (brutil::Get<bool>(cfg_, "CodeLocks", true)) kinds |= BR_SHARE_CODE_LOCKS;
        if (brutil::Get<bool>(cfg_, "KeyLocks", true)) kinds |= BR_SHARE_KEY_LOCKS;
        if (brutil::Get<bool>(cfg_, "Turrets", true)) kinds |= BR_SHARE_TURRETS;
        defaultEnabled_ = brutil::Get<bool>(cfg_, "DefaultEnabled", true);
        if (!host.TeamShareConfigure(kinds, defaultEnabled_)) {
            host.Log(br::LogLevel::Error, "This BetterRusted host does not support team sharing (ABI 1.1 with team_share required)");
            return false;
        }
        choices_ = brutil::ParseOr(host.Get("choices"), json::object());
        if (!choices_.is_object()) {
            choices_ = json::object();
        }
        for (auto& [id, enabled] : choices_.items()) {
            if (enabled.is_boolean()) {
                host.TeamShareSetPlayer(std::strtoull(id.c_str(), nullptr, 10), enabled.get<bool>());
            }
        }
        host.RegisterCommand("groupshare", true, [this](const br::CommandCall& call) { Command(call); });
        host.Log(br::LogLevel::Info, "GroupShare ready (" + std::to_string(choices_.size()) + " player choices loaded)");
        return true;
    }

    void OnShutdown(br::Host& host) override {
        host.TeamShareConfigure(0, true);  // plugin removed: no sharing
        host_ = nullptr;
    }

private:
    std::string Message(const char* key) const {
        return brutil::Get<std::string>(cfg_.value("Messages", json::object()), key, key);
    }

    void Command(const br::CommandCall& call) {
        if (call.IsServer()) {
            call.Reply("Players use /groupshare in game.");
            return;
        }
        const auto id = call.CallerSteamId();
        const auto key = std::to_string(id);
        const bool current = choices_.contains(key) && choices_[key].is_boolean() ? choices_[key].get<bool>() : defaultEnabled_;
        bool next = !current;
        if (!call.Args().empty()) {
            const auto arg = brutil::Lower(call.Args()[0]);
            if (arg == "on" || arg == "zapnout") {
                next = true;
            } else if (arg == "off" || arg == "vypnout") {
                next = false;
            } else {
                call.Reply(Message("Usage"));
                return;
            }
        }
        choices_[key] = next;
        host_->Set("choices", choices_.dump());
        host_->TeamShareSetPlayer(id, next);
        call.Reply(Message(next ? "On" : "Off"));
    }

    br::Host* host_ = nullptr;
    json cfg_;
    json choices_ = json::object();
    bool defaultEnabled_ = true;
};

BR_PLUGIN(GroupShare, "GroupShare", "1.0.0", "BetterRusted", "Shares cupboard, lock and turret authorization within a team (/groupshare)")
