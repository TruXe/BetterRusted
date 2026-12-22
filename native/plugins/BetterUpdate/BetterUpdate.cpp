// BetterUpdate: in-game countdown before a server update or restart. The updater (installer/updater.ps1) starts it over
// RCON; admins can start it by hand too.
//
// Console (RCON, server console, or players with betterupdate.admin):
//   betterupdate.notify <seconds> [reason]   start a countdown: banner for everyone plus chat messages
//   betterupdate.cancel                      stop it
//   betterupdate.status                      seconds left, or "idle"
// Config (betterrusted/config/plugins/BetterUpdate.json): ChatAtSeconds (when chat messages go out) and Messages, where
// {time} is replaced with the time left (9:59) and {reason} with the reason.
#include "br_util.hpp"

#include <set>

namespace br = betterrusted;
using brutil::json;
namespace cui = brutil::cui;

namespace {
const char* kBanner = "betterupdate.banner";

std::string Clock(int64_t seconds) {
    if (seconds < 0) {
        seconds = 0;
    }
    char buf[48];  // fits any int64 minute count; GCC checks this at -Wformat-truncation
    std::snprintf(buf, sizeof(buf), "%lld:%02lld", static_cast<long long>(seconds / 60), static_cast<long long>(seconds % 60));
    return buf;
}

std::string Replace(std::string text, const std::string& key, const std::string& value) {
    for (size_t pos = text.find(key); pos != std::string::npos; pos = text.find(key, pos + value.size())) {
        text.replace(pos, key.size(), value);
    }
    return text;
}
}  // namespace

class BetterUpdate final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host_ = &host;
        const json defaults = {
            {"ChatAtSeconds", json::array({600, 300, 180, 120, 60, 30, 10, 5, 4, 3, 2, 1})},
            {"Messages",
             {{"Banner", "SERVER UPDATE za {time}"},
              {"Chat", "<color=#ffb347>Server Update</color> za <color=#ffb347>{time}</color> - server se poté restartuje (cca 5-10 minut). {reason}"},
              {"Now", "Server se nyní aktualizuje a restartuje. Uvidíme se za pár minut!"},
              {"Cancelled", "Update serveru byl zrušen."}}},
        };
        cfg_ = brutil::LoadConfig(host, defaults);
        for (const auto& s : cfg_.value("ChatAtSeconds", json::array())) {
            if (s.is_number_integer()) {
                chatAt_.insert(s.get<int64_t>());
            }
        }
        host.RegisterPermission("betterupdate.admin");
        host.RegisterCommand("betterupdate.notify", false, [this](const br::CommandCall& call) {
            if (call.Args().empty()) {
                call.Reply("Usage: betterupdate.notify <seconds> [reason]");
                return;
            }
            const int64_t seconds = std::atoll(std::string(call.Args()[0]).c_str());
            if (seconds < 1 || seconds > 86400) {
                call.Reply("seconds must be 1-86400");
                return;
            }
            reason_.clear();
            for (size_t i = 1; i < call.Args().size(); ++i) {
                reason_ += (i > 1 ? " " : "") + std::string(call.Args()[i]);
            }
            end_ = brutil::NowSeconds() + seconds;
            lastChat_ = -1;
            Tick();
            call.Reply("Update countdown started: " + Clock(seconds));
        }, "betterupdate.admin");
        host.RegisterCommand("betterupdate.cancel", false, [this](const br::CommandCall& call) {
            if (end_ == 0) {
                call.Reply("No countdown running");
                return;
            }
            end_ = 0;
            Clear();
            host_->SendChat(0, Msg("Cancelled"));
            call.Reply("Countdown cancelled");
        }, "betterupdate.admin");
        host.RegisterCommand("betterupdate.status", false, [this](const br::CommandCall& call) {
            call.Reply(end_ == 0 ? "idle" : std::to_string(std::max<int64_t>(0, end_ - brutil::NowSeconds())));
        });
        host.StartTimer(1.0, true, [this] { Tick(); });
        return true;
    }

    void OnShutdown(br::Host&) override {
        Clear();
        host_ = nullptr;
    }

private:
    std::string Msg(const char* key) const {
        const auto text = brutil::Get<std::string>(cfg_.value("Messages", json::object()), key, key);
        const int64_t left = end_ == 0 ? 0 : std::max<int64_t>(0, end_ - brutil::NowSeconds());
        return Replace(Replace(text, "{time}", Clock(left)), "{reason}", reason_);
    }

    void Tick() {
        if (end_ == 0 || host_ == nullptr) {
            return;
        }
        const int64_t left = end_ - brutil::NowSeconds();
        if (left <= 0) {
            if (lastChat_ != 0) {
                lastChat_ = 0;
                host_->SendChat(0, Msg("Now"));
            }
            ShowBanner(Msg("Now"));
            return;
        }
        if (chatAt_.count(left) && lastChat_ != left) {
            lastChat_ = left;
            host_->SendChat(0, Msg("Chat"));
        }
        ShowBanner(Msg("Banner"));
    }

    void ShowBanner(const std::string& text) {
        json ui = json::array();
        ui.push_back(cui::Panel(kBanner, "Hud", "0.75 0.22 0.17 0.85", "0.36 0.915", "0.64 0.965"));
        ui.push_back(cui::Label(std::string(kBanner) + ".t", kBanner, text, 16, "0 0", "1 1", "MiddleCenter", "1 1 1 1", "robotocondensed-bold.ttf"));
        const auto payload = ui.dump();
        for (const auto& p : brutil::ParseOr(host_->OnlinePlayers(), json::array())) {
            const uint64_t id = brutil::Get<uint64_t>(p, "id", 0);
            host_->CuiDestroy(id, kBanner);
            host_->CuiAdd(id, payload);
        }
    }

    void Clear() {
        if (host_ == nullptr) {
            return;
        }
        for (const auto& p : brutil::ParseOr(host_->OnlinePlayers(), json::array())) {
            host_->CuiDestroy(brutil::Get<uint64_t>(p, "id", 0), kBanner);
        }
    }

    br::Host* host_ = nullptr;
    json cfg_;
    std::set<int64_t> chatAt_;
    int64_t end_ = 0;
    int64_t lastChat_ = -1;
    std::string reason_;
};

BR_PLUGIN(BetterUpdate, "BetterUpdate", "1.0.0", "BetterRusted", "In-game countdown before server updates")
