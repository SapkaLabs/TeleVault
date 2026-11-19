use std::fs::File;

use super::*;
use crate::archive::{ChatId, ChatScope, SyntheticSource};

#[tokio::test]
async fn pruned_and_rotated_events_keep_archive_history_and_reject_invalid_cursors() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let first = start(directory.path()).await;
    let source = SyntheticSource::mount(first.clone())
        .await
        .expect("scoped synthetic input");
    let scope = ChatScope {
        account: AccountId(1),
        chat: ChatId(1),
    };
    let zero = first
        .snapshot(WorkspaceId::LOCAL, Some(scope))
        .await
        .unwrap()
        .cursor;
    first
        .set_selection(WorkspaceId::LOCAL, scope, true, || Ok(()))
        .await
        .unwrap();
    source
        .emit("Persistent fixture message".into(), "commit")
        .await
        .unwrap();
    drop(source);

    let seen = match first
        .replay(WorkspaceId::LOCAL, zero.clone())
        .await
        .unwrap()
    {
        Replay::Event(event) => event.cursor,
        other => panic!("expected a committed notification, got {other:?}"),
    };
    drop(first);
    let app = start(directory.path()).await;
    match app.replay(WorkspaceId::LOCAL, seen.clone()).await.unwrap() {
        Replay::Event(event) => assert_eq!(event.cursor.sequence, seen.sequence + 1),
        other => panic!("expected continued replay after restart, got {other:?}"),
    }
    let mut forged = seen.clone();
    forged.workspace = 2;
    assert!(matches!(
        app.replay(WorkspaceId::LOCAL, forged).await.unwrap(),
        Replay::Foreign
    ));
    let mut future = seen.clone();
    future.sequence = i64::MAX;
    assert!(matches!(
        app.replay(WorkspaceId::LOCAL, future).await.unwrap(),
        Replay::Future
    ));
    let mut malformed = seen.clone();
    malformed.epoch = "short".into();
    assert!(matches!(
        app.replay(WorkspaceId::LOCAL, malformed).await.unwrap(),
        Replay::Malformed
    ));

    app.execute(|connection| {
        let tx = connection.transaction()?;
        tx.execute(
            "UPDATE browser_notifications SET committed_at = 1 WHERE workspace_id = 1",
            [],
        )?;
        tx.commit()?;
        Ok(())
    })
    .await
    .unwrap();
    assert!(matches!(
        app.replay(WorkspaceId::LOCAL, seen.clone()).await.unwrap(),
        Replay::Resnapshot
    ));
    let refreshed = app.snapshot(WorkspaceId::LOCAL, Some(scope)).await.unwrap();
    assert_eq!(refreshed.messages.len(), 1);
    assert_eq!(refreshed.messages[0].text, "Persistent fixture message");
    assert!(refreshed.cursor.sequence >= seen.sequence);
    let rotated = app.rotate_browser_stream(WorkspaceId::LOCAL).await.unwrap();
    assert_ne!(rotated.epoch, refreshed.cursor.epoch);
    assert!(matches!(
        app.replay(WorkspaceId::LOCAL, refreshed.cursor)
            .await
            .unwrap(),
        Replay::Resnapshot
    ));
}

async fn start(path: &std::path::Path) -> Archive {
    let lock = File::create(path.join("stream-fixture.lock")).expect("disposable lock");
    Archive::open(path.to_path_buf(), lock, true, "a2".repeat(16))
        .await
        .expect("open archive")
}

#[tokio::test]
async fn notification_count_pruning_does_not_advance_the_high_water_backwards() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let archive = start(directory.path()).await;
    let old = archive.cursor(WorkspaceId::LOCAL).await.unwrap();
    let retained = archive
        .execute(|connection| {
            let tx = connection.transaction()?;
            tx.execute_batch(
                "WITH RECURSIVE batch(n) AS (
                VALUES(1) UNION ALL SELECT n + 1 FROM batch WHERE n < 10005
             )
             INSERT INTO browser_notifications (workspace_id, committed_at, resource)
             SELECT 1, unixepoch(), 1 FROM batch;",
            )?;
            append(&tx, WorkspaceId::LOCAL, None, Resource::Archive)?;
            let (count, floor, high_water) = tx.query_row(
                "SELECT (SELECT COUNT(*) FROM browser_notifications WHERE workspace_id = 1),
                 floor, high_water FROM browser_streams WHERE workspace_id = 1",
                [],
                |row| {
                    Ok((
                        row.get::<_, i64>(0)?,
                        row.get::<_, i64>(1)?,
                        row.get::<_, i64>(2)?,
                    ))
                },
            )?;
            tx.commit()?;
            Ok((count, floor, high_water))
        })
        .await
        .unwrap();
    assert_eq!(retained.0, COUNT_LIMIT);
    assert!(retained.1 > old.sequence);
    assert!(retained.2 > retained.1);
    assert!(matches!(
        archive.replay(WorkspaceId::LOCAL, old).await.unwrap(),
        Replay::Resnapshot
    ));
}
