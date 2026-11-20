use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};

use super::security::{WindowsOwner, regular_file};

mod locator;
pub(super) mod recovery;
mod root;
use crate::{access, archive::Archive};

const DATABASE_FILES: [&str; 3] = [
    "archive.sqlite3",
    "archive.sqlite3-wal",
    "archive.sqlite3-shm",
];

pub(super) struct ProfileFolders<'a> {
    pub profile: &'a Path,
    pub initial_archive: Option<&'a Path>,
}

pub(super) fn selected_folder(profile: &Path) -> Result<Option<PathBuf>, super::LaunchError> {
    Ok(
        locator::read(profile, &profile.join("archive.locator"))?
            .map(|location| location.directory),
    )
}

pub async fn open(
    owner: &WindowsOwner,
    profile: &Path,
    initial_archive: Option<&Path>,
) -> Result<Archive, super::LaunchError> {
    owner.private_directory(profile, true)?;
    let locator_path = profile.join("archive.locator");
    let configured = locator::read(profile, &locator_path)?;
    if configured.is_some() && initial_archive.is_some() {
        return Err(super::LaunchError::ArchiveAlreadyConfigured);
    }
    let initialize = configured.is_none();
    let directory = configured.as_ref().map_or_else(
        || initial_archive.map_or_else(|| profile.join("archive"), Path::to_path_buf),
        |location| location.directory.clone(),
    );
    let root_check = |error: io::Error| {
        if !initialize && error.kind() == io::ErrorKind::NotFound {
            super::LaunchError::ArchiveUnavailable
        } else {
            error.into()
        }
    };
    let mut pins = root::pin_parent(&directory).map_err(root_check)?;
    verify_program_boundary(&directory)?;
    if let Some(selected) = initial_archive {
        verify_initial_folder(profile, selected)?;
    }
    owner
        .private_directory(&directory, initialize)
        .map_err(root_check)?;
    pins.push(root::pin_directory(&directory).map_err(root_check)?);

    let lock = lock_archive(&directory)?;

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
    if initialize && let Err(error) = locator::publish(profile, &identity, initial_archive, false) {
        let _ = tokio::task::spawn_blocking(move || archive.close()).await;
        return Err(error);
    }
    Ok(archive)
}

fn lock_archive(directory: &Path) -> Result<File, super::LaunchError> {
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
    Ok(lock)
}

fn verify_initial_folder(profile: &Path, selected: &Path) -> io::Result<()> {
    let parent = selected
        .parent()
        .ok_or_else(|| io::Error::from(io::ErrorKind::InvalidInput))?;
    let inside_profile = fs::canonicalize(parent)?.starts_with(fs::canonicalize(profile)?);
    match fs::symlink_metadata(selected) {
        Err(error) if error.kind() == io::ErrorKind::NotFound && !inside_profile => Ok(()),
        Err(error) if error.kind() != io::ErrorKind::NotFound => Err(error),
        _ => Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Choose a new folder outside the TeleVault Windows profile.",
        )),
    }
}

fn verify_program_boundary(directory: &Path) -> Result<(), super::LaunchError> {
    let executable = fs::canonicalize(std::env::current_exe()?)?;
    let program = executable
        .parent()
        .ok_or_else(|| io::Error::from(io::ErrorKind::InvalidInput))?;
    verify_separate_directory(directory, program)
}

fn verify_separate_directory(directory: &Path, program: &Path) -> Result<(), super::LaunchError> {
    // Resolve an existing target's aliases. For a new folder, its pinned parent supplies the
    // resolved path. The last component has already passed the local path checks.
    let resolved = if root::directory_present(directory)? {
        fs::canonicalize(directory)?
    } else {
        let (Some(parent), Some(name)) = (directory.parent(), directory.file_name()) else {
            return Err(io::Error::from(io::ErrorKind::InvalidInput).into());
        };
        fs::canonicalize(parent)?.join(name)
    };
    let folded = |path: &Path| std::path::PathBuf::from(path.to_string_lossy().to_lowercase());
    let (target, program) = (folded(&resolved), folded(program));
    if target.starts_with(&program) || program.starts_with(&target) {
        return Err(super::LaunchError::ArchiveInProgramFolder);
    }
    Ok(())
}

