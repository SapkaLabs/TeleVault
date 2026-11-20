use std::{
    env,
    io::{self, BufRead, Write},
    path::PathBuf,
};

use serde::Deserialize;
use serde_json::{Value, json};
use tokio::sync::oneshot;

use super::{LaunchError, WindowsOwner, run_instance};
use crate::archive::{ArchiveError, SyntheticSource};

#[tokio::test]
async fn stopping_releases_the_service_and_restarting_requires_a_fresh_browser_grant() {
    use super::service::{Event, Service};
    use std::{fs::OpenOptions, sync::Arc, time::Duration};
    use tokio::{net::TcpStream, time::timeout};

    async fn ready(service: &mut Service) -> Arc<crate::access::Access> {
        match timeout(Duration::from_secs(10), service.next())
            .await
            .unwrap()
        {
            Some(Event::Ready(access)) => access,
            _ => panic!("the service did not become ready"),
        }
    }

    async fn stopped(service: &mut Service) {
        match timeout(Duration::from_secs(10), service.next())
            .await
            .unwrap()
        {
            Some(Event::Finished {
                configured: true,
                outcome,
            }) => outcome.unwrap(),
            _ => panic!("the service did not finish cleanup"),
        }
    }

    let directory = tempfile::tempdir().unwrap();
    let profile = directory.path().join("profile");
    let owner = WindowsOwner::current().unwrap();
    let factory = Arc::new(crate::accounts::tests::FixtureTelegram);
    let folders = || super::storage::ProfileFolders {
        profile: &profile,
        initial_archive: None,
    };
    let (archive_sender, archive_receiver) = oneshot::channel();
    let mut first = Service::start(
        &owner,
        folders(),
        factory.clone(),
        Some(move |archive| async move {
            assert!(archive_sender.send(archive).is_ok());
            Ok(())
        }),
    )
    .unwrap();
    let access = ready(&mut first).await;
    let archive = archive_receiver.await.unwrap();
    let launch = access.launch_url().unwrap();
    let bootstrap = launch.rsplit_once('#').unwrap().1;
    let bearer = access.exchange(bootstrap).unwrap();
    let revocation = access.authorize(&bearer).await.unwrap().revoked();
    let port = access
        .host()
        .rsplit_once(':')
        .unwrap()
        .1
        .parse::<u16>()
        .unwrap();
    assert!(
        TcpStream::connect((std::net::Ipv4Addr::LOCALHOST, port))
            .await
            .is_ok()
    );
    assert!(
        TcpStream::connect((std::net::Ipv6Addr::LOCALHOST, port))
            .await
            .is_ok()
    );

    first.stop();
    stopped(&mut first).await;
    assert!(*revocation.borrow());
    assert!(access.launch_url().is_err());
    assert!(access.authorize(&bearer).await.is_err());
    assert!(
        TcpStream::connect((std::net::Ipv4Addr::LOCALHOST, port))
            .await
            .is_err()
    );
    assert!(
        TcpStream::connect((std::net::Ipv6Addr::LOCALHOST, port))
            .await
            .is_err()
    );
    assert!(matches!(
        archive.sqlite_runtime().await,
        Err(ArchiveError::WriterUnavailable)
    ));
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .open(archive.directory().join("writer.lock"))
        .unwrap();
    lock.try_lock()
        .expect("stopped service released the operating system writer lock");
    drop(lock);

    let mut second =
        Service::start(&owner, folders(), factory, Some(|_| async { Ok(()) })).unwrap();
    let access = ready(&mut second).await;
    assert_ne!(access.origin(), launch.split_once("/open/").unwrap().0);
    assert!(access.exchange(bootstrap).is_err());
    assert!(access.authorize(&bearer).await.is_err());
    let new_launch = access.launch_url().unwrap();
    let new_bearer = access
        .exchange(new_launch.rsplit_once('#').unwrap().1)
        .unwrap();
    assert!(access.authorize(&new_bearer).await.is_ok());
    second.stop();
    stopped(&mut second).await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn owner_accepts_relaunch_while_the_service_is_starting() {
    let owner = WindowsOwner::current().unwrap();
    let name = format!(
        "{}-{}",
        owner.pipe_name(),
        hex::encode(crate::access::random::<16>().unwrap())
    );
    let directory = tempfile::tempdir().unwrap();
    let profile = directory.path().join("profile");
    let (preparing, waiting_for_start) = oneshot::channel();
    let (finish_startup, pending_startup) = oneshot::channel();
    let (shutdown, stop) = oneshot::channel();
    let (opened, mut launches) = tokio::sync::mpsc::unbounded_channel();
    let resident = run_instance(
        &owner,
        &name,
        super::storage::ProfileFolders {
            profile: &profile,
            initial_archive: None,
        },
        std::sync::Arc::new(crate::accounts::tests::FixtureTelegram),
        |_| async move {
            preparing.send(()).unwrap();
            pending_startup.await.unwrap();
            Ok(())
        },
        move |url| opened.send(url).map_err(io::Error::other),
        super::InstanceUi::Fixture {
            shutdown: stop,
            native_window: false,
        },
    );
    let second_launch = async {
        waiting_for_start.await.unwrap();
        let activate = || super::pipe::connect_or_claim(&owner, &name, true);
        assert!(matches!(
            activate().await.unwrap(),
            super::pipe::Instance::Existing
        ));
        assert!(launches.try_recv().is_err());
        finish_startup.send(()).unwrap();
        let initial = launches.recv().await.unwrap();
        assert!(matches!(
            activate().await.unwrap(),
            super::pipe::Instance::Existing
        ));
        let reopened = launches.recv().await.unwrap();
        assert!(initial != reopened, "relaunch must mint a fresh grant");
        shutdown.send(()).unwrap();
    };
    let (result, ()) = tokio::time::timeout(std::time::Duration::from_secs(10), async {
        tokio::join!(resident, second_launch)
    })
    .await
    .unwrap();
    result.unwrap();
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "snake_case", deny_unknown_fields)]
enum Action {
    Commit { text: String },
    Rollback { text: String },
    RotateStream,
    SeedWork { crashed: bool },
    SeedTimeline { first: i64, count: i64 },
    Shutdown,
}

