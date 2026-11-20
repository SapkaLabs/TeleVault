use std::{
    io,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    time::Duration,
};

use grammers_session::{
    Session,
    types::{PeerId, PeerInfo},
};
use zeroize::Zeroizing;

use super::{
    credentials::{Credentials, SecretIdentity},
    model::{CodePrompt, Delivery, Problem, Registration, now},
    session::ProtectedSession,
    transport::{Ownership, RemoteResult, Reply, Request, Transport, TransportFactory},
};

pub struct FixtureTelegram;

struct FixtureAccount {
    id: i64,
    storage: Credentials,
    challenge: SecretIdentity,
    session: ProtectedSession,
    failed_revocation: AtomicBool,
}

impl TransportFactory for FixtureTelegram {
    fn supports_capture(&self) -> bool {
        std::env::var_os("TV_W2_CAPTURE").is_some_and(|enabled| enabled == "1")
    }

    fn mount(
        &self,
        storage: Credentials,
        ownership: Ownership,
        _registration: Registration,
        create: bool,
    ) -> io::Result<Arc<dyn Transport>> {
        let SecretIdentity::Session { account, .. } = &ownership.session else {
            return Err(io::ErrorKind::InvalidInput.into());
        };
        let id = *account;
        let session = ProtectedSession::mount(storage.clone(), ownership.session, create)?;
        Ok(Arc::new(FixtureAccount {
            id,
            storage,
            session,
            challenge: ownership.challenge,
            failed_revocation: AtomicBool::new(false),
        }))
    }
}

impl FixtureAccount {
    async fn authorize(&self) -> Result<Reply, Problem> {
        let id = 10_000 + self.id;
        let mut option = self
            .session
            .dc_option(2)
            .ok()
            .flatten()
            .ok_or(Problem::ServiceUnavailable)?;
        option.auth_key = Some([0x4d; 256]);
        self.session
            .set_dc_option(&option)
            .await
            .map_err(|_| Problem::ServiceUnavailable)?;
        self.session
            .cache_peer(PeerInfo::User {
                id,
                auth: None,
                is_self: Some(true),
                bot: Some(false),
            })
            .await
            .map_err(|_| Problem::ServiceUnavailable)?;
        Ok(Reply::Authorized(id))
    }
}

fn fixture_media() -> Vec<crate::capture::Media> {
    use crate::capture::{Media, MediaKind};
    if std::env::var_os("TV_W2_MEDIA").is_none_or(|enabled| enabled != "1") {
        return Vec::new();
    }
    [
        (81, "track.wav", "audio/wav", fixture_length(81).unwrap()),
        (
            82,
            "..\\synthetic\r\n.html",
            "image/jpeg",
            fixture_length(82).unwrap(),
        ),
    ]
    .into_iter()
    .map(|(id, filename, mime, length)| Media {
        kind: MediaKind::Document,
        source_id: Some(id),
        mime: Some(mime.into()),
        filename: Some(filename.into()),
        size: Some(length as i64),
        locator: Some(vec![25, 31]),
        metadata: None,
    })
    .collect()
}

fn fixture_length(source: i64) -> Option<usize> {
    match source {
        81 => Some(2 * crate::media::CHUNK_BYTES + 8_192),
        82 => Some(16 * 1024 * 1024 + 167),
        _ => None,
    }
}

fn fixture_bytes(source: i64, offset: usize, end: usize, length: usize) -> Vec<u8> {
    if source == 81 {
        let mut header = [0; 44];
        header[..4].copy_from_slice(b"RIFF");
        header[4..8].copy_from_slice(&((length as u32) - 8).to_le_bytes());
        header[8..16].copy_from_slice(b"WAVEfmt ");
        header[16..20].copy_from_slice(&16_u32.to_le_bytes());
        header[20..22].copy_from_slice(&1_u16.to_le_bytes());
        header[22..24].copy_from_slice(&1_u16.to_le_bytes());
        header[24..28].copy_from_slice(&8_000_u32.to_le_bytes());
        header[28..32].copy_from_slice(&16_000_u32.to_le_bytes());
        header[32..34].copy_from_slice(&2_u16.to_le_bytes());
        header[34..36].copy_from_slice(&16_u16.to_le_bytes());
        header[36..40].copy_from_slice(b"data");
        header[40..44].copy_from_slice(&((length as u32) - 44).to_le_bytes());
        (offset..end)
            .map(|index| header.get(index).copied().unwrap_or(0))
            .collect()
    } else {
        let prefix = b"<!doctype html><script>window.fixtureAttachmentExecuted = true;</script>";
        (offset..end)
            .map(|index| prefix.get(index).copied().unwrap_or(b'x'))
            .collect()
    }
}

