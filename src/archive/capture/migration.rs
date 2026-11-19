use super::*;

use crate::{
    capture::{Migration, MigrationAccess},
    policy::{DiscoveredChat, PeerKind},
};

pub(in crate::archive) fn record(
    connection: &Connection,
    scope: AccountScope,
    batch: i64,
    controls: Controls,
    migrations: &[Migration],
) -> Result<bool> {
    let mut recorded = false;
    for migration in migrations {
        if migration.predecessor.kind != PeerKind::Group
            || migration.successor.kind != PeerKind::Channel
        {
            return Err(ArchiveError::InvalidBatch);
        }
        let Some(predecessor) = selected_chat(connection, scope, migration.predecessor)? else {
            continue;
        };

        let (successor, status, verified_at) = match &migration.access {
            MigrationAccess::Verified { name } => {
                policy::upsert_chat(
                    connection,
                    scope,
                    DiscoveredChat {
                        key: migration.successor,
                        name: name.clone(),
                    },
                )?;
                let successor = connection.query_row(
                    "SELECT chat_id FROM chat_source WHERE workspace_id = ?1 AND account_id = ?2
                     AND peer_kind = 3 AND peer_id = ?3",
                    params![scope.workspace.0, scope.account.0, migration.successor.id],
                    |row| row.get::<_, i64>(0),
                )?;
                (Some(successor), 1, Some(batch))
            }
            MigrationAccess::Unverified => (None, 2, None),
        };
        let changed = connection.execute(
            "INSERT INTO capture_migration (workspace_id, account_id, predecessor, successor_peer,
                successor, status, first_batch, verified_batch, verified_generation)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)
             ON CONFLICT (workspace_id, account_id, predecessor, successor_peer) DO UPDATE
             SET successor = excluded.successor, status = excluded.status, verified_batch = excluded.verified_batch,
                 verified_generation = excluded.verified_generation
             WHERE excluded.status = 1 AND capture_migration.status IN (2, 6)",
            params![scope.workspace.0, scope.account.0, predecessor.0, migration.successor.id, successor,
                status, batch, verified_at, controls.generation],
        )?;
        if changed != 0 {
            recorded = true;
            events::append(
                connection,
                scope.workspace,
                Some(scope.account),
                events::Resource::Archive,
            )?;
        }
    }
    Ok(recorded)
}

pub(in crate::archive) fn apply_pending(connection: &Connection) -> Result<bool> {
    let migrations = connection.prepare(
        "SELECT migration.workspace_id, migration.account_id, migration.predecessor, migration.successor_peer,
                migration.successor, migration.verified_generation
         FROM capture_migration AS migration
         JOIN work_account AS owner ON owner.workspace_id = migration.workspace_id AND owner.account_id = migration.account_id
         WHERE migration.status = 1 AND owner.source_enabled AND NOT owner.paused
         ORDER BY migration.first_batch LIMIT 32",
    )?.query_map([], |row| Ok((
        AccountScope { workspace: WorkspaceId(row.get(0)?), account: AccountId(row.get(1)?) },
        ChatId(row.get(2)?),
        row.get::<_, i64>(3)?,
        ChatId(row.get(4)?),
        row.get::<_, i64>(5)?,
    )))?.collect::<rusqlite::Result<Vec<_>>>()?;

    for &(scope, predecessor, successor_peer, successor, verified_generation) in &migrations {
        let owner = work::gate(connection, scope)?.ok_or(ArchiveError::StaleWork)?;
        let (predecessor_selected, successor_selected, explicitly_seen) = connection.query_row(
            "SELECT predecessor.selected, successor.selected, EXISTS(
                 SELECT 1 FROM work_chat AS bound JOIN archive_jobs AS job ON job.id = bound.job_id
                 WHERE bound.workspace_id = successor.workspace_id AND bound.account_id = successor.account_id
                   AND bound.chat_id = successor.id AND job.kind = 4
             )
             FROM chats AS predecessor JOIN chats AS successor
               ON successor.workspace_id = predecessor.workspace_id AND successor.account_id = predecessor.account_id
             WHERE predecessor.workspace_id = ?1 AND predecessor.account_id = ?2
               AND predecessor.id = ?3 AND successor.id = ?4",
            params![scope.workspace.0, scope.account.0, predecessor.0, successor.0],
            |row| Ok((row.get::<_, bool>(0)?, row.get::<_, bool>(1)?, row.get::<_, bool>(2)?)),
        )?;
        let (status, revision) = if owner.generation != verified_generation || !predecessor_selected
        {
            (6, None)
        } else if successor_selected {
            (3, None)
        } else if explicitly_seen {
            (5, None)
        } else {
            let expected = policy::revisions(connection, scope)?.desired;
            let (revisions, _) =
                policy::update_selection(connection, scope, successor, expected, true)?;
            (4, Some(revisions.desired))
        };
        connection.execute(
            "UPDATE capture_migration SET status = ?5, inherited_revision = ?6
             WHERE workspace_id = ?1 AND account_id = ?2 AND predecessor = ?3 AND successor_peer = ?4",
            params![scope.workspace.0, scope.account.0, predecessor.0, successor_peer, status, revision],
        )?;
        events::append(
            connection,
            scope.workspace,
            Some(scope.account),
            events::Resource::Archive,
        )?;
    }
    Ok(!migrations.is_empty())
}

