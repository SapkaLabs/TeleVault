use std::{
    collections::HashMap,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};

use tokio::sync::{Mutex as GrantLock, OwnedMutexGuard, Semaphore, watch};

use crate::archive::WorkspaceId;

const BOOTSTRAP_LIFETIME: Duration = Duration::from_secs(60);
const GRANT_LIFETIME: Duration = Duration::from_secs(43_200);
const MAX_BOOTSTRAPS: usize = 32;
const MAX_GRANTS: usize = 64;
type Secret = [u8; 32];

#[derive(Debug, thiserror::Error)]
pub enum AccessError {
    #[error("Windows random number generation failed")]
    Entropy(#[from] getrandom::Error),
    #[error("browser access is full. Close or lock an open tab and reopen TeleVault")]
    Capacity,
    #[error("launch authorization or browser access expired")]
    Expired,
}

#[derive(Clone)]
pub struct Grant {
    expires: Instant,
    accepting: Arc<AtomicBool>,
    active: Arc<GrantLock<bool>>,
    streams: Arc<Semaphore>,
    revoked: watch::Sender<bool>,
}

impl Grant {
    pub fn stream_slots(&self) -> Arc<Semaphore> {
        Arc::clone(&self.streams)
    }

    pub fn revoked(&self) -> watch::Receiver<bool> {
        self.revoked.subscribe()
    }

    pub fn remaining(&self) -> Duration {
        self.expires.saturating_duration_since(Instant::now())
    }

    pub fn workspace(&self) -> WorkspaceId {
        WorkspaceId::LOCAL
    }

    pub fn permit(&self) -> Result<OwnedMutexGuard<bool>, AccessError> {
        // The archive writer runs on its own synchronous thread.
        let active = Arc::clone(&self.active).blocking_lock_owned();
        if *active && self.accepting.load(Ordering::Acquire) && self.expires > Instant::now() {
            Ok(active)
        } else {
            Err(AccessError::Expired)
        }
    }

    pub async fn is_active(&self) -> bool {
        *self.active.lock().await
            && self.accepting.load(Ordering::Acquire)
            && self.expires > Instant::now()
    }

    pub async fn revoke(&self) {
        *self.active.lock().await = false;
        self.revoked.send_replace(true);
    }
}

#[derive(Default)]
struct Sessions {
    bootstraps: HashMap<Secret, Instant>,
    grants: HashMap<Secret, Grant>,
}

pub struct Access {
    host: String,
    origin: String,
    accepting: Arc<AtomicBool>,
    sessions: Mutex<Sessions>,
}

impl Access {
    pub fn for_port(port: u16) -> Result<Self, AccessError> {
        let host = format!("tv-{}.localhost:{port}", hex::encode(random::<16>()?));
        let origin = format!("http://{host}");
        Ok(Self {
            host,
            origin,
            accepting: Arc::new(AtomicBool::new(true)),
            sessions: Mutex::new(Sessions::default()),
        })
    }

    pub fn host(&self) -> &str {
        &self.host
    }

    pub fn origin(&self) -> &str {
        &self.origin
    }

    pub fn launch_url(&self) -> Result<String, AccessError> {
        let bootstrap = random::<32>()?;
        let navigation = random::<16>()?;
        let now = Instant::now();
        let mut sessions = self.sessions.lock().expect("session state poisoned");
        if !self.is_accepting() {
            return Err(AccessError::Expired);
        }
        sessions.bootstraps.retain(|_, expires| *expires > now);

        if sessions.bootstraps.len() >= MAX_BOOTSTRAPS {
            return Err(AccessError::Capacity);
        }
        sessions
            .bootstraps
            .insert(bootstrap, now + BOOTSTRAP_LIFETIME);
        Ok(format!(
            "{}/open/{}#{}",
            self.origin,
            hex::encode(navigation),
            hex::encode(bootstrap)
        ))
    }

    pub fn exchange(&self, bootstrap: &str) -> Result<String, AccessError> {
        let bootstrap = decode(bootstrap)?;
        let bearer = random::<32>()?;
        let now = Instant::now();
        let mut sessions = self.sessions.lock().expect("session state poisoned");
        let expires = sessions
            .bootstraps
            .remove(&bootstrap)
            .ok_or(AccessError::Expired)?;
        if expires <= now {
            return Err(AccessError::Expired);
        }

        sessions.grants.retain(|_, grant| grant.expires > now);
        if sessions.grants.len() >= MAX_GRANTS {
            return Err(AccessError::Capacity);
        }
        sessions.grants.insert(
            bearer,
            Grant {
                expires: now + GRANT_LIFETIME,
                accepting: Arc::clone(&self.accepting),
                active: Arc::new(GrantLock::new(true)),
                streams: Arc::new(Semaphore::new(4)),
                revoked: watch::channel(false).0,
            },
        );
        Ok(hex::encode(bearer))
    }

