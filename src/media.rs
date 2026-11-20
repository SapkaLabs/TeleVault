use std::{fmt, io};

pub const CHUNK_BYTES: usize = 512 * 1024;
pub const STORE_RESERVE: u64 = 512 * 1024 * 1024;
pub const RESUME_MARGIN: u64 = 128 * 1024 * 1024;

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct ObjectKey(String);

impl ObjectKey {
    pub fn parse(value: String) -> io::Result<Self> {
        if value.len() == 32
            && value
                .bytes()
                .all(|byte| byte.is_ascii_hexdigit() && !byte.is_ascii_uppercase())
        {
            Ok(Self(value))
        } else {
            Err(io::ErrorKind::InvalidData.into())
        }
    }

    pub fn generate() -> io::Result<Self> {
        let mut bytes = [0; 16];
        getrandom::fill(&mut bytes).map_err(io::Error::other)?;
        Ok(Self(hex::encode(bytes)))
    }

    pub fn as_str(&self) -> &str {
        &self.0
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct BlobDigest(pub [u8; 32]);

#[cfg(windows)]
impl BlobDigest {
    pub(crate) fn including(self, chunk: Chunk) -> Self {
        use sha2::{Digest, Sha256};

        let mut hash = Sha256::new();
        hash.update(self.0);
        hash.update(chunk.offset.to_le_bytes());
        hash.update((chunk.len as u64).to_le_bytes());
        hash.update(chunk.digest.0);
        Self(hash.finalize().into())
    }
}

impl fmt::Display for BlobDigest {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&hex::encode(self.0))
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct MediaId(pub i64);

pub struct MediaSource {
    pub id: MediaId,
    pub peer: crate::policy::PeerKey,
    pub message_id: i32,
    pub ordinal: usize,
    pub kind: crate::capture::MediaKind,
    pub source_id: i64,
    pub declared_length: Option<u64>,
    pub locator: Vec<u8>,
    pub mime: Option<String>,
    pub filename: Option<String>,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Chunk {
    pub offset: u64,
    pub len: usize,
    pub digest: BlobDigest,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(i64)]
pub enum Phase {
    Receiving = 1,
    VerifyStage = 2,
    Publish = 3,
    VerifyPublished = 4,
    Available = 5,
}

impl Phase {
    pub(crate) fn from_db(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Receiving),
            2 => Ok(Self::VerifyStage),
            3 => Ok(Self::Publish),
            4 => Ok(Self::VerifyPublished),
            5 => Ok(Self::Available),
            value => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
#[repr(i64)]
pub enum SafeType {
    Jpeg = 1,
    Png = 2,
    Wav = 3,
    Mp4 = 4,
    Ogg = 5,
}

impl SafeType {
    pub(crate) fn from_db(value: i64) -> rusqlite::Result<Self> {
        match value {
            1 => Ok(Self::Jpeg),
            2 => Ok(Self::Png),
            3 => Ok(Self::Wav),
            4 => Ok(Self::Mp4),
            5 => Ok(Self::Ogg),
            value => Err(rusqlite::Error::IntegralValueOutOfRange(0, value)),
        }
    }

    pub fn mime(self) -> &'static str {
        match self {
            Self::Jpeg => "image/jpeg",
            Self::Png => "image/png",
            Self::Wav => "audio/wav",
            Self::Mp4 => "video/mp4",
            Self::Ogg => "audio/ogg",
        }
    }

    pub fn for_prefix(bytes: &[u8]) -> Option<Self> {
        if bytes.starts_with(&[0xff, 0xd8, 0xff]) {
            Some(Self::Jpeg)
        } else if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
            Some(Self::Png)
        } else if bytes.starts_with(b"RIFF") && bytes.get(8..12) == Some(b"WAVE") {
            Some(Self::Wav)
        } else if bytes.get(4..8) == Some(b"ftyp")
            && bytes
                .get(8..12)
                .is_some_and(|brand| matches!(brand, b"isom" | b"mp41" | b"mp42" | b"avc1"))
        {
            Some(Self::Mp4)
        } else if bytes.starts_with(b"OggS") {
            Some(Self::Ogg)
        } else {
            None
        }
    }
}

pub struct MediaPlan {
    pub source: MediaSource,
    pub key: ObjectKey,
    pub phase: Phase,
    pub received: u64,
    pub checked: u64,
    pub manifest: BlobDigest,
    pub next: Option<Chunk>,
    pub source_variant: Option<BlobDigest>,
}

pub enum MediaEffect {
    Receive {
        offset: u64,
        chunk: Option<Chunk>,
        complete: bool,
        manifest: BlobDigest,
        safe_type: Option<SafeType>,
        source_variant: BlobDigest,
        refreshed_locator: Option<Vec<u8>>,
    },
    Verify {
        cursor: u64,
    },
    Publish,
    Attach,
}

pub struct SourceChunk {
    pub bytes: Vec<u8>,
    pub completed: bool,
    pub variant: BlobDigest,
    pub refreshed_locator: Option<Vec<u8>>,
}

pub struct Original {
    pub id: MediaId,
    pub key: ObjectKey,
    pub length: u64,
    pub manifest: BlobDigest,
    pub safe_type: Option<SafeType>,
    pub filename: Option<String>,
}

#[cfg(test)]
mod tests {
    use super::SafeType;

    #[test]
    fn only_the_supported_binary_prefixes_are_eligible_for_inline_preview() {
        for (prefix, kind, mime) in [
            (&b"\xff\xd8\xff\xe0"[..], SafeType::Jpeg, "image/jpeg"),
            (&b"\x89PNG\r\n\x1a\n"[..], SafeType::Png, "image/png"),
            (&b"RIFF\x24\x00\x00\x00WAVE"[..], SafeType::Wav, "audio/wav"),
            (&b"\x00\x00\x00\x1cftypisom"[..], SafeType::Mp4, "video/mp4"),
            (&b"OggS\x00"[..], SafeType::Ogg, "audio/ogg"),
        ] {
            assert_eq!(SafeType::for_prefix(prefix), Some(kind));
            assert_eq!(kind.mime(), mime);
        }
        for prefix in [
            &b"<!doctype html><svg onload='void 0'>"[..],
            &b"<svg/>"[..],
            &b"%PDF-1.7"[..],
            &b"GIF89a"[..],
            &b"\x00\x00\x00\x1cftypqt  "[..],
            &b"RIFF\x24\x00\x00\x00AVI "[..],
        ] {
            assert_eq!(SafeType::for_prefix(prefix), None);
        }
    }
}
