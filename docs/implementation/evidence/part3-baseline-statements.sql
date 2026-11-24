-- First measured invocation of each synthetic operation.
-- Parameters are unexpanded. Identical statement text is grouped by first occurrence.

-- OpenEmpty
PRAGMA application_id;
PRAGMA user_version;
SELECT count(*) FROM sqlite_schema;
PRAGMA foreign_keys = ON;
PRAGMA synchronous = FULL;
CREATE VIRTUAL TABLE temp.fts5_check USING fts5(body);
DROP TABLE temp.fts5_check;
PRAGMA journal_mode = WAL;
PRAGMA synchronous;
PRAGMA foreign_keys;
BEGIN IMMEDIATE;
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
INSERT INTO store_identity VALUES ($identity);
PRAGMA application_id = 1413827670;
CREATE TABLE telegram_registration (
    workspace_id INTEGER PRIMARY KEY REFERENCES workspaces,
    credential_revision TEXT NOT NULL CHECK (length(credential_revision) = 32)
) STRICT;
CREATE TABLE telegram_accounts (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    authorization TEXT NOT NULL,
    PRIMARY KEY (workspace_id, account_id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;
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
CREATE TABLE work_account (
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    generation INTEGER NOT NULL CHECK (generation >= 0),
    policy_revision INTEGER NOT NULL CHECK (policy_revision >= 0),
    source_enabled INTEGER NOT NULL CHECK (source_enabled IN (0, 1)),
    paused INTEGER NOT NULL CHECK (paused IN (0, 1)),
    last_claim INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (workspace_id, account_id),
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts
) STRICT;
CREATE TABLE archive_jobs (
    id INTEGER PRIMARY KEY,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    kind INTEGER NOT NULL CHECK (kind BETWEEN 1 AND 4),
    target TEXT NOT NULL CHECK (length(target) BETWEEN 1 AND 128),
    parameters_version INTEGER NOT NULL CHECK (parameters_version > 0),
    status INTEGER NOT NULL DEFAULT 1 CHECK (status BETWEEN 1 AND 8),
    progress INTEGER NOT NULL DEFAULT 0 CHECK (progress >= 0),
    failures INTEGER NOT NULL DEFAULT 0 CHECK (failures BETWEEN 0 AND 5),
    episode INTEGER NOT NULL DEFAULT 1,
    eligible_at INTEGER NOT NULL DEFAULT 0,
    wait_reason INTEGER CHECK (wait_reason BETWEEN 1 AND 7),
    current_attempt INTEGER,
    FOREIGN KEY (workspace_id, account_id) REFERENCES accounts,
    UNIQUE (workspace_id, account_id, kind, target, parameters_version)
) STRICT;
CREATE INDEX jobs_scheduler ON archive_jobs (status, eligible_at, kind, id);
CREATE INDEX jobs_scope ON archive_jobs (workspace_id, account_id, status, id);
CREATE TABLE work_attempt (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    job_id INTEGER NOT NULL REFERENCES archive_jobs,
    process_epoch TEXT NOT NULL,
    generation INTEGER NOT NULL,
    policy_revision INTEGER NOT NULL,
    episode INTEGER NOT NULL,
    expires_at INTEGER NOT NULL,
    result INTEGER CHECK (result BETWEEN 1 AND 9)
) STRICT;
CREATE UNIQUE INDEX work_attempt_open ON work_attempt (job_id) WHERE result IS NULL;
CREATE TABLE work_scheduler (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    foreground_turns INTEGER NOT NULL CHECK (foreground_turns BETWEEN 0 AND 4)
) STRICT;
INSERT INTO work_scheduler VALUES (1, 0);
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
CREATE TABLE media_store_state (
    id INTEGER PRIMARY KEY CHECK (id = 1)
) STRICT;
CREATE TABLE retained_original (
    media_id INTEGER PRIMARY KEY REFERENCES captured_media,
    job_id INTEGER NOT NULL UNIQUE REFERENCES archive_jobs,
    object_key TEXT NOT NULL UNIQUE CHECK (length(object_key) = 32),
    phase INTEGER NOT NULL DEFAULT 1 CHECK (phase BETWEEN 1 AND 5),
    received INTEGER NOT NULL DEFAULT 0 CHECK (received >= 0),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked BETWEEN 0 AND received),
    reserved INTEGER NOT NULL DEFAULT 0 CHECK (reserved >= 0),
    manifest BLOB NOT NULL CHECK (length(manifest) = 32),
    source_variant BLOB CHECK (length(source_variant) = 32),
    refreshed_locator BLOB,
    damaged INTEGER NOT NULL DEFAULT 0 CHECK (damaged IN (0, 1)),
    safe_type INTEGER CHECK (safe_type BETWEEN 1 AND 5),
    CHECK (phase IN (1, 2, 4) OR checked = received),
    CHECK (phase = 1 OR reserved = 0)
) STRICT;
CREATE TABLE retained_chunk (
    media_id INTEGER NOT NULL REFERENCES retained_original,
    offset INTEGER NOT NULL CHECK (offset >= 0),
    len INTEGER NOT NULL CHECK (len BETWEEN 1 AND 524288),
    digest BLOB NOT NULL CHECK (length(digest) = 32),
    PRIMARY KEY (media_id, offset)
) STRICT;
ALTER TABLE captured_observation ADD COLUMN outgoing INTEGER CHECK (outgoing IN (0,1));
ALTER TABLE captured_observation ADD COLUMN reply_to INTEGER CHECK (reply_to > 0);
CREATE INDEX legacy_message_versions ON message_observations (workspace_id, account_id, chat_id, message_id, id);
CREATE VIEW reader_current AS
  SELECT current.workspace_id, current.account_id, current.chat_id, current.message_id,
         observation.id AS observation, observation.body,
         COALESCE(observation.sent_at, prior.sent_at) AS sent_at,
         observation.edited_at, COALESCE(observation.sender_display, prior.sender_display) AS sender_display,
         observation.deleted, batch.observed_at,
         COALESCE(observation.outgoing, prior.outgoing) AS outgoing, observation.reply_to,
         prior.id AS retained_observation
  FROM current_message AS current
  JOIN captured_observation AS observation ON observation.id = current.observation_id
  JOIN capture_batch AS batch ON batch.id = observation.batch_id
  LEFT JOIN captured_observation AS prior ON observation.deleted AND prior.id = (
      SELECT earlier.id FROM captured_observation AS earlier
      WHERE earlier.workspace_id = current.workspace_id AND earlier.account_id = current.account_id
        AND earlier.chat_id = current.chat_id AND earlier.message_id = current.message_id
        AND earlier.id < current.observation_id AND earlier.disposition = 1 AND NOT earlier.deleted
      ORDER BY earlier.id DESC LIMIT 1
  )
  UNION ALL
  SELECT legacy.workspace_id, legacy.account_id, legacy.chat_id, legacy.message_id,
         -legacy.id, legacy.body, NULL, NULL, NULL, 0, NULL, NULL, NULL, NULL
  FROM message_observations AS legacy
  WHERE legacy.id = (
      SELECT MAX(other.id) FROM message_observations AS other
      WHERE other.workspace_id = legacy.workspace_id AND other.account_id = legacy.account_id
        AND other.chat_id = legacy.chat_id AND other.message_id = legacy.message_id
  )
  AND NOT EXISTS (
      SELECT 1 FROM current_message AS captured WHERE captured.workspace_id = legacy.workspace_id
      AND captured.account_id = legacy.account_id AND captured.chat_id = legacy.chat_id
      AND captured.message_id = legacy.message_id
  );
CREATE VIEW reader_index_source AS
  SELECT current.workspace_id, current.account_id, current.chat_id, current.message_id,
         COALESCE(prior.id, -legacy.id, current.observation) AS observation,
         COALESCE(current.body, prior.body, legacy.body) AS body, current.sent_at, current.deleted
  FROM reader_current AS current
  LEFT JOIN captured_observation AS prior ON prior.id = current.retained_observation
  LEFT JOIN message_observations AS legacy ON current.deleted AND prior.id IS NULL AND legacy.id = (
      SELECT earlier.id FROM message_observations AS earlier
      WHERE earlier.workspace_id=current.workspace_id AND earlier.account_id=current.account_id
        AND earlier.chat_id=current.chat_id AND earlier.message_id=current.message_id
      ORDER BY earlier.id DESC LIMIT 1
  );
CREATE TABLE reader_documents (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    workspace_id INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    chat_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL,
    observation INTEGER NOT NULL,
    body TEXT,
    sent_at INTEGER,
    deleted INTEGER NOT NULL CHECK (deleted IN (0,1)),
    UNIQUE (workspace_id, account_id, chat_id, message_id),
    FOREIGN KEY (workspace_id, account_id, chat_id) REFERENCES chats
) STRICT;
CREATE INDEX reader_documents_scope ON reader_documents (workspace_id, account_id, id);
CREATE VIRTUAL TABLE reader_message_fts USING fts5(body, content='reader_documents', content_rowid='id');
CREATE VIRTUAL TABLE reader_chat_fts USING fts5(name, content='chats', content_rowid='rowid');
CREATE TRIGGER reader_message_add AFTER INSERT ON reader_documents BEGIN
    INSERT INTO reader_message_fts(rowid, body) VALUES (new.id, new.body);
END;
CREATE TRIGGER reader_message_change AFTER UPDATE OF body ON reader_documents WHEN new.body IS NOT old.body BEGIN
    INSERT INTO reader_message_fts(reader_message_fts, rowid, body) VALUES ('delete', old.id, old.body);
    INSERT INTO reader_message_fts(rowid, body) VALUES (new.id, new.body);
END;
CREATE TRIGGER reader_message_remove AFTER DELETE ON reader_documents BEGIN
    INSERT INTO reader_message_fts(reader_message_fts, rowid, body) VALUES ('delete', old.id, old.body);
END;
CREATE TRIGGER reader_chat_add AFTER INSERT ON chats BEGIN
    INSERT INTO reader_chat_fts(rowid, name) VALUES (new.rowid, new.name);
END;
CREATE TRIGGER reader_chat_change AFTER UPDATE OF name ON chats WHEN new.name IS NOT old.name BEGIN
    INSERT INTO reader_chat_fts(reader_chat_fts, rowid, name) VALUES ('delete', old.rowid, old.name);
    INSERT INTO reader_chat_fts(rowid, name) VALUES (new.rowid, new.name);
END;
CREATE TRIGGER reader_chat_remove AFTER DELETE ON chats BEGIN
    INSERT INTO reader_chat_fts(reader_chat_fts, rowid, name) VALUES ('delete', old.rowid, old.name);
END;
CREATE TRIGGER reader_capture_add AFTER INSERT ON current_message BEGIN
    INSERT INTO reader_documents (workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted)
    SELECT workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted
    FROM reader_index_source
    WHERE workspace_id = new.workspace_id AND account_id = new.account_id
      AND chat_id = new.chat_id AND message_id = new.message_id
    ON CONFLICT(workspace_id, account_id, chat_id, message_id) DO UPDATE
    SET observation = excluded.observation, body = excluded.body, sent_at = excluded.sent_at, deleted = excluded.deleted;
END;
CREATE TRIGGER reader_capture_change AFTER UPDATE OF observation_id ON current_message BEGIN
    INSERT INTO reader_documents (workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted)
    SELECT workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted
    FROM reader_index_source
    WHERE workspace_id = new.workspace_id AND account_id = new.account_id
      AND chat_id = new.chat_id AND message_id = new.message_id
    ON CONFLICT(workspace_id, account_id, chat_id, message_id) DO UPDATE
    SET observation = excluded.observation, body = excluded.body, sent_at = excluded.sent_at, deleted = excluded.deleted;
END;
CREATE TRIGGER reader_legacy_capture AFTER INSERT ON message_observations BEGIN
    INSERT INTO reader_documents (workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted)
    SELECT workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted
    FROM reader_index_source
    WHERE workspace_id = new.workspace_id AND account_id = new.account_id
      AND chat_id = new.chat_id AND message_id = new.message_id
    ON CONFLICT(workspace_id, account_id, chat_id, message_id) DO UPDATE
    SET observation = excluded.observation, body = excluded.body, sent_at = excluded.sent_at, deleted = excluded.deleted;
END;
INSERT INTO reader_chat_fts(reader_chat_fts) VALUES ('rebuild');
INSERT INTO reader_documents (workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted)
SELECT workspace_id, account_id, chat_id, message_id, observation, body, sent_at, deleted FROM reader_index_source;
CREATE TABLE reader_preferences (
    workspace_id INTEGER PRIMARY KEY REFERENCES workspaces,
    last_account INTEGER,
    last_chat INTEGER,
    theme INTEGER NOT NULL DEFAULT 1 CHECK(theme BETWEEN 1 AND 3),
    theme_revision INTEGER NOT NULL DEFAULT 0 CHECK(theme_revision >= 0),
    CHECK(last_chat IS NULL OR last_account IS NOT NULL)
) STRICT;
PRAGMA user_version = 7;
COMMIT;

-- Open
-- Executed 2 times
PRAGMA application_id;
-- Executed 2 times
PRAGMA user_version;
-- Executed 2 times
SELECT id FROM store_identity;
PRAGMA foreign_keys = ON;
PRAGMA synchronous = FULL;
CREATE VIRTUAL TABLE temp.fts5_check USING fts5(body);
DROP TABLE temp.fts5_check;
PRAGMA journal_mode = WAL;
PRAGMA synchronous;
PRAGMA foreign_keys;

-- VerifyOfflineSnapshot
PRAGMA application_id;
PRAGMA user_version;
SELECT id FROM store_identity;
SELECT k, v FROM 'main'.'reader_chat_fts_config';
SELECT k, v FROM 'main'.'reader_message_fts_config';
PRAGMA integrity_check(1);
PRAGMA foreign_key_check;
SELECT EXISTS(SELECT 1 FROM media_store_state WHERE id = 1);
SELECT media_id, object_key, phase, received, manifest, damaged FROM retained_original ORDER BY media_id;

-- CreateTelegramAccount
BEGIN IMMEDIATE;
INSERT INTO accounts (workspace_id, id, name)
SELECT $workspace, COALESCE(MAX(id), 0) + 1, $name FROM accounts WHERE workspace_id = $workspace
RETURNING id;
INSERT INTO telegram_accounts VALUES ($workspace, $account, $authorization);
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TrySaveTelegramAuthorization
BEGIN IMMEDIATE;
SELECT authorization FROM telegram_accounts WHERE workspace_id = $workspace AND account_id = $account;
SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace;
SELECT generation FROM work_account WHERE workspace_id = $workspace AND account_id = $account;
SELECT EXISTS (
    SELECT 1 FROM telegram_accounts
    WHERE (workspace_id <> $workspace OR account_id <> $account)
      AND json_extract(authorization, '$.telegram_user') = $telegram_user
);
UPDATE telegram_accounts SET authorization = $authorization
WHERE workspace_id = $workspace AND account_id = $account;
INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
VALUES ($workspace, $account, $generation, 0, $enabled, $paused)
ON CONFLICT (workspace_id, account_id) DO UPDATE SET generation = excluded.generation,
    source_enabled = excluded.source_enabled, paused = excluded.paused,
    control_revision = work_account.control_revision + 1
WHERE work_account.generation <> excluded.generation OR work_account.source_enabled <> excluded.source_enabled
    OR work_account.paused <> excluded.paused;
UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account AND status = 2
);
UPDATE archive_jobs SET status = 1, current_attempt = NULL
WHERE workspace_id = $workspace AND account_id = $account AND status = 2;
UPDATE retained_original SET reserved = 0 WHERE reserved > 0 AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account
);
-- Executed 2 times
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
-- Executed 2 times
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
-- Executed 2 times
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
-- Executed 2 times
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryPublishTelegramDiscovery
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT chat_id FROM chat_source WHERE workspace_id = $workspace AND account_id = $account
    AND peer_kind = $kind AND peer_id = $peer;
