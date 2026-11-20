use std::{
    fs::{File, OpenOptions},
    io::{self, Read, Seek, SeekFrom, Write},
    os::windows::{
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
    path::{Path, PathBuf},
    ptr::null_mut,
};

use sha2::{Digest, Sha256};
use windows_sys::Win32::{
    Foundation::{ERROR_ALREADY_EXISTS, ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, GENERIC_READ},
    Storage::FileSystem::{
        BY_HANDLE_FILE_INFORMATION, FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_BACKUP_SEMANTICS,
        FILE_FLAG_OPEN_REPARSE_POINT, FILE_SHARE_READ, FILE_SHARE_WRITE, GetDiskFreeSpaceExW,
        GetDriveTypeW, GetFileInformationByHandle, GetVolumeInformationByHandleW,
        GetVolumePathNameW, MOVEFILE_WRITE_THROUGH, MoveFileExW,
    },
    System::WindowsProgramming::{DRIVE_FIXED, DRIVE_REMOVABLE},
};

use crate::media::{BlobDigest, CHUNK_BYTES, Chunk, ObjectKey, Phase};

use super::security::{WindowsOwner, regular_file, wide};

const MARKER: &str = "media.id";

pub struct MediaStore {
    directory: PathBuf,
    stage: PathBuf,
    objects: PathBuf,
    identity: String,
    owner: WindowsOwner,
}

#[derive(Debug)]
pub enum StoreError {
    Missing,
    Pressure,
    Integrity,
    Io(io::Error),
}

impl From<io::Error> for StoreError {
    fn from(error: io::Error) -> Self {
        if matches!(error.raw_os_error(), Some(code) if code == ERROR_DISK_FULL as i32 || code == ERROR_HANDLE_DISK_FULL as i32)
        {
            Self::Pressure
        } else {
            Self::Io(error)
        }
    }
}

type Result<T> = std::result::Result<T, StoreError>;

struct PinnedStore {
    _archive: File,
    _marker: File,
    _directory: File,
    _stage: File,
    _objects: File,
}

pub struct PinnedOriginal {
    _store: PinnedStore,
    pub file: File,
}

pub enum Publication {
    Published,
    Existing,
}

impl MediaStore {
    pub fn new(archive: &Path, identity: String, owner: WindowsOwner) -> Self {
        let directory = archive.join("media");
        Self {
            stage: directory.join("staging"),
            objects: directory.join("originals"),
            directory,
            identity,
            owner,
        }
    }

    pub fn initialize(&self) -> Result<()> {
        self.owner.private_directory(&self.directory, true)?;
        self.owner.private_directory(&self.stage, true)?;
        self.owner.private_directory(&self.objects, true)?;
        let marker = self.directory.join(MARKER);
        if !regular_file(&marker)? {
            let mut output = OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(&marker)?;
            output.write_all(self.identity.as_bytes())?;
            output.sync_all()?;
        }
        self.pin().map(|_| ())
    }

    pub fn free_space(&self) -> Result<u64> {
        let _pin = self.pin()?;
        let path = wide(&self.directory);
        let mut free = 0;
        let result =
            unsafe { GetDiskFreeSpaceExW(path.as_ptr(), &mut free, null_mut(), null_mut()) };
        if result == 0 {
            return Err(root_error(io::Error::last_os_error()));
        }
        Ok(free)
    }

    pub fn stage_chunk(&self, key: &ObjectKey, offset: u64, bytes: &[u8]) -> Result<()> {
        if bytes.len() > CHUNK_BYTES {
            return Err(StoreError::Integrity);
        }
        let _pin = self.pin()?;
        let path = self.stage.join(key.as_str());
        let mut staged = OpenOptions::new()
            .read(true)
            .write(true)
            .create(offset == 0)
            .truncate(false)
            .share_mode(0)
            .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
            .open(path)
            .map_err(object_error)?;
        check_file(&staged)?;
        if staged.metadata()?.len() < offset {
            return Err(StoreError::Integrity);
        }
        // A terminated attempt can leave flushed bytes beyond its last committed checkpoint.
        staged.set_len(offset)?;
        staged.seek(SeekFrom::Start(offset))?;
        staged.write_all(bytes)?;
        staged.sync_all()?;
        Ok(())
    }

    pub fn verify_staged_chunk(&self, key: &ObjectKey, length: u64, chunk: Chunk) -> Result<()> {
        let _pin = self.pin()?;
        let mut stage = open_pin(&self.stage.join(key.as_str()))?;
        if stage.metadata()?.len() != length {
            return Err(StoreError::Integrity);
        }
        verified_chunk(&mut stage, chunk).map(|_| ())
    }

    pub fn confirm_stage(&self, key: &ObjectKey, length: u64) -> Result<()> {
        let _pin = self.pin()?;
        let stage = open_pin(&self.stage.join(key.as_str()))?;
        if stage.metadata()?.len() != length {
            return Err(StoreError::Integrity);
        }
        Ok(())
    }

    pub fn publish(&self, key: &ObjectKey) -> Result<Publication> {
        let _pin = self.pin()?;
        let pending = self.stage.join(key.as_str());
        let destination = self.objects.join(key.as_str());
        if regular_file(&destination)? {
            return Ok(Publication::Existing);
        }
        drop(open_pin(&pending)?);
        let from = wide(pending);
        let to = wide(destination);
        // Staging and originals share the verified volume. No replace or copy flags are set.
        let moved = unsafe { MoveFileExW(from.as_ptr(), to.as_ptr(), MOVEFILE_WRITE_THROUGH) };
        if moved == 0 {
            let error = io::Error::last_os_error();
            if error.raw_os_error() == Some(ERROR_ALREADY_EXISTS as i32) {
                return Ok(Publication::Existing);
            }
            return Err(object_error(error));
        }
        Ok(Publication::Published)
    }

    pub fn read(&self, key: &ObjectKey, length: u64) -> Result<PinnedOriginal> {
        let store = self.pin()?;
        let file = open_pin(&self.objects.join(key.as_str()))?;
        if file.metadata()?.len() != length {
            return Err(StoreError::Integrity);
        }
        Ok(PinnedOriginal {
            _store: store,
            file,
        })
    }

    pub(crate) fn verify_recovery_store(&self) -> Result<()> {
        self.pin().map(|_| ())
    }

    pub(crate) fn recovery_object(
        &self,
        key: &ObjectKey,
        phase: Phase,
        committed: u64,
    ) -> Result<Option<PinnedOriginal>> {
        if matches!(phase, Phase::Available | Phase::VerifyPublished) {
            return self.read(key, committed).map(Some);
        }
        if phase == Phase::Publish && regular_file(&self.objects.join(key.as_str()))? {
            return self.read(key, committed).map(Some);
        }
        let path = self.stage.join(key.as_str());
        if phase == Phase::Receiving && committed == 0 && !regular_file(&path)? {
            return Ok(None);
        }
        let store = self.pin()?;
        let file = open_pin(&path)?;
        let length = file.metadata()?.len();
        if length < committed || (phase != Phase::Receiving && length != committed) {
            return Err(StoreError::Integrity);
        }
        Ok(Some(PinnedOriginal {
            _store: store,
            file,
        }))
    }

    fn pin(&self) -> Result<PinnedStore> {
        let archive = open_directory(self.directory.parent().ok_or(StoreError::Integrity)?)?;
        let directory = open_directory(&self.directory)?;
        for path in [&self.directory, &self.stage, &self.objects] {
            self.owner
                .private_directory(path, false)
                .map_err(root_error)?;
        }
        local_volume(&self.directory)?;
        let staging = open_directory(&self.stage)?;
        let objects = open_directory(&self.objects)?;
        volume(&directory, &staging, &objects)?;
        let marker = self.directory.join(MARKER);
        let mut identity = String::new();
        let mut marker = open_pin(&marker).map_err(|error| match error {
            StoreError::Integrity => StoreError::Missing,
            other => other,
        })?;
        (&mut marker).take(33).read_to_string(&mut identity)?;
        if identity != self.identity {
            return Err(StoreError::Integrity);
        }
        Ok(PinnedStore {
            _archive: archive,
            _marker: marker,
            _directory: directory,
            _stage: staging,
            _objects: objects,
        })
    }
}

pub(super) fn open_pin(path: &Path) -> Result<File> {
    let file = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .map_err(object_error)?;
    check_file(&file)?;
    Ok(file)
}

fn open_directory(path: &Path) -> Result<File> {
    let file = OpenOptions::new()
        .access_mode(GENERIC_READ)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .map_err(root_error)?;
    let metadata = file.metadata().map_err(root_error)?;
    if !metadata.is_dir() || metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
        return Err(StoreError::Integrity);
    }
    Ok(file)
}

