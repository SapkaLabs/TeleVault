use std::fs::File;

use super::*;
use crate::{
    access::Access,
    policy::PeerKey,
    work::{Outcome, Publication, Status},
};

fn scope(account: i64) -> AccountScope {
    AccountScope {
        workspace: WorkspaceId::LOCAL,
        account: AccountId(account),
    }
}

fn active() -> Controls {
    Controls {
        generation: 4,
        policy_revision: 0,
        source_enabled: true,
        paused: false,
    }
}

fn discovered(name: &str) -> DiscoveredChat {
    DiscoveredChat {
        key: PeerKey {
            kind: PeerKind::Group,
            id: 17,
        },
        name: name.into(),
    }
}

async fn grant_for_test() -> Grant {
    let access = Access::for_port(4444).unwrap();
    let launch = access.launch_url().unwrap();
    let code = launch.split_once('#').unwrap().1;
    let bearer = access.exchange(code).unwrap();
    access.authorize(&bearer).await.unwrap()
}

#[tokio::test]
async fn scoped_discovery_selection_and_reselection_keep_progress_and_fence_old_work() {
    let directory = tempfile::tempdir().unwrap();
    let lock = File::create(directory.path().join("fixture.lock")).unwrap();
    let archive = Archive::open(directory.path().to_path_buf(), lock, true, "a2".repeat(16))
        .await
        .unwrap();
    archive
        .execute(|connection| {
            connection.execute_batch(
                "INSERT INTO accounts VALUES (1, 1, 'Synthetic A'), (1, 2, 'Synthetic B')",
            )?;
            Ok(())
        })
        .await
        .unwrap();
    let grant = grant_for_test().await;
    for account in [1, 2] {
        archive
            .set_work_controls(scope(account), active())
            .await
            .unwrap();
        archive
            .apply_discovery(
                scope(account),
                4,
                vec![discovered("Book club")],
                grant.clone(),
            )
            .await
            .unwrap();
    }
    assert!(
        archive
            .snapshot(WorkspaceId::LOCAL, None)
            .await
            .unwrap()
            .chats
            .is_empty()
    );
    let a = archive
        .catalog(scope(1), ChatId(0), "Book".into())
        .await
        .unwrap();
    let b = archive
        .catalog(scope(2), ChatId(0), "Book".into())
        .await
        .unwrap();
    assert_eq!(a.chats[0].chat, b.chats[0].chat);
    assert_ne!(a.chats[0].account, b.chats[0].account);
    assert!(!a.chats[0].selected && !b.chats[0].selected);
    let chat = ChatScope {
        account: AccountId(1),
        chat: a.chats[0].chat,
    };

    let saved = archive
        .save_selection(WorkspaceId::LOCAL, chat, 0, true, || Ok(()))
        .await
        .unwrap();
    assert_eq!(
        saved,
        Revisions {
            desired: 1,
            applied: 0
        }
    );
    archive.acknowledge_policies().await.unwrap();
    assert_eq!(
        archive
            .catalog(scope(1), ChatId(0), "".into())
            .await
            .unwrap()
            .revisions,
        Revisions {
            desired: 1,
            applied: 1
        }
    );
    assert!(matches!(
        archive
            .save_selection(WorkspaceId::LOCAL, chat, 0, false, || Ok(()))
            .await,
        Err(ArchiveError::StaleWork)
    ));
    assert_eq!(
        archive
            .snapshot(WorkspaceId::LOCAL, None)
            .await
            .unwrap()
            .chats
            .len(),
        1
    );

    archive
        .commit_batch(crate::archive::CaptureBatch {
            owner: scope(1),
            previous: 0,
            position: 1,
            items: vec![crate::archive::MessageInput {
                chat: chat.chat,
                message_id: 1,
                text: "Retained after deselection".into(),
            }],
        })
        .await
        .unwrap();

    let backfill = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .unwrap();
    let job = backfill.job;
    assert_eq!(
        archive
            .finish_work(backfill, Outcome::Progress(17))
            .await
            .unwrap(),
        Publication::Applied
    );
    let in_flight = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .unwrap();
    assert_eq!(in_flight.progress, 17);
    archive
        .save_selection(WorkspaceId::LOCAL, chat, 1, false, || Ok(()))
        .await
        .unwrap();
    assert!(matches!(
        archive.finish_work(in_flight, Outcome::Complete).await,
        Err(ArchiveError::StaleWork)
    ));
    assert!(
        archive
            .claim_work(&[WorkKind::Backfill])
            .await
            .unwrap()
            .is_none()
    );
    assert_eq!(
        archive
            .jobs(WorkspaceId::LOCAL, crate::work::JobId(0))
            .await
            .unwrap()[0]
            .status,
        Status::Paused
    );

    let retained = archive
        .snapshot(WorkspaceId::LOCAL, Some(chat))
        .await
        .unwrap();
    assert_eq!(retained.messages[0].text, "Retained after deselection");
    assert!(!retained.chats[0].selected);

    archive
        .apply_discovery(
            scope(1),
            4,
            vec![discovered("Renamed book club")],
            grant.clone(),
        )
        .await
        .unwrap();
    let renamed = archive
        .catalog(scope(1), ChatId(0), "Renamed".into())
        .await
        .unwrap();
    assert_eq!(renamed.chats[0].chat, chat.chat);
    assert!(!renamed.chats[0].selected);
    archive
        .save_selection(WorkspaceId::LOCAL, chat, 2, true, || Ok(()))
        .await
        .unwrap();
    let resumed = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .unwrap();
    assert_eq!(resumed.job, job);
    assert_eq!(resumed.progress, 17);
    let second = archive
        .catalog(scope(2), ChatId(0), "Book".into())
        .await
        .unwrap();
    assert!(!second.chats[0].selected);
    assert_eq!(second.revisions, Revisions::default());

    archive
        .set_work_controls(
            scope(2),
            Controls {
                generation: 5,
                ..active()
            },
        )
        .await
        .unwrap();
    assert!(matches!(
        archive
            .apply_discovery(scope(2), 4, vec![discovered("Stale source")], grant)
            .await,
        Err(ArchiveError::StaleWork)
    ));
}

