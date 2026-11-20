use super::*;
use crate::{
    capture::{
        Coverage, Evidence, Input, Intake, LiveAuthority, LiveBatch, Message, Position, State,
    },
    policy::{PeerKey, PeerKind},
    work::Controls,
};

const DEMO_GROUP: PeerKey = PeerKey {
    kind: PeerKind::Channel,
    id: 17,
};

impl Archive {
    pub async fn seed_walkthrough(&self) -> Result<()> {
        self.execute(|connection| {
            connection.execute_batch(
                "INSERT INTO workspaces VALUES (2);
                 INSERT INTO accounts VALUES (1, 1, 'Pine'), (1, 2, 'Cedar'), (2, 1, 'Foreign');
                 INSERT INTO chats VALUES
                    (1, 1, 1, 'Demo Group', 1),
                    (1, 2, 1, 'Demo Group', 1),
                    (2, 1, 1, 'Demo Group', 1);
                 INSERT INTO chat_source VALUES (1, 1, 1, 3, 17), (1, 2, 1, 3, 17), (2, 1, 1, 3, 17);
                 INSERT INTO live_capture_interest VALUES (1, 1, 1, 1), (1, 2, 1, 1), (2, 1, 1, 1);",
            )?;
            Ok(())
        })
        .await?;

        let pine = self
            .walkthrough_authority(WorkspaceId::LOCAL, AccountId(1))
            .await?;
        let cedar = self
            .walkthrough_authority(WorkspaceId::LOCAL, AccountId(2))
            .await?;
        let foreign = self
            .walkthrough_authority(WorkspaceId(2), AccountId(1))
            .await?;
        for (authority, transitions) in [
            (
                pine,
                &[
                    (7, Some("abc")),
                    (7, Some("abc123")),
                    (7, Some("abc")),
                    (7, None),
                    (8, Some("Pebble from Pine")),
                ][..],
            ),
            (cedar, &[(7, Some("Pebble from Cedar"))][..]),
            (foreign, &[(7, Some("Pebble from Foreign"))][..]),
        ] {
            for (index, &(message, text)) in transitions.iter().enumerate() {
                let number = u8::try_from(index + 1).expect("bounded walkthrough observations");
                let input = Input::Message(Message {
                    peer: DEMO_GROUP,
                    id: message,
                    evidence: Evidence::Transition(Position::Channel {
                        id: DEMO_GROUP.id,
                        pts: i32::from(number),
                    }),
                    identity: vec![number],
                    state: text.map_or(State::Deleted, |value| State::Present {
                        text: value.into(),
                        sent_at: None,
                        edited_at: None,
                        outgoing: None,
                        reply_to: None,
                        sender: None,
                        media: Vec::new(),
                    }),
                });
                let committed = self
                    .commit_live(LiveBatch {
                        authority: authority.clone(),
                        previous: i64::from(number - 1),
                        delivery: [number; 16],
                        position: vec![number],
                        protected_peers: Vec::new(),
                        coverage: Some(Coverage::Unverified),
                        inputs: vec![input],
                        migrations: Vec::new(),
                    })
                    .await?;
                assert_eq!(committed, Intake::Committed(i64::from(number)));
            }
        }
        Ok(())
    }

