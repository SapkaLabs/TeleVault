use std::{
    io,
    net::{Ipv4Addr, Ipv6Addr, SocketAddr, SocketAddrV4, SocketAddrV6},
    os::windows::io::AsRawSocket,
    ptr::null,
    sync::Arc,
};

use socket2::{Domain, Protocol, Socket, Type};
use tokio::{
    net::TcpListener,
    sync::{mpsc, oneshot},
    task::JoinSet,
};
use windows_sys::Win32::{
    Networking::WinSock::{SO_EXCLUSIVEADDRUSE, SOL_SOCKET, setsockopt},
    System::Com::{
        COINIT_APARTMENTTHREADED, COINIT_DISABLE_OLE1DDE, CoInitializeEx, CoUninitialize,
    },
    UI::{
        Shell::ShellExecuteW,
        WindowsAndMessaging::{MB_ICONERROR, MB_ICONINFORMATION, MessageBoxW, SW_SHOWNORMAL},
    },
};

use crate::{
    access::{Access, AccessError},
    accounts::{
        Accounts, credentials::Credentials, telegram::Telegram, transport::TransportFactory,
    },
    archive::ArchiveError,
    http,
};
use security::{WindowsOwner, wide};

mod desktop;
pub(crate) mod media;
mod media_work;
mod network;
mod pipe;
pub(crate) mod security;
mod storage;

#[cfg(test)]
mod tests;

#[derive(Debug, thiserror::Error)]
pub enum LaunchError {
    #[error(
        "TeleVault could not launch safely. Check the Windows profile, archive access, and local networking. Windows error: {0}"
    )]
    Windows(#[from] io::Error),
    #[error(
        "Choose a new local archive only before the first launch. Use the offline recovery procedure for an existing archive."
    )]
    ArchiveAlreadyConfigured,
    #[error(
        "Choose an archive folder separate from the TeleVault executable folder. To relocate an existing archive, use --move-archive with a separate destination."
    )]
    ArchiveInProgramFolder,
    #[error(
        "The configured archive drive or folder is unavailable. Reconnect it and reopen TeleVault."
    )]
    ArchiveUnavailable,
    #[error(
        "Use --archive-folder, --copy-archive, or --move-archive followed by a local folder. To recover a copy, use --restore-archive followed by the backup folder and a separate destination."
    )]
    LaunchArguments,
    #[error(
        "The recovery copy does not match this archive. Keep the source and choose a different destination or restore the correct copy."
    )]
    RecoveryMismatch,
    #[error(transparent)]
    BrowserAccess(#[from] AccessError),
    #[error(transparent)]
    Archive(#[from] ArchiveError),
    #[error(
        "The archive already has a writer. Close the other TeleVault process before opening it again."
    )]
    ArchiveBusy,
    #[error(
        "The archive or its identity could not be verified. Restore the configured archive before retrying."
    )]
    ArchiveIdentity,
}

struct Listeners {
    ipv4: TcpListener,
    ipv6: TcpListener,
    port: u16,
}

impl Listeners {
    fn bind(requested_port: u16) -> io::Result<Self> {
        let ipv4 = bind(SocketAddrV4::new(Ipv4Addr::LOCALHOST, requested_port).into())?;
        let port = ipv4.local_addr()?.port();
        let ipv6 = bind(SocketAddrV6::new(Ipv6Addr::LOCALHOST, port, 0, 0).into())?;
        Ok(Self { ipv4, ipv6, port })
    }

    async fn serve(self, router: axum::Router) -> io::Result<()> {
        let connections = Arc::new(tokio::sync::Semaphore::new(64));
        tokio::join!(
            network::serve(self.ipv4, router.clone(), Arc::clone(&connections)),
            network::serve(self.ipv6, router, connections)
        );
        Ok(())
    }
}

fn bind(address: SocketAddr) -> io::Result<TcpListener> {
    let socket = Socket::new(
        Domain::for_address(address),
        Type::STREAM,
        Some(Protocol::TCP),
    )?;
    let flag = 1_i32;
    let status = unsafe {
        setsockopt(
            socket.as_raw_socket() as usize,
            SOL_SOCKET,
            SO_EXCLUSIVEADDRUSE,
            (&raw const flag).cast(),
            size_of::<i32>() as i32,
        )
    };
    if status != 0 {
        return Err(io::Error::last_os_error());
    }
    if address.is_ipv6() {
        socket.set_only_v6(true)?;
    }
    socket.set_nonblocking(true)?;
    socket.bind(&address.into())?;
    socket.listen(64)?;
    TcpListener::from_std(socket.into())
}

