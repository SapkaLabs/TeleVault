use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};

use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

use super::{
    DATABASE_FILES, locator, lock_archive, read_identity, root, verify_initial_folder,
    verify_program_boundary,
};
use crate::{
    archive,
    media::ObjectKey,
    windows::{LaunchError, media::MediaStore, security::WindowsOwner},
};

const RECEIPT: &str = "recovery-copy.json";
const VERIFIED: &str = "recovery-verified.json";
const RESTORED: &str = "recovery-restored.json";
const MAX_RECEIPT: u64 = 4096;
const ARCHIVE_DIRECTORY: &str = "TeleVault Archive";

#[derive(Clone, Copy, PartialEq, Eq)]
pub(in crate::windows) enum MoveProgress {
    Preparing,
    Copying(u64),
    Verifying,
    Switching,
}

pub(in crate::windows) struct Proposal {
    pub source: PathBuf,
    pub destination: PathBuf,
}

pub(in crate::windows) fn propose_move(
    owner: &WindowsOwner,
    profile: &Path,
    parent: &Path,
) -> Result<Proposal, LaunchError> {
    use std::{
        ffi::OsString,
        os::windows::ffi::{OsStrExt, OsStringExt},
        path::{Component, Prefix},
    };

    let source = super::selected_folder(profile)?.ok_or(LaunchError::ArchiveIdentity)?;
    let _pins = root::pin_parent(&parent.join(ARCHIVE_DIRECTORY))?;
    let resolved = fs::canonicalize(parent)?;
    let parent = match resolved.components().next() {
        Some(Component::Prefix(prefix)) if matches!(prefix.kind(), Prefix::VerbatimDisk(_)) => {
            PathBuf::from(OsString::from_wide(
                &resolved
                    .as_os_str()
                    .encode_wide()
                    .skip(4)
                    .collect::<Vec<_>>(),
            ))
        }
        _ => resolved,
    };
    let destination = parent.join(ARCHIVE_DIRECTORY);
    let _resolved_pins = root::pin_parent(&destination)?;
    verify_destination(profile, &source, &destination)?;
    if root::directory_present(&destination)? {
        owner
            .private_directory(&destination, false)
            .map_err(|_| LaunchError::MoveDestinationPrivate)?;
    }
    Ok(Proposal {
        source,
        destination,
    })
}

#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Snapshot {
    version: u32,
    identity: String,
    database: String,
    wal: Option<String>,
    #[serde(default)]
    restore: bool,
}

pub(in crate::windows) fn copy(
    owner: &WindowsOwner,
    profile: &Path,
    destination: &Path,
    cutover: bool,
) -> Result<(), LaunchError> {
    copy_observed(owner, profile, destination, cutover, &mut |_| Ok(()))
}

pub(in crate::windows) fn copy_observed(
    owner: &WindowsOwner,
    profile: &Path,
    destination: &Path,
    cutover: bool,
    report: &mut impl FnMut(MoveProgress) -> Result<(), LaunchError>,
) -> Result<(), LaunchError> {
    report(MoveProgress::Preparing)?;
    owner.private_directory(profile, false)?;
    let locator_path = profile.join("archive.locator");
    let source = locator::read(profile, &locator_path)?.ok_or(LaunchError::ArchiveIdentity)?;
    let _source = pin_archive(owner, &source.directory)?;
    let _source_lock = lock_archive(&source.directory)?;
    let identity = read_identity(&source.directory.join("store.id"))?;
    if source.identity != identity {
        return Err(LaunchError::ArchiveIdentity);
    }

    let _parent = root::pin_parent(destination)?;
    verify_destination(profile, &source.directory, destination)?;
    owner.private_directory(destination, true)?;
    let _target = root::pin_directory(destination)?;
    let _target_lock = lock_archive(destination)?;

    let snapshot = Snapshot {
        version: 1,
        identity: identity.clone(),
        database: file_digest(&source.directory.join(DATABASE_FILES[0]))?,
        wal: optional_digest(&source.directory.join(DATABASE_FILES[1]))?,
        restore: false,
    };
    prepare_destination(destination, &snapshot)?;
    transfer(owner, &source.directory, destination, &snapshot, report)?;
    if cutover {
        report(MoveProgress::Switching)?;
        locator::publish(profile, &identity, Some(destination), true)?;
    }
    Ok(())
}

