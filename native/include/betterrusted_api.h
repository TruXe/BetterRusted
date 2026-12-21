/*
 * BetterRusted native plugin ABI.
 *
 * Rules:
 *  - Only C types cross this boundary. No C++ types, no exceptions, no longjmp across it.
 *  - Strings are UTF-8 with an explicit byte length. They are not required to be NUL-terminated,
 *    except the static metadata strings in br_plugin_meta.
 *  - Memory ownership:
 *      * Data the host passes to the plugin (br_hook_args, br_string, command arguments) is valid only for the
 *        duration of the call. Copy anything you need to keep.
 *      * br_buffer values filled by the host (run_console, kv_get) are host-allocated. Release each one exactly
 *        once with host->free_buffer. Never free them with free()/delete.
 *      * Strings the plugin passes to the host are read during the call only; the plugin keeps ownership.
 *      * br_plugin_meta and the strings it points to are owned by the plugin and must stay valid until
 *        br_plugin_shutdown returns.
 *  - Threading: every export is called on the game's main thread. Host functions other than log must be called
 *    on the main thread (from inside an export or callback); called from another thread they return
 *    BR_ERR_WRONG_THREAD. log is safe from any thread.
 *  - A crash inside a native plugin terminates the game server. The host cannot isolate it.
 *
 * Revisions (BR_API_VERSION stays 1; members are only appended, so check struct_size before using newer ones):
 *  - 1.0: br_hook_args 104 bytes, br_host_api 104 bytes.
 *  - 1.1: hooks 12-16; br_hook_args gains amount/kind (120 bytes); br_host_api gains hook outputs, config, groups,
 *         items, CUI, containers, entities, monuments, player state, terrain height, entity search, vending, item stacks, team sharing, timers and map markers (328 bytes); hook 18 and br_hook_args 144 bytes. BR_HOST_API_SIZE_1_1 tells them apart.
 */
#ifndef BETTERRUSTED_API_H
#define BETTERRUSTED_API_H

#include <stddef.h>
#include <stdint.h>

#define BR_API_VERSION 1u

#if defined(_WIN32)
#define BR_CALL __cdecl
#define BR_EXPORT __declspec(dllexport)
#else
#define BR_CALL
#define BR_EXPORT __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Host-assigned identifier of a loaded plugin, passed back on every host call. */
typedef uint64_t br_plugin_handle;

/* Status codes returned by host functions. Non-negative values are success. */
typedef enum br_status {
    BR_OK = 0,
    BR_ERR_INVALID_ARGUMENT = -1,
    BR_ERR_NOT_FOUND = -2,
    BR_ERR_UNAVAILABLE = -3,
    BR_ERR_CONFLICT = -4,
    BR_ERR_INTERNAL = -5,
    BR_ERR_WRONG_THREAD = -6,
    BR_ERR_UNKNOWN_HANDLE = -7
} br_status;

typedef enum br_log_level {
    BR_LOG_DEBUG = 0,
    BR_LOG_INFO = 1,
    BR_LOG_WARNING = 2,
    BR_LOG_ERROR = 3
} br_log_level;

