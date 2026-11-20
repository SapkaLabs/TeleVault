use rusqlite::{OptionalExtension, TransactionBehavior, params};

use super::{AccountId, AccountScope, Archive, ArchiveError, Result, WorkspaceId, events, work};
use crate::{
    access::Grant,
    accounts::model::{Phase, Record},
};

pub struct StoredAuthorization {
    pub id: AccountId,
    pub name: String,
    pub record: Record,
}

impl Archive {
    pub async fn authorizations(&self) -> Result<(Option<String>, Vec<StoredAuthorization>)> {
        let workspace = WorkspaceId::LOCAL;
        self.execute(move |connection| {
            let registration = connection.query_row(
                "SELECT credential_revision FROM telegram_registration WHERE workspace_id = ?1",
                [workspace.0], |row| row.get(0),
            ).optional()?;
            let mut statement = connection.prepare(
                "SELECT accounts.id, name, authorization FROM accounts
                 JOIN telegram_accounts AS credentials ON credentials.workspace_id = accounts.workspace_id
                    AND credentials.account_id = accounts.id
                 WHERE accounts.workspace_id = ?1 ORDER BY accounts.id",
            )?;
            let entries = statement.query_map([workspace.0], |row| {
                Ok((AccountId(row.get(0)?), row.get(1)?, row.get::<_, String>(2)?))
            })?.map(|row| {
                let (id, name, encoded) = row?;
                let record = serde_json::from_str(&encoded).map_err(|_| ArchiveError::AuthorizationState)?;
                Ok(StoredAuthorization { id, name, record })
            }).collect::<Result<Vec<_>>>()?;
            Ok((registration, entries))
        }).await
    }

    pub async fn save_registration(&self, grant: Grant, revision: String) -> Result<()> {
        let workspace = grant.workspace();
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = grant.permit().map_err(|_| ArchiveError::AccessExpired)?;
            transaction.execute(
                "INSERT INTO telegram_registration VALUES (?1, ?2)
                 ON CONFLICT (workspace_id) DO UPDATE SET credential_revision = excluded.credential_revision",
                params![workspace.0, revision],
            )?;
            events::append(&transaction, workspace, None, events::Resource::Account)?;
            transaction.commit()?;
            let _ = notifications.send(());
            Ok(())
        }).await
    }

    pub async fn create_telegram_account(&self, grant: Grant, name: String) -> Result<AccountId> {
        let workspace = grant.workspace();
        let encoded = encode(&Record::default())?;
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let transaction =
                connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = grant.permit().map_err(|_| ArchiveError::AccessExpired)?;
            let id = transaction.query_row(
                "INSERT INTO accounts (workspace_id, id, name)
                 SELECT ?1, COALESCE(MAX(id), 0) + 1, ?2 FROM accounts WHERE workspace_id = ?1
                 RETURNING id",
                params![workspace.0, name],
                |row| row.get(0),
            )?;
            transaction.execute(
                "INSERT INTO telegram_accounts VALUES (?1, ?2, ?3)",
                params![workspace.0, id, encoded],
            )?;
            events::append(
                &transaction,
                workspace,
                Some(AccountId(id)),
                events::Resource::Account,
            )?;
            transaction.commit()?;
            let _ = notifications.send(());
            Ok(AccountId(id))
        })
        .await
    }

    pub async fn save_authorization(
        &self,
        id: AccountId,
        record: &Record,
        grant: Option<Grant>,
    ) -> Result<()> {
        let workspace = grant
            .as_ref()
            .map(Grant::workspace)
            .unwrap_or(WorkspaceId::LOCAL);
        let encoded = encode(record)?;
        let generation = record.generation;
        let source_enabled = matches!(record.phase, Phase::Connected { .. });
        let paused = record.was_paused;
        let notifications = self.notifications.clone();
        self.execute(move |connection| {
            let transaction = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
            let _permit = grant.as_ref().map(Grant::permit).transpose().map_err(|_| ArchiveError::AccessExpired)?;
            let changed = transaction.execute(
                "UPDATE telegram_accounts SET authorization = ?3 WHERE workspace_id = ?1 AND account_id = ?2",
                params![workspace.0, id.0, encoded],
            )?;
            if changed != 1 {
                return Err(ArchiveError::NotFound);
            }
            work::apply_authorization(&transaction, AccountScope { workspace, account: id }, generation, source_enabled, paused)?;
            events::append(&transaction, workspace, Some(id), events::Resource::Account)?;
            transaction.commit()?;
            let _ = notifications.send(());
            Ok(())
        }).await
    }
}

