use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};

use super::security::{WindowsOwner, regular_file};

mod locator;
mod root;
use crate::{access, archive::Archive};

const DATABASE_FILES: [&str; 3] = [
    "archive.sqlite3",
    "archive.sqlite3-wal",
    "archive.sqlite3-shm",
];

pub async fn open(owner: &WindowsOwner, profile: &Path) -> Result<Archive, super::LaunchError> {
    owner.private_directory(profile, true)?;
    let locator_path = profile.join("archive.locator");
    let configured = locator::read(profile, &locator_path)?;
    let initialize = configured.is_none();
    let directory = configured.as_ref().map_or_else(
        || profile.join("archive"),
        |location| location.directory.clone(),
    );
    let mut pins = root::pin_parent(&directory)?;
    owner.private_directory(&directory, initialize)?;
    pins.push(root::pin_directory(&directory)?);

    let lock_path = directory.join("writer.lock");
    regular_file(&lock_path)?;
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(lock_path)?;
    lock.try_lock()
        .map_err(|_| super::LaunchError::ArchiveBusy)?;

    let marker = directory.join("store.id");
    let existing_database = regular_file(&directory.join(DATABASE_FILES[0]))?;
    for file in &DATABASE_FILES[1..] {
        regular_file(&directory.join(file))?;
    }
    let identity = match (initialize, regular_file(&marker)?, existing_database) {
        (true, false, false) => {
            let id = hex::encode(access::random::<16>()?);
            write_file(&marker, &id)?;
            id
        }
        (true, true, _) | (false, true, true) => read_identity(&marker)?,
        _ => return Err(super::LaunchError::ArchiveIdentity),
    };

    if configured.is_some_and(|location| location.identity != identity) {
        return Err(super::LaunchError::ArchiveIdentity);
    }

    let archive = Archive::open(directory, (lock, pins), initialize, identity.clone()).await?;
    if initialize {
        let staged: PathBuf =
            profile.join(format!(".locator-{}", hex::encode(access::random::<16>()?)));
        write_file(&staged, &identity)?;
        fs::rename(staged, locator_path)?;
    }
    Ok(archive)
}

fn write_file(path: &Path, contents: &str) -> io::Result<()> {
    let mut file = OpenOptions::new().write(true).create_new(true).open(path)?;
    file.write_all(contents.as_bytes())?;
    file.sync_all()
}

fn read_identity(path: &Path) -> Result<String, super::LaunchError> {
    let mut identity = String::new();
    File::open(path)?.take(33).read_to_string(&mut identity)?;
    if locator::valid_identity(&identity) {
        Ok(identity)
    } else {
        Err(super::LaunchError::ArchiveIdentity)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn a_missing_configured_root_leaves_the_prior_archive_untouched() {
        let directory = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let profile = directory.path().join("profile");
        let old = profile.join("archive");
        let alternate = directory.path().join("approved archive");
        let existing = open(&owner, &profile).await.unwrap();
        let identity = existing.identity().to_owned();
        drop(existing);

        fs::write(
            profile.join("archive.locator"),
            serde_json::to_vec(&serde_json::json!({
                "version": 1,
                "identity": identity,
                "directory": alternate,
            }))
            .unwrap(),
        )
        .unwrap();
        let refused = open(&owner, &profile).await;
        assert!(
            matches!(refused, Err(super::super::LaunchError::Windows(error)) if error.kind() == io::ErrorKind::NotFound)
        );
        assert!(old.join("archive.sqlite3").is_file());
        assert!(!alternate.exists());

        let mut moved = false;
        for _ in 0..100 {
            if fs::rename(&old, &alternate).is_ok() {
                moved = true;
                break;
            }
            tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        }
        assert!(moved, "the stopped archive should release its directory");
        let reopened = open(&owner, &profile).await.unwrap();
        assert_eq!(reopened.directory(), alternate);
        assert_eq!(reopened.identity(), identity);
        assert!(!old.exists());
    }
}
