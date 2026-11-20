use std::{sync::Arc, time::Instant};

use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

use super::{AccountId, AccountScope, Archive, ArchiveError, Result, WorkspaceId, events};
use crate::work::{
    Condition, Controls, JobId, JobSpec, JobView, LEASE_DURATION, Lease, Outcome, Publication,
    Status, WorkKind, utc_now,
};

const MAX_RUNNING: i64 = 2;
const LEASE_SECONDS: i64 = LEASE_DURATION.as_secs() as i64;

impl Archive {
    pub async fn enqueue_work(&self, spec: JobSpec) -> Result<JobId> {
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let (id, created) = enqueue(&tx, &spec)?;
            tx.commit()?;
            if created {
                let _ = notifications.send(());
            }
            Ok(id)
        })
        .await
    }

    pub async fn set_work_controls(&self, scope: AccountScope, controls: Controls) -> Result<()> {
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let changed = update_controls(&tx, scope, controls)?;
            tx.commit()?;
            if changed {
                let _ = notifications.send(());
            }
            Ok(())
        })
        .await
    }

    pub async fn claim_work(&self, supported: &[WorkKind]) -> Result<Option<Lease>> {
        self.claim_available(supported, [None; 2], false).await
    }

    pub(crate) async fn claim_available(
        &self,
        supported: &[WorkKind],
        busy: [Option<AccountScope>; 2],
        backfill_running: bool,
    ) -> Result<Option<Lease>> {
        let kinds = supported
            .iter()
            .filter(|&&kind| kind != WorkKind::Backfill || !backfill_running)
            .fold(0_i64, |mask, kind| mask | (1 << (*kind as i64 - 1)));
        self.claim_filtered(kinds, utc_now(), busy).await
    }

    #[cfg(test)]
    async fn claim_at(&self, kinds: i64, at: i64) -> Result<Option<Lease>> {
        self.claim_filtered(kinds, at, [None; 2]).await
    }

    async fn claim_filtered(
        &self,
        kinds: i64,
        at: i64,
        busy: [Option<AccountScope>; 2],
    ) -> Result<Option<Lease>> {
        let process_epoch = Arc::clone(&self.process_epoch);
        let notifications = self.notifications.clone();
        self.execute_intake(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let expired = recover(&tx, &process_epoch, at)?;
            let active: i64 = tx.query_row(
                "SELECT COUNT(*) FROM archive_jobs WHERE status = 2",
                [],
                |row| row.get(0),
            )?;
            let selected = if active < MAX_RUNNING && kinds != 0 {
                choose(&tx, kinds, at, busy)?
            } else {
                None
            };
            let selected = selected
                .map(|job| create_claim(&tx, job, process_epoch, at))
                .transpose()?;
            tx.commit()?;
            if expired || selected.is_some() {
                let _ = notifications.send(());
            }
            Ok(selected)
        })
        .await
    }

    pub async fn renew_work(&self, lease: &mut Lease) -> Result<()> {
        let candidate = lease.clone();
        let process_epoch = Arc::clone(&self.process_epoch);
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let at = utc_now();
            confirm(&tx, &candidate, &process_epoch, at)?;
            tx.execute(
                "UPDATE work_attempt SET expires_at = ?2 WHERE id = ?1",
                params![candidate.attempt, at.saturating_add(LEASE_SECONDS)],
            )?;
            tx.commit()?;
            Ok(())
        })
        .await?;
        lease.deadline = Instant::now() + LEASE_DURATION;
        Ok(())
    }

    pub async fn finish_work(&self, lease: Lease, outcome: Outcome) -> Result<Publication> {
        self.finish_with(lease, outcome, |_, _| Ok(())).await
    }

    // Future storage and capture adapters attach verified results in this transaction.
    pub async fn finish_with(
        &self,
        lease: Lease,
        outcome: Outcome,
        publish: impl FnOnce(&Connection, &Lease) -> Result<()> + Send + 'static,
    ) -> Result<Publication> {
        self.finish_at(lease, outcome, utc_now(), publish).await
    }

    async fn finish_at(
        &self,
        lease: Lease,
        outcome: Outcome,
        at: i64,
        publish: impl FnOnce(&Connection, &Lease) -> Result<()> + Send + 'static,
    ) -> Result<Publication> {
        let process_epoch = Arc::clone(&self.process_epoch);
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            if completed(&tx, &lease)? {
                return Ok(Publication::AlreadyComplete);
            }
            let current = confirm(&tx, &lease, &process_epoch, at)?;
            let transition = transition(outcome, current.progress, current.failures, at);
            if matches!(transition.status, Status::Complete)
                || transition.progress > current.progress
            {
                publish(&tx, &lease)?;
            }
            save_transition(&tx, lease.job, lease.attempt, &transition)?;
            emit(&tx, current.scope)?;
            tx.commit()?;
            let _ = notifications.send(());
            Ok(Publication::Applied)
        })
        .await
    }

    pub async fn clear_work_condition(
        &self,
        scope: AccountScope,
        id: JobId,
        condition: Condition,
    ) -> Result<()> {
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let changed = tx.execute(
                "UPDATE archive_jobs SET status = 1, wait_reason = NULL, eligible_at = 0
                 WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3 AND status = 4 AND wait_reason = ?4",
                params![scope.workspace.0, scope.account.0, id.0, condition as i64],
            )?;
            if changed != 0 { emit(&tx, scope)?; }
            tx.commit()?;
            if changed != 0 { let _ = notifications.send(()); }
            Ok(())
        }).await
    }

    pub async fn jobs(&self, workspace: WorkspaceId, after: JobId) -> Result<Vec<JobView>> {
        self.jobs_for(workspace, None, after).await
    }

    pub async fn jobs_for(
        &self,
        workspace: WorkspaceId,
        account: Option<AccountId>,
        after: JobId,
    ) -> Result<Vec<JobView>> {
        self.execute(move |connection| {
            if after.0 < 0 { return Err(ArchiveError::InvalidWork); }
            let mut statement = connection.prepare(
                "SELECT j.id, j.account_id, a.name, j.kind, j.status, j.wait_reason,
                        j.progress, j.failures, j.eligible_at,
                        COALESCE(c.paused, 0), COALESCE(c.source_enabled, 0), COALESCE(peer.selected, 1),
                        original.media_id, original.safe_type
                 FROM archive_jobs AS j
                 JOIN accounts AS a ON a.workspace_id = j.workspace_id AND a.id = j.account_id
                 LEFT JOIN work_account AS c ON c.workspace_id = j.workspace_id AND c.account_id = j.account_id
                 LEFT JOIN work_chat AS bound ON bound.job_id = j.id
                 LEFT JOIN chats AS peer ON peer.workspace_id = bound.workspace_id AND peer.account_id = bound.account_id AND peer.id = bound.chat_id
                 LEFT JOIN retained_original original ON original.job_id = j.id AND original.phase = 5 AND NOT original.damaged
                 WHERE j.workspace_id = ?1 AND j.id > ?2 AND (?3 IS NULL OR j.account_id = ?3) ORDER BY j.id LIMIT 100",
            )?;
            let views = statement.query_map(params![workspace.0, after.0, account.map(|id| id.0)], |row| {
                let kind = WorkKind::from_sql(row.get(3)?)?;
                let mut status = Status::from_sql(row.get(4)?)?;
                let mut condition = row.get::<_, Option<i64>>(5)?.map(Condition::from_sql).transpose()?;
                if kind != WorkKind::Projection && matches!(status, Status::Ready | Status::RetryScheduled | Status::Waiting) {
                    if row.get::<_, bool>(9)? || !row.get::<_, bool>(11)? { status = Status::Paused; }
                    else if !row.get::<_, bool>(10)? && condition.is_none() {
                        status = Status::Waiting;
                        condition = Some(Condition::Authorization);
                    }
                }
                let original = row.get::<_, Option<i64>>(12)?.map(|id| -> rusqlite::Result<_> {
                    let mime = row.get::<_, Option<i64>>(13)?
                        .map(crate::media::SafeType::from_db).transpose()?.map(crate::media::SafeType::mime);
                    Ok(crate::work::AvailableOriginal { id, mime })
                }).transpose()?;
                Ok(JobView {
                    original,
                    id: JobId(row.get(0)?), account: AccountId(row.get(1)?), account_name: row.get(2)?,
                    kind, status, condition, progress: row.get(6)?, failures: row.get(7)?, eligible_at: row.get(8)?,
                })
            })?.collect::<rusqlite::Result<Vec<_>>>()?;
            Ok(views)
        }).await
    }

    pub async fn retry_work<Permit>(
        &self,
        workspace: WorkspaceId,
        id: JobId,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<()> {
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _allow = allow()?;
            let job = by_id(&tx, id)?
                .filter(|job| job.scope.workspace == workspace)
                .ok_or(ArchiveError::NotFound)?;
            let permitted = gate(&tx, job.scope)?.is_some_and(|gate| allowed(job.kind, gate));
            let repair = job.condition == Some(Condition::IntegrityRepair);
            if !matches!(
                job.status,
                Status::NeedsAttention | Status::SourceUnavailable
            ) || !permitted
                || repair
            {
                return Err(ArchiveError::StaleWork);
            }
            tx.execute(
                "UPDATE archive_jobs SET status = 1, failures = 0, episode = episode + 1,
                 wait_reason = NULL, eligible_at = 0, current_attempt = NULL WHERE id = ?1",
                [id.0],
            )?;
            emit(&tx, job.scope)?;
            tx.commit()?;
            let _ = notifications.send(());
            Ok(())
        })
        .await
    }
}

