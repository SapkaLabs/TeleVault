use std::sync::Arc;

use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

use super::{AccountId, AccountScope, Archive, ArchiveError, Result, WorkspaceId, events, work};
use crate::{
    capture::MediaKind,
    media::{
        BlobDigest, CHUNK_BYTES, Chunk, MediaEffect, MediaId, MediaPlan, MediaSource, ObjectKey,
        Original, Phase, RESUME_MARGIN, STORE_RESERVE, SafeType,
    },
    policy::{PeerKey, PeerKind},
    work::{JobId, Lease, Outcome, Publication, WorkKind},
};

impl Archive {
    pub async fn media_store_initialized(&self) -> Result<bool> {
        self.execute(|connection| {
            Ok(connection.query_row(
                "SELECT EXISTS(SELECT 1 FROM media_store_state)",
                [],
                |row| row.get(0),
            )?)
        })
        .await
    }

    pub async fn mark_media_store_initialized(&self) -> Result<()> {
        self.execute(|connection| {
            connection.execute("INSERT OR IGNORE INTO media_store_state VALUES (1)", [])?;
            Ok(())
        })
        .await
    }

    pub async fn reserve_media(&self, lease: &Lease, free: u64) -> Result<Option<MediaPlan>> {
        let lease = lease.clone();
        let epoch = Arc::clone(&self.process_epoch);
        let new_key = ObjectKey::generate()?;
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            work::confirm_lease(&tx, &lease, &epoch)?;
            let id = media_id(&lease)?;
            let source = source(&tx, &lease, id)?;
            tx.execute(
                "INSERT OR IGNORE INTO retained_original (media_id, job_id, object_key, manifest)
                 VALUES (?1, ?2, ?3, ?4)",
                params![id.0, lease.job.0, new_key.as_str(), &[0_u8; 32]],
            )?;
            let plan = plan(&tx, source, lease.job.0)?;
            if plan.phase == Phase::Receiving {
                let remaining = required_bytes(plan.source.declared_length, plan.received)?;
                let others = reserved_by_other_jobs(&tx, lease.job.0)?;
                let required = STORE_RESERVE
                    .saturating_add(others)
                    .saturating_add(remaining);
                if free < required {
                    tx.execute(
                        "UPDATE retained_original SET reserved = 0 WHERE media_id = ?1",
                        [id.0],
                    )?;
                    tx.commit()?;
                    return Ok(None);
                }
                tx.execute(
                    "UPDATE retained_original SET reserved = ?2 WHERE media_id = ?1",
                    params![id.0, db_bytes(remaining)?],
                )?;
            }
            tx.commit()?;
            Ok(Some(plan))
        })
        .await
    }

    pub async fn finish_media(&self, lease: Lease, effect: MediaEffect) -> Result<Publication> {
        let progress = if matches!(effect, MediaEffect::Attach) {
            Outcome::Complete
        } else {
            Outcome::Progress(
                lease
                    .progress
                    .checked_add(1)
                    .ok_or(ArchiveError::InvalidWork)?,
            )
        };
        self.finish_with(lease, progress, move |connection, lease| {
            let id = media_id(lease)?;
            let current = plan(connection, source(connection, lease, id)?, lease.job.0)?;
            apply(connection, current, effect)
        })
        .await
    }

    pub async fn release_media_waits(&self, free: u64) -> Result<()> {
        self.check_media_waits(free, None, || Ok(()))
            .await
            .map(|_| ())
    }

    pub async fn recheck_media_wait<Permit>(
        &self,
        workspace: WorkspaceId,
        job: JobId,
        free: u64,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<()> {
        if self
            .check_media_waits(free, Some((workspace, job)), allow)
            .await?
        {
            Ok(())
        } else {
            Err(ArchiveError::StaleWork)
        }
    }

    async fn check_media_waits<Permit>(
        &self,
        free: u64,
        target: Option<(WorkspaceId, JobId)>,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<bool> {
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = allow()?;
            let waiting = tx.prepare(
                "SELECT job.id, job.workspace_id, job.account_id, media.size, transfer.received,
                        transfer.phase
                 FROM archive_jobs AS job
                 JOIN work_account owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
                 JOIN work_chat bound ON bound.job_id = job.id
                 JOIN chats chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
                    AND chat.id = bound.chat_id
                 LEFT JOIN retained_original transfer ON transfer.job_id = job.id
                 LEFT JOIN captured_media media ON media.id = transfer.media_id
                 WHERE job.kind = 3 AND job.status = 4 AND job.wait_reason IN (3, 4)
                   AND owner.source_enabled AND NOT owner.paused AND chat.selected
                   AND (?1 IS NULL OR (job.id = ?1 AND job.workspace_id = ?2))
                 ORDER BY job.id LIMIT 64",
            )?.query_map(params![target.map(|item| item.1.0), target.map(|item| item.0.0)], |row| Ok((
                row.get::<_, i64>(0)?,
                AccountScope { workspace: WorkspaceId(row.get(1)?), account: AccountId(row.get(2)?) },
                optional_unsigned(row, 3)?,
                optional_unsigned(row, 4)?.unwrap_or_default(),
                row.get::<_, Option<i64>>(5)?,
            )))?.collect::<rusqlite::Result<Vec<_>>>()?;
            let mut changed = false;
            for (job, scope, length, received, phase) in waiting {
                let needed = if phase.is_none_or(|phase| phase == Phase::Receiving as i64) {
                    required_bytes(length, received)?
                } else { 0 };
                let others = reserved_by_other_jobs(&tx, job)?;
                let threshold = STORE_RESERVE.saturating_add(RESUME_MARGIN)
                    .saturating_add(others).saturating_add(needed);
                if free < threshold { continue; }
                tx.execute("UPDATE archive_jobs SET status = 1, wait_reason = NULL, eligible_at = 0 WHERE id = ?1", [job])?;
                events::append(&tx, scope.workspace, Some(scope.account), events::Resource::Work)?;
                changed = true;
            }
            tx.commit()?;
            if changed { let _ = wake.send(()); }
            Ok(changed)
        }).await
    }

    pub async fn retained_original(&self, scope: AccountScope, id: MediaId) -> Result<Original> {
        self.execute(move |connection| {
            connection.query_row(
                "SELECT transfer.object_key, transfer.received, transfer.manifest, transfer.safe_type, media.filename
                 FROM retained_original AS transfer JOIN captured_media media ON media.id = transfer.media_id
                 JOIN captured_observation observation ON observation.id = media.observation_id
                 WHERE transfer.media_id = ?1 AND transfer.phase = 5 AND NOT transfer.damaged
                   AND observation.workspace_id = ?2 AND observation.account_id = ?3",
                params![id.0, scope.workspace.0, scope.account.0],
                |row| Ok(Original {
                    id, key: read_key(row.get(0)?)?, length: unsigned(row, 1)?, manifest: read_digest(row.get(2)?)?,
                    safe_type: row.get::<_, Option<i64>>(3)?.map(SafeType::from_db).transpose()?,
                    filename: row.get(4)?,
                }),
            ).optional()?.ok_or(ArchiveError::NotFound)
        }).await
    }

    pub async fn mark_original_damaged(&self, scope: AccountScope, id: MediaId) -> Result<()> {
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let changed = tx.execute(
                "UPDATE retained_original SET damaged = 1 WHERE media_id = ?1 AND phase = 5 AND NOT damaged
                 AND EXISTS (SELECT 1 FROM captured_media media JOIN captured_observation observation
                      ON observation.id = media.observation_id
                      WHERE media.id = retained_original.media_id AND observation.workspace_id = ?2
                        AND observation.account_id = ?3)",
                params![id.0, scope.workspace.0, scope.account.0],
            )?;
            if changed != 0 {
                tx.execute(
                    "UPDATE archive_jobs SET status = 5, wait_reason = 7
                     WHERE id = (SELECT job_id FROM retained_original WHERE media_id = ?1)",
                    [id.0],
                )?;
                events::append(&tx, scope.workspace, Some(scope.account), events::Resource::Work)?;
            }
            tx.commit()?;
            if changed != 0 { let _ = wake.send(()); }
            Ok(())
        }).await
    }

    pub async fn retained_chunk(
        &self,
        scope: AccountScope,
        id: MediaId,
        offset: u64,
    ) -> Result<Chunk> {
        self.execute(move |connection| {
            connection.query_row(
                "SELECT chunk.offset, chunk.len, chunk.digest
                 FROM retained_chunk chunk JOIN retained_original transfer ON transfer.media_id = chunk.media_id
                 JOIN captured_media media ON media.id = transfer.media_id
                 JOIN captured_observation observation ON observation.id = media.observation_id
                 WHERE chunk.media_id = ?1 AND chunk.offset = ?2 AND transfer.phase = 5 AND NOT transfer.damaged
                   AND observation.workspace_id = ?3 AND observation.account_id = ?4",
                params![id.0, db_bytes(offset)?, scope.workspace.0, scope.account.0],
                read_chunk,
            ).optional()?.ok_or(ArchiveError::NotFound)
        }).await
    }
}

