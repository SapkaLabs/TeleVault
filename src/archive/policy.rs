use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

use super::{
    AccountId, AccountScope, Archive, ArchiveError, Chat, ChatId, ChatScope, Result, WorkspaceId,
    events, work,
};
use crate::{
    policy::{Catalog, DiscoveredChat, PeerKind, Revisions, SelectionEdit},
    work::{Controls, JobSpec, WorkKind},
};

#[cfg(windows)]
use crate::access::Grant;

impl Archive {
    #[cfg(windows)]
    pub async fn apply_discovery(
        &self,
        scope: AccountScope,
        generation: i64,
        entries: Vec<DiscoveredChat>,
        grant: Grant,
    ) -> Result<()> {
        if entries.len() > 64 || scope.workspace != grant.workspace() {
            return Err(ArchiveError::InvalidWork);
        }
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let transaction =
                connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = grant.permit().map_err(|_| ArchiveError::AccessExpired)?;
            let current = work::gate(&transaction, scope)?.ok_or(ArchiveError::NotFound)?;
            if generation != current.generation || !current.source_enabled || current.paused {
                return Err(ArchiveError::StaleWork);
            }
            let mut changed = false;
            for entry in entries {
                changed |= upsert_chat(&transaction, scope, entry)?;
            }
            if changed {
                events::append(
                    &transaction,
                    scope.workspace,
                    Some(scope.account),
                    events::Resource::Account,
                )?;
            }
            transaction.commit()?;
            if changed {
                let _ = wake.send(());
            }
            Ok(())
        })
        .await
    }

    pub async fn catalog(
        &self,
        scope: AccountScope,
        after: ChatId,
        search: String,
    ) -> Result<Catalog> {
        self.execute(move |connection| {
            if after.0 < 0 || search.len() > 256 {
                return Err(ArchiveError::InvalidWork);
            }
            let exists = connection.query_row(
                "SELECT EXISTS(SELECT 1 FROM accounts WHERE workspace_id = ?1 AND id = ?2)",
                params![scope.workspace.0, scope.account.0],
                |row| row.get::<_, bool>(0),
            )?;
            if !exists {
                return Err(ArchiveError::NotFound);
            }
            let revisions = revisions(connection, scope)?;
            let rows = connection
                .prepare(
                    "SELECT chat.account_id, account.name, chat.id, chat.name, chat.selected,
                        ?5, ?6, source.peer_kind
                 FROM chats AS chat JOIN accounts AS account
                   ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
                 LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id
                   AND source.account_id = chat.account_id AND source.chat_id = chat.id
                 WHERE chat.workspace_id = ?1 AND chat.account_id = ?2 AND chat.id > ?3
                   AND (?4 = '' OR instr(lower(chat.name), lower(?4)) > 0)
                 ORDER BY chat.id LIMIT 101",
                )?
                .query_map(
                    params![
                        scope.workspace.0,
                        scope.account.0,
                        after.0,
                        search,
                        revisions.desired,
                        revisions.applied
                    ],
                    read_chat,
                )?
                .collect::<rusqlite::Result<Vec<_>>>()?;
            let mut chats = rows;
            let next = (chats.len() > 100).then(|| chats[99].chat);
            chats.truncate(100);
            Ok(Catalog {
                revisions,
                chats,
                next,
            })
        })
        .await
    }

    pub async fn save_selection<Permit>(
        &self,
        workspace: WorkspaceId,
        chat: ChatScope,
        expected: i64,
        selected: bool,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<Revisions> {
        self.save_selections(
            AccountScope {
                workspace,
                account: chat.account,
            },
            expected,
            vec![SelectionEdit {
                chat: chat.chat,
                selected,
            }],
            allow,
        )
        .await
    }

    pub async fn save_selections<Permit>(
        &self,
        scope: AccountScope,
        expected: i64,
        edits: Vec<SelectionEdit>,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<Revisions> {
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = allow()?;
            let (revisions, changed) = update_selections(&tx, scope, expected, edits)?;
            tx.commit()?;
            if changed {
                let _ = wake.send(());
            }
            Ok(revisions)
        })
        .await
    }

    pub async fn acknowledge_policies(&self) -> Result<()> {
        let wake = self.notifications.clone();
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let migrated = super::capture::migration::apply_pending(&tx)?;
            let scopes = tx.prepare(
                "SELECT workspace_id, account_id, desired_revision FROM capture_policy
                 WHERE applied_revision < desired_revision ORDER BY workspace_id, account_id LIMIT 32",
            )?.query_map([], |row| Ok((WorkspaceId(row.get(0)?), AccountId(row.get(1)?), row.get::<_, i64>(2)?)))?
                .collect::<rusqlite::Result<Vec<_>>>()?;
            for &(workspace, account, revision) in &scopes {
                tx.execute(
                    "UPDATE capture_policy SET applied_revision = ?3 WHERE workspace_id = ?1 AND account_id = ?2 AND desired_revision = ?3",
                    params![workspace.0, account.0, revision],
                )?;
                events::append(&tx, workspace, Some(account), events::Resource::Account)?;
            }
            tx.commit()?;
            if migrated || !scopes.is_empty() { let _ = wake.send(()); }
            Ok(())
        }).await
    }
}