pub async fn launch() -> Result<(), LaunchError> {
    let arguments: Vec<_> = std::env::args_os().skip(1).collect();
    let owner = WindowsOwner::current()?;
    let name = owner.pipe_name();
    let profile = security::local_app_data()?.join("TeleVault");
    let selected = match arguments.as_slice() {
        [] => None,
        [option, path] if option == "--archive-folder" => Some(std::path::Path::new(path)),
        [option, path] if option == "--copy-archive" || option == "--move-archive" => {
            let pipe::Instance::First(_pipe) = pipe::connect_or_claim(&owner, &name, false).await?
            else {
                return Err(LaunchError::ArchiveBusy);
            };
            let move_archive = option == "--move-archive";
            storage::recovery::copy(&owner, &profile, std::path::Path::new(path), move_archive)?;
            let message = if move_archive {
                "The verified archive is selected. The source was kept. Open TeleVault to use the destination."
            } else {
                "The archive copy is verified. Keep it in a private location."
            };
            show_recovery_result(message);
            return Ok(());
        }
        [option, backup, destination] if option == "--restore-archive" => {
            let pipe::Instance::First(_pipe) = pipe::connect_or_claim(&owner, &name, false).await?
            else {
                return Err(LaunchError::ArchiveBusy);
            };
            storage::recovery::restore(
                &owner,
                &profile,
                std::path::Path::new(backup),
                std::path::Path::new(destination),
            )?;
            show_recovery_result(
                "Archive restored. Open TeleVault and verify the Telegram accounts again before capture.",
            );
            return Ok(());
        }
        _ => return Err(LaunchError::LaunchArguments),
    };
    run_instance(
        &owner,
        &name,
        storage::ProfileFolders {
            profile: &profile,
            initial_archive: selected,
        },
        Arc::new(Telegram),
        |_| async { Ok(()) },
        |url| open_browser(&url),
        InstanceUi::Desktop,
    )
    .await
}

enum InstanceUi {
    Desktop,
    #[cfg(test)]
    Fixture {
        shutdown: oneshot::Receiver<()>,
        native_window: bool,
    },
}

impl InstanceUi {
    async fn external_shutdown(self) -> io::Result<()> {
        match self {
            Self::Desktop => tokio::signal::ctrl_c().await,
            #[cfg(test)]
            Self::Fixture { shutdown, .. } => shutdown.await.map_err(io::Error::other),
        }
    }
}

async fn run_instance<P: std::future::Future<Output = Result<(), LaunchError>>>(
    owner: &WindowsOwner,
    name: &str,
    folders: storage::ProfileFolders<'_>,
    factory: Arc<dyn TransportFactory>,
    prepare: impl FnOnce(crate::archive::Archive) -> P,
    browser: impl Fn(String) -> io::Result<()> + Send + Sync + 'static,
    ui: InstanceUi,
) -> Result<(), LaunchError> {
    let pipe::Instance::First(pipe) =
        pipe::connect_or_claim(owner, name, folders.initial_archive.is_none()).await?
    else {
        return Ok(());
    };

    let (commands, mut requests) = mpsc::channel(8);
    let mut window = match ui {
        InstanceUi::Desktop => Some(desktop::Desktop::open(commands.clone()).await?),
        #[cfg(test)]
        InstanceUi::Fixture {
            native_window: true,
            ..
        } => Some(desktop::Desktop::open(commands.clone()).await?),
        #[cfg(test)]
        InstanceUi::Fixture {
            native_window: false,
            ..
        } => None,
    };
    let handoff = pipe::serve(owner, pipe, || async {
        commands
            .send(desktop::Command::Activate)
            .await
            .map_err(|_| io::ErrorKind::BrokenPipe.into())
    });
    let (ready, started) = oneshot::channel();
    let service = run_service(owner, folders, factory, prepare, ready);
    let shutdown = ui.external_shutdown();
    tokio::pin!(handoff, service, started, shutdown);

    let browser = Arc::new(browser);
    let mut access = None;
    let mut browser_task = JoinSet::new();
    let mut reopen_pending = false;
    let mut starting = true;
    let mut service_running = true;
    let result = loop {
        tokio::select! {
            outcome = &mut service, if service_running => {
                service_running = false;
                starting = false;
                access = None;
                reopen_pending = false;
                let Some(window) = &window else { break outcome };
                let status = match outcome {
                    Ok(()) => "TeleVault stopped unexpectedly.".into(),
                    Err(error) => error.to_string(),
                };
                window.show(desktop::View { status, open_browser: false });
            }
            ready = &mut started, if starting => {
                starting = false;
                if let Ok(ready) = ready {
                    if let Some(window) = &window {
                        window.show(desktop::View { status: "Started".into(), open_browser: true });
                    }
                    launch_reader(&ready, &browser, &mut browser_task);
                    access = Some(ready);
                }
            }
            Some(command) = requests.recv() => {
                match command {
                    desktop::Command::Exit => break Ok(()),
                    desktop::Command::Activate => {
                        if let Some(window) = &window { window.activate(); }
                    }
                    desktop::Command::OpenBrowser => {}
                }
                if let Some(access) = &access {
                    if browser_task.is_empty() {
                        launch_reader(access, &browser, &mut browser_task);
                    } else {
                        reopen_pending = true;
                    }
                }
            }
            Some(outcome) = browser_task.join_next(), if !browser_task.is_empty() => {
                let outcome = outcome.map_err(io::Error::other).and_then(|result| result);
                if let Some(window) = &window {
                    if access.is_some() {
                        let status = match outcome {
                            Ok(()) => "Started".into(),
                            Err(error) => format!("Started\n{error}. Use Open browser to try again."),
                        };
                        window.show(desktop::View { status, open_browser: true });
                    }
                } else if let Err(error) = outcome {
                    break Err(error.into());
                }
                if let Some(access) = &access
                    && std::mem::take(&mut reopen_pending)
                {
                    launch_reader(access, &browser, &mut browser_task);
                }
            }
            result = &mut handoff => break result.map_err(Into::into),
            result = &mut shutdown => break result.map_err(Into::into),
            result = async {
                match &mut window {
                    Some(window) => window.closed().await,
                    None => std::future::pending().await,
                }
            } => return result.map_err(Into::into),
        }
    };
    if let Some(window) = window {
        window.finish().await?;
    }
    result
}

