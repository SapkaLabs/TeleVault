use std::{
    collections::{BTreeSet, HashMap},
    sync::Arc,
};

use grammers_mtsender::{InvocationError, UpdatesConfiguration, UpdatesReceiver};
use grammers_session::{
    Session,
    storages::ErasedSession,
    types::{ChannelState, PeerAuth, PeerId, PeerInfo, PeerRef, UpdatesState},
    updates::{MessageBox, State, UpdateAndPeers, UpdatesLike},
};
use grammers_tl_types as tl;
use serde::{Deserialize, Serialize};
use tokio::sync::{Mutex, mpsc};

use super::{
    TelegramAccount,
    intake::{self, IntakeCodec},
    problem,
};
use crate::{
    accounts::{
        model::Problem,
        transport::{CaptureError, HistoryError},
    },
    archive::Archive,
    capture::{
        ConnectionState, Coverage, Evidence, HistoryContinuation, HistoryPage, HistoryRequest,
        Intake, LiveAuthority, LiveBatch, Resume,
    },
    policy::PeerKind,
};

const HISTORY_LIMIT: i32 = 64;

pub(super) struct Feed {
    pub source: Mutex<mpsc::Receiver<UpdatesLike>>,
    pub session: Arc<ErasedSession>,
    pub codec: IntakeCodec,
}

#[derive(Serialize, Deserialize)]
struct Checkpoint {
    version: u8,
    eligible: UpdatesState,
    common_hole: bool,
    secondary_hole: bool,
    channel_holes: BTreeSet<i64>,
}

impl Default for Checkpoint {
    fn default() -> Self {
        Self {
            version: 1,
            eligible: UpdatesState::default(),
            common_hole: false,
            secondary_hole: false,
            channel_holes: BTreeSet::new(),
        }
    }
}

impl Checkpoint {
    fn open(bytes: &[u8]) -> Result<Self, CaptureError> {
        if bytes.is_empty() {
            return Ok(Self::default());
        }
        let saved: Self = serde_json::from_slice(bytes).map_err(|_| interrupted())?;
        if saved.version != 1 {
            return Err(interrupted());
        }
        Ok(saved)
    }

    fn propose(
        &mut self,
        before: &UpdatesState,
        proposed: &UpdatesState,
        updates: &[(tl::enums::Update, State)],
        peers: &HashMap<PeerId, PeerInfo>,
    ) -> Option<Coverage> {
        let mut common_endpoint = 0;
        let mut secondary_endpoint = 0;
        let mut channel_endpoints = HashMap::<i64, i32>::new();
        for (_, state) in updates {
            match state.message_box {
                Some(MessageBox::Common { pts }) => common_endpoint = common_endpoint.max(pts),
                Some(MessageBox::Secondary { qts }) => {
                    secondary_endpoint = secondary_endpoint.max(qts)
                }
                Some(MessageBox::Channel { channel_id, pts }) => {
                    channel_endpoints
                        .entry(channel_id)
                        .and_modify(|prior| *prior = (*prior).max(pts))
                        .or_insert(pts);
                }
                None => {}
            }
        }

        // Stock Grammers can move a position with an empty reply, including when a
        // difference is too long to recover. An endpoint with missing evidence is
        // kept as a gap and can't advance the corresponding durable source position.
        let bootstrap = before.pts == 0 && self.eligible.pts == 0;
        let common_gap = !bootstrap && proposed.pts > before.pts && common_endpoint < proposed.pts;
        let secondary_gap =
            before.qts != 0 && proposed.qts > before.qts && secondary_endpoint < proposed.qts;
        let mut found_gap = common_gap || secondary_gap;
        self.common_hole |= common_gap;
        self.secondary_hole |= secondary_gap;
        if !self.common_hole {
            self.eligible.pts = self.eligible.pts.max(proposed.pts);
            self.eligible.seq = self.eligible.seq.max(proposed.seq);
            self.eligible.date = self.eligible.date.max(proposed.date);
        }
        if !self.secondary_hole {
            self.eligible.qts = self.eligible.qts.max(proposed.qts);
        }

        let before_channels: HashMap<_, _> =
            before.channels.iter().map(|c| (c.id, c.pts)).collect();
        for channel in &proposed.channels {
            let previous = before_channels
                .get(&channel.id)
                .copied()
                .unwrap_or_default();
            if channel.pts > previous
                && (channel_endpoints
                    .get(&channel.id)
                    .copied()
                    .unwrap_or_default()
                    < channel.pts
                    || PeerId::channel(channel.id)
                        .and_then(|id| peers.get(&id))
                        .and_then(PeerInfo::auth)
                        .is_none())
            {
                found_gap |= self.channel_holes.insert(channel.id);
            }
            if !self.channel_holes.contains(&channel.id) {
                match self
                    .eligible
                    .channels
                    .iter_mut()
                    .find(|entry| entry.id == channel.id)
                {
                    Some(entry) => entry.pts = entry.pts.max(channel.pts),
                    None if channel.id > 0 && channel.pts > 0 => {
                        self.eligible.channels.push(ChannelState {
                            id: channel.id,
                            pts: channel.pts,
                        });
                    }
                    None => {}
                }
            }
        }
        if found_gap {
            Some(Coverage::Interrupted)
        } else {
            bootstrap.then_some(Coverage::Unverified)
        }
    }
}

