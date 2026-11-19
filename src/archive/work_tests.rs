use std::fs::File;

use super::*;

const KINDS: i64 = 0b1111;

fn scope(account: i64) -> AccountScope {
    AccountScope {
        workspace: WorkspaceId::LOCAL,
        account: AccountId(account),
    }
}

fn active(generation: i64, policy_revision: i64) -> Controls {
    Controls {
        generation,
        policy_revision,
        source_enabled: true,
        paused: false,
    }
}

async fn archive(path: &std::path::Path) -> Archive {
    let lock = File::create(path.join("work-fixture.lock")).expect("disposable lock");
    Archive::open(path.to_path_buf(), lock, true, "a1".repeat(16))
        .await
        .expect("open archive")
}

async fn seed(archive: &Archive) {
    archive
        .execute(|connection| {
            connection.execute_batch(
                "INSERT OR IGNORE INTO accounts VALUES (1, 1, 'Fixture A'), (1, 2, 'Fixture B');
             INSERT OR IGNORE INTO workspaces VALUES (2);
             INSERT OR IGNORE INTO accounts VALUES (2, 1, 'Other workspace');",
            )?;
            Ok(())
        })
        .await
        .expect("scoped fixtures");
    archive
        .set_work_controls(scope(1), active(1, 1))
        .await
        .expect("fixture A active");
    archive
        .set_work_controls(scope(2), active(1, 1))
        .await
        .expect("fixture B active");
}

async fn job(archive: &Archive, account: i64, kind: WorkKind, target: &str) -> JobId {
    archive
        .enqueue_work(JobSpec {
            scope: scope(account),
            kind,
            target: target.into(),
            parameters_version: 1,
        })
        .await
        .expect("logical job")
}

async fn complete(
    archive: &Archive,
    lease: Lease,
    outcome: Outcome,
    at: i64,
) -> Result<Publication> {
    archive.finish_at(lease, outcome, at, |_, _| Ok(())).await
}

async fn row(archive: &Archive, id: JobId) -> JobView {
    archive
        .jobs(WorkspaceId::LOCAL, JobId(0))
        .await
        .expect("list fixture jobs")
        .into_iter()
        .find(|entry| entry.id == id)
        .expect("fixture view")
}

#[tokio::test]
async fn five_attempt_budget_persists_and_manual_retry_reuses_the_job() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let first = archive(directory.path()).await;
    seed(&first).await;
    let id = job(&first, 1, WorkKind::Media, "original:synthetic").await;
    assert_eq!(
        id,
        job(&first, 1, WorkKind::Media, "original:synthetic").await
    );
    let lease = first.claim_at(KINDS, 1_000).await.unwrap().unwrap();
    complete(&first, lease, Outcome::Unexpected, 1_000)
        .await
        .unwrap();
    let delayed = row(&first, id).await;
    assert_eq!(delayed.status, Status::RetryScheduled);
    assert_eq!(delayed.eligible_at, 1_001);
    drop(first);

    let restarted = archive(directory.path()).await;
    assert!(restarted.claim_at(KINDS, 1_000).await.unwrap().is_none());
    let mut at = delayed.eligible_at;
    for failed in 2..=5 {
        let next = restarted.claim_at(KINDS, at).await.unwrap().unwrap();
        assert_eq!(next.job, id);
        complete(&restarted, next, Outcome::Unexpected, at)
            .await
            .unwrap();
        let view = row(&restarted, id).await;
        assert_eq!(view.failures, failed);
        if failed == 5 {
            assert_eq!(view.status, Status::NeedsAttention);
        } else {
            let base = [1, 5, 30, 120][failed as usize - 1];
            assert!((at + base..=at + base + base / 5).contains(&view.eligible_at));
            at = view.eligible_at;
        }
    }
    assert!(restarted.claim_at(KINDS, at + 500).await.unwrap().is_none());

    let foreign = WorkspaceId(2);
    assert!(matches!(
        restarted.retry_work(foreign, id, || Ok(())).await,
        Err(ArchiveError::NotFound)
    ));
    restarted
        .retry_work(WorkspaceId::LOCAL, id, || Ok(()))
        .await
        .unwrap();
    let retried = row(&restarted, id).await;
    assert_eq!(retried.status, Status::Ready);
    assert_eq!(retried.failures, 0);
    assert_eq!(retried.id, id);
}

