use std::{
    error::Error,
    fs::{self, File},
    io::{self, Write},
    path::{Path, PathBuf},
    process::Command,
    ptr,
    sync::{Arc, Mutex, MutexGuard},
    time::{SystemTime, UNIX_EPOCH},
};

use grammers_session::{
    BoxFuture, Session, SessionData,
    types::{
        ChannelKind, ChannelState, DcOption, PeerAuth, PeerId, PeerInfo, UpdateState, UpdatesState,
    },
};
use serde::{Deserialize, Serialize};
use windows_sys::Win32::{
    Foundation::LocalFree,
    Security::Cryptography::{
        CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
    },
};

#[derive(Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
struct Workspace(u32);
#[derive(Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
struct Account(u32);
#[derive(Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
struct Generation(u32);

#[derive(Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
struct Scope {
    workspace: Workspace,
    account: Account,
    registration_revision: u32,
    generation: Generation,
}
const OWNER: Scope = Scope {
    workspace: Workspace(1),
    account: Account(2),
    registration_revision: 3,
    generation: Generation(4),
};

enum Transform {
    Seal,
    Open,
}

fn dpapi(input: &[u8], mode: Transform) -> io::Result<Vec<u8>> {
    let size = input
        .len()
        .try_into()
        .map_err(|_| io::Error::other("oversized input"))?;
    let src = CRYPT_INTEGER_BLOB {
        cbData: size,
        pbData: input.as_ptr().cast_mut(),
    };
    let mut dst = CRYPT_INTEGER_BLOB::default();
    // The input buffer lives through this synchronous call. DPAPI allocates the output.
    let ok = unsafe {
        match mode {
            Transform::Seal => CryptProtectData(
                &src,
                ptr::null(),
                ptr::null(),
                ptr::null(),
                ptr::null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut dst,
            ),
            Transform::Open => CryptUnprotectData(
                &src,
                ptr::null_mut(),
                ptr::null(),
                ptr::null(),
                ptr::null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut dst,
            ),
        }
    };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    // Both operations in this fixture use nonempty inputs with nonempty results.
    if dst.pbData.is_null() {
        return Err(io::Error::other("empty DPAPI result"));
    }
    let data = unsafe {
        let bytes = std::slice::from_raw_parts_mut(dst.pbData, dst.cbData as usize);
        let result = bytes.to_vec();
        bytes.fill(0);
        LocalFree(dst.pbData.cast());
        result
    };
    Ok(data)
}

#[derive(Clone, Serialize, Deserialize)]
struct Snapshot {
    version: u8,
    scope: Scope,
    home: i32,
    dcs: Vec<DcOption>,
    peers: Vec<PeerInfo>,
    checkpoint: UpdatesState,
}
fn mismatch() -> io::Error {
    io::Error::new(
        io::ErrorKind::PermissionDenied,
        "protected session scope mismatch",
    )
}
impl Snapshot {
    fn read(path: &Path, scope: Scope) -> io::Result<Self> {
        let mut plaintext = dpapi(&fs::read(path)?, Transform::Open)?;
        let parsed = serde_json::from_slice(&plaintext);
        plaintext.fill(0);
        let record: Self = parsed?;
        if record.version != 1 || record.scope != scope {
            return Err(mismatch());
        }
        Ok(record)
    }
    fn save(&self, path: &Path) -> io::Result<()> {
        let mut plaintext = serde_json::to_vec(self)?;
        let protected = dpapi(&plaintext, Transform::Seal);
        plaintext.fill(0);
        let staging = path.with_extension("stage");
        let mut file = File::create(&staging)?;
        file.write_all(&protected?)?;
        file.sync_all()?;
        drop(file);
        fs::rename(staging, path)
    }
}

