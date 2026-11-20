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
