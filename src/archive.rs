use std::{
    path::PathBuf,
    sync::{Arc, Mutex},
    thread::JoinHandle,
    time::Duration,
};

use rusqlite::{Connection, OpenFlags, OptionalExtension, TransactionBehavior, params};
use serde::{Deserialize, Serialize};
use tokio::sync::{broadcast, mpsc, oneshot};

#[cfg(windows)]
mod authorization;
mod capture;
pub mod events;
mod media;
mod policy;
mod reader;
#[cfg(windows)]
pub(crate) mod recovery;
mod runtime;
pub use capture::migration::MigrationView;
pub use reader::{Roster, RosterCursor};
pub use runtime::SqliteRuntime;
#[cfg(all(test, windows))]
mod walkthrough_fixture;
mod work;

const SCHEMA_VERSION: i64 = 7;
const APPLICATION_ID: i64 = 0x5445_4c56;
const MAX_BATCH_ITEMS: usize = 64;
const MAX_MESSAGE_BYTES: usize = 16 * 1024;
const DATABASE: &str = "archive.sqlite3";

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct WorkspaceId(i64);

impl WorkspaceId {
    pub const LOCAL: Self = Self(1);
}

#[derive(Clone, Copy, Debug, Deserialize, Eq, Ord, PartialEq, PartialOrd, Serialize)]
#[serde(transparent)]
pub struct AccountId(pub i64);

