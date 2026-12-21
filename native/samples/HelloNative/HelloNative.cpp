#include "betterrusted.hpp"

#include <string>

namespace br = betterrusted;

// Greets players, counts /hellonative uses in persistent storage and blocks chat messages that are entirely "!spam".
class HelloNative final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host.RegisterPermission("hellonative.use");
        host.Subscribe(br::Hook::PlayerConnected);
        host.Subscribe(br::Hook::PlayerChat);

        const bool registered = host.RegisterCommand(
            "hellonative", true,
            [&host](const br::CommandCall& call) {
                const auto stored = host.Get("uses");
                long uses = stored ? std::stol(*stored) : 0;
                ++uses;
                host.Set("uses", std::to_string(uses));
                std::string reply = "Hello from native code. Used " + std::to_string(uses) + " times.";
                if (!call.Args().empty()) {
                    reply += " First argument: ";
                    reply.append(call.Args().front());
                }
                call.Reply(reply);
            },
            "hellonative.use");
        if (!registered) {
            host.Log(br::LogLevel::Error, "Could not register /hellonative");
            return false;
        }
        host.Log(br::LogLevel::Info, "HelloNative initialized");
        return true;
    }

    void OnShutdown(br::Host& host) override { host.Log(br::LogLevel::Info, "HelloNative shutting down"); }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        switch (args.Id()) {
            case br::Hook::PlayerConnected: {
                std::string text = "Welcome, ";
                text.append(args.PlayerName());
                host.SendChat(args.SteamId(), text);
                return br::HookResult::Continue;
            }
            case br::Hook::PlayerChat:
                return args.Text() == "!spam" ? br::HookResult::Cancel : br::HookResult::Continue;
            default:
                return br::HookResult::Continue;
        }
    }
};

BR_PLUGIN(HelloNative, "HelloNative", "1.0.0", "Szeiner Software Company", "Sample native plugin")
