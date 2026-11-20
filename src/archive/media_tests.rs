use std::fs::OpenOptions;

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

#[tokio::test]
async fn storage_wait_and_publication_survive_a_terminated_attempt_without_cross_scope_reads() {
    let temporary = tempfile::tempdir().unwrap();
    let root = temporary.path().to_path_buf();
    let identity = "9e".repeat(16);
    let open_lock = || {
        OpenOptions::new()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .open(root.join("writer.lock"))
            .unwrap()
    };
    let owner = WindowsOwner::current().unwrap();
    let store = MediaStore::new(&root, identity.clone(), owner);
    store.initialize().unwrap();
    let first_lock = open_lock();
    first_lock.try_lock().unwrap();
    let archive = Archive::open(root.clone(), first_lock, true, identity.clone())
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
    let low_space = STORE_RESERVE + ORIGINAL.len() as u64 - 1;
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
    let enough = low_space + RESUME_MARGIN + 1;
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
    assert!(matches!(
        archive.retained_original(SCOPE, media).await,
        Err(ArchiveError::NotFound)
    ));
    drop(archive);

    let next_lock = open_lock();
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
    crate::archive::recovery::verify(&root, &identity, &store).unwrap();
    let archive = Archive::open(root.clone(), next_lock, false, identity.clone())
        .await
        .unwrap();
    assert!(matches!(
        archive.finish_media(abandoned, MediaEffect::Publish).await,
        Err(ArchiveError::StaleWork)
    ));
    let lease = tokio::time::timeout(std::time::Duration::from_secs(6), async {
        loop {
            if let Some(lease) = archive.claim_work(&[WorkKind::Media]).await.unwrap() {
                break lease;
            }
            tokio::time::sleep(std::time::Duration::from_millis(50)).await;
        }
    })
    .await
    .unwrap();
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
    crate::archive::recovery::verify(&root, &identity, &store).unwrap();
    std::fs::write(&path, vec![b'!'; ORIGINAL.len()]).unwrap();
    assert!(matches!(
        crate::archive::recovery::verify(&root, &identity, &store),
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
