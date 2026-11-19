use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};
use serde::{Deserialize, Serialize};

use super::{AccountId, Archive, ArchiveError, Result, WorkspaceId};

const COUNT_LIMIT: i64 = 10_000;
const RETENTION_SECONDS: i64 = 24 * 60 * 60;

// Only fixed-width IDs and this closed resource vocabulary enter notifications.
// 10,000 serialized envelopes remain below the 16 MiB payload cap.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum Resource {
    Archive = 1,
    Account = 2,
    Work = 3,
}

#[derive(Clone, Debug, Deserialize, Eq, PartialEq, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Cursor {
    pub archive: String,
    pub epoch: String,
    pub workspace: i64,
    pub sequence: i64,
}

impl Cursor {
    fn formatted(&self) -> bool {
        [self.archive.as_str(), self.epoch.as_str()]
            .into_iter()
            .all(|id| {
                id.len() == 32
                    && id
                        .bytes()
                        .all(|byte| byte.is_ascii_hexdigit() && !byte.is_ascii_uppercase())
            })
            && self.workspace > 0
            && self.sequence >= 0
    }
}

#[derive(Debug, Serialize)]
pub struct Notification {
    pub version: u8,
    pub cursor: Cursor,
    pub account: Option<AccountId>,
    pub resource: Resource,
}

#[derive(Debug)]
pub enum Replay {
    Event(Notification),
    Current,
    Resnapshot,
    Foreign,
    Future,
    Malformed,
}

#[derive(Clone)]
pub(super) struct Stream {
    pub epoch: String,
    pub floor: i64,
    pub high_water: i64,
}

impl Stream {
    fn cursor(&self, identity: &str, workspace: WorkspaceId) -> Cursor {
        Cursor {
            archive: identity.into(),
            epoch: self.epoch.clone(),
            workspace: workspace.0,
            sequence: self.high_water,
        }
    }
}

impl Archive {
    pub async fn replay(&self, workspace: WorkspaceId, after: Cursor) -> Result<Replay> {
        let identity = self.identity().to_string();
        self.execute(move |connection| {
            if !after.formatted() {
                return Ok(Replay::Malformed);
            }
            if after.workspace != workspace.0 || after.archive != identity {
                return Ok(Replay::Foreign);
            }

            let transaction =
                connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            ensure(&transaction, workspace)?;
            prune(&transaction, workspace)?;
            let stream = read_stream(&transaction, workspace)?;
            let result = if after.epoch != stream.epoch || after.sequence < stream.floor {
                Replay::Resnapshot
            } else if after.sequence > stream.high_water {
                Replay::Future
            } else {
                let next = transaction
                    .query_row(
                        "SELECT id, account_id, resource FROM browser_notifications
                     WHERE workspace_id = ?1 AND id > ?2 ORDER BY id LIMIT 1",
                        params![workspace.0, after.sequence],
                        |row| {
                            Ok((
                                row.get::<_, i64>(0)?,
                                row.get::<_, Option<i64>>(1)?,
                                row.get::<_, i64>(2)?,
                            ))
                        },
                    )
                    .optional()?;

                match next {
                    Some((sequence, account, resource)) => {
                        let mut cursor = stream.cursor(&identity, workspace);
                        cursor.sequence = sequence;
                        Replay::Event(Notification {
                            version: 1,
                            cursor,
                            account: account.map(AccountId),
                            resource: match resource {
                                1 => Resource::Archive,
                                2 => Resource::Account,
                                3 => Resource::Work,
                                _ => return Err(ArchiveError::UnsupportedArchive),
                            },
                        })
                    }
                    None => Replay::Current,
                }
            };
            transaction.commit()?;
            Ok(result)
        })
        .await
    }

    // Invoke as part of an explicit restore or stream reset. A healthy restart preserves the epoch.
    pub async fn rotate_browser_stream(&self, workspace: WorkspaceId) -> Result<Cursor> {
        let identity = self.identity().to_string();
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            ensure(&transaction, workspace)?;
            transaction.execute("DELETE FROM browser_notifications WHERE workspace_id = ?1", [workspace.0])?;
            transaction.execute(
                "UPDATE browser_streams SET epoch = lower(hex(randomblob(16))), floor = high_water WHERE workspace_id = ?1",
                [workspace.0],
            )?;
            let cursor = snapshot_cursor(&transaction, &identity, workspace)?;
            transaction.commit()?;
            let _ = wake.send(());
            Ok(cursor)
        }).await
    }
}

pub(super) fn snapshot_cursor(
    connection: &Connection,
    identity: &str,
    workspace: WorkspaceId,
) -> Result<Cursor> {
    ensure(connection, workspace)?;
    Ok(read_stream(connection, workspace)?.cursor(identity, workspace))
}

pub(super) fn append(
    connection: &Connection,
    workspace: WorkspaceId,
    account: Option<AccountId>,
    resource: Resource,
) -> Result<()> {
    ensure(connection, workspace)?;
    connection.execute(
        "INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
         VALUES (?1, unixepoch(), ?2, ?3)",
        params![workspace.0, account.map(|id| id.0), resource as i64],
    )?;
    connection.execute(
        "UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = ?1",
        [workspace.0],
    )?;
    prune(connection, workspace)
}

fn ensure(connection: &Connection, workspace: WorkspaceId) -> Result<()> {
    connection.execute(
        "INSERT OR IGNORE INTO browser_streams (workspace_id, epoch) VALUES (?1, lower(hex(randomblob(16))))",
        [workspace.0],
    )?;
    Ok(())
}

fn read_stream(connection: &Connection, workspace: WorkspaceId) -> Result<Stream> {
    Ok(connection.query_row(
        "SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = ?1",
        [workspace.0],
        |row| {
            Ok(Stream {
                epoch: row.get(0)?,
                floor: row.get(1)?,
                high_water: row.get(2)?,
            })
        },
    )?)
}

fn prune(connection: &Connection, workspace: WorkspaceId) -> Result<()> {
    let limit: i64 = connection.query_row(
        "SELECT MAX(
            COALESCE((SELECT MAX(id) FROM browser_notifications WHERE workspace_id = ?1 AND committed_at <= unixepoch() - ?2), 0),
            COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = ?1 ORDER BY id DESC LIMIT 1 OFFSET ?3), 0)
         )",
        params![workspace.0, RETENTION_SECONDS, COUNT_LIMIT], |row| row.get(0),
    )?;
    if limit > 0 {
        connection.execute(
            "DELETE FROM browser_notifications WHERE workspace_id = ?1 AND id <= ?2",
            params![workspace.0, limit],
        )?;
        connection.execute(
            "UPDATE browser_streams SET floor = max(floor, ?2) WHERE workspace_id = ?1",
            params![workspace.0, limit],
        )?;
    }
    Ok(())
}

#[cfg(test)]
#[path = "events_tests.rs"]
mod tests;
