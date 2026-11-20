mod history;
pub(super) mod migration;

use std::sync::Arc;

use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

use super::{
    AccountId, AccountScope, Archive, ArchiveError, ChatId, Result, WorkspaceId, events, policy,
    work,
};
use crate::{
    capture::{
        CaptureStatus, ConnectionState, Coverage, Evidence, Input, Intake, LiveAuthority,
        LiveBatch, Message, Origin, Position, Projection, Resume, State, project,
    },
    policy::PeerKey,
    work::{Controls, JobSpec, WorkKind, utc_now},
};

const MAX_INPUTS: usize = 4_096;
const MAX_PROTECTED_BYTES: usize = 16 * 1024 * 1024;
const MAX_POSITION_BYTES: usize = 2 * 1024 * 1024;

impl Archive {
    pub async fn capture_status(
        &self,
        workspace: WorkspaceId,
    ) -> Result<Vec<(AccountId, CaptureStatus)>> {
        self.execute(move |connection| {
            let mut statement = connection.prepare(
                "SELECT live.account_id, live.connection, EXISTS(
                    SELECT 1 FROM capture_coverage AS coverage
                    WHERE coverage.workspace_id = live.workspace_id AND coverage.account_id = live.account_id
                      AND coverage.reason IN (2, 3)
                 )
                 FROM capture_live AS live JOIN work_account AS owner
                   ON owner.workspace_id = live.workspace_id AND owner.account_id = live.account_id
                 WHERE live.workspace_id = ?1 AND owner.source_enabled AND NOT owner.paused
                 AND EXISTS (SELECT 1 FROM live_capture_interest AS interest
                   WHERE interest.workspace_id = live.workspace_id AND interest.account_id = live.account_id)",
            )?;
            let statuses = statement.query_map([workspace.0], |row| {
                let connection = match row.get::<_, i64>(1)? {
                    1 => ConnectionState::Connecting,
                    2 => ConnectionState::Receiving,
                    3 => ConnectionState::Interrupted,
                    other => return Err(rusqlite::Error::IntegralValueOutOfRange(1, other)),
                };
                Ok((AccountId(row.get(0)?), CaptureStatus { connection, known_gap: row.get(2)? }))
            })?.collect::<rusqlite::Result<Vec<_>>>()?;
            Ok(statuses)
        }).await
    }

    pub async fn start_live(
        &self,
        scope: AccountScope,
        generation: i64,
    ) -> Result<Option<(LiveAuthority, Resume)>> {
        let process_epoch = Arc::clone(&self.process_epoch);
        self.execute_intake(move |connection| {
            let Some(controls) = work::gate(connection, scope)? else {
                return Ok(None);
            };
            if controls.generation != generation || controls.paused || !controls.source_enabled {
                return Ok(None);
            }
            let selected = connection.query_row(
                "SELECT EXISTS(
                    SELECT 1 FROM live_capture_interest
                    WHERE workspace_id = ?1 AND account_id = ?2
                 )",
                params![scope.workspace.0, scope.account.0],
                |row| row.get::<_, bool>(0),
            )?;
            if !selected {
                return Ok(None);
            }
            let authority = LiveAuthority {
                scope,
                controls,
                control_revision: control_revision(connection, scope)?,
                process_epoch,
            };
            Ok(Some((authority, resume(connection, scope)?)))
        })
        .await
    }

    pub async fn live_is_current(&self, authority: LiveAuthority) -> Result<bool> {
        if authority.process_epoch != self.process_epoch {
            return Ok(false);
        }
        self.execute(move |connection| match confirm(connection, &authority) {
            Ok(()) => Ok(true),
            Err(ArchiveError::StaleWork) => Ok(false),
            Err(error) => Err(error),
        })
        .await
    }

    pub async fn queue_reconciliation(&self, authority: LiveAuthority) -> Result<()> {
        if authority.process_epoch != self.process_epoch {
            return Err(ArchiveError::StaleWork);
        }
        let wake = self.notifications.clone();
        self.execute_intake(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            confirm(&tx, &authority)?;
            let changed = reconciliation(&tx, authority.scope, utc_now())?;
            tx.commit()?;
            if changed {
                let _ = wake.send(());
            }
            Ok(())
        })
        .await
    }

    pub async fn report_live(
        &self,
        authority: LiveAuthority,
        state: ConnectionState,
        coverage: Option<Coverage>,
    ) -> Result<()> {
        if authority.process_epoch != self.process_epoch {
            return Err(ArchiveError::StaleWork);
        }
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let scope = authority.scope;
            confirm(&tx, &authority)?;
            let changed = tx.execute(
                "INSERT INTO capture_live (workspace_id, account_id, connection)
                 VALUES (?1, ?2, ?3)
                 ON CONFLICT (workspace_id, account_id) DO UPDATE SET connection = excluded.connection
                 WHERE capture_live.connection <> excluded.connection",
                params![scope.workspace.0, scope.account.0, state as i64],
            )?;
            if let Some(coverage) = coverage {
                observe_coverage(&tx, scope, coverage, utc_now(), None)?;
                if coverage == Coverage::Interrupted {
                    reconciliation(&tx, scope, utc_now())?;
                }
            }
            if changed != 0 || coverage.is_some() {
                events::append(&tx, scope.workspace, Some(scope.account), events::Resource::Account)?;
            }
            tx.commit()?;
            if changed != 0 || coverage.is_some() {
                let _ = wake.send(());
            }
            Ok(())
        })
        .await
    }

    pub async fn commit_live(&self, batch: LiveBatch) -> Result<Intake> {
        self.admit_live(batch, false).await
    }

    async fn admit_live(&self, batch: LiveBatch, fail_before_commit: bool) -> Result<Intake> {
        if self.process_epoch != batch.authority.process_epoch {
            return Err(ArchiveError::StaleWork);
        }
        if batch.previous < 0
            || batch.position.len() > MAX_POSITION_BYTES
            || batch.protected_peers.len() > MAX_PROTECTED_BYTES
            || batch.inputs.len() > MAX_INPUTS
            || batch.migrations.len() > MAX_INPUTS
        {
            return Err(ArchiveError::InvalidBatch);
        }
        let wake = self.notifications.clone();
        self.execute_intake(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let scope = batch.authority.scope;
            let controls = batch.authority.controls;
            confirm(&tx, &batch.authority)?;
            let receipt = batch
                .previous
                .checked_add(1)
                .ok_or(ArchiveError::InvalidBatch)?;
            let repeated = tx
                .query_row(
                    "SELECT live_receipt FROM capture_batch
                 WHERE workspace_id = ?1 AND account_id = ?2 AND delivery = ?3",
                    params![scope.workspace.0, scope.account.0, batch.delivery],
                    |row| row.get::<_, Option<i64>>(0),
                )
                .optional()?;
            if let Some(repeated) = repeated {
                return if repeated == Some(receipt) {
                    Ok(Intake::AlreadyCommitted(receipt))
                } else {
                    Err(ArchiveError::InvalidBatch)
                };
            }
            if live_receipt(&tx, scope)? != batch.previous {
                return Err(ArchiveError::StaleWork);
            }

            let observed_at = utc_now();
            let was_receiving = tx.query_row(
                "SELECT connection = 2 FROM capture_live WHERE workspace_id = ?1 AND account_id = ?2",
                params![scope.workspace.0, scope.account.0],
                |row| row.get::<_, bool>(0),
            ).optional()?.unwrap_or(false);
            let batch_id = start_batch(
                &tx,
                scope,
                controls,
                Origin::Live,
                &batch.delivery,
                observed_at,
                Some(receipt),
            )?;
            let mut changed = false;
            let mut ambiguous = false;
            for (ordinal, input) in batch.inputs.into_iter().enumerate() {
                let input =
                    record_input(&tx, scope, batch_id, ordinal as i64, input, Origin::Live)?;
                changed |= input == InputOutcome::Captured;
                ambiguous |= input == InputOutcome::Unresolved;
            }

            changed |= migration::record(&tx, scope, batch_id, controls, &batch.migrations)?;
            let coverage = batch.coverage.or(ambiguous.then_some(Coverage::Ambiguous));
            if let Some(coverage) = coverage {
                observe_coverage(&tx, scope, coverage, observed_at, Some(batch_id))?;
                if coverage == Coverage::Interrupted {
                    reconciliation(&tx, scope, observed_at)?;
                }
            }
            tx.execute(
                "INSERT INTO capture_live VALUES (?1, ?2, ?3, ?4, ?5, 2, ?6)
                 ON CONFLICT (workspace_id, account_id) DO UPDATE
                 SET receipt = excluded.receipt, position = excluded.position,
                     protected_peers = excluded.protected_peers, connection = excluded.connection,
                     last_observed_at = excluded.last_observed_at",
                params![
                    scope.workspace.0,
                    scope.account.0,
                    receipt,
                    batch.position,
                    batch.protected_peers,
                    observed_at
                ],
            )?;

            if changed || ambiguous || coverage.is_some() || !was_receiving {
                events::append(
                    &tx,
                    scope.workspace,
                    Some(scope.account),
                    events::Resource::Archive,
                )?;
            }
            #[cfg(test)]
            if fail_before_commit {
                return Err(ArchiveError::InjectedFailure);
            }
            let _ = fail_before_commit;
            tx.commit()?;
            if changed || ambiguous || coverage.is_some() || !was_receiving {
                let _ = wake.send(());
            }
            Ok(Intake::Committed(receipt))
        })
        .await
    }
}

