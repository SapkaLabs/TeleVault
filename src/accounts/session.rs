use std::{
    collections::HashMap,
    io,
    sync::{Arc, Mutex},
};

use grammers_session::{
    BoxFuture, Session, SessionData,
    types::{DcOption, PeerId, PeerInfo, UpdateState, UpdatesState},
};
use serde::{Deserialize, Serialize};
use zeroize::Zeroize;

use super::credentials::{Credentials, SecretIdentity};

#[derive(Clone, Deserialize, Serialize)]
struct Data {
    home_dc: i32,
    dcs: HashMap<i32, DcOption>,
    peers: Vec<PeerInfo>,
}

impl Default for Data {
    fn default() -> Self {
        let initial = SessionData::default();
        Self {
            home_dc: initial.home_dc,
            dcs: initial.dc_options,
            peers: Vec::new(),
        }
    }
}

impl Drop for Data {
    fn drop(&mut self) {
        for key in self.dcs.values_mut().filter_map(|dc| dc.auth_key.as_mut()) {
            key.zeroize();
        }
    }
}

#[derive(Clone)]
pub struct ProtectedSession {
    storage: Credentials,
    identity: SecretIdentity,
    data: Arc<Mutex<Option<Data>>>,
    capture: Arc<Mutex<CaptureState>>,
}

#[derive(Default)]
struct CaptureState {
    restart: UpdatesState,
    proposal: Option<UpdatesState>,
}

impl ProtectedSession {
    pub fn restart_capture(&self, position: UpdatesState) {
        *self.capture.lock().expect("Telegram capture lock poisoned") = CaptureState {
            restart: position,
            proposal: None,
        };
    }

    pub fn take_capture_proposal(&self) -> Option<UpdatesState> {
        self.capture
            .lock()
            .expect("Telegram capture lock poisoned")
            .proposal
            .take()
    }
    pub fn mount(storage: Credentials, identity: SecretIdentity, create: bool) -> io::Result<Self> {
        let data = match storage.read::<Data>(&identity)? {
            Some(_) if create => return Err(io::ErrorKind::AlreadyExists.into()),
            Some(data) => data,
            None if create => {
                let empty = Data::default();
                storage.write(&identity, &empty)?;
                empty
            }
            None => return Err(io::ErrorKind::NotFound.into()),
        };
        Ok(Self {
            storage,
            identity,
            data: Arc::new(Mutex::new(Some(data))),
            capture: Arc::default(),
        })
    }

    pub fn forget(&self) {
        let mut scope = self.data.lock().expect("Telegram session lock poisoned");
        *scope = None;
        let _ = self.storage.remove(&self.identity);
    }

    fn read<T>(&self, read: impl FnOnce(&Data) -> T) -> io::Result<T> {
        self.data
            .lock()
            .expect("Telegram session lock poisoned")
            .as_ref()
            .map(read)
            .ok_or_else(|| io::ErrorKind::PermissionDenied.into())
    }

    async fn update(&self, change: impl FnOnce(&mut Data) + Send + 'static) -> io::Result<()> {
        let session = self.clone();
        tokio::task::spawn_blocking(move || {
            let mut cached = session.data.lock().expect("Telegram session lock poisoned");
            let mut next = cached.clone().ok_or(io::ErrorKind::PermissionDenied)?;
            change(&mut next);
            session.storage.write(&session.identity, &next)?;
            *cached = Some(next);
            Ok(())
        })
        .await
        .map_err(io::Error::other)?
    }
}

impl Session for ProtectedSession {
    type Error = io::Error;

    fn home_dc_id(&self) -> io::Result<i32> {
        self.read(|data| data.home_dc)
    }

    fn set_home_dc_id(&self, dc_id: i32) -> BoxFuture<'_, io::Result<()>> {
        Box::pin(self.update(move |data| data.home_dc = dc_id))
    }

    fn dc_option(&self, dc_id: i32) -> io::Result<Option<DcOption>> {
        self.read(|data| data.dcs.get(&dc_id).cloned())
    }

    fn set_dc_option(&self, value: &DcOption) -> BoxFuture<'_, io::Result<()>> {
        let next = value.clone();
        Box::pin(self.update(move |data| {
            if let Some(mut previous) = data.dcs.insert(next.id, next)
                && let Some(key) = previous.auth_key.as_mut()
            {
                key.zeroize();
            }
        }))
    }

    fn peer(&self, id: PeerId) -> BoxFuture<'_, io::Result<Option<PeerInfo>>> {
        Box::pin(async move {
            self.read(|data| {
                data.peers
                    .iter()
                    .find(|peer| {
                        if id == PeerId::self_user() {
                            matches!(
                                peer,
                                PeerInfo::User {
                                    is_self: Some(true),
                                    ..
                                }
                            )
                        } else {
                            peer.id() == id
                        }
                    })
                    .cloned()
            })
        })
    }

    fn cache_peer(&self, peer: PeerInfo) -> BoxFuture<'_, io::Result<()>> {
        self.cache_peers(vec![peer])
    }

    fn cache_peers(&self, peers: Vec<PeerInfo>) -> BoxFuture<'_, io::Result<()>> {
        Box::pin(self.update(move |data| {
            for peer in peers {
                if let Some(existing) = data
                    .peers
                    .iter_mut()
                    .find(|existing| existing.id() == peer.id())
                {
                    existing.extend_info(&peer);
                } else {
                    data.peers.push(peer);
                }
            }
        }))
    }

    fn updates_state(&self) -> BoxFuture<'_, io::Result<UpdatesState>> {
        Box::pin(async {
            self.read(|_| ())?;
            Ok(self
                .capture
                .lock()
                .expect("Telegram capture lock poisoned")
                .restart
                .clone())
        })
    }

    fn set_update_state(&self, proposed: UpdateState) -> BoxFuture<'_, io::Result<()>> {
        Box::pin(async move {
            self.read(|_| ())?;
            // Discovery can supply a channel-only proposal. Only the complete receiver
            // synchronizes this private slot. The archive transaction owns the checkpoint.
            if let UpdateState::All(state) = proposed {
                self.capture
                    .lock()
                    .expect("Telegram capture lock poisoned")
                    .proposal = Some(state);
            }
            Ok(())
        })
    }
}
