mod preferences;
mod search;

use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};
use serde::{Deserialize, Serialize};

use super::{
    AccountId, AccountScope, Archive, ArchiveError, ChatId, ChatScope, Result, WorkspaceId, policy,
};
use crate::reader::{SharedMedia, SharedMediaGroup};
use crate::{
    media::{Phase, SafeType},
    reader::{
        Anchor, Availability, History, Provenance, ReaderAccount, ReaderChat, ReaderMedia,
        ReaderMessage, Resolution, Revision, SourceMessage, Timeline, TimelineQuery,
    },
    work::Status,
};

const PAGE: usize = 48;
const HISTORY_PAGE: usize = 32;
const ROSTER_PAGE: usize = 100;

#[derive(Clone, Copy, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct RosterCursor {
    pub time: i64,
    pub chat: ChatId,
}

#[derive(Serialize)]
pub struct Roster {
    pub chats: Vec<ReaderChat>,
    pub next: Option<RosterCursor>,
}

impl Archive {
    pub async fn reader_accounts(&self, workspace: WorkspaceId) -> Result<Vec<ReaderAccount>> {
        self.execute(move |connection| {
            let mut statement = connection.prepare(
                "SELECT id, name FROM accounts WHERE workspace_id = ?1 ORDER BY name COLLATE NOCASE, id",
            )?;
            Ok(statement.query_map([workspace.0], |row| {
                Ok(ReaderAccount { id: AccountId(row.get(0)?), name: row.get(1)? })
            })?.collect::<rusqlite::Result<Vec<_>>>()?)
        }).await
    }