#[derive(Clone, Copy, Debug, Deserialize, Eq, PartialEq, Serialize)]
#[serde(transparent)]
pub struct ChatId(pub i64);

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct ChatScope {
    pub account: AccountId,
    pub chat: ChatId,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct AccountScope {
    pub workspace: WorkspaceId,
    pub account: AccountId,
}

pub struct MessageInput {
    pub chat: ChatId,
    pub message_id: i64,
    pub text: String,
}

pub struct CaptureBatch {
    pub owner: AccountScope,
    pub previous: i64,
    pub position: i64,
    pub items: Vec<MessageInput>,
}

#[derive(Serialize)]
pub struct Chat {
    account: AccountId,
    account_name: String,
    chat: ChatId,
    name: String,
    selected: bool,
    desired_revision: i64,
    applied_revision: i64,
    peer_kind: Option<crate::policy::PeerKind>,
}

#[derive(Serialize)]
pub struct Message {
    #[serde(skip_serializing_if = "Option::is_none")]
    source_chat: Option<ChatId>,
    id: i64,
    text: String,
}

#[derive(Serialize)]
pub struct Snapshot {
    pub chats: Vec<Chat>,
    pub messages: Vec<Message>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub migration: Option<capture::migration::MigrationView>,
    pub cursor: events::Cursor,
}

#[derive(Debug, thiserror::Error)]
pub enum ArchiveError {
    #[error("archive is unavailable")]
    Sqlite(#[from] rusqlite::Error),
    #[error("archive I/O failed")]
    Io(#[from] std::io::Error),
    #[error("archive identity, format, or settings are unsupported")]
    UnsupportedArchive,
    #[error("archive is busy or stopped")]
    WriterUnavailable,
    #[error("chat was not found")]
    NotFound,
    #[error("invalid capture batch or checkpoint")]
    InvalidBatch,
    #[error("browser access expired")]
    AccessExpired,
    #[error("work input or publication is invalid")]
    InvalidWork,
    #[error("work authority expired or its input changed")]
    StaleWork,
    #[error("saved Telegram authorization state could not be read")]
    AuthorizationState,
    #[cfg(test)]
    #[error("injected failure before commit")]
    InjectedFailure,
}

type Result<T> = std::result::Result<T, ArchiveError>;
type Work = Box<dyn FnOnce(&mut Connection) + Send>;

#[cfg(test)]
#[tokio::test]
async fn stopping_intake_drains_an_admitted_transaction() {
    let directory = tempfile::tempdir().unwrap();
    let archive = Archive::open(directory.path().to_path_buf(), (), true, "a".repeat(32))
        .await
        .unwrap();
    let (entered, active) = oneshot::channel();
    let (finish, release) = std::sync::mpsc::channel();
    let producer = archive.clone();
    let admitted = tokio::spawn(async move {
        producer
            .execute_intake(move |db| {
                let transaction = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
                transaction.execute("INSERT INTO workspaces VALUES (2)", [])?;
                entered.send(()).unwrap();
                release.recv_timeout(Duration::from_secs(5)).unwrap();
                transaction.commit()?;
                Ok(())
            })
            .await
    });
    active.await.unwrap();
    archive.stop_intake();
    assert!(matches!(
        archive.execute_intake(|_| Ok(())).await,
        Err(ArchiveError::WriterUnavailable)
    ));
    let owner = archive.clone();
    let closing = tokio::task::spawn_blocking(move || owner.close());
    tokio::time::timeout(Duration::from_secs(3), async {
        while archive.writer.lock().unwrap().queue.is_some() {
            tokio::task::yield_now().await;
        }
    })
    .await
    .unwrap();
    assert!(!closing.is_finished());
    finish.send(()).unwrap();
    admitted.await.unwrap().unwrap();
    closing.await.unwrap().unwrap();

    let db = Connection::open_with_flags(
        directory.path().join(DATABASE),
        OpenFlags::SQLITE_OPEN_READ_ONLY,
    )
    .unwrap();
    let committed: i64 = db
        .query_row("SELECT id FROM workspaces WHERE id = 2", [], |row| {
            row.get(0)
        })
        .unwrap();
    assert_eq!(committed, 2);
}

struct Writer {
    queue: Option<mpsc::Sender<Work>>,
    thread: Option<JoinHandle<Result<()>>>,
    accepting_intake: bool,
}

#[derive(Clone)]
pub struct Archive {
    writer: Arc<Mutex<Writer>>,
    notifications: broadcast::Sender<()>,
    identity: std::sync::Arc<str>,
    directory: std::sync::Arc<std::path::Path>,
    process_epoch: std::sync::Arc<str>,
}

impl Archive {
    pub async fn open(
        root: PathBuf,
        owner_lock: impl Send + 'static,
        initialize: bool,
        identity: String,
    ) -> Result<Self> {
        let (writer, mut queue) = mpsc::channel::<Work>(32);
        let (ready, opened) = oneshot::channel();
        let archive_identity: std::sync::Arc<str> = std::sync::Arc::from(identity.as_str());
        let mut epoch = [0; 16];
        getrandom::fill(&mut epoch).map_err(|_| ArchiveError::WriterUnavailable)?;
        let process_epoch: std::sync::Arc<str> = std::sync::Arc::from(hex::encode(epoch));
        let startup_epoch = std::sync::Arc::clone(&process_epoch);
        let directory = std::sync::Arc::from(root.clone());
        let thread = std::thread::Builder::new()
            .name("archive-writer".into())
            .spawn(move || {
                let mut connection =
                    match open_database(root, initialize, &identity).and_then(|mut connection| {
                        work::recover_on_start(&mut connection, &startup_epoch)?;
                        Ok(connection)
                    }) {
                        Ok(connection) => connection,
                        Err(error) => {
                            drop(owner_lock);
                            let _ = ready.send(Err(error));
                            return Ok(());
                        }
                    };
                if ready.send(Ok(())).is_ok() {
                    while let Some(operation) = queue.blocking_recv() {
                        operation(&mut connection);
                    }
                }
                let result = connection
                    .close()
                    .map_err(|(_, error)| ArchiveError::Sqlite(error));
                drop(owner_lock);
                result
            })?;
        opened
            .await
            .map_err(|_| ArchiveError::WriterUnavailable)??;
        let (notifications, _) = broadcast::channel(32);
        Ok(Self {
            writer: Arc::new(Mutex::new(Writer {
                queue: Some(writer),
                thread: Some(thread),
                accepting_intake: true,
            })),
            notifications,
            identity: archive_identity,
            directory,
            process_epoch,
        })
    }

    async fn execute<T: Send + 'static>(
        &self,
        operation: impl FnOnce(&mut Connection) -> Result<T> + Send + 'static,
    ) -> Result<T> {
        self.enqueue(false, operation).await
    }

    async fn execute_intake<T: Send + 'static>(
        &self,
        operation: impl FnOnce(&mut Connection) -> Result<T> + Send + 'static,
    ) -> Result<T> {
        self.enqueue(true, operation).await
    }

    async fn enqueue<T: Send + 'static>(
        &self,
        requires_intake: bool,
        operation: impl FnOnce(&mut Connection) -> Result<T> + Send + 'static,
    ) -> Result<T> {
        let (result, completed) = oneshot::channel();
        {
            let writer = self.writer.lock().expect("archive writer lock poisoned");
            if requires_intake && !writer.accepting_intake {
                return Err(ArchiveError::WriterUnavailable);
            }
            writer
                .queue
                .as_ref()
                .ok_or(ArchiveError::WriterUnavailable)?
                .try_send(Box::new(move |connection| {
                    let _ = result.send(operation(connection));
                }))
                .map_err(|_| ArchiveError::WriterUnavailable)?;
        }
        completed
            .await
            .map_err(|_| ArchiveError::WriterUnavailable)?
    }

    pub(crate) fn stop_intake(&self) {
        self.writer
            .lock()
            .expect("archive writer lock poisoned")
            .accepting_intake = false;
    }

    /// The service owner closes admission, drains work already in the queue and waits for
    /// SQLite and the Windows writer lock to close. Run outside an async worker thread.
    pub(crate) fn close(self) -> Result<()> {
        let thread = {
            let mut writer = self.writer.lock().expect("archive writer lock poisoned");
            writer.queue.take();
            writer
                .thread
                .take()
                .ok_or(ArchiveError::WriterUnavailable)?
        };
        thread.join().map_err(|_| ArchiveError::WriterUnavailable)?
    }

    pub fn directory(&self) -> &std::path::Path {
        &self.directory
    }

    pub fn identity(&self) -> &str {
        &self.identity
    }

    pub fn subscribe(&self) -> broadcast::Receiver<()> {
        self.notifications.subscribe()
    }

    pub async fn snapshot(
        &self,
        workspace: WorkspaceId,
        conversation: Option<ChatScope>,
    ) -> Result<Snapshot> {
        let identity = std::sync::Arc::clone(&self.identity);
        self.execute(move |connection| {
            let transaction = connection.transaction()?;
            let chats = transaction
                .prepare(
                    "SELECT chat.account_id, account.name, chat.id, chat.name, chat.selected,
                        COALESCE(policy.desired_revision, 0), COALESCE(policy.applied_revision, 0), source.peer_kind
                 FROM chats AS chat JOIN accounts AS account
                   ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
                 LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
                 LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id AND source.chat_id = chat.id
                 WHERE chat.workspace_id = ?1 AND (source.chat_id IS NULL OR chat.selected = 1 OR EXISTS(
                    SELECT 1 FROM message_observations AS observation WHERE observation.workspace_id = chat.workspace_id
                    AND observation.account_id = chat.account_id AND observation.chat_id = chat.id)
                    OR EXISTS(SELECT 1 FROM current_message AS current WHERE current.workspace_id = chat.workspace_id
                    AND current.account_id = chat.account_id AND current.chat_id = chat.id))
                 ORDER BY chat.name COLLATE NOCASE, chat.account_id, chat.id LIMIT 200",
                )?
                .query_map([workspace.0], policy::read_chat)?
                .collect::<rusqlite::Result<Vec<_>>>()?;

            let mut messages = Vec::new();
            let mut migration = None;
            if let Some(scope) = conversation {
                if !chat_exists(&transaction, workspace, scope)? {
                    return Err(ArchiveError::NotFound);
                }
                migration = capture::migration::view(&transaction, workspace, scope)?;
                let continuity = migration.as_ref().and_then(|view| view.related(scope.chat));
                let related = continuity.map(|(other, _)| other.0);
                let predecessor = continuity.map(|(_, predecessor)| predecessor.0).unwrap_or(scope.chat.0);
                messages = transaction
                    .prepare(
                        "SELECT id, body, chat_id FROM (
                            SELECT id, body, id AS source_order, chat_id FROM message_observations
                            WHERE workspace_id = ?1 AND account_id = ?2 AND chat_id IN (?3, ?4)
                            UNION ALL
                            SELECT -observation.id,
                                CASE observation.deleted WHEN 1 THEN 'Deleted in Telegram' ELSE observation.body END,
                                current.message_id, current.chat_id
                            FROM current_message AS current
                            JOIN captured_observation AS observation ON observation.id = current.observation_id
                            WHERE current.workspace_id = ?1 AND current.account_id = ?2
                              AND current.chat_id IN (?3, ?4)
                         ) ORDER BY CASE WHEN chat_id = ?5 THEN 0 ELSE 1 END DESC,
                                    source_order DESC LIMIT 100",
                    )?
                    .query_map(params![workspace.0, scope.account.0, scope.chat.0, related, predecessor], |row| {
                        Ok(Message {
                            id: row.get(0)?,
                            text: row.get(1)?,
                            source_chat: if related.is_some() { Some(ChatId(row.get(2)?)) } else { None },
                        })
                    })?
                    .collect::<rusqlite::Result<Vec<_>>>()?;
                messages.reverse();
            }

            let cursor = events::snapshot_cursor(&transaction, &identity, workspace)?;
            transaction.commit()?;
            Ok(Snapshot {
                chats,
                messages,
                migration,
                cursor,
            })
        })
        .await
    }

    pub async fn cursor(&self, workspace: WorkspaceId) -> Result<events::Cursor> {
        let identity = std::sync::Arc::clone(&self.identity);
        self.execute(move |connection| events::snapshot_cursor(connection, &identity, workspace))
            .await
    }

    #[cfg(test)]
    pub async fn set_selection<Permit>(
        &self,
        workspace: WorkspaceId,
        scope: ChatScope,
        selected: bool,
        allowed: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<()> {
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = allowed()?;
            let changed = transaction.execute(
                "UPDATE chats SET selected = ?4 WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3
                 AND selected <> ?4",
                params![workspace.0, scope.account.0, scope.chat.0, selected],
            )?;
            if changed == 0 && !chat_exists(&transaction, workspace, scope)? {
                return Err(ArchiveError::NotFound);
            }
            if changed != 0 {
                events::append(&transaction, workspace, Some(scope.account), events::Resource::Archive)?;
            }
            transaction.commit()?;
            if changed != 0 {
                let _ = notifications.send(());
            }
            Ok(())
        }).await
    }

    pub async fn commit_batch(&self, batch: CaptureBatch) -> Result<()> {
        self.commit_with_work(batch, Vec::new()).await
    }

    pub async fn commit_with_work(
        &self,
        batch: CaptureBatch,
        jobs: Vec<crate::work::JobSpec>,
    ) -> Result<()> {
        self.admit(batch, CommitMode::Commit, jobs).await
    }

    async fn admit(
        &self,
        batch: CaptureBatch,
        mode: CommitMode,
        jobs: Vec<crate::work::JobSpec>,
    ) -> Result<()> {
        if jobs.len() > MAX_BATCH_ITEMS || jobs.iter().any(|job| job.scope != batch.owner) {
            return Err(ArchiveError::InvalidWork);
        }
        if batch.position <= batch.previous
            || batch.items.len() > MAX_BATCH_ITEMS
            || batch
                .items
                .iter()
                .any(|item| item.text.len() > MAX_MESSAGE_BYTES)
        {
            return Err(ArchiveError::InvalidBatch);
        }

        let notifications = self.notifications.clone();
        self.execute_intake(move |connection| {
            let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let AccountScope { workspace, account } = batch.owner;
            if position(&transaction, batch.owner)? != batch.previous {
                return Err(ArchiveError::InvalidBatch);
            }
            transaction.execute(
                "INSERT INTO intake_batches VALUES (?1, ?2, ?3)",
                params![workspace.0, account.0, batch.position],
            )?;
            let mut captured = false;
            for (ordinal, item) in batch.items.into_iter().enumerate() {
                let selected = transaction.query_row(
                    "SELECT selected FROM chats WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3",
                    params![workspace.0, account.0, item.chat.0], |row| row.get::<_, bool>(0),
                ).optional()?.ok_or(ArchiveError::InvalidBatch)?;
                transaction.execute(
                    "INSERT INTO intake_items VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
                    params![workspace.0, account.0, batch.position, ordinal as i64, item.chat.0,
                        item.message_id, if selected { "captured" } else { "unselected" }],
                )?;
                if selected {
                    captured = true;
                    transaction.execute(
                        "INSERT INTO message_observations
                         (workspace_id, account_id, position, ordinal, chat_id, message_id, body)
                         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
                        params![workspace.0, account.0, batch.position, ordinal as i64, item.chat.0,
                            item.message_id, item.text],
                    )?;
                }
            }
            if captured {
                events::append(&transaction, workspace, Some(account), events::Resource::Archive)?;
            }

            let mut enqueued = false;
            for job in &jobs {
                enqueued |= work::enqueue(&transaction, job)?.1;
            }

            match mode {
                CommitMode::Commit => transaction.commit()?,
                #[cfg(test)]
                CommitMode::RollBack => {
                    transaction.rollback()?;
                    return Err(ArchiveError::InjectedFailure);
                }
            }
            if captured || enqueued {
                let _ = notifications.send(());
            }
            Ok(())
        }).await
    }
}