/* Hook identifiers. Field usage of br_hook_args is listed per hook. */
typedef enum br_hook_id {
    BR_HOOK_SERVER_INIT = 1,         /* no fields */
    BR_HOOK_SERVER_READY = 2,        /* no fields */
    BR_HOOK_SERVER_SHUTDOWN = 3,     /* no fields */
    BR_HOOK_PLAYER_CONNECTING = 4,   /* steam_id, player_name, text = IP address. Cancellable: rejects connection. */
    BR_HOOK_PLAYER_CONNECTED = 5,    /* steam_id, player_name, text = IP address */
    BR_HOOK_PLAYER_DISCONNECTED = 6, /* steam_id, player_name, text = reason */
    BR_HOOK_PLAYER_CHAT = 7,         /* steam_id, player_name, text = message, channel. Cancellable: suppresses message. */
    BR_HOOK_CONSOLE_COMMAND = 8,     /* steam_id = caller or 0 for server, text = full command line. Cancellable: blocks it. */
    BR_HOOK_ENTITY_SPAWNED = 9,      /* entity_net_id, entity_prefab, x, y, z */
    BR_HOOK_ENTITY_KILLED = 10,      /* entity_net_id, entity_prefab, x, y, z */
    BR_HOOK_PLAYER_DEATH = 11,       /* steam_id = victim, other_steam_id = attacker or 0, text = weapon. Cancellable: prevents death. */
    /* 1.1 */
    BR_HOOK_PLAYER_CHAT_FORMAT = 12, /* steam_id, player_name = escaped display name, text = escaped message, channel.
                                        Outputs: hook_set_string(BR_FIELD_PLAYER_NAME | BR_FIELD_NAME_COLOR | BR_FIELD_TEXT); rich text allowed. */
    BR_HOOK_GATHER = 13,             /* steam_id, player_name, text = item shortname, entity_net_id/entity_prefab = source, amount,
                                        kind = br_gather_kind. Output: hook_set_amount (0 gives nothing). Hot path. */
    BR_HOOK_LOOT_SPAWNED = 14,       /* entity_net_id, entity_prefab, x, y, z: a loot container was filled. Use container_* on it. */
    BR_HOOK_PLAYER_RESPAWNED = 15,   /* steam_id, player_name: after the game gave its default items. */
    BR_HOOK_WORLD_PREFAB = 16,       /* entity_prefab = prefab path, text = category, x, y, z, during world load.
                                        Cancellable: the prefab is not spawned (removes monuments). Plugins load before the world. */
    BR_HOOK_WORLDGEN_MONUMENT = 17,  /* entity_prefab = monument prefab path, text = "Monument": procedural map generation
                                        considers placing it (only when a new map is generated). Cancellable: excluded from
                                        the map, no space or roads reserved for it. */
    BR_HOOK_ENTITY_DAMAGE = 18       /* A player deals damage (directly or through an entity they own: turret, trap, fire).
                                        other_steam_id = attacker, attacker_x/y/z = attacker position, steam_id = victim player
                                        (0 when not a real player), owner_id = victim's owner, entity_net_id/entity_prefab/x/y/z
                                        = victim, text = damage type, amount = damage, kind = br_victim_kind flags.
                                        Cancellable: no damage. Not raised without a player behind the damage. Hot path. */
} br_hook_id;

typedef enum br_victim_kind {
    BR_VICTIM_OTHER = 0,             /* deployables, vehicles, ... */
    BR_VICTIM_PLAYER = 1,
    BR_VICTIM_NPC = 2,
    BR_VICTIM_BUILDING = 4,          /* building blocks */
    BR_VICTIM_ANIMAL = 8
} br_victim_kind;

/* String outputs a hook subscriber can set with hook_set_string. */
typedef enum br_hook_field {
    BR_FIELD_TEXT = 1,               /* PLAYER_CHAT: replaces the message. PLAYER_CHAT_FORMAT: message as shown. */
    BR_FIELD_PLAYER_NAME = 2,        /* PLAYER_CHAT_FORMAT: name as shown (rich text). */
    BR_FIELD_NAME_COLOR = 3          /* PLAYER_CHAT_FORMAT: #RRGGBB applied to the whole name. */
} br_hook_field;

typedef enum br_gather_kind {
    BR_GATHER_DISPENSER = 0,         /* hitting trees, ore, corpses */
    BR_GATHER_BONUS = 1,             /* finishing a tree or node */
    BR_GATHER_PICKUP = 2             /* picking up hemp, stones, mushrooms, wood piles */
} br_gather_kind;

typedef enum br_item_container {
    BR_CONTAINER_MAIN = 0,
    BR_CONTAINER_BELT = 1,
    BR_CONTAINER_WEAR = 2
} br_item_container;