INSERT INTO chats (workspace_id, account_id, id, name)
SELECT $workspace, $account, COALESCE(MAX(id), 0) + 1, $name FROM chats
WHERE workspace_id = $workspace AND account_id = $account
RETURNING id;
INSERT INTO chat_source VALUES ($workspace, $account, $chat, $kind, $peer);
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TrySetTelegramSelection
BEGIN IMMEDIATE;
SELECT COALESCE(policy.desired_revision, 0), COALESCE(policy.applied_revision, 0)
FROM accounts AS account LEFT JOIN capture_policy AS policy
    ON policy.workspace_id = account.workspace_id AND policy.account_id = account.id
WHERE account.workspace_id = $workspace AND account.id = $account;
SELECT selected FROM chats WHERE workspace_id = $workspace AND account_id = $account AND id = $chat;
INSERT INTO capture_policy (workspace_id, account_id, desired_revision) VALUES ($workspace, $account, $revision)
ON CONFLICT (workspace_id, account_id) DO UPDATE SET desired_revision = excluded.desired_revision;
INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
    VALUES ($workspace, $account, 0, $revision, 0, 0)
ON CONFLICT (workspace_id, account_id) DO UPDATE SET policy_revision = excluded.policy_revision,
    control_revision = work_account.control_revision + 1;
UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account AND status = 2
);
UPDATE archive_jobs SET status = 1, current_attempt = NULL
WHERE workspace_id = $workspace AND account_id = $account AND status = 2;
UPDATE retained_original SET reserved = 0 WHERE reserved > 0 AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account
);
-- Executed 2 times
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
-- Executed 2 times
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
-- Executed 2 times
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
-- Executed 2 times
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
UPDATE chats SET selected = $selected WHERE workspace_id = $workspace AND account_id = $account AND id = $chat;
INSERT INTO live_capture_interest VALUES ($workspace, $account, $chat, $revision)
ON CONFLICT (workspace_id, account_id, chat_id) DO UPDATE SET revision = excluded.revision;
INSERT INTO archive_jobs (workspace_id, account_id, kind, target, parameters_version)
VALUES ($workspace, $account, $kind, $target, 1)
ON CONFLICT (workspace_id, account_id, kind, target, parameters_version) DO NOTHING
RETURNING id;
INSERT INTO work_chat (job_id, workspace_id, account_id, chat_id)
SELECT id, $workspace, $account, $chat FROM archive_jobs
WHERE workspace_id = $workspace AND account_id = $account
    AND kind = $kind AND target = $target AND parameters_version = 1
ON CONFLICT (job_id) DO NOTHING;
COMMIT;

-- ReadTelegramRegistration
BEGIN;
SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace;
ROLLBACK;

-- ReadTelegramWorkspaces
SELECT DISTINCT workspace_id FROM telegram_accounts ORDER BY workspace_id;

-- ReadTelegramAccount
SELECT account.name, credentials.authorization FROM accounts AS account
JOIN telegram_accounts AS credentials ON credentials.workspace_id = account.workspace_id AND credentials.account_id = account.id
WHERE account.workspace_id = $workspace AND account.id = $account;

-- ReadTelegramSetup
BEGIN;
SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace;
SELECT account.id, account.name, credentials.authorization FROM accounts AS account
JOIN telegram_accounts AS credentials ON credentials.workspace_id = account.workspace_id
    AND credentials.account_id = account.id
WHERE account.workspace_id = $workspace ORDER BY account.id;
COMMIT;

-- IsTelegramSessionCurrent
BEGIN;
SELECT authorization FROM telegram_accounts WHERE workspace_id = $workspace AND account_id = $account;
SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace;
ROLLBACK;

-- ReadTelegramCatalog
BEGIN;
SELECT COALESCE(policy.desired_revision, 0), COALESCE(policy.applied_revision, 0)
FROM accounts AS account LEFT JOIN capture_policy AS policy
    ON policy.workspace_id = account.workspace_id AND policy.account_id = account.id
WHERE account.workspace_id = $workspace AND account.id = $account;
SELECT chat.id, chat.name, chat.selected, source.peer_kind, source.peer_id
FROM chats AS chat LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id
    AND source.account_id = chat.account_id AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id > $after
    AND ($search = '' OR instr(lower(chat.name), lower($search)) > 0)
ORDER BY chat.id LIMIT 101;
ROLLBACK;

-- ReadTelegramLivePlan
SELECT owner.generation, owner.policy_revision, owner.control_revision, EXISTS (
    SELECT 1 FROM live_capture_interest AS selected JOIN chats AS chat
        ON chat.workspace_id = selected.workspace_id AND chat.account_id = selected.account_id AND chat.id = selected.chat_id
    WHERE selected.workspace_id = owner.workspace_id AND selected.account_id = owner.account_id AND chat.selected
), EXISTS (SELECT 1 FROM capture_policy AS policy WHERE policy.workspace_id = owner.workspace_id
    AND policy.account_id = owner.account_id AND policy.desired_revision <> policy.applied_revision),
(SELECT json_group_array(source.peer_id ORDER BY source.peer_id) FROM live_capture_interest AS selected
    JOIN chat_source AS source ON source.workspace_id = selected.workspace_id AND source.account_id = selected.account_id
        AND source.chat_id = selected.chat_id
    JOIN chats AS chat ON chat.workspace_id = source.workspace_id AND chat.account_id = source.account_id AND chat.id = source.chat_id
    WHERE selected.workspace_id = owner.workspace_id AND selected.account_id = owner.account_id AND chat.selected
        AND source.peer_kind = 3)
FROM work_account AS owner WHERE owner.workspace_id = $workspace AND owner.account_id = $account
    AND owner.source_enabled AND NOT owner.paused;

-- TryApplyTelegramPolicy
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
UPDATE capture_policy SET applied_revision = $revision WHERE workspace_id = $workspace AND account_id = $account
    AND desired_revision = $revision AND applied_revision <> $revision;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- CommitLive
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT live_receipt FROM capture_batch
WHERE workspace_id = $workspace AND account_id = $account AND delivery = $delivery;
SELECT receipt FROM capture_live WHERE workspace_id = $workspace AND account_id = $account;
INSERT INTO capture_batch
    (workspace_id, account_id, origin, generation, policy_revision, observed_at, delivery, live_receipt)
VALUES ($workspace, $account, $origin, $generation, $policy, $observed, $delivery, $receipt)
RETURNING id;
SELECT source.chat_id FROM chat_source AS source
JOIN live_capture_interest AS selected USING (workspace_id, account_id, chat_id)
JOIN chats AS chat ON chat.workspace_id = source.workspace_id AND chat.account_id = source.account_id
    AND chat.id = source.chat_id
WHERE source.workspace_id = $workspace AND source.account_id = $account
    AND source.peer_kind = $kind AND source.peer_id = $peer AND chat.selected;
INSERT INTO capture_input
    (workspace_id, account_id, batch_id, ordinal, outcome, peer_kind, peer_id, message_id, unresolved)
VALUES ($workspace, $account, $batch, $ordinal, $outcome, $kind, $peer, $message, $unresolved);
SELECT id FROM captured_observation
WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
    AND message_id = $message AND stream_kind = $kind AND stream_id = $stream
    AND pts = $pts AND source_identity = $identity
ORDER BY id LIMIT 1;
SELECT observation.stream_id, observation.pts, observation.deleted
FROM current_message AS current JOIN captured_observation AS observation ON current.observation_id = observation.id
WHERE current.workspace_id = $workspace AND current.account_id = $account
    AND current.chat_id = $chat AND current.message_id = $message;
INSERT INTO captured_observation (workspace_id, account_id, chat_id, message_id, batch_id, ordinal,
    disposition, deleted, body, sent_at, edited_at, sender_kind, sender_id, sender_display,
    stream_kind, stream_id, pts, source_identity, outgoing, reply_to)
VALUES ($workspace, $account, $chat, $message, $batch, $ordinal,
    $projection, $deleted, $body, $sent, $edited, $senderKind, $sender, $display,
    $kind, $stream, $pts, $identity, $outgoing, $reply)
RETURNING id;
INSERT INTO current_message (workspace_id, account_id, chat_id, message_id, observation_id)
VALUES ($workspace, $account, $chat, $message, $observation)
ON CONFLICT (workspace_id, account_id, chat_id, message_id)
DO UPDATE SET observation_id = excluded.observation_id;
INSERT INTO captured_media
    (observation_id, ordinal, kind, source_id, mime, filename, size, protected_locator, protected_metadata)
VALUES ($observation, $ordinal, $kind, $source, $mime, $filename, $size, $locator, $metadata)
RETURNING id;
INSERT INTO archive_jobs (workspace_id, account_id, kind, target, parameters_version)
VALUES ($workspace, $account, $kind, $target, 1)
ON CONFLICT (workspace_id, account_id, kind, target, parameters_version) DO NOTHING
RETURNING id;
INSERT INTO work_chat (job_id, workspace_id, account_id, chat_id)
SELECT id, $workspace, $account, $chat FROM archive_jobs
WHERE workspace_id = $workspace AND account_id = $account
    AND kind = $kind AND target = $target AND parameters_version = 1
ON CONFLICT (job_id) DO NOTHING;
SELECT connection = 2 FROM capture_live WHERE workspace_id = $workspace AND account_id = $account;
INSERT INTO capture_live (workspace_id, account_id, receipt, position, protected_peers, connection, last_observed_at)
VALUES ($workspace, $account, $receipt, COALESCE($position, X''), COALESCE($peers, X''), 2, $observed)
ON CONFLICT (workspace_id, account_id) DO UPDATE
SET receipt = excluded.receipt, position = COALESCE($position, capture_live.position),
    protected_peers = COALESCE($peers, capture_live.protected_peers),
    connection = excluded.connection, last_observed_at = excluded.last_observed_at;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- CommitLiveReplay
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT live_receipt FROM capture_batch
WHERE workspace_id = $workspace AND account_id = $account AND delivery = $delivery;
ROLLBACK;

