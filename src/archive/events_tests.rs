use std::fs::File;

use super::*;
use crate::archive::{SyntheticSource, ChatId, ChatScope};

#[tokio::test]
async fn pruned_and_rotated_events_keep_archive_history_and_reject_invalid_cursors() {
    let directory = tempfile::tempdir().expect("disposable archive");
    let first = start(directory.path()).await;
    let source = SyntheticSource::mount(first.clone()).await.expect("scoped synthetic input");
    let scope = ChatScope { account: AccountId(1), chat: ChatId(1) };
    let zero = first.snapshot(WorkspaceId::LOCAL, Some(scope)).await.unwrap().cursor;
    first.set_selection(WorkspaceId::LOCAL, scope, true, || Ok(())).await.unwrap();
    source.emit("Persistent fixture message".into(), "commit").await.unwrap();
    drop(source);

    let seen = match first.replay(WorkspaceId::LOCAL, zero.clone()).await.unwrap() {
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
    assert!(matches!(app.replay(WorkspaceId::LOCAL, forged).await.unwrap(), Replay::Foreign));
    let mut future = seen.clone();
    future.sequence = i64::MAX;
    assert!(matches!(app.replay(WorkspaceId::LOCAL, future).await.unwrap(), Replay::Future));
    let mut malformed = seen.clone();
    malformed.epoch = "short".into();
    assert!(matches!(app.replay(WorkspaceId::LOCAL, malformed).await.unwrap(), Replay::Malformed));

    app.execute(|connection| {
        let tx = connection.transaction()?;
        tx.execute("UPDATE browser_notifications SET committed_at = 1 WHERE workspace_id = 1", [])?;
        tx.commit()?;
        Ok(())
    }).await.unwrap();
    assert!(matches!(app.replay(WorkspaceId::LOCAL, seen.clone()).await.unwrap(), Replay::Resnapshot));
    let refreshed = app.snapshot(WorkspaceId::LOCAL, Some(scope)).await.unwrap();
    assert_eq!(refreshed.messages.len(), 1);
    assert_eq!(refreshed.messages[0].text, "Persistent fixture message");
    assert!(refreshed.cursor.sequence >= seen.sequence);
    let rotated = app.rotate_browser_stream(WorkspaceId::LOCAL).await.unwrap();
    assert_ne!(rotated.epoch, refreshed.cursor.epoch);
    assert!(matches!(app.replay(WorkspaceId::LOCAL, refreshed.cursor).await.unwrap(), Replay::Resnapshot));
}

async fn start(path: &std::path::Path) -> Archive {
    let lock = File::create(path.join("stream-fixture.lock")).expect("disposable lock");
    Archive::open(path.to_path_buf(), lock, true, "a2".repeat(16)).await.expect("open archive")
}