impl Transport for FixtureAccount {
    fn media<'a>(
        &'a self,
        target: &'a crate::media::MediaSource,
        offset: u64,
        variant: Option<crate::media::BlobDigest>,
    ) -> super::transport::MediaResult<'a> {
        use super::transport::MediaError;
        use crate::media::{BlobDigest, CHUNK_BYTES, SourceChunk};

        Box::pin(async move {
            let length = fixture_length(target.source_id).ok_or(MediaError::Inaccessible)?;
            let offset = usize::try_from(offset).map_err(|_| MediaError::Integrity)?;
            if offset > length || target.declared_length != Some(length as u64) {
                return Err(MediaError::Integrity);
            }
            let fixture_variant = BlobDigest([target.source_id as u8; 32]);
            if variant.is_some_and(|prior| prior != fixture_variant) {
                return Err(MediaError::Inaccessible);
            }
            if target.source_id == 82
                && offset >= 4 * CHUNK_BYTES
                && let Some(release) = std::env::var_os("TV_W2_MEDIA_RELEASE")
            {
                let release = std::path::PathBuf::from(release);
                while !release
                    .try_exists()
                    .map_err(|_| MediaError::Temporary(Problem::ServiceUnavailable))?
                {
                    tokio::time::sleep(Duration::from_millis(25)).await;
                }
            }
            let end = offset.saturating_add(CHUNK_BYTES).min(length);
            Ok(SourceChunk {
                bytes: fixture_bytes(target.source_id, offset, end, length),
                completed: end == length,
                variant: fixture_variant,
                refreshed_locator: None,
            })
        })
    }

    fn capture(
        &self,
        archive: crate::archive::Archive,
        authority: crate::capture::LiveAuthority,
        resume: crate::capture::Resume,
    ) -> super::transport::CaptureResult<'_> {
        use crate::capture::{
            ConnectionState, Coverage, Evidence, Input, LiveBatch, Message, Position, State,
        };
        use crate::policy::{PeerKey, PeerKind};

        Box::pin(async move {
            let peer = PeerKey {
                kind: PeerKind::Group,
                id: 1,
            };
            let text = format!("Live fixture text for account {}", self.id);
            let reader = std::env::var_os("TV_W2_READER").is_some_and(|value| value == "1");
            let mut items = vec![
                Input::Message(Message {
                    peer,
                    id: 123,
                    evidence: Evidence::Transition(Position::Common(6)),
                    identity: text.as_bytes().to_vec(),
                    state: State::Present {
                        text,
                        sent_at: None,
                        edited_at: None,
                        outgoing: None,
                        reply_to: None,
                        sender: None,
                        media: if reader { Vec::new() } else { fixture_media() },
                    },
                }),
                Input::Message(Message {
                    peer,
                    id: 124,
                    evidence: Evidence::Transition(Position::Common(7)),
                    identity: vec![1],
                    state: State::Deleted,
                }),
            ];
            if reader {
                for (pts, text) in [(8, "abc"), (9, "abc123"), (10, "abc")] {
                    let mut media = Vec::new();
                    if pts == 8 {
                        media.push(crate::capture::Media {
                            kind: crate::capture::MediaKind::Document,
                            source_id: Some(83),
                            mime: None,
                            filename: Some("older-original.txt".into()),
                            size: None,
                            locator: None,
                            metadata: None,
                        });
                    }
                    if pts == 10 {
                        media.extend(fixture_media().into_iter().take(1));
                    }
                    items.push(Input::Message(Message {
                        peer,
                        id: 125,
                        evidence: Evidence::Transition(Position::Common(pts)),
                        identity: text.as_bytes().to_vec(),
                        state: State::Present {
                            text: text.into(),
                            sent_at: Some(1_700_000_000),
                            edited_at: (pts > 8).then_some(1_700_000_000 + i64::from(pts)),
                            outgoing: Some(true),
                            reply_to: Some(123),
                            sender: None,
                            media,
                        },
                    }));
                }
                items.push(Input::Message(Message {
                    peer,
                    id: 125,
                    evidence: Evidence::Transition(Position::Common(11)),
                    identity: vec![1],
                    state: State::Deleted,
                }));
            }
            if resume.receipt == 0 {
                archive
                    .commit_live(LiveBatch {
                        authority: authority.clone(),
                        previous: 0,
                        delivery: [44; 16],
                        position: vec![if reader { 11 } else { 7 }],
                        protected_peers: Vec::new(),
                        coverage: Some(Coverage::Unverified),
                        inputs: items,
                        migrations: Vec::new(),
                    })
                    .await?;
            } else {
                archive
                    .report_live(authority, ConnectionState::Receiving, None)
                    .await?;
            }
            std::future::pending().await
        })
    }

    fn history(
        &self,
        request: crate::capture::HistoryRequest,
    ) -> super::transport::HistoryResult<'_> {
        use super::transport::HistoryError;
        use crate::capture::{Evidence, HistoryContinuation, HistoryPage, Input, Message, State};

        Box::pin(async move {
            if !FixtureTelegram.supports_capture() {
                return Err(HistoryError::Inaccessible);
            }
            let (inputs, continuation) = if request.before == 0 {
                let text = format!("History fixture text for account {}", self.id);
                (
                    vec![Input::Message(Message {
                        peer: request.peer,
                        id: 100,
                        evidence: Evidence::Unordered,
                        identity: text.as_bytes().to_vec(),
                        state: State::Present {
                            text,
                            sent_at: None,
                            edited_at: None,
                            outgoing: None,
                            reply_to: None,
                            sender: None,
                            media: Vec::new(),
                        },
                    })],
                    HistoryContinuation::More {
                        before: 100,
                        upper_bound: 100,
                    },
                )
            } else {
                (
                    Vec::new(),
                    HistoryContinuation::Complete { upper_bound: 100 },
                )
            };
            Ok(HistoryPage {
                request,
                inputs,
                continuation,
                migrations: Vec::new(),
            })
        })
    }

    fn discover(&self, restart: bool) -> super::transport::DiscoveryResult<'_> {
        use crate::policy::{DiscoveredChat, DiscoveryPage, PeerKey, PeerKind};
        Box::pin(async move {
            let (target, more) = if restart {
                (
                    vec![
                        (1, PeerKind::Group, "Sketchbook"),
                        (1, PeerKind::Channel, "Sketchbook"),
                    ],
                    true,
                )
            } else {
                (vec![(2, PeerKind::Group, "Later discovery")], false)
            };
            Ok(DiscoveryPage {
                more,
                chats: target
                    .into_iter()
                    .map(|(id, kind, name)| DiscoveredChat {
                        key: PeerKey { kind, id },
                        name: name.into(),
                    })
                    .collect(),
            })
        })
    }
    fn run(&self, request: Request) -> RemoteResult<'_> {
        Box::pin(async move {
            match request {
                Request::SendCode(phone) => {
                    self.storage
                        .write(&self.challenge, &phone)
                        .map_err(|_| Problem::ServiceUnavailable)?;
                    if phone.ends_with("0009") {
                        return Err(Problem::UnsupportedChallenge);
                    }
                    if phone.ends_with("0003") {
                        tokio::time::sleep(Duration::from_millis(2_500)).await;
                        return self.authorize().await;
                    }
                    Ok(Reply::Code(CodePrompt {
                        delivery: Delivery::Telegram,
                        digits: 5,
                        next_delivery: Some(Delivery::Sms),
                        resend_at: Some(now()),
                    }))
                }
                Request::RetrySend | Request::Resend => {
                    let _phone = self
                        .storage
                        .read::<Zeroizing<String>>(&self.challenge)
                        .map_err(|_| Problem::ServiceUnavailable)?
                        .ok_or(Problem::FreshLoginRequired)?;
                    Ok(Reply::Code(CodePrompt {
                        delivery: Delivery::Sms,
                        digits: 6,
                        next_delivery: None,
                        resend_at: None,
                    }))
                }
                Request::Code(code) if *code == "111111" => Ok(Reply::Password),
                Request::Code(code) if *code == "22222" => self.authorize().await,
                Request::Code(code) if *code == "00000" => Err(Problem::CodeExpired),
                Request::Code(_) => Err(Problem::InvalidCode),
                Request::Password(password) if *password == "synthetic fixture only" => {
                    self.authorize().await
                }
                Request::Password(_) => Err(Problem::WrongPassword),
                Request::Verify => {
                    let peer = self
                        .session
                        .peer(PeerId::self_user())
                        .await
                        .map_err(|_| Problem::ServiceUnavailable)?
                        .ok_or(Problem::FreshLoginRequired)?;
                    Ok(Reply::Authorized(
                        peer.id().bare_id().ok_or(Problem::IdentityMismatch)?,
                    ))
                }
                Request::Revoke { .. } => {
                    let has_key = self
                        .session
                        .dc_option(2)
                        .map_err(|_| Problem::RevocationUnconfirmed)?
                        .is_some_and(|dc| dc.auth_key.is_some());
                    if self.id == 2
                        && has_key
                        && !self.failed_revocation.swap(true, Ordering::Relaxed)
                    {
                        Err(Problem::RevocationUnconfirmed)
                    } else {
                        Ok(Reply::Revoked)
                    }
                }
            }
        })
    }

    fn retire(&self) {
        self.session.forget();
        let _ = self.storage.remove(&self.challenge);
    }
}