    pub async fn reader_roster(
        &self,
        scope: AccountScope,
        after: Option<RosterCursor>,
    ) -> Result<Roster> {
        if after.is_some_and(|cursor| cursor.time < 0 || cursor.chat.0 <= 0) {
            return Err(ArchiveError::InvalidWork);
        }
        self.execute(move |connection| {
            ensure_account(connection, scope)?;
            let mut statement = connection.prepare(
                "WITH visible AS (
                    SELECT chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
                           COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied,
                           source.peer_kind,
                           (SELECT CASE WHEN current.deleted THEN 'Deleted in Telegram' ELSE substr(current.body, 1, 140) END
                            FROM reader_current current WHERE current.workspace_id = chat.workspace_id
                             AND current.account_id = chat.account_id AND current.chat_id = chat.id
                            ORDER BY current.message_id DESC LIMIT 1) AS preview,
                           (SELECT MAX(current.sent_at) FROM reader_current current WHERE current.workspace_id = chat.workspace_id
                             AND current.account_id = chat.account_id AND current.chat_id = chat.id) AS source_time
                    FROM chats chat JOIN accounts account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
                    LEFT JOIN capture_policy policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
                    LEFT JOIN chat_source source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
                      AND source.chat_id = chat.id
                    WHERE chat.workspace_id = ?1 AND chat.account_id = ?2 AND (
                      chat.selected OR source.chat_id IS NULL OR EXISTS (
                        SELECT 1 FROM reader_current current WHERE current.workspace_id = chat.workspace_id
                          AND current.account_id = chat.account_id AND current.chat_id = chat.id
                      )
                    )
                 ) SELECT * FROM visible WHERE ?3 IS NULL OR (COALESCE(source_time,0), id) < (?3,?4)
                 ORDER BY COALESCE(source_time,0) DESC, id DESC LIMIT ?5",
            )?;
            let mut chats = statement.query_map(params![scope.workspace.0, scope.account.0,
                after.map(|cursor| cursor.time), after.map(|cursor| cursor.chat.0), (ROSTER_PAGE + 1) as i64], |row| {
                Ok(ReaderChat { summary: policy::read_chat(row)?, preview: row.get(8)?, source_time: row.get(9)? })
            })?.collect::<rusqlite::Result<Vec<_>>>()?;
            let next = (chats.len() > ROSTER_PAGE).then(|| {
                let chat = &chats[ROSTER_PAGE - 1];
                RosterCursor { time: chat.source_time.unwrap_or_default(), chat: chat.summary.chat }
            });
            chats.truncate(ROSTER_PAGE);
            Ok(Roster { chats, next })
        }).await
    }

    pub async fn reader_timeline(
        &self,
        scope: AccountScope,
        chat: ChatId,
        request: TimelineQuery,
    ) -> Result<Timeline> {
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Deferred)?;
            let revisions = policy::revisions(&tx, scope)?;
            let summary = tx.query_row(
                "SELECT chat.account_id, account.name, chat.id, chat.name, chat.selected, ?4, ?5, source.peer_kind
                 FROM chats chat JOIN accounts account ON account.workspace_id=chat.workspace_id AND account.id=chat.account_id
                 LEFT JOIN chat_source source ON source.workspace_id=chat.workspace_id AND source.account_id=chat.account_id
                   AND source.chat_id=chat.id
                 WHERE chat.workspace_id=?1 AND chat.account_id=?2 AND chat.id=?3",
                params![scope.workspace.0, scope.account.0, chat.0, revisions.desired, revisions.applied],
                policy::read_chat,
            ).optional()?.ok_or(ArchiveError::NotFound)?;
            let migration = super::capture::migration::view(
                &tx,
                scope.workspace,
                ChatScope {
                    account: scope.account,
                    chat,
                },
            )?;
            let related = migration.as_ref().and_then(|item| item.related(chat));
            let route = Conversation {
                scope,
                lead: chat,
                other: related.map(|(other, _)| other),
                predecessor: related.map_or(chat, |(_, prior)| prior),
            };
            let key = match request {
                TimelineQuery::Latest => None,
                TimelineQuery::Before { anchor }
                | TimelineQuery::After { anchor }
                | TimelineQuery::Around { anchor } => Some(route.key(anchor)?),
            };
            let mut rows = match request {
                TimelineQuery::Latest | TimelineQuery::Before { .. } => {
                    route.rows(&tx, Relation::Older, key, PAGE)?
                }
                TimelineQuery::After { .. } => route.rows(&tx, Relation::Newer, key, PAGE)?,
                TimelineQuery::Around { .. } => {
                    let mut around = route.rows(&tx, Relation::Older, key, PAGE / 2)?;
                    let exact = route
                        .rows(&tx, Relation::Exact, key, 1)?
                        .pop()
                        .ok_or(ArchiveError::NotFound)?;
                    around.push(exact);
                    around.extend(route.rows(&tx, Relation::Newer, key, PAGE / 2 - 1)?);
                    around
                }
            };
            let first = rows.first().map(|row| row.anchor);
            let last = rows.last().map(|row| row.anchor);
            let newest = route
                .rows(&tx, Relation::Older, None, 1)?
                .pop()
                .map(|row| row.anchor);
            let older = match first {
                Some(anchor) => !route
                    .rows(&tx, Relation::Older, Some(route.key(anchor)?), 1)?
                    .is_empty(),
                None => false,
            };
            let newer = last.is_some() && last != newest;
            for row in &mut rows {
                row.media = reader_media(&tx, scope, row.observation)?;
            }
            tx.commit()?;
            Ok(Timeline {
                account: scope.account,
                chat,
                summary,
                rows,
                older,
                newer,
                newest,
                migration,
            })
        })
        .await
    }

    pub async fn reader_shared_media(
        &self,
        scope: AccountScope,
        chat: ChatId,
        after: Option<i64>,
    ) -> Result<SharedMedia> {
        if after.is_some_and(|id| id <= 0) {
            return Err(ArchiveError::InvalidWork);
        }
        self.execute(move |connection| {
            let tx = connection.transaction()?;
            ensure_chat(&tx, scope, chat)?;
            let migration = super::capture::migration::view(&tx, scope.workspace, ChatScope { account: scope.account, chat })?;
            let other = migration.and_then(|item| item.related(chat)).map(|(other, _)| other.0);
            let mut groups = tx.prepare(
                "SELECT current.chat_id, current.message_id, current.observation
                 FROM reader_current current WHERE current.workspace_id=?1 AND current.account_id=?2
                   AND current.chat_id IN (?3,?4) AND (?5 IS NULL OR current.observation < ?5)
                   AND EXISTS (SELECT 1 FROM captured_media media WHERE media.observation_id = current.observation)
                 ORDER BY current.observation DESC LIMIT 25",
            )?.query_map(params![scope.workspace.0, scope.account.0, chat.0, other, after], |row| {
                Ok(SharedMediaGroup {
                    anchor: Anchor { chat: ChatId(row.get(0)?), message: SourceMessage(row.get(1)?) },
                    observation: row.get(2)?, media: Vec::new(),
                })
            })?.collect::<rusqlite::Result<Vec<_>>>()?;
            let next = (groups.len() > 24).then(|| groups[23].observation);
            groups.truncate(24);
            for group in &mut groups {
                group.media = reader_media(&tx, scope, group.observation)?;
            }
            tx.commit()?;
            Ok(SharedMedia { groups, next })
        }).await
    }

    pub async fn reader_history(
        &self,
        scope: AccountScope,
        anchor: Anchor,
        after: Option<i64>,
    ) -> Result<History> {
        self.reader_observations(scope, anchor, after, None).await
    }

    pub async fn reader_retained(
        &self,
        scope: AccountScope,
        anchor: Anchor,
        observation: Option<i64>,
    ) -> Result<History> {
        self.reader_observations(scope, anchor, None, Some(observation))
            .await
    }

    async fn reader_observations(
        &self,
        scope: AccountScope,
        anchor: Anchor,
        after: Option<i64>,
        retained: Option<Option<i64>>,
    ) -> Result<History> {
        if anchor.message.0 <= 0 || after == Some(0) || retained.flatten() == Some(0) {
            return Err(ArchiveError::InvalidWork);
        }
        self.execute(move |connection| {
            let tx = connection.transaction()?;
            ensure_chat(&tx, scope, anchor.chat)?;
            let observation = if let Some(requested) = retained {
                let saved = tx.query_row(
                    "SELECT observation FROM reader_index_source WHERE workspace_id=?1 AND account_id=?2
                      AND chat_id=?3 AND message_id=?4 AND deleted AND body IS NOT NULL",
                    params![scope.workspace.0, scope.account.0, anchor.chat.0, anchor.message.0],
                    |row| row.get::<_, i64>(0),
                ).optional()?;
                if requested.is_none() && saved.is_none() {
                    return Ok(History { account: scope.account, anchor, revisions: Vec::new(), next: None });
                }
                requested.or(saved)
            } else {
                None
            };
            let mut revisions = tx.prepare(
                "WITH observations AS (
                    SELECT observation.id, observation.body, observation.sent_at, observation.edited_at,
                           batch.observed_at, observation.sender_display, batch.origin, observation.disposition,
                           observation.deleted, 1 AS segment, observation.id AS position
                    FROM captured_observation observation JOIN capture_batch batch ON batch.id=observation.batch_id
                    WHERE observation.workspace_id=?1 AND observation.account_id=?2 AND observation.chat_id=?3
                      AND observation.message_id=?4
                    UNION ALL
                    SELECT -id, body, NULL, NULL, NULL, NULL, 0, 1, 0, 0, id
                    FROM message_observations WHERE workspace_id=?1 AND account_id=?2 AND chat_id=?3 AND message_id=?4
                 ) SELECT id, body, sent_at, edited_at, observed_at, sender_display, origin, disposition, deleted
                 FROM observations WHERE (?5 IS NULL OR (segment,position) > (?5,?6))
                   AND (?8 IS NULL OR (id=?8 AND disposition=1 AND NOT deleted))
                 ORDER BY segment, position LIMIT ?7",
            )?.query_map(params![scope.workspace.0, scope.account.0, anchor.chat.0, anchor.message.0,
                after.map(|id| i64::from(id > 0)), after.map(i64::saturating_abs), (HISTORY_PAGE + 1) as i64, observation],
                read_revision,
            )?.collect::<rusqlite::Result<Vec<_>>>()?;
            if revisions.is_empty() && after.is_none() {
                return Err(ArchiveError::NotFound);
            }
            let next = (revisions.len() > HISTORY_PAGE).then(|| revisions[HISTORY_PAGE - 1].id);
            revisions.truncate(HISTORY_PAGE);
            for revision in &mut revisions {
                revision.media = reader_media(&tx, scope, revision.id)?;
            }
            tx.commit()?;
            Ok(History { account: scope.account, anchor, revisions, next })
        }).await
    }
}

