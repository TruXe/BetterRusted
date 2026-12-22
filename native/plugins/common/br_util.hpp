// Helpers shared by the BetterRusted C++ plugins: JSON access, config loading, CUI building and small utilities.
#ifndef BR_PLUGIN_UTIL_HPP
#define BR_PLUGIN_UTIL_HPP

#include "betterrusted.hpp"
#include "nlohmann/json.hpp"

#include <algorithm>
#include <cctype>
#include <cstdio>
#include <cstdlib>
#include <chrono>
#include <cstdint>
#include <string>
#include <string_view>

namespace brutil {

using json = nlohmann::json;
namespace br = betterrusted;

// Loads the plugin's config merged with defaults; falls back to the defaults when the file is broken or the host is old.
inline json LoadConfig(br::Host& host, const json& defaults) {
    const auto text = host.LoadConfig(defaults.dump());
    if (!text) {
        host.Log(br::LogLevel::Warning, "Config could not be loaded; using defaults. Fix the file in the admin panel and reload.");
        return defaults;
    }
    auto parsed = json::parse(*text, nullptr, false);
    if (parsed.is_discarded() || !parsed.is_object()) {
        return defaults;
    }
    return parsed;
}

inline json ParseOr(const std::optional<std::string>& text, json fallback) {
    if (!text) {
        return fallback;
    }
    auto parsed = json::parse(*text, nullptr, false);
    return parsed.is_discarded() ? fallback : parsed;
}

template <typename T>
T Get(const json& obj, const char* key, T fallback) {
    if (!obj.is_object()) {
        return fallback;
    }
    const auto it = obj.find(key);
    if (it == obj.end() || it->is_null()) {
        return fallback;
    }
    try {
        return it->get<T>();
    } catch (const json::exception&) {
        return fallback;
    }
}

inline int64_t NowSeconds() {
    return std::chrono::duration_cast<std::chrono::seconds>(std::chrono::system_clock::now().time_since_epoch()).count();
}

inline std::string Lower(std::string_view s) {
    std::string r(s);
    std::transform(r.begin(), r.end(), r.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return r;
}

// "1h 5m", "42s".
inline std::string FormatDuration(int64_t seconds) {
    if (seconds <= 0) {
        return "0s";
    }
    const int64_t d = seconds / 86400, h = (seconds % 86400) / 3600, m = (seconds % 3600) / 60, s = seconds % 60;
    std::string r;
    if (d) r += std::to_string(d) + "d ";
    if (h) r += std::to_string(h) + "h ";
    if (m) r += std::to_string(m) + "m ";
    if (!d && !h && s) r += std::to_string(s) + "s ";
    if (!r.empty()) r.pop_back();
    return r;
}

// True for #RGB or #RRGGBB.
inline bool IsColor(std::string_view c) {
    if (c.size() != 4 && c.size() != 7) return false;
    if (c[0] != '#') return false;
    return std::all_of(c.begin() + 1, c.end(), [](char ch) { return std::isxdigit(static_cast<unsigned char>(ch)) != 0; });
}

// Neutralises Unity rich text in user-provided text (same approach as the game: break the tag with a zero-width space).
inline std::string EscapeRichText(std::string_view s) {
    std::string r;
    r.reserve(s.size());
    for (char c : s) {
        r += c;
        if (c == '<') r += "\xE2\x80\x8B";
    }
    return r;
}

// ---- CUI (the JSON the Rust client accepts for AddUI) ----
namespace cui {

inline json Rect(const std::string& anchorMin, const std::string& anchorMax, const std::string& offsetMin = "0 0",
                 const std::string& offsetMax = "0 0") {
    return {{"type", "RectTransform"}, {"anchormin", anchorMin}, {"anchormax", anchorMax}, {"offsetmin", offsetMin}, {"offsetmax", offsetMax}};
}

inline json Panel(const std::string& name, const std::string& parent, const std::string& color, const std::string& aMin,
                  const std::string& aMax, bool cursor = false) {
    json comps = json::array({{{"type", "UnityEngine.UI.Image"}, {"color", color}}, Rect(aMin, aMax)});
    if (cursor) {
        comps.push_back({{"type", "NeedsCursor"}});
        comps.push_back({{"type", "NeedsKeyboard"}});
    }
    return {{"name", name}, {"parent", parent}, {"components", comps}};
}

inline json Label(const std::string& name, const std::string& parent, const std::string& text, int fontSize, const std::string& aMin,
                  const std::string& aMax, const std::string& align = "MiddleLeft", const std::string& color = "1 1 1 1",
                  const std::string& font = "robotocondensed-regular.ttf") {
    return {{"name", name},
            {"parent", parent},
            {"components",
             json::array({{{"type", "UnityEngine.UI.Text"}, {"text", text}, {"fontSize", fontSize}, {"align", align}, {"color", color}, {"font", font}},
                          Rect(aMin, aMax)})}};
}

// A button that runs a console command when clicked; adds its label as a child.
inline void Button(json& out, const std::string& name, const std::string& parent, const std::string& command, const std::string& text,
                   const std::string& color, const std::string& aMin, const std::string& aMax, int fontSize = 14) {
    out.push_back({{"name", name},
                   {"parent", parent},
                   {"components", json::array({{{"type", "UnityEngine.UI.Button"}, {"command", command}, {"color", color}}, Rect(aMin, aMax)})}});
    out.push_back(Label(name + ".text", name, text, fontSize, "0 0", "1 1", "MiddleCenter", "1 1 1 1", "robotocondensed-bold.ttf"));
}

}  // namespace cui
}  // namespace brutil

#endif