-- ReadLiveResume
SELECT receipt, position, protected_peers, connection = 2 FROM capture_live
WHERE workspace_id = $workspace AND account_id = $account;

-- ReadTelegramCaptureHealth
SELECT live.connection, EXISTS (SELECT 1 FROM capture_coverage AS coverage
    WHERE coverage.workspace_id = live.workspace_id AND coverage.account_id = live.account_id AND coverage.reason IN (2, 3))
FROM capture_live AS live
WHERE live.workspace_id = $workspace AND live.account_id = $account
    AND EXISTS (SELECT 1 FROM live_capture_interest AS selected WHERE selected.workspace_id = live.workspace_id
        AND selected.account_id = live.account_id);

-- MarkTelegramCaptureInterrupted
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
INSERT INTO capture_live (workspace_id, account_id, connection) VALUES ($workspace, $account, 3)
ON CONFLICT (workspace_id, account_id) DO UPDATE SET connection = 3 WHERE capture_live.connection <> 3;
INSERT INTO capture_coverage (workspace_id, account_id, reason, observed_at, batch_id)
VALUES ($workspace, $account, $reason, $observed, $batch);
SELECT selected.chat_id FROM live_capture_interest AS selected
WHERE selected.workspace_id = $workspace AND selected.account_id = $account
    AND NOT EXISTS (
        SELECT 1 FROM work_chat AS bound JOIN archive_jobs AS job ON job.id = bound.job_id
        WHERE bound.workspace_id = selected.workspace_id AND bound.account_id = selected.account_id
            AND bound.chat_id = selected.chat_id AND job.kind = 2 AND job.status BETWEEN 1 AND 5
    );
INSERT INTO archive_jobs (workspace_id, account_id, kind, target, parameters_version)
VALUES ($workspace, $account, $kind, $target, 1)
ON CONFLICT (workspace_id, account_id, kind, target, parameters_version) DO NOTHING
RETURNING id;
INSERT INTO work_chat (job_id, workspace_id, account_id, chat_id)
SELECT id, $workspace, $account, $chat FROM archive_jobs
WHERE workspace_id = $workspace AND account_id = $account
    AND kind = $kind AND target = $target AND parameters_version = 1
ON CONFLICT (job_id) DO NOTHING;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- ScheduleTelegramReconciliation
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT selected.chat_id FROM live_capture_interest AS selected
WHERE selected.workspace_id = $workspace AND selected.account_id = $account
    AND NOT EXISTS (
        SELECT 1 FROM work_chat AS bound JOIN archive_jobs AS job ON job.id = bound.job_id
        WHERE bound.workspace_id = selected.workspace_id AND bound.account_id = selected.account_id
            AND bound.chat_id = selected.chat_id AND job.kind = 2 AND job.status BETWEEN 1 AND 5
    );
COMMIT;

-- ReadReaderAccounts
BEGIN;
SELECT id, name FROM accounts WHERE workspace_id = $workspace ORDER BY name COLLATE NOCASE, id;
ROLLBACK;

-- ReadReaderRoster
BEGIN;
SELECT 1 FROM accounts WHERE workspace_id = $workspace AND id = $account;
WITH visible AS (
    SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind,
        (SELECT CASE WHEN current.deleted THEN 'Deleted in Telegram' ELSE substr(current.body, 1, 140) END
         FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
         AND current.account_id = chat.account_id AND current.chat_id = chat.id
         ORDER BY current.message_id DESC LIMIT 1) AS preview,
        (SELECT MAX(current.sent_at) FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
         AND current.account_id = chat.account_id AND current.chat_id = chat.id) AS source_time
    FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
    WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND (
        chat.selected OR source.chat_id IS NULL OR EXISTS (
            SELECT 1 FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
            AND current.account_id = chat.account_id AND current.chat_id = chat.id))
)
SELECT * FROM visible WHERE $time IS NULL OR (COALESCE(source_time, 0), id) < ($time, $chat)
ORDER BY COALESCE(source_time, 0) DESC, id DESC LIMIT $limit;
ROLLBACK;

-- ReadReaderSnapshot
BEGIN;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND (source.chat_id IS NULL OR chat.selected OR EXISTS (
    SELECT 1 FROM reader_current AS message WHERE message.workspace_id = chat.workspace_id
    AND message.account_id = chat.account_id AND message.chat_id = chat.id))
ORDER BY chat.name COLLATE NOCASE, chat.account_id, chat.id LIMIT 200;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat;
SELECT migration.predecessor, predecessor.name, migration.successor, successor.name, migration.status
FROM capture_migration AS migration
JOIN chats AS predecessor ON predecessor.workspace_id = migration.workspace_id
    AND predecessor.account_id = migration.account_id AND predecessor.id = migration.predecessor
LEFT JOIN chats AS successor ON successor.workspace_id = migration.workspace_id
    AND successor.account_id = migration.account_id AND successor.id = migration.successor
WHERE migration.workspace_id = $workspace AND migration.account_id = $account
    AND (migration.predecessor = $chat OR migration.successor = $chat)
ORDER BY migration.verified_batch IS NULL, migration.first_batch LIMIT 2;
SELECT id, body, chat_id FROM (
    SELECT id, body, id AS source_order, chat_id FROM message_observations
    WHERE workspace_id = $workspace AND account_id = $account AND chat_id IN ($chat, $related)
    UNION ALL
    SELECT -observation.id,
        CASE WHEN observation.deleted THEN 'Deleted in Telegram' ELSE COALESCE(observation.body, '') END,
        current.message_id, current.chat_id
    FROM current_message AS current
    JOIN captured_observation AS observation ON observation.id = current.observation_id
    WHERE current.workspace_id = $workspace AND current.account_id = $account AND current.chat_id IN ($chat, $related)
)
ORDER BY CASE WHEN chat_id = $predecessor THEN 0 ELSE 1 END DESC, source_order DESC LIMIT 100;
SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = $workspace;
ROLLBACK;

-- ReadReaderTimeline
BEGIN;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat;
SELECT migration.predecessor, predecessor.name, migration.successor, successor.name, migration.status
FROM capture_migration AS migration
JOIN chats AS predecessor ON predecessor.workspace_id = migration.workspace_id
    AND predecessor.account_id = migration.account_id AND predecessor.id = migration.predecessor
LEFT JOIN chats AS successor ON successor.workspace_id = migration.workspace_id
    AND successor.account_id = migration.account_id AND successor.id = migration.successor
WHERE migration.workspace_id = $workspace AND migration.account_id = $account
    AND (migration.predecessor = $chat OR migration.successor = $chat)
ORDER BY migration.verified_batch IS NULL, migration.first_batch LIMIT 2;
-- Executed 3 times
WITH conversation AS (
    SELECT current.*, CASE WHEN chat_id = $predecessor THEN 0 ELSE 1 END AS segment,
        CASE WHEN observation > 0 THEN (SELECT count(*) FROM captured_observation AS revision
          WHERE revision.workspace_id = current.workspace_id AND revision.account_id = current.account_id
            AND revision.chat_id = current.chat_id AND revision.message_id = current.message_id)
        ELSE (SELECT count(*) FROM message_observations AS revision
          WHERE revision.workspace_id = current.workspace_id AND revision.account_id = current.account_id
            AND revision.chat_id = current.chat_id AND revision.message_id = current.message_id) END AS versions
    FROM reader_current AS current
    WHERE workspace_id = $workspace AND account_id = $account AND chat_id IN ($chat, $related)
)
SELECT chat_id, message_id, observation, body, sent_at, edited_at, observed_at, sender_display, outgoing, reply_to, deleted, versions
FROM conversation WHERE $segment IS NULL OR (segment, message_id) < ($segment, $message)
ORDER BY segment DESC, message_id DESC LIMIT $limit;
-- Executed 48 times
SELECT media.id, media.filename, original.safe_type, original.phase, COALESCE(original.damaged, 0),
    job.status, media.protected_locator IS NOT NULL, COALESCE(owner.source_enabled, 0), COALESCE(owner.paused, 0), chat.selected
FROM captured_media AS media JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN chats AS chat ON chat.workspace_id = observation.workspace_id AND chat.account_id = observation.account_id
    AND chat.id = observation.chat_id
LEFT JOIN retained_original AS original ON original.media_id = media.id
LEFT JOIN archive_jobs AS job ON job.workspace_id = observation.workspace_id AND job.account_id = observation.account_id
    AND job.kind = 3 AND job.target = 'media:' || media.id
