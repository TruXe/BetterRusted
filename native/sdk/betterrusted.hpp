// Header-only C++17 convenience layer over betterrusted_api.h.
// Exceptions never cross the C boundary: every export and callback generated here catches them and logs.
#ifndef BETTERRUSTED_HPP
#define BETTERRUSTED_HPP

#include "betterrusted_api.h"

#include <cstddef>
#include <cstdint>
#include <exception>
#include <functional>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace betterrusted {

enum class LogLevel : int32_t { Debug = BR_LOG_DEBUG, Info = BR_LOG_INFO, Warning = BR_LOG_WARNING, Error = BR_LOG_ERROR };

enum class Hook : int32_t {
    ServerInit = BR_HOOK_SERVER_INIT,
    ServerReady = BR_HOOK_SERVER_READY,
    ServerShutdown = BR_HOOK_SERVER_SHUTDOWN,
    PlayerConnecting = BR_HOOK_PLAYER_CONNECTING,
    PlayerConnected = BR_HOOK_PLAYER_CONNECTED,
    PlayerDisconnected = BR_HOOK_PLAYER_DISCONNECTED,
    PlayerChat = BR_HOOK_PLAYER_CHAT,
    ConsoleCommand = BR_HOOK_CONSOLE_COMMAND,
    EntitySpawned = BR_HOOK_ENTITY_SPAWNED,
    EntityKilled = BR_HOOK_ENTITY_KILLED,
    PlayerDeath = BR_HOOK_PLAYER_DEATH,
    PlayerChatFormat = BR_HOOK_PLAYER_CHAT_FORMAT,
    Gather = BR_HOOK_GATHER,
    LootSpawned = BR_HOOK_LOOT_SPAWNED,
    PlayerRespawned = BR_HOOK_PLAYER_RESPAWNED,
    WorldPrefab = BR_HOOK_WORLD_PREFAB,
    WorldGenMonument = BR_HOOK_WORLDGEN_MONUMENT,
    EntityDamage = BR_HOOK_ENTITY_DAMAGE
};

enum class GatherKind : int32_t { Dispenser = BR_GATHER_DISPENSER, Bonus = BR_GATHER_BONUS, Pickup = BR_GATHER_PICKUP };

enum class ItemContainer : int32_t { Main = BR_CONTAINER_MAIN, Belt = BR_CONTAINER_BELT, Wear = BR_CONTAINER_WEAR };

// Result of Host::GiveItem.
enum class GiveResult { Given, Dropped, Failed };

enum class HookResult : int32_t { Continue = BR_HOOK_CONTINUE, Cancel = BR_HOOK_CANCEL };

inline std::string_view View(const br_string& s) noexcept {
    return s.data == nullptr ? std::string_view() : std::string_view(s.data, s.len);
}

// Read-only view of one hook call. Valid only inside Plugin::OnHook.
class HookArgs {
public:
    explicit HookArgs(const br_hook_args& raw) noexcept : raw_(raw) {}

    Hook Id() const noexcept { return static_cast<Hook>(raw_.hook); }
    uint64_t SteamId() const noexcept { return raw_.steam_id; }
    std::string_view PlayerName() const noexcept { return View(raw_.player_name); }
    std::string_view Text() const noexcept { return View(raw_.text); }
    br_chat_channel Channel() const noexcept { return static_cast<br_chat_channel>(raw_.channel); }
    uint64_t OtherSteamId() const noexcept { return raw_.other_steam_id; }
    uint64_t EntityNetId() const noexcept { return raw_.entity_net_id; }
    std::string_view EntityPrefab() const noexcept { return View(raw_.entity_prefab); }
    float X() const noexcept { return raw_.x; }
    float Y() const noexcept { return raw_.y; }
    float Z() const noexcept { return raw_.z; }
    // 1.1 fields; 0 when the host is older.
    int64_t Amount() const noexcept { return Has11() ? raw_.amount : 0; }
    GatherKind Kind() const noexcept { return Has11() ? static_cast<GatherKind>(raw_.kind) : GatherKind::Dispenser; }