fn resume(connection: &Connection, scope: AccountScope) -> Result<Resume> {
    Ok(connection.query_row(
        "SELECT receipt, position, protected_peers FROM capture_live WHERE workspace_id = ?1 AND account_id = ?2",
        params![scope.workspace.0, scope.account.0],
        |row| Ok(Resume { receipt: row.get(0)?, position: row.get(1)?, protected_peers: row.get(2)? }),
    ).optional()?.unwrap_or_default())
}

fn live_receipt(connection: &Connection, scope: AccountScope) -> Result<i64> {
    Ok(connection
        .query_row(
            "SELECT receipt FROM capture_live WHERE workspace_id = ?1 AND account_id = ?2",
            params![scope.workspace.0, scope.account.0],
            |row| row.get(0),
        )
        .optional()?
        .unwrap_or_default())
}

fn control_revision(connection: &Connection, scope: AccountScope) -> Result<i64> {
    Ok(connection.query_row(
        "SELECT control_revision FROM work_account WHERE workspace_id = ?1 AND account_id = ?2",
        params![scope.workspace.0, scope.account.0],
        |row| row.get(0),
    )?)
}

fn confirm(connection: &Connection, authority: &LiveAuthority) -> Result<()> {
    let controls = authority.controls;
    if controls.source_enabled
        && !controls.paused
        && work::gate(connection, authority.scope)? == Some(controls)
        && control_revision(connection, authority.scope)? == authority.control_revision
    {
        Ok(())
    } else {
        Err(ArchiveError::StaleWork)
    }
}