LEFT JOIN work_account AS owner ON owner.workspace_id = observation.workspace_id AND owner.account_id = observation.account_id
WHERE media.observation_id = $observation AND observation.workspace_id = $workspace AND observation.account_id = $account
ORDER BY media.ordinal LIMIT 256;
ROLLBACK;

-- ReadReaderHistory
BEGIN;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat;
WITH observations AS (
    SELECT observation.id, observation.body, observation.sent_at, observation.edited_at,
        batch.observed_at, observation.sender_display, batch.origin, observation.disposition, observation.deleted,
        1 AS segment, observation.id AS position
    FROM captured_observation AS observation JOIN capture_batch AS batch ON batch.id = observation.batch_id
    WHERE observation.workspace_id = $workspace AND observation.account_id = $account AND observation.chat_id = $chat
        AND observation.message_id = $message
    UNION ALL
    SELECT -id, body, NULL, NULL, NULL, NULL, 0, 1, 0, 0, id
    FROM message_observations WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
        AND message_id = $message
)
SELECT id, body, sent_at, edited_at, observed_at, sender_display, origin, disposition, deleted
FROM observations WHERE ($segment IS NULL OR (segment, position) > ($segment, $position))
    AND ($observation IS NULL OR (id = $observation AND disposition = 1 AND NOT deleted))
ORDER BY segment, position LIMIT $limit;
SELECT media.id, media.filename, original.safe_type, original.phase, COALESCE(original.damaged, 0),
    job.status, media.protected_locator IS NOT NULL, COALESCE(owner.source_enabled, 0), COALESCE(owner.paused, 0), chat.selected
FROM captured_media AS media JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN chats AS chat ON chat.workspace_id = observation.workspace_id AND chat.account_id = observation.account_id
    AND chat.id = observation.chat_id
LEFT JOIN retained_original AS original ON original.media_id = media.id
LEFT JOIN archive_jobs AS job ON job.workspace_id = observation.workspace_id AND job.account_id = observation.account_id
    AND job.kind = 3 AND job.target = 'media:' || media.id
LEFT JOIN work_account AS owner ON owner.workspace_id = observation.workspace_id AND owner.account_id = observation.account_id
WHERE media.observation_id = $observation AND observation.workspace_id = $workspace AND observation.account_id = $account
ORDER BY media.ordinal LIMIT 256;
ROLLBACK;

-- ReadRetainedObservation
BEGIN;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat;
SELECT observation FROM reader_index_source
WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat AND message_id = $message
    AND deleted AND body IS NOT NULL;
ROLLBACK;

-- ReadSharedMedia
BEGIN;
SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
FROM chats AS chat
JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
    AND source.chat_id = chat.id
WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat;
SELECT migration.predecessor, predecessor.name, migration.successor, successor.name, migration.status
FROM capture_migration AS migration
JOIN chats AS predecessor ON predecessor.workspace_id = migration.workspace_id
    AND predecessor.account_id = migration.account_id AND predecessor.id = migration.predecessor
LEFT JOIN chats AS successor ON successor.workspace_id = migration.workspace_id
    AND successor.account_id = migration.account_id AND successor.id = migration.successor
WHERE migration.workspace_id = $workspace AND migration.account_id = $account
    AND (migration.predecessor = $chat OR migration.successor = $chat)
ORDER BY migration.verified_batch IS NULL, migration.first_batch LIMIT 2;
SELECT current.chat_id, current.message_id, current.observation
FROM reader_current AS current
WHERE current.workspace_id = $workspace AND current.account_id = $account AND current.chat_id IN ($chat, $related)
    AND ($after IS NULL OR current.observation < $after)
    AND EXISTS (SELECT 1 FROM captured_media AS media WHERE media.observation_id = current.observation)
ORDER BY current.observation DESC LIMIT $limit;
SELECT media.id, media.filename, original.safe_type, original.phase, COALESCE(original.damaged, 0),
    job.status, media.protected_locator IS NOT NULL, COALESCE(owner.source_enabled, 0), COALESCE(owner.paused, 0), chat.selected
FROM captured_media AS media JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN chats AS chat ON chat.workspace_id = observation.workspace_id AND chat.account_id = observation.account_id
    AND chat.id = observation.chat_id
LEFT JOIN retained_original AS original ON original.media_id = media.id
LEFT JOIN archive_jobs AS job ON job.workspace_id = observation.workspace_id AND job.account_id = observation.account_id
    AND job.kind = 3 AND job.target = 'media:' || media.id
LEFT JOIN work_account AS owner ON owner.workspace_id = observation.workspace_id AND owner.account_id = observation.account_id
WHERE media.observation_id = $observation AND observation.workspace_id = $workspace AND observation.account_id = $account
ORDER BY media.ordinal LIMIT 256;
ROLLBACK;

-- SearchReader
BEGIN;
SELECT 1 FROM accounts WHERE workspace_id = $workspace AND id = $account;
SELECT k, v FROM 'main'.'reader_message_fts_config';
SELECT count(*) FROM reader_message_fts
JOIN reader_documents AS document ON document.id = reader_message_fts.rowid
JOIN chats AS chat ON chat.workspace_id = document.workspace_id AND chat.account_id = document.account_id
    AND chat.id = document.chat_id
WHERE reader_message_fts MATCH $search AND document.workspace_id = $workspace AND document.account_id = $account
    AND ($chat IS NULL OR document.chat_id = $chat);
SELECT document.id, document.chat_id, document.message_id, document.observation, chat.name,
    snippet(reader_message_fts, 0, '', '', ' … ', 16), document.sent_at, document.deleted
FROM reader_message_fts
JOIN reader_documents AS document ON document.id = reader_message_fts.rowid
JOIN chats AS chat ON chat.workspace_id = document.workspace_id AND chat.account_id = document.account_id
    AND chat.id = document.chat_id
WHERE reader_message_fts MATCH $search AND document.workspace_id = $workspace AND document.account_id = $account
    AND ($chat IS NULL OR document.chat_id = $chat)
    AND ($after IS NULL OR document.id < $after)
ORDER BY document.id DESC LIMIT $limit;
SELECT k, v FROM 'main'.'reader_chat_fts_config';
SELECT count(*) FROM reader_chat_fts JOIN chats AS chat ON chat.rowid = reader_chat_fts.rowid
WHERE reader_chat_fts MATCH $search AND chat.workspace_id = $workspace AND chat.account_id = $account
    AND ($chat IS NULL OR chat.id = $chat) AND (chat.selected OR EXISTS (
        SELECT 1 FROM reader_documents AS document WHERE document.workspace_id = chat.workspace_id
        AND document.account_id = chat.account_id AND document.chat_id = chat.id));
SELECT chat.id, chat.name FROM reader_chat_fts JOIN chats AS chat ON chat.rowid = reader_chat_fts.rowid
WHERE reader_chat_fts MATCH $search AND chat.workspace_id = $workspace AND chat.account_id = $account
    AND ($chat IS NULL OR chat.id = $chat) AND (chat.selected OR EXISTS (
        SELECT 1 FROM reader_documents AS document WHERE document.workspace_id = chat.workspace_id
        AND document.account_id = chat.account_id AND document.chat_id = chat.id))
    AND ($after IS NULL OR chat.id > $after)
ORDER BY chat.id LIMIT $limit;
ROLLBACK;

-- ReadReaderPreferences
BEGIN;
SELECT account.id, chat.id, preference.theme, preference.theme_revision,
    (preference.last_account IS NOT NULL AND account.id IS NULL)
    OR (preference.last_chat IS NOT NULL AND chat.id IS NULL)
FROM reader_preferences AS preference
LEFT JOIN accounts AS account ON account.workspace_id = preference.workspace_id AND account.id = preference.last_account
LEFT JOIN chats AS chat ON chat.workspace_id = preference.workspace_id AND chat.account_id = account.id
    AND chat.id = preference.last_chat
WHERE preference.workspace_id = $workspace;
ROLLBACK;

-- SaveReaderPreferences
BEGIN IMMEDIATE;
INSERT OR IGNORE INTO reader_preferences (workspace_id) VALUES ($workspace);
UPDATE reader_preferences SET theme = $theme, theme_revision = theme_revision + 1
WHERE workspace_id = $workspace AND theme_revision = $expected;
SELECT account.id, chat.id, preference.theme, preference.theme_revision,
    (preference.last_account IS NOT NULL AND account.id IS NULL)
    OR (preference.last_chat IS NOT NULL AND chat.id IS NULL)
FROM reader_preferences AS preference
LEFT JOIN accounts AS account ON account.workspace_id = preference.workspace_id AND account.id = preference.last_account
LEFT JOIN chats AS chat ON chat.workspace_id = preference.workspace_id AND chat.account_id = account.id
    AND chat.id = preference.last_chat
WHERE preference.workspace_id = $workspace;
COMMIT;