    pub async fn seed_recovery_walkthrough(
        &self,
        store: &crate::windows::media::MediaStore,
    ) -> Result<()> {
        use crate::{
            accounts::model::{Phase as AccountPhase, Record},
            capture::{Media, MediaKind},
            media::{BlobDigest, Chunk, MediaEffect},
            work::WorkKind,
        };
        use sha2::{Digest, Sha256};

        let scope = AccountScope {
            workspace: WorkspaceId::LOCAL,
            account: AccountId(1),
        };
        let (authority, resume) = self
            .start_live(scope, 1)
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        let contents = b"synthetic original for offline storage qualification";
        let input = Input::Message(Message {
            peer: DEMO_GROUP,
            id: 9,
            evidence: Evidence::Transition(Position::Channel {
                id: DEMO_GROUP.id,
                pts: 6,
            }),
            identity: vec![6],
            state: State::Present {
                text: "Pebble recovery original".into(),
                sent_at: None,
                edited_at: None,
                outgoing: None,
                reply_to: None,
                sender: None,
                media: vec![Media {
                    kind: MediaKind::Document,
                    source_id: Some(36),
                    mime: Some("text/plain".into()),
                    filename: Some("fixture-original.txt".into()),
                    size: Some(contents.len() as i64),
                    locator: Some(vec![13, 27]),
                    metadata: None,
                }],
            },
        });
        self.commit_live(LiveBatch {
            authority,
            previous: resume.receipt,
            delivery: [6; 16],
            position: vec![6],
            protected_peers: Vec::new(),
            coverage: Some(Coverage::Unverified),
            inputs: vec![input],
            migrations: Vec::new(),
        })
        .await?;

        let lease = self
            .claim_work(&[WorkKind::Media])
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        let plan = self
            .reserve_media(&lease, u64::MAX)
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        let chunk = Chunk {
            offset: 0,
            len: contents.len(),
            digest: BlobDigest(Sha256::digest(contents).into()),
        };
        store
            .stage_chunk(&plan.key, 0, contents)
            .map_err(|_| ArchiveError::InvalidWork)?;
        self.finish_media(
            lease,
            MediaEffect::Receive {
                offset: 0,
                chunk: Some(chunk),
                complete: true,
                manifest: plan.manifest.including(chunk),
                safe_type: None,
                source_variant: BlobDigest([36; 32]),
                refreshed_locator: None,
            },
        )
        .await?;
        let length = contents.len() as u64;
        store
            .verify_staged_chunk(&plan.key, length, chunk)
            .map_err(|_| ArchiveError::InvalidWork)?;
        let lease = self
            .claim_work(&[WorkKind::Media])
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        self.finish_media(lease, MediaEffect::Verify { cursor: length })
            .await?;
        store
            .publish(&plan.key)
            .map_err(|_| ArchiveError::InvalidWork)?;
        let lease = self
            .claim_work(&[WorkKind::Media])
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        self.finish_media(lease, MediaEffect::Publish).await?;
        let mut original = store
            .read(&plan.key, length)
            .map_err(|_| ArchiveError::InvalidWork)?;
        original
            .chunk(chunk)
            .map_err(|_| ArchiveError::InvalidWork)?;
        let lease = self
            .claim_work(&[WorkKind::Media])
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        self.finish_media(lease, MediaEffect::Verify { cursor: length })
            .await?;
        let lease = self
            .claim_work(&[WorkKind::Media])
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        self.finish_media(lease, MediaEffect::Attach).await?;

        let record = serde_json::to_string(&Record {
            generation: 1,
            attempt: Some("22".repeat(16)),
            registration: Some("13".repeat(16)),
            telegram_user: Some(61),
            phase: AccountPhase::Revoking { problem: None },
            ..Record::default()
        })
        .map_err(|_| ArchiveError::AuthorizationState)?;
        self.execute(move |connection| {
            connection.execute(
                "INSERT INTO telegram_registration VALUES (1, ?1)",
                ["13".repeat(16)],
            )?;
            connection.execute("INSERT INTO telegram_accounts VALUES (1, 1, ?1)", [record])?;
            Ok(())
        })
        .await
    }

    async fn walkthrough_authority(
        &self,
        workspace: WorkspaceId,
        account: AccountId,
    ) -> Result<LiveAuthority> {
        let scope = AccountScope { workspace, account };
        self.set_work_controls(
            scope,
            Controls {
                generation: 1,
                policy_revision: 1,
                source_enabled: true,
                paused: false,
            },
        )
        .await?;
        let (authority, _) = self
            .start_live(scope, 1)
            .await?
            .ok_or(ArchiveError::StaleWork)?;
        Ok(authority)
    }
}