fn transfer(
    owner: &WindowsOwner,
    source: &Path,
    destination: &Path,
    snapshot: &Snapshot,
    report: &mut impl FnMut(MoveProgress) -> Result<(), LaunchError>,
) -> Result<(), LaunchError> {
    let mut copied = 0_u64;
    let mut bytes = |size| {
        copied = copied.saturating_add(size);
        report(MoveProgress::Copying(copied))
    };
    bytes(0)?;
    copy_file(
        &source.join("store.id"),
        &destination.join("store.id"),
        &mut bytes,
    )?;
    copy_file(
        &source.join(DATABASE_FILES[0]),
        &destination.join(DATABASE_FILES[0]),
        &mut bytes,
    )?;
    if snapshot.wal.is_some() {
        copy_file(
            &source.join(DATABASE_FILES[1]),
            &destination.join(DATABASE_FILES[1]),
            &mut bytes,
        )?;
    } else if fs::symlink_metadata(destination.join(DATABASE_FILES[1])).is_ok() {
        return Err(LaunchError::RecoveryMismatch);
    }
    copy_media(owner, source, destination, &snapshot.identity, &mut bytes)?;
    report(MoveProgress::Verifying)?;
    let store = MediaStore::new(destination, snapshot.identity.clone(), owner.clone());
    archive::recovery::verify(destination, &snapshot.identity, &store)?;
    verify_snapshot(destination, snapshot)?;
    write_snapshot(&destination.join(VERIFIED), snapshot)?;
    Ok(())
}

pub(in crate::windows) fn restore(
    owner: &WindowsOwner,
    profile: &Path,
    backup: &Path,
    destination: &Path,
) -> Result<(), LaunchError> {
    owner.private_directory(profile, true)?;
    let configured = locator::read(profile, &profile.join("archive.locator"))?;
    let _backup_parent = root::pin_parent(backup)?;
    let _backup = root::pin_directory(backup)?;
    let _backup_lock = lock_existing(backup)?;
    let snapshot = read_snapshot(&backup.join(VERIFIED))?;
    if snapshot.version != 1 || snapshot.restore {
        return Err(LaunchError::RecoveryMismatch);
    }
    if let Some(current) = &configured
        && (current.identity != snapshot.identity || same_path(&current.directory, destination))
    {
        return Err(LaunchError::RecoveryMismatch);
    }
    verify_snapshot(backup, &snapshot)?;
    let _target_parent = root::pin_parent(destination)?;
    verify_destination(profile, backup, destination)?;
    owner.private_directory(destination, true)?;
    let _target = root::pin_directory(destination)?;
    let _target_lock = lock_archive(destination)?;

    let mut snapshot = snapshot;
    snapshot.restore = true;
    prepare_destination(destination, &snapshot)?;
    let restored = destination.join(RESTORED);
    if optional_digest(&restored)?.is_some() {
        let seal = read_snapshot(&restored)?;
        if !seal.restore || seal.identity != snapshot.identity || seal.version != snapshot.version {
            return Err(LaunchError::RecoveryMismatch);
        }
        verify_snapshot(destination, &seal)?;
        let store = MediaStore::new(destination, snapshot.identity.clone(), owner.clone());
        archive::recovery::verify(destination, &snapshot.identity, &store)?;
    } else {
        let verified = destination.join(VERIFIED);
        if optional_digest(&verified)?.is_some() {
            if read_snapshot(&verified)? != snapshot {
                return Err(LaunchError::RecoveryMismatch);
            }
            let store = MediaStore::new(destination, snapshot.identity.clone(), owner.clone());
            archive::recovery::verify(destination, &snapshot.identity, &store)?;
        } else {
            transfer(owner, backup, destination, &snapshot, &mut |_| Ok(()))?;
        }
        archive::recovery::reset_authorization(destination, &snapshot.identity)?;
        let seal = Snapshot {
            database: file_digest(&destination.join(DATABASE_FILES[0]))?,
            wal: optional_digest(&destination.join(DATABASE_FILES[1]))?,
            ..snapshot.clone()
        };
        write_snapshot(&restored, &seal)?;
    }
    locator::publish(
        profile,
        &snapshot.identity,
        Some(destination),
        configured.is_some(),
    )?;
    Ok(())
}