pub(super) fn update_selection(
    tx: &Connection,
    scope: AccountScope,
    chat: ChatId,
    expected: i64,
    selected: bool,
) -> Result<(Revisions, bool)> {
    update_selections(tx, scope, expected, vec![SelectionEdit { chat, selected }])
}

fn update_selections(
    tx: &Connection,
    scope: AccountScope,
    expected: i64,
    edits: Vec<SelectionEdit>,
) -> Result<(Revisions, bool)> {
    if edits.is_empty() || edits.len() > 256 || expected < 0 {
        return Err(ArchiveError::InvalidWork);
    }
    let current = revisions(tx, scope)?;
    if expected != current.desired {
        return Err(ArchiveError::StaleWork);
    }
    let mut unique = std::collections::BTreeSet::new();
    let mut changed = Vec::new();
    for edit in edits {
        if edit.chat.0 <= 0 || !unique.insert(edit.chat.0) {
            return Err(ArchiveError::InvalidWork);
        }
        let prior = tx.query_row(
            "SELECT selected FROM chats WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3",
            params![scope.workspace.0, scope.account.0, edit.chat.0], |row| row.get::<_, bool>(0),
        ).optional()?.ok_or(ArchiveError::NotFound)?;
        if prior != edit.selected {
            changed.push(edit);
        }
    }
    if changed.is_empty() {
        return Ok((current, false));
    }
    let desired = current
        .desired
        .checked_add(1)
        .ok_or(ArchiveError::InvalidWork)?;

    tx.execute(
        "INSERT INTO capture_policy (workspace_id, account_id, desired_revision) VALUES (?1, ?2, ?3)
         ON CONFLICT (workspace_id, account_id) DO UPDATE SET desired_revision = excluded.desired_revision",
        params![scope.workspace.0, scope.account.0, desired],
    )?;
    let controls = work::gate(tx, scope)?.unwrap_or(Controls {
        generation: 0,
        policy_revision: 0,
        source_enabled: false,
        paused: false,
    });
    work::update_controls(
        tx,
        scope,
        Controls {
            policy_revision: desired,
            ..controls
        },
    )?;
    for edit in changed {
        apply_selection(tx, scope, edit, desired)?;
    }
    events::append(
        tx,
        scope.workspace,
        Some(scope.account),
        events::Resource::Account,
    )?;
    Ok((
        Revisions {
            desired,
            applied: current.applied,
        },
        true,
    ))
}

