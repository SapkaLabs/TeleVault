use std::fs::File;

use super::*;
use crate::{
    archive::{AccountId, WorkspaceId},
    capture::{Media, MediaKind, Sender},
    policy::{PeerKey, PeerKind},
};

const OWNER: AccountScope = AccountScope {
    workspace: WorkspaceId::LOCAL,
    account: AccountId(1),
};
const OTHER_ACCOUNT: AccountScope = AccountScope {
    workspace: WorkspaceId::LOCAL,
    account: AccountId(2),
};
const PEER: PeerKey = PeerKey {
    kind: PeerKind::Channel,
    id: 17,
};

async fn fixture() -> (tempfile::TempDir, Archive) {
    let directory = tempfile::tempdir().unwrap();
    let lock = File::create(directory.path().join("fixture.lock")).unwrap();
    let archive = Archive::open(directory.path().into(), lock, true, "c2".repeat(16))
        .await
        .unwrap();
    archive.execute(|connection| {
        connection.execute_batch(
            "INSERT INTO accounts VALUES (1, 1, 'Pine'), (1, 2, 'Cedar');
             INSERT INTO chats VALUES (1, 1, 1, 'Synthetic channel', 1), (1, 2, 1, 'Synthetic channel', 1);
             INSERT INTO chat_source VALUES (1, 1, 1, 3, 17), (1, 2, 1, 3, 17);
             INSERT INTO live_capture_interest VALUES (1, 1, 1, 1), (1, 2, 1, 1);",
        )?;
        Ok(())
    }).await.unwrap();
    for scope in [OWNER, OTHER_ACCOUNT] {
        archive.set_work_controls(scope, controls()).await.unwrap();
    }
    (directory, archive)
}

fn controls() -> Controls {
    Controls {
        generation: 1,
        policy_revision: 1,
        source_enabled: true,
        paused: false,
    }
}

fn transition(pts: i32, text: &str) -> Input {
    Input::Message(Message {
        peer: PEER,
        id: 123,
        evidence: Evidence::Transition(Position::Channel { id: PEER.id, pts }),
        identity: text.as_bytes().to_vec(),
        state: State::Present {
            text: text.into(),
            sent_at: None,
            edited_at: None,
            outgoing: None,
            reply_to: None,
            sender: Some(Sender {
                peer: PeerKey {
                    kind: PeerKind::Person,
                    id: 41,
                },
                display: Some("Synthetic sender".into()),
            }),
            media: if pts == 2 {
                vec![Media {
                    kind: MediaKind::Document,
                    source_id: Some(62),
                    mime: Some("text/plain".into()),
                    filename: Some("synthetic.txt".into()),
                    size: Some(4),
                    locator: Some(vec![32, 33]),
                    metadata: None,
                }]
            } else {
                Vec::new()
            },
        },
    })
}

fn tombstone(pts: i32) -> Input {
    Input::Message(Message {
        peer: PEER,
        id: 123,
        evidence: Evidence::Transition(Position::Channel { id: PEER.id, pts }),
        identity: vec![1],
        state: State::Deleted,
    })
}

fn batch(auth: &LiveAuthority, previous: u8, token: u8, inputs: Vec<Input>) -> LiveBatch {
    LiveBatch {
        authority: auth.clone(),
        previous: i64::from(previous),
        delivery: [token; 16],
        position: vec![previous + 1],
        protected_peers: vec![token + 16],
        coverage: Some(Coverage::Unverified),
        inputs,
        migrations: Vec::new(),
    }
}

