use std::{collections::HashMap, io};

use grammers_session::{
    types::{PeerId, PeerInfo},
    updates::{MessageBox, State as UpdateState},
};
use grammers_tl_types::{self as tl, Serializable};
use sha2::{Digest, Sha256};

use crate::{
    capture::{Evidence, Input, Media, MediaKind, Message, Position, Sender, State},
    policy::{PeerKey, PeerKind},
};

use super::super::credentials::{Credentials, SecretIdentity};

pub(super) struct IntakeCodec {
    credentials: Credentials,
    workspace: i64,
    account: i64,
    generation: i64,
}

impl IntakeCodec {
    pub(super) fn new(credentials: Credentials, identity: &SecretIdentity) -> io::Result<Self> {
        let SecretIdentity::Session {
            workspace,
            account,
            generation,
            ..
        } = identity
        else {
            return Err(io::ErrorKind::InvalidInput.into());
        };
        Ok(Self {
            credentials,
            workspace: *workspace,
            account: *account,
            generation: *generation,
        })
    }

    pub(super) fn seal_peers(&self, peers: &[PeerInfo]) -> io::Result<Vec<u8>> {
        self.credentials.seal(
            &SecretIdentity::CapturePeers {
                workspace: self.workspace,
                account: self.account,
                generation: self.generation,
            },
            &peers,
        )
    }

    pub(super) fn open_peers(&self, encrypted: &mut [u8]) -> io::Result<Vec<PeerInfo>> {
        if encrypted.is_empty() {
            return Ok(Vec::new());
        }
        self.credentials.unseal(
            &SecretIdentity::CapturePeers {
                workspace: self.workspace,
                account: self.account,
                generation: self.generation,
            },
            encrypted,
        )
    }

    pub(super) fn inputs(
        &self,
        updates: Vec<(tl::enums::Update, UpdateState)>,
        peers: &Names,
    ) -> io::Result<Vec<Input>> {
        let mut inputs = Vec::with_capacity(updates.len());
        use tl::enums::Update;
        for (update, state) in updates {
            match update {
                Update::NewMessage(x) => inputs.push(self.message(
                    x.message,
                    confirmed(&state, x.pts, x.pts_count),
                    None,
                    peers,
                )?),
                Update::EditMessage(x) => inputs.push(self.message(
                    x.message,
                    confirmed(&state, x.pts, x.pts_count),
                    None,
                    peers,
                )?),
                Update::NewChannelMessage(x) => inputs.push(self.message(
                    x.message,
                    confirmed(&state, x.pts, x.pts_count),
                    None,
                    peers,
                )?),
                Update::EditChannelMessage(x) => inputs.push(self.message(
                    x.message,
                    confirmed(&state, x.pts, x.pts_count),
                    None,
                    peers,
                )?),
                Update::DeleteChannelMessages(x)
                    if x.channel_id > 0
                        && !x.messages.is_empty()
                        && x.messages.iter().all(|&id| id > 0) =>
                {
                    let peer = PeerKey {
                        kind: PeerKind::Channel,
                        id: x.channel_id,
                    };
                    let position = confirmed(&state, x.pts, x.pts_count);
                    for id in x.messages {
                        inputs.push(Input::Message(Message {
                            peer,
                            id,
                            evidence: position,
                            identity: vec![1],
                            state: State::Deleted,
                        }));
                    }
                }
                ambiguous @ (Update::DeleteMessages(_) | Update::DeleteChannelMessages(_)) => {
                    inputs.push(self.unresolved(None, None, &ambiguous)?);
                }
                _ => inputs.push(Input::OutsideMessageArchive),
            }
        }
        Ok(inputs)
    }

