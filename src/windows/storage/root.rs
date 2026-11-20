use std::{
    fs::{File, OpenOptions},
    io,
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Path, PathBuf, Prefix},
    ptr::null_mut,
};

use windows_sys::Win32::{
    Storage::FileSystem::{
        FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_BACKUP_SEMANTICS,
        FILE_FLAG_OPEN_REPARSE_POINT, FILE_LIST_DIRECTORY, FILE_READ_ATTRIBUTES, FILE_SHARE_READ,
        FILE_SHARE_WRITE, GetDriveTypeW, GetVolumeInformationW,
    },
    System::WindowsProgramming::{DRIVE_FIXED, DRIVE_NO_ROOT_DIR, DRIVE_REMOVABLE},
};

use crate::windows::security::wide;

pub(super) fn pin_parent(path: &Path) -> io::Result<Vec<File>> {
    use std::ffi::OsString;

    const KNOWN_SYNC_FOLDERS: [&str; 3] = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];
    let folded = |path: &Path| PathBuf::from(path.to_string_lossy().to_lowercase());
    let local = folded(path);
    let synced = KNOWN_SYNC_FOLDERS
        .into_iter()
        .filter_map(std::env::var_os)
        .filter(|folder: &OsString| !folder.is_empty())
        .map(PathBuf::from)
        .filter(|folder| folder.is_absolute())
        .any(|folder| local.starts_with(folded(&folder)));
    if synced {
        return Err(unsupported_root());
    }

    let mut components = path.components();
    let Some(Component::Prefix(prefix)) = components.next() else {
        return Err(unsupported_root());
    };
    if !matches!(prefix.kind(), Prefix::Disk(_)) || components.next() != Some(Component::RootDir) {
        return Err(unsupported_root());
    }
    let folders: Vec<_> = components
        .map(|part| match part {
            Component::Normal(name) if safe_name(name.as_encoded_bytes()) => Ok(name),
            _ => Err(unsupported_root()),
        })
        .collect::<io::Result<_>>()?;
    let Some((_, parents)) = folders.split_last() else {
        return Err(unsupported_root());
    };
    let mut current = PathBuf::from(prefix.as_os_str());
    current.push(r"\");
    verify_volume(&current)?;
    let mut pins = Vec::with_capacity(parents.len() + 2);
    pins.push(pin_directory(&current)?);
    for folder in parents {
        current.push(folder);
        pins.push(pin_directory(&current)?);
    }
    Ok(pins)
}

fn safe_name(bytes: &[u8]) -> bool {
    !bytes.iter().any(|byte| *byte < 32 || *byte == b':')
        && !bytes.ends_with(b".")
        && !bytes.ends_with(b" ")
}

fn verify_volume(drive: &Path) -> io::Result<()> {
    let name = wide(drive);
    let drive_type = unsafe { GetDriveTypeW(name.as_ptr()) };
    if drive_type == DRIVE_NO_ROOT_DIR {
        return Err(io::Error::from(io::ErrorKind::NotFound));
    }
    if !matches!(drive_type, DRIVE_FIXED | DRIVE_REMOVABLE) {
        return Err(unsupported_root());
    }
    let mut filesystem = [0_u16; 32];
    let result = unsafe {
        GetVolumeInformationW(
            name.as_ptr(),
            null_mut(),
            0,
            null_mut(),
            null_mut(),
            null_mut(),
            filesystem.as_mut_ptr(),
            filesystem.len() as u32,
        )
    };
    if result == 0 {
        return Err(io::Error::last_os_error());
    }
    if filesystem[..5] != [b'N' as u16, b'T' as u16, b'F' as u16, b'S' as u16, 0] {
        return Err(unsupported_root());
    }
    Ok(())
}

pub(super) fn pin_directory(path: &Path) -> io::Result<File> {
    // Keep the checked directory from being renamed or replaced while callers use paths beneath it.
    let handle = OpenOptions::new()
        .access_mode(FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)?;
    let info = handle.metadata()?;
    if !info.is_dir()
        || info.file_attributes() & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_OFFLINE) != 0
    {
        return Err(unsupported_root());
    }
    Ok(handle)
}

pub(super) fn directory_present(path: &Path) -> io::Result<bool> {
    match pin_directory(path) {
        Ok(_) => Ok(true),
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(false),
        Err(error) => Err(error),
    }
}

fn unsupported_root() -> io::Error {
    io::Error::new(
        io::ErrorKind::InvalidInput,
        "Choose an ordinary folder on a local NTFS drive.",
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn accepting_a_local_archive_parent_keeps_it_open_until_the_owner_releases_it() {
        let directory = tempfile::tempdir().unwrap();
        let parent = directory.path().join("approved");
        let renamed = directory.path().join("renamed");
        std::fs::create_dir(&parent).unwrap();
        let roots = pin_parent(&parent.join("archive")).unwrap();
        assert!(std::fs::rename(&parent, &renamed).is_err());
        drop(roots);
        std::fs::rename(&parent, &renamed).unwrap();
    }

    #[test]
    fn a_redirected_directory_is_rejected_even_on_local_ntfs() {
        let directory = tempfile::tempdir().unwrap();
        let original = directory.path().join("ordinary");
        let redirect = directory.path().join("redirect");
        std::fs::create_dir(&original).unwrap();
        let result = std::process::Command::new("cmd.exe")
            .args(["/D", "/C", "mklink", "/J"])
            .arg(&redirect)
            .arg(&original)
            .output()
            .unwrap();
        assert!(
            result.status.success(),
            "could not create a disposable junction"
        );
        let refused = pin_parent(&redirect.join("archive")).unwrap_err();
        assert_eq!(refused.kind(), io::ErrorKind::InvalidInput);
        std::fs::remove_dir(&redirect).unwrap();
    }

    #[test]
    fn unsupported_spellings_are_rejected_before_accessing_the_destination() {
        for path in [
            r"archive",
            r"\relative",
            r"C:relative",
            r"C:\",
            r"\\synthetic.invalid\share\archive",
            r"\\?\C:\Windows\archive",
            r"C:\somewhere\..\archive",
            r"C:\cloud.\archive",
            r"C:\folder\archive:alternate",
        ] {
            let result = pin_parent(Path::new(path)).unwrap_err();
            assert_eq!(result.kind(), io::ErrorKind::InvalidInput);
        }
    }
}
