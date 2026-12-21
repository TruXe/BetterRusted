-- Built-in permission groups. The framework recreates them if they are deleted directly in the database.

INSERT INTO `groups` (name, title, rank_order, parent, created_at, updated_at)
VALUES ('default', 'Default', 0, NULL, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3));

INSERT INTO `groups` (name, title, rank_order, parent, created_at, updated_at)
VALUES ('admin', 'Administrators', 100, 'default', UTC_TIMESTAMP(3), UTC_TIMESTAMP(3));