enum CommitMode {
    Commit,
    #[cfg(test)]
    RollBack,
}

fn open_database(root: PathBuf, initialize: bool, identity: &str) -> Result<Connection> {
    let mut flags = OpenFlags::SQLITE_OPEN_READ_WRITE;
    if initialize {
        flags |= OpenFlags::SQLITE_OPEN_CREATE;
    }
    let mut connection = Connection::open_with_flags(root.join(DATABASE), flags)?;
    connection.busy_timeout(Duration::from_secs(2))?;
    let application: i64 = read_pragma(&connection, "application_id")?;
    let version: i64 = read_pragma(&connection, "user_version")?;
    match (application, version) {
        (APPLICATION_ID, 1..=SCHEMA_VERSION) => {
            let stored: String =
                connection.query_row("SELECT id FROM store_identity", [], |row| row.get(0))?;
            if stored != identity {
                return Err(ArchiveError::UnsupportedArchive);
            }
        }
        (0, 0) if initialize => {
            let objects: i64 =
                connection.query_row("SELECT COUNT(*) FROM sqlite_schema", [], |row| row.get(0))?;
            if objects != 0 {
                return Err(ArchiveError::UnsupportedArchive);
            }
        }
        _ => return Err(ArchiveError::UnsupportedArchive),
    }

    connection.pragma_update(None, "foreign_keys", "ON")?;
    connection.pragma_update(None, "synchronous", "FULL")?;
    let journal: String = connection.query_row("PRAGMA journal_mode=WAL", [], |row| row.get(0))?;
    if journal != "wal"
        || read_pragma::<i64>(&connection, "synchronous")? != 2
        || read_pragma::<i64>(&connection, "foreign_keys")? != 1
    {
        return Err(ArchiveError::UnsupportedArchive);
    }
    connection.execute_batch(
        "CREATE VIRTUAL TABLE temp.fts5_check USING fts5(text); DROP TABLE temp.fts5_check;",
    )?;

    if version < SCHEMA_VERSION {
        let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
        if version == 0 {
            transaction.execute_batch(include_str!("archive/schema.sql"))?;
            transaction.execute("INSERT INTO store_identity VALUES (?1)", [identity])?;
            transaction.pragma_update(None, "application_id", APPLICATION_ID)?;
        }
        if version < 2 {
            transaction.execute_batch(include_str!("archive/authorization.sql"))?;
        }
        if version < 3 {
            transaction.execute_batch(include_str!("archive/events.sql"))?;
            transaction.execute_batch(include_str!("archive/work.sql"))?;
        }
        if version < 4 {
            transaction.execute_batch(include_str!("archive/policy.sql"))?;
        }
        if version < 5 {
            transaction.execute_batch(include_str!("archive/capture.sql"))?;
        }
        if version < 6 {
            transaction.execute_batch(include_str!("archive/media.sql"))?;
        }
        transaction.execute_batch(include_str!("archive/reader.sql"))?;
        transaction.pragma_update(None, "user_version", SCHEMA_VERSION)?;
        transaction.commit()?;
    }
    Ok(connection)
}

