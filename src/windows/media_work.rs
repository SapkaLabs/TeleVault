use std::{future::Future, pin::Pin, sync::Arc, time::Duration};

use sha2::{Digest, Sha256};

use crate::{
    accounts::{Accounts, model::Problem, transport::MediaError},
    archive::{Archive, ArchiveError},
    media::{
        BlobDigest, CHUNK_BYTES, Chunk, MediaEffect, MediaPlan, Phase, STORE_RESERVE, SafeType,
    },
    work::{Condition, Lease, Outcome, WorkKind, WorkResult, Worker},
};

use super::media::{MediaStore, StoreError};

const WAIT_SCAN: Duration = Duration::from_secs(30);
const FETCH_TIMEOUT: Duration = Duration::from_secs(25);

pub struct ArchiveWorkers {
    pub archive: Archive,
    pub accounts: Accounts,
    pub media: Arc<MediaStore>,
}

impl ArchiveWorkers {
    pub async fn recheck_storage(&self) -> Result<(), ArchiveError> {
        if self.supported().is_empty() {
            return std::future::pending().await;
        }
        let mut retry = tokio::time::interval(WAIT_SCAN);
        retry.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            retry.tick().await;
            let space = tokio::task::block_in_place(|| self.media.free_space());
            if let Ok(free) = space {
                match self.archive.release_media_waits(free).await {
                    Ok(()) | Err(ArchiveError::WriterUnavailable) => {}
                    Err(error) => return Err(error),
                }
            }
        }
    }

    async fn save_original(&self, lease: Lease) -> WorkResult {
        let free = match tokio::task::block_in_place(|| self.media.free_space()) {
            Ok(free) => free,
            Err(error) => return storage_outcome(error).into(),
        };
        let plan = match self.archive.reserve_media(&lease, free).await {
            Ok(Some(plan)) => plan,
            Ok(None) => return Outcome::Wait(Condition::StoragePressure).into(),
            Err(ArchiveError::StaleWork | ArchiveError::WriterUnavailable) => {
                return Outcome::Yield.into();
            }
            Err(ArchiveError::InvalidWork | ArchiveError::NotFound) => {
                return Outcome::IntegrityFailure.into();
            }
            Err(_) => return Outcome::Unexpected.into(),
        };

        let effect = if plan.phase == Phase::Receiving {
            self.receive(&lease, &plan).await
        } else {
            tokio::task::block_in_place(|| self.verify_or_publish(&plan)).map_err(storage_outcome)
        };

        match effect {
            Ok(effect) => WorkResult::Media(effect),
            Err(outcome) => outcome.into(),
        }
    }

    async fn receive(&self, lease: &Lease, plan: &MediaPlan) -> Result<MediaEffect, Outcome> {
        let source = self
            .accounts
            .source_for_lease(lease)
            .await
            .ok_or(Outcome::Wait(Condition::Authorization))?;
        let chunk = tokio::time::timeout(
            FETCH_TIMEOUT,
            source.media(&plan.source, plan.received, plan.source_variant),
        )
        .await
        .map_err(|_| Outcome::Unexpected)?
        .map_err(source_outcome)?;
        if chunk.bytes.len() > CHUNK_BYTES
            || (!chunk.completed && chunk.bytes.len() != CHUNK_BYTES)
            || plan
                .source_variant
                .is_some_and(|expected| expected != chunk.variant)
        {
            return Err(Outcome::IntegrityFailure);
        }
        let end = plan
            .received
            .checked_add(chunk.bytes.len() as u64)
            .ok_or(Outcome::IntegrityFailure)?;
        if plan
            .source
            .declared_length
            .is_some_and(|length| end > length || (chunk.completed && end != length))
        {
            return Err(Outcome::IntegrityFailure);
        }
        tokio::task::block_in_place(|| {
            if self.media.free_space()? < STORE_RESERVE.saturating_add(chunk.bytes.len() as u64) {
                return Err(StoreError::Pressure);
            }
            self.media
                .stage_chunk(&plan.key, plan.received, &chunk.bytes)
        })
        .map_err(storage_outcome)?;
        let safe_type = if plan.received == 0 {
            SafeType::for_prefix(&chunk.bytes)
        } else {
            None
        };
        let block = (!chunk.bytes.is_empty()).then(|| Chunk {
            offset: plan.received,
            len: chunk.bytes.len(),
            digest: BlobDigest(Sha256::digest(&chunk.bytes).into()),
        });
        let manifest = if let Some(block) = block {
            let mut hash = Sha256::new();
            hash.update(plan.manifest.0);
            hash.update(block.offset.to_le_bytes());
            hash.update((block.len as u64).to_le_bytes());
            hash.update(block.digest.0);
            BlobDigest(hash.finalize().into())
        } else {
            plan.manifest
        };
        Ok(MediaEffect::Receive {
            offset: plan.received,
            chunk: block,
            complete: chunk.completed,
            manifest,
            safe_type,
            source_variant: chunk.variant,
            refreshed_locator: chunk.refreshed_locator,
        })
    }

    fn verify_or_publish(&self, plan: &MediaPlan) -> Result<MediaEffect, StoreError> {
        match plan.phase {
            Phase::VerifyStage => {
                let cursor = if let Some(chunk) = plan.next {
                    self.media
                        .verify_staged_chunk(&plan.key, plan.received, chunk)?;
                    chunk.offset + chunk.len as u64
                } else {
                    self.media.confirm_stage(&plan.key, plan.received)?;
                    plan.checked
                };
                Ok(MediaEffect::Verify { cursor })
            }
            Phase::Publish => {
                self.media.publish(&plan.key)?;
                Ok(MediaEffect::Publish)
            }
            Phase::VerifyPublished => {
                let mut file = self.media.read(&plan.key, plan.received)?;
                if let Some(chunk) = plan.next {
                    file.chunk(chunk)?;
                    Ok(MediaEffect::Verify {
                        cursor: chunk.offset + chunk.len as u64,
                    })
                } else {
                    Ok(MediaEffect::Attach)
                }
            }
            Phase::Receiving | Phase::Available => Err(StoreError::Integrity),
        }
    }
}