#[tokio::test]
#[ignore = "invoked in a disposable Windows Sandbox by the package walkthrough"]
async fn seed_reader_walkthrough() {
    let profile =
        PathBuf::from(env::var_os("TV_WALKTHROUGH_PROFILE").expect("walkthrough profile"));
    assert!(profile.is_absolute());
    assert!(!profile.exists(), "the walkthrough needs a fresh profile");
    let owner = WindowsOwner::current().expect("Windows owner");
    let archive = super::storage::open(&owner, &profile, None)
        .await
        .expect("private archive");
    archive
        .seed_walkthrough()
        .await
        .expect("walkthrough observations");
}

#[tokio::test]
#[ignore = "invoked in a disposable Windows Sandbox by storage qualification"]
async fn seed_recovery_walkthrough() {
    let profile =
        PathBuf::from(env::var_os("TV_WALKTHROUGH_PROFILE").expect("walkthrough profile"));
    assert!(profile.is_absolute());
    assert!(!profile.exists(), "the walkthrough needs a fresh profile");
    let owner = WindowsOwner::current().unwrap();
    let archive = super::storage::open(&owner, &profile, None).await.unwrap();
    archive.seed_walkthrough().await.unwrap();
    let store =
        super::media::MediaStore::new(archive.directory(), archive.identity().to_owned(), owner);
    store.initialize().unwrap();
    archive.mark_media_store_initialized().await.unwrap();
    archive.seed_recovery_walkthrough(&store).await.unwrap();
}

#[tokio::test]
#[ignore = "prepares synthetic media work in the disposable Windows A15 guest"]
async fn seed_a15_end_session() {
    assert_eq!(env::var("COMPUTERNAME").as_deref(), Ok("TV-A15-GUEST"));
    assert_eq!(env::var("USERNAME").as_deref(), Ok("VaultFixture"));
    let profile = super::security::local_app_data().unwrap().join("TeleVault");
    assert!(!profile.exists(), "the walkthrough needs a fresh profile");
    let verification_chunks = env::var("TV_A15_VERIFY_CHUNKS")
        .map(|value| value.parse::<usize>().unwrap())
        .unwrap_or(2048);
    assert!((1..=4096).contains(&verification_chunks));
    let owner = WindowsOwner::current().unwrap();
    let archive = super::storage::open(&owner, &profile, None).await.unwrap();
    archive.seed_walkthrough().await.unwrap();
    let store =
        super::media::MediaStore::new(archive.directory(), archive.identity().to_owned(), owner);
    store.initialize().unwrap();
    archive.mark_media_store_initialized().await.unwrap();
    archive.seed_recovery_walkthrough(&store).await.unwrap();
    archive
        .seed_a15_media(&store, verification_chunks)
        .await
        .unwrap();
    archive.close().unwrap();
}