struct Store {
    path: PathBuf,
    saved: Snapshot,
    last_sdk_write: Option<UpdateState>,
}
#[derive(Clone)]
struct ProtectedSession {
    expected: Scope,
    store: Arc<Mutex<Store>>,
}
impl ProtectedSession {
    fn open(path: &Path, scope: Scope) -> io::Result<Self> {
        Ok(Self {
            expected: scope,
            store: Arc::new(Mutex::new(Store {
                path: path.to_owned(),
                saved: Snapshot::read(path, scope)?,
                last_sdk_write: None,
            })),
        })
    }
    fn guarded(&self) -> io::Result<MutexGuard<'_, Store>> {
        let g = self
            .store
            .lock()
            .map_err(|_| io::Error::other("owner lock poisoned"))?;
        if g.saved.scope != self.expected {
            return Err(mismatch());
        }
        Ok(g)
    }
    fn mutate(&self, f: impl FnOnce(&mut Snapshot)) -> io::Result<()> {
        let mut g = self.guarded()?;
        let mut next = g.saved.clone();
        f(&mut next);
        next.save(&g.path)?;
        g.saved = next;
        Ok(())
    }
}
type Reply<'a, T> = BoxFuture<'a, io::Result<T>>;
impl Session for ProtectedSession {
    type Error = io::Error;
    fn home_dc_id(&self) -> io::Result<i32> {
        Ok(self.guarded()?.saved.home)
    }
    fn set_home_dc_id(&self, id: i32) -> Reply<'_, ()> {
        Box::pin(async move { self.mutate(|s| s.home = id) })
    }
    fn dc_option(&self, id: i32) -> io::Result<Option<DcOption>> {
        let g = self.guarded()?;
        Ok(g.saved
            .dcs
            .iter()
            .find(|d| d.id == id)
            .cloned()
            .or_else(|| SessionData::default().dc_options.remove(&id)))
    }
    fn set_dc_option(&self, dc: &DcOption) -> Reply<'_, ()> {
        let dc = dc.clone();
        Box::pin(async move {
            self.mutate(move |s| {
                s.dcs.retain(|d| d.id != dc.id);
                s.dcs.push(dc);
            })
        })
    }
    fn peer(&self, id: PeerId) -> Reply<'_, Option<PeerInfo>> {
        Box::pin(async move {
            Ok(self
                .guarded()?
                .saved
                .peers
                .iter()
                .find(|p| {
                    if id == PeerId::self_user() {
                        matches!(
                            p,
                            PeerInfo::User {
                                is_self: Some(true),
                                ..
                            }
                        )
                    } else {
                        p.id() == id
                    }
                })
                .cloned())
        })
    }
    fn cache_peer(&self, peer: PeerInfo) -> Reply<'_, ()> {
        Box::pin(async move {
            self.mutate(move |s| {
                if let Some(old) = s.peers.iter_mut().find(|p| p.id() == peer.id()) {
                    old.extend_info(&peer);
                } else {
                    s.peers.push(peer);
                }
            })
        })
    }
    fn updates_state(&self) -> Reply<'_, UpdatesState> {
        Box::pin(async { Ok(self.guarded()?.saved.checkpoint.clone()) })
    }
    fn set_update_state(&self, update: UpdateState) -> Reply<'_, ()> {
        // Grammers supplies no call-site or archive transaction receipt here.
        Box::pin(async move {
            self.guarded()?.last_sdk_write = Some(update);
            Ok(())
        })
    }
}

fn fixture_checkpoint() -> UpdatesState {
    UpdatesState {
        pts: 10,
        qts: 2,
        date: 3,
        seq: 4,
        channels: vec![ChannelState { id: 601, pts: 70 }],
    }
}
fn sample_key() -> [u8; 256] {
    std::array::from_fn(|i| i as u8)
}
fn fixture_self() -> PeerInfo {
    PeerInfo::User {
        id: 501,
        auth: Some(PeerAuth::from_hash(11)),
        bot: Some(false),
        is_self: Some(true),
    }
}
fn fixture_channel() -> PeerInfo {
    PeerInfo::Channel {
        id: 601,
        auth: Some(PeerAuth::from_hash(22)),
        kind: Some(ChannelKind::Megagroup),
    }
}
fn runtime() -> io::Result<tokio::runtime::Runtime> {
    tokio::runtime::Builder::new_current_thread().build()
}
pub fn verify_child(path: &Path) -> Result<(), Box<dyn Error>> {
    let adapter = ProtectedSession::open(path, OWNER)?;
    let session: &dyn Session<Error = io::Error> = &adapter;
    runtime()?.block_on(async {
        assert_eq!(session.home_dc_id()?, 4);
        let dc = session
            .dc_option(4)?
            .ok_or_else(|| io::Error::other("missing fixture DC"))?;
        assert!(dc.auth_key == Some(sample_key()) && dc.id == 4);
        assert_eq!(dc.ipv4, "192.0.2.4:444".parse().unwrap());
        assert_eq!(dc.ipv6, "[2001:db8::4]:444".parse().unwrap());
        assert!(session.dc_option(2)?.is_some_and(|x| x.auth_key.is_none()));
        assert!(session.peer(PeerId::self_user()).await? == Some(fixture_self()));
        assert!(session.peer(fixture_self().id()).await? == Some(fixture_self()));
        let channel = session.peer_ref(fixture_channel().id()).await?;
        assert!(channel.is_some_and(|p| p.auth.hash() == 22));
        assert!(session.peer(fixture_channel().id()).await? == Some(fixture_channel()));
        assert!(session.updates_state().await? == fixture_checkpoint());
        assert!(adapter.guarded()?.last_sdk_write.is_none());
        Ok::<_, io::Error>(())
    })?;
    println!(
        "PASS fresh process restored scoped DC key, self/peer capabilities and committed stream positions"
    );
    Ok(())
}