    // BR_HOOK_ENTITY_DAMAGE fields; 0 when the host is older.
    uint64_t OwnerId() const noexcept { return HasDamage() ? raw_.owner_id : 0; }
    float AttackerX() const noexcept { return HasDamage() ? raw_.attacker_x : 0.0f; }
    float AttackerY() const noexcept { return HasDamage() ? raw_.attacker_y : 0.0f; }
    float AttackerZ() const noexcept { return HasDamage() ? raw_.attacker_z : 0.0f; }

private:
    bool HasDamage() const noexcept { return raw_.struct_size >= offsetof(br_hook_args, reserved3) + sizeof(uint32_t); }

    bool Has11() const noexcept { return raw_.struct_size >= offsetof(br_hook_args, reserved2) + sizeof(uint32_t); }

    const br_hook_args& raw_;
};

class Host;

// One command invocation. Valid only inside the handler.
class CommandCall {
public:
    CommandCall(Host& host, uint64_t invocation, uint64_t caller, std::vector<std::string_view> args) noexcept
        : host_(host), invocation_(invocation), caller_(caller), args_(std::move(args)) {}

    uint64_t CallerSteamId() const noexcept { return caller_; }
    bool IsServer() const noexcept { return caller_ == 0; }
    const std::vector<std::string_view>& Args() const noexcept { return args_; }
    void Reply(std::string_view text) const;

private:
    Host& host_;
    uint64_t invocation_;
    uint64_t caller_;
    std::vector<std::string_view> args_;
};

using CommandHandler = std::function<void(const CommandCall&)>;

// Wraps the host function table. Every method returns false / std::nullopt on failure instead of throwing.
class Host {
public:
    void Attach(const br_host_api* api, br_plugin_handle self) noexcept {
        api_ = api;
        self_ = self;
    }

    void Detach() noexcept {
        api_ = nullptr;
        self_ = 0;
        commands_.clear();
        timers_.clear();
    }

    bool Attached() const noexcept { return api_ != nullptr; }

    void Log(LogLevel level, std::string_view message) const noexcept {
        if (api_ != nullptr) {
            api_->log(self_, static_cast<int32_t>(level), message.data(), message.size());
        }
    }

    bool Subscribe(Hook hook, int32_t priority = 0) const noexcept {
        return api_ != nullptr && api_->subscribe_hook(self_, static_cast<int32_t>(hook), priority) == BR_OK;
    }

    bool RegisterPermission(std::string_view permission) const noexcept {
        return api_ != nullptr && api_->register_permission(self_, permission.data(), permission.size()) == BR_OK;
    }

    bool HasPermission(uint64_t steamId, std::string_view permission) const noexcept {
        return api_ != nullptr && api_->has_permission(self_, steamId, permission.data(), permission.size()) == 1;
    }

    // steamId 0 broadcasts to everyone.
    bool SendChat(uint64_t steamId, std::string_view text) const noexcept {
        return api_ != nullptr && api_->send_chat(self_, steamId, text.data(), text.size()) == BR_OK;
    }

    std::optional<std::string> RunConsole(std::string_view command) const {
        if (api_ == nullptr) {
            return std::nullopt;
        }
        br_buffer out{nullptr, 0};
        if (api_->run_console(self_, command.data(), command.size(), &out) != BR_OK) {
            return std::nullopt;
        }
        return TakeBuffer(out);
    }

    std::optional<std::string> Get(std::string_view key) const {
        if (api_ == nullptr) {
            return std::nullopt;
        }
        br_buffer out{nullptr, 0};
        if (api_->kv_get(self_, key.data(), key.size(), &out) != BR_OK) {
            return std::nullopt;
        }
        return TakeBuffer(out);
    }

    bool Set(std::string_view key, std::string_view value) const noexcept {
        return api_ != nullptr && api_->kv_set(self_, key.data(), key.size(), value.data(), value.size()) == BR_OK;
    }

    bool Delete(std::string_view key) const noexcept {
        return api_ != nullptr && api_->kv_delete(self_, key.data(), key.size()) == BR_OK;
    }

