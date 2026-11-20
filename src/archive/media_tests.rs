use std::{env, fs::OpenOptions, path::Path, process::Command, time::Duration};

use sha2::{Digest, Sha256};

use crate::{
    archive::{ChatId, ChatScope},
    capture::{Coverage, Evidence, Input, LiveBatch, Media, MediaKind, Message, State},
    windows::{media::MediaStore, security::WindowsOwner},
    work::{Condition, Controls, Status},
};

use super::*;

const SCOPE: AccountScope = AccountScope {
    workspace: WorkspaceId::LOCAL,
    account: AccountId(1),
};
const PEER: PeerKey = PeerKey {
    kind: PeerKind::Group,
    id: 71,
};
const ORIGINAL: &[u8] = b"a synthetic retained original";
const CRASH_READY: &str = "fixture-ready";

#[tokio::test]
async fn storage_wait_and_publication_survive_a_terminated_attempt_without_cross_scope_reads() {
    let temporary = tempfile::tempdir().unwrap();
    exercise_storage(temporary.path(), false, None).await;
}

#[tokio::test]
#[ignore = "fills only the dedicated 2 GiB NTFS volume in the offline Windows Sandbox"]
async fn physical_storage_pressure_and_publication() {
    assert_eq!(env::var("USERNAME").as_deref(), Ok("WDAGUtilityAccount"));
    assert_eq!(
        env::var("TV_DISPOSABLE_STORAGE_VOLUME").as_deref(),
        Ok("Q:")
    );
    let temporary = tempfile::tempdir_in(r"Q:\").unwrap();
    exercise_storage(temporary.path(), true, None).await;
}

#[tokio::test]
#[ignore = "killed by the parent after it observes a durable media boundary"]
async fn stop_before_media_commit() {
    let root = std::path::PathBuf::from(env::var_os("TV_STORAGE_CRASH_FIXTURE").unwrap());
    // The parent hands over its empty, uniquely named test folder.
    assert!(root.is_absolute() && root.read_dir().unwrap().next().is_none());
    let boundary = match env::var("TV_STORAGE_CRASH_BOUNDARY").as_deref() {
        Ok("receiving") => Phase::Receiving,
        Ok("publish") => Phase::Publish,
        _ => panic!("expected a test media boundary"),
    };
    exercise_storage(&root, false, Some(boundary)).await;
}

#[tokio::test]
async fn process_death_leaves_download_bytes_and_published_orphans_unavailable_until_reconciled() {
    for (name, phase) in [("receiving", Phase::Receiving), ("publish", Phase::Publish)] {
        let temporary = tempfile::tempdir().unwrap();
        let root = temporary.path();
        let mut child = Command::new(env::current_exe().unwrap())
            .args([
                "--exact",
                "archive::media::tests::stop_before_media_commit",
                "--ignored",
            ])
            .env("TV_STORAGE_CRASH_FIXTURE", root)
            .env("TV_STORAGE_CRASH_BOUNDARY", name)
            .spawn()
            .unwrap();
        let stopped = tokio::time::timeout(Duration::from_secs(12), async {
            while !root.join(CRASH_READY).is_file() {
                if child.try_wait().unwrap().is_some() {
                    return false;
                }
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
            true
        })
        .await;
        let killed = child.kill();
        let _ = child.wait().unwrap();
        assert!(matches!(stopped, Ok(true)), "child reached {name}");
        killed.expect("the fixture was waiting at the durable boundary");

        let identity = "9e".repeat(16);
        let owner = WindowsOwner::current().unwrap();
        let store = MediaStore::new(root, identity.clone(), owner);
        let writer_lock = open_fixture_lock(root);
        writer_lock.try_lock().unwrap();
        crate::archive::recovery::verify(root, &identity, &store).unwrap();
        let archive = Archive::open(root.to_path_buf(), writer_lock, false, identity)
            .await
            .unwrap();
        let media = archive
            .execute(|connection| {
                Ok(
                    connection.query_row("SELECT media_id FROM retained_original", [], |row| {
                        row.get::<_, i64>(0).map(MediaId)
                    })?,
                )
            })
            .await
            .unwrap();
        assert!(matches!(
            archive.retained_original(SCOPE, media).await,
            Err(ArchiveError::NotFound)
        ));
        let lease = claim_recovered_media(&archive).await;
        let plan = archive
            .reserve_media(&lease, store.free_space().unwrap())
            .await
            .unwrap()
            .unwrap();
        assert_eq!(plan.phase, phase);
        match phase {
            Phase::Receiving => assert_eq!(plan.received, 0),
            Phase::Publish => {
                assert_eq!(plan.received, ORIGINAL.len() as u64);
                assert!(matches!(
                    store.publish(&plan.key).unwrap(),
                    crate::windows::media::Publication::Existing
                ));
            }
            _ => unreachable!("publication crash boundaries"),
        }
    }
}

fn open_fixture_lock(root: &Path) -> std::fs::File {
    OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(root.join("writer.lock"))
        .unwrap()
}

async fn claim_recovered_media(archive: &Archive) -> Lease {
    tokio::time::timeout(Duration::from_secs(6), async {
        loop {
            if let Some(lease) = archive.claim_work(&[WorkKind::Media]).await.unwrap() {
                return lease;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
    })
    .await
    .unwrap()
}

async fn stop_at_boundary(root: &Path, boundary: Option<Phase>, current: Phase) {
    if boundary == Some(current) {
        std::fs::write(root.join(CRASH_READY), []).unwrap();
        std::future::pending::<()>().await;
    }
}

async fn exercise_storage(root: &Path, physical: bool, boundary: Option<Phase>) {
    let identity = "9e".repeat(16);
    let owner = WindowsOwner::current().unwrap();
    let store = MediaStore::new(root, identity.clone(), owner);
    store.initialize().unwrap();
    let first_lock = open_fixture_lock(root);
    first_lock.try_lock().unwrap();
    let archive = Archive::open(root.to_path_buf(), first_lock, true, identity.clone())
        .await
        .unwrap();
    archive
        .execute(|connection| {
            connection.execute_batch(
                "INSERT INTO accounts VALUES (1, 1, 'Pine'), (1, 2, 'Cedar');
             INSERT INTO chats VALUES (1, 1, 1, 'Fixture', 0);
             INSERT INTO chat_source VALUES (1, 1, 1, 2, 71);",
            )?;
            Ok(())
        })
        .await
        .unwrap();
    archive
        .set_work_controls(
            SCOPE,
            Controls {
                generation: 1,
                policy_revision: 0,
                source_enabled: true,
                paused: false,
            },
        )
        .await
        .unwrap();
    archive
        .save_selection(
            SCOPE.workspace,
            ChatScope {
                account: SCOPE.account,
                chat: ChatId(1),
            },
            0,
            true,
            || Ok(()),
        )
        .await
        .unwrap();
    let (authority, _) = archive.start_live(SCOPE, 1).await.unwrap().unwrap();
    archive
        .commit_live(LiveBatch {
            authority,
            previous: 0,
            delivery: [48; 16],
            position: vec![21],
            protected_peers: Vec::new(),
            coverage: Some(Coverage::Unverified),
            migrations: Vec::new(),
            inputs: vec![Input::Message(Message {
                peer: PEER,
                id: 44,
                evidence: Evidence::Unordered,
                identity: vec![5],
                state: State::Present {
                    text: "Fixture".into(),
                    sent_at: None,
                    edited_at: None,
                    outgoing: None,
                    reply_to: None,
                    sender: None,
                    media: vec![Media {
                        kind: MediaKind::Document,
                        source_id: Some(25),
                        mime: None,
                        filename: None,
                        size: Some(ORIGINAL.len() as i64),
                        locator: Some(vec![66]),
                        metadata: None,
                    }],
                },
            })],
        })
        .await
        .unwrap();
    let claim = |archive: &Archive| {
        let archive = archive.clone();
        async move {
            archive
                .claim_work(&[WorkKind::Media])
                .await
                .unwrap()
                .unwrap()
        }
    };
    let lease = claim(&archive).await;
    let filler = physical.then(|| {
        let before = store.free_space().unwrap();
        assert!((1024 * 1024 * 1024..=2 * 1024 * 1024 * 1024).contains(&before));
        let file = tempfile::NamedTempFile::new_in(root).unwrap();
        file.as_file().set_len(before - 64 * 1024 * 1024).unwrap();
        file.as_file().sync_all().unwrap();
        assert!(store.free_space().unwrap() < STORE_RESERVE);
        file
    });
    let minimum = STORE_RESERVE + ORIGINAL.len() as u64;
    let low_space = if physical {
        store.free_space().unwrap()
    } else {
        minimum - 1
    };
    assert!(
        archive
            .reserve_media(&lease, low_space)
            .await
            .unwrap()
            .is_none()
    );
    archive
        .finish_work(lease, Outcome::Wait(Condition::StoragePressure))
        .await
        .unwrap();
    assert!(
        archive
            .jobs(SCOPE.workspace, crate::work::JobId(0))
            .await
            .unwrap()
            .iter()
            .any(|job| job.kind == WorkKind::Media && job.status == Status::Waiting)
    );
    let backfill = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .expect("storage pressure should leave other work eligible");
    archive.finish_work(backfill, Outcome::Yield).await.unwrap();
    archive
        .release_media_waits(low_space + RESUME_MARGIN)
        .await
        .unwrap();
    assert!(
        archive
            .claim_work(&[WorkKind::Media])
            .await
            .unwrap()
            .is_none()
    );
    if let Some(filler) = &filler {
        let file = filler.as_file();
        let remaining = store.free_space().unwrap();
        file.set_len(file.metadata().unwrap().len() + remaining - 32 * 1024)
            .unwrap();
        file.sync_all().unwrap();
        let full = store.free_space().unwrap();
        assert!(full < crate::media::CHUNK_BYTES as u64);
        let key = ObjectKey::generate().unwrap();
        assert!(matches!(
            store.stage_chunk(&key, 0, &vec![0xa5; crate::media::CHUNK_BYTES]),
            Err(crate::windows::media::StoreError::Pressure)
        ));
        println!("Disk full bytes before a refused stage write: {full}");
    }
    drop(filler);
    let enough = if physical {
        let recovered = store.free_space().unwrap();
        println!("Storage capacity bytes: low={low_space}, recovered={recovered}");
        recovered
    } else {
        minimum + RESUME_MARGIN
    };
    archive.release_media_waits(enough).await.unwrap();

    let lease = claim(&archive).await;
    let transfer = archive
        .reserve_media(&lease, enough)
        .await
        .unwrap()
        .unwrap();
    let media = transfer.source.id;
    let block = Chunk {
        offset: 0,
        len: ORIGINAL.len(),
        digest: BlobDigest(Sha256::digest(ORIGINAL).into()),
    };
    store
        .stage_chunk(&transfer.key, 0, b"discarded uncommitted attempt")
        .unwrap();
    stop_at_boundary(root, boundary, Phase::Receiving).await;
    store
        .stage_chunk(&transfer.key, transfer.received, ORIGINAL)
        .unwrap();
    archive
        .finish_media(
            lease,
            MediaEffect::Receive {
                offset: 0,
                chunk: Some(block),
                complete: true,
                manifest: transfer.manifest.including(block),
                safe_type: None,
                source_variant: BlobDigest([98; 32]),
                refreshed_locator: None,
            },
        )
        .await
        .unwrap();

    let lease = claim(&archive).await;
    let verify = archive
        .reserve_media(&lease, enough)
        .await
        .unwrap()
        .unwrap();
    assert_eq!(verify.phase, Phase::VerifyStage);
    assert_eq!(verify.next, Some(block));
    store
        .verify_staged_chunk(&verify.key, verify.received, block)
        .unwrap();
    archive
        .finish_media(
            lease,
            MediaEffect::Verify {
                cursor: ORIGINAL.len() as u64,
            },
        )
        .await
        .unwrap();

    let abandoned = claim(&archive).await;
    let ready = archive
        .reserve_media(&abandoned, enough)
        .await
        .unwrap()
        .unwrap();
    assert_eq!(ready.phase, Phase::Publish);
    assert!(matches!(
        store.publish(&ready.key).unwrap(),
        crate::windows::media::Publication::Published
    ));
    stop_at_boundary(root, boundary, Phase::Publish).await;
    assert!(matches!(
        archive.retained_original(SCOPE, media).await,
        Err(ArchiveError::NotFound)
    ));
    drop(archive);

    let next_lock = open_fixture_lock(root);
    tokio::time::timeout(std::time::Duration::from_secs(2), async {
        loop {
            if next_lock.try_lock().is_ok() {
                break;
            }
            tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        }
    })
    .await
    .unwrap();
    crate::archive::recovery::verify(root, &identity, &store).unwrap();
    let archive = Archive::open(root.to_path_buf(), next_lock, false, identity.clone())
        .await
        .unwrap();
    assert!(matches!(
        archive.finish_media(abandoned, MediaEffect::Publish).await,
        Err(ArchiveError::StaleWork)
    ));
    let lease = claim_recovered_media(&archive).await;
    let again = archive
        .reserve_media(&lease, enough)
        .await
        .unwrap()
        .unwrap();
    assert_eq!(again.key, ready.key);
    assert!(matches!(
        store.publish(&again.key).unwrap(),
        crate::windows::media::Publication::Existing
    ));
    archive
        .finish_media(lease, MediaEffect::Publish)
        .await
        .unwrap();

    let lease = claim(&archive).await;
    let published = archive
        .reserve_media(&lease, enough)
        .await
        .unwrap()
        .unwrap();
    assert_eq!(published.phase, Phase::VerifyPublished);
    assert_eq!(published.next, Some(block));
    let mut original = store.read(&published.key, published.received).unwrap();
    assert_eq!(original.chunk(block).unwrap(), ORIGINAL);
    drop(original);
    archive
        .finish_media(
            lease,
            MediaEffect::Verify {
                cursor: ORIGINAL.len() as u64,
            },
        )
        .await
        .unwrap();

    let lease = claim(&archive).await;
    assert_eq!(
        archive
            .finish_media(lease.clone(), MediaEffect::Attach)
            .await
            .unwrap(),
        Publication::Applied
    );
    let after = archive.cursor(SCOPE.workspace).await.unwrap();
    assert_eq!(
        archive
            .finish_media(lease, MediaEffect::Attach)
            .await
            .unwrap(),
        Publication::AlreadyComplete
    );
    assert_eq!(archive.cursor(SCOPE.workspace).await.unwrap(), after);
    assert_eq!(
        archive.retained_original(SCOPE, media).await.unwrap().key,
        ready.key
    );
    let (authority, resume) = archive.start_live(SCOPE, 1).await.unwrap().unwrap();
    archive
        .commit_live(LiveBatch {
            authority,
            previous: resume.receipt,
            delivery: [49; 16],
            position: resume.position,
            protected_peers: resume.protected_peers,
            coverage: None,
            migrations: Vec::new(),
            inputs: vec![Input::Message(Message {
                peer: PEER,
                id: 44,
                evidence: Evidence::Transition(crate::capture::Position::Common(2)),
                identity: vec![1],
                state: State::Deleted,
            })],
        })
        .await
        .unwrap();
    assert_eq!(
        archive.retained_original(SCOPE, media).await.unwrap().key,
        ready.key
    );

    let unrelated = AccountScope {
        account: AccountId(2),
        ..SCOPE
    };
    assert!(matches!(
        archive.retained_original(unrelated, media).await,
        Err(ArchiveError::NotFound)
    ));
    archive
        .mark_original_damaged(unrelated, media)
        .await
        .unwrap();
    assert!(archive.retained_original(SCOPE, media).await.is_ok());
    let path = root
        .join("media")
        .join("originals")
        .join(ready.key.as_str());
    crate::archive::recovery::verify(root, &identity, &store).unwrap();
    std::fs::write(&path, vec![b'!'; ORIGINAL.len()]).unwrap();
    assert!(matches!(
        crate::archive::recovery::verify(root, &identity, &store),
        Err(ArchiveError::UnsupportedArchive)
    ));
    archive.mark_original_damaged(SCOPE, media).await.unwrap();
    assert!(matches!(
        archive.retained_original(SCOPE, media).await,
        Err(ArchiveError::NotFound)
    ));
    assert!(
        archive
            .jobs(SCOPE.workspace, crate::work::JobId(0))
            .await
            .unwrap()
            .iter()
            .any(|job| job.kind == WorkKind::Media && job.status == Status::NeedsAttention)
    );
}