fn media_id(lease: &Lease) -> Result<MediaId> {
    match (
        lease.kind,
        lease
            .target
            .strip_prefix("media:")
            .and_then(|value| value.parse::<i64>().ok()),
    ) {
        (WorkKind::Media, Some(id)) if id > 0 => Ok(MediaId(id)),
        _ => Err(ArchiveError::InvalidWork),
    }
}

fn source(connection: &Connection, lease: &Lease, id: MediaId) -> Result<MediaSource> {
    let scope = lease.scope;
    connection
        .query_row(
            "SELECT source.peer_kind, source.peer_id, observation.message_id, media.ordinal,
                media.kind, media.source_id, media.size,
                COALESCE(transfer.refreshed_locator, media.protected_locator), media.mime, media.filename
         FROM captured_media media
         JOIN captured_observation observation ON observation.id = media.observation_id
         JOIN work_chat bound ON bound.job_id = ?1 AND bound.workspace_id = observation.workspace_id
             AND bound.account_id = observation.account_id AND bound.chat_id = observation.chat_id
         LEFT JOIN retained_original transfer ON transfer.media_id = media.id
         JOIN chat_source source ON source.workspace_id = observation.workspace_id
             AND source.account_id = observation.account_id AND source.chat_id = observation.chat_id
         WHERE media.id = ?2 AND observation.workspace_id = ?3 AND observation.account_id = ?4
           AND media.protected_locator IS NOT NULL",
            params![lease.job.0, id.0, scope.workspace.0, scope.account.0],
            |row| {
                let kind = match row.get::<_, i64>(4)? {
                    1 => MediaKind::Photo,
                    2 => MediaKind::Document,
                3 => MediaKind::Other,
                    value => return Err(rusqlite::Error::IntegralValueOutOfRange(4, value)),
                };
                Ok(MediaSource {
                    id,
                    peer: PeerKey {
                        kind: PeerKind::from_db(row.get(0)?)?,
                        id: row.get(1)?,
                    },
                    message_id: row.get(2)?,
                    ordinal: usize::try_from(unsigned(row, 3)?).map_err(|_| rusqlite::Error::IntegralValueOutOfRange(3, -1))?,
                    kind,
                    source_id: row.get(5)?,
                    declared_length: optional_unsigned(row, 6)?,
                    locator: row.get(7)?,
                    mime: row.get(8)?,
                    filename: row.get(9)?,
                })
            },
        )
        .optional()?
        .ok_or(ArchiveError::InvalidWork)
}