fn same_path(left: &Path, right: &Path) -> bool {
    let comparable = |path: &Path| {
        fs::canonicalize(path)
            .unwrap_or_else(|_| path.to_path_buf())
            .to_string_lossy()
            .to_lowercase()
    };
    comparable(left) == comparable(right)
}

fn lock_existing(directory: &Path) -> Result<File, LaunchError> {
    let path = directory.join("writer.lock");
    if !crate::windows::security::regular_file(&path)? {
        return Err(LaunchError::RecoveryMismatch);
    }
    let lock = OpenOptions::new().read(true).write(true).open(path)?;
    lock.try_lock().map_err(|_| LaunchError::ArchiveBusy)?;
    Ok(lock)
}

fn write_snapshot(path: &Path, snapshot: &Snapshot) -> Result<(), LaunchError> {
    if optional_digest(path)?.is_some() {
        return if read_snapshot(path)? == *snapshot {
            Ok(())
        } else {
            Err(LaunchError::RecoveryMismatch)
        };
    }
    let encoded = serde_json::to_vec(snapshot).map_err(|_| LaunchError::RecoveryMismatch)?;
    write_verified(
        path,
        &mut encoded.as_slice(),
        &hex::encode(Sha256::digest(&encoded)),
        &mut |_| Ok(()),
    )
}

fn read_snapshot(path: &Path) -> Result<Snapshot, LaunchError> {
    let file = open_file(path)?;
    if file.metadata()?.len() > MAX_RECEIPT {
        return Err(LaunchError::RecoveryMismatch);
    }
    serde_json::from_reader(file.take(MAX_RECEIPT)).map_err(|_| LaunchError::RecoveryMismatch)
}

fn pin_archive(owner: &WindowsOwner, path: &Path) -> Result<Vec<File>, LaunchError> {
    let mut pins = root::pin_parent(path)?;
    owner.private_directory(path, false)?;
    pins.push(root::pin_directory(path)?);
    Ok(pins)
}

fn verify_destination(
    profile: &Path,
    source: &Path,
    destination: &Path,
) -> Result<(), LaunchError> {
    verify_program_boundary(destination)?;
    let parent = destination.parent().ok_or(LaunchError::RecoveryMismatch)?;
    let canonical_parent = fs::canonicalize(parent)?;
    let protected = fs::canonicalize(profile)?;
    let source = fs::canonicalize(source)?;
    let filename = destination
        .file_name()
        .ok_or(LaunchError::RecoveryMismatch)?;
    let prospective = canonical_parent.join(filename);
    // Windows canonical paths preserve case. The comparison also rejects casing aliases.
    let path_key = |path: &Path| path.to_string_lossy().to_lowercase();
    let target = std::path::PathBuf::from(path_key(&prospective));
    let source = std::path::PathBuf::from(path_key(&source));
    let protected = std::path::PathBuf::from(path_key(&protected));
    if target.starts_with(&source)
        || source.starts_with(&target)
        || target.starts_with(&protected)
        || protected.starts_with(&target)
    {
        return Err(LaunchError::RecoveryMismatch);
    }
    if !destination.exists() {
        verify_initial_folder(profile, destination)?;
    }
    Ok(())
}

fn prepare_destination(destination: &Path, snapshot: &Snapshot) -> Result<(), LaunchError> {
    let path = destination.join(RECEIPT);
    match open_file(&path) {
        Ok(_) => {
            if &read_snapshot(&path)? != snapshot {
                return Err(LaunchError::RecoveryMismatch);
            }
        }
        Err(error) if error.kind() == io::ErrorKind::NotFound => {
            for entry in fs::read_dir(destination)? {
                if !matches!(
                    entry?.file_name().to_str(),
                    Some("writer.lock" | "recovery-copy.json.copying")
                ) {
                    return Err(LaunchError::RecoveryMismatch);
                }
            }
            write_snapshot(&path, snapshot)?;
        }
        Err(error) => return Err(error.into()),
    }
    Ok(())
}