struct Conversation {
    scope: AccountScope,
    lead: ChatId,
    other: Option<ChatId>,
    predecessor: ChatId,
}

#[derive(Clone, Copy)]
enum Relation {
    Older,
    Newer,
    Exact,
}

impl Conversation {
    fn key(&self, anchor: Anchor) -> Result<(i64, i64)> {
        if anchor.message.0 <= 0 || (anchor.chat != self.lead && self.other != Some(anchor.chat)) {
            return Err(ArchiveError::NotFound);
        }
        Ok((i64::from(anchor.chat != self.predecessor), anchor.message.0))
    }

    fn rows(
        &self,
        connection: &Connection,
        relation: Relation,
        boundary: Option<(i64, i64)>,
        limit: usize,
    ) -> Result<Vec<ReaderMessage>> {
        let (op, ordering) = match relation {
            Relation::Older => ("<", "DESC"),
            Relation::Newer => (">", "ASC"),
            Relation::Exact => ("=", "ASC"),
        };
        let sql = format!(
            "WITH view AS (
                SELECT current.*, CASE WHEN chat_id = ?5 THEN 0 ELSE 1 END AS segment,
                    CASE WHEN observation > 0 THEN (SELECT count(*) FROM captured_observation version
                       WHERE version.workspace_id = current.workspace_id AND version.account_id = current.account_id
                         AND version.chat_id = current.chat_id AND version.message_id = current.message_id)
                      ELSE (SELECT count(*) FROM message_observations version
                       WHERE version.workspace_id = current.workspace_id AND version.account_id = current.account_id
                         AND version.chat_id = current.chat_id AND version.message_id = current.message_id) END AS versions
                FROM reader_current current WHERE workspace_id = ?1 AND account_id = ?2 AND chat_id IN (?3,?4)
             ) SELECT chat_id, message_id, observation, body, sent_at, edited_at, observed_at,
                sender_display, outgoing, reply_to, deleted, versions
               FROM view WHERE ?6 IS NULL OR (segment,message_id) {op} (?6,?7)
               ORDER BY segment {ordering}, message_id {ordering} LIMIT ?8",
        );
        let mut statement = connection.prepare(&sql)?;
        let mut rows = statement
            .query_map(
                params![
                    self.scope.workspace.0,
                    self.scope.account.0,
                    self.lead.0,
                    self.other.map(|id| id.0),
                    self.predecessor.0,
                    boundary.map(|item| item.0),
                    boundary.map(|item| item.1),
                    limit as i64
                ],
                |row| {
                    Ok(ReaderMessage {
                        anchor: Anchor {
                            chat: ChatId(row.get(0)?),
                            message: SourceMessage(row.get(1)?),
                        },
                        observation: row.get(2)?,
                        text: row.get(3)?,
                        sent_at: row.get(4)?,
                        edited_at: row.get(5)?,
                        observed_at: row.get(6)?,
                        sender: row.get(7)?,
                        outgoing: row.get(8)?,
                        reply_to: row.get::<_, Option<i64>>(9)?.map(SourceMessage),
                        deleted: row.get(10)?,
                        revisions: row.get(11)?,
                        media: Vec::new(),
                    })
                },
            )?
            .collect::<rusqlite::Result<Vec<_>>>()?;
        if matches!(relation, Relation::Older) {
            rows.reverse();
        }
        Ok(rows)
    }
}

