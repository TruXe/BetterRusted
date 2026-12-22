// BetterChat: shows group chat prefixes (set per group in the admin panel: Groups > Edit > Chat prefix / Prefix color)
// in front of player names, optionally colors names and messages per group.
//
// Config (betterrusted/config/plugins/BetterChat.json, editable in the admin panel; reload the plugin after saving):
//   MaxPrefixes          how many group prefixes to show, highest rank first (0 = all)
//   PrefixSeparator      text between prefixes
//   NameColorFromGroup   color the name with the highest-ranked group's prefix color instead of Rust's default
//   MessageColors        { "<group>": "#RRGGBB" } message color for members of a group (highest rank wins)
//   ShowInTeamChat       also apply prefixes in team chat
#include "br_util.hpp"

#include <unordered_map>

namespace br = betterrusted;
using brutil::json;

class BetterChat final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        const json defaults = {
            {"MaxPrefixes", 2},
            {"PrefixSeparator", " "},
            {"NameColorFromGroup", false},
            {"MessageColors", json::object()},
            {"ShowInTeamChat", true},
        };
        cfg_ = brutil::LoadConfig(host, defaults);
        maxPrefixes_ = brutil::Get<int>(cfg_, "MaxPrefixes", 2);
        separator_ = brutil::Get<std::string>(cfg_, "PrefixSeparator", " ");
        nameColorFromGroup_ = brutil::Get<bool>(cfg_, "NameColorFromGroup", false);
        showInTeam_ = brutil::Get<bool>(cfg_, "ShowInTeamChat", true);
        if (cfg_.contains("MessageColors") && cfg_["MessageColors"].is_object()) {
            for (auto& [group, color] : cfg_["MessageColors"].items()) {
                if (color.is_string() && brutil::IsColor(color.get<std::string>())) {
                    messageColors_[group] = color.get<std::string>();
                }
            }
        }
        if (!host.Subscribe(br::Hook::PlayerChatFormat)) {
            host.Log(br::LogLevel::Error, "This BetterRusted host does not support chat formatting (ABI 1.1 required)");
            return false;
        }
        host.RegisterCommand("betterchat.groups", false, [&host](const br::CommandCall& call) {
            // Shows what BetterChat would render for a player: betterchat.groups <steamid>
            if (call.Args().empty()) {
                call.Reply("Usage: betterchat.groups <steamid>");
                return;
            }
            const uint64_t id = std::strtoull(std::string(call.Args()[0]).c_str(), nullptr, 10);
            call.Reply(host.PlayerGroups(id).value_or("[]"));
        });
        host.Log(br::LogLevel::Info, "BetterChat ready: prefixes come from the groups' chat settings in the admin panel");
        return true;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        if (args.Id() != br::Hook::PlayerChatFormat) {
            return br::HookResult::Continue;
        }
        if (args.Channel() == BR_CHAT_TEAM && !showInTeam_) {
            return br::HookResult::Continue;
        }
        const json groups = brutil::ParseOr(host.PlayerGroups(args.SteamId()), json::array());
        if (!groups.is_array()) {
            return br::HookResult::Continue;
        }
        std::string prefixes;
        std::string topColor;
        std::string messageColor;
        int shown = 0;
        for (const auto& g : groups) {  // highest rank first
            const auto prefix = brutil::Get<std::string>(g, "chatPrefix", "");
            const auto color = brutil::Get<std::string>(g, "chatColor", "");
            const auto name = brutil::Get<std::string>(g, "name", "");
            if (messageColor.empty()) {
                const auto it = messageColors_.find(name);
                if (it != messageColors_.end()) {
                    messageColor = it->second;
                }
            }
            if (prefix.empty() || (maxPrefixes_ > 0 && shown >= maxPrefixes_)) {
                continue;
            }
            if (topColor.empty() && brutil::IsColor(color)) {
                topColor = color;
            }
            if (!prefixes.empty()) {
                prefixes += separator_;
            }
            const auto safe = brutil::EscapeRichText(prefix);
            prefixes += brutil::IsColor(color) ? "<color=" + color + ">" + safe + "</color>" : safe;
            ++shown;
        }
        if (prefixes.empty() && messageColor.empty()) {
            return br::HookResult::Continue;
        }
        if (!prefixes.empty()) {
            host.SetHookName(prefixes + " " + std::string(args.PlayerName()));
        }
        if (nameColorFromGroup_ && !topColor.empty()) {
            host.SetHookNameColor(topColor);
        }
        if (!messageColor.empty()) {
            host.SetHookText("<color=" + messageColor + ">" + std::string(args.Text()) + "</color>");
        }
        return br::HookResult::Continue;
    }

private:
    json cfg_;
    int maxPrefixes_ = 2;
    std::string separator_ = " ";
    bool nameColorFromGroup_ = false;
    bool showInTeam_ = true;
    std::unordered_map<std::string, std::string> messageColors_;
};

BR_PLUGIN(BetterChat, "BetterChat", "1.0.0", "BetterRusted", "Group chat prefixes and colors from the admin panel")