fn encode(record: &Record) -> Result<String> {
    serde_json::to_string(record).map_err(|_| ArchiveError::AuthorizationState)
}

#[cfg(test)]
mod migration {
    use std::path::Path;

    use crate::archive::{APPLICATION_ID, DATABASE, SCHEMA_VERSION, open_database};
    use rusqlite::{Connection, params};

    fn seed_version_one(directory: &Path, marker: &str) {
        let v1 = Connection::open(directory.join(DATABASE)).expect("version one database");
        v1.execute_batch(include_str!("schema.sql"))
            .expect("version one DDL");
        v1.execute("INSERT INTO store_identity VALUES (?1)", [marker])
            .expect("archive identity");
        v1.pragma_update(None, "application_id", APPLICATION_ID)
            .expect("app ID");
        v1.pragma_update(None, "user_version", 1)
            .expect("version one marker");
        v1.execute_batch(
            "INSERT INTO accounts VALUES (1, 9, 'Fixture Archive');
             INSERT INTO chats VALUES (1, 9, 1, 'Fixture Chat', 1);
             INSERT INTO intake_batches VALUES (1, 9, 1);
             INSERT INTO intake_items VALUES (1, 9, 1, 0, 1, 4, 'captured');
             INSERT INTO message_observations VALUES (1, 1, 9, 1, 0, 1, 4, 'Durable W1 fixture');",
        )
        .expect("version one fixture");
    }

    fn verify_migrated_archive(archive: &Connection) {
        let version: i64 = archive
            .pragma_query_value(None, "user_version", |row| row.get(0))
            .expect("schema version");
        let text: String = archive
            .query_row(
                "SELECT body FROM message_observations WHERE workspace_id = ?1 AND account_id = ?2",
                params![1, 9],
                |row| row.get(0),
            )
            .expect("old observation");
        let registration: i64 = archive
            .query_row("SELECT COUNT(*) FROM telegram_registration", [], |row| {
                row.get(0)
            })
            .expect("registration table");
        assert_eq!(version, SCHEMA_VERSION);
        assert_eq!(text, "Durable W1 fixture");
        assert_eq!(registration, 0);
    }

    #[test]
    fn migration_preserves_version_one_archive_rows() {
        let dir = tempfile::tempdir().expect("disposable version one archive");
        let marker = "a1".repeat(16);
        seed_version_one(dir.path(), &marker);
        let archive = open_database(dir.path().to_path_buf(), false, &marker)
            .expect("offline schema migration");
        verify_migrated_archive(&archive);
    }

    #[test]
    #[ignore = "prepares legacy profile state for the packaged Windows Sandbox walkthrough"]
    fn seed_disposable_version_one_profile() {
        use crate::windows::security::{WindowsOwner, local_app_data};

        assert_eq!(
            std::env::var("USERNAME").as_deref(),
            Ok("WDAGUtilityAccount")
        );
        let profile = local_app_data().unwrap().join("TeleVault");
        assert!(!profile.exists());
        let root = profile.join("archive");
        let owner = WindowsOwner::current().unwrap();
        owner.private_directory(&profile, true).unwrap();
        owner.private_directory(&root, true).unwrap();
        let marker = "a1".repeat(16);
        std::fs::write(profile.join("archive.locator"), &marker).unwrap();
        std::fs::write(root.join("store.id"), &marker).unwrap();
        seed_version_one(&root, &marker);
    }

    #[test]
    #[ignore = "inspects the packaged Windows Sandbox migration without applying it"]
    fn verify_disposable_version_one_upgrade() {
        use crate::windows::security::local_app_data;
        use rusqlite::OpenFlags;

        assert_eq!(
            std::env::var("USERNAME").as_deref(),
            Ok("WDAGUtilityAccount")
        );
        let path = local_app_data().unwrap().join("TeleVault").join("archive");
        let archive =
            Connection::open_with_flags(path.join(DATABASE), OpenFlags::SQLITE_OPEN_READ_ONLY)
                .unwrap();
        verify_migrated_archive(&archive);
    }
}