pub(super) fn enqueue(connection: &Connection, spec: &JobSpec) -> Result<(JobId, bool)> {
    if !spec.valid() {
        return Err(ArchiveError::InvalidWork);
    }
    let changed = connection.execute(
        "INSERT INTO archive_jobs (workspace_id, account_id, kind, target, parameters_version)
         VALUES (?1, ?2, ?3, ?4, ?5)
         ON CONFLICT (workspace_id, account_id, kind, target, parameters_version) DO NOTHING",
        params![
            spec.scope.workspace.0,
            spec.scope.account.0,
            spec.kind as i64,
            spec.target,
            spec.parameters_version
        ],
    )?;
    let id = connection.query_row(
        "SELECT id FROM archive_jobs WHERE workspace_id = ?1 AND account_id = ?2 AND kind = ?3
         AND target = ?4 AND parameters_version = ?5",
        params![
            spec.scope.workspace.0,
            spec.scope.account.0,
            spec.kind as i64,
            spec.target,
            spec.parameters_version
        ],
        |row| row.get(0),
    )?;
    if changed != 0 {
        emit(connection, spec.scope)?;
    }
    Ok((JobId(id), changed != 0))
}

pub(super) fn apply_authorization(
    connection: &Connection,
    scope: AccountScope,
    generation: i64,
    source_enabled: bool,
    paused: bool,
) -> Result<()> {
    let policy_revision = gate(connection, scope)?.map_or(0, |controls| controls.policy_revision);
    update_controls(
        connection,
        scope,
        Controls {
            generation,
            policy_revision,
            source_enabled,
            paused,
        },
    )?;
    Ok(())
}