    // isChat: true registers /name in chat, false a console command.
    bool RegisterCommand(std::string_view name, bool isChat, CommandHandler handler, std::string_view permission = {}) {
        if (api_ == nullptr) {
            return false;
        }
        auto entry = std::make_unique<CommandEntry>(CommandEntry{this, std::move(handler)});
        const int32_t rc = api_->register_command(self_, isChat ? 1 : 0, name.data(), name.size(), permission.data(),
                                                  permission.size(), &Host::Trampoline, entry.get());
        if (rc != BR_OK) {
            return false;
        }
        commands_.push_back(std::move(entry));
        return true;
    }

    void ReplyTo(uint64_t invocation, std::string_view text) const noexcept {
        if (api_ != nullptr) {
            api_->command_reply(self_, invocation, text.data(), text.size());
        }
    }

    // ---- ABI 1.1. JSON results are returned as text; parse them with any JSON library. ----

    // Hook outputs: only inside OnHook, for the hooks documented in betterrusted_api.h.
    bool SetHookText(std::string_view text) const noexcept { return SetHookString(BR_FIELD_TEXT, text); }
    bool SetHookName(std::string_view name) const noexcept { return SetHookString(BR_FIELD_PLAYER_NAME, name); }
    bool SetHookNameColor(std::string_view color) const noexcept { return SetHookString(BR_FIELD_NAME_COLOR, color); }

    bool SetHookAmount(int64_t amount) const noexcept {
        return Has(offsetof(br_host_api, hook_set_amount)) && api_->hook_set_amount(self_, amount) == BR_OK;
    }

    // Merged plugin config (betterrusted/config/plugins/<Name>.json) with defaults filled in.
    std::optional<std::string> LoadConfig(std::string_view defaultsJson) const {
        return Out(offsetof(br_host_api, config_load), [&](br_buffer* out) { return api_->config_load(self_, defaultsJson.data(), defaultsJson.size(), out); });
    }

    // JSON array of the player's groups, highest rank first.
    std::optional<std::string> PlayerGroups(uint64_t steamId) const {
        return Out(offsetof(br_host_api, player_groups), [&](br_buffer* out) { return api_->player_groups(self_, steamId, out); });
    }

    GiveResult GiveItem(uint64_t steamId, std::string_view shortname, int32_t amount, uint64_t skin = 0,
                        ItemContainer container = ItemContainer::Main) const noexcept {
        if (!Has(offsetof(br_host_api, give_item))) {
            return GiveResult::Failed;
        }
        const int32_t rc = api_->give_item(self_, steamId, shortname.data(), shortname.size(), amount, skin,
                                           static_cast<int32_t>(container));
        return rc == BR_OK ? GiveResult::Given : rc == BR_ITEM_DROPPED ? GiveResult::Dropped : GiveResult::Failed;
    }

    bool CuiAdd(uint64_t steamId, std::string_view json) const noexcept {
        return Has(offsetof(br_host_api, cui_add)) && api_->cui_add(self_, steamId, json.data(), json.size()) == BR_OK;
    }

    bool CuiDestroy(uint64_t steamId, std::string_view name) const noexcept {
        return Has(offsetof(br_host_api, cui_destroy)) && api_->cui_destroy(self_, steamId, name.data(), name.size()) == BR_OK;
    }

    // JSON array of {"slot","item","amount","category","maxStack","skin"}.
    std::optional<std::string> ContainerItems(uint64_t netId) const {
        return Out(offsetof(br_host_api, container_items), [&](br_buffer* out) { return api_->container_items(self_, netId, out); });
    }

    bool ContainerSetAmount(uint64_t netId, int32_t slot, int32_t amount) const noexcept {
        return Has(offsetof(br_host_api, container_set_amount)) && api_->container_set_amount(self_, netId, slot, amount) == BR_OK;
    }

    bool ContainerAdd(uint64_t netId, std::string_view shortname, int32_t amount) const noexcept {
        return Has(offsetof(br_host_api, container_add)) && api_->container_add(self_, netId, shortname.data(), shortname.size(), amount) == BR_OK;
    }

    std::optional<uint64_t> SpawnEntity(std::string_view prefab, float x, float y, float z, float rotY = 0.0f) const noexcept {
        if (!Has(offsetof(br_host_api, spawn_entity))) {
            return std::nullopt;
        }
        uint64_t id = 0;
        if (api_->spawn_entity(self_, prefab.data(), prefab.size(), x, y, z, rotY, &id) != BR_OK) {
            return std::nullopt;
        }
        return id;
    }