#[tokio::test]
async fn windows_protects_scope_and_session_data() {
    let root = tempfile::tempdir().expect("temporary fixture");
    let archive = "a1".repeat(16);
    let storage = Credentials::new(root.path().to_path_buf(), archive).expect("fixture store");
    std::fs::create_dir(storage.directory()).expect("test directory");
    let registration = SecretIdentity::Registration {
        workspace: 1,
        revision: "b2".repeat(16),
    };
    let marker = "abcdef0123456789".repeat(2);
    storage
        .write(
            &registration,
            &Registration {
                api_id: 1,
                api_hash: Zeroizing::new(marker.clone()),
            },
        )
        .expect("DPAPI registration write");
    let same: Registration = storage
        .read(&registration)
        .expect("DPAPI read")
        .expect("registration remains");
    assert!(*same.api_hash == marker, "fixture registration recovered");
    let compiled = std::fs::read_dir(storage.directory())
        .expect("fixture directory")
        .next()
        .expect("fixture file")
        .expect("directory entry")
        .path();
    let ciphertext = std::fs::read(&compiled).expect("sealed file");
    assert!(
        !ciphertext
            .windows(marker.len())
            .any(|bytes| bytes == marker.as_bytes())
    );

    let rebound = SecretIdentity::Registration {
        workspace: 2,
        revision: "b2".repeat(16),
    };
    std::fs::write(
        storage
            .directory()
            .join(format!("registration-2-{}.dpapi", "b2".repeat(16))),
        &ciphertext,
    )
    .expect("synthetic scope copy");
    assert!(storage.read::<Registration>(&rebound).is_err());
    std::fs::write(compiled, &ciphertext[..ciphertext.len() / 2])
        .expect("synthetic truncated file");
    assert!(storage.read::<Registration>(&registration).is_err());

    let key = SecretIdentity::Session {
        workspace: 1,
        account: 2,
        generation: 4,
        registration: "b2".repeat(16),
        attempt: "d4".repeat(16),
    };
    let session = ProtectedSession::mount(storage.clone(), key.clone(), true)
        .expect("protected client session");
    let mut option = session.dc_option(2).expect("default DC").expect("known DC");
    option.auth_key = Some([0x4d; 256]);
    session
        .set_dc_option(&option)
        .await
        .expect("protected key write");
    session.set_home_dc_id(2).await.expect("protected home DC");
    let key_file = storage
        .directory()
        .join(format!("session-1-2-4-{}.dpapi", "d4".repeat(16)));
    let key_bytes = std::fs::read(&key_file).expect("protected key file");
    assert!(!key_bytes.windows(256).any(|bytes| bytes == [0x4d; 256]));
    assert!(
        !key_bytes
            .windows(512)
            .any(|bytes| bytes == "4d".repeat(256).as_bytes())
    );
    let restored =
        ProtectedSession::mount(storage.clone(), key, false).expect("protected session reread");
    assert_eq!(restored.home_dc_id().ok(), Some(2));
    assert!(
        restored
            .dc_option(2)
            .ok()
            .flatten()
            .and_then(|dc| dc.auth_key)
            == Some([0x4d; 256])
    );
    let stale = SecretIdentity::Session {
        workspace: 1,
        account: 2,
        generation: 5,
        registration: "b2".repeat(16),
        attempt: "d4".repeat(16),
    };
    std::fs::write(
        storage
            .directory()
            .join(format!("session-1-2-5-{}.dpapi", "d4".repeat(16))),
        key_bytes,
    )
    .expect("synthetic stale generation");
    assert!(ProtectedSession::mount(storage, stale, false).is_err());
}
