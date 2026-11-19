use grammers_mtsender::InvocationError;
use grammers_session::Session;
use grammers_tl_types::{self as tl, Deserializable};
use sha2::{Digest, Sha256};
use zeroize::Zeroize;

use super::{TelegramAccount, intake, problem};
use crate::{
    accounts::{
        model::Problem,
        transport::{HistoryError, MediaError},
    },
    capture::{Evidence, Input, MediaKind, State},
    media::{BlobDigest, CHUNK_BYTES, MediaSource, SourceChunk},
};

struct FileSource {
    data: FileData,
    length: Option<u64>,
    variant: BlobDigest,
}

enum FileData {
    Remote {
        location: tl::enums::InputFileLocation,
        dc: i32,
    },
    Cached(Vec<u8>),
    Web(tl::enums::InputWebFileLocation),
}

impl TelegramAccount {
    pub(super) async fn media_chunk(
        &self,
        target: &MediaSource,
        offset: u64,
        previous: Option<BlobDigest>,
    ) -> Result<SourceChunk, MediaError> {
        let original = self
            .feed
            .codec
            .open_locator(target, &target.locator)
            .ok()
            .and_then(|raw| describe(target, &raw).ok());
        if let Some(source) = original {
            match self.source_chunk(source, offset, previous).await {
                Ok(chunk) => return Ok(chunk),
                Err(MediaError::ReferenceExpired) => {}
                Err(error) => return Err(error),
            }
        }
        let locator = self.refresh_media(target).await?;
        let bytes = self
            .feed
            .codec
            .open_locator(target, &locator)
            .map_err(|_| MediaError::Inaccessible)?;
        let source = describe(target, &bytes)?;
        let mut result = self.source_chunk(source, offset, previous).await?;
        result.refreshed_locator = Some(locator);
        Ok(result)
    }

    async fn source_chunk(
        &self,
        source: FileSource,
        offset: u64,
        previous: Option<BlobDigest>,
    ) -> Result<SourceChunk, MediaError> {
        if previous.is_some_and(|variant| variant != source.variant)
            || source.length.is_some_and(|length| offset > length)
        {
            return Err(MediaError::Inaccessible);
        }
        let bytes = match source.data {
            FileData::Web(location) => self.web_file_chunk(location, offset, source.length).await?,
            FileData::Cached(bytes) => {
                let start = usize::try_from(offset).map_err(|_| MediaError::Integrity)?;
                let end = start.saturating_add(CHUNK_BYTES).min(bytes.len());
                bytes.get(start..end).ok_or(MediaError::Integrity)?.to_vec()
            }
            FileData::Remote { location, dc } => {
                if offset != 0 && source.length == Some(offset) {
                    return Err(MediaError::Integrity);
                }
                self.download_chunk(location, dc, offset).await?
            }
        };
        let end = offset
            .checked_add(bytes.len() as u64)
            .ok_or(MediaError::Integrity)?;
        let completed = source
            .length
            .map_or(bytes.len() < CHUNK_BYTES, |length| end == length);
        if bytes.len() > CHUNK_BYTES
            || source.length.is_some_and(|length| end > length)
            || (!completed && bytes.len() != CHUNK_BYTES)
        {
            return Err(MediaError::Integrity);
        }
        Ok(SourceChunk {
            bytes,
            completed,
            variant: source.variant,
            refreshed_locator: None,
        })
    }

    async fn download_chunk(
        &self,
        location: tl::enums::InputFileLocation,
        mut dc: i32,
        offset: u64,
    ) -> Result<Vec<u8>, MediaError> {
        if !offset.is_multiple_of(CHUNK_BYTES as u64) || dc <= 0 {
            return Err(MediaError::Integrity);
        }
        let request = tl::functions::upload::GetFile {
            precise: false,
            cdn_supported: false,
            location,
            offset: i64::try_from(offset).map_err(|_| MediaError::Integrity)?,
            limit: CHUNK_BYTES as i32,
        };
        let mut imported = false;
        for _ in 0..3 {
            match self.client.invoke_in_dc(dc, &request).await {
                Ok(tl::enums::upload::File::File(file)) => return Ok(file.bytes),
                Ok(tl::enums::upload::File::CdnRedirect(_)) => return Err(MediaError::Integrity),
                Err(InvocationError::Rpc(error)) if error.is("FILE_MIGRATE") => {
                    let target = error
                        .value
                        .and_then(|value| i32::try_from(value).ok())
                        .filter(|&target| target > 0 && target != dc)
                        .ok_or(MediaError::Integrity)?;
                    dc = target;
                    imported = false;
                }
                Err(error)
                    if error.is("AUTH_KEY_UNREGISTERED")
                        && !imported
                        && self
                            .session
                            .home_dc_id()
                            .ok()
                            .is_some_and(|home| home != dc) =>
                {
                    self.import_download_authorization(dc)
                        .await
                        .map_err(media_problem)?;
                    imported = true;
                }
                Err(error) => return Err(media_problem(error)),
            }
        }
        Err(MediaError::Temporary(Problem::ServiceUnavailable))
    }