-- ReadArchiveCursor
BEGIN;
SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = $workspace;
ROLLBACK;

-- ReadArchiveReplay
BEGIN IMMEDIATE;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;
BEGIN;
SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = $workspace;
SELECT id, account_id, resource FROM browser_notifications
WHERE workspace_id = $workspace AND id > $after ORDER BY id LIMIT $limit;
ROLLBACK;

-- MaintainBrowserReplay
BEGIN IMMEDIATE;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- ReadRuntime
PRAGMA compile_options;
SELECT sqlite_version();
PRAGMA journal_mode;
PRAGMA synchronous;
PRAGMA foreign_keys;
SELECT sqlite_compileoption_used('ENABLE_FTS5');

-- IsMediaStoreInitialized
SELECT EXISTS(SELECT 1 FROM media_store_state WHERE id = 1);

-- MarkMediaStoreInitialized
INSERT INTO media_store_state (id) VALUES (1) ON CONFLICT(id) DO NOTHING;

-- TryClaimTelegramHistory
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT job.id, attempt.id, job.failures
FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 3, 4)
    AND job.status = 2 AND attempt.result IS NULL AND (attempt.process_epoch <> $epoch OR attempt.id <> $live)
LIMIT 100;
SELECT job.id, job.kind = 4, source.peer_kind, source.peer_id,
    COALESCE(page.next_before, 0), COALESCE(page.upper_bound, 0)
FROM archive_jobs AS job JOIN work_chat AS bound ON bound.job_id = job.id
    AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
    AND source.chat_id = bound.chat_id
LEFT JOIN history_page AS page ON page.job_id = job.id
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 4)
    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now
        OR job.status = 4 AND job.wait_reason IN (1, 2, 5) AND job.eligible_at <= $now)
    AND (SELECT count(*) FROM archive_jobs WHERE status = 2) < 2
    AND NOT EXISTS (SELECT 1 FROM archive_jobs AS running WHERE running.status = 2
        AND (running.workspace_id = $workspace AND running.account_id = $account OR running.kind = 4 AND job.kind = 4))
ORDER BY job.id LIMIT 1;
INSERT INTO work_attempt (job_id, process_epoch, generation, policy_revision, episode, expires_at)
SELECT id, $epoch, $generation, $policy, episode, $expires FROM archive_jobs WHERE id = $job
RETURNING id;
UPDATE archive_jobs SET status = 2, current_attempt = $attempt, wait_reason = NULL WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryCommitTelegramHistory
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT 1 FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
    AND source.chat_id = bound.chat_id
LEFT JOIN history_page AS page ON page.job_id = job.id
WHERE job.id = $job AND job.workspace_id = $workspace AND job.account_id = $account AND job.status = 2
    AND attempt.id = $attempt AND attempt.job_id = job.id AND attempt.process_epoch = $epoch
    AND attempt.generation = $generation AND attempt.policy_revision = $policy
    AND attempt.result IS NULL AND attempt.episode = job.episode
    AND source.peer_kind = $kind AND source.peer_id = $peer
    AND COALESCE(page.next_before, 0) = $before AND COALESCE(page.upper_bound, 0) = $bound;
INSERT INTO history_page (job_id, next_before, upper_bound) VALUES ($job, $before, $bound)
ON CONFLICT (job_id) DO UPDATE SET next_before = excluded.next_before, upper_bound = excluded.upper_bound;
UPDATE work_attempt SET result = CASE WHEN $complete THEN 1 ELSE 2 END WHERE id = $attempt;
UPDATE archive_jobs SET status = CASE WHEN $complete THEN 7 ELSE 1 END, current_attempt = NULL,
    progress = progress + CASE WHEN $complete THEN 0 ELSE 1 END, failures = 0, eligible_at = 0,
    episode = episode + CASE WHEN $complete THEN 0 ELSE 1 END WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- RetryTelegramHistory
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT 1 FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
    AND source.chat_id = bound.chat_id
LEFT JOIN history_page AS page ON page.job_id = job.id
WHERE job.id = $job AND job.workspace_id = $workspace AND job.account_id = $account AND job.status = 2
    AND attempt.id = $attempt AND attempt.job_id = job.id AND attempt.process_epoch = $epoch
    AND attempt.generation = $generation AND attempt.policy_revision = $policy
    AND attempt.result IS NULL AND attempt.episode = job.episode
    AND source.peer_kind = $kind AND source.peer_id = $peer
    AND COALESCE(page.next_before, 0) = $before AND COALESCE(page.upper_bound, 0) = $bound;
SELECT failures FROM archive_jobs WHERE id = $job;
UPDATE work_attempt SET result = $result WHERE id = $attempt;
UPDATE archive_jobs SET status = $status, current_attempt = NULL,
    failures = CASE WHEN $reason IS NULL THEN min(failures + 1, 5) ELSE failures END,
    wait_reason = $reason, eligible_at = $eligible WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- RecoverBulkWork
BEGIN IMMEDIATE;
SELECT job.id, attempt.id, job.failures
FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 3, 4)
    AND job.status = 2 AND attempt.result IS NULL AND (attempt.process_epoch <> $epoch OR attempt.id <> $live)
LIMIT 100;
COMMIT;

-- TryClaimMediaTransferPressure
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT job.id, attempt.id, job.failures
FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 3, 4)
    AND job.status = 2 AND attempt.result IS NULL AND (attempt.process_epoch <> $epoch OR attempt.id <> $live)
LIMIT 100;
SELECT job.id, media.id, source.peer_kind, source.peer_id, observation.message_id,
    media.kind, media.source_id, media.size, COALESCE(original.refreshed_locator, media.protected_locator),
    original.object_key, COALESCE(original.phase, 1), COALESCE(original.received, 0), original.manifest,
    job.wait_reason IN (3, 4), COALESCE(live.protected_peers, X''), COALESCE(original.checked, 0)
FROM archive_jobs AS job
JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
    AND source.chat_id = bound.chat_id
JOIN captured_media AS media ON media.id = CAST(substr(job.target, 7) AS INTEGER) AND job.target = 'media:' || media.id
JOIN captured_observation AS observation ON observation.id = media.observation_id AND observation.chat_id = bound.chat_id
    AND observation.workspace_id = job.workspace_id AND observation.account_id = job.account_id
LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.media_id = media.id
LEFT JOIN capture_live AS live ON live.workspace_id = job.workspace_id AND live.account_id = job.account_id
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind = 3
    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now
        OR job.status = 4 AND job.wait_reason IN (1, 2, 3, 4, 5) AND job.eligible_at <= $now)
    AND media.source_id IS NOT NULL AND media.protected_locator IS NOT NULL
    AND COALESCE(original.damaged, 0) = 0 AND COALESCE(original.phase, 1) < 5
    AND (SELECT count(*) FROM archive_jobs WHERE status = 2) < 2
    AND NOT EXISTS (SELECT 1 FROM archive_jobs AS running WHERE running.workspace_id = $workspace
        AND running.account_id = $account AND running.status = 2)
ORDER BY job.id LIMIT 1;
SELECT COALESCE(sum(reserved), 0) FROM retained_original WHERE job_id <> $job;
UPDATE archive_jobs SET status = 4, wait_reason = 3, eligible_at = $until WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- RecheckMediaStorage
BEGIN IMMEDIATE;
SELECT job.account_id, job.status = 4 AND job.wait_reason IN (3, 4) AND
    COALESCE(owner.source_enabled AND NOT owner.paused AND chat.selected, 0),
    captured.size, COALESCE(original.received, 0), COALESCE(original.phase, 1),
    (SELECT COALESCE(sum(reserved), 0) FROM retained_original WHERE job_id <> $job)
FROM archive_jobs AS job
LEFT JOIN work_account AS owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
LEFT JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
LEFT JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
    AND chat.id = bound.chat_id
LEFT JOIN retained_original AS original ON original.job_id = job.id
LEFT JOIN captured_media AS captured ON captured.id = CAST(substr(job.target, 7) AS INTEGER)
    AND job.target = 'media:' || captured.id
WHERE job.workspace_id = $workspace AND job.id = $job AND job.kind = 3;
UPDATE archive_jobs SET status = 1, wait_reason = NULL, eligible_at = 0 WHERE workspace_id = $workspace AND id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryClaimMediaTransfer
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT job.id, attempt.id, job.failures
FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 3, 4)
    AND job.status = 2 AND attempt.result IS NULL AND (attempt.process_epoch <> $epoch OR attempt.id <> $live)
LIMIT 100;
SELECT job.id, media.id, source.peer_kind, source.peer_id, observation.message_id,
    media.kind, media.source_id, media.size, COALESCE(original.refreshed_locator, media.protected_locator),
    original.object_key, COALESCE(original.phase, 1), COALESCE(original.received, 0), original.manifest,
    job.wait_reason IN (3, 4), COALESCE(live.protected_peers, X''), COALESCE(original.checked, 0)