fn start_batch(
    connection: &Connection,
    scope: AccountScope,
    controls: Controls,
    origin: Origin,
    delivery: &[u8; 16],
    observed_at: i64,
    receipt: Option<i64>,
) -> Result<i64> {
    Ok(connection.query_row(
        "INSERT INTO capture_batch (workspace_id, account_id, origin, generation,
            policy_revision, observed_at, delivery, live_receipt)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8) RETURNING id",
        params![
            scope.workspace.0,
            scope.account.0,
            origin as i64,
            controls.generation,
            controls.policy_revision,
            observed_at,
            delivery,
            receipt
        ],
        |row| row.get(0),
    )?)
}

#[derive(Copy, Clone, Eq, PartialEq)]
#[repr(i64)]
enum InputOutcome {
    Captured = 1,
    OutsidePolicy = 2,
    OutsideMessageArchive = 3,
    Unresolved = 4,
    Repeated = 5,
}

fn record_input(
    connection: &Connection,
    scope: AccountScope,
    batch: i64,
    ordinal: i64,
    input: Input,
    origin: Origin,
) -> Result<InputOutcome> {
    let (peer, id) = match &input {
        Input::Message(message) => (Some(message.peer), Some(message.id)),
        Input::Unresolved {
            peer, message_id, ..
        } => (*peer, *message_id),
        Input::OutsideMessageArchive => (None, None),
    };
    let chat = peer
        .map(|peer| selected_chat(connection, scope, peer))
        .transpose()?
        .flatten();
    let unresolved = match &input {
        Input::Unresolved { evidence, .. } if peer.is_none() || chat.is_some() => {
            if evidence.len() > MAX_PROTECTED_BYTES {
                return Err(ArchiveError::InvalidBatch);
            }
            Some(evidence.as_slice())
        }
        _ => None,
    };
    let outcome = match &input {
        Input::OutsideMessageArchive => InputOutcome::OutsideMessageArchive,
        Input::Unresolved { .. } if unresolved.is_some() => InputOutcome::Unresolved,
        Input::Message(_) if chat.is_some() => InputOutcome::Captured,
        _ => InputOutcome::OutsidePolicy,
    };
    let kept_peer = peer.filter(|_| outcome != InputOutcome::OutsidePolicy);
    let kept_id = id.filter(|_| outcome != InputOutcome::OutsidePolicy);
    connection.execute(
        "INSERT INTO capture_input VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)",
        params![
            scope.workspace.0,
            scope.account.0,
            batch,
            ordinal,
            outcome as i64,
            kept_peer.map(|peer| peer.kind as i64),
            kept_peer.map(|peer| peer.id),
            kept_id,
            unresolved
        ],
    )?;
    if let (Input::Message(message), Some(chat)) = (input, chat) {
        return record_observation(connection, scope, chat, batch, ordinal, message, origin);
    }
    Ok(outcome)
}