pub(super) fn update_controls(
    connection: &Connection,
    scope: AccountScope,
    next: Controls,
) -> Result<bool> {
    let previous = gate(connection, scope)?;
    if next.generation < 0
        || next.policy_revision < 0
        || previous.is_some_and(|old| {
            (next.generation, next.policy_revision) < (old.generation, old.policy_revision)
        })
    {
        return Err(ArchiveError::StaleWork);
    }
    if previous == Some(next) {
        return Ok(false);
    }

    connection.execute(
        "INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6)
         ON CONFLICT (workspace_id, account_id) DO UPDATE SET generation = excluded.generation,
         policy_revision = excluded.policy_revision, source_enabled = excluded.source_enabled, paused = excluded.paused,
            control_revision = work_account.control_revision + 1",
        params![scope.workspace.0, scope.account.0, next.generation, next.policy_revision, next.source_enabled, next.paused],
    )?;
    connection.execute(
        "UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
            SELECT id FROM archive_jobs WHERE workspace_id = ?1 AND account_id = ?2 AND status = 2
         )",
        params![scope.workspace.0, scope.account.0],
    )?;
    connection.execute(
        "UPDATE archive_jobs SET status = 1, current_attempt = NULL
         WHERE workspace_id = ?1 AND account_id = ?2 AND status = 2",
        params![scope.workspace.0, scope.account.0],
    )?;
    emit(connection, scope)?;
    Ok(true)
}

fn allowed(kind: WorkKind, controls: Controls) -> bool {
    kind == WorkKind::Projection || (controls.source_enabled && !controls.paused)
}