fn read_pragma<T: rusqlite::types::FromSql>(connection: &Connection, name: &str) -> Result<T> {
    Ok(connection.pragma_query_value(None, name, |row| row.get(0))?)
}

fn chat_exists(connection: &Connection, workspace: WorkspaceId, scope: ChatScope) -> Result<bool> {
    Ok(connection.query_row(
        "SELECT EXISTS(SELECT 1 FROM chats WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3)",
        params![workspace.0, scope.account.0, scope.chat.0], |row| row.get(0),
    )?)
}

fn position(connection: &Connection, scope: AccountScope) -> Result<i64> {
    Ok(connection.query_row(
        "SELECT COALESCE(MAX(position), 0) FROM intake_batches WHERE workspace_id = ?1 AND account_id = ?2",
        params![scope.workspace.0, scope.account.0], |row| row.get(0),
    )?)
}

#[cfg(test)]
pub use harness::SyntheticSource;

#[cfg(test)]
mod harness {
    use super::*;

    pub struct SyntheticSource {
        archive: Archive,
    }

    impl SyntheticSource {
        pub async fn mount(archive: Archive) -> Result<Self> {
            archive.execute(|connection| {
                connection.execute_batch(
                    "INSERT OR IGNORE INTO workspaces VALUES (2);
                     INSERT OR IGNORE INTO accounts VALUES (1, 1, 'Sample account'), (2, 2, 'Foreign account');
                     INSERT OR IGNORE INTO chats (workspace_id, account_id, id, name)
                     VALUES (1, 1, 1, 'Field Notes'), (1, 1, 2, 'Unselected Chat'), (2, 2, 1, 'Private chat');"
                )?;
                Ok(())
            }).await?;
            Ok(Self { archive })
        }