    async fn web_file_chunk(
        &self,
        location: tl::enums::InputWebFileLocation,
        offset: u64,
        length: Option<u64>,
    ) -> Result<Vec<u8>, MediaError> {
        // Telegram supplies the thumbnail URL and capability. Only the Telegram
        // file DC receives them, through MTProto.
        let dc = *self
            .web_file_dc
            .get_or_try_init(|| async {
                let tl::enums::Config::Config(config) = self
                    .client
                    .invoke(&tl::functions::help::GetConfig {})
                    .await
                    .map_err(media_problem)?;
                if config.webfile_dc_id <= 0 {
                    return Err(MediaError::Integrity);
                }
                Ok(config.webfile_dc_id)
            })
            .await?;
        let request = tl::functions::upload::GetWebFile {
            location,
            offset: i32::try_from(offset).map_err(|_| MediaError::Integrity)?,
            limit: CHUNK_BYTES as i32,
        };
        let result = match self.client.invoke_in_dc(dc, &request).await {
            Err(error)
                if error.is("AUTH_KEY_UNREGISTERED")
                    && self
                        .session
                        .home_dc_id()
                        .ok()
                        .is_some_and(|home| home != dc) =>
            {
                self.import_download_authorization(dc)
                    .await
                    .map_err(media_problem)?;
                self.client.invoke_in_dc(dc, &request).await
            }
            other => other,
        };
        let tl::enums::upload::WebFile::File(file) = result.map_err(media_problem)?;
        if u64::try_from(file.size).ok() != length {
            return Err(MediaError::Integrity);
        }
        Ok(file.bytes)
    }

    async fn import_download_authorization(&self, dc: i32) -> Result<(), InvocationError> {
        let tl::enums::auth::ExportedAuthorization::Authorization(exported) = self
            .client
            .invoke(&tl::functions::auth::ExportAuthorization { dc_id: dc })
            .await?;
        let mut request = tl::functions::auth::ImportAuthorization {
            id: exported.id,
            bytes: exported.bytes,
        };
        let result = self.client.invoke_in_dc(dc, &request).await;
        request.bytes.zeroize();
        result.map(|_| ())
    }

    async fn refresh_media(&self, target: &MediaSource) -> Result<Vec<u8>, MediaError> {
        let peer = self
            .history_peer(target.peer)
            .await
            .map_err(|error| match error {
                HistoryError::Inaccessible => MediaError::Inaccessible,
                HistoryError::Temporary(problem) => MediaError::Temporary(problem),
            })?;
        let id = vec![
            tl::types::InputMessageId {
                id: target.message_id,
            }
            .into(),
        ];
        let result = match peer {
            tl::enums::InputPeer::Channel(channel) => {
                self.client
                    .invoke(&tl::functions::channels::GetMessages {
                        channel: tl::types::InputChannel {
                            channel_id: channel.channel_id,
                            access_hash: channel.access_hash,
                        }
                        .into(),
                        id,
                    })
                    .await
            }
            _ => {
                self.client
                    .invoke(&tl::functions::messages::GetMessages { id })
                    .await
            }
        }
        .map_err(media_problem)?;
        let messages = match result {
            tl::enums::messages::Messages::Messages(result) => result.messages,
            tl::enums::messages::Messages::Slice(result) => result.messages,
            tl::enums::messages::Messages::ChannelMessages(result) => result.messages,
            tl::enums::messages::Messages::NotModified(_) => return Err(MediaError::Inaccessible),
        };
        let raw = messages
            .into_iter()
            .find(|message| message.id() == target.message_id)
            .ok_or(MediaError::Inaccessible)?;
        let input = self
            .feed
            .codec
            .message(
                raw,
                Evidence::Unordered,
                Some(target.peer),
                &intake::Names::new(),
            )
            .map_err(|_| MediaError::Integrity)?;
        let Input::Message(message) = input else {
            return Err(MediaError::Inaccessible);
        };
        let State::Present { media, .. } = message.state else {
            return Err(MediaError::Inaccessible);
        };
        media
            .into_iter()
            .nth(target.ordinal)
            .filter(|item| {
                item.kind == target.kind
                    && item.source_id == Some(target.source_id)
                    && item.size
                        == target
                            .declared_length
                            .and_then(|value| i64::try_from(value).ok())
                    && item.filename == target.filename
                    && item.mime == target.mime
            })
            .and_then(|item| item.locator)
            .ok_or(MediaError::Inaccessible)
    }
}