fn information(file: &File) -> Result<BY_HANDLE_FILE_INFORMATION> {
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    let result = unsafe { GetFileInformationByHandle(file.as_raw_handle(), &mut info) };
    if result == 0 {
        return Err(io::Error::last_os_error().into());
    }
    Ok(info)
}

fn check_file(file: &File) -> Result<()> {
    let info = information(file)?;
    if !file.metadata()?.is_file()
        || info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT != 0
        || info.nNumberOfLinks != 1
    {
        return Err(StoreError::Integrity);
    }
    Ok(())
}

fn local_volume(path: &Path) -> Result<()> {
    let path = wide(path);
    let mut root = vec![0; 32_768];
    let result = unsafe { GetVolumePathNameW(path.as_ptr(), root.as_mut_ptr(), root.len() as u32) };
    if result == 0 {
        return Err(root_error(io::Error::last_os_error()));
    }
    let drive = unsafe { GetDriveTypeW(root.as_ptr()) };
    if !matches!(drive, DRIVE_FIXED | DRIVE_REMOVABLE) {
        return Err(StoreError::Integrity);
    }
    Ok(())
}

fn volume(directory: &File, stage: &File, objects: &File) -> Result<()> {
    let mut filesystem = [0; 16];
    let mut serial = 0;
    let result = unsafe {
        GetVolumeInformationByHandleW(
            directory.as_raw_handle(),
            null_mut(),
            0,
            &mut serial,
            null_mut(),
            null_mut(),
            filesystem.as_mut_ptr(),
            filesystem.len() as u32,
        )
    };
    if result == 0 {
        return Err(root_error(io::Error::last_os_error()));
    }
    let end = filesystem
        .iter()
        .position(|&entry| entry == 0)
        .unwrap_or(filesystem.len());
    if String::from_utf16_lossy(&filesystem[..end]) != "NTFS"
        || information(stage)?.dwVolumeSerialNumber != serial
        || information(objects)?.dwVolumeSerialNumber != serial
    {
        return Err(StoreError::Integrity);
    }
    Ok(())
}