impl TelegramAccount {
    pub(super) async fn capture_messages(
        &self,
        archive: Archive,
        authority: LiveAuthority,
        resume: Resume,
    ) -> Result<(), CaptureError> {
        let mut socket = self.feed.source.lock().await;
        let Resume {
            mut receipt,
            position,
            mut protected_peers,
        } = resume;
        let mut checkpoint = Checkpoint::open(&position)?;
        let mut observed = checkpoint.eligible.clone();
        let mut unavailable_peers = false;
        let saved = match self.feed.codec.open_peers(&mut protected_peers) {
            Ok(peers) => peers,
            Err(_) => {
                // Fresh-profile recovery verifies the Telegram account separately.
                // Old Windows protection is unavailable. Keep the saved position,
                // recover access from this session, and record the uncertainty.
                unavailable_peers = true;
                protected_peers.clear();
                Vec::new()
            }
        };
        if !saved.is_empty() {
            self.session
                .cache_peers(saved.clone())
                .await
                .map_err(|_| interrupted())?;
        }
        let mut peers = saved
            .into_iter()
            .map(|peer| (peer.id(), peer))
            .collect::<HashMap<_, _>>();

        self.session.restart_capture(observed.clone());
        let (inject, input) = mpsc::channel(1);
        let mut receiver = UpdatesReceiver::create(
            self.handle.clone(),
            Arc::clone(&self.feed.session),
            input,
            UpdatesConfiguration { catch_up: true },
        )
        .await
        .map_err(|_| interrupted())?;
        archive
            .report_live(
                authority.clone(),
                ConnectionState::Connecting,
                Some(if unavailable_peers {
                    Coverage::Interrupted
                } else {
                    Coverage::Unverified
                }),
            )
            .await?;

        let mut carry = None;
        let mut source_interrupted = false;
        loop {
            let (updates, users, chats) = receive(
                &mut socket,
                &inject,
                &mut receiver,
                &mut carry,
                &mut source_interrupted,
            )
            .await
            .map_err(|error| CaptureError::Transport(problem(error)))?;
            receiver
                .sync_update_state()
                .await
                .map_err(|_| interrupted())?;
            let proposed = self
                .session
                .take_capture_proposal()
                .unwrap_or_else(|| observed.clone());
            let names = intake::names(&users, &chats);
            let candidates = super::migration::candidates(&chats);
            let mut migrations = Vec::new();
            if !candidates.is_empty() {
                let selected = archive
                    .selected_migration_predecessors(
                        authority.clone(),
                        candidates.iter().map(|item| item.predecessor).collect(),
                    )
                    .await?;
                for candidate in candidates {
                    if selected.contains(&candidate.predecessor) {
                        migrations.push(self.verify_migration(candidate).await);
                    }
                }
            }
            let peer_changes =
                recoverable_peers(&self.session, &proposed, &chats, &mut peers).await?;
            let peer_bytes = if peer_changes.is_empty() {
                protected_peers.clone()
            } else {
                let snapshot = peers.values().cloned().collect::<Vec<_>>();
                self.feed
                    .codec
                    .seal_peers(&snapshot)
                    .map_err(|_| interrupted())?
            };
            let coverage = if std::mem::take(&mut source_interrupted) {
                Some(Coverage::Interrupted)
            } else {
                None
            };
            let inferred_coverage = checkpoint.propose(&observed, &proposed, &updates, &peers);
            let coverage = coverage.or(inferred_coverage);
            let inputs = self
                .feed
                .codec
                .inputs(updates, &names)
                .map_err(|_| interrupted())?;
            let mut delivery = [0; 16];
            getrandom::fill(&mut delivery).map_err(|_| interrupted())?;
            let position = serde_json::to_vec(&checkpoint).map_err(|_| interrupted())?;

            let committed = archive
                .commit_live(LiveBatch {
                    authority: authority.clone(),
                    previous: receipt,
                    delivery,
                    position,
                    protected_peers: peer_bytes.clone(),
                    coverage,
                    inputs,
                    migrations,
                })
                .await?;
            receipt = match committed {
                Intake::Committed(receipt) | Intake::AlreadyCommitted(receipt) => receipt,
            };
            observed = proposed;
            protected_peers = peer_bytes;
            if !peer_changes.is_empty() {
                // The full protected snapshot is already durable with the committed position.
                // The SDK cache is supplied for the next batch's channel difference requests.
                self.session
                    .cache_peers(peer_changes)
                    .await
                    .map_err(|_| interrupted())?;
            }
        }
    }

