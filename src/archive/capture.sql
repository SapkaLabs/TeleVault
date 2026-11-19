ALTER TABLE work_account ADD COLUMN control_revision INTEGER NOT NULL DEFAULT 0
    CHECK (control_revision >= 0);

CREATE TABLE capture_batch (
    id INTEGER PRIMARY KEY,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    origin INTEGER NOT NULL CHECK (origin BETWEEN 1 AND 3),
    generation INTEGER NOT NULL,
    policy_revision INTEGER NOT NULL,
    observed_at INTEGER NOT NULL,
    delivery BLOB NOT NULL CHECK (length(delivery) = 16),
    live_receipt INTEGER CHECK (live_receipt > 0),
    UNIQUE (workspace_id, account_id, id),
    UNIQUE (workspace_id, account_id, delivery),
    UNIQUE (workspace_id, account_id, live_receipt),
    CHECK ((origin = 1) = (live_receipt IS NOT NULL)),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;

CREATE TABLE capture_input (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    batch_id INTEGER NOT NULL,
    ordinal INTEGER NOT NULL,
    outcome INTEGER NOT NULL CHECK (outcome BETWEEN 1 AND 5),
    peer_kind INTEGER CHECK (peer_kind BETWEEN 1 AND 3),
    peer_id INTEGER CHECK (peer_id > 0),
    message_id INTEGER CHECK (message_id > 0),
    unresolved BLOB,
    PRIMARY KEY (workspace_id, account_id, batch_id, ordinal),
    FOREIGN KEY (workspace_id, account_id, batch_id) REFERENCES capture_batch (workspace_id, account_id, id),
    CHECK ((peer_kind IS NULL) = (peer_id IS NULL))
) STRICT;

CREATE TABLE captured_observation (
    id INTEGER PRIMARY KEY,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL CHECK (message_id > 0),
    batch_id INTEGER NOT NULL,
    ordinal INTEGER NOT NULL,
    disposition INTEGER NOT NULL CHECK (disposition BETWEEN 1 AND 4),
    deleted INTEGER NOT NULL CHECK (deleted IN (0, 1)),
    body TEXT,
    sent_at INTEGER,
    edited_at INTEGER,
    sender_kind INTEGER CHECK (sender_kind BETWEEN 1 AND 3),
    sender_id INTEGER CHECK (sender_id > 0),
    sender_display TEXT,
    stream_kind INTEGER CHECK (stream_kind IN (1, 2)),
    stream_id INTEGER,
    pts INTEGER CHECK (pts > 0),
    source_identity BLOB NOT NULL,
    UNIQUE (workspace_id, account_id, chat_id, message_id, id),
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats,
    FOREIGN KEY (workspace_id, account_id, batch_id, ordinal) REFERENCES capture_input,
    CHECK ((sender_kind IS NULL) = (sender_id IS NULL)),
    CHECK ((pts IS NULL AND stream_kind IS NULL AND stream_id IS NULL)
        OR (pts IS NOT NULL AND stream_kind IS NOT NULL AND stream_id IS NOT NULL AND (
            (stream_kind = 1 AND stream_id = 0) OR (stream_kind = 2 AND stream_id > 0)
        ))),
    CHECK ((deleted = 1) = (body IS NULL))
) STRICT;

CREATE INDEX captured_history ON captured_observation (workspace_id, account_id, chat_id, message_id, id);
CREATE INDEX captured_transition ON captured_observation (
    workspace_id, account_id, chat_id, message_id, stream_kind, stream_id, pts
) WHERE pts IS NOT NULL;

CREATE TABLE capture_replay (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    batch_id INTEGER NOT NULL,
    ordinal INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL,
    observation_id INTEGER NOT NULL,
    PRIMARY KEY (workspace_id, account_id, batch_id, ordinal),
    FOREIGN KEY (workspace_id, account_id, batch_id, ordinal) REFERENCES capture_input,
    FOREIGN KEY (workspace_id, account_id, chat_id, message_id, observation_id)
        REFERENCES captured_observation (workspace_id, account_id, chat_id, message_id, id)
) STRICT;

CREATE TABLE current_message (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL,
    observation_id INTEGER NOT NULL,
    PRIMARY KEY (workspace_id, account_id, chat_id, message_id),
    FOREIGN KEY (workspace_id, account_id, chat_id, message_id, observation_id)
        REFERENCES captured_observation (workspace_id, account_id, chat_id, message_id, id)
) STRICT;

CREATE TABLE captured_media (
    id INTEGER PRIMARY KEY,
    observation_id INTEGER NOT NULL REFERENCES captured_observation,
    ordinal INTEGER NOT NULL,
    kind INTEGER NOT NULL CHECK (kind BETWEEN 1 AND 3),
    source_id INTEGER,
    mime TEXT,
    filename TEXT,
    size INTEGER CHECK (size >= 0),
    protected_locator BLOB,
    protected_metadata BLOB,
    UNIQUE (observation_id, ordinal)
) STRICT;

CREATE TABLE capture_live (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    receipt INTEGER NOT NULL DEFAULT 0 CHECK (receipt >= 0),
    position BLOB NOT NULL DEFAULT X'',
    protected_peers BLOB NOT NULL DEFAULT X'',
    connection INTEGER NOT NULL DEFAULT 1 CHECK (connection BETWEEN 1 AND 3),
    last_observed_at INTEGER,
    PRIMARY KEY (workspace_id, account_id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;

CREATE TABLE capture_coverage (
    id INTEGER PRIMARY KEY,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    reason INTEGER NOT NULL CHECK (reason BETWEEN 1 AND 3),
    observed_at INTEGER NOT NULL,
    batch_id INTEGER,
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts,
    FOREIGN KEY (workspace_id, account_id, batch_id) REFERENCES capture_batch (workspace_id, account_id, id)
) STRICT;

CREATE INDEX capture_coverage_scope ON capture_coverage (workspace_id, account_id, id);

CREATE TABLE history_page (
    job_id INTEGER PRIMARY KEY REFERENCES archive_jobs,
    next_before INTEGER NOT NULL CHECK (next_before >= 0),
    upper_bound INTEGER NOT NULL CHECK (upper_bound >= 0)
) STRICT;


CREATE TABLE capture_migration (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    predecessor INTEGER NOT NULL,
    successor_peer INTEGER NOT NULL CHECK (successor_peer > 0),
    successor INTEGER,
    status INTEGER NOT NULL CHECK (status BETWEEN 1 AND 6),
    first_batch INTEGER NOT NULL,
    verified_batch INTEGER,
    verified_generation INTEGER NOT NULL,
    inherited_revision INTEGER,
    PRIMARY KEY (workspace_id, account_id, predecessor, successor_peer),
    FOREIGN KEY (workspace_id, account_id, predecessor) REFERENCES chats,
    FOREIGN KEY (workspace_id, account_id, successor) REFERENCES chats,
    FOREIGN KEY (workspace_id, account_id, first_batch) REFERENCES capture_batch (workspace_id, account_id, id),
    FOREIGN KEY (workspace_id, account_id, verified_batch) REFERENCES capture_batch (workspace_id, account_id, id),
    CHECK ((status = 2) = (successor IS NULL)),
    CHECK ((status = 2) = (verified_batch IS NULL)),
    CHECK ((status = 4) = (inherited_revision IS NOT NULL))
) STRICT;