#[tokio::test]
async fn rollback_keeps_the_last_eligible_position_and_publishes_no_partial_work() {
    let (_directory, archive) = fixture().await;
    let (auth, start) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    assert_eq!(start.receipt, 0);
    assert_eq!(
        archive
            .commit_live(batch(&auth, 0, 11, vec![transition(1, "abc")]))
            .await
            .unwrap(),
        Intake::Committed(1)
    );
    let before = archive.cursor(OWNER.workspace).await.unwrap();
    let prepared = || {
        let mut renamed = transition(3, "abc");
        if let Input::Message(Message {
            state:
                State::Present {
                    sender: Some(sender),
                    ..
                },
            ..
        }) = &mut renamed
        {
            sender.display = Some("Renamed sender".into());
        }
        batch(&auth, 1, 12, vec![transition(2, "abc123"), renamed])
    };
    let failed = archive.admit_live(prepared(), true).await;
    assert!(matches!(failed, Err(ArchiveError::InjectedFailure)));
    let (_, restart) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    assert_eq!(restart.receipt, 1);
    assert_eq!(restart.position, [1]);
    assert_eq!(restart.protected_peers, [27]);
    assert_eq!(archive.cursor(OWNER.workspace).await.unwrap(), before);
    assert!(
        archive
            .jobs(OWNER.workspace, crate::work::JobId(0))
            .await
            .unwrap()
            .is_empty()
    );
    assert_eq!(
        archive.commit_live(prepared()).await.unwrap(),
        Intake::Committed(2)
    );
    let published = archive.cursor(OWNER.workspace).await.unwrap();
    assert_eq!(
        archive.commit_live(prepared()).await.unwrap(),
        Intake::AlreadyCommitted(2)
    );
    assert_eq!(archive.cursor(OWNER.workspace).await.unwrap(), published);

    let rows = archive
        .execute(|connection| {
            let mut statement = connection
                .prepare("SELECT body, sender_display FROM captured_observation ORDER BY id")?;
            Ok(statement
                .query_map([], |row| {
                    Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?))
                })?
                .collect::<rusqlite::Result<Vec<_>>>()?)
        })
        .await
        .unwrap();
    assert_eq!(
        rows,
        [
            ("abc".into(), "Synthetic sender".into()),
            ("abc123".into(), "Synthetic sender".into()),
            ("abc".into(), "Renamed sender".into())
        ]
    );
    assert_eq!(
        archive
            .jobs(OWNER.workspace, crate::work::JobId(0))
            .await
            .unwrap()
            .len(),
        1
    );
}

#[tokio::test]
async fn repeated_inputs_ambiguous_deletes_and_account_controls_preserve_scoped_current_state() {
    let (_directory, archive) = fixture().await;
    let (auth, _) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    let (other, _) = archive.start_live(OTHER_ACCOUNT, 1).await.unwrap().unwrap();
    archive
        .commit_live(batch(&auth, 0, 10, vec![transition(1, "Pine")]))
        .await
        .unwrap();
    archive
        .commit_live(batch(&other, 0, 10, vec![transition(1, "Cedar")]))
        .await
        .unwrap();
    archive
        .commit_live(batch(
            &auth,
            1,
            11,
            vec![
                transition(1, "Pine"),
                Input::Unresolved {
                    peer: None,
                    message_id: Some(123),
                    evidence: vec![19],
                },
                tombstone(3),
                transition(1, "different payload"),
            ],
        ))
        .await
        .unwrap();

    let current = archive
        .execute(|connection| {
            let mut statement = connection.prepare(
                "SELECT c.account_id, o.deleted, o.body
             FROM current_message c JOIN captured_observation o ON o.id = c.observation_id
             ORDER BY c.account_id",
            )?;
            let rows = statement
                .query_map([], |row| {
                    Ok((
                        row.get::<_, i64>(0)?,
                        row.get::<_, bool>(1)?,
                        row.get::<_, Option<String>>(2)?,
                    ))
                })?
                .collect::<rusqlite::Result<Vec<_>>>()?;
            let replays: i64 =
                connection
                    .query_row("SELECT count(*) FROM capture_replay", [], |row| row.get(0))?;
            let ambiguous: i64 = connection.query_row(
                "SELECT count(*) FROM capture_input WHERE outcome = 4",
                [],
                |row| row.get(0),
            )?;
            Ok((rows, replays, ambiguous))
        })
        .await
        .unwrap();
    assert_eq!(
        current.0,
        [(1, true, None), (2, false, Some("Cedar".into()))]
    );
    assert_eq!(current.1, 1);
    assert_eq!(current.2, 1);

    archive
        .set_work_controls(
            OWNER,
            Controls {
                policy_revision: 2,
                ..controls()
            },
        )
        .await
        .unwrap();
    let rejected = archive
        .commit_live(batch(&auth, 2, 12, vec![transition(4, "stale")]))
        .await;
    assert!(matches!(rejected, Err(ArchiveError::StaleWork)));
    archive
        .set_work_controls(
            OWNER,
            Controls {
                generation: 2,
                policy_revision: 2,
                ..controls()
            },
        )
        .await
        .unwrap();
    assert!(archive.start_live(OWNER, 1).await.unwrap().is_none());
    assert_eq!(
        archive
            .start_live(OWNER, 2)
            .await
            .unwrap()
            .unwrap()
            .1
            .receipt,
        2
    );
}