    pub async fn authorize(&self, bearer: &str) -> Result<Grant, AccessError> {
        let bearer = decode(bearer)?;
        let grant = self
            .sessions
            .lock()
            .expect("session state poisoned")
            .grants
            .get(&bearer)
            .cloned();
        match grant {
            Some(grant) if grant.is_active().await => Ok(grant),
            _ => Err(AccessError::Expired),
        }
    }

    pub async fn revoke(&self, bearer: &str) -> Result<(), AccessError> {
        let bearer = decode(bearer)?;
        let grant = self
            .sessions
            .lock()
            .expect("session state poisoned")
            .grants
            .remove(&bearer);
        if let Some(grant) = grant {
            grant.revoke().await;
        }
        Ok(())
    }

    pub(crate) fn is_accepting(&self) -> bool {
        self.accepting.load(Ordering::Acquire)
    }

    pub(crate) fn close(&self) {
        let mut sessions = self.sessions.lock().expect("session state poisoned");
        self.accepting.store(false, Ordering::Release);
        sessions.bootstraps.clear();
        for (_, grant) in sessions.grants.drain() {
            grant.revoked.send_replace(true);
        }
    }
}

pub fn random<const N: usize>() -> Result<[u8; N], AccessError> {
    let mut bytes = [0; N];
    getrandom::fill(&mut bytes)?;
    Ok(bytes)
}

fn decode(input: &str) -> Result<Secret, AccessError> {
    let mut secret = [0; 32];
    hex::decode_to_slice(input, &mut secret).map_err(|_| AccessError::Expired)?;
    Ok(secret)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mint(access: &Access) -> String {
        let launch = access.launch_url().unwrap();
        launch.rsplit_once('#').unwrap().1.to_owned()
    }

    #[test]
    fn bootstrap_capacity_is_bounded_and_an_expired_copy_cannot_be_exchanged() {
        let access = Access::for_port(54_321).unwrap();
        let outstanding: Vec<_> = (0..MAX_BOOTSTRAPS).map(|_| mint(&access)).collect();
        assert!(matches!(access.launch_url(), Err(AccessError::Capacity)));

        let expired = &outstanding[0];
        let key = decode(expired).unwrap();
        *access
            .sessions
            .lock()
            .unwrap()
            .bootstraps
            .get_mut(&key)
            .unwrap() = Instant::now();
        assert!(matches!(
            access.exchange(expired),
            Err(AccessError::Expired)
        ));
        assert!(matches!(
            access.exchange(expired),
            Err(AccessError::Expired)
        ));

        let issued = mint(&access);
        let bearer = access.exchange(&issued).unwrap();
        assert!(decode(&bearer).is_ok());
        assert!(matches!(
            access.exchange(&issued),
            Err(AccessError::Expired)
        ));
        assert_eq!(
            access.sessions.lock().unwrap().bootstraps.len(),
            MAX_BOOTSTRAPS - 1
        );
    }

    #[tokio::test]
    async fn absolute_expiry_and_explicit_revocation_keep_grants_bounded() {
        let access = Access::for_port(54_321).unwrap();
        let grants: Vec<_> = (0..MAX_GRANTS)
            .map(|_| access.exchange(&mint(&access)).unwrap())
            .collect();
        assert!(matches!(
            access.exchange(&mint(&access)),
            Err(AccessError::Capacity)
        ));

        let expired = &grants[0];
        let key = decode(expired).unwrap();
        let old = {
            let mut sessions = access.sessions.lock().unwrap();
            let grant = sessions.grants.get_mut(&key).unwrap();
            grant.expires = Instant::now();
            grant.clone()
        };
        assert!(matches!(
            access.authorize(expired).await,
            Err(AccessError::Expired)
        ));
        assert!(!old.is_active().await);
        assert_eq!(old.remaining(), Duration::ZERO);

        let replacement = access.exchange(&mint(&access)).unwrap();
        assert!(
            access
                .authorize(&replacement)
                .await
                .unwrap()
                .is_active()
                .await
        );
        assert_eq!(access.sessions.lock().unwrap().grants.len(), MAX_GRANTS);

        let issued = access.authorize(&grants[1]).await.unwrap();
        let mut revoked = issued.revoked();
        access.revoke(&grants[1]).await.unwrap();
        assert!(*revoked.borrow_and_update());
        assert!(!issued.is_active().await);
        assert!(matches!(
            access.authorize(&grants[1]).await,
            Err(AccessError::Expired)
        ));
        assert_eq!(access.sessions.lock().unwrap().grants.len(), MAX_GRANTS - 1);
    }
}
