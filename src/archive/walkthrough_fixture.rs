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
