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
