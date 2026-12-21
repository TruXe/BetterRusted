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
    BR_HOOK_PLAYER_DEATH = 11        /* steam_id = victim, other_steam_id = attacker or 0, text = weapon. Cancellable: prevents death. */
} br_hook_id;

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
} br_host_api;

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
