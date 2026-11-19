use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    ptr::{null, null_mut},
    sync::Arc,
};

use serde::{Deserialize, Serialize, de::DeserializeOwned};
use windows_sys::Win32::{
    Foundation::LocalFree,
    Security::Cryptography::{
        CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
    },
};
use zeroize::{Zeroize, Zeroizing};

use crate::{access, windows::security::regular_file};

const VERSION: u8 = 1;
const MAX_CIPHERTEXT: u64 = 16 * 1024 * 1024;

#[derive(Clone)]
pub struct Credentials {
    root: Arc<Path>,
    archive: Arc<str>,
}

#[derive(Clone, Deserialize, Serialize, PartialEq, Eq)]
pub enum SecretIdentity {
    Registration {
        workspace: i64,
        revision: String,
    },
    Session {
        workspace: i64,
        account: i64,
        generation: i64,
        registration: String,
        attempt: String,
    },
    Challenge {
        workspace: i64,
        account: i64,
        generation: i64,
        registration: String,
        attempt: String,
    },
    CapturePeers {
        workspace: i64,
        account: i64,
        generation: i64,
    },
    CaptureEvidence {
        workspace: i64,
        account: i64,
    },
    MediaLocator {
        workspace: i64,
        account: i64,
        peer_kind: i64,
        peer_id: i64,
        message_id: i32,
        source_id: i64,
        media_kind: i64,
    },
}

impl SecretIdentity {
    fn file_name(&self) -> io::Result<String> {
        match self {
            Self::Registration {
                workspace,
                revision,
            } if safe_id(revision) => Ok(format!("registration-{workspace}-{revision}.dpapi")),
            Self::Session {
                workspace,
                account,
                generation,
                attempt,
                ..
            } if safe_id(attempt) => Ok(format!(
                "session-{workspace}-{account}-{generation}-{attempt}.dpapi"
            )),
            Self::Challenge {
                workspace,
                account,
                generation,
                attempt,
                ..
            } if safe_id(attempt) => Ok(format!(
                "challenge-{workspace}-{account}-{generation}-{attempt}.dpapi"
            )),
            _ => Err(invalid_data()),
        }
    }
}

#[derive(Serialize)]
struct Seal<'a, T> {
    version: u8,
    archive: &'a str,
    identity: &'a SecretIdentity,
    value: &'a T,
}

#[derive(Deserialize)]
struct Unseal<T> {
    version: u8,
    archive: String,
    identity: SecretIdentity,
    value: T,
}

impl Credentials {
    pub fn new(root: PathBuf, archive: String) -> io::Result<Self> {
        if !safe_id(&archive) {
            return Err(invalid_data());
        }
        Ok(Self {
            root: Arc::from(root.join(archive.as_str())),
            archive: archive.into(),
        })
    }

    pub fn directory(&self) -> &Path {
        &self.root
    }

    pub fn read<T: DeserializeOwned>(&self, identity: &SecretIdentity) -> io::Result<Option<T>> {
        let path = self.root.join(identity.file_name()?);
        if !regular_file(&path)? {
            return Ok(None);
        }
        let mut encrypted = Vec::new();
        File::open(path)?
            .take(MAX_CIPHERTEXT + 1)
            .read_to_end(&mut encrypted)?;
        self.unseal(identity, &mut encrypted).map(Some)
    }

    pub fn seal<T: Serialize>(&self, identity: &SecretIdentity, value: &T) -> io::Result<Vec<u8>> {
        let mut plaintext = Zeroizing::new(
            serde_json::to_vec(&Seal {
                version: VERSION,
                archive: &self.archive,
                identity,
                value,
            })
            .map_err(|_| invalid_data())?,
        );
        let encrypted = dpapi(&mut plaintext, true)?;
        if encrypted.len() as u64 > MAX_CIPHERTEXT {
            return Err(invalid_data());
        }
        Ok(encrypted.to_vec())
    }

    pub fn unseal<T: DeserializeOwned>(
        &self,
        identity: &SecretIdentity,
        encrypted: &mut [u8],
    ) -> io::Result<T> {
        if encrypted.len() as u64 > MAX_CIPHERTEXT {
            return Err(invalid_data());
        }
        let plaintext = dpapi(encrypted, false)?;
        let envelope: Unseal<T> = serde_json::from_slice(&plaintext).map_err(|_| invalid_data())?;
        if envelope.version != VERSION
            || envelope.archive != *self.archive
            || &envelope.identity != identity
        {
            return Err(invalid_data());
        }
        Ok(envelope.value)
    }

    pub fn write<T: Serialize>(&self, identity: &SecretIdentity, value: &T) -> io::Result<()> {
        let path = self.root.join(identity.file_name()?);
        regular_file(&path)?;
        let encrypted = self.seal(identity, value)?;
        let random = access::random::<16>().map_err(io::Error::other)?;
        let staging = self.root.join(format!(".stage-{}", hex::encode(random)));
        let save = (|| {
            let mut file = OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(&staging)?;
            file.write_all(&encrypted)?;
            file.sync_all()?;
            drop(file);
            fs::rename(&staging, path)
        })();
        if save.is_err() {
            let _ = fs::remove_file(staging);
        }
        save
    }

    pub fn remove(&self, identity: &SecretIdentity) -> io::Result<()> {
        let path = self.root.join(identity.file_name()?);
        if regular_file(&path)? {
            fs::remove_file(path)?;
        }
        Ok(())
    }
}

fn safe_id(id: &str) -> bool {
    id.len() == 32
        && id
            .bytes()
            .all(|byte| byte.is_ascii_hexdigit() && !byte.is_ascii_uppercase())
}

fn invalid_data() -> io::Error {
    io::Error::new(
        io::ErrorKind::InvalidData,
        "protected Telegram data could not be verified",
    )
}

fn dpapi(data: &mut [u8], protect: bool) -> io::Result<Zeroizing<Vec<u8>>> {
    let size = u32::try_from(data.len()).map_err(|_| invalid_data())?;
    let input = CRYPT_INTEGER_BLOB {
        cbData: size,
        pbData: data.as_mut_ptr(),
    };
    let mut output = CRYPT_INTEGER_BLOB {
        cbData: 0,
        pbData: null_mut(),
    };
    // The Win32 pointers stay live until the call returns. No machine-scope flag or UI prompt.
    let ok = unsafe {
        if protect {
            CryptProtectData(
                &input,
                null(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        } else {
            CryptUnprotectData(
                &input,
                null_mut(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut output,
            )
        }
    };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    if output.pbData.is_null() || output.cbData == 0 {
        unsafe { LocalFree(output.pbData.cast()) };
        return Err(invalid_data());
    }
    let decoded = unsafe { std::slice::from_raw_parts_mut(output.pbData, output.cbData as usize) };
    let copy = Zeroizing::new(decoded.to_vec());
    decoded.zeroize();
    unsafe { LocalFree(output.pbData.cast()) };
    Ok(copy)
}
