CREATE TABLE chat_source (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    peer_kind INTEGER NOT NULL CHECK (peer_kind BETWEEN 1 AND 3),
    peer_id INTEGER NOT NULL CHECK (peer_id > 0),
    PRIMARY KEY (workspace_id, account_id, chat_id),
    UNIQUE (workspace_id, account_id, peer_kind, peer_id),
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;

CREATE TABLE capture_policy (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    desired_revision INTEGER NOT NULL DEFAULT 0,
    applied_revision INTEGER NOT NULL DEFAULT 0 CHECK (applied_revision <= desired_revision),
    PRIMARY KEY (workspace_id, account_id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;

CREATE TABLE live_capture_interest (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    revision INTEGER NOT NULL,
    PRIMARY KEY (workspace_id, account_id, chat_id),
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;

CREATE TABLE work_chat (
    job_id INTEGER PRIMARY KEY REFERENCES archive_jobs,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;