#[test]
#[ignore = "marks only the disposable relocated archive in the offline Windows Sandbox"]
fn mark_disposable_archive_incompatible() {
    assert_eq!(env::var("USERNAME").as_deref(), Ok("WDAGUtilityAccount"));
    assert_eq!(
        env::var("TV_DISPOSABLE_STORAGE_VOLUME").as_deref(),
        Ok("Q:")
    );
    let directory = PathBuf::from(r"Q:\Archive");
    assert!(directory.join("recovery-verified.json").is_file());
    let lock = std::fs::OpenOptions::new()
        .read(true)
        .write(true)
        .open(directory.join("writer.lock"))
        .unwrap();
    lock.try_lock().expect("offline disposable archive");
    let database = rusqlite::Connection::open_with_flags(
        directory.join("archive.sqlite3"),
        rusqlite::OpenFlags::SQLITE_OPEN_READ_WRITE,
    )
    .unwrap();
    database.pragma_update(None, "user_version", 9999).unwrap();
}

#[tokio::test]
#[ignore = "checks the synthetic archive restored by a second disposable Windows owner"]
async fn verify_disposable_second_owner_restore() {
    use crate::accounts::model::{Phase, Problem};
    use crate::archive::{AccountId, AccountScope, WorkspaceId};
    use crate::work::WorkKind;

    assert_eq!(env::var("USERNAME").as_deref(), Ok("TVFixtureSecond"));
    let profile = PathBuf::from(env::var_os("TV_WALKTHROUGH_PROFILE").unwrap());
    assert!(profile.join("archive.locator").is_file());
    assert!(!profile.join("protected").exists());
    let owner = WindowsOwner::current().unwrap();
    let archive = super::storage::open(&owner, &profile, None).await.unwrap();
    assert_eq!(
        archive.directory(),
        std::path::Path::new(r"Q:\Second\Restored")
    );
    let (registration, entries) = archive.authorizations().await.unwrap();
    assert!(registration.is_none());
    assert_eq!(entries.len(), 1);
    let entry = &entries[0];
    assert_eq!(entry.name, "Pine");
    assert_eq!(entry.record.telegram_user, Some(61));
    assert!(entry.record.attempt.is_none());
    assert!(entry.record.registration.is_none());
    assert!(entry.record.generation > 1);
    assert!(matches!(
        entry.record.phase,
        Phase::Interrupted {
            problem: Problem::FreshLoginRequired
        }
    ));
    let scope = AccountScope {
        workspace: WorkspaceId::LOCAL,
        account: AccountId(1),
    };
    assert!(archive.start_live(scope, 1).await.unwrap().is_none());
    assert!(
        archive
            .claim_work(&[WorkKind::Backfill, WorkKind::Media])
            .await
            .unwrap()
            .is_none()
    );
}

// Intentionally run as a separate process. The parent gives this test a disposable Windows profile
// directory and keeps its child IPC pipes private. Shipping binaries have no fixture entry point.
#[tokio::test(flavor = "multi_thread")]
#[ignore = "invoked by the browser harness"]
async fn fixture_process() {
    let profile = PathBuf::from(env::var_os("TV_W1_ROOT").expect("harness profile"));
    let instance = env::var("TV_W1_PIPE_INSTANCE").expect("harness pipe name");
    assert!(profile.is_absolute());
    assert!(instance.len() == 32 && instance.bytes().all(|byte| byte.is_ascii_hexdigit()));
    let owner = WindowsOwner::current().expect("Windows owner");
    let name = format!("{}-{}", owner.pipe_name(), instance);
    let (exit, stop) = oneshot::channel();

    let result = run_instance(
        &owner,
        &name,
        super::storage::ProfileFolders {
            profile: &profile,
            initial_archive: None,
        },
        std::sync::Arc::new(crate::accounts::tests::FixtureTelegram),
        |archive| async move {
            let source = SyntheticSource::mount(archive).await?;
            let runtime = tokio::runtime::Handle::current();
            std::thread::Builder::new()
                .name("fixture-input".into())
                .spawn(move || {
                    runtime.block_on(async {
                        for line in io::stdin().lock().lines().map_while(Result::ok) {
                            let result = match serde_json::from_str::<Action>(&line) {
                                Ok(Action::Commit { text }) => source
                                    .emit(text, "commit")
                                    .await
                                    .map(|(position, committed_millis)| {
                                        json!({
                                            "kind": "commit", "position": position,
                                            "committed_millis": committed_millis,
                                        })
                                    }),
                                Ok(Action::Rollback { text }) => {
                                    match source.emit(text, "rollback").await {
                                        Err(ArchiveError::InjectedFailure) => {
                                            source.checkpoint().await.map(|position| {
                                                json!({
                                                    "kind": "rollback", "position": position,
                                                })
                                            })
                                        }
                                        _ => Err(ArchiveError::InvalidBatch),
                                    }
                                }
                                Ok(Action::RotateStream) => source
                                    .rotate_stream()
                                    .await
                                    .map(|()| json!({ "kind": "rotated" })),
                                Ok(Action::SeedWork { crashed }) => {
                                    source.seed_work(crashed).await.map(|id| {
                                        json!({
                                            "kind": "work", "id": id,
                                        })
                                    })
                                }
                                Ok(Action::SeedTimeline { first, count }) => source
                                    .seed_timeline(first, count)
                                    .await
                                    .map(|()| json!({ "kind": "timeline" })),
                                Ok(Action::Shutdown) => break,
                                Err(_) => Err(ArchiveError::InvalidBatch),
                            };
                            let result = match (result, source.cursor().await) {
                                (Ok(mut outcome), Ok(cursor)) => {
                                    outcome["cursor"] = json!(cursor);
                                    outcome
                                }
                                _ => json!({ "kind": "fixture_error" }),
                            };
                            if respond(result).is_err() {
                                break;
                            }
                        }
                    });
                    let _ = exit.send(());
                })?;
            Ok::<_, LaunchError>(())
        },
        |url| respond(json!({ "kind": "launch", "url": url })),
        super::InstanceUi::Fixture {
            shutdown: stop,
            native_window: env::var_os("TV_W1_NATIVE_DESKTOP").as_deref() == Some("1".as_ref()),
        },
    )
    .await;
    assert!(result.is_ok(), "{result:?}");
}