/* Flags for team_share_configure. */
typedef enum br_team_share {
    BR_SHARE_TOOL_CUPBOARDS = 1,
    BR_SHARE_CODE_LOCKS = 2,
    BR_SHARE_KEY_LOCKS = 4,
    BR_SHARE_TURRETS = 8
} br_team_share;

/* Non-negative results of give_item and container_add besides BR_OK. */
#define BR_ITEM_DROPPED 1            /* give_item: inventory full, item dropped at the player's feet */
#define BR_CONTAINER_FULL 1          /* container_add: nothing added */
#define BR_VENDING_FULL 1            /* vending_add_orders: the machine would exceed 7 orders, nothing changed */

typedef enum br_hook_result {
    BR_HOOK_CONTINUE = 0,
    BR_HOOK_CANCEL = 1
} br_hook_result;

typedef enum br_chat_channel {
    BR_CHAT_GLOBAL = 0,
    BR_CHAT_TEAM = 1,
    BR_CHAT_OTHER = 2
} br_chat_channel;

/* Borrowed UTF-8 string view. */
typedef struct br_string {
    const char* data;
    size_t len;
} br_string;

/* Host-allocated buffer. Release with br_host_api.free_buffer. */
typedef struct br_buffer {
    char* data;
    size_t len;
} br_buffer;

/* Arguments of one hook call. Valid only during br_plugin_on_hook. Unused fields are zero / empty. */
typedef struct br_hook_args {
    uint32_t struct_size;     /* sizeof(br_hook_args) as built by the host */
    int32_t hook;             /* br_hook_id */
    uint64_t steam_id;
    br_string player_name;
    br_string text;
    int32_t channel;          /* br_chat_channel */
    uint32_t reserved0;
    uint64_t other_steam_id;
    uint64_t entity_net_id;
    br_string entity_prefab;
    float x;
    float y;
    float z;
    uint32_t reserved1;
    /* 1.1 (present when struct_size >= 120) */
    int64_t amount;           /* BR_HOOK_GATHER, BR_HOOK_ENTITY_DAMAGE */
    int32_t kind;             /* BR_HOOK_GATHER: br_gather_kind; BR_HOOK_ENTITY_DAMAGE: br_victim_kind */
    uint32_t reserved2;
    /* present when struct_size >= 144 */
    uint64_t owner_id;        /* BR_HOOK_ENTITY_DAMAGE: victim entity's owner SteamID */
    float attacker_x;         /* BR_HOOK_ENTITY_DAMAGE: attacker position */
    float attacker_y;
    float attacker_z;
    uint32_t reserved3;
} br_hook_args;

/*
 * Command callback.
 *   user_data       value given to register_command
 *   self            this plugin's handle
 *   invocation      pass to command_reply during this call only
 *   caller_steam_id invoking player, or 0 for server console / admin panel
 *   args, arg_count arguments without the command name; valid during this call only
 */
typedef void (BR_CALL* br_command_fn)(void* user_data, br_plugin_handle self, uint64_t invocation,
                                      uint64_t caller_steam_id, const br_string* args, uint32_t arg_count);

/* Timer callback (timer_start). */
typedef void (BR_CALL* br_timer_fn)(void* user_data, br_plugin_handle self, uint64_t timer_id);