impl PinnedOriginal {
    pub fn chunk(&mut self, chunk: Chunk) -> Result<Vec<u8>> {
        verified_chunk(&mut self.file, chunk)
    }
}

fn verified_chunk(file: &mut File, chunk: Chunk) -> Result<Vec<u8>> {
    if chunk.len == 0 || chunk.len > CHUNK_BYTES {
        return Err(StoreError::Integrity);
    }
    let mut bytes = vec![0; chunk.len];
    file.seek(SeekFrom::Start(chunk.offset))
        .map_err(object_error)?;
    file.read_exact(&mut bytes).map_err(|error| {
        if error.kind() == io::ErrorKind::UnexpectedEof {
            StoreError::Integrity
        } else {
            object_error(error)
        }
    })?;
    let actual = BlobDigest(Sha256::digest(&bytes).into());
    if actual != chunk.digest {
        return Err(StoreError::Integrity);
    }
    Ok(bytes)
}

fn root_error(error: io::Error) -> StoreError {
    if error.kind() == io::ErrorKind::NotFound
        || matches!(error.raw_os_error(), Some(21 | 55 | 1167))
    {
        StoreError::Missing
    } else {
        error.into()
    }
}

fn object_error(error: io::Error) -> StoreError {
    if error.kind() == io::ErrorKind::NotFound {
        StoreError::Integrity
    } else {
        root_error(error)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn immutable_publication_refuses_overwrite_and_same_length_corruption() {
        let temp = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let store = MediaStore::new(temp.path(), "ac".repeat(16), owner);
        store.initialize().unwrap();
        let key = ObjectKey::generate().unwrap();
        let original = b"private fixture";
        let block = Chunk {
            offset: 0,
            len: original.len(),
            digest: BlobDigest(Sha256::digest(original).into()),
        };

        store.stage_chunk(&key, 0, original).unwrap();
        store
            .verify_staged_chunk(&key, original.len() as u64, block)
            .unwrap();
        assert!(matches!(
            store.publish(&key).unwrap(),
            Publication::Published
        ));
        store.stage_chunk(&key, 0, b"other staged bytes").unwrap();
        assert!(matches!(
            store.publish(&key).unwrap(),
            Publication::Existing
        ));
        assert_eq!(
            std::fs::read(store.stage.join(key.as_str())).unwrap(),
            b"other staged bytes"
        );

        let path = store.objects.join(key.as_str());
        let mut pinned = store.read(&key, original.len() as u64).unwrap();
        assert_eq!(pinned.chunk(block).unwrap(), original);
        assert!(OpenOptions::new().write(true).open(&path).is_err());
        drop(pinned);

        let hardlink = temp.path().join("another-link");
        std::fs::hard_link(&path, &hardlink).unwrap();
        assert!(matches!(
            store.read(&key, original.len() as u64),
            Err(StoreError::Integrity)
        ));
        std::fs::remove_file(hardlink).unwrap();
        std::fs::write(&path, b"damaged fixture").unwrap();
        let mut pinned = store.read(&key, original.len() as u64).unwrap();
        assert!(matches!(pinned.chunk(block), Err(StoreError::Integrity)));
    }

    #[test]
    fn missing_media_root_is_reported_without_recreating_it() {
        let temp = tempfile::tempdir().unwrap();
        let owner = WindowsOwner::current().unwrap();
        let store = MediaStore::new(temp.path(), "5c".repeat(16), owner);
        store.initialize().unwrap();
        assert!(store.free_space().is_ok());
        let moved = temp.path().join("offline");
        std::fs::rename(&store.directory, &moved).unwrap();
        assert!(matches!(store.free_space(), Err(StoreError::Missing)));
        assert!(!store.directory.exists());
        std::fs::rename(moved, &store.directory).unwrap();
        assert!(store.free_space().is_ok());
    }
}