impl Worker for ArchiveWorkers {
    fn supported(&self) -> &[WorkKind] {
        if self.accounts.supported().is_empty() {
            &[]
        } else {
            &[
                WorkKind::Reconciliation,
                WorkKind::Media,
                WorkKind::Backfill,
            ]
        }
    }

    fn run(&self, lease: Lease) -> Pin<Box<dyn Future<Output = WorkResult> + Send + '_>> {
        if lease.kind == WorkKind::Media {
            Box::pin(self.save_original(lease))
        } else {
            self.accounts.run(lease)
        }
    }
}

fn source_outcome(error: MediaError) -> Outcome {
    match error {
        MediaError::Inaccessible | MediaError::ReferenceExpired => Outcome::SourceUnavailable,
        MediaError::Integrity => Outcome::IntegrityFailure,
        MediaError::Temporary(Problem::FreshLoginRequired) => {
            Outcome::Wait(Condition::Authorization)
        }
        MediaError::Temporary(Problem::Wait { retry_at }) => Outcome::TelegramWait {
            until: i64::try_from(retry_at).unwrap_or(i64::MAX),
        },
        MediaError::Temporary(_) => Outcome::Unexpected,
    }
}

fn storage_outcome(error: StoreError) -> Outcome {
    match error {
        StoreError::Missing => Outcome::Wait(Condition::StorageMissing),
        StoreError::Pressure => Outcome::Wait(Condition::StoragePressure),
        StoreError::Integrity => Outcome::IntegrityFailure,
        StoreError::Io(error) if error.kind() == std::io::ErrorKind::PermissionDenied => {
            Outcome::IntegrityFailure
        }
        StoreError::Io(_) => Outcome::Unexpected,
    }
}
