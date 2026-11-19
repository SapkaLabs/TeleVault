use std::{collections::BTreeMap, future::Future, pin::Pin, sync::Arc, time::Duration};

use tokio::{
    task::{AbortHandle, JoinSet},
    time::{Instant, timeout},
};

use crate::{
    archive::{AccountId, AccountScope, ArchiveError, WorkspaceId},
    capture::{ConnectionState, Coverage, LiveAuthority},
    work::{Condition, Lease, Outcome, WorkKind, WorkResult, Worker},
};

use super::{
    Accounts, REQUEST_TIMEOUT,
    model::{Phase, Problem},
    transport::{CaptureError, HistoryError, Transport},
};

const SOURCE_SCAN: Duration = Duration::from_secs(1);
const RECONCILE_EVERY: Duration = Duration::from_secs(5 * 60);
const RETRY: Duration = Duration::from_secs(3);

struct LiveTask {
    authority: LiveAuthority,
    task: AbortHandle,
    reconcile_at: Instant,
}

struct ActiveSource {
    account: AccountId,
    generation: i64,
    transport: Arc<dyn Transport>,
}

impl Accounts {
    pub async fn supervise_capture(&self) -> Result<(), ArchiveError> {
        if !self.factory.supports_capture() {
            return std::future::pending().await;
        }
        let mut running = BTreeMap::<AccountId, LiveTask>::new();
        let mut retries = BTreeMap::<AccountId, Instant>::new();
        let mut tasks = JoinSet::new();
        let mut ticks = tokio::time::interval(SOURCE_SCAN);
        ticks.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        loop {
            tokio::select! {
                ended = tasks.join_next_with_id(), if !tasks.is_empty() => {
                    if let Some(ended) = ended {
                        let (task_id, delay) = match ended {
                            Ok((id, delay)) => (id, delay),
                            Err(error) => (error.id(), RETRY),
                        };
                        if let Some((&account, _)) = running.iter().find(|(_, task)| task.task.id() == task_id) {
                            running.remove(&account);
                            retries.insert(account, Instant::now() + delay);
                        }
                    }
                }
                _ = ticks.tick() => {
                    let sources = self.active_sources().await;
                    let mut retired = Vec::new();
                    for (&account, task) in &mut running {
                        if !sources.iter().any(|source| source.account == account) {
                            retired.push(account);
                            continue;
                        }
                        match self.archive.live_is_current(task.authority.clone()).await {
                            Ok(true) => {
                                if task.reconcile_at <= Instant::now() {
                                    match self.archive.queue_reconciliation(task.authority.clone()).await {
                                        Ok(()) => task.reconcile_at = Instant::now() + RECONCILE_EVERY,
                                        Err(ArchiveError::StaleWork) => retired.push(account),
                                        Err(ArchiveError::WriterUnavailable) => {}
                                        Err(error) => return Err(error),
                                    }
                                }
                            }
                            Ok(false) => retired.push(account),
                            Err(ArchiveError::WriterUnavailable) => {}
                            Err(error) => return Err(error),
                        }
                    }
                    for account in retired {
                        if let Some(task) = running.remove(&account) {
                            task.task.abort();
                        }
                    }

                    for source in sources {
                        if running.contains_key(&source.account) {
                            continue;
                        }
                        if retries.get(&source.account).is_some_and(|&after| after > Instant::now()) {
                            continue;
                        }
                        retries.remove(&source.account);
                        let scope = AccountScope { workspace: WorkspaceId::LOCAL, account: source.account };
                        let (authority, resume) = match self.archive.start_live(scope, source.generation).await {
                            Ok(Some(start)) => start,
                            Ok(None) | Err(ArchiveError::WriterUnavailable) => continue,
                            Err(error) => return Err(error),
                        };
                        let task_authority = authority.clone();
                        let archive = self.archive.clone();
                        let accounts = self.clone();
                        let task = tasks.spawn(async move {
                            let result = source.transport.capture(archive.clone(), task_authority.clone(), resume).await;
                            let _ = archive.report_live(task_authority, ConnectionState::Interrupted, Some(Coverage::Interrupted)).await;
                            match result {
                                Err(CaptureError::Transport(Problem::FreshLoginRequired)) => {
                                    let _ = accounts.invalidate_capture_authorization(source.account, source.generation).await;
                                    RETRY
                                }
                                Err(CaptureError::Transport(Problem::Wait { retry_at })) => {
                                    Duration::from_secs(retry_at.saturating_sub(super::now()).max(RETRY.as_secs()))
                                }
                                Err(CaptureError::Archive(ArchiveError::StaleWork)) => Duration::ZERO,
                                _ => RETRY,
                            }
                        });
                        running.insert(source.account, LiveTask {
                            task,
                            authority,
                            reconcile_at: Instant::now(),
                        });
                    }
                }
            }
        }
    }