fn launch_reader(
    access: &Access,
    browser: &Arc<impl Fn(String) -> io::Result<()> + Send + Sync + 'static>,
    tasks: &mut JoinSet<io::Result<()>>,
) {
    let url = access.launch_url().map_err(io::Error::other);
    let browser = Arc::clone(browser);
    tasks.spawn_blocking(move || browser(url?));
}

async fn run_service<P: std::future::Future<Output = Result<(), LaunchError>>>(
    owner: &WindowsOwner,
    folders: storage::ProfileFolders<'_>,
    factory: Arc<dyn TransportFactory>,
    prepare: impl FnOnce(crate::archive::Archive) -> P,
    ready: oneshot::Sender<Arc<Access>>,
) -> Result<(), LaunchError> {
    let listeners = Listeners::bind(0)?;
    let access = Arc::new(Access::for_port(listeners.port)?);
    let archive = storage::open(owner, folders.profile, folders.initial_archive).await?;
    prepare(archive.clone()).await?;
    let private = folders.profile.join("protected");
    owner.private_directory(&private, true)?;
    let credentials = Credentials::new(private, archive.identity().to_string())?;
    owner.private_directory(credentials.directory(), true)?;
    let accounts = Accounts::open(archive.clone(), credentials, factory).await?;
    let media = Arc::new(media::MediaStore::new(
        archive.directory(),
        archive.identity().to_string(),
        owner.clone(),
    ));
    if !archive.media_store_initialized().await? && media.initialize().is_ok() {
        archive.mark_media_store_initialized().await?;
    }
    let router = http::router(
        Arc::clone(&access),
        archive.clone(),
        accounts.clone(),
        Arc::clone(&media),
    );
    let workers = Arc::new(media_work::ArchiveWorkers {
        archive: archive.clone(),
        accounts: accounts.clone(),
        media,
    });
    let scheduler = crate::work::Scheduler::new(archive.clone(), workers.clone());
    let (_keep_scheduler_running, shutdown_worker) = tokio::sync::watch::channel(false);

    let _ = ready.send(access);

    tokio::select! {
        result = listeners.serve(router) => result?,
        result = reconcile_policy(archive) => result?,
        result = accounts.supervise_capture() => result?,
        result = scheduler.run(shutdown_worker) => result?,
        result = workers.recheck_storage() => result?,
    }
    Ok(())
}

async fn reconcile_policy(archive: crate::archive::Archive) -> Result<(), ArchiveError> {
    let mut ticks = tokio::time::interval(std::time::Duration::from_secs(1));
    ticks.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    let mut changes = archive.subscribe();
    loop {
        match archive.acknowledge_policies().await {
            Ok(()) | Err(ArchiveError::WriterUnavailable) => {}
            Err(error) => return Err(error),
        }
        tokio::select! {
            _ = ticks.tick() => {}
            _ = changes.recv() => {}
        }
    }
}

fn open_browser(url: &str) -> io::Result<()> {
    let url = wide(url);
    let operation = wide("open");
    // ShellExecuteW can delegate to the default handler through COM.
    let status = unsafe {
        CoInitializeEx(
            null(),
            (COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE) as u32,
        )
    };
    if status < 0 {
        return Err(io::Error::other(
            "Windows could not initialize the default browser handler",
        ));
    }
    let result = unsafe {
        ShellExecuteW(
            std::ptr::null_mut(),
            operation.as_ptr(),
            url.as_ptr(),
            null(),
            null(),
            SW_SHOWNORMAL,
        )
    };
    unsafe { CoUninitialize() };
    if result as usize > 32 {
        Ok(())
    } else {
        Err(io::Error::other(
            "Windows could not open the default browser",
        ))
    }
}

fn show_recovery_result(message: &str) {
    let message = wide(message);
    let title = wide("TeleVault archive recovery");
    unsafe {
        MessageBoxW(
            std::ptr::null_mut(),
            message.as_ptr(),
            title.as_ptr(),
            MB_ICONINFORMATION,
        )
    };
}

pub fn show_launch_error(message: &str) {
    let message = wide(message);
    let title = wide("TeleVault could not start");
    unsafe {
        MessageBoxW(
            std::ptr::null_mut(),
            message.as_ptr(),
            title.as_ptr(),
            MB_ICONERROR,
        )
    };
}