/* Functions the host offers. Check struct_size before using members added in later minor revisions. */
typedef struct br_host_api {
    uint32_t struct_size;
    uint32_t api_version;

    /* Writes a log line. Any thread. */
    void (BR_CALL* log)(br_plugin_handle self, int32_t level, const char* message, size_t len);

    /* Registers a chat (/name, is_chat = 1) or console (is_chat = 0) command. permission may be NULL/0 for none.
       Returns BR_OK, BR_ERR_CONFLICT when the name is taken, BR_ERR_INVALID_ARGUMENT for a bad name. */
    int32_t (BR_CALL* register_command)(br_plugin_handle self, int32_t is_chat, const char* name, size_t name_len,
                                        const char* permission, size_t permission_len, br_command_fn fn, void* user_data);

    /* Replies to the invoker of a command. Valid only inside the command callback. */
    int32_t (BR_CALL* command_reply)(br_plugin_handle self, uint64_t invocation, const char* text, size_t len);

    /* Subscribes to a hook. Higher priority runs first. Calls arrive in br_plugin_on_hook. */
    int32_t (BR_CALL* subscribe_hook)(br_plugin_handle self, int32_t hook, int32_t priority);

    /* Declares a permission name for the admin panel. */
    int32_t (BR_CALL* register_permission)(br_plugin_handle self, const char* permission, size_t len);

    /* Returns 1 when the player has the permission, 0 when not, negative on error. */
    int32_t (BR_CALL* has_permission)(br_plugin_handle self, uint64_t steam_id, const char* permission, size_t len);

    /* Sends a chat message to one player, or to everyone when steam_id is 0. */
    int32_t (BR_CALL* send_chat)(br_plugin_handle self, uint64_t steam_id, const char* text, size_t len);

    /* Runs a server console command. On success *out receives the output (free with free_buffer). out may be NULL. */
    int32_t (BR_CALL* run_console)(br_plugin_handle self, const char* command, size_t len, br_buffer* out);

    /* Reads a stored value of this plugin. BR_ERR_NOT_FOUND when missing. *out must be freed with free_buffer. */
    int32_t (BR_CALL* kv_get)(br_plugin_handle self, const char* key, size_t key_len, br_buffer* out);

    /* Stores a value of this plugin (persisted asynchronously). value_len up to 1 MiB. */
    int32_t (BR_CALL* kv_set)(br_plugin_handle self, const char* key, size_t key_len, const char* value, size_t value_len);

    /* Deletes a stored value of this plugin. */
    int32_t (BR_CALL* kv_delete)(br_plugin_handle self, const char* key, size_t key_len);

    /* Releases a host-allocated buffer and zeroes it. Safe to call on an already-released (zeroed) buffer. */
    void (BR_CALL* free_buffer)(br_buffer* buffer);

    /* ---- 1.1 (present when struct_size >= BR_HOST_API_SIZE_1_1) ----
       Functions filling a br_buffer return JSON; release it with free_buffer. Game functions return BR_ERR_UNAVAILABLE
       without a game, BR_ERR_NOT_FOUND for an offline player or unknown entity, BR_ERR_INVALID_ARGUMENT for unknown items. */

    /* Sets a string output of the hook being dispatched (br_hook_field). Only inside br_plugin_on_hook. */
    int32_t (BR_CALL* hook_set_string)(br_plugin_handle self, int32_t field, const char* text, size_t len);

    /* Sets the amount output of the hook being dispatched (BR_HOOK_GATHER). Only inside br_plugin_on_hook. */
    int32_t (BR_CALL* hook_set_amount)(br_plugin_handle self, int64_t amount);

    /* Loads betterrusted/config/plugins/<Name>.json (edited in the admin panel). Keys missing in the file are filled from
       defaults_json (a JSON object) and written back. *out receives the merged object. A malformed file is not overwritten:
       BR_ERR_INVALID_ARGUMENT is returned and the error is logged. */
    int32_t (BR_CALL* config_load)(br_plugin_handle self, const char* defaults_json, size_t len, br_buffer* out);

    /* Groups of a player, highest rank first: JSON array of {"name","title","rank","chatPrefix","chatColor"}. Includes "default". */
    int32_t (BR_CALL* player_groups)(br_plugin_handle self, uint64_t steam_id, br_buffer* out);

    /* Gives an item to a connected player. skin 0 for none. Returns BR_OK, BR_ITEM_DROPPED, or an error. */
    int32_t (BR_CALL* give_item)(br_plugin_handle self, uint64_t steam_id, const char* shortname, size_t len, int32_t amount,
                                 uint64_t skin, int32_t container);

    /* Sends CUI (the JSON array accepted by the client's AddUI) to a connected player. Button commands run as console
       commands of that player, so register them with register_command(is_chat = 0). */
    int32_t (BR_CALL* cui_add)(br_plugin_handle self, uint64_t steam_id, const char* json, size_t len);

    /* Destroys a CUI element (and its children) by name on a connected player. */
    int32_t (BR_CALL* cui_destroy)(br_plugin_handle self, uint64_t steam_id, const char* name, size_t len);

    /* Items in an entity's container: JSON array of {"slot","item","amount","category","maxStack","skin"}. */
    int32_t (BR_CALL* container_items)(br_plugin_handle self, uint64_t net_id, br_buffer* out);

    /* Sets the stack size in a slot (clamped to max stack); 0 removes the item. */
    int32_t (BR_CALL* container_set_amount)(br_plugin_handle self, uint64_t net_id, int32_t slot, int32_t amount);

    /* Adds an item to an entity's container. Returns BR_OK or BR_CONTAINER_FULL. */
    int32_t (BR_CALL* container_add)(br_plugin_handle self, uint64_t net_id, const char* shortname, size_t len, int32_t amount);

    /* Spawns a prefab at a position with a yaw in degrees. *out_net_id (may be NULL) receives its network id.
       Spawned entities are not saved: spawn them again at every start (e.g. on BR_HOOK_SERVER_READY). */
    int32_t (BR_CALL* spawn_entity)(br_plugin_handle self, const char* prefab, size_t len, float x, float y, float z, float rot_y,
                                    uint64_t* out_net_id);

    /* Destroys an entity. */
    int32_t (BR_CALL* kill_entity)(br_plugin_handle self, uint64_t net_id);

    /* Monuments of the map: JSON array of {"name" (prefab path),"display","x","y","z","rotY","radius" (m)}. Valid after BR_HOOK_SERVER_INIT. */
    int32_t (BR_CALL* monuments)(br_plugin_handle self, br_buffer* out);

    /* Live state of a connected player: JSON {"x","y","z","alive","authLevel","yaw"}. */
    int32_t (BR_CALL* player_state)(br_plugin_handle self, uint64_t steam_id, br_buffer* out);

    /* Terrain height at (x, z); sea level is 0. */
    int32_t (BR_CALL* terrain_height)(br_plugin_handle self, float x, float z, float* out_y);

    /* Networked entities (real players excluded, NPCs included) within radius metres (at most 2000): JSON array of
       {"id","prefab","owner" (SteamID, 0 for map entities),"x","y","z","rotY"}. */
    int32_t (BR_CALL* entities_in_radius)(br_plugin_handle self, float x, float y, float z, float radius, br_buffer* out);

    /* Sets the trades of an NPC vending machine (spawn one of the .../vendingmachine/npcvendingmachines/ prefabs first) from
       JSON {"name","infinite": true,"orders":[{"sell","sellAmount","currency","currencyAmount"}]} with 1-7 orders. Prices are
       fixed (no dynamic pricing); "infinite" refills the stock after every trade. Paid currency items are destroyed. */
    int32_t (BR_CALL* vending_setup)(br_plugin_handle self, uint64_t net_id, const char* json, size_t len);

    /* Orders of an NPC vending machine: JSON array of {"sell","sellAmount","currency","currencyAmount","category" (of the sold
       item),"blueprint"}. */
    int32_t (BR_CALL* vending_orders)(br_plugin_handle self, uint64_t net_id, br_buffer* out);

    /* Appends orders ({"orders":[...]} as in vending_setup) to an NPC vending machine, keeping its own orders and pricing;
       orders it already has are skipped and added ones are restocked after every trade. Returns BR_OK or BR_VENDING_FULL
       (nothing changed) when it would exceed 7 orders. */
    int32_t (BR_CALL* vending_add_orders)(br_plugin_handle self, uint64_t net_id, const char* json, size_t len);

    /* Every item definition: JSON array of {"item","name","category","stack","originalStack"}; empty before items loaded. */
    int32_t (BR_CALL* items)(br_plugin_handle self, br_buffer* out);

    /* Sets an item's stack size (1-1000000). "originalStack" in items keeps the game's value, so scaling is never compounded. */
    int32_t (BR_CALL* item_set_stack)(br_plugin_handle self, const char* shortname, size_t len, int32_t size);

    /* Team authorization sharing: a player counts as authorized on the br_team_share kinds when a team mate who shares is
       authorized there (existing buildings included; nothing is written to entities). kinds 0 turns it off.
       default_enabled: whether players share until team_share_set_player says otherwise. */
    int32_t (BR_CALL* team_share_configure)(br_plugin_handle self, uint32_t kinds, int32_t default_enabled);

    /* Whether this player's authorizations are shared with their team. */
    int32_t (BR_CALL* team_share_set_player)(br_plugin_handle self, uint64_t steam_id, int32_t enabled);

    /* Calls fn on the main thread after seconds (0.05-86400), repeatedly when repeat != 0. *out_id (may be NULL) receives the
       timer id. Timers stop when the plugin unloads. */
    int32_t (BR_CALL* timer_start)(br_plugin_handle self, double seconds, int32_t repeat, br_timer_fn fn, void* user_data, uint64_t* out_id);

    /* Stops a timer. */
    int32_t (BR_CALL* timer_stop)(br_plugin_handle self, uint64_t timer_id);

    /* Connected players: JSON array of {"id","name"}. */
    int32_t (BR_CALL* online_players)(br_plugin_handle self, br_buffer* out);

    /* Adds a map marker: a filled circle of radius metres, color 0xRRGGBB, alpha 0-1, visible to everyone on the map. Not saved.
       Clients that connect later only get the colors on the next map_marker_update, so re-send markers periodically. */
    int32_t (BR_CALL* map_marker_add)(br_plugin_handle self, float x, float z, float radius, uint32_t rgb, float alpha, uint64_t* out_id);

    /* Changes a map marker and re-sends it to every client. Remove markers with kill_entity. */
    int32_t (BR_CALL* map_marker_update)(br_plugin_handle self, uint64_t net_id, float radius, uint32_t rgb, float alpha);
} br_host_api;