FROM archive_jobs AS job
JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
    AND source.chat_id = bound.chat_id
JOIN captured_media AS media ON media.id = CAST(substr(job.target, 7) AS INTEGER) AND job.target = 'media:' || media.id
JOIN captured_observation AS observation ON observation.id = media.observation_id AND observation.chat_id = bound.chat_id
    AND observation.workspace_id = job.workspace_id AND observation.account_id = job.account_id
LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.media_id = media.id
LEFT JOIN capture_live AS live ON live.workspace_id = job.workspace_id AND live.account_id = job.account_id
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind = 3
    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now
        OR job.status = 4 AND job.wait_reason IN (1, 2, 3, 4, 5) AND job.eligible_at <= $now)
    AND media.source_id IS NOT NULL AND media.protected_locator IS NOT NULL
    AND COALESCE(original.damaged, 0) = 0 AND COALESCE(original.phase, 1) < 5
    AND (SELECT count(*) FROM archive_jobs WHERE status = 2) < 2
    AND NOT EXISTS (SELECT 1 FROM archive_jobs AS running WHERE running.workspace_id = $workspace
        AND running.account_id = $account AND running.status = 2)
ORDER BY job.id LIMIT 1;
SELECT COALESCE(sum(reserved), 0) FROM retained_original WHERE job_id <> $job;
INSERT INTO retained_original (media_id, job_id, object_key, manifest, reserved)
VALUES ($media, $job, $key, zeroblob(32), $reserve)
ON CONFLICT (media_id) DO UPDATE SET reserved = excluded.reserved;
INSERT INTO work_attempt (job_id, process_epoch, generation, policy_revision, episode, expires_at)
SELECT id, $epoch, $generation, $policy, episode, $expires FROM archive_jobs WHERE id = $job
RETURNING id;
UPDATE archive_jobs SET status = 2, current_attempt = $attempt, wait_reason = NULL WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- DeferMediaTransfer
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT 1 FROM archive_jobs AS job JOIN retained_original AS media ON media.job_id = job.id
JOIN work_attempt AS attempt ON attempt.job_id = job.id AND attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.id = $job AND job.kind = 3 AND job.status = 2
    AND media.media_id = $media AND media.received = $length AND media.manifest = $manifest AND media.phase = $phase
    AND media.object_key = $key AND media.checked = $checked AND NOT media.damaged
    AND attempt.id = $attempt AND attempt.result IS NULL AND attempt.episode = job.episode
    AND attempt.process_epoch = $epoch AND attempt.generation = $generation AND attempt.policy_revision = $policy;
SELECT failures FROM archive_jobs WHERE id = $job;
UPDATE retained_original SET reserved = 0 WHERE media_id = $media;
UPDATE work_attempt SET result = $result WHERE id = $attempt;
UPDATE archive_jobs SET status = $status, wait_reason = $reason, failures = $failures,
    eligible_at = $eligible, current_attempt = NULL WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- RetryJob
BEGIN IMMEDIATE;
SELECT job.account_id, job.status IN (5, 6) AND COALESCE(job.wait_reason, 0) <> 7 AND
    (job.kind = 1 OR EXISTS (
        SELECT 1 FROM work_account AS owner JOIN work_chat AS bound ON bound.job_id = job.id
            AND bound.workspace_id = owner.workspace_id AND bound.account_id = owner.account_id
        JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
            AND chat.id = bound.chat_id
        WHERE owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
            AND owner.source_enabled AND NOT owner.paused AND chat.selected
    ))
FROM archive_jobs AS job WHERE job.workspace_id = $workspace AND job.id = $job;
UPDATE archive_jobs SET status = 1, failures = 0, episode = episode + 1,
    wait_reason = NULL, eligible_at = 0, current_attempt = NULL
WHERE workspace_id = $workspace AND id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- SuspendBulkWork
BEGIN IMMEDIATE;
UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account AND status = 2
);
UPDATE archive_jobs SET status = 1, current_attempt = NULL
WHERE workspace_id = $workspace AND account_id = $account AND status = 2;
UPDATE retained_original SET reserved = 0 WHERE reserved > 0 AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account
);
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryCommitMediaChunk
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT 1 FROM archive_jobs AS job JOIN retained_original AS media ON media.job_id = job.id
JOIN work_attempt AS attempt ON attempt.job_id = job.id AND attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.id = $job AND job.kind = 3 AND job.status = 2
    AND media.media_id = $media AND media.received = $length AND media.manifest = $manifest AND media.phase = $phase
    AND media.object_key = $key AND media.checked = $checked AND NOT media.damaged
    AND attempt.id = $attempt AND attempt.result IS NULL AND attempt.episode = job.episode
    AND attempt.process_epoch = $epoch AND attempt.generation = $generation AND attempt.policy_revision = $policy;
INSERT INTO retained_chunk (media_id, offset, len, digest) VALUES ($media, $at, $length, $digest);
UPDATE retained_original SET received = $length, checked = 0, manifest = $digest, reserved = 0,
    phase = CASE WHEN $complete THEN 2 ELSE 1 END, refreshed_locator = $reference,
    safe_type = COALESCE(safe_type, $preview) WHERE media_id = $media;
UPDATE work_attempt SET result = 2 WHERE id = $attempt;
UPDATE archive_jobs SET status = 1, progress = $length, current_attempt = NULL, failures = 0, eligible_at = 0,
    episode = episode + 1 WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryCommitMediaVerification
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
SELECT 1 FROM archive_jobs AS job JOIN retained_original AS media ON media.job_id = job.id
JOIN work_attempt AS attempt ON attempt.job_id = job.id AND attempt.id = job.current_attempt
WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.id = $job AND job.kind = 3 AND job.status = 2
    AND media.media_id = $media AND media.received = $length AND media.manifest = $manifest AND media.phase = $phase
    AND media.object_key = $key AND media.checked = $checked AND NOT media.damaged
    AND attempt.id = $attempt AND attempt.result IS NULL AND attempt.episode = job.episode
    AND attempt.process_epoch = $epoch AND attempt.generation = $generation AND attempt.policy_revision = $policy;
UPDATE retained_original SET phase = $phase, checked = $checked WHERE media_id = $media;
UPDATE work_attempt SET result = 2 WHERE id = $attempt;
UPDATE archive_jobs SET status = 1, current_attempt = NULL, failures = 0, eligible_at = 0,
    episode = episode + 1 WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TryCommitMediaVerificationPublish
BEGIN IMMEDIATE;
SELECT original.phase
FROM retained_original AS original
JOIN captured_media AS media ON media.id = original.media_id
JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN archive_jobs AS job ON job.id = original.job_id AND job.workspace_id = observation.workspace_id
    AND job.account_id = observation.account_id
JOIN work_attempt AS attempt ON attempt.job_id = job.id
WHERE original.media_id = $media AND original.object_key = $key AND original.received = $length
    AND original.manifest = $digest AND NOT original.damaged
    AND job.id = $job AND job.kind = 3 AND job.workspace_id = $workspace AND job.account_id = $account
    AND attempt.id = $attempt AND attempt.process_epoch = $epoch
    AND attempt.generation = $generation AND attempt.policy_revision = $policy
    AND (
        (original.phase = 5 AND job.status = 7 AND attempt.result = 1)
        OR (
            original.phase IN (3, 4) AND job.status = 2 AND job.current_attempt = attempt.id
            AND job.episode = attempt.episode AND attempt.result IS NULL
            AND (CASE WHEN $checked IS NULL THEN $epoch <> $bulk_epoch AND attempt.expires_at > unixepoch()
                ELSE $epoch = $bulk_epoch AND $live AND original.phase = 4 AND original.checked = $checked END)
            AND EXISTS (
                SELECT 1 FROM work_account AS control
                JOIN chats AS chat ON chat.workspace_id = control.workspace_id AND chat.account_id = control.account_id
                WHERE control.workspace_id = job.workspace_id AND control.account_id = job.account_id
                    AND control.generation = $generation AND control.policy_revision = $policy
                    AND control.control_revision = $control AND control.source_enabled AND NOT control.paused
                    AND chat.id = observation.chat_id AND chat.selected
            )
        )
    );
UPDATE retained_original SET phase = 5, checked = received WHERE media_id = $media;
UPDATE work_attempt SET result = 1 WHERE id = $attempt;
UPDATE archive_jobs SET status = 7, progress = $length, failures = 0, wait_reason = NULL,
    eligible_at = 0, current_attempt = NULL WHERE id = $job;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- FindAvailableOriginal
