use super::*;

use crate::reader::{PreferenceChange, Preferences, Theme};

impl Archive {
    pub async fn reader_preferences(&self, workspace: WorkspaceId) -> Result<Preferences> {
        self.execute(move |connection| read(connection, workspace))
            .await
    }

    pub async fn save_reader_preference<Permit>(
        &self,
        workspace: WorkspaceId,
        change: PreferenceChange,
        allow: impl FnOnce() -> Result<Permit> + Send + 'static,
    ) -> Result<Preferences> {
        self.execute(move |connection| {
            let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = allow()?;
            tx.execute("INSERT OR IGNORE INTO reader_preferences (workspace_id) VALUES (?1)", [workspace.0])?;
            match change {
                PreferenceChange::Location { account, chat } => {
                    let scope = AccountScope { workspace, account };
                    ensure_account(&tx, scope)?;
                    if let Some(chat) = chat { ensure_chat(&tx, scope, chat)?; }
                    tx.execute("UPDATE reader_preferences SET last_account=?2, last_chat=?3 WHERE workspace_id=?1",
                        params![workspace.0, account.0, chat.map(|id| id.0)])?;
                }
                PreferenceChange::Theme { theme, expected_revision } => {
                    if expected_revision < 0 {
                        return Err(ArchiveError::InvalidWork);
                    }
                    let changed = tx.execute(
                        "UPDATE reader_preferences SET theme=?2, theme_revision=theme_revision+1
                         WHERE workspace_id=?1 AND theme_revision=?3",
                        params![workspace.0, theme as i64, expected_revision],
                    )?;
                    if changed != 1 { return Err(ArchiveError::StaleWork); }
                }
            }
            let preference = read(&tx, workspace)?;
            tx.commit()?;
            Ok(preference)
        }).await
    }
}

fn read(connection: &Connection, workspace: WorkspaceId) -> Result<Preferences> {
    Ok(connection.query_row(
        "SELECT account.id, chat.id, preference.theme, preference.theme_revision,
                (preference.last_account IS NOT NULL AND account.id IS NULL)
                 OR (preference.last_chat IS NOT NULL AND chat.id IS NULL)
         FROM reader_preferences preference
         LEFT JOIN accounts account ON account.workspace_id = preference.workspace_id AND account.id = preference.last_account
         LEFT JOIN chats chat ON chat.workspace_id = preference.workspace_id AND chat.account_id = account.id
           AND chat.id = preference.last_chat
         WHERE preference.workspace_id = ?1",
        [workspace.0],
        |row| {
            let theme = match row.get::<_, i64>(2)? {
                1 => Theme::System,
                2 => Theme::Light,
                3 => Theme::Dark,
                other => return Err(rusqlite::Error::IntegralValueOutOfRange(2, other)),
            };
            Ok(Preferences {
                account: row.get::<_, Option<i64>>(0)?.map(AccountId),
                chat: row.get::<_, Option<i64>>(1)?.map(ChatId),
                theme, theme_revision: row.get(3)?, missing_target: row.get(4)?,
            })
        },
    ).optional()?.unwrap_or(Preferences {
        account: None, chat: None, missing_target: false, theme: Theme::System, theme_revision: 0,
    }))
}
