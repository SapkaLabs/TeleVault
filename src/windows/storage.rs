use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};

use super::security::{WindowsOwner, regular_file};
use crate::{access, archive::Archive};

const DATABASE_FILES: [&str; 3] = [
    "archive.sqlite3",
    "archive.sqlite3-wal",
    "archive.sqlite3-shm",
];

pub async fn open(owner: &WindowsOwner, profile: &Path) -> Result<Archive, super::LaunchError> {
    owner.private_directory(profile, true)?;
    let directory = profile.join("archive");
    let locator = profile.join("archive.locator");
    let initialize = !regular_file(&locator)?;
    owner.private_directory(&directory, initialize)?;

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

    if !initialize && read_identity(&locator)? != identity {
        return Err(super::LaunchError::ArchiveIdentity);
    }

    let archive = Archive::open(directory, lock, initialize, identity.clone()).await?;
    if initialize {
        let staged: PathBuf =
            profile.join(format!(".locator-{}", hex::encode(access::random::<16>()?)));
        write_file(&staged, &identity)?;
        fs::rename(staged, locator)?;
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
    if identity.len() == 32 && identity.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        Ok(identity)
    } else {
        Err(super::LaunchError::ArchiveIdentity)
    }
}