    pub(super) fn message(
        &self,
        raw: tl::enums::Message,
        evidence: Evidence,
        requested: Option<PeerKey>,
        names: &Names,
    ) -> io::Result<Input> {
        let id = raw.id();
        let key = match &raw {
            tl::enums::Message::Message(m) => peer_key(&m.peer_id),
            tl::enums::Message::Service(m) => peer_key(&m.peer_id),
            tl::enums::Message::Empty(m) => m.peer_id.as_ref().and_then(peer_key),
        };
        let Some(peer) = key.filter(|key| requested.is_none_or(|expected| expected == *key)) else {
            return self.unresolved(requested, Some(id), &raw);
        };
        if id <= 0 {
            return self.unresolved(Some(peer), None, &raw);
        }

        let tl::enums::Message::Message(raw) = raw else {
            return self.unresolved(Some(peer), Some(id), &raw);
        };
        let sender = raw.from_id.as_ref().and_then(peer_key).map(|peer| Sender {
            peer,
            display: names.get(&peer).cloned(),
        });
        let mut media = Vec::new();
        let mut content = Vec::new();
        if let Some(media_input) = raw.media {
            self.attachments(peer, id, media_input, &mut media, &mut content, 0)?;
        }
        let sent_at = source_time(raw.date);
        let edited_at = raw.edit_date.and_then(source_time);
        let reply_to = match &raw.reply_to {
            Some(tl::enums::MessageReplyHeader::Header(reply))
                if reply
                    .reply_to_peer_id
                    .as_ref()
                    .is_none_or(|origin| peer_key(origin) == Some(peer)) =>
            {
                reply.reply_to_msg_id.filter(|&id| id > 0)
            }
            _ => None,
        };
        let entity_markup = raw.entities.map(|entities| entities.to_bytes());
        let identity = serde_json::to_vec(&(
            &raw.message,
            sent_at,
            edited_at,
            sender.as_ref().map(|s| (s.peer.kind as i64, s.peer.id)),
            entity_markup,
            content,
        ))
        .map_err(io::Error::other)?;

        Ok(Input::Message(Message {
            peer,
            id,
            evidence,
            identity: Sha256::digest(identity).to_vec(),
            state: State::Present {
                text: raw.message,
                sent_at,
                edited_at,
                outgoing: Some(raw.out),
                reply_to,
                sender,
                media,
            },
        }))
    }

    fn unresolved(
        &self,
        peer: Option<PeerKey>,
        id: Option<i32>,
        raw: &impl Serializable,
    ) -> io::Result<Input> {
        let evidence = self.credentials.seal(
            &SecretIdentity::CaptureEvidence {
                workspace: self.workspace,
                account: self.account,
            },
            &raw.to_bytes(),
        )?;
        Ok(Input::Unresolved {
            peer,
            message_id: id.filter(|id| *id > 0),
            evidence,
        })
    }