        pub async fn emit(&self, text: String, mode: &str) -> Result<(i64, u64)> {
            let owner = AccountScope {
                workspace: WorkspaceId::LOCAL,
                account: AccountId(1),
            };
            let previous = self
                .archive
                .execute(move |connection| position(connection, owner))
                .await?;
            let batch = CaptureBatch {
                owner,
                previous,
                position: previous + 1,
                items: vec![
                    MessageInput {
                        chat: ChatId(1),
                        message_id: previous + 1,
                        text,
                    },
                    MessageInput {
                        chat: ChatId(2),
                        message_id: previous + 1,
                        text: "excluded payload".into(),
                    },
                ],
            };
            if mode == "rollback" {
                self.archive
                    .admit(batch, CommitMode::RollBack, Vec::new())
                    .await?;
            } else {
                self.archive.commit_batch(batch).await?;
            }
            let returned_at = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map_err(|_| ArchiveError::InvalidBatch)?;
            let millis =
                u64::try_from(returned_at.as_millis()).map_err(|_| ArchiveError::InvalidBatch)?;
            Ok((
                self.archive
                    .execute(move |connection| position(connection, owner))
                    .await?,
                millis,
            ))
        }

        pub async fn cursor(&self) -> Result<i64> {
            Ok(self.archive.cursor(WorkspaceId::LOCAL).await?.sequence)
        }