fn verify_snapshot(destination: &Path, snapshot: &Snapshot) -> Result<(), LaunchError> {
    if read_identity(&destination.join("store.id"))? != snapshot.identity
        || file_digest(&destination.join(DATABASE_FILES[0]))? != snapshot.database
        || optional_digest(&destination.join(DATABASE_FILES[1]))? != snapshot.wal
    {
        return Err(LaunchError::RecoveryMismatch);
    }
    Ok(())
}

fn copy_media(
    owner: &WindowsOwner,
    source: &Path,
    dest: &Path,
    identity: &str,
    bytes: &mut impl FnMut(u64) -> Result<(), LaunchError>,
) -> Result<(), LaunchError> {
    let from = source.join("media");
    if !root::directory_present(&from)? {
        if root::directory_present(&dest.join("media"))? {
            return Err(LaunchError::RecoveryMismatch);
        }
        return Ok(());
    }
    if read_identity(&from.join("media.id"))? != identity {
        return Err(LaunchError::RecoveryMismatch);
    }
    let to = dest.join("media");
    owner.private_directory(&to, true)?;
    let _from = root::pin_directory(&from)?;
    let _to = root::pin_directory(&to)?;
    copy_file(&from.join("media.id"), &to.join("media.id"), bytes)?;
    for directory in ["staging", "originals"] {
        let from = from.join(directory);
        let to = to.join(directory);
        owner.private_directory(&to, true)?;
        let _from = root::pin_directory(&from)?;
        let _to = root::pin_directory(&to)?;
        for entry in fs::read_dir(&from)? {
            let entry = entry?;
            let name = entry
                .file_name()
                .into_string()
                .map_err(|_| LaunchError::RecoveryMismatch)?;
            let key = ObjectKey::parse(name).map_err(|_| LaunchError::RecoveryMismatch)?;
            copy_file(&entry.path(), &to.join(key.as_str()), bytes)?;
        }
    }
    Ok(())
}

fn copy_file(
    source: &Path,
    destination: &Path,
    bytes: &mut impl FnMut(u64) -> Result<(), LaunchError>,
) -> Result<(), LaunchError> {
    bytes(0)?;
    let mut input = open_file(source)?;
    let expected = digest(&mut input)?;
    match optional_digest(destination)? {
        Some(found) if found != expected => return Err(LaunchError::RecoveryMismatch),
        Some(_) => return Ok(()),
        None => {}
    }
    std::io::Seek::rewind(&mut input)?;
    write_verified(destination, &mut input, &expected, bytes)
}

fn write_verified(
    destination: &Path,
    input: &mut impl Read,
    expected: &str,
    bytes: &mut impl FnMut(u64) -> Result<(), LaunchError>,
) -> Result<(), LaunchError> {
    let filename = destination
        .file_name()
        .ok_or(LaunchError::RecoveryMismatch)?;
    let mut pending = filename.to_os_string();
    pending.push(".copying");
    let pending = destination.with_file_name(pending);
    match open_file(&pending) {
        Ok(file) => {
            drop(file);
            fs::remove_file(&pending)?;
        }
        Err(error) if error.kind() == io::ErrorKind::NotFound => {}
        Err(error) => return Err(error.into()),
    }
    let mut output = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&pending)?;
    let mut buffer = [0; 128 * 1024];
    loop {
        let read = input.read(&mut buffer)?;
        if read == 0 {
            break;
        }
        output.write_all(&buffer[..read])?;
        bytes(read as u64)?;
    }
    output.sync_all()?;
    drop(output);
    if file_digest(&pending)? != expected {
        return Err(LaunchError::RecoveryMismatch);
    }
    locator::rename_file(&pending, destination, false)?;
    Ok(())
}

fn digest(input: &mut File) -> io::Result<String> {
    let mut state = Sha256::new();
    let mut buffer = [0_u8; 32 * 1024];
    loop {
        let read = input.read(&mut buffer)?;
        if read == 0 {
            break;
        }
        state.update(&buffer[..read]);
    }
    Ok(hex::encode(state.finalize()))
}