    pub(super) async fn history_peer(
        &self,
        key: crate::policy::PeerKey,
    ) -> Result<tl::enums::InputPeer, HistoryError> {
        let id = intake::peer_id(key).ok_or(HistoryError::Inaccessible)?;
        let cached = self
            .session
            .peer(id)
            .await
            .map_err(|_| HistoryError::Temporary(Problem::ServiceUnavailable))?;
        if let Some(PeerInfo::User {
            is_self: Some(true),
            ..
        }) = &cached
        {
            return Ok(tl::enums::InputPeer::PeerSelf);
        }
        if let Some(auth) = cached.and_then(|info| info.auth()) {
            return Ok(PeerRef { id, auth }.into());
        }
        if key.kind == PeerKind::Group {
            return Ok(PeerRef {
                id,
                auth: PeerAuth::default(),
            }
            .into());
        }

        // Protected session capabilities can be missing after fresh-profile
        // recovery. Learn them from this verified account's accessible dialogs.
        let mut dialogs = self.client.iter_dialogs();
        for _ in 0..512 {
            let Some(dialog) = dialogs.next().await.map_err(history_problem)? else {
                return Err(HistoryError::Inaccessible);
            };
            if dialog.peer().id() == id
                && let Some(auth) = self
                    .session
                    .peer(id)
                    .await
                    .map_err(|_| HistoryError::Temporary(Problem::ServiceUnavailable))?
                    .and_then(|info| info.auth())
            {
                return Ok(PeerRef { id, auth }.into());
            }
        }
        Err(HistoryError::Inaccessible)
    }

    pub(super) async fn read_history(
        &self,
        request: HistoryRequest,
    ) -> Result<HistoryPage, HistoryError> {
        let peer = self.history_peer(request.peer).await?;
        let result = self
            .client
            .invoke(&tl::functions::messages::GetHistory {
                peer,
                offset_id: request.before,
                offset_date: 0,
                add_offset: 0,
                limit: HISTORY_LIMIT,
                max_id: 0,
                min_id: 0,
                hash: 0,
            })
            .await
            .map_err(history_problem)?;
        let (messages, users, chats) = match result {
            tl::enums::messages::Messages::Messages(result) => {
                (result.messages, result.users, result.chats)
            }
            tl::enums::messages::Messages::Slice(result) => {
                (result.messages, result.users, result.chats)
            }
            tl::enums::messages::Messages::ChannelMessages(result) => {
                (result.messages, result.users, result.chats)
            }
            tl::enums::messages::Messages::NotModified(_) => {
                return Err(HistoryError::Temporary(Problem::OutcomeUnknown));
            }
        };
        let names = intake::names(&users, &chats);
        let upper_bound = if request.upper_bound == 0 {
            messages
                .iter()
                .map(tl::enums::Message::id)
                .max()
                .unwrap_or_default()
        } else {
            request.upper_bound
        };
        let next = messages
            .iter()
            .map(tl::enums::Message::id)
            .filter(|id| *id > 0)
            .min();
        let continuation = if messages.is_empty() {
            HistoryContinuation::Complete { upper_bound }
        } else {
            HistoryContinuation::More {
                before: next
                    .filter(|&id| request.before == 0 || id < request.before)
                    .ok_or(HistoryError::Temporary(Problem::OutcomeUnknown))?,
                upper_bound,
            }
        };
        let inputs = messages
            .into_iter()
            .map(|message| {
                self.feed
                    .codec
                    .message(message, Evidence::Unordered, Some(request.peer), &names)
            })
            .collect::<std::io::Result<Vec<_>>>()
            .map_err(|_| HistoryError::Temporary(Problem::ServiceUnavailable))?;
        let migrations = if request.peer.kind == PeerKind::Group && request.before == 0 {
            self.find_history_migration(request.peer)
                .await
                .into_iter()
                .collect()
        } else {
            Vec::new()
        };
        Ok(HistoryPage {
            migrations,
            request,
            inputs,
            continuation,
        })
    }
}