    bool KillEntity(uint64_t netId) const noexcept { return Has(offsetof(br_host_api, kill_entity)) && api_->kill_entity(self_, netId) == BR_OK; }

    // JSON array of {"name","display","x","y","z","rotY"}.
    std::optional<std::string> Monuments() const {
        return Out(offsetof(br_host_api, monuments), [&](br_buffer* out) { return api_->monuments(self_, out); });
    }

    // JSON {"x","y","z","alive","authLevel"} of a connected player.
    std::optional<std::string> PlayerState(uint64_t steamId) const {
        return Out(offsetof(br_host_api, player_state), [&](br_buffer* out) { return api_->player_state(self_, steamId, out); });
    }

    std::optional<float> TerrainHeight(float x, float z) const noexcept {
        float y = 0.0f;
        if (!Has(offsetof(br_host_api, terrain_height)) || api_->terrain_height(self_, x, z, &y) != BR_OK) {
            return std::nullopt;
        }
        return y;
    }

    // JSON array of {"id","prefab","owner","x","y","z"}.
    std::optional<std::string> EntitiesInRadius(float x, float y, float z, float radius) const {
        return Out(offsetof(br_host_api, entities_in_radius), [&](br_buffer* out) { return api_->entities_in_radius(self_, x, y, z, radius, out); });
    }

    // JSON {"name","infinite","orders":[{"sell","sellAmount","currency","currencyAmount"}]}, 1-7 orders.
    bool VendingSetup(uint64_t netId, std::string_view json) const noexcept {
        return Has(offsetof(br_host_api, vending_setup)) && api_->vending_setup(self_, netId, json.data(), json.size()) == BR_OK;
    }

    // JSON array of {"sell","sellAmount","currency","currencyAmount","category","blueprint"}.
    std::optional<std::string> VendingOrders(uint64_t netId) const {
        return Out(offsetof(br_host_api, vending_orders), [&](br_buffer* out) { return api_->vending_orders(self_, netId, out); });
    }

    // BR_OK, BR_VENDING_FULL, or a negative error.
    int32_t VendingAddOrders(uint64_t netId, std::string_view json) const noexcept {
        return Has(offsetof(br_host_api, vending_add_orders)) ? api_->vending_add_orders(self_, netId, json.data(), json.size())
                                                              : BR_ERR_UNAVAILABLE;
    }

    // JSON array of {"item","name","category","stack","originalStack"}.
    std::optional<std::string> Items() const {
        return Out(offsetof(br_host_api, items), [&](br_buffer* out) { return api_->items(self_, out); });
    }

    bool SetItemStack(std::string_view shortname, int32_t size) const noexcept {
        return Has(offsetof(br_host_api, item_set_stack)) && api_->item_set_stack(self_, shortname.data(), shortname.size(), size) == BR_OK;
    }

    // kinds: BR_SHARE_* flags, 0 turns sharing off.
    bool TeamShareConfigure(uint32_t kinds, bool defaultEnabled) const noexcept {
        return Has(offsetof(br_host_api, team_share_configure)) && api_->team_share_configure(self_, kinds, defaultEnabled ? 1 : 0) == BR_OK;
    }

    bool TeamShareSetPlayer(uint64_t steamId, bool enabled) const noexcept {
        return Has(offsetof(br_host_api, team_share_set_player)) && api_->team_share_set_player(self_, steamId, enabled ? 1 : 0) == BR_OK;
    }

    // Runs fn on the main thread after seconds, repeatedly when repeat is true. Returns the timer id (0 on failure).
    uint64_t StartTimer(double seconds, bool repeat, std::function<void()> fn) {
        if (!Has(offsetof(br_host_api, timer_start))) {
            return 0;
        }
        auto entry = std::make_unique<TimerEntry>(TimerEntry{this, std::move(fn)});
        uint64_t id = 0;
        if (api_->timer_start(self_, seconds, repeat ? 1 : 0, &Host::TimerTrampoline, entry.get(), &id) != BR_OK) {
            return 0;
        }
        timers_.push_back(std::move(entry));
        return id;
    }