pub(super) fn gate(connection: &Connection, scope: AccountScope) -> Result<Option<Controls>> {
    Ok(connection.query_row(
        "SELECT generation, policy_revision, source_enabled, paused FROM work_account WHERE workspace_id = ?1 AND account_id = ?2",
        params![scope.workspace.0, scope.account.0],
        |row| Ok(Controls { generation: row.get(0)?, policy_revision: row.get(1)?, source_enabled: row.get(2)?, paused: row.get(3)? }),
    ).optional()?)
}

struct Job {
    id: JobId,
    scope: AccountScope,
    kind: WorkKind,
    target: String,
    parameters_version: i64,
    status: Status,
    progress: i64,
    failures: i64,
    episode: i64,
    attempt: Option<i64>,
    condition: Option<Condition>,
}

const COLUMNS: &str = "j.id, j.workspace_id, j.account_id, j.kind, j.target, j.parameters_version, j.status,                        j.progress, j.failures, j.episode, j.current_attempt, j.wait_reason";

fn read_job(row: &rusqlite::Row<'_>) -> rusqlite::Result<Job> {
    Ok(Job {
        id: JobId(row.get(0)?),
        scope: AccountScope {
            workspace: WorkspaceId(row.get(1)?),
            account: AccountId(row.get(2)?),
        },
        kind: WorkKind::from_sql(row.get(3)?)?,
        target: row.get(4)?,
        parameters_version: row.get(5)?,
        status: Status::from_sql(row.get(6)?)?,
        progress: row.get(7)?,
        failures: row.get(8)?,
        episode: row.get(9)?,
        attempt: row.get(10)?,
        condition: row
            .get::<_, Option<i64>>(11)?
            .map(Condition::from_sql)
            .transpose()?,
    })
}

fn by_id(connection: &Connection, id: JobId) -> Result<Option<Job>> {
    Ok(connection
        .query_row(
            &format!("SELECT {COLUMNS} FROM archive_jobs AS j WHERE j.id = ?1"),
            [id.0],
            read_job,
        )
        .optional()?)
}

fn choose(
    connection: &Connection,
    kinds: i64,
    at: i64,
    busy: [Option<AccountScope>; 2],
) -> Result<Option<Job>> {
    let turns: i64 = connection.query_row(
        "SELECT foreground_turns FROM work_scheduler WHERE id = 1",
        [],
        |row| row.get(0),
    )?;
    let sql = format!(
        "SELECT {COLUMNS}
         FROM archive_jobs AS j
         JOIN work_account AS c ON c.workspace_id = j.workspace_id AND c.account_id = j.account_id
         LEFT JOIN work_chat AS bound ON bound.job_id = j.id
         LEFT JOIN chats AS peer ON peer.workspace_id = bound.workspace_id AND peer.account_id = bound.account_id AND peer.id = bound.chat_id
         WHERE (?1 & (1 << (j.kind - 1))) != 0
            AND (j.kind = 1 OR (c.source_enabled = 1 AND c.paused = 0 AND COALESCE(peer.selected, 1) = 1))
            AND j.eligible_at <= ?2
            AND (j.status IN (1, 3) OR (j.status = 4 AND j.wait_reason = 2))
            AND NOT EXISTS (SELECT 1 FROM archive_jobs AS live
                WHERE live.workspace_id = j.workspace_id AND live.account_id = j.account_id AND live.status = 2)
            AND (j.kind != 4 OR NOT EXISTS (SELECT 1 FROM archive_jobs WHERE status = 2 AND kind = 4))
            AND (?4 IS NULL OR j.workspace_id != ?4 OR j.account_id != ?5)
            AND (?6 IS NULL OR j.workspace_id != ?6 OR j.account_id != ?7)
         ORDER BY CASE WHEN ?3 >= 4 THEN j.kind <> 4 ELSE j.kind = 4 END,
                  c.last_claim, j.id LIMIT 1"
    );
    Ok(connection
        .query_row(
            &sql,
            params![
                kinds,
                at,
                turns,
                busy[0].map(|scope| scope.workspace.0),
                busy[0].map(|scope| scope.account.0),
                busy[1].map(|scope| scope.workspace.0),
                busy[1].map(|scope| scope.account.0),
            ],
            read_job,
        )
        .optional()?)
}