#[tokio::test]
async fn history_page_is_atomic_and_an_older_snapshot_cannot_resurrect_a_deleted_message() {
    use crate::archive::ChatScope;
    use crate::capture::{HistoryContinuation, HistoryPage};

    let (_directory, archive) = fixture().await;
    let (auth, _) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    archive
        .commit_live(batch(
            &auth,
            0,
            52,
            vec![transition(1, "Pine"), tombstone(3)],
        ))
        .await
        .unwrap();
    let id = archive
        .enqueue_work(JobSpec {
            scope: OWNER,
            kind: WorkKind::Backfill,
            target: "chat:1".into(),
            parameters_version: 1,
        })
        .await
        .unwrap();
    archive
        .execute(move |connection| policy::bind(connection, id, OWNER, ChatId(1)))
        .await
        .unwrap();

    let lease = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .unwrap();
    let before = archive.history_request(&lease).await.unwrap();
    let snapshot = || {
        let Input::Message(mut message) = transition(1, "old snapshot") else {
            unreachable!()
        };
        message.evidence = Evidence::Unordered;
        Input::Message(message)
    };
    let stray = {
        let Input::Message(mut message) = snapshot() else {
            unreachable!()
        };
        message.peer.id = PEER.id + 1;
        Input::Message(message)
    };
    let fault = archive
        .finish_history(
            lease.clone(),
            HistoryPage {
                request: before,
                migrations: Vec::new(),
                inputs: vec![snapshot(), stray],
                continuation: HistoryContinuation::More {
                    before: 123,
                    upper_bound: 123,
                },
            },
        )
        .await;
    assert!(matches!(fault, Err(ArchiveError::InvalidBatch)));
    assert_eq!(archive.history_request(&lease).await.unwrap(), before);
    archive
        .finish_history(
            lease,
            HistoryPage {
                request: before,
                migrations: Vec::new(),
                inputs: vec![snapshot()],
                continuation: HistoryContinuation::More {
                    before: 123,
                    upper_bound: 123,
                },
            },
        )
        .await
        .unwrap();

    let new_attempt = archive
        .claim_work(&[WorkKind::Backfill])
        .await
        .unwrap()
        .unwrap();
    let resumed = archive.history_request(&new_attempt).await.unwrap();
    assert_eq!((resumed.before, resumed.upper_bound), (123, 123));
    let (_, position) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    assert_eq!((position.receipt, position.position), (1, vec![1]));

    let snapshot = archive
        .snapshot(
            OWNER.workspace,
            Some(ChatScope {
                account: OWNER.account,
                chat: ChatId(1),
            }),
        )
        .await
        .unwrap();
    assert_eq!(snapshot.messages.len(), 1);
    assert_eq!(snapshot.messages[0].text, "Deleted in Telegram");
    let history = archive
        .execute(|connection| {
            let retained: i64 =
                connection.query_row("SELECT count(*) FROM captured_observation", [], |row| {
                    row.get(0)
                })?;
            Ok(retained)
        })
        .await
        .unwrap();
    assert_eq!(history, 3);
}