    fn attachments(
        &self,
        peer: PeerKey,
        id: i32,
        input: tl::enums::MessageMedia,
        media: &mut Vec<Media>,
        content: &mut Vec<Vec<u8>>,
        depth: u8,
    ) -> io::Result<()> {
        use tl::enums::MessageMedia;
        if depth >= 12 {
            return self.non_file(&input, media, content);
        }
        match input {
            MessageMedia::Empty => {}
            MessageMedia::Photo(x) => {
                self.photo(peer, id, x.photo, media, content)?;
                if x.live_photo {
                    self.document(peer, id, x.video, media, content)?;
                }
            }
            MessageMedia::Document(x) => {
                self.document(peer, id, x.document, media, content)?;
                for alternate in x.alt_documents.into_iter().flatten() {
                    self.document(peer, id, Some(alternate), media, content)?;
                }
                if x.video_cover.is_some() {
                    self.photo(peer, id, x.video_cover, media, content)?;
                }
            }
            MessageMedia::WebPage(x) => {
                if let tl::enums::WebPage::Page(page) = x.webpage {
                    if page.photo.is_some() {
                        self.photo(peer, id, page.photo, media, content)?;
                    }
                    if page.document.is_some() {
                        self.document(peer, id, page.document, media, content)?;
                    }
                }
            }
            MessageMedia::Game(x) => {
                let tl::enums::Game::Game(game) = x.game;
                self.photo(peer, id, Some(game.photo), media, content)?;
                if game.document.is_some() {
                    self.document(peer, id, game.document, media, content)?;
                }
            }
            MessageMedia::PaidMedia(x) => {
                for item in x.extended_media {
                    match item {
                        tl::enums::MessageExtendedMedia::Media(item) => {
                            self.attachments(peer, id, item.media, media, content, depth + 1)?;
                        }
                        preview @ tl::enums::MessageExtendedMedia::Preview(_) => {
                            self.non_file(&preview, media, content)?;
                        }
                    }
                }
            }
            MessageMedia::Invoice(mut invoice) => {
                let attached = invoice.extended_media.take();
                let proxy_photo = match invoice.photo.take() {
                    Some(tl::enums::WebDocument::Document(photo)) => Some(photo),
                    other => {
                        invoice.photo = other;
                        None
                    }
                };
                self.non_file(&*invoice, media, content)?;
                if let Some(photo) = proxy_photo {
                    self.telegram_web_document(peer, id, photo, media, content)?;
                }
                match attached {
                    Some(tl::enums::MessageExtendedMedia::Media(item)) => {
                        self.attachments(peer, id, item.media, media, content, depth + 1)?;
                    }
                    Some(preview) => self.non_file(&preview, media, content)?,
                    None => {}
                }
            }
            MessageMedia::Story(mut story) => {
                let referenced = story.story.take();
                self.non_file(&*story, media, content)?;
                if let Some(tl::enums::StoryItem::Item(item)) = referenced {
                    self.attachments(peer, id, item.media, media, content, depth + 1)?;
                }
            }
            other => self.non_file(&other, media, content)?,
        }
        Ok(())
    }

    fn telegram_web_document(
        &self,
        peer: PeerKey,
        message: i32,
        document: tl::types::WebDocument,
        media: &mut Vec<Media>,
        content: &mut Vec<Vec<u8>>,
    ) -> io::Result<()> {
        if document.size < 0 || document.url.is_empty() {
            return Ok(());
        }
        let (source_id, fingerprint) = web_document_identity(&document)?;
        let size = i64::from(document.size);
        let filename = document_filename(&document.attributes);
        let mime = document.mime_type.clone();
        let descriptor: tl::enums::WebDocument = document.into();
        let locator = self.locator(MediaKind::Other, peer, message, source_id, &descriptor)?;
        content.push(fingerprint.to_vec());
        media.push(Media {
            kind: MediaKind::Other,
            source_id: Some(source_id),
            mime: Some(mime),
            filename,
            size: Some(size),
            locator: Some(locator),
            metadata: None,
        });
        Ok(())
    }

    fn non_file(
        &self,
        source: &impl Serializable,
        media: &mut Vec<Media>,
        content: &mut Vec<Vec<u8>>,
    ) -> io::Result<()> {
        let raw = source.to_bytes();
        content.push(Sha256::digest(&raw).to_vec());
        let metadata = self.credentials.seal(
            &SecretIdentity::CaptureEvidence {
                workspace: self.workspace,
                account: self.account,
            },
            &raw,
        )?;
        media.push(Media {
            metadata: Some(metadata),
            ..unavailable(MediaKind::Other)
        });
        Ok(())
    }

    fn photo(
        &self,
        peer: PeerKey,
        message: i32,
        input: Option<tl::enums::Photo>,
        media: &mut Vec<Media>,
        content: &mut Vec<Vec<u8>>,
    ) -> io::Result<()> {
        let Some(tl::enums::Photo::Photo(photo)) = input.filter(|p| p.id() > 0) else {
            media.push(unavailable(MediaKind::Photo));
            return Ok(());
        };
        content.push([&[MediaKind::Photo as u8][..], &photo.id.to_le_bytes()].concat());
        let source_id = photo.id;
        let descriptor: tl::enums::Photo = photo.into();
        let locator = self.locator(MediaKind::Photo, peer, message, source_id, &descriptor)?;
        media.push(Media {
            kind: MediaKind::Photo,
            source_id: Some(source_id),
            mime: None,
            filename: None,
            size: None,
            locator: Some(locator),
            metadata: None,
        });
        Ok(())
    }

