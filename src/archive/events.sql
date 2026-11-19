ALTER TABLE browser_notifications ADD COLUMN committed_at INTEGER NOT NULL DEFAULT 0;
ALTER TABLE browser_notifications ADD COLUMN account_id INTEGER;
ALTER TABLE browser_notifications ADD COLUMN resource INTEGER NOT NULL DEFAULT 1
    CHECK (resource BETWEEN 1 AND 3);
UPDATE browser_notifications SET committed_at = unixepoch();

CREATE TABLE browser_streams (
    workspace_id INTEGER PRIMARY KEY REFERENCES workspaces,
    epoch TEXT NOT NULL CHECK (length(epoch) = 32),
    floor INTEGER NOT NULL DEFAULT 0 CHECK (floor >= 0),
    high_water INTEGER NOT NULL DEFAULT 0 CHECK (high_water >= floor)
) STRICT;

INSERT INTO browser_streams (workspace_id, epoch, high_water)
SELECT id, lower(hex(randomblob(16))), (
    SELECT COALESCE(MAX(browser_notifications.id), 0) FROM browser_notifications
    WHERE browser_notifications.workspace_id = workspaces.id
) FROM workspaces;

CREATE INDEX notification_age ON browser_notifications (workspace_id, committed_at, id);