#[tokio::test]
async fn claim_recovery_and_generation_fences_reject_late_and_duplicate_effects() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let first = archive(directory.path()).await;
    seed(&first).await;
    let id = job(&first, 1, WorkKind::Media, "capture:one").await;
    let prior = first.claim_at(KINDS, 1_000).await.unwrap().unwrap();
    drop(first);

    let restarted = archive(directory.path()).await;
    assert!(matches!(
        complete(&restarted, prior, Outcome::Complete, 1_000).await,
        Err(ArchiveError::StaleWork)
    ));
    let recovered = row(&restarted, id).await;
    assert_eq!(
        (recovered.failures, recovered.status),
        (1, Status::RetryScheduled)
    );

    let stale = restarted
        .claim_at(KINDS, recovered.eligible_at)
        .await
        .unwrap()
        .unwrap();
    restarted
        .set_work_controls(scope(1), active(2, 1))
        .await
        .unwrap();
    assert!(matches!(
        complete(&restarted, stale, Outcome::Complete, recovered.eligible_at).await,
        Err(ArchiveError::StaleWork)
    ));
    let current = restarted
        .claim_at(KINDS, recovered.eligible_at)
        .await
        .unwrap()
        .unwrap();

    let before = restarted.cursor(WorkspaceId::LOCAL).await.unwrap();
    let failure = restarted
        .finish_at(
            current.clone(),
            Outcome::Complete,
            recovered.eligible_at,
            |_, _| Err(ArchiveError::InvalidWork),
        )
        .await;
    assert!(failure.is_err());
    assert_eq!(restarted.cursor(WorkspaceId::LOCAL).await.unwrap(), before);
    assert_eq!(row(&restarted, id).await.status, Status::Running);

    assert_eq!(
        complete(
            &restarted,
            current.clone(),
            Outcome::Complete,
            recovered.eligible_at
        )
        .await
        .unwrap(),
        Publication::Applied
    );
    let committed = restarted.cursor(WorkspaceId::LOCAL).await.unwrap();
    assert_eq!(
        complete(
            &restarted,
            current,
            Outcome::Complete,
            recovered.eligible_at
        )
        .await
        .unwrap(),
        Publication::AlreadyComplete
    );
    assert_eq!(
        restarted.cursor(WorkspaceId::LOCAL).await.unwrap(),
        committed
    );
}

#[tokio::test]
async fn explicit_waits_pause_and_scheduler_capacity_remain_independent() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let archive = archive(directory.path()).await;
    seed(&archive).await;
    let media = job(&archive, 1, WorkKind::Media, "media:wait").await;
    let history_a = job(&archive, 1, WorkKind::Backfill, "history:a").await;
    let history_b = job(&archive, 2, WorkKind::Backfill, "history:b").await;
    let selected = archive.claim_at(KINDS, 1_000).await.unwrap().unwrap();
    assert_eq!(selected.job, media);
    let concurrent = archive.claim_at(KINDS, 1_000).await.unwrap().unwrap();
    assert_eq!(concurrent.job, history_b);
    assert!(archive.claim_at(KINDS, 1_000).await.unwrap().is_none());
    complete(
        &archive,
        selected,
        Outcome::Wait(Condition::StoragePressure),
        1_000,
    )
    .await
    .unwrap();
    assert!(archive.claim_at(KINDS, 1_000).await.unwrap().is_none()); // B owns the backfill slot.

    archive
        .set_work_controls(
            scope(1),
            Controls {
                paused: true,
                ..active(1, 2)
            },
        )
        .await
        .unwrap();
    archive
        .clear_work_condition(scope(1), media, Condition::StoragePressure)
        .await
        .unwrap();
    assert_eq!(row(&archive, media).await.status, Status::Paused);
    complete(
        &archive,
        concurrent,
        Outcome::TelegramWait { until: 1_015 },
        1_000,
    )
    .await
    .unwrap();
    assert!(archive.claim_at(KINDS, 1_014).await.unwrap().is_none());
    let next = archive.claim_at(KINDS, 1_015).await.unwrap().unwrap();
    assert_eq!(next.job, history_b);
    assert_eq!(row(&archive, history_b).await.failures, 0);
    complete(&archive, next, Outcome::Complete, 1_015)
        .await
        .unwrap();
    assert_eq!(row(&archive, history_a).await.status, Status::Paused);
}