BEGIN;
SELECT transfer.object_key, transfer.received, transfer.manifest
FROM retained_original AS transfer
JOIN captured_media AS media ON media.id = transfer.media_id
JOIN captured_observation AS observation ON observation.id = media.observation_id
WHERE transfer.media_id = $media AND transfer.phase = 5 AND NOT transfer.damaged
    AND observation.workspace_id = $workspace AND observation.account_id = $account;
SELECT offset, len, digest FROM retained_chunk WHERE media_id = $media ORDER BY offset;
ROLLBACK;

-- TryAttachPublishedOriginal
BEGIN IMMEDIATE;
SELECT original.phase
FROM retained_original AS original
JOIN captured_media AS media ON media.id = original.media_id
JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN archive_jobs AS job ON job.id = original.job_id AND job.workspace_id = observation.workspace_id
    AND job.account_id = observation.account_id
JOIN work_attempt AS attempt ON attempt.job_id = job.id
WHERE original.media_id = $media AND original.object_key = $key AND original.received = $length
    AND original.manifest = $digest AND NOT original.damaged
    AND job.id = $job AND job.kind = 3 AND job.workspace_id = $workspace AND job.account_id = $account
    AND attempt.id = $attempt AND attempt.process_epoch = $epoch
    AND attempt.generation = $generation AND attempt.policy_revision = $policy
    AND (
        (original.phase = 5 AND job.status = 7 AND attempt.result = 1)
        OR (
            original.phase IN (3, 4) AND job.status = 2 AND job.current_attempt = attempt.id
            AND job.episode = attempt.episode AND attempt.result IS NULL
            AND (CASE WHEN $checked IS NULL THEN $epoch <> $bulk_epoch AND attempt.expires_at > unixepoch()
                ELSE $epoch = $bulk_epoch AND $live AND original.phase = 4 AND original.checked = $checked END)
            AND EXISTS (
                SELECT 1 FROM work_account AS control
                JOIN chats AS chat ON chat.workspace_id = control.workspace_id AND chat.account_id = control.account_id
                WHERE control.workspace_id = job.workspace_id AND control.account_id = job.account_id
                    AND control.generation = $generation AND control.policy_revision = $policy
                    AND control.control_revision = $control AND control.source_enabled AND NOT control.paused
                    AND chat.id = observation.chat_id AND chat.selected
            )
        )
    );
ROLLBACK;

-- ReadReaderOriginal
BEGIN;
SELECT original.object_key, original.received, original.manifest, original.safe_type, media.filename
FROM retained_original AS original
JOIN captured_media AS media ON media.id = original.media_id
JOIN captured_observation AS observation ON observation.id = media.observation_id
WHERE original.media_id = $media AND original.phase = 5 AND NOT original.damaged
AND observation.workspace_id = $workspace AND observation.account_id = $account;
ROLLBACK;

-- ReadReaderOriginalChunk
BEGIN;
SELECT chunk.offset, chunk.len, chunk.digest
FROM retained_original AS original
JOIN captured_media AS media ON media.id = original.media_id
JOIN captured_observation AS observation ON observation.id = media.observation_id
JOIN retained_chunk AS chunk ON chunk.media_id = original.media_id
WHERE original.media_id = $media AND original.phase = 5 AND NOT original.damaged
AND observation.workspace_id = $workspace AND observation.account_id = $account
    AND original.object_key = $key AND original.manifest = $manifest AND chunk.offset <= $offset
ORDER BY chunk.offset DESC LIMIT 1;
ROLLBACK;

-- ReadArchiveJobs
BEGIN;
SELECT job.id, job.account_id, account.name, job.kind, job.status, job.wait_reason, job.progress, job.failures, job.eligible_at,
    COALESCE(owner.paused, 0), COALESCE(owner.source_enabled, 0), COALESCE(chat.selected, 1),
    original.media_id, original.safe_type
FROM archive_jobs AS job
JOIN accounts AS account ON account.workspace_id = job.workspace_id AND account.id = job.account_id
LEFT JOIN work_account AS owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
LEFT JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
LEFT JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id AND chat.id = bound.chat_id
LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.phase = 5 AND NOT original.damaged
WHERE job.workspace_id = $workspace AND job.id > $after AND ($account IS NULL OR job.account_id = $account)
ORDER BY job.id LIMIT 100;
ROLLBACK;

-- ReadWorkSnapshot
BEGIN;
SELECT job.id, job.account_id, account.name, job.kind, job.status, job.wait_reason, job.progress, job.failures, job.eligible_at,
    COALESCE(owner.paused, 0), COALESCE(owner.source_enabled, 0), COALESCE(chat.selected, 1),
    original.media_id, original.safe_type
FROM archive_jobs AS job
JOIN accounts AS account ON account.workspace_id = job.workspace_id AND account.id = job.account_id
LEFT JOIN work_account AS owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
LEFT JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
LEFT JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id AND chat.id = bound.chat_id
LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.phase = 5 AND NOT original.damaged
WHERE job.workspace_id = $workspace AND job.id > $after AND ($account IS NULL OR job.account_id = $account)
ORDER BY job.id LIMIT 100;
SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = $workspace;
ROLLBACK;

-- MarkOriginalDamaged
BEGIN IMMEDIATE;
UPDATE retained_original SET damaged = 1
WHERE media_id = $media AND phase = 5 AND NOT damaged AND job_id IN (
    SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account AND kind = 3
)
RETURNING job_id;
UPDATE archive_jobs SET status = 5, wait_reason = 7, eligible_at = 0, current_attempt = NULL
WHERE id = $job AND workspace_id = $workspace AND account_id = $account;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- TrySaveTelegramRegistration
BEGIN IMMEDIATE;
SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace;
SELECT EXISTS (
    SELECT 1 FROM telegram_accounts WHERE workspace_id = $workspace
    AND json_extract(authorization, '$.registration') IS NOT NULL
    AND json_extract(authorization, '$.phase.kind') <> 'disconnected'
);
INSERT INTO telegram_registration VALUES ($workspace, $revision)
ON CONFLICT (workspace_id) DO UPDATE SET credential_revision = excluded.credential_revision;
INSERT INTO browser_streams (workspace_id, epoch)
VALUES ($workspace, lower(hex(randomblob(16))))
ON CONFLICT(workspace_id) DO NOTHING;
INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
VALUES ($workspace, unixepoch(), $account, $resource);
UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
SELECT max(
    COALESCE((SELECT max(id) FROM browser_notifications
        WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
    COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
        ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
);
COMMIT;

-- RenewBulkClaimUntilAsync
BEGIN IMMEDIATE;
SELECT 1 FROM work_account
WHERE workspace_id = $workspace AND account_id = $account
    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
    AND source_enabled AND NOT paused;
UPDATE work_attempt SET expires_at = $expires
WHERE id = $attempt AND job_id = $job AND process_epoch = $epoch AND result IS NULL
    AND EXISTS (SELECT 1 FROM archive_jobs WHERE id = $job AND status = 2 AND current_attempt = $attempt);
COMMIT;

-- RequireFreshAuthorization
BEGIN IMMEDIATE;
SELECT authorization.workspace_id, authorization.account_id, authorization.authorization,
    COALESCE(control.generation, 0), COALESCE(control.source_enabled, 0)
FROM telegram_accounts AS authorization LEFT JOIN work_account AS control
    ON control.workspace_id = authorization.workspace_id AND control.account_id = authorization.account_id;
-- Executed 29 times
UPDATE telegram_accounts SET authorization = $record WHERE workspace_id = $workspace AND account_id = $account;
-- Executed 29 times
INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
VALUES ($workspace, $account, $generation, 0, 0, $paused)
ON CONFLICT (workspace_id, account_id) DO UPDATE SET generation = excluded.generation, source_enabled = 0,
    paused = excluded.paused, control_revision = work_account.control_revision + 1;
UPDATE work_account SET generation = generation + 1, control_revision = control_revision + 1,
    source_enabled = 0 WHERE source_enabled;
DELETE FROM telegram_registration;
UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
    SELECT job.id FROM archive_jobs AS job JOIN work_account AS control
        ON control.workspace_id = job.workspace_id AND control.account_id = job.account_id
    WHERE job.status = 2 AND NOT control.source_enabled
);
UPDATE archive_jobs AS job SET status = 1, current_attempt = NULL WHERE status = 2 AND EXISTS (
    SELECT 1 FROM work_account AS control WHERE control.workspace_id = job.workspace_id
        AND control.account_id = job.account_id AND NOT control.source_enabled
);
UPDATE capture_live SET connection = 3;
UPDATE browser_streams SET epoch = lower(hex(randomblob(16))), floor = high_water;
COMMIT;