fn create_claim(
    connection: &Connection,
    job: Job,
    process_epoch: Arc<str>,
    at: i64,
) -> Result<Lease> {
    let controls = gate(connection, job.scope)?.ok_or(ArchiveError::StaleWork)?;
    let attempt = connection.query_row(
        "INSERT INTO work_attempt (job_id, process_epoch, generation, policy_revision, episode, expires_at)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6) RETURNING id",
        params![job.id.0, &*process_epoch, controls.generation, controls.policy_revision, job.episode,
            at.saturating_add(LEASE_SECONDS)],
        |row| row.get(0),
    )?;
    connection.execute(
        "UPDATE archive_jobs SET status = 2, current_attempt = ?2, wait_reason = NULL WHERE id = ?1",
        params![job.id.0, attempt],
    )?;
    connection.execute(
        "UPDATE work_account SET last_claim = ?3 WHERE workspace_id = ?1 AND account_id = ?2",
        params![job.scope.workspace.0, job.scope.account.0, attempt],
    )?;
    connection.execute(
        "UPDATE work_scheduler SET foreground_turns = CASE WHEN ?1 THEN 0 ELSE MIN(foreground_turns + 1, 4) END WHERE id = 1",
        [job.kind == WorkKind::Backfill],
    )?;
    emit(connection, job.scope)?;
    Ok(Lease {
        job: job.id,
        scope: job.scope,
        kind: job.kind,
        target: job.target,
        parameters_version: job.parameters_version,
        progress: job.progress,
        attempt,
        process_epoch,
        controls,
        deadline: Instant::now() + LEASE_DURATION,
    })
}

pub(super) fn confirm_lease(
    connection: &Connection,
    lease: &Lease,
    process_epoch: &str,
) -> Result<()> {
    confirm(connection, lease, process_epoch, utc_now()).map(|_| ())
}

fn confirm(connection: &Connection, lease: &Lease, process_epoch: &str, at: i64) -> Result<Job> {
    if lease.process_epoch.as_ref() != process_epoch || Instant::now() >= lease.deadline {
        return Err(ArchiveError::StaleWork);
    }
    let job = by_id(connection, lease.job)?.ok_or(ArchiveError::StaleWork)?;
    if job.scope != lease.scope
        || job.status != Status::Running
        || job.attempt != Some(lease.attempt)
        || gate(connection, job.scope)? != Some(lease.controls)
        || !allowed(job.kind, lease.controls)
        || !target_selected(connection, &job)?
    {
        return Err(ArchiveError::StaleWork);
    }
    let eligible: bool = connection.query_row(
        "SELECT EXISTS(SELECT 1 FROM work_attempt
         WHERE id = ?1 AND job_id = ?2 AND process_epoch = ?3 AND result IS NULL AND expires_at > ?4)",
        params![lease.attempt, lease.job.0, process_epoch, at], |row| row.get(0),
    )?;
    if !eligible {
        return Err(ArchiveError::StaleWork);
    }
    Ok(job)
}

fn target_selected(connection: &Connection, job: &Job) -> Result<bool> {
    if job.kind == WorkKind::Projection {
        return Ok(true);
    }
    Ok(connection.query_row(
        "SELECT chat.selected FROM work_chat AS bound JOIN chats AS chat
         ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id AND chat.id = bound.chat_id
         WHERE bound.job_id = ?1 AND bound.workspace_id = ?2 AND bound.account_id = ?3",
        params![job.id.0, job.scope.workspace.0, job.scope.account.0], |row| row.get(0),
    ).optional()?.unwrap_or(true))
}

fn completed(connection: &Connection, lease: &Lease) -> Result<bool> {
    Ok(connection.query_row(
        "SELECT EXISTS(SELECT 1 FROM archive_jobs AS j JOIN work_attempt AS a ON a.id = ?4 AND a.job_id = j.id
         WHERE j.id = ?1 AND j.workspace_id = ?2 AND j.account_id = ?3 AND j.status = 7 AND a.result = 1
           AND a.process_epoch = ?5 AND a.generation = ?6 AND a.policy_revision = ?7)",
        params![lease.job.0, lease.scope.workspace.0, lease.scope.account.0, lease.attempt, &*lease.process_epoch,
            lease.controls.generation, lease.controls.policy_revision], |row| row.get(0),
    )?)
}