pub fn run() -> Result<(), Box<dyn Error>> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let dir = std::env::temp_dir().join(format!(
        "TeleVault-PROTOTYPE-session-{}-{nonce}",
        std::process::id()
    ));
    fs::create_dir(&dir)?;
    let path = dir.join("synthetic.dpapi");
    Snapshot {
        version: 1,
        scope: OWNER,
        home: 2,
        dcs: vec![],
        peers: vec![],
        checkpoint: fixture_checkpoint(),
    }
    .save(&path)?;
    let adapter = ProtectedSession::open(&path, OWNER)?;
    let session: &dyn Session<Error = io::Error> = &adapter;
    let rt = runtime()?;
    rt.block_on(async {
        session.set_home_dc_id(4).await?;
        session.set_dc_option(&DcOption { id: 4, ipv4: "192.0.2.4:444".parse().unwrap(),
            ipv6: "[2001:db8::4]:444".parse().unwrap(), auth_key: Some(sample_key()) }).await?;
        session.cache_peers(vec![fixture_self(),fixture_channel()]).await?;
        session.cache_peer(PeerInfo::Channel { id: 601, auth: None, kind: None }).await?;
        for pts in [200,300] {
            session.set_update_state(UpdateState::Channel { id: 601, pts }).await?;
            assert!(matches!(adapter.guarded()?.last_sdk_write, Some(UpdateState::Channel{pts: p, ..}) if p==pts));
        }
        session.set_update_state(UpdateState::All(UpdatesState {pts:999,..Default::default()})).await?;
        assert!(matches!(&adapter.guarded()?.last_sdk_write,Some(UpdateState::All(s)) if s.pts==999));
        assert!(session.updates_state().await?==fixture_checkpoint());
        Ok::<_,io::Error>(())
    })?;
    let blob = fs::read(&path)?;
    let key = sample_key();
    let key_hex: String = key.iter().map(|b| format!("{b:02x}")).collect();
    assert!(!blob.windows(key.len()).any(|w| w == key));
    assert!(!blob.windows(key_hex.len()).any(|w| w == key_hex.as_bytes()));
    assert!(dpapi(&blob[..blob.len() / 2], Transform::Open).is_err());
    for wrong in [
        Scope {
            workspace: Workspace(99),
            ..OWNER
        },
        Scope {
            account: Account(99),
            ..OWNER
        },
        Scope {
            registration_revision: 99,
            ..OWNER
        },
        Scope {
            generation: Generation(99),
            ..OWNER
        },
    ] {
        assert!(
            matches!(ProtectedSession::open(&path, wrong), Err(e) if e.kind()==io::ErrorKind::PermissionDenied)
        );
    }
    // Make the next ciphertext staging file unavailable, then check both disk and cache.
    let staging = path.with_extension("stage");
    fs::create_dir(&staging)?;
    assert!(rt.block_on(session.set_home_dc_id(5)).is_err());
    assert_eq!(session.home_dc_id()?, 4);
    assert!(fs::read(&path)? == blob);
    fs::remove_dir(&staging)?;

    let child = Command::new(std::env::current_exe()?)
        .arg("session-reopen")
        .arg(&path)
        .status()?;
    if !child.success() {
        return Err(io::Error::other("fresh process reconstruction failed").into());
    }
    // Simulate the sole owner rotating its durable generation. All inherited handles share this lock.
    let late = session.set_home_dc_id(5);
    adapter.mutate(|s| s.scope.generation = Generation(5))?;
    let rotated = fs::read(&path)?;
    assert!(matches!(rt.block_on(late), Err(e) if e.kind()==io::ErrorKind::PermissionDenied));
    assert!(fs::read(&path)? == rotated);
    let current = ProtectedSession::open(
        &path,
        Scope {
            generation: Generation(5),
            ..OWNER
        },
    )?;
    assert_eq!(current.home_dc_id()?, 4);
    fs::remove_file(&path)?;
    fs::remove_dir(dir)?;
    println!(
        "PASS current-user DPAPI, four wrong bindings, damaged envelope, discovery/bulk proposals, failed write isolation and stale write fencing"
    );
    Ok(())
}
