use std::{
    sync::Arc,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};

use serde::{Deserialize, Serialize};

use crate::{
    archive::{AccountScope, Archive, ArchiveError},
    capture::HistoryPage,
};

pub const LEASE_DURATION: Duration = Duration::from_secs(30);
const RENEW_INTERVAL: Duration = Duration::from_secs(10);
const SCAN_INTERVAL: Duration = Duration::from_secs(1);

#[derive(Clone, Copy, Debug, Deserialize, Eq, PartialEq, Serialize)]
#[serde(transparent)]
pub struct JobId(pub i64);

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum WorkKind {
    Projection = 1,
    Reconciliation = 2,
    Media = 3,
    Backfill = 4,
}

impl WorkKind {
    pub(crate) fn from_sql(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Projection),
            2 => Ok(Self::Reconciliation),
            3 => Ok(Self::Media),
            4 => Ok(Self::Backfill),
            _ => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum Status {
    Ready = 1,
    Running = 2,
    RetryScheduled = 3,
    Waiting = 4,
    NeedsAttention = 5,
    SourceUnavailable = 6,
    Complete = 7,
    Cancelled = 8,
    Paused = 9, // Projection of a durable owner control.
}

impl Status {
    pub(crate) fn from_sql(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Ready),
            2 => Ok(Self::Running),
            3 => Ok(Self::RetryScheduled),
            4 => Ok(Self::Waiting),
            5 => Ok(Self::NeedsAttention),
            6 => Ok(Self::SourceUnavailable),
            7 => Ok(Self::Complete),
            8 => Ok(Self::Cancelled),
            _ => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq, Serialize)]
#[serde(rename_all = "snake_case")]
#[repr(i64)]
pub enum Condition {
    Offline = 1,
    Telegram = 2,
    StoragePressure = 3,
    StorageMissing = 4,
    Authorization = 5,
    HistoricalBytes = 6,
    IntegrityRepair = 7,
}

impl Condition {
    pub(crate) fn from_sql(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Offline),
            2 => Ok(Self::Telegram),
            3 => Ok(Self::StoragePressure),
            4 => Ok(Self::StorageMissing),
            5 => Ok(Self::Authorization),
            6 => Ok(Self::HistoricalBytes),
            7 => Ok(Self::IntegrityRepair),
            _ => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }
}

pub struct JobSpec {
    pub scope: AccountScope,
    pub kind: WorkKind,
    pub target: String,
    pub parameters_version: i64,
}