fn file_digest(path: &Path) -> io::Result<String> {
    digest(&mut open_file(path)?)
}

fn optional_digest(path: &Path) -> io::Result<Option<String>> {
    match open_file(path) {
        Ok(mut file) => digest(&mut file).map(Some),
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(error) => Err(error),
    }
}

fn open_file(path: &Path) -> io::Result<File> {
    use crate::windows::{
        media::{StoreError, open_pin},
        security::regular_file,
    };
    if !regular_file(path)? {
        return Err(io::ErrorKind::NotFound.into());
    }
    open_pin(path).map_err(|error| match error {
        StoreError::Io(error) => error,
        StoreError::Missing => io::ErrorKind::NotFound.into(),
        _ => io::ErrorKind::InvalidData.into(),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::archive::SyntheticSource;

    #[tokio::test]
    async fn interrupted_copy_keeps_wal_commits_and_cutover_leaves_the_source_untouched() {
        let fixtures = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let profile = fixtures.path().join("profile");
        let active = super::super::open(&owner, &profile, None).await.unwrap();
        let source = active.directory().to_path_buf();
        let identity = active.identity().to_owned();
        SyntheticSource::mount(active).await.unwrap();

        let hold = acquire_stopped(&source).await;
        let database_path = source.join(DATABASE_FILES[0]);
        let connection = rusqlite::Connection::open(&database_path).unwrap();
        connection
            .set_db_config(
                rusqlite::config::DbConfig::SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE,
                true,
            )
            .unwrap();
        connection
            .execute(
                "INSERT INTO accounts VALUES (1, 3, 'Synthetic WAL account')",
                [],
            )
            .unwrap();
        drop(connection);
        let wal_path = source.join(DATABASE_FILES[1]);
        assert!(wal_path.is_file());
        let snapshot = Snapshot {
            version: 1,
            identity: identity.clone(),
            database: file_digest(&database_path).unwrap(),
            wal: optional_digest(&wal_path).unwrap(),
            restore: false,
        };
        drop(hold);

        let parent = fixtures.path().join("new location");
        fs::create_dir(&parent).unwrap();
        let proposal = propose_move(&owner, &profile, &parent).unwrap();
        assert_eq!(proposal.source, source);
        let destination = proposal.destination;
        assert_eq!(
            fs::canonicalize(destination.parent().unwrap()).unwrap(),
            fs::canonicalize(&parent).unwrap()
        );
        assert_eq!(destination.file_name().unwrap(), ARCHIVE_DIRECTORY);
        let interrupted = copy_observed(&owner, &profile, &destination, true, &mut |phase| {
            if matches!(phase, MoveProgress::Copying(written) if written > 64) {
                return Err(LaunchError::MoveInterrupted);
            }
            Ok(())
        });
        assert!(matches!(interrupted, Err(LaunchError::MoveInterrupted)));
        assert!(destination.join("archive.sqlite3.copying").exists());
        assert_eq!(
            super::super::selected_folder(&profile).unwrap(),
            Some(source.clone())
        );
        assert_eq!(
            propose_move(&owner, &profile, &parent).unwrap().destination,
            destination
        );
        copy(&owner, &profile, &destination, false).unwrap();
        assert!(!destination.join("archive.sqlite3.copying").exists());
        assert_eq!(
            locator::read(&profile, &profile.join("archive.locator"))
                .unwrap()
                .unwrap()
                .directory,
            source
        );
        copy(&owner, &profile, &destination, true).unwrap();
        verify_snapshot(&source, &snapshot).unwrap();
        let selected = super::super::open(&owner, &profile, None).await.unwrap();
        assert_eq!(selected.identity(), identity);
        assert_eq!(selected.directory(), destination);
        let accounts = selected
            .reader_accounts(crate::archive::WorkspaceId::LOCAL)
            .await
            .unwrap();
        assert!(
            accounts
                .iter()
                .any(|account| account.name == "Synthetic WAL account")
        );
    }

    #[tokio::test]
    async fn restore_keeps_account_provenance_but_fences_old_login_and_work() {
        use crate::{
            accounts::model::{Phase, Problem, Record},
            archive::{AccountId, AccountScope, WorkspaceId},
            work::WorkKind,
        };

        let fixtures = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let former_profile = fixtures.path().join("former-profile");
        let original = super::super::open(&owner, &former_profile, None)
            .await
            .unwrap();
        let source = original.directory().to_path_buf();
        let old_cursor = original.cursor(WorkspaceId::LOCAL).await.unwrap();
        let identity = original.identity().to_owned();
        drop(original);
        let held = acquire_stopped(&source).await;

        let connection = rusqlite::Connection::open(source.join(DATABASE_FILES[0])).unwrap();
        let stale = Record {
            generation: 8,
            registration: Some("42".repeat(16)),
            attempt: Some("ab".repeat(16)),
            telegram_user: Some(61),
            phase: Phase::Revoking { problem: None },
            ..Record::default()
        };
        connection.execute_batch(
            "INSERT INTO accounts VALUES (1, 4, 'Synthetic owner');
             INSERT INTO telegram_registration VALUES (1, '42424242424242424242424242424242');
             INSERT INTO work_account (workspace_id,account_id,generation,policy_revision,source_enabled,paused)
               VALUES (1,4,9,0,1,0);
             INSERT INTO archive_jobs (id,workspace_id,account_id,kind,target,parameters_version,status,current_attempt)
               VALUES (10,1,4,4,'fixture-work',1,2,1);
             INSERT INTO work_attempt (job_id,process_epoch,generation,policy_revision,episode,expires_at)
               VALUES (10,'synthetic',9,0,1,4000000000);",
        ).unwrap();
        connection
            .execute(
                "INSERT INTO telegram_accounts VALUES (1, 4, ?1)",
                [serde_json::to_string(&stale).unwrap()],
            )
            .unwrap();
        drop(connection);
        drop(held);
        fs::create_dir(former_profile.join("protected")).unwrap();
        fs::write(
            former_profile.join("protected").join("fixture.dpapi"),
            b"synthetic profile marker",
        )
        .unwrap();

        let backup = fixtures.path().join("verified-copy");
        copy(&owner, &former_profile, &backup, false).unwrap();
        let manifest = read_snapshot(&backup.join(VERIFIED)).unwrap();
        assert!(!backup.join("protected").exists());
        let fresh_profile = fixtures.path().join("new-profile");
        let restored = fixtures.path().join("restored archive");
        restore(&owner, &fresh_profile, &backup, &restored).unwrap();
        verify_snapshot(&backup, &manifest).unwrap();
        assert!(!restored.join("protected").exists());
        assert!(!fresh_profile.join("protected").exists());

        let reopened = super::super::open(&owner, &fresh_profile, None)
            .await
            .unwrap();
        assert_eq!(reopened.identity(), identity);
        assert_eq!(reopened.directory(), restored);
        assert_ne!(
            reopened.cursor(WorkspaceId::LOCAL).await.unwrap().epoch,
            old_cursor.epoch
        );
        let (registration, accounts) = reopened.authorizations().await.unwrap();
        assert!(registration.is_none());
        assert_eq!(accounts.len(), 1);
        let account = &accounts[0];
        assert_eq!(account.name, "Synthetic owner");
        assert_eq!(account.record.telegram_user, Some(61));
        assert_eq!(
            account.record.phase,
            Phase::Interrupted {
                problem: Problem::FreshLoginRequired
            }
        );
        assert!(account.record.registration.is_none() && account.record.attempt.is_none());
        assert_eq!(account.record.generation, 10);
        let scope = AccountScope {
            workspace: WorkspaceId::LOCAL,
            account: AccountId(4),
        };
        assert!(reopened.start_live(scope, 10).await.unwrap().is_none());
        assert!(
            reopened
                .claim_work(&[WorkKind::Backfill])
                .await
                .unwrap()
                .is_none()
        );
    }

    async fn acquire_stopped(source: &Path) -> File {
        for _ in 0..100 {
            if let Ok(file) = lock_archive(source) {
                return file;
            }
            tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        }
        panic!("synthetic archive writer did not stop");
    }
}