fn recover(connection: &Connection, process_epoch: &str, at: i64) -> Result<bool> {
    let sql = format!(
        "SELECT {COLUMNS} FROM archive_jobs AS j JOIN work_attempt AS a ON a.id = j.current_attempt
         WHERE j.status = 2 AND a.result IS NULL AND (a.process_epoch != ?1 OR a.expires_at <= ?2)
         ORDER BY a.id LIMIT 100"
    );
    let stale = connection
        .prepare(&sql)?
        .query_map(params![process_epoch, at], read_job)?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    for job in &stale {
        let mut interrupted = transition(Outcome::Unexpected, job.progress, job.failures, at);
        interrupted.attempt_result = 9;
        save_transition(
            connection,
            job.id,
            job.attempt.ok_or(ArchiveError::StaleWork)?,
            &interrupted,
        )?;
        emit(connection, job.scope)?;
    }
    Ok(!stale.is_empty())
}

struct Transition {
    status: Status,
    progress: i64,
    failures: i64,
    condition: Option<Condition>,
    eligible_at: i64,
    new_episode: bool,
    attempt_result: i64,
}

fn transition(outcome: Outcome, progress: i64, failures: i64, at: i64) -> Transition {
    let mut state = Transition {
        status: Status::Ready,
        progress,
        failures,
        condition: None,
        eligible_at: 0,
        new_episode: false,
        attempt_result: 7,
    };
    match outcome {
        Outcome::Complete => {
            state.status = Status::Complete;
            state.attempt_result = 1;
        }
        Outcome::Progress(verified) if verified > progress => {
            state.progress = verified;
            state.failures = 0;
            state.new_episode = true;
            state.attempt_result = 2;
        }
        Outcome::Unexpected | Outcome::Progress(_) => {
            const DELAYS: [i64; 4] = [1, 5, 30, 120];
            state.failures = (failures + 1).min(5);
            state.attempt_result = 3;
            if let Some(delay) = DELAYS.get(failures as usize) {
                state.status = Status::RetryScheduled;
                let mut entropy = [0];
                let jitter = if getrandom::fill(&mut entropy).is_ok() {
                    i64::from(entropy[0] % 21)
                } else {
                    0
                };
                state.eligible_at = at.saturating_add(*delay + *delay * jitter / 100);
            } else {
                state.status = Status::NeedsAttention;
            }
        }
        Outcome::Wait(condition) => {
            state.status = Status::Waiting;
            state.condition = Some(condition);
            state.attempt_result = 4;
            // A Telegram wait requires an explicit deadline. A generic condition needs an authoritative clear.
            if condition == Condition::Telegram {
                state.eligible_at = i64::MAX;
            }
        }
        Outcome::TelegramWait { until } => {
            state.status = Status::Waiting;
            state.condition = Some(Condition::Telegram);
            state.eligible_at = until.max(at);
            state.attempt_result = 4;
        }
        Outcome::SourceUnavailable => {
            state.status = Status::SourceUnavailable;
            state.condition = Some(Condition::HistoricalBytes);
            state.attempt_result = 5;
        }
        Outcome::IntegrityFailure => {
            state.status = Status::NeedsAttention;
            state.condition = Some(Condition::IntegrityRepair);
            state.attempt_result = 6;
        }
        Outcome::Yield => {}
        Outcome::Cancelled => {
            state.status = Status::Cancelled;
            state.attempt_result = 8;
        }
    }
    state
}

fn save_transition(
    connection: &Connection,
    job: JobId,
    attempt: i64,
    state: &Transition,
) -> Result<()> {
    connection.execute(
        "UPDATE work_attempt SET result = ?2 WHERE id = ?1 AND result IS NULL",
        params![attempt, state.attempt_result],
    )?;
    connection.execute(
        "UPDATE archive_jobs SET status = ?2, progress = ?3, failures = ?4, wait_reason = ?5, eligible_at = ?6,
         episode = episode + ?7, current_attempt = NULL WHERE id = ?1",
        params![job.0, state.status as i64, state.progress, state.failures, state.condition.map(|reason| reason as i64),
            state.eligible_at, state.new_episode],
    )?;
    Ok(())
}

fn emit(connection: &Connection, scope: AccountScope) -> Result<()> {
    events::append(
        connection,
        scope.workspace,
        Some(scope.account),
        events::Resource::Work,
    )
}

pub(super) fn recover_on_start(connection: &mut Connection, process_epoch: &str) -> Result<()> {
    let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
    recover(&transaction, process_epoch, utc_now())?;
    transaction.commit()?;
    Ok(())
}

#[cfg(test)]
#[path = "work_tests.rs"]
mod tests;