#[tokio::test]
async fn pause_and_resume_never_revalidates_the_pre_pause_capture_authority() {
    let (_directory, archive) = fixture().await;
    let (authority, _) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    archive
        .set_work_controls(
            OWNER,
            Controls {
                paused: true,
                ..controls()
            },
        )
        .await
        .unwrap();
    assert!(archive.start_live(OWNER, 1).await.unwrap().is_none());
    archive.set_work_controls(OWNER, controls()).await.unwrap();
    let stale = archive
        .commit_live(batch(&authority, 0, 75, vec![transition(1, "old owner")]))
        .await;
    assert!(matches!(stale, Err(ArchiveError::StaleWork)));
    let (new, resume) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    assert_eq!(resume.receipt, 0);
    assert_eq!(
        archive
            .commit_live(batch(&new, 0, 76, vec![transition(1, "resumed")]))
            .await
            .unwrap(),
        Intake::Committed(1)
    );
}

#[tokio::test]
async fn verified_migrations_preserve_source_identities_and_an_explicit_successor_choice() {
    use crate::archive::ChatScope;
    use crate::capture::{Migration, MigrationAccess};
    let (_directory, archive) = fixture().await;
    let group = PeerKey {
        kind: PeerKind::Group,
        id: 18,
    };
    let successor = PeerKey {
        kind: PeerKind::Channel,
        id: 21,
    };
    archive
        .execute(move |connection| {
            connection.execute_batch(
                "INSERT INTO capture_policy VALUES (1, 1, 1, 1), (1, 2, 1, 1);
             INSERT INTO chats VALUES
               (1, 1, 2, 'Old group', 1), (1, 2, 2, 'Old group', 1),
               (1, 1, 3, 'New group', 0), (1, 2, 3, 'New group', 0),
               (1, 1, 4, 'New group', 0);
             INSERT INTO chat_source VALUES
               (1, 1, 2, 2, 18), (1, 2, 2, 2, 18),
               (1, 1, 3, 3, 21), (1, 2, 3, 3, 21), (1, 1, 4, 3, 22);
             INSERT INTO live_capture_interest VALUES (1, 1, 2, 1), (1, 2, 2, 1);",
            )?;
            Ok(())
        })
        .await
        .unwrap();

    let cedar_successor = ChatScope {
        account: OTHER_ACCOUNT.account,
        chat: ChatId(3),
    };
    archive
        .save_selection(OTHER_ACCOUNT.workspace, cedar_successor, 1, true, || Ok(()))
        .await
        .unwrap();
    archive
        .save_selection(
            OTHER_ACCOUNT.workspace,
            cedar_successor,
            2,
            false,
            || Ok(()),
        )
        .await
        .unwrap();

    for scope in [OWNER, OTHER_ACCOUNT] {
        let (auth, _) = archive.start_live(scope, 1).await.unwrap().unwrap();
        let message = |peer: PeerKey, evidence: Evidence, text: &str| {
            Input::Message(Message {
                peer,
                id: 91,
                evidence,
                identity: text.as_bytes().to_vec(),
                state: State::Present {
                    text: text.into(),
                    sent_at: None,
                    edited_at: None,
                    outgoing: None,
                    reply_to: None,
                    sender: None,
                    media: Vec::new(),
                },
            })
        };
        let initial = message(
            group,
            Evidence::Transition(Position::Common(3)),
            "Before migration",
        );
        let mut confirmed = batch(&auth, 0, 82, vec![initial]);
        confirmed.migrations.push(Migration {
            predecessor: group,
            successor,
            access: MigrationAccess::Verified {
                name: "New group".into(),
            },
        });
        archive.commit_live(confirmed).await.unwrap();
        archive.acknowledge_policies().await.unwrap();
        let (auth, _) = archive.start_live(scope, 1).await.unwrap().unwrap();
        let now = message(
            successor,
            Evidence::Transition(Position::Channel {
                id: successor.id,
                pts: 4,
            }),
            "After migration",
        );
        archive
            .commit_live(batch(&auth, 1, 83, vec![now]))
            .await
            .unwrap();
    }
    let combined = archive
        .snapshot(
            OWNER.workspace,
            Some(ChatScope {
                account: OWNER.account,
                chat: ChatId(2),
            }),
        )
        .await
        .unwrap();
    let messages = combined
        .messages
        .into_iter()
        .map(|message| (message.source_chat, message.text))
        .collect::<Vec<_>>();
    assert_eq!(
        messages,
        [
            (Some(ChatId(2)), "Before migration".into()),
            (Some(ChatId(3)), "After migration".into())
        ]
    );
    let cedar = archive
        .snapshot(
            OTHER_ACCOUNT.workspace,
            Some(ChatScope {
                account: OTHER_ACCOUNT.account,
                chat: ChatId(2),
            }),
        )
        .await
        .unwrap();
    assert_eq!(cedar.messages.len(), 1);
    assert_eq!(cedar.messages[0].text, "Before migration");
    let states = archive.execute(|connection| {
        let mut query = connection.prepare(
            "SELECT account_id, status, inherited_revision FROM capture_migration ORDER BY account_id",
        )?;
        Ok(query.query_map([], |row| Ok((
            row.get::<_, i64>(0)?, row.get::<_, i64>(1)?, row.get::<_, Option<i64>>(2)?,
        )))?.collect::<rusqlite::Result<Vec<_>>>()?)
    }).await.unwrap();
    assert_eq!(states, [(1, 4, Some(2)), (2, 5, None)]);
    let lookalike = archive
        .catalog(OWNER, ChatId(3), "New".into())
        .await
        .unwrap();
    assert_eq!(lookalike.chats.len(), 1);
    assert!(!lookalike.chats[0].selected);
}