fn plan(connection: &Connection, source: MediaSource, job: i64) -> Result<MediaPlan> {
    let (key, phase, received, checked, manifest, source_variant) = connection.query_row(
        "SELECT object_key, phase, received, checked, manifest, source_variant FROM retained_original WHERE media_id = ?1 AND job_id = ?2",
        params![source.id.0, job],
        |row| Ok((read_key(row.get(0)?)?, Phase::from_db(row.get(1)?)?, unsigned(row, 2)?, unsigned(row, 3)?, read_digest(row.get(4)?)?, row.get::<_, Option<Vec<u8>>>(5)?.map(read_digest).transpose()?)),
    ).optional()?.ok_or(ArchiveError::InvalidWork)?;
    let next =
        if matches!(phase, Phase::VerifyStage | Phase::VerifyPublished) && checked < received {
            Some(connection.query_row(
            "SELECT offset, len, digest FROM retained_chunk WHERE media_id = ?1 AND offset = ?2",
            params![source.id.0, db_bytes(checked)?], read_chunk,
        )?)
        } else {
            None
        };
    Ok(MediaPlan {
        source,
        key,
        phase,
        received,
        checked,
        manifest,
        next,
        source_variant,
    })
}

fn apply(connection: &Connection, plan: MediaPlan, effect: MediaEffect) -> Result<()> {
    let id = plan.source.id.0;
    match (plan.phase, effect) {
        (
            Phase::Receiving,
            MediaEffect::Receive {
                offset,
                chunk,
                complete,
                manifest,
                safe_type,
                source_variant,
                refreshed_locator,
            },
        ) => {
            if offset != plan.received
                || (!complete && chunk.is_none())
                || plan
                    .source_variant
                    .is_some_and(|prior| prior != source_variant)
            {
                return Err(ArchiveError::InvalidWork);
            }
            let received = if let Some(chunk) = chunk {
                if chunk.offset != offset
                    || chunk.len == 0
                    || chunk.len > CHUNK_BYTES
                    || (!complete && chunk.len != CHUNK_BYTES)
                {
                    return Err(ArchiveError::InvalidWork);
                }
                connection.execute(
                    "INSERT INTO retained_chunk VALUES (?1, ?2, ?3, ?4)",
                    params![id, db_bytes(offset)?, chunk.len as i64, chunk.digest.0],
                )?;
                offset
                    .checked_add(chunk.len as u64)
                    .ok_or(ArchiveError::InvalidWork)?
            } else {
                offset
            };
            if plan
                .source
                .declared_length
                .is_some_and(|declared| received > declared || (complete && received != declared))
            {
                return Err(ArchiveError::InvalidWork);
            }
            let phase = if complete {
                Phase::VerifyStage
            } else {
                Phase::Receiving
            };
            let reserved = if complete {
                0
            } else {
                plan.source
                    .declared_length
                    .map(|length| length - received)
                    .unwrap_or_default()
            };
            connection.execute(
                "UPDATE retained_original SET received = ?2, manifest = ?3, phase = ?4, reserved = ?5,
                    safe_type = COALESCE(safe_type, ?6), source_variant = ?7,
                    refreshed_locator = COALESCE(?8, refreshed_locator) WHERE media_id = ?1",
                params![id, db_bytes(received)?, manifest.0, phase as i64, db_bytes(reserved)?, safe_type.map(|value| value as i64), source_variant.0, refreshed_locator],
            )?;
        }
        (Phase::VerifyStage | Phase::VerifyPublished, MediaEffect::Verify { cursor }) => {
            let expected = plan
                .next
                .as_ref()
                .map(|chunk| chunk.offset + chunk.len as u64)
                .unwrap_or(plan.checked);
            if cursor != expected {
                return Err(ArchiveError::InvalidWork);
            }
            if plan.phase == Phase::VerifyStage && cursor == plan.received {
                connection.execute(
                    "UPDATE retained_original SET phase = 3, checked = ?2 WHERE media_id = ?1",
                    params![id, db_bytes(cursor)?],
                )?;
            } else {
                connection.execute(
                    "UPDATE retained_original SET checked = ?2 WHERE media_id = ?1",
                    params![id, db_bytes(cursor)?],
                )?;
            }
        }
        (Phase::Publish, MediaEffect::Publish) => {
            connection.execute(
                "UPDATE retained_original SET phase = 4, checked = 0 WHERE media_id = ?1",
                [id],
            )?;
        }
        (Phase::VerifyPublished, MediaEffect::Attach) if plan.checked == plan.received => {
            connection.execute(
                "UPDATE retained_original SET phase = 5 WHERE media_id = ?1",
                [id],
            )?;
        }
        _ => return Err(ArchiveError::InvalidWork),
    }
    Ok(())
}