fn write_file(path: &Path, contents: &str) -> io::Result<()> {
    let mut file = OpenOptions::new().write(true).create_new(true).open(path)?;
    file.write_all(contents.as_bytes())?;
    file.sync_all()
}

fn read_identity(path: &Path) -> Result<String, super::LaunchError> {
    if !regular_file(path)? {
        return Err(super::LaunchError::ArchiveIdentity);
    }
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

    #[test]
    fn executable_and_archive_directories_cannot_overlap() {
        let directory = tempfile::tempdir().unwrap();
        let installed = directory.path().join("Programs").join("TeleVault");
        fs::create_dir_all(&installed).unwrap();
        let program = fs::canonicalize(&installed).unwrap();

        for target in [
            installed.clone(),
            installed.join("Archive"),
            directory
                .path()
                .join("PROGRAMS")
                .join("TELEVAULT")
                .join("Archive"),
            directory.path().join("Programs"),
        ] {
            assert!(matches!(
                verify_separate_directory(&target, &program),
                Err(super::super::LaunchError::ArchiveInProgramFolder)
            ));
        }
        assert!(!installed.join("Archive").exists());
        assert!(
            verify_separate_directory(
                &directory.path().join("Programs").join("TeleVault Archive"),
                &program
            )
            .is_ok()
        );
    }

    #[tokio::test]
    async fn a_newer_schema_is_refused_without_rewriting_the_database() {
        let directory = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let profile = directory.path().join("profile");
        let archive = open(&owner, &profile, None).await.unwrap();
        let archive_root = archive.directory().to_path_buf();
        drop(archive);

        let lock = OpenOptions::new()
            .read(true)
            .write(true)
            .open(archive_root.join("writer.lock"))
            .unwrap();
        for retry in 0..100 {
            if lock.try_lock().is_ok() {
                break;
            }
            assert!(retry < 99, "the stopped archive should release its writer");
            tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        }
        let database_path = archive_root.join(DATABASE_FILES[0]);
        let database = rusqlite::Connection::open(&database_path).unwrap();
        database.pragma_update(None, "user_version", 9999).unwrap();
        drop(database);
        drop(lock);

        let bytes = fs::read(&database_path).unwrap();
        assert!(matches!(
            open(&owner, &profile, None).await,
            Err(super::super::LaunchError::Archive(
                crate::archive::ArchiveError::UnsupportedArchive
            ))
        ));
        assert_eq!(fs::read(&database_path).unwrap(), bytes);
        assert!(archive_root.join("store.id").is_file());
    }

    #[tokio::test]
    async fn first_setup_creates_only_the_selected_archive_and_fences_later_overrides() {
        let directory = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let profile = directory.path().join("profile");
        let selected = directory.path().join("local archive");
        let override_path = directory.path().join("another archive");
        let startup = open(&owner, &profile, Some(&selected)).await.unwrap();
        assert_eq!(startup.directory(), selected);
        assert!(selected.join("archive.sqlite3").is_file());
        assert!(!profile.join("archive").exists());
        let saved = locator::read(&profile, &profile.join("archive.locator"))
            .unwrap()
            .unwrap();
        assert_eq!(saved.identity, startup.identity());
        assert_eq!(saved.directory, selected);
        assert!(matches!(
            open(&owner, &profile, Some(&override_path)).await,
            Err(super::super::LaunchError::ArchiveAlreadyConfigured)
        ));
        assert!(!override_path.exists());
    }

    #[tokio::test]
    async fn a_missing_configured_root_leaves_the_prior_archive_untouched() {
        let directory = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let profile = directory.path().join("profile");
        let old = profile.join("archive");
        let alternate = directory.path().join("approved archive");
        let existing = open(&owner, &profile, None).await.unwrap();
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
        let refused = open(&owner, &profile, None).await;
        assert!(matches!(
            refused,
            Err(super::super::LaunchError::ArchiveUnavailable)
        ));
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
        let reopened = open(&owner, &profile, None).await.unwrap();
        assert_eq!(reopened.directory(), alternate);
        assert_eq!(reopened.identity(), identity);
        assert!(!old.exists());
    }
}