    bool StopTimer(uint64_t id) const noexcept {
        return Has(offsetof(br_host_api, timer_stop)) && api_->timer_stop(self_, id) == BR_OK;
    }

    // JSON array of {"id","name"}.
    std::optional<std::string> OnlinePlayers() const {
        return Out(offsetof(br_host_api, online_players), [&](br_buffer* out) { return api_->online_players(self_, out); });
    }

    // A filled circle on the map; rgb = 0xRRGGBB, alpha 0-1. Returns the marker's net id.
    std::optional<uint64_t> AddMapMarker(float x, float z, float radius, uint32_t rgb, float alpha) const noexcept {
        if (!Has(offsetof(br_host_api, map_marker_add))) {
            return std::nullopt;
        }
        uint64_t id = 0;
        if (api_->map_marker_add(self_, x, z, radius, rgb, alpha, &id) != BR_OK) {
            return std::nullopt;
        }
        return id;
    }

    bool UpdateMapMarker(uint64_t id, float radius, uint32_t rgb, float alpha) const noexcept {
        return Has(offsetof(br_host_api, map_marker_update)) && api_->map_marker_update(self_, id, radius, rgb, alpha) == BR_OK;
    }

private:
    struct TimerEntry {
        Host* host;
        std::function<void()> fn;
    };

    static void BR_CALL TimerTrampoline(void* userData, br_plugin_handle, uint64_t) noexcept {
        auto* entry = static_cast<TimerEntry*>(userData);
        if (entry == nullptr) {
            return;
        }
        try {
            entry->fn();
        } catch (const std::exception& ex) {
            entry->host->Log(LogLevel::Error, std::string("Timer threw: ") + ex.what());
        } catch (...) {
            entry->host->Log(LogLevel::Error, "Timer threw a non-standard exception");
        }
    }

    // True when the host table has the member at this offset (ABI 1.1 members are absent on 1.0 hosts).
    bool Has(size_t offset) const noexcept { return api_ != nullptr && api_->struct_size >= offset + sizeof(void*); }

    bool SetHookString(int32_t field, std::string_view text) const noexcept {
        return Has(offsetof(br_host_api, hook_set_string)) && api_->hook_set_string(self_, field, text.data(), text.size()) == BR_OK;
    }

    template <typename Fn>
    std::optional<std::string> Out(size_t member, Fn&& call) const {
        if (!Has(member)) {
            return std::nullopt;
        }
        br_buffer out{nullptr, 0};
        if (call(&out) != BR_OK) {
            return std::nullopt;
        }
        return TakeBuffer(out);
    }

    struct CommandEntry {
        Host* host;
        CommandHandler handler;
    };

    std::string TakeBuffer(br_buffer& buffer) const {
        std::string result;
        if (buffer.data != nullptr) {
            try {
                result.assign(buffer.data, buffer.len);
            } catch (...) {
                api_->free_buffer(&buffer);
                throw;
            }
        }
        api_->free_buffer(&buffer);
        return result;
    }

    static void BR_CALL Trampoline(void* userData, br_plugin_handle, uint64_t invocation, uint64_t caller,
                                   const br_string* args, uint32_t argCount) noexcept {
        auto* entry = static_cast<CommandEntry*>(userData);
        if (entry == nullptr) {
            return;
        }
        try {
            std::vector<std::string_view> views;
            views.reserve(argCount);
            for (uint32_t i = 0; i < argCount; ++i) {
                views.push_back(View(args[i]));
            }
            CommandCall call(*entry->host, invocation, caller, std::move(views));
            entry->handler(call);
        } catch (const std::exception& ex) {
            entry->host->Log(LogLevel::Error, std::string("Command handler threw: ") + ex.what());
        } catch (...) {
            entry->host->Log(LogLevel::Error, "Command handler threw a non-standard exception");
        }
    }

    const br_host_api* api_ = nullptr;
    br_plugin_handle self_ = 0;
    std::vector<std::unique_ptr<CommandEntry>> commands_;
    std::vector<std::unique_ptr<TimerEntry>> timers_;
};