#[tokio::test]
async fn a_queued_selection_cannot_commit_after_its_grant_is_revoked() {
    let directory = tempfile::tempdir().unwrap();
    let lock = File::create(directory.path().join("fixture.lock")).unwrap();
    let archive = Archive::open(directory.path().to_path_buf(), lock, true, "bc".repeat(16))
        .await
        .unwrap();
    archive
        .execute(|connection| {
            connection.execute_batch(
                "INSERT INTO accounts VALUES (1, 1, 'Synthetic');
                 INSERT INTO chats VALUES (1, 1, 1, 'Synthetic group', 0);",
            )?;
            Ok(())
        })
        .await
        .unwrap();

    let cursor = archive.cursor(WorkspaceId::LOCAL).await.unwrap();
    let grant = grant_for_test().await;
    let (occupied, writer_ready) = tokio::sync::oneshot::channel();
    let (release, resume) = std::sync::mpsc::channel();
    let blocker = tokio::spawn({
        let archive = archive.clone();
        async move {
            archive
                .execute(move |_| {
                    occupied.send(()).unwrap();
                    resume
                        .recv_timeout(std::time::Duration::from_secs(5))
                        .unwrap();
                    Ok(())
                })
                .await
        }
    });
    writer_ready.await.unwrap();

    let queued_grant = grant.clone();
    let chat = ChatScope {
        account: AccountId(1),
        chat: ChatId(1),
    };
    let mut queued =
        std::pin::pin!(
            archive.save_selection(WorkspaceId::LOCAL, chat, 0, true, move || {
                queued_grant
                    .permit()
                    .map_err(|_| ArchiveError::AccessExpired)
            })
        );
    let mut context = std::task::Context::from_waker(std::task::Waker::noop());
    assert!(std::future::Future::poll(queued.as_mut(), &mut context).is_pending());
    grant.revoke().await;
    release.send(()).unwrap();
    blocker.await.unwrap().unwrap();
    assert!(matches!(queued.await, Err(ArchiveError::AccessExpired)));
    let snapshot = archive
        .snapshot(WorkspaceId::LOCAL, Some(chat))
        .await
        .unwrap();
    assert_eq!(snapshot.cursor, cursor);
    assert!(!snapshot.chats[0].selected);
    assert_eq!(snapshot.chats[0].desired_revision, 0);
}