    async fn invalidate_capture_authorization(
        &self,
        account: AccountId,
        generation: i64,
    ) -> Result<(), ArchiveError> {
        let mut state = self.state.lock().await;
        if let Some(entry) = state.entries.get_mut(&account)
            && entry.record.generation == generation
            && matches!(entry.record.phase, Phase::Connected { .. })
        {
            let mut record = entry.record.clone();
            record.phase = Phase::Interrupted {
                problem: Problem::FreshLoginRequired,
            };
            self.archive
                .save_authorization(account, &record, None)
                .await?;
            entry.record = record;
            if let Some(transport) = entry.transport.take() {
                transport.retire();
            }
        }
        Ok(())
    }

    async fn active_sources(&self) -> Vec<ActiveSource> {
        let state = self.state.lock().await;
        state
            .entries
            .iter()
            .filter_map(|(&account, entry)| {
                let transport = entry.transport.as_ref()?;
                matches!(entry.record.phase, Phase::Connected { paused: false }).then(|| {
                    ActiveSource {
                        account,
                        generation: entry.record.generation,
                        transport: Arc::clone(transport),
                    }
                })
            })
            .collect()
    }
}

impl Worker for Accounts {
    fn supported(&self) -> &[WorkKind] {
        if self.factory.supports_capture() {
            &[WorkKind::Reconciliation, WorkKind::Backfill]
        } else {
            &[]
        }
    }

    fn run(&self, lease: Lease) -> Pin<Box<dyn Future<Output = WorkResult> + Send + '_>> {
        Box::pin(async move {
            if lease.scope.workspace != WorkspaceId::LOCAL {
                return Outcome::Wait(Condition::Authorization).into();
            }
            let transport = {
                let state = self.state.lock().await;
                state
                    .entries
                    .get(&lease.scope.account)
                    .filter(|entry| {
                        entry.record.generation == lease.controls.generation
                            && matches!(entry.record.phase, Phase::Connected { paused: false })
                    })
                    .and_then(|entry| entry.transport.clone())
            };
            let Some(source) = transport else {
                return Outcome::Wait(Condition::Authorization).into();
            };
            let request = match self.archive.history_request(&lease).await {
                Ok(request) => request,
                Err(ArchiveError::StaleWork) => return Outcome::Yield.into(),
                Err(ArchiveError::WriterUnavailable) => return Outcome::Yield.into(),
                Err(_) => return Outcome::Unexpected.into(),
            };
            match timeout(REQUEST_TIMEOUT, source.history(request)).await {
                Ok(Ok(page)) => WorkResult::History(page),
                Ok(Err(HistoryError::Inaccessible)) => Outcome::SourceUnavailable.into(),
                Ok(Err(HistoryError::Temporary(Problem::Wait { retry_at }))) => {
                    Outcome::TelegramWait {
                        until: i64::try_from(retry_at).unwrap_or(i64::MAX),
                    }
                    .into()
                }
                Ok(Err(HistoryError::Temporary(Problem::FreshLoginRequired))) => {
                    Outcome::Wait(Condition::Authorization).into()
                }
                _ => Outcome::Unexpected.into(),
            }
        })
    }
}