fn respond(message: Value) -> io::Result<()> {
    let mut stream = io::stdout().lock();
    writeln!(stream, "TV_W1 {message}")?;
    stream.flush()
}

#[tokio::test]
async fn local_grants_are_one_use_and_can_be_revoked() {
    let access = crate::access::Access::for_port(54321).expect("first instance");
    let other = crate::access::Access::for_port(54321).expect("other instance");
    assert_ne!(access.origin(), other.origin());
    let launch = access.launch_url().expect("launch url");
    let (_, code) = launch.split_once('#').expect("fragment");
    assert!(other.exchange(code).is_err());
    let bearer = access.exchange(code).expect("valid bootstrap");
    assert!(access.exchange(code).is_err());
    let grant = access.authorize(&bearer).await.expect("valid grant");
    access.revoke(&bearer).await.expect("revoke");
    assert!(!grant.is_active().await);
    assert!(access.authorize(&bearer).await.is_err());
}

#[tokio::test]
async fn archive_rejects_a_missing_previously_initialized_root() {
    let owner = WindowsOwner::current().expect("Windows owner");
    let temporary = tempfile::tempdir().expect("disposable profile parent");
    let profile = temporary.path().join("profile");
    let archive = super::storage::open(&owner, &profile, None)
        .await
        .expect("private archive");
    drop(archive);
    let archive_root = profile.join("archive");
    let moved = profile.join("offline");
    for _ in 0..100 {
        if std::fs::rename(&archive_root, &moved).is_ok() {
            break;
        }
        tokio::time::sleep(std::time::Duration::from_millis(10)).await;
    }
    assert!(moved.exists());
    assert!(super::storage::open(&owner, &profile, None).await.is_err());
    assert!(!archive_root.exists());
}

#[tokio::test]
async fn occupied_ports_fail_closed_and_release_a_partially_bound_pair() {
    use super::{Listeners, bind};
    use std::net::{Ipv4Addr, Ipv6Addr, SocketAddr, SocketAddrV4, SocketAddrV6};

    for occupied in [
        SocketAddr::from(SocketAddrV4::new(Ipv4Addr::LOCALHOST, 0)),
        SocketAddr::from(SocketAddrV6::new(Ipv6Addr::LOCALHOST, 0, 0, 0)),
    ] {
        let unrelated = bind(occupied).unwrap();
        let port = unrelated.local_addr().unwrap().port();
        let rejected = Listeners::bind(port)
            .err()
            .expect("an occupied port cannot launch the reader");
        assert!(matches!(
            rejected.kind(),
            io::ErrorKind::AddrInUse | io::ErrorKind::PermissionDenied
        ));
        let open_side = if occupied.is_ipv4() {
            SocketAddr::from(SocketAddrV6::new(Ipv6Addr::LOCALHOST, port, 0, 0))
        } else {
            SocketAddr::from(SocketAddrV4::new(Ipv4Addr::LOCALHOST, port))
        };
        let other_family = bind(open_side).expect("a failed launch leaves no partial listener");
        drop(other_family);
        drop(unrelated);
        let bound = Listeners::bind(port).unwrap();
        assert_eq!(bound.ipv4.local_addr().unwrap().port(), port);
        assert_eq!(bound.ipv6.local_addr().unwrap().port(), port);
    }
}
