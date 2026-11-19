use super::*;
use crate::{
    policy::SelectionEdit,
    reader::{PreferenceChange, SearchQuery, Theme},
};

async fn fixture() -> (tempfile::TempDir, Archive) {
    let directory = tempfile::tempdir().unwrap();
    let lock = std::fs::File::create(directory.path().join("fixture.lock")).unwrap();
    let archive = Archive::open(directory.path().into(), lock, true, "f7".repeat(16))
        .await
        .unwrap();
    archive
        .execute(|connection| {
            connection.execute_batch(
                "INSERT INTO workspaces VALUES (2);
             INSERT INTO accounts VALUES (1,1,'Pine'),(1,2,'Cedar'),(2,1,'Foreign');
             INSERT INTO chats VALUES
                (1,1,1,'Field Pine',1),(1,1,2,'Pine drafts',0),(1,1,3,'Pine sketches',0),
                (1,2,1,'Field Cedar',1),(2,1,1,'Field Foreign',1);",
            )?;
            Ok(())
        })
        .await
        .unwrap();
    (directory, archive)
}

const PINE: AccountScope = AccountScope {
    workspace: WorkspaceId::LOCAL,
    account: AccountId(1),
};
const CEDAR: AccountScope = AccountScope {
    workspace: WorkspaceId::LOCAL,
    account: AccountId(2),
};
const FOREIGN: AccountScope = AccountScope {
    workspace: WorkspaceId(2),
    account: AccountId(1),
};

#[tokio::test]
async fn windows_reader_paginates_legacy_rows_and_scopes_search_and_location() {
    use crate::archive::{CaptureBatch, MessageInput};

    let (_directory, archive) = fixture().await;
    for (scope, label) in [(PINE, "pine"), (CEDAR, "cedar"), (FOREIGN, "foreign")] {
        archive
            .commit_batch(CaptureBatch {
                owner: scope,
                previous: 0,
                position: 1,
                items: (1..=60)
                    .map(|id| MessageInput {
                        chat: ChatId(1),
                        message_id: id,
                        text: format!("pebble {label} {id}"),
                    })
                    .collect(),
            })
            .await
            .unwrap();
    }

    let latest = archive
        .reader_timeline(PINE, ChatId(1), TimelineQuery::Latest)
        .await
        .unwrap();
    let first = latest.rows[0].anchor;
    assert!(latest.older && !latest.newer);
    assert_eq!(first.message, SourceMessage(13));
    let earlier = archive
        .reader_timeline(PINE, ChatId(1), TimelineQuery::Before { anchor: first })
        .await
        .unwrap();
    assert_eq!(earlier.rows.len(), 12);
    assert!(!earlier.older && earlier.newer);
    assert!(
        earlier
            .rows
            .iter()
            .all(|row| row.sender.is_none() && row.sent_at.is_none())
    );

    for (scope, label) in [(PINE, "pine"), (CEDAR, "cedar"), (FOREIGN, "foreign")] {
        let search = archive
            .reader_search(
                scope,
                SearchQuery {
                    text: "pebble".into(),
                    chat: None,
                    after: None,
                    chat_after: None,
                },
            )
            .await
            .unwrap();
        assert_eq!(search.message_count, 60);
        assert_eq!(search.messages.len(), 30);
        assert!(search.messages.iter().all(|hit| hit.text.contains(label)));
        let more = archive
            .reader_search(
                scope,
                SearchQuery {
                    text: "pebble".into(),
                    chat: Some(ChatId(1)),
                    after: search.next,
                    chat_after: None,
                },
            )
            .await
            .unwrap();
        assert!(more.next.is_none());
        assert_eq!(more.messages.len(), 30);
    }

    archive
        .save_reader_preference(
            PINE.workspace,
            PreferenceChange::Location {
                account: PINE.account,
                chat: Some(ChatId(3)),
            },
            || Ok(()),
        )
        .await
        .unwrap();
    assert!(matches!(
        archive
            .save_reader_preference(
                PINE.workspace,
                PreferenceChange::Location {
                    account: CEDAR.account,
                    chat: Some(ChatId(3)),
                },
                || Ok(())
            )
            .await,
        Err(ArchiveError::NotFound)
    ));
    let saved = archive
        .save_reader_preference(
            PINE.workspace,
            PreferenceChange::Theme {
                theme: Theme::Dark,
                expected_revision: 0,
            },
            || Ok(()),
        )
        .await
        .unwrap();
    assert_eq!(saved.theme_revision, 1);
    assert_eq!(saved.chat, Some(ChatId(3)));
    assert!(matches!(
        archive
            .save_reader_preference(
                PINE.workspace,
                PreferenceChange::Theme {
                    theme: Theme::Light,
                    expected_revision: 0,
                },
                || Ok(())
            )
            .await,
        Err(ArchiveError::StaleWork)
    ));
    assert_eq!(
        archive
            .reader_preferences(FOREIGN.workspace)
            .await
            .unwrap()
            .theme,
        Theme::System
    );
}

#[tokio::test]
async fn batch_selection_checks_scope_and_fences_all_edits_with_one_revision() {
    let (_directory, archive) = fixture().await;
    let edits = |followed| {
        vec![
            SelectionEdit {
                chat: ChatId(2),
                selected: followed,
            },
            SelectionEdit {
                chat: ChatId(3),
                selected: followed,
            },
        ]
    };
    let updated = archive
        .save_selections(PINE, 0, edits(true), || Ok(()))
        .await
        .unwrap();
    assert_eq!(updated.desired, 1);
    let catalog = archive
        .catalog(PINE, ChatId(0), String::new())
        .await
        .unwrap();
    assert!(catalog.chats.iter().all(|chat| chat.selected));
    assert!(matches!(
        archive
            .save_selections(PINE, 0, edits(false), || Ok(()))
            .await,
        Err(ArchiveError::StaleWork)
    ));
    assert!(matches!(
        archive
            .save_selections(CEDAR, 0, edits(true), || Ok(()))
            .await,
        Err(ArchiveError::NotFound)
    ));
    assert_eq!(
        archive
            .catalog(CEDAR, ChatId(0), String::new())
            .await
            .unwrap()
            .revisions
            .desired,
        0
    );
    assert!(
        archive
            .catalog(PINE, ChatId(0), String::new())
            .await
            .unwrap()
            .chats
            .iter()
            .all(|chat| chat.selected)
    );
}