inline void CommandCall::Reply(std::string_view text) const { host_.ReplyTo(invocation_, text); }

// Base class for plugins defined with BR_PLUGIN.
class Plugin {
public:
    virtual ~Plugin() = default;

    // Subscribe hooks and register commands here. Return false to abort loading.
    virtual bool OnInit(Host& host) = 0;

    virtual void OnShutdown(Host&) {}

    virtual HookResult OnHook(Host&, const HookArgs&) { return HookResult::Continue; }
};

namespace detail {
struct Runtime {
    Host host;
    std::unique_ptr<Plugin> plugin;
};

inline Runtime& State() {
    static Runtime runtime;
    return runtime;
}
}  // namespace detail

}  // namespace betterrusted

// Defines the four required exports for a Plugin subclass. Use once per shared library.
#define BR_PLUGIN(PluginType, Name, Version, Author, Description)                                                   \
    extern "C" BR_EXPORT const br_plugin_meta* BR_CALL br_plugin_info(void) {                                       \
        static const br_plugin_meta meta = {sizeof(br_plugin_meta), BR_API_VERSION, Name, Version, Author,          \
                                            Description};                                                           \
        return &meta;                                                                                               \
    }                                                                                                               \
    extern "C" BR_EXPORT int32_t BR_CALL br_plugin_init(const br_host_api* host, br_plugin_handle self) {           \
        if (host == nullptr || host->api_version != BR_API_VERSION || host->struct_size < BR_HOST_API_SIZE_1_0) {    \
            return BR_ERR_INVALID_ARGUMENT;                                                                         \
        }                                                                                                           \
        auto& state = ::betterrusted::detail::State();                                                              \
        state.host.Attach(host, self);                                                                              \
        try {                                                                                                       \
            state.plugin = std::make_unique<PluginType>();                                                          \
            if (!state.plugin->OnInit(state.host)) {                                                                \
                state.plugin.reset();                                                                               \
                state.host.Detach();                                                                                \
                return BR_ERR_INTERNAL;                                                                             \
            }                                                                                                       \
            return BR_OK;                                                                                           \
        } catch (const std::exception& ex) {                                                                        \
            state.host.Log(::betterrusted::LogLevel::Error, std::string("OnInit threw: ") + ex.what());             \
        } catch (...) {                                                                                             \
            state.host.Log(::betterrusted::LogLevel::Error, "OnInit threw a non-standard exception");               \
        }                                                                                                           \
        state.plugin.reset();                                                                                       \
        state.host.Detach();                                                                                        \
        return BR_ERR_INTERNAL;                                                                                     \
    }                                                                                                               \
    extern "C" BR_EXPORT void BR_CALL br_plugin_shutdown(void) {                                                    \
        auto& state = ::betterrusted::detail::State();                                                              \
        try {                                                                                                       \
            if (state.plugin) {                                                                                     \
                state.plugin->OnShutdown(state.host);                                                               \
            }                                                                                                       \
        } catch (...) {                                                                                             \
            state.host.Log(::betterrusted::LogLevel::Error, "OnShutdown threw");                                    \
        }                                                                                                           \
        state.plugin.reset();                                                                                       \
        state.host.Detach();                                                                                        \
    }                                                                                                               \
    extern "C" BR_EXPORT int32_t BR_CALL br_plugin_on_hook(const br_hook_args* args) {                              \
        auto& state = ::betterrusted::detail::State();                                                              \
        if (args == nullptr || !state.plugin || args->struct_size < offsetof(br_hook_args, amount)) {                         \
            return BR_HOOK_CONTINUE;                                                                                \
        }                                                                                                           \
        try {                                                                                                       \
            return static_cast<int32_t>(state.plugin->OnHook(state.host, ::betterrusted::HookArgs(*args)));         \
        } catch (const std::exception& ex) {                                                                        \
            state.host.Log(::betterrusted::LogLevel::Error, std::string("OnHook threw: ") + ex.what());             \
        } catch (...) {                                                                                             \
            state.host.Log(::betterrusted::LogLevel::Error, "OnHook threw a non-standard exception");               \
        }                                                                                                           \
        return BR_HOOK_CONTINUE;                                                                                    \
    }

#endif