fn describe(target: &MediaSource, bytes: &[u8]) -> Result<FileSource, MediaError> {
    match target.kind {
        MediaKind::Document => {
            let Ok(tl::enums::Document::Document(doc)) = tl::enums::Document::from_bytes(bytes)
            else {
                return Err(MediaError::Integrity);
            };
            let length = u64::try_from(doc.size).map_err(|_| MediaError::Integrity)?;
            if doc.id != target.source_id
                || target.declared_length != Some(length)
                || target.mime.as_deref() != Some(&doc.mime_type)
            {
                return Err(MediaError::Inaccessible);
            }
            let variant = file_variant(target, Some(length), "")?;
            Ok(FileSource {
                data: FileData::Remote {
                    location: tl::types::InputDocumentFileLocation {
                        id: doc.id,
                        access_hash: doc.access_hash,
                        file_reference: doc.file_reference,
                        thumb_size: String::new(),
                    }
                    .into(),
                    dc: doc.dc_id,
                },
                length: Some(length),
                variant,
            })
        }
        MediaKind::Photo => {
            let Ok(tl::enums::Photo::Photo(photo)) = tl::enums::Photo::from_bytes(bytes) else {
                return Err(MediaError::Integrity);
            };
            if photo.id != target.source_id {
                return Err(MediaError::Inaccessible);
            }
            photo_source(target, photo)
        }
        MediaKind::Other => {
            let Ok(tl::enums::WebDocument::Document(document)) =
                tl::enums::WebDocument::from_bytes(bytes)
            else {
                return Err(MediaError::Inaccessible);
            };
            let (id, fingerprint) =
                intake::web_document_identity(&document).map_err(|_| MediaError::Integrity)?;
            let length = u64::try_from(document.size).map_err(|_| MediaError::Integrity)?;
            if id != target.source_id
                || target.declared_length != Some(length)
                || target.mime.as_deref() != Some(&document.mime_type)
                || target.filename != intake::document_filename(&document.attributes)
            {
                return Err(MediaError::Inaccessible);
            }
            Ok(FileSource {
                data: FileData::Web(
                    tl::types::InputWebFileLocation {
                        url: document.url,
                        access_hash: document.access_hash,
                    }
                    .into(),
                ),
                length: Some(length),
                variant: BlobDigest(fingerprint),
            })
        }
    }
}

struct Rendition {
    pixels: i64,
    name: String,
    length: Option<u64>,
    cached: Option<Vec<u8>>,
}

