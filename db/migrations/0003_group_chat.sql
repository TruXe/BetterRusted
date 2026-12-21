-- Chat display settings per group, edited on the panel's Groups page and read by chat plugins (BetterChat).

ALTER TABLE `groups`
    ADD COLUMN chat_prefix VARCHAR(32) NOT NULL DEFAULT '' AFTER parent,
    ADD COLUMN chat_color VARCHAR(7) NOT NULL DEFAULT '' AFTER chat_prefix;

UPDATE `groups` SET chat_prefix = '[Admin]', chat_color = '#ff5555' WHERE name = 'admin';
