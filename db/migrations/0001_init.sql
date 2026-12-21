-- BetterRusted schema v1. utf8mb4 / InnoDB throughout. SteamIDs are BIGINT UNSIGNED. Times are UTC DATETIME(3).

CREATE TABLE schema_migrations (
    version INT UNSIGNED NOT NULL,
    name VARCHAR(190) NOT NULL,
    checksum CHAR(64) NOT NULL,
    applied_at DATETIME(3) NOT NULL,
    PRIMARY KEY (version)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE admin_users (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    username VARCHAR(64) NOT NULL,
    password_hash VARCHAR(100) NOT NULL,
    role ENUM('owner','admin','moderator','viewer') NOT NULL,
    must_change_password TINYINT(1) NOT NULL DEFAULT 0,
    disabled TINYINT(1) NOT NULL DEFAULT 0,
    failed_attempts INT UNSIGNED NOT NULL DEFAULT 0,
    locked_until DATETIME(3) NULL,
    last_login_at DATETIME(3) NULL,
    last_login_ip VARCHAR(45) NULL,
    created_at DATETIME(3) NOT NULL,
    updated_at DATETIME(3) NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_admin_users_username (username)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE admin_sessions (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    token_hash BINARY(32) NOT NULL,
    csrf_token CHAR(64) NOT NULL,
    admin_user_id BIGINT UNSIGNED NOT NULL,
    ip VARCHAR(45) NOT NULL,
    user_agent VARCHAR(255) NOT NULL DEFAULT '',
    created_at DATETIME(3) NOT NULL,
    last_seen_at DATETIME(3) NOT NULL,
    expires_at DATETIME(3) NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_admin_sessions_token (token_hash),
    KEY ix_admin_sessions_user (admin_user_id),
    KEY ix_admin_sessions_expires (expires_at),
    CONSTRAINT fk_admin_sessions_user FOREIGN KEY (admin_user_id) REFERENCES admin_users (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE players (
    steam_id BIGINT UNSIGNED NOT NULL,
    name VARCHAR(64) NOT NULL,
    first_seen_at DATETIME(3) NOT NULL,
    last_seen_at DATETIME(3) NOT NULL,
    last_ip VARCHAR(45) NOT NULL DEFAULT '',
    playtime_seconds BIGINT UNSIGNED NOT NULL DEFAULT 0,
    session_count INT UNSIGNED NOT NULL DEFAULT 0,
    PRIMARY KEY (steam_id),
    KEY ix_players_name (name),
    KEY ix_players_last_seen (last_seen_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE player_names (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    steam_id BIGINT UNSIGNED NOT NULL,
    name VARCHAR(64) NOT NULL,
    first_seen_at DATETIME(3) NOT NULL,
    last_seen_at DATETIME(3) NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_player_names (steam_id, name),
    KEY ix_player_names_name (name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE player_ips (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    steam_id BIGINT UNSIGNED NOT NULL,
    ip VARCHAR(45) NOT NULL,
    first_seen_at DATETIME(3) NOT NULL,
    last_seen_at DATETIME(3) NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_player_ips (steam_id, ip),
    KEY ix_player_ips_ip (ip)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE player_sessions (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    session_uid CHAR(32) NOT NULL,
    steam_id BIGINT UNSIGNED NOT NULL,
    ip VARCHAR(45) NOT NULL,
    connected_at DATETIME(3) NOT NULL,
    disconnected_at DATETIME(3) NULL,
    duration_seconds INT UNSIGNED NULL,
    disconnect_reason VARCHAR(255) NULL,
    PRIMARY KEY (id),
    UNIQUE KEY ux_player_sessions_uid (session_uid),
    KEY ix_player_sessions_player (steam_id, connected_at),
    KEY ix_player_sessions_connected (connected_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE bans (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    steam_id BIGINT UNSIGNED NOT NULL,
    reason VARCHAR(255) NOT NULL,
    created_at DATETIME(3) NOT NULL,
    created_by VARCHAR(64) NOT NULL,
    expires_at DATETIME(3) NULL,
    revoked_at DATETIME(3) NULL,
    revoked_by VARCHAR(64) NULL,
    PRIMARY KEY (id),
    KEY ix_bans_steam (steam_id),
    KEY ix_bans_created (created_at),
    KEY ix_bans_expires (expires_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE mutes (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    steam_id BIGINT UNSIGNED NOT NULL,
    reason VARCHAR(255) NOT NULL,
    created_at DATETIME(3) NOT NULL,
    created_by VARCHAR(64) NOT NULL,
    expires_at DATETIME(3) NULL,
    revoked_at DATETIME(3) NULL,
    revoked_by VARCHAR(64) NULL,
    PRIMARY KEY (id),
    KEY ix_mutes_steam (steam_id),
    KEY ix_mutes_expires (expires_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- GROUPS is a reserved word in MySQL 8; the table name is always quoted.
CREATE TABLE `groups` (
    name VARCHAR(32) NOT NULL,
    title VARCHAR(64) NOT NULL,
    rank_order INT NOT NULL DEFAULT 0,
    parent VARCHAR(32) NULL,
    created_at DATETIME(3) NOT NULL,
    updated_at DATETIME(3) NOT NULL,
    PRIMARY KEY (name),
    KEY ix_groups_parent (parent)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE permissions (
    name VARCHAR(96) NOT NULL,
    plugin VARCHAR(64) NOT NULL,
    registered_at DATETIME(3) NOT NULL,
    PRIMARY KEY (name),
    KEY ix_permissions_plugin (plugin)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE group_permissions (
    group_name VARCHAR(32) NOT NULL,
    permission VARCHAR(96) NOT NULL,
    granted_at DATETIME(3) NOT NULL,
    PRIMARY KEY (group_name, permission),
    CONSTRAINT fk_group_permissions_group FOREIGN KEY (group_name) REFERENCES `groups` (name) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE player_groups (
    steam_id BIGINT UNSIGNED NOT NULL,
    group_name VARCHAR(32) NOT NULL,
    added_at DATETIME(3) NOT NULL,
    PRIMARY KEY (steam_id, group_name),
    KEY ix_player_groups_group (group_name),
    CONSTRAINT fk_player_groups_group FOREIGN KEY (group_name) REFERENCES `groups` (name) ON DELETE CASCADE ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE player_permissions (
    steam_id BIGINT UNSIGNED NOT NULL,
    permission VARCHAR(96) NOT NULL,
    granted_at DATETIME(3) NOT NULL,
    PRIMARY KEY (steam_id, permission)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE plugins (
    name VARCHAR(64) NOT NULL,
    kind ENUM('csharp','native') NOT NULL,
    version VARCHAR(64) NOT NULL DEFAULT '',
    author VARCHAR(128) NOT NULL DEFAULT '',
    description VARCHAR(512) NOT NULL DEFAULT '',
    state VARCHAR(32) NOT NULL,
    last_error TEXT NULL,
    loaded_at DATETIME(3) NULL,
    updated_at DATETIME(3) NOT NULL,
    PRIMARY KEY (name)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE plugin_data (
    plugin VARCHAR(64) NOT NULL,
    data_key VARCHAR(190) NOT NULL,
    value MEDIUMTEXT NOT NULL,
    updated_at DATETIME(3) NOT NULL,
    PRIMARY KEY (plugin, data_key)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE chat_log (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    created_at DATETIME(3) NOT NULL,
    steam_id BIGINT UNSIGNED NOT NULL,
    name VARCHAR(64) NOT NULL,
    channel TINYINT UNSIGNED NOT NULL,
    message VARCHAR(512) NOT NULL,
    blocked TINYINT(1) NOT NULL DEFAULT 0,
    PRIMARY KEY (id),
    KEY ix_chat_log_created (created_at),
    KEY ix_chat_log_steam (steam_id, created_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE console_log (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    created_at DATETIME(3) NOT NULL,
    level VARCHAR(10) NOT NULL,
    source VARCHAR(64) NOT NULL,
    message TEXT NOT NULL,
    PRIMARY KEY (id),
    KEY ix_console_log_created (created_at),
    KEY ix_console_log_level (level, created_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE audit_log (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    created_at DATETIME(3) NOT NULL,
    admin_user_id BIGINT UNSIGNED NULL,
    admin_username VARCHAR(64) NOT NULL,
    ip VARCHAR(45) NOT NULL,
    action VARCHAR(64) NOT NULL,
    target VARCHAR(190) NOT NULL DEFAULT '',
    payload TEXT NULL,
    PRIMARY KEY (id),
    KEY ix_audit_log_created (created_at),
    KEY ix_audit_log_user (admin_user_id, created_at),
    KEY ix_audit_log_action (action, created_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE server_metrics (
    id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    created_at DATETIME(3) NOT NULL,
    fps FLOAT NOT NULL,
    entities INT UNSIGNED NOT NULL,
    players INT UNSIGNED NOT NULL,
    memory_mb INT UNSIGNED NOT NULL,
    PRIMARY KEY (id),
    KEY ix_server_metrics_created (created_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