fn selected_chat(
    connection: &Connection,
    scope: AccountScope,
    peer: PeerKey,
) -> Result<Option<ChatId>> {
    Ok(connection.query_row(
        "SELECT source.chat_id FROM chat_source AS source
         JOIN live_capture_interest AS selected
           ON selected.workspace_id = source.workspace_id AND selected.account_id = source.account_id
           AND selected.chat_id = source.chat_id
         WHERE source.workspace_id = ?1 AND source.account_id = ?2 AND source.peer_kind = ?3
           AND source.peer_id = ?4",
        params![scope.workspace.0, scope.account.0, peer.kind as i64, peer.id],
        |row| row.get(0).map(ChatId),
    ).optional()?)
}

struct Current {
    evidence: Evidence,
    identity: Vec<u8>,
    deleted: bool,
    observation: i64,
}

fn current(
    connection: &Connection,
    scope: AccountScope,
    chat: ChatId,
    message: i32,
) -> Result<Option<Current>> {
    Ok(connection.query_row(
        "SELECT observation.stream_kind, observation.stream_id, observation.pts, observation.source_identity,
            observation.deleted, observation.id
         FROM current_message AS current JOIN captured_observation AS observation ON observation.id = current.observation_id
         WHERE current.workspace_id = ?1 AND current.account_id = ?2 AND current.chat_id = ?3
           AND current.message_id = ?4",
        params![scope.workspace.0, scope.account.0, chat.0, message],
        |row| {
            let evidence = match row.get::<_, Option<i64>>(0)? {
                None => Evidence::Unordered,
                Some(1) => Evidence::Transition(Position::Common(row.get(2)?)),
                Some(2) => Evidence::Transition(Position::Channel { id: row.get(1)?, pts: row.get(2)? }),
                Some(kind) => return Err(rusqlite::Error::IntegralValueOutOfRange(0, kind)),
            };
            Ok(Current { evidence, identity: row.get(3)?, deleted: row.get(4)?, observation: row.get(5)? })
        },
    ).optional()?)
}