async fn receive(
    source: &mut mpsc::Receiver<UpdatesLike>,
    relay: &mpsc::Sender<UpdatesLike>,
    receiver: &mut UpdatesReceiver,
    carry: &mut Option<UpdatesLike>,
    interrupted: &mut bool,
) -> Result<UpdateAndPeers, InvocationError> {
    let outcome = receiver.next();
    tokio::pin!(outcome);
    loop {
        tokio::select! {
            biased;
            item = &mut outcome => return item,
            permit = relay.reserve(), if carry.is_some() => {
                permit.map_err(|_| InvocationError::Dropped("receiver relay closed"))?
                    .send(carry.take().expect("relay has a pending item"));
            }
            raw = source.recv(), if carry.is_none() => {
                let raw = raw.ok_or(InvocationError::Dropped("account sender stopped"))?;
                *interrupted |= matches!(
                    raw,
                    UpdatesLike::ConnectionClosed | UpdatesLike::MalformedUpdates
                        | UpdatesLike::Updates(tl::enums::Updates::TooLong)
                );
                *carry = Some(raw);
            }
        }
    }
}

async fn recoverable_peers(
    session: &super::ProtectedSession,
    proposed: &UpdatesState,
    chats: &[tl::enums::Chat],
    peers: &mut HashMap<PeerId, PeerInfo>,
) -> Result<Vec<PeerInfo>, CaptureError> {
    let mut changes = Vec::new();
    for source in chats.iter().cloned().map(PeerInfo::from) {
        if let PeerInfo::Channel { auth: Some(_), .. } = &source
            && proposed
                .channels
                .iter()
                .any(|entry| Some(entry.id) == source.id().bare_id())
        {
            merge_peer(peers, &mut changes, source);
        }
    }
    for channel in &proposed.channels {
        if let Some(id) = PeerId::channel(channel.id)
            && !peers.contains_key(&id)
            && let Some(info) = session.peer(id).await.map_err(|_| interrupted())?
            && info.auth().is_some()
        {
            merge_peer(peers, &mut changes, info);
        }
    }
    Ok(changes)
}

fn merge_peer(peers: &mut HashMap<PeerId, PeerInfo>, changes: &mut Vec<PeerInfo>, next: PeerInfo) {
    use std::collections::hash_map::Entry;
    match peers.entry(next.id()) {
        Entry::Occupied(mut prior) => {
            if prior.get_mut().extend_info(&next) {
                changes.push(prior.get().clone());
            }
        }
        Entry::Vacant(entry) => {
            changes.push(next.clone());
            entry.insert(next);
        }
    }
}

fn history_problem(error: InvocationError) -> HistoryError {
    if [
        "CHANNEL_PRIVATE",
        "CHAT_ID_INVALID",
        "PEER_ID_INVALID",
        "CHANNEL_INVALID",
        "USER_DEACTIVATED",
    ]
    .into_iter()
    .any(|name| error.is(name))
    {
        HistoryError::Inaccessible
    } else {
        HistoryError::Temporary(problem(error))
    }
}

fn interrupted() -> CaptureError {
    CaptureError::Transport(Problem::ServiceUnavailable)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn silent_stream_progress_holds_only_its_own_durable_position() {
        let before = UpdatesState {
            pts: 10,
            qts: 0,
            date: 100,
            seq: 3,
            channels: vec![
                ChannelState { id: 17, pts: 11 },
                ChannelState { id: 18, pts: 21 },
            ],
        };
        let mut checkpoint = Checkpoint {
            eligible: before.clone(),
            ..Checkpoint::default()
        };
        let proposed = UpdatesState {
            pts: 99,
            date: 105,
            seq: 4,
            channels: vec![
                ChannelState { id: 17, pts: 12 },
                ChannelState { id: 18, pts: 22 },
            ],
            ..before.clone()
        };
        let scoped_update = tl::types::UpdateDeleteChannelMessages {
            channel_id: 17,
            messages: vec![123],
            pts: 12,
            pts_count: 1,
        };
        let admitted = [(
            scoped_update.into(),
            State {
                date: 105,
                seq: 4,
                message_box: Some(MessageBox::Channel {
                    channel_id: 17,
                    pts: 12,
                }),
            },
        )];
        let peers = [17, 18]
            .into_iter()
            .map(|id| {
                (
                    PeerId::channel(id).unwrap(),
                    PeerInfo::Channel {
                        id,
                        auth: Some(PeerAuth::from_hash(471)),
                        kind: None,
                    },
                )
            })
            .collect();
        assert_eq!(
            checkpoint.propose(&before, &proposed, &admitted, &peers),
            Some(Coverage::Interrupted)
        );
        assert_eq!((checkpoint.eligible.pts, checkpoint.eligible.seq), (10, 3));
        assert_eq!(
            checkpoint.eligible.channels,
            [
                ChannelState { id: 17, pts: 12 },
                ChannelState { id: 18, pts: 21 },
            ]
        );
        let persisted = serde_json::to_vec(&checkpoint).unwrap();
        let restart = Checkpoint::open(&persisted).ok().unwrap();
        assert!(restart.common_hole);
        assert!(restart.channel_holes.contains(&18));
        assert!(!restart.channel_holes.contains(&17));
    }
}
