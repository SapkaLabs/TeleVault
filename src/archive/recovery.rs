use std::path::Path;

use rusqlite::{Connection, OpenFlags};

use super::{APPLICATION_ID, ArchiveError, DATABASE, Result, SCHEMA_VERSION, media, read_pragma};
use crate::{
    media::{BlobDigest, Phase},
    windows::media::MediaStore,
};

pub(crate) fn verify(directory: &Path, identity: &str, store: &MediaStore) -> Result<()> {
    let connection = open_snapshot(&directory.join(DATABASE))?;
    let version: i64 = read_pragma(&connection, "user_version")?;
    if read_pragma::<i64>(&connection, "application_id")? != APPLICATION_ID
        || !(1..=SCHEMA_VERSION).contains(&version)
    {
        return Err(ArchiveError::UnsupportedArchive);
    }
    let stored: String =
        connection.query_row("SELECT id FROM store_identity", [], |row| row.get(0))?;
    if stored != identity {
        return Err(ArchiveError::UnsupportedArchive);
    }
    let integrity: String =
        connection.query_row("PRAGMA integrity_check(1)", [], |row| row.get(0))?;
    if integrity != "ok" || connection.prepare("PRAGMA foreign_key_check")?.exists([])? {
        return Err(ArchiveError::UnsupportedArchive);
    }
    if version >= 6 {
        verify_originals(&connection, store)?;
    }
    Ok(())
}

fn open_snapshot(path: &Path) -> Result<Connection> {
    use std::fmt::Write;

    let mut wal = path.as_os_str().to_os_string();
    wal.push("-wal");
    let mut shared = path.as_os_str().to_os_string();
    shared.push("-shm");
    crate::windows::security::regular_file(Path::new(&shared))?;
    if crate::windows::security::regular_file(Path::new(&wal))? {
        return Ok(Connection::open_with_flags(
            path,
            OpenFlags::SQLITE_OPEN_READ_ONLY,
        )?);
    }

    let path = path.to_str().ok_or(ArchiveError::UnsupportedArchive)?;
    let mut uri = String::from("file:///");
    for byte in path.bytes() {
        match byte {
            b'\\' => uri.push('/'),
            byte if byte.is_ascii_alphanumeric() || b"/:.-_~".contains(&byte) => {
                uri.push(char::from(byte));
            }
            byte => write!(uri, "%{byte:02X}").expect("writing to a String"),
        }
    }
    uri.push_str("?immutable=1");
    // This verifier runs only while the copied archive is stopped and its writer lock is held.
    Ok(Connection::open_with_flags(
        uri,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_URI,
    )?)
}

pub(crate) fn reset_authorization(directory: &Path, identity: &str) -> Result<()> {
    use crate::accounts::model::{Phase as AccountPhase, Problem, Record};
    use rusqlite::{TransactionBehavior, params};

    let mut connection = super::open_database(directory.to_path_buf(), false, identity)?;
    let tx = connection.transaction_with_behavior(TransactionBehavior::Immediate)?;
    let accounts = tx
        .prepare("SELECT workspace_id, account_id, authorization FROM telegram_accounts")?
        .query_map([], |row| {
            Ok((
                super::AccountScope {
                    workspace: super::WorkspaceId(row.get(0)?),
                    account: super::AccountId(row.get(1)?),
                },
                row.get::<_, String>(2)?,
            ))
        })?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    for (scope, encoded) in accounts {
        let mut record: Record =
            serde_json::from_str(&encoded).map_err(|_| ArchiveError::AuthorizationState)?;
        let gate = super::work::gate(&tx, scope)?;
        let phase = if matches!(record.phase, AccountPhase::Disconnected) {
            AccountPhase::Disconnected
        } else {
            AccountPhase::Interrupted {
                problem: Problem::FreshLoginRequired,
            }
        };
        if record.attempt.is_some()
            || record.registration.is_some()
            || record.unconfirmed_login
            || record.phase != phase
            || gate.is_some_and(|control| {
                control.source_enabled || control.generation != record.generation
            })
        {
            record.generation = record
                .generation
                .max(gate.map_or(0, |control| control.generation))
                .checked_add(1)
                .ok_or(ArchiveError::AuthorizationState)?;
        }
        record.attempt = None;
        record.registration = None;
        record.unconfirmed_login = false;
        record.phase = phase;
        let encoded =
            serde_json::to_string(&record).map_err(|_| ArchiveError::AuthorizationState)?;
        tx.execute(
            "UPDATE telegram_accounts SET authorization = ?3 WHERE workspace_id = ?1 AND account_id = ?2",
            params![scope.workspace.0, scope.account.0, encoded],
        )?;
        super::work::apply_authorization(&tx, scope, record.generation, false, record.was_paused)?;
    }

    let active = tx.prepare("SELECT workspace_id, account_id, generation, paused FROM work_account WHERE source_enabled")?
        .query_map([], |row| Ok((
            super::AccountScope { workspace: super::WorkspaceId(row.get(0)?), account: super::AccountId(row.get(1)?) },
            row.get::<_, i64>(2)?,
            row.get::<_, bool>(3)?,
        )))?.collect::<rusqlite::Result<Vec<_>>>()?;
    for (scope, generation, paused) in active {
        let generation = generation
            .checked_add(1)
            .ok_or(ArchiveError::AuthorizationState)?;
        super::work::apply_authorization(&tx, scope, generation, false, paused)?;
    }
    tx.execute_batch(
        "DELETE FROM telegram_registration;
         UPDATE browser_streams SET epoch = lower(hex(randomblob(16))), floor = high_water;",
    )?;
    tx.commit()?;
    Ok(())
}

