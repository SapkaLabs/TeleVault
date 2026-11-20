use std::{
    fs::File,
    io::{self, Read},
    path::{Path, PathBuf},
};

use serde::{Deserialize, Serialize};

use windows_sys::Win32::Storage::FileSystem::{
    MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH, MoveFileExW,
};

use super::{
    super::{
        LaunchError,
        security::{regular_file, wide},
    },
    write_file,
};
use crate::access;

const MAX_LOCATOR_BYTES: u64 = 32 * 1024;

pub(super) struct ArchiveLocation {
    pub identity: String,
    pub directory: PathBuf,
}

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct ApprovedDirectory {
    version: u32,
    identity: String,
    directory: PathBuf,
}

pub(super) fn read(profile: &Path, locator: &Path) -> Result<Option<ArchiveLocation>, LaunchError> {
    if !regular_file(locator)? {
        return Ok(None);
    }
    let mut text = String::new();
    File::open(locator)?
        .take(MAX_LOCATOR_BYTES + 1)
        .read_to_string(&mut text)?;
    if text.len() as u64 > MAX_LOCATOR_BYTES {
        return Err(LaunchError::ArchiveIdentity);
    }
    decode(profile, text).map(Some)
}

fn decode(profile: &Path, text: String) -> Result<ArchiveLocation, LaunchError> {
    if valid_identity(&text) {
        return Ok(ArchiveLocation {
            identity: text,
            directory: profile.join("archive"),
        });
    }
    let approved: ApprovedDirectory =
        serde_json::from_str(&text).map_err(|_| LaunchError::ArchiveIdentity)?;
    if approved.version != 1
        || !valid_identity(&approved.identity)
        || !approved.directory.is_absolute()
    {
        return Err(LaunchError::ArchiveIdentity);
    }
    Ok(ArchiveLocation {
        identity: approved.identity,
        directory: approved.directory,
    })
}

pub(super) fn publish(
    profile: &Path,
    identity: &str,
    selected: Option<&Path>,
    replace: bool,
) -> Result<(), LaunchError> {
    let temporary = profile.join(format!(".locator-{}", hex::encode(access::random::<16>()?)));
    write_file(&temporary, &initial_document(identity, selected)?)?;
    rename_file(&temporary, &profile.join("archive.locator"), replace)?;
    Ok(())
}

pub(super) fn rename_file(source: &Path, target: &Path, replace: bool) -> io::Result<()> {
    let flags = MOVEFILE_WRITE_THROUGH
        | if replace {
            MOVEFILE_REPLACE_EXISTING
        } else {
            0
        };
    let source = wide(source);
    let target = wide(target);
    if unsafe { MoveFileExW(source.as_ptr(), target.as_ptr(), flags) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(())
}

fn initial_document(identity: &str, selected: Option<&Path>) -> Result<String, LaunchError> {
    match selected {
        None => Ok(identity.to_owned()),
        Some(directory) => serde_json::to_string(&ApprovedDirectory {
            version: 1,
            identity: identity.to_owned(),
            directory: directory.to_path_buf(),
        })
        .map_err(|_| LaunchError::ArchiveIdentity),
    }
}

pub(super) fn valid_identity(identity: &str) -> bool {
    identity.len() == 32 && identity.bytes().all(|byte| byte.is_ascii_hexdigit())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_existing_profile_still_resolves_its_default_archive() {
        let identity = "f8".repeat(16);
        let profile = Path::new(r"C:\Synthetic\profile");
        let location = decode(profile, identity.clone()).unwrap();
        assert_eq!(location.directory, profile.join("archive"));
        assert_eq!(location.identity, identity);
    }

    #[test]
    fn a_versioned_locator_chooses_one_absolute_root() {
        let identity = "f8".repeat(16);
        let profile = Path::new(r"C:\Synthetic\profile");
        let approved = Path::new(r"Q:\Synthetic Archive");
        let input = |version: u32, directory: &Path| {
            serde_json::json!({ "version": version, "identity": identity, "directory": directory })
                .to_string()
        };
        let location = decode(profile, input(1, approved)).unwrap();
        assert_eq!(location.directory, approved);
        assert_eq!(location.identity, identity);
        assert!(matches!(
            decode(profile, input(2, approved)),
            Err(LaunchError::ArchiveIdentity)
        ));
        assert!(matches!(
            decode(profile, input(1, Path::new("relative"))),
            Err(LaunchError::ArchiveIdentity)
        ));
    }
}