#[tokio::test]
async fn reader_search_follows_confirmed_edits_and_links_to_the_last_retained_deleted_revision() {
    use crate::reader::{Anchor, Availability, SearchQuery, SourceMessage, TimelineQuery};
    let (_directory, archive) = fixture().await;
    let (owner, _) = archive.start_live(OWNER, 1).await.unwrap().unwrap();
    let (other, _) = archive.start_live(OTHER_ACCOUNT, 1).await.unwrap().unwrap();
    archive
        .commit_live(batch(
            &other,
            0,
            32,
            vec![transition(1, "different account")],
        ))
        .await
        .unwrap();
    archive
        .commit_live(batch(
            &owner,
            0,
            33,
            vec![transition(1, "abc"), transition(2, "abc123")],
        ))
        .await
        .unwrap();
    let search = |term: &str| SearchQuery {
        text: term.into(),
        chat: None,
        after: None,
        chat_after: None,
    };
    assert_eq!(
        archive
            .reader_search(OWNER, search("abc123"))
            .await
            .unwrap()
            .message_count,
        1
    );
    assert_eq!(
        archive
            .reader_search(OTHER_ACCOUNT, search("abc123"))
            .await
            .unwrap()
            .message_count,
        0
    );

    archive
        .commit_live(batch(
            &owner,
            1,
            34,
            vec![transition(3, "abc"), tombstone(4)],
        ))
        .await
        .unwrap();
    assert_eq!(
        archive
            .reader_search(OWNER, search("abc123"))
            .await
            .unwrap()
            .message_count,
        0
    );
    let found = archive.reader_search(OWNER, search("abc")).await.unwrap();
    let anchor = Anchor {
        chat: ChatId(1),
        message: SourceMessage(123),
    };
    let hit = &found.messages[0];
    assert_eq!(hit.anchor, anchor);
    assert!(hit.deleted);
    let reader = archive
        .reader_timeline(OWNER, ChatId(1), TimelineQuery::Around { anchor })
        .await
        .unwrap();
    assert!(reader.rows[0].deleted);
    assert!(reader.rows[0].text.is_none());

    let history = archive.reader_history(OWNER, anchor, None).await.unwrap();
    assert_eq!(
        history
            .revisions
            .iter()
            .map(|item| item.text.as_deref())
            .collect::<Vec<_>>(),
        [Some("abc"), Some("abc123"), Some("abc"), None]
    );
    assert_eq!(history.revisions[2].id, hit.observation);
    assert_eq!(history.revisions[1].media.len(), 1);
    assert!(matches!(
        history.revisions[1].media[0].state,
        Availability::Pending
    ));
    assert!(history.revisions[2].media.is_empty());
}