    fn document(
        &self,
        peer: PeerKey,
        message: i32,
        input: Option<tl::enums::Document>,
        media: &mut Vec<Media>,
        content: &mut Vec<Vec<u8>>,
    ) -> io::Result<()> {
        let Some(tl::enums::Document::Document(document)) = input.filter(|p| p.id() > 0) else {
            media.push(unavailable(MediaKind::Document));
            return Ok(());
        };
        let filename = document_filename(&document.attributes);
        let source_id = document.id;
        let mime = document.mime_type.clone();
        let size = (document.size >= 0).then_some(document.size);
        let fingerprint = serde_json::to_vec(&(
            MediaKind::Document as i64,
            source_id,
            &filename,
            &mime,
            size,
        ))
        .map_err(io::Error::other)?;
        let descriptor: tl::enums::Document = document.into();
        let locator = self.locator(MediaKind::Document, peer, message, source_id, &descriptor)?;
        content.push(fingerprint);
        media.push(Media {
            kind: MediaKind::Document,
            source_id: Some(source_id),
            mime: Some(mime),
            filename,
            size,
            locator: Some(locator),
            metadata: None,
        });
        Ok(())
    }

    pub(super) fn open_locator(
        &self,
        target: &crate::media::MediaSource,
        sealed: &[u8],
    ) -> io::Result<Vec<u8>> {
        self.credentials.unseal(
            &SecretIdentity::MediaLocator {
                workspace: self.workspace,
                account: self.account,
                peer_kind: target.peer.kind as i64,
                peer_id: target.peer.id,
                message_id: target.message_id,
                source_id: target.source_id,
                media_kind: target.kind as i64,
            },
            &mut sealed.to_vec(),
        )
    }

    fn locator(
        &self,
        kind: MediaKind,
        peer: PeerKey,
        message: i32,
        source: i64,
        descriptor: &impl Serializable,
    ) -> io::Result<Vec<u8>> {
        self.credentials.seal(
            &SecretIdentity::MediaLocator {
                workspace: self.workspace,
                account: self.account,
                peer_kind: peer.kind as i64,
                peer_id: peer.id,
                message_id: message,
                source_id: source,
                media_kind: kind as i64,
            },
            &descriptor.to_bytes(),
        )
    }
}

pub(super) fn document_filename(attributes: &[tl::enums::DocumentAttribute]) -> Option<String> {
    attributes.iter().find_map(|item| match item {
        tl::enums::DocumentAttribute::Filename(name) => Some(name.file_name.clone()),
        _ => None,
    })
}

pub(super) fn web_document_identity(
    document: &tl::types::WebDocument,
) -> io::Result<(i64, [u8; 32])> {
    let descriptor = serde_json::to_vec(&(
        &document.url,
        document.size,
        &document.mime_type,
        document_filename(&document.attributes),
    ))
    .map_err(io::Error::other)?;
    let fingerprint: [u8; 32] = Sha256::digest(descriptor).into();
    let mut prefix = [0; 8];
    prefix.copy_from_slice(&fingerprint[..8]);
    let source_id = (i64::from_le_bytes(prefix) & i64::MAX).max(1);
    Ok((source_id, fingerprint))
}

fn unavailable(kind: MediaKind) -> Media {
    Media {
        kind,
        source_id: None,
        mime: None,
        filename: None,
        size: None,
        locator: None,
        metadata: None,
    }
}

fn source_time(raw: i32) -> Option<i64> {
    (raw > 0).then_some(i64::from(raw))
}