#define BR_HOST_API_SIZE_1_0 (offsetof(br_host_api, free_buffer) + sizeof(void*))
#define BR_HOST_API_SIZE_1_1 (offsetof(br_host_api, map_marker_update) + sizeof(void*))

/* Static plugin metadata returned by br_plugin_info. */
typedef struct br_plugin_meta {
    uint32_t struct_size;     /* sizeof(br_plugin_meta) */
    uint32_t api_version;     /* BR_API_VERSION the plugin was built against */
    const char* name;         /* NUL-terminated, 1-64 bytes, [A-Za-z0-9_] */
    const char* version;      /* NUL-terminated */
    const char* author;       /* NUL-terminated */
    const char* description;  /* NUL-terminated, may be empty */
} br_plugin_meta;

/* Required exports. */
typedef const br_plugin_meta*(BR_CALL* br_plugin_info_fn)(void);
typedef int32_t(BR_CALL* br_plugin_init_fn)(const br_host_api* host, br_plugin_handle self);
typedef void(BR_CALL* br_plugin_shutdown_fn)(void);
typedef int32_t(BR_CALL* br_plugin_on_hook_fn)(const br_hook_args* args);

/* A plugin defines these four functions with BR_EXPORT. The host pointer stays valid until br_plugin_shutdown returns. */
BR_EXPORT const br_plugin_meta* BR_CALL br_plugin_info(void);
BR_EXPORT int32_t BR_CALL br_plugin_init(const br_host_api* host, br_plugin_handle self);
BR_EXPORT void BR_CALL br_plugin_shutdown(void);
BR_EXPORT int32_t BR_CALL br_plugin_on_hook(const br_hook_args* args);

#ifdef __cplusplus
}
#endif

#endif
