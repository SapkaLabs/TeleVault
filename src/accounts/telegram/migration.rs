use std::time::Duration;

use grammers_session::{
    Session,
    types::{PeerAuth, PeerId, PeerInfo, PeerRef},
};
use grammers_tl_types as tl;

use super::TelegramAccount;
use crate::{
    capture::{Migration, MigrationAccess},
    policy::{PeerKey, PeerKind},
};

pub(super) struct Candidate {
    pub predecessor: PeerKey,
    pub successor: PeerKey,
    auth: PeerAuth,
}

pub(super) fn candidates(chats: &[tl::enums::Chat]) -> Vec<Candidate> {
    chats
        .iter()
        .filter_map(|chat| {
            let tl::enums::Chat::Chat(old) = chat else {
                return None;
            };
            let Some(tl::enums::InputChannel::Channel(next)) = &old.migrated_to else {
                return None;
            };
            if PeerId::chat(old.id).is_none() || PeerId::channel(next.channel_id).is_none() {
                return None;
            }
            Some(Candidate {
                predecessor: PeerKey {
                    kind: PeerKind::Group,
                    id: old.id,
                },
                successor: PeerKey {
                    kind: PeerKind::Channel,
                    id: next.channel_id,
                },
                auth: PeerAuth::from_hash(next.access_hash),
            })
        })
        .collect()
}

impl TelegramAccount {
    pub(super) async fn verify_migration(&self, candidate: Candidate) -> Migration {
        let verified = tokio::time::timeout(
            Duration::from_secs(8),
            self.accessible_successor(&candidate),
        )
        .await
        .ok()
        .flatten();
        let access = match verified {
            Some(name) => MigrationAccess::Verified { name },
            None => MigrationAccess::Unverified,
        };
        Migration {
            predecessor: candidate.predecessor,
            successor: candidate.successor,
            access,
        }
    }

    async fn accessible_successor(&self, candidate: &Candidate) -> Option<String> {
        let id = PeerId::channel(candidate.successor.id)?;
        let peer = PeerRef {
            id,
            auth: candidate.auth,
        };
        let tl::enums::messages::ChatFull::Full(response) = self
            .client
            .invoke(&tl::functions::channels::GetFullChannel {
                channel: peer.into(),
            })
            .await
            .ok()?;
        let tl::enums::ChatFull::ChannelFull(full) = response.full_chat else {
            return None;
        };
        if full.id != candidate.successor.id
            || full.migrated_from_chat_id != Some(candidate.predecessor.id)
        {
            return None;
        }
        let identified = response.chats.into_iter().find_map(|chat| match chat {
            tl::enums::Chat::Channel(channel) if channel.id == candidate.successor.id => {
                Some(channel)
            }
            _ => None,
        })?;
        let probe = self
            .client
            .invoke(&tl::functions::messages::GetHistory {
                peer: peer.into(),
                offset_id: 0,
                offset_date: 0,
                add_offset: 0,
                limit: 1,
                max_id: 0,
                min_id: 0,
                hash: 0,
            })
            .await
            .ok()?;
        if matches!(probe, tl::enums::messages::Messages::NotModified(_)) {
            return None;
        }
        let name = identified.title.chars().take(256).collect::<String>();
        let cached = PeerInfo::Channel {
            id: candidate.successor.id,
            auth: Some(candidate.auth),
            kind: match PeerInfo::from(identified) {
                PeerInfo::Channel { kind, .. } => kind,
                _ => None,
            },
        };
        self.session.cache_peer(cached).await.ok()?;
        Some(if name.trim().is_empty() {
            "Telegram channel".into()
        } else {
            name
        })
    }

    pub(super) async fn find_history_migration(&self, predecessor: PeerKey) -> Option<Migration> {
        let request = tl::functions::messages::GetChats {
            id: vec![predecessor.id],
        };
        let lookup = self.client.invoke(&request);
        let response = tokio::time::timeout(Duration::from_secs(5), lookup)
            .await
            .ok()?
            .ok()?;
        let group = candidates(&response.chats())
            .into_iter()
            .find(|candidate| candidate.predecessor == predecessor)?;
        Some(self.verify_migration(group).await)
    }
}