fn confirmed(state: &UpdateState, pts: i32, count: i32) -> Evidence {
    if count <= 0 || pts <= 0 {
        return Evidence::Unordered;
    }
    match state.message_box {
        Some(MessageBox::Common { pts: anchor }) if anchor == pts => {
            Evidence::Transition(Position::Common(pts))
        }
        Some(MessageBox::Channel {
            channel_id,
            pts: anchor,
        }) if anchor == pts => Evidence::Transition(Position::Channel {
            id: channel_id,
            pts,
        }),
        _ => Evidence::Unordered,
    }
}

pub(super) type Names = HashMap<PeerKey, String>;

pub(super) fn names(users: &[tl::enums::User], chats: &[tl::enums::Chat]) -> Names {
    let mut result = Names::new();
    for user in users {
        if let tl::enums::User::User(user) = user {
            let name = [user.first_name.as_deref(), user.last_name.as_deref()]
                .into_iter()
                .flatten()
                .filter(|part| !part.trim().is_empty())
                .collect::<Vec<_>>()
                .join(" ");
            if user.id > 0 && !name.is_empty() {
                result.insert(
                    PeerKey {
                        kind: PeerKind::Person,
                        id: user.id,
                    },
                    name,
                );
            }
        }
    }
    for chat in chats {
        let (kind, id, name) = match chat {
            tl::enums::Chat::Chat(x) => (PeerKind::Group, x.id, &x.title),
            tl::enums::Chat::Channel(x) => (PeerKind::Channel, x.id, &x.title),
            _ => continue,
        };
        if id > 0 && !name.trim().is_empty() {
            result.insert(PeerKey { kind, id }, name.clone());
        }
    }
    result
}

pub(super) fn peer_key(peer: &tl::enums::Peer) -> Option<PeerKey> {
    let (kind, id) = match peer {
        tl::enums::Peer::User(x) => (PeerKind::Person, x.user_id),
        tl::enums::Peer::Chat(x) => (PeerKind::Group, x.chat_id),
        tl::enums::Peer::Channel(x) => (PeerKind::Channel, x.channel_id),
    };
    (id > 0).then_some(PeerKey { kind, id })
}