fn photo_source(target: &MediaSource, photo: tl::types::Photo) -> Result<FileSource, MediaError> {
    let largest = photo
        .sizes
        .into_iter()
        .filter_map(|size| {
            let (width, height, name, length, cached) = match size {
                tl::enums::PhotoSize::Size(size) => (
                    size.w,
                    size.h,
                    size.r#type,
                    u64::try_from(size.size).ok().filter(|&size| size > 0),
                    None,
                ),
                tl::enums::PhotoSize::Progressive(size) => (
                    size.w,
                    size.h,
                    size.r#type,
                    size.sizes
                        .into_iter()
                        .filter_map(|length| u64::try_from(length).ok().filter(|&size| size > 0))
                        .max(),
                    None,
                ),
                tl::enums::PhotoSize::PhotoCachedSize(size) => (
                    size.w,
                    size.h,
                    size.r#type,
                    Some(size.bytes.len() as u64),
                    Some(size.bytes),
                ),
                _ => return None,
            };
            (width > 0 && height > 0 && length != Some(0) && !name.is_empty()).then_some(
                Rendition {
                    pixels: i64::from(width) * i64::from(height),
                    name,
                    length,
                    cached,
                },
            )
        })
        .max_by(|a, b| (a.pixels, a.length, &a.name).cmp(&(b.pixels, b.length, &b.name)))
        .ok_or(MediaError::Inaccessible)?;
    let variant = file_variant(target, largest.length, &largest.name)?;
    let data = match largest.cached {
        Some(bytes) => FileData::Cached(bytes),
        None => FileData::Remote {
            location: tl::types::InputPhotoFileLocation {
                id: photo.id,
                access_hash: photo.access_hash,
                file_reference: photo.file_reference,
                thumb_size: largest.name,
            }
            .into(),
            dc: photo.dc_id,
        },
    };
    Ok(FileSource {
        data,
        length: largest.length,
        variant,
    })
}

fn file_variant(
    target: &MediaSource,
    length: Option<u64>,
    rendition: &str,
) -> Result<BlobDigest, MediaError> {
    let bytes = serde_json::to_vec(&(
        target.kind as i64,
        target.source_id,
        length,
        rendition,
        &target.mime,
        &target.filename,
    ))
    .map_err(|_| MediaError::Integrity)?;
    Ok(BlobDigest(Sha256::digest(bytes).into()))
}

fn media_problem(error: InvocationError) -> MediaError {
    if [
        "FILE_REFERENCE_EXPIRED",
        "FILE_REFERENCE_INVALID",
        "FILEREF_UPGRADE_NEEDED",
    ]
    .into_iter()
    .any(|name| error.is(name))
    {
        MediaError::ReferenceExpired
    } else if [
        "CHANNEL_PRIVATE",
        "PEER_ID_INVALID",
        "MESSAGE_ID_INVALID",
        "LOCATION_INVALID",
    ]
    .into_iter()
    .any(|name| error.is(name))
    {
        MediaError::Inaccessible
    } else {
        MediaError::Temporary(problem(error))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        media::MediaId,
        policy::{PeerKey, PeerKind},
    };
    use grammers_tl_types::Serializable;

    #[test]
    fn a_file_reference_refresh_keeps_the_same_descriptor_and_rejects_a_replacement() {
        let target = MediaSource {
            id: MediaId(1),
            peer: PeerKey {
                kind: PeerKind::Group,
                id: 75,
            },
            message_id: 11,
            ordinal: 0,
            kind: MediaKind::Document,
            source_id: 23,
            declared_length: Some(1_024),
            locator: Vec::new(),
            mime: Some("application/octet-stream".into()),
            filename: Some("fixture.bin".into()),
        };
        let original = tl::types::Document {
            id: 23,
            access_hash: 9,
            file_reference: vec![11],
            date: 120,
            dc_id: 2,
            mime_type: "application/octet-stream".into(),
            size: 1_024,
            thumbs: None,
            video_thumbs: None,
            attributes: vec![
                tl::types::DocumentAttributeFilename {
                    file_name: "fixture.bin".into(),
                }
                .into(),
            ],
        };
        let describe_document = |doc: tl::types::Document| {
            let encoded: tl::enums::Document = doc.into();
            describe(&target, &encoded.to_bytes())
        };
        let first = describe_document(original.clone()).ok().unwrap();
        let changed_capability = tl::types::Document {
            file_reference: vec![12, 81],
            access_hash: 12,
            dc_id: 3,
            ..original.clone()
        };
        let refreshed = describe_document(changed_capability).ok().unwrap();
        assert_eq!(first.variant, refreshed.variant);
        assert!(matches!(
            describe_document(tl::types::Document {
                id: 24,
                ..original.clone()
            }),
            Err(MediaError::Inaccessible)
        ));
        assert!(matches!(
            describe_document(tl::types::Document {
                size: 2_048,
                ..original
            }),
            Err(MediaError::Inaccessible)
        ));
    }
}