fn verify_originals(connection: &Connection, store: &MediaStore) -> Result<()> {
    let initialized = connection
        .prepare("SELECT 1 FROM media_store_state WHERE id = 1")?
        .exists([])?;
    if initialized {
        store
            .verify_recovery_store()
            .map_err(|_| ArchiveError::UnsupportedArchive)?;
    }

    let mut objects = connection.prepare(
        "SELECT media_id, object_key, phase, received, manifest, damaged
         FROM retained_original ORDER BY media_id",
    )?;
    let mut chunks = connection.prepare(
        "SELECT offset, len, digest FROM retained_chunk WHERE media_id = ?1 ORDER BY offset",
    )?;
    let mut objects = objects.query([])?;
    while let Some(row) = objects.next()? {
        let id: i64 = row.get(0)?;
        let key = media::read_key(row.get(1)?)?;
        let phase = Phase::from_db(row.get(2)?)?;
        let received = media::unsigned(row, 3)?;
        let expected = media::read_digest(row.get(4)?)?;
        if row.get::<_, bool>(5)? {
            return Err(ArchiveError::UnsupportedArchive);
        }
        let mut file = store
            .recovery_object(&key, phase, received)
            .map_err(|_| ArchiveError::UnsupportedArchive)?;
        let mut manifest = BlobDigest([0; 32]);
        let mut end = 0_u64;
        for chunk in chunks.query_map([id], media::read_chunk)? {
            let chunk = chunk?;
            if chunk.offset != end {
                return Err(ArchiveError::UnsupportedArchive);
            }
            let opened = file.as_mut().ok_or(ArchiveError::UnsupportedArchive)?;
            opened
                .chunk(chunk)
                .map_err(|_| ArchiveError::UnsupportedArchive)?;
            end = end
                .checked_add(chunk.len as u64)
                .ok_or(ArchiveError::UnsupportedArchive)?;
            manifest = manifest.including(chunk);
        }
        if end != received || manifest != expected {
            return Err(ArchiveError::UnsupportedArchive);
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn verification_reads_wal_without_changing_database_or_journal_bytes() {
        let temporary = tempfile::tempdir().unwrap();
        let path = temporary.path().join("snapshot #% ü.db");
        let writer = Connection::open(&path).unwrap();
        writer
            .execute_batch("PRAGMA journal_mode=WAL; CREATE TABLE fixture(value TEXT);")
            .unwrap();
        writer
            .set_db_config(
                rusqlite::config::DbConfig::SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE,
                true,
            )
            .unwrap();
        writer
            .execute("INSERT INTO fixture VALUES ('committed in WAL')", [])
            .unwrap();
        drop(writer);
        let journal = temporary.path().join("snapshot #% ü.db-wal");
        let metadata = temporary.path().join("snapshot #% ü.db-shm");
        assert!(journal.is_file());
        if metadata.is_file() {
            std::fs::remove_file(&metadata).unwrap()
        }
        let main_before = std::fs::read(&path).unwrap();
        let wal_before = std::fs::read(&journal).unwrap();
        let reader = open_snapshot(&path).unwrap();
        let value: String = reader
            .query_row("SELECT value FROM fixture", [], |row| row.get(0))
            .unwrap();
        assert_eq!(value, "committed in WAL");
        drop(reader);
        assert_eq!(std::fs::read(&path).unwrap(), main_before);
        assert_eq!(std::fs::read(&journal).unwrap(), wal_before);
    }

    #[test]
    fn a_checkpointed_snapshot_is_verified_without_creating_a_new_wal() {
        let temporary = tempfile::tempdir().unwrap();
        let path = temporary.path().join("checkpointed #% ü.db");
        let writer = Connection::open(&path).unwrap();
        writer.execute_batch("PRAGMA journal_mode=WAL; CREATE TABLE fixture(value INTEGER); INSERT INTO fixture VALUES (61);").unwrap();
        drop(writer);
        let journal = temporary.path().join("checkpointed #% ü.db-wal");
        assert!(!journal.exists());
        let reader = open_snapshot(&path).unwrap();
        let value: i64 = reader
            .query_row("SELECT value FROM fixture", [], |row| row.get(0))
            .unwrap();
        assert_eq!(value, 61);
        assert!(!journal.exists());
    }
}