impl JobSpec {
    pub(crate) fn valid(&self) -> bool {
        !self.target.is_empty()
            && self.target.len() <= 128
            && self
                .target
                .bytes()
                .all(|byte| byte.is_ascii_alphanumeric() || b"-_:/.".contains(&byte))
            && self.parameters_version > 0
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Controls {
    pub generation: i64,
    pub policy_revision: i64,
    pub source_enabled: bool,
    pub paused: bool,
}

#[derive(Clone)]
pub struct Lease {
    pub job: JobId,
    pub scope: AccountScope,
    pub kind: WorkKind,
    pub target: String,
    pub parameters_version: i64,
    pub progress: i64,
    pub attempt: i64,
    pub(crate) process_epoch: Arc<str>,
    pub(crate) controls: Controls,
    pub(crate) deadline: Instant,
}

#[derive(Clone, Copy, Debug)]
pub enum Outcome {
    Complete,
    Progress(i64),
    Unexpected,
    Wait(Condition),
    TelegramWait {
        until: i64,
    },
    SourceUnavailable,
    IntegrityFailure,
    /// A graceful shutdown or deliberate suspension keeps the retry budget.
    Yield,
    Cancelled,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Publication {
    Applied,
    AlreadyComplete,
}

#[derive(Debug, Serialize)]
pub struct JobView {
    pub original: Option<AvailableOriginal>,
    pub id: JobId,
    pub account: crate::archive::AccountId,
    pub account_name: String,
    pub kind: WorkKind,
    pub status: Status,
    pub condition: Option<Condition>,
    pub progress: i64,
    pub failures: i64,
    pub eligible_at: i64,
}

#[derive(Debug, Serialize)]
pub struct AvailableOriginal {
    pub id: i64,
    pub mime: Option<&'static str>,
}

pub(crate) fn utc_now() -> i64 {
    let seconds = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs();
    i64::try_from(seconds).unwrap_or(i64::MAX)
}

pub enum WorkResult {
    Outcome(Outcome),
    History(HistoryPage),
    Media(crate::media::MediaEffect),
}

impl From<Outcome> for WorkResult {
    fn from(outcome: Outcome) -> Self {
        Self::Outcome(outcome)
    }
}

pub struct Scheduler {
    archive: Archive,
    worker: Arc<dyn Worker>,
}

pub trait Worker: Send + Sync + 'static {
    fn supported(&self) -> &[WorkKind];
    fn run(&self, lease: Lease) -> std::pin::Pin<Box<dyn Future<Output = WorkResult> + Send + '_>>;
}

impl Scheduler {
    pub fn new(archive: Archive, worker: Arc<dyn Worker>) -> Self {
        Self { archive, worker }
    }

    pub async fn run(
        self,
        mut shutdown: tokio::sync::watch::Receiver<bool>,
    ) -> Result<(), ArchiveError> {
        let mut changes = self.archive.subscribe();
        let mut active = tokio::task::JoinSet::new();
        let mut running =
            std::collections::HashMap::<tokio::task::Id, (AccountScope, WorkKind)>::new();
        let mut ticks = tokio::time::interval(SCAN_INTERVAL);
        ticks.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);

        while !*shutdown.borrow() {
            // A busy writer leaves work in SQLite. The fallback timer reconciles even
            // after a lost notification or a transient queue-admission failure.
            while active.len() < 2 {
                let mut accounts = running.values().map(|&(scope, _)| scope);
                let busy = [accounts.next(), accounts.next()];
                let backfill = running
                    .values()
                    .any(|&(_, kind)| kind == WorkKind::Backfill);
                let lease = match self
                    .archive
                    .claim_available(self.worker.supported(), busy, backfill)
                    .await
                {
                    Ok(Some(lease)) => lease,
                    Ok(None) | Err(ArchiveError::WriterUnavailable) => break,
                    Err(error) => return Err(error),
                };
                let archive = self.archive.clone();
                let worker = Arc::clone(&self.worker);
                let shutdown = shutdown.clone();
                let identity = (lease.scope, lease.kind);
                let task =
                    active.spawn(async move { execute(archive, worker, lease, shutdown).await });
                running.insert(task.id(), identity);
            }

            tokio::select! {
                changed = shutdown.changed() => {
                    if changed.is_err() { break; }
                }
                _ = changes.recv() => {}
                _ = ticks.tick() => {}
                result = active.join_next_with_id(), if !active.is_empty() => {
                    match result {
                        Some(Ok((id, outcome))) => {
                            running.remove(&id);
                            if let Err(error) = outcome
                                && !matches!(error, ArchiveError::StaleWork | ArchiveError::WriterUnavailable)
                            {
                                return Err(error);
                            }
                        }
                        Some(Err(error)) => { running.remove(&error.id()); }
                        None => {}
                    }
                }
            }
        }

        // A worker quantum may be abandoned cooperatively during shutdown.
        while active.join_next().await.is_some() {}
        Ok(())
    }
}

async fn execute(
    archive: Archive,
    worker: Arc<dyn Worker>,
    mut lease: Lease,
    mut shutdown: tokio::sync::watch::Receiver<bool>,
) -> Result<(), ArchiveError> {
    let task = worker.run(lease.clone());
    tokio::pin!(task);
    let mut renewal =
        tokio::time::interval_at(tokio::time::Instant::now() + RENEW_INTERVAL, RENEW_INTERVAL);
    let outcome = loop {
        if *shutdown.borrow() {
            break Outcome::Yield.into();
        }
        tokio::select! {
            outcome = &mut task => break outcome,
            _ = renewal.tick() => archive.renew_work(&mut lease).await?,
            changed = shutdown.changed() => {
                if changed.is_err() || *shutdown.borrow() { break Outcome::Yield.into(); }
            }
        }
    };
    match outcome {
        WorkResult::Outcome(outcome) => archive.finish_work(lease, outcome).await?,
        WorkResult::Media(effect) => archive.finish_media(lease, effect).await?,
        WorkResult::History(page) => match archive.finish_history(lease.clone(), page).await {
            Err(ArchiveError::InvalidBatch | ArchiveError::InvalidWork) => {
                archive.finish_work(lease, Outcome::Unexpected).await?
            }
            outcome => outcome?,
        },
    };
    Ok(())
}