fn record_observation(
    connection: &Connection,
    scope: AccountScope,
    chat: ChatId,
    batch: i64,
    ordinal: i64,
    message: Message,
    origin: Origin,
) -> Result<InputOutcome> {
    let id = message.id;
    if id <= 0 || message.identity.len() > MAX_PROTECTED_BYTES {
        return Err(ArchiveError::InvalidBatch);
    }
    let position = match message.evidence {
        Evidence::Transition(position) => Some(position.stored()),
        Evidence::Unordered => None,
    };
    if let Some((kind, stream, pts)) = position
        && (pts <= 0
            || (kind == 2
                && (message.peer.kind != crate::policy::PeerKind::Channel
                    || stream != message.peer.id)))
    {
        return Err(ArchiveError::InvalidBatch);
    }

    let repeated = if let Some((kind, stream, pts)) = position {
        connection.query_row(
            "SELECT id FROM captured_observation
             WHERE workspace_id = ?1 AND account_id = ?2 AND chat_id = ?3 AND message_id = ?4
               AND stream_kind = ?5 AND stream_id = ?6 AND pts = ?7 AND source_identity = ?8 LIMIT 1",
            params![scope.workspace.0, scope.account.0, chat.0, id, kind, stream, pts, message.identity],
            |row| row.get(0),
        ).optional()?
    } else {
        None
    };
    let prior = current(connection, scope, chat, id)?;
    let deleted = matches!(message.state, State::Deleted);
    let disposition = prior.as_ref().map_or(Projection::Current, |prior| {
        project(
            prior.evidence,
            message.evidence,
            origin,
            prior.identity == message.identity,
            prior.deleted,
            deleted,
        )
    });
    let repeated = repeated.or_else(|| {
        prior
            .as_ref()
            .filter(|_| disposition == Projection::Repeated)
            .map(|prior| prior.observation)
    });
    if let Some(repeated) = repeated {
        connection.execute(
            "UPDATE capture_input SET outcome = ?5
             WHERE workspace_id = ?1 AND account_id = ?2 AND batch_id = ?3 AND ordinal = ?4",
            params![
                scope.workspace.0,
                scope.account.0,
                batch,
                ordinal,
                InputOutcome::Repeated as i64
            ],
        )?;
        connection.execute(
            "INSERT INTO capture_replay VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
            params![
                scope.workspace.0,
                scope.account.0,
                batch,
                ordinal,
                chat.0,
                id,
                repeated
            ],
        )?;
        return Ok(InputOutcome::Repeated);
    }

    let (text, sent, edited, outgoing, reply_to, sender, media) = match message.state {
        State::Present {
            text,
            sent_at,
            edited_at,
            outgoing,
            reply_to,
            sender,
            media,
        } => {
            if text.len() > super::MAX_MESSAGE_BYTES || media.len() > MAX_INPUTS {
                return Err(ArchiveError::InvalidBatch);
            }
            (
                Some(text),
                sent_at,
                edited_at,
                outgoing,
                reply_to,
                sender,
                media,
            )
        }
        State::Deleted => (None, None, None, None, None, None, Vec::new()),
    };
    let sender_key = sender.as_ref().map(|sender| sender.peer);
    let observation = connection.query_row(
        "INSERT INTO captured_observation (workspace_id, account_id, chat_id, message_id,
            batch_id, ordinal, disposition, deleted, body, sent_at, edited_at, sender_kind,
            sender_id, sender_display, stream_kind, stream_id, pts, source_identity, outgoing, reply_to)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, ?19, ?20)
         RETURNING id",
        params![
            scope.workspace.0,
            scope.account.0,
            chat.0,
            id,
            batch,
            ordinal,
            disposition as i64,
            deleted,
            text,
            sent,
            edited,
            sender_key.map(|peer| peer.kind as i64),
            sender_key.map(|peer| peer.id),
            sender.and_then(|sender| sender.display),
            position.map(|p| p.0),
            position.map(|p| p.1),
            position.map(|p| p.2),
            message.identity, outgoing, reply_to
        ],
        |row| row.get::<_, i64>(0),
    )?;

    if disposition == Projection::Current {
        connection.execute(
            "INSERT INTO current_message VALUES (?1, ?2, ?3, ?4, ?5)
             ON CONFLICT (workspace_id, account_id, chat_id, message_id)
             DO UPDATE SET observation_id = excluded.observation_id",
            params![scope.workspace.0, scope.account.0, chat.0, id, observation],
        )?;
    }
    for (ordinal, media) in media.into_iter().enumerate() {
        let downloadable = media.locator.is_some();
        let media_id = connection.query_row(
            "INSERT INTO captured_media (observation_id, ordinal, kind, source_id, mime, filename,
                size, protected_locator, protected_metadata) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9) RETURNING id",
            params![
                observation,
                ordinal as i64,
                media.kind as i64,
                media.source_id,
                media.mime,
                media.filename,
                media.size,
                media.locator,
                media.metadata
            ],
            |row| row.get::<_, i64>(0),
        )?;
        if downloadable {
            let (job, _) = work::enqueue(
                connection,
                &JobSpec {
                    scope,
                    kind: WorkKind::Media,
                    target: format!("media:{media_id}"),
                    parameters_version: 1,
                },
            )?;
            policy::bind(connection, job, scope, chat)?;
        }
    }
    Ok(if disposition == Projection::Unresolved {
        InputOutcome::Unresolved
    } else {
        InputOutcome::Captured
    })
}