#[tokio::test]
async fn scheduler_serves_committed_work_with_a_registered_worker() {
    struct Worker;
    impl crate::work::Worker for Worker {
        fn supported(&self) -> &[WorkKind] {
            &[WorkKind::Projection]
        }
        fn run(
            &self,
            _lease: Lease,
        ) -> std::pin::Pin<Box<dyn Future<Output = crate::work::WorkResult> + Send + '_>> {
            Box::pin(async { Outcome::Complete.into() })
        }
    }
    let directory = tempfile::tempdir().expect("disposable archive");
    let archive = archive(directory.path()).await;
    seed(&archive).await;
    let id = job(&archive, 1, WorkKind::Projection, "projection:fixture").await;
    let (stop, status) = tokio::sync::watch::channel(false);
    let scheduler = crate::work::Scheduler::new(archive.clone(), Arc::new(Worker));
    let mut updates = archive.subscribe();
    let worker = tokio::spawn(scheduler.run(status));
    tokio::time::timeout(std::time::Duration::from_secs(4), async {
        while row(&archive, id).await.status != Status::Complete {
            updates.recv().await.expect("worker progress committed");
        }
    })
    .await
    .expect("registered worker completed");
    stop.send(true).unwrap();
    worker.await.unwrap().unwrap();
}

#[tokio::test]
async fn capture_and_required_work_share_the_admission_transaction() {
    use crate::archive::{CaptureBatch, ChatId, ChatScope, MessageInput, SyntheticSource};

    let directory = tempfile::tempdir().expect("disposable archive");
    let archive = archive(directory.path()).await;
    let source = SyntheticSource::mount(archive.clone()).await.unwrap();
    let conversation = ChatScope {
        account: AccountId(1),
        chat: ChatId(1),
    };
    archive
        .set_selection(WorkspaceId::LOCAL, conversation, true, || Ok(()))
        .await
        .unwrap();
    let checkpoint = archive.cursor(WorkspaceId::LOCAL).await.unwrap();
    let input = || CaptureBatch {
        owner: scope(1),
        previous: 0,
        position: 1,
        items: vec![MessageInput {
            chat: ChatId(1),
            message_id: 1,
            text: "Atomic fixture".into(),
        }],
    };
    let required = |target: &str| JobSpec {
        scope: scope(1),
        kind: WorkKind::Media,
        target: target.into(),
        parameters_version: 1,
    };
    assert!(matches!(
        archive
            .commit_with_work(input(), vec![required("invalid space")])
            .await,
        Err(ArchiveError::InvalidWork)
    ));
    assert_eq!(source.checkpoint().await.unwrap(), 0);
    assert_eq!(
        archive.cursor(WorkspaceId::LOCAL).await.unwrap(),
        checkpoint
    );
    assert!(
        archive
            .jobs(WorkspaceId::LOCAL, JobId(0))
            .await
            .unwrap()
            .is_empty()
    );

    archive
        .commit_with_work(input(), vec![required("media:fixture")])
        .await
        .unwrap();
    let snapshot = archive
        .snapshot(WorkspaceId::LOCAL, Some(conversation))
        .await
        .unwrap();
    let queued = archive.jobs(WorkspaceId::LOCAL, JobId(0)).await.unwrap();
    assert_eq!(source.checkpoint().await.unwrap(), 1);
    assert_eq!(snapshot.messages.len(), 1);
    assert_eq!(queued.len(), 1);
    assert!(snapshot.cursor.sequence >= checkpoint.sequence + 2);
}

#[tokio::test]
async fn scheduler_does_not_overlap_a_locally_draining_account() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let archive = archive(directory.path()).await;
    seed(&archive).await;
    let same = job(&archive, 1, WorkKind::Media, "media:reserved").await;
    let other = job(&archive, 2, WorkKind::Media, "media:other-account").await;
    let selected = archive
        .claim_available(&[WorkKind::Media], [Some(scope(1)), None], false)
        .await
        .unwrap()
        .unwrap();
    assert_eq!(selected.job, other);
    assert_eq!(row(&archive, same).await.status, Status::Ready);
}
