// __NAME__: describe what the plugin does.
//
// Config: betterrusted/config/plugins/__NAME__.json (created with the defaults below; editable in the admin panel).
// Build:  cmake --build build/plugins --config Release, then copy build/plugins/out/__NAME__.dll (.so) to betterrusted/native/.
#include "br_util.hpp"

#include <string>

namespace br = betterrusted;
using brutil::json;

class __NAME__ final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        const json cfg = brutil::LoadConfig(host, json{{"Greeting", "Hello from __NAME__"}});
        greeting_ = brutil::Get<std::string>(cfg, "Greeting", "Hello");

        host.RegisterPermission("__LOWER__.use");
        host.Subscribe(br::Hook::PlayerConnected);
        const bool ok = host.RegisterCommand(
            "__LOWER__", true, [this](const br::CommandCall& call) { call.Reply(greeting_); }, "__LOWER__.use");
        if (!ok) {
            host.Log(br::LogLevel::Error, "Could not register /__LOWER__");
            return false;
        }
        return true;
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::PlayerConnected) {
            host.SendChat(args.SteamId(), greeting_);
        }
        return br::HookResult::Continue;
    }

private:
    std::string greeting_;
};

BR_PLUGIN(__NAME__, "__NAME__", "0.1.0", "__AUTHOR__", "Describe __NAME__ here")