fn reconciliation(connection: &Connection, scope: AccountScope, now: i64) -> Result<bool> {
    let chats = connection.prepare(
        "SELECT selected.chat_id FROM live_capture_interest AS selected
         WHERE selected.workspace_id = ?1 AND selected.account_id = ?2
         AND NOT EXISTS (
             SELECT 1 FROM work_chat AS bound JOIN archive_jobs AS job ON job.id = bound.job_id
             WHERE bound.workspace_id = selected.workspace_id AND bound.account_id = selected.account_id
             AND bound.chat_id = selected.chat_id AND job.kind = 2 AND job.status BETWEEN 1 AND 5
         ) ORDER BY selected.chat_id",
    )?.query_map(params![scope.workspace.0, scope.account.0], |row| row.get(0).map(ChatId))?
      .collect::<rusqlite::Result<Vec<_>>>()?;
    let mut changed = false;
    for chat in chats {
        let (job, created) = work::enqueue(
            connection,
            &JobSpec {
                scope,
                kind: WorkKind::Reconciliation,
                target: format!("chat:{}:interval:{}", chat.0, now.div_euclid(5 * 60)),
                parameters_version: 1,
            },
        )?;
        policy::bind(connection, job, scope, chat)?;
        changed |= created;
    }
    Ok(changed)
}

fn observe_coverage(
    connection: &Connection,
    scope: AccountScope,
    coverage: Coverage,
    observed_at: i64,
    batch: Option<i64>,
) -> Result<()> {
    connection.execute(
        "INSERT INTO capture_coverage (workspace_id, account_id, reason, observed_at, batch_id)
         VALUES (?1, ?2, ?3, ?4, ?5)",
        params![
            scope.workspace.0,
            scope.account.0,
            coverage as i64,
            observed_at,
            batch
        ],
    )?;
    Ok(())
}

#[cfg(test)]
#[path = "capture_tests.rs"]
mod tests;