        pub async fn seed_timeline(&self, first: i64, count: i64) -> Result<()> {
            if first <= 0 || first > 1_000 || !(1..=64).contains(&count) {
                return Err(ArchiveError::InvalidBatch);
            }
            let owner = AccountScope {
                workspace: WorkspaceId::LOCAL,
                account: AccountId(1),
            };
            let previous = self.checkpoint().await?;
            self.archive
                .commit_batch(CaptureBatch {
                    owner,
                    previous,
                    position: previous + 1,
                    items: (first..first + count)
                        .map(|message_id| MessageInput {
                            chat: ChatId(1),
                            message_id,
                            text: format!("Pebble synthetic message {message_id:03}"),
                        })
                        .collect(),
                })
                .await
        }

        pub async fn rotate_stream(&self) -> Result<()> {
            self.archive
                .rotate_browser_stream(WorkspaceId::LOCAL)
                .await?;
            Ok(())
        }

        pub async fn seed_work(&self, crashed: bool) -> Result<i64> {
            use crate::work::{Controls, JobSpec, Outcome, WorkKind};
            let scope = AccountScope {
                workspace: WorkspaceId::LOCAL,
                account: AccountId(1),
            };
            self.archive
                .set_work_controls(
                    scope,
                    Controls {
                        generation: 1,
                        policy_revision: 1,
                        source_enabled: true,
                        paused: false,
                    },
                )
                .await?;
            let (kind, target) = if crashed {
                (WorkKind::Reconciliation, "fixture:interruption")
            } else {
                (WorkKind::Media, "fixture:unavailable")
            };
            let job = self
                .archive
                .enqueue_work(JobSpec {
                    scope,
                    kind,
                    target: target.into(),
                    parameters_version: 1,
                })
                .await?;
            let lease = self
                .archive
                .claim_work(&[kind])
                .await?
                .ok_or(ArchiveError::StaleWork)?;
            if !crashed {
                self.archive
                    .finish_work(lease, Outcome::SourceUnavailable)
                    .await?;
            }
            Ok(job.0)
        }

        pub async fn checkpoint(&self) -> Result<i64> {
            self.archive
                .execute(|connection| {
                    position(
                        connection,
                        AccountScope {
                            workspace: WorkspaceId::LOCAL,
                            account: AccountId(1),
                        },
                    )
                })
                .await
        }
    }
}