impl Archive {
    pub async fn selected_migration_predecessors(
        &self,
        authority: LiveAuthority,
        candidates: Vec<PeerKey>,
    ) -> Result<Vec<PeerKey>> {
        if authority.process_epoch != self.process_epoch || candidates.len() > MAX_INPUTS {
            return Err(ArchiveError::StaleWork);
        }
        self.execute(move |connection| {
            confirm(connection, &authority)?;
            let mut selected = Vec::new();
            for candidate in candidates {
                if selected_chat(connection, authority.scope, candidate)?.is_some() {
                    selected.push(candidate);
                }
            }
            Ok(selected)
        })
        .await
    }
}

#[derive(serde::Serialize)]
#[serde(rename_all = "snake_case")]
enum MigrationState {
    Verified,
    Inherited,
    KeptUnselected,
    Unverified,
    NeedsSelection,
}

#[derive(serde::Serialize)]
pub struct MigrationView {
    predecessor: ChatId,
    predecessor_name: String,
    successor: Option<ChatId>,
    successor_name: Option<String>,
    state: MigrationState,
}

impl MigrationView {
    pub(in crate::archive) fn related(&self, selected: ChatId) -> Option<(ChatId, ChatId)> {
        let successor = self.successor?;
        Some((
            if selected == self.predecessor {
                successor
            } else {
                self.predecessor
            },
            self.predecessor,
        ))
    }
}

pub(in crate::archive) fn view(
    connection: &Connection,
    workspace: WorkspaceId,
    scope: crate::archive::ChatScope,
) -> Result<Option<MigrationView>> {
    let mut matches = connection.prepare(
        "SELECT migration.predecessor, predecessor.name, migration.successor, successor.name, migration.status
         FROM capture_migration AS migration
         JOIN chats AS predecessor ON predecessor.workspace_id = migration.workspace_id
           AND predecessor.account_id = migration.account_id AND predecessor.id = migration.predecessor
         LEFT JOIN chats AS successor ON successor.workspace_id = migration.workspace_id
           AND successor.account_id = migration.account_id AND successor.id = migration.successor
         WHERE migration.workspace_id = ?1 AND migration.account_id = ?2
           AND (migration.predecessor = ?3 OR migration.successor = ?3)
         ORDER BY migration.verified_batch IS NULL, migration.first_batch LIMIT 2",
    )?.query_map(params![workspace.0, scope.account.0, scope.chat.0], |row| {
        let state = match row.get::<_, i64>(4)? {
            2 => MigrationState::Unverified,
            4 => MigrationState::Inherited,
            5 => MigrationState::KeptUnselected,
            6 => MigrationState::NeedsSelection,
            _ => MigrationState::Verified,
        };
        Ok(MigrationView {
            predecessor: ChatId(row.get(0)?),
            predecessor_name: row.get(1)?,
            successor: row.get::<_, Option<i64>>(2)?.map(ChatId),
            successor_name: row.get(3)?,
            state,
        })
    })?.collect::<rusqlite::Result<Vec<_>>>()?.into_iter();
    let Some(mut view) = matches.next() else {
        return Ok(None);
    };
    if matches
        .next()
        .is_some_and(|other| other.successor.is_some())
    {
        view.successor = None;
        view.successor_name = None;
        view.state = MigrationState::NeedsSelection;
    }
    Ok(Some(view))
}
