CREATE TABLE store_identity (
    id TEXT PRIMARY KEY CHECK (length(id) = 32)
) STRICT;

CREATE TABLE workspaces (
    id INTEGER PRIMARY KEY
) STRICT;

CREATE TABLE accounts (
    workspace_id INTEGER REFERENCES workspaces NOT NULL,
    id INTEGER NOT NULL,
    name TEXT NOT NULL,
    PRIMARY KEY (workspace_id, id)
) STRICT;

CREATE TABLE chats (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    id INTEGER NOT NULL,
    name TEXT NOT NULL,
    selected INTEGER NOT NULL DEFAULT 0 CHECK (selected IN (0, 1)),
    PRIMARY KEY (workspace_id, account_id, id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;

CREATE TABLE intake_batches (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    position INTEGER NOT NULL,
    PRIMARY KEY (workspace_id, account_id, position),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;

CREATE TABLE intake_items (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    position INTEGER NOT NULL,
    ordinal INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL,
    outcome TEXT NOT NULL CHECK (outcome IN ('captured', 'unselected')),
    PRIMARY KEY (workspace_id, account_id, position, ordinal),
    FOREIGN KEY (workspace_id, account_id, position) REFERENCES intake_batches,
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;

CREATE TABLE message_observations (
    id INTEGER PRIMARY KEY,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    position INTEGER NOT NULL,
    ordinal INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL,
    body TEXT NOT NULL,
    FOREIGN KEY (workspace_id, account_id, position, ordinal) REFERENCES intake_items,
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;

CREATE INDEX conversation ON message_observations (workspace_id, account_id, chat_id, id);

CREATE TABLE browser_notifications (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    workspace_id INTEGER REFERENCES workspaces NOT NULL
) STRICT;

CREATE INDEX workspace_notifications ON browser_notifications (workspace_id, id);

INSERT INTO workspaces VALUES (1);