fn required_bytes(length: Option<u64>, offset: u64) -> Result<u64> {
    match length {
        Some(length) => length.checked_sub(offset).ok_or(ArchiveError::InvalidWork),
        None => Ok(CHUNK_BYTES as u64),
    }
}

fn reserved_by_other_jobs(connection: &Connection, current: i64) -> Result<u64> {
    Ok(connection.query_row(
        "SELECT COALESCE(SUM(transfer.reserved), 0) FROM retained_original transfer
         JOIN archive_jobs job ON job.id = transfer.job_id
         JOIN work_account owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
         JOIN work_chat bound ON bound.job_id = job.id
         JOIN chats chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
           AND chat.id = bound.chat_id
         WHERE transfer.job_id <> ?1 AND job.status IN (1, 2, 3)
           AND owner.source_enabled AND NOT owner.paused AND chat.selected",
        [current], |row| unsigned(row, 0),
    )?)
}

fn db_bytes(value: u64) -> Result<i64> {
    i64::try_from(value).map_err(|_| ArchiveError::InvalidWork)
}

pub(super) fn unsigned(row: &rusqlite::Row<'_>, position: usize) -> rusqlite::Result<u64> {
    let value = row.get::<_, i64>(position)?;
    u64::try_from(value).map_err(|_| rusqlite::Error::IntegralValueOutOfRange(position, value))
}

fn optional_unsigned(row: &rusqlite::Row<'_>, position: usize) -> rusqlite::Result<Option<u64>> {
    row.get::<_, Option<i64>>(position)?
        .map(|value| {
            u64::try_from(value)
                .map_err(|_| rusqlite::Error::IntegralValueOutOfRange(position, value))
        })
        .transpose()
}

pub(super) fn read_chunk(row: &rusqlite::Row<'_>) -> rusqlite::Result<Chunk> {
    Ok(Chunk {
        offset: unsigned(row, 0)?,
        len: usize::try_from(unsigned(row, 1)?)
            .map_err(|_| rusqlite::Error::IntegralValueOutOfRange(1, -1))?,
        digest: read_digest(row.get(2)?)?,
    })
}

pub(super) fn read_key(value: String) -> rusqlite::Result<ObjectKey> {
    ObjectKey::parse(value).map_err(|error| {
        rusqlite::Error::FromSqlConversionFailure(0, rusqlite::types::Type::Text, Box::new(error))
    })
}

pub(super) fn read_digest(value: Vec<u8>) -> rusqlite::Result<BlobDigest> {
    <[u8; 32]>::try_from(value)
        .map(BlobDigest)
        .map_err(|value| rusqlite::Error::IntegralValueOutOfRange(0, value.len() as i64))
}

#[cfg(all(test, windows))]
#[path = "media_tests.rs"]
mod tests;