fn read_revision(row: &rusqlite::Row<'_>) -> rusqlite::Result<Revision> {
    let provenance = match row.get::<_, i64>(6)? {
        0 => Provenance::Legacy,
        1 => Provenance::Live,
        2 => Provenance::Backfill,
        3 => Provenance::Reconciliation,
        other => return Err(rusqlite::Error::IntegralValueOutOfRange(6, other)),
    };
    let resolution = match row.get::<_, i64>(7)? {
        1 | 3 => Resolution::Confirmed,
        2 => Resolution::Historical,
        4 => Resolution::Unresolved,
        other => return Err(rusqlite::Error::IntegralValueOutOfRange(7, other)),
    };
    Ok(Revision {
        id: row.get(0)?,
        text: row.get(1)?,
        sent_at: row.get(2)?,
        edited_at: row.get(3)?,
        seen_at: row.get(4)?,
        sender: row.get(5)?,
        provenance,
        resolution,
        deleted: row.get(8)?,
        media: Vec::new(),
    })
}

fn reader_media(
    connection: &Connection,
    scope: AccountScope,
    observation: i64,
) -> Result<Vec<ReaderMedia>> {
    if observation <= 0 {
        return Ok(Vec::new());
    }
    let mut statement = connection.prepare(
        "SELECT media.id, media.filename, original.safe_type, original.phase, COALESCE(original.damaged,0),
                job.status, media.protected_locator IS NOT NULL,
                owner.source_enabled, owner.paused, chat.selected
         FROM captured_media media JOIN captured_observation observation ON observation.id = media.observation_id
         JOIN chats chat ON chat.workspace_id = observation.workspace_id AND chat.account_id = observation.account_id
            AND chat.id = observation.chat_id
         LEFT JOIN retained_original original ON original.media_id = media.id
         LEFT JOIN archive_jobs job ON job.workspace_id = observation.workspace_id AND job.account_id = observation.account_id
            AND job.kind = 3 AND job.target = 'media:' || media.id
         LEFT JOIN work_account owner ON owner.workspace_id = observation.workspace_id AND owner.account_id = observation.account_id
         WHERE media.observation_id=?1 AND observation.workspace_id=?2 AND observation.account_id=?3
         ORDER BY media.ordinal LIMIT 256",
    )?;
    Ok(statement
        .query_map(
            params![observation, scope.workspace.0, scope.account.0],
            |row| {
                let status = row
                    .get::<_, Option<i64>>(5)?
                    .map(Status::from_sql)
                    .transpose()?;
                let downloadable: bool = row.get(6)?;
                let available = row.get::<_, Option<i64>>(3)? == Some(Phase::Available as i64);
                let damaged: bool = row.get(4)?;
                let paused =
                    row.get::<_, Option<bool>>(8)?.unwrap_or_default() || !row.get::<_, bool>(9)?;
                let authorized = row.get::<_, Option<bool>>(7)?.unwrap_or_default();
                let state = if damaged || status == Some(Status::NeedsAttention) {
                    Availability::Repair
                } else if available {
                    Availability::Available
                } else if !downloadable
                    || matches!(status, Some(Status::SourceUnavailable | Status::Cancelled))
                {
                    Availability::Unavailable
                } else if paused {
                    Availability::Paused
                } else if !authorized
                    || matches!(status, Some(Status::RetryScheduled | Status::Waiting))
                {
                    Availability::Waiting
                } else if status == Some(Status::Running) {
                    Availability::Downloading
                } else {
                    Availability::Pending
                };
                let preview = row
                    .get::<_, Option<i64>>(2)?
                    .map(SafeType::from_db)
                    .transpose()?
                    .map(SafeType::mime);
                Ok(ReaderMedia {
                    id: row.get(0)?,
                    name: row.get(1)?,
                    preview,
                    state,
                })
            },
        )?
        .collect::<rusqlite::Result<Vec<_>>>()?)
}

fn ensure_account(connection: &Connection, scope: AccountScope) -> Result<()> {
    if connection
        .query_row(
            "SELECT 1 FROM accounts WHERE workspace_id = ?1 AND id = ?2",
            params![scope.workspace.0, scope.account.0],
            |_| Ok(()),
        )
        .optional()?
        .is_some()
    {
        Ok(())
    } else {
        Err(ArchiveError::NotFound)
    }
}

fn ensure_chat(connection: &Connection, scope: AccountScope, chat: ChatId) -> Result<()> {
    if super::chat_exists(
        connection,
        scope.workspace,
        ChatScope {
            account: scope.account,
            chat,
        },
    )? {
        Ok(())
    } else {
        Err(ArchiveError::NotFound)
    }
}

#[cfg(test)]
#[path = "reader_tests.rs"]
mod tests;