pub(super) fn peer_id(key: PeerKey) -> Option<PeerId> {
    match key.kind {
        PeerKind::Person => PeerId::user(key.id),
        PeerKind::Group => PeerId::chat(key.id),
        PeerKind::Channel => PeerId::channel(key.id),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use grammers_tl_types::Deserializable;

    fn codec(credentials: Credentials, account: i64) -> IntakeCodec {
        IntakeCodec::new(
            credentials,
            &SecretIdentity::Session {
                workspace: 1,
                account,
                generation: 1,
                registration: "13".repeat(16),
                attempt: "14".repeat(16),
            },
        )
        .unwrap()
    }

    fn text_with_document(file_reference: Vec<u8>) -> tl::enums::Message {
        let mut packet = Vec::new();
        let mut writer = |bytes: &[u8]| packet.extend_from_slice(bytes);
        0_u32.serialize(&mut writer);
        0_u32.serialize(&mut writer);
        123_i32.serialize(&mut writer);
        let peer: tl::enums::Peer = tl::types::PeerChat { chat_id: 7 }.into();
        peer.serialize(&mut writer);
        0_i32.serialize(&mut writer);
        "Synthetic attachment".to_string().serialize(&mut writer);
        let mut message = tl::types::Message::from_bytes(&packet).unwrap();
        let document = tl::types::Document {
            id: 91,
            access_hash: 19,
            file_reference,
            date: 15,
            mime_type: "text/plain".into(),
            size: 81,
            thumbs: None,
            video_thumbs: None,
            dc_id: 2,
            attributes: vec![
                tl::types::DocumentAttributeFilename {
                    file_name: "sample.txt".into(),
                }
                .into(),
            ],
        };
        message.media = Some(
            tl::types::MessageMediaDocument {
                nopremium: false,
                spoiler: false,
                video: false,
                round: false,
                voice: false,
                document: Some(document.into()),
                alt_documents: None,
                video_cover: None,
                video_timestamp: None,
                ttl_seconds: None,
            }
            .into(),
        );
        message.into()
    }

    #[test]
    fn refreshable_file_reference_does_not_change_the_captured_revision() {
        let directory = tempfile::tempdir().unwrap();
        let credentials = Credentials::new(directory.path().into(), "a1".repeat(16)).unwrap();
        let pine = codec(credentials.clone(), 1);
        let cedar = codec(credentials.clone(), 2);
        let names = Names::new();
        let extract = |bytes| {
            let input = pine
                .message(text_with_document(bytes), Evidence::Unordered, None, &names)
                .unwrap();
            let Input::Message(message) = input else {
                panic!("expected a message")
            };
            let State::Present {
                sent_at,
                sender,
                mut media,
                ..
            } = message.state
            else {
                panic!("expected original media")
            };
            assert_eq!(sent_at, None);
            assert_eq!(sender, None);
            let media = media.pop().unwrap();
            assert_eq!(media.kind, MediaKind::Document);
            assert_eq!(media.source_id, Some(91));
            assert_eq!(media.size, Some(81));
            assert_eq!(media.filename.as_deref(), Some("sample.txt"));
            (message.identity, media.locator.unwrap())
        };
        let (first, mut locator) = extract(vec![113, 119, 120]);
        let (refreshed, _) = extract(vec![107, 108, 109]);
        assert_eq!(first, refreshed);
        let scope = SecretIdentity::MediaLocator {
            workspace: 1,
            account: 1,
            peer_kind: PeerKind::Group as i64,
            peer_id: 7,
            message_id: 123,
            source_id: 91,
            media_kind: MediaKind::Document as i64,
        };
        let bytes: Vec<u8> = credentials.unseal(&scope, &mut locator).unwrap();
        let tl::enums::Document::Document(saved) = tl::enums::Document::from_bytes(&bytes).unwrap()
        else {
            panic!("expected a pinned TL document");
        };
        assert_eq!(saved.file_reference, [113, 119, 120]);

        let mut sealed = pine.seal_peers(&[PeerInfo::Chat { id: 7 }]).unwrap();
        assert!(cedar.open_peers(&mut sealed).is_err());
        assert_eq!(
            pine.open_peers(&mut sealed).unwrap(),
            [PeerInfo::Chat { id: 7 }]
        );
    }

    #[test]
    fn an_account_wide_deletion_keeps_encrypted_unresolved_evidence() {
        let directory = tempfile::tempdir().unwrap();
        let credentials = Credentials::new(directory.path().into(), "a1".repeat(16)).unwrap();
        let pine = codec(credentials.clone(), 1);
        let raw = tl::types::UpdateDeleteMessages {
            messages: vec![123],
            pts: 25,
            pts_count: 1,
        };
        let position = UpdateState {
            date: 105,
            seq: 0,
            message_box: Some(MessageBox::Common { pts: 25 }),
        };
        let mut inputs = pine
            .inputs(vec![(raw.into(), position)], &Names::new())
            .unwrap();
        let Input::Unresolved {
            peer: None,
            mut evidence,
            ..
        } = inputs.pop().unwrap()
        else {
            panic!("an account-wide deletion has no proven chat")
        };
        let bytes: Vec<u8> = credentials
            .unseal(
                &SecretIdentity::CaptureEvidence {
                    workspace: 1,
                    account: 1,
                },
                &mut evidence,
            )
            .unwrap();
        assert!(matches!(
            tl::enums::Update::from_bytes(&bytes).unwrap(),
            tl::enums::Update::DeleteMessages(update) if update.messages == [123]
        ));
    }
}