fn apply_selection(
    tx: &Connection,
    scope: AccountScope,
    edit: SelectionEdit,
    desired: i64,
) -> Result<()> {
    let SelectionEdit { chat, selected } = edit;
    tx.execute(
        "UPDATE chats SET selected = ?4 WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3",
        params![scope.workspace.0, scope.account.0, chat.0, selected],
    )?;
    if selected {
        let added = tx.execute(
            "INSERT INTO live_capture_interest VALUES (?1, ?2, ?3, ?4)
             ON CONFLICT (workspace_id, account_id, chat_id) DO UPDATE SET revision = excluded.revision",
            params![scope.workspace.0, scope.account.0, chat.0, desired],
        )?;
        debug_assert_eq!(added, 1);
        let (job, created) = work::enqueue(
            tx,
            &JobSpec {
                scope,
                kind: WorkKind::Backfill,
                target: format!("chat:{}", chat.0),
                parameters_version: 1,
            },
        )?;
        bind(tx, job, scope, chat)?;
        if !created {
            let (gap, _) = work::enqueue(
                tx,
                &JobSpec {
                    scope,
                    kind: WorkKind::Reconciliation,
                    target: format!("chat:{}:revision:{desired}", chat.0),
                    parameters_version: 1,
                },
            )?;
            bind(tx, gap, scope, chat)?;
        }
    } else {
        tx.execute(
            "DELETE FROM live_capture_interest WHERE workspace_id = ?1 AND account_id = ?2 AND chat_id = ?3",
            params![scope.workspace.0, scope.account.0, chat.0],
        )?;
    }
    Ok(())
}

pub(super) fn revisions(connection: &Connection, scope: AccountScope) -> Result<Revisions> {
    Ok(connection.query_row(
        "SELECT desired_revision, applied_revision FROM capture_policy WHERE workspace_id = ?1 AND account_id = ?2",
        params![scope.workspace.0, scope.account.0], |row| Ok(Revisions { desired: row.get(0)?, applied: row.get(1)? }),
    ).optional()?.unwrap_or_default())
}

pub(super) fn upsert_chat(
    connection: &Connection,
    scope: AccountScope,
    source: DiscoveredChat,
) -> Result<bool> {
    if source.key.id <= 0 || source.name.is_empty() || source.name.len() > 1_024 {
        return Err(ArchiveError::InvalidWork);
    }
    let existing = connection.query_row(
        "SELECT chat_id FROM chat_source WHERE workspace_id = ?1 AND account_id = ?2 AND peer_kind = ?3 AND peer_id = ?4",
        params![scope.workspace.0, scope.account.0, source.key.kind as i64, source.key.id], |row| row.get::<_, i64>(0),
    ).optional()?;
    if let Some(chat) = existing {
        return Ok(connection.execute(
            "UPDATE chats SET name = ?4 WHERE workspace_id = ?1 AND account_id = ?2 AND id = ?3 AND name <> ?4",
            params![scope.workspace.0, scope.account.0, chat, source.name],
        )? != 0);
    }
    let chat = connection.query_row(
        "INSERT INTO chats (workspace_id, account_id, id, name)
         SELECT ?1, ?2, COALESCE(MAX(id), 0) + 1, ?3 FROM chats WHERE workspace_id = ?1 AND account_id = ?2
         RETURNING id",
        params![scope.workspace.0, scope.account.0, source.name], |row| row.get::<_, i64>(0),
    )?;
    connection.execute(
        "INSERT INTO chat_source VALUES (?1, ?2, ?3, ?4, ?5)",
        params![
            scope.workspace.0,
            scope.account.0,
            chat,
            source.key.kind as i64,
            source.key.id
        ],
    )?;
    Ok(true)
}

pub(super) fn read_chat(row: &rusqlite::Row<'_>) -> rusqlite::Result<Chat> {
    Ok(Chat {
        account: AccountId(row.get(0)?),
        account_name: row.get(1)?,
        chat: ChatId(row.get(2)?),
        name: row.get(3)?,
        selected: row.get(4)?,
        desired_revision: row.get(5)?,
        applied_revision: row.get(6)?,
        peer_kind: row
            .get::<_, Option<i64>>(7)?
            .map(PeerKind::from_db)
            .transpose()?,
    })
}

pub(super) fn bind(
    connection: &Connection,
    job: crate::work::JobId,
    scope: AccountScope,
    chat: ChatId,
) -> Result<()> {
    connection.execute(
        "INSERT OR IGNORE INTO work_chat VALUES (?1, ?2, ?3, ?4)",
        params![job.0, scope.workspace.0, scope.account.0, chat.0],
    )?;
    Ok(())
}

#[cfg(all(test, windows))]
#[path = "policy_tests.rs"]
mod tests;
