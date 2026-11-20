use std::{
    io,
    net::{Ipv4Addr, Ipv6Addr, SocketAddr, SocketAddrV4, SocketAddrV6},
    os::windows::io::AsRawSocket,
    path::{Path, PathBuf},
    ptr::null,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};

use socket2::{Domain, Protocol, Socket, Type};
#[cfg(test)]
use tokio::sync::oneshot;
use tokio::{
    net::TcpListener,
    sync::{mpsc, watch},
    task::{JoinHandle, JoinSet},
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
    accounts::{telegram::Telegram, transport::TransportFactory},
    archive::ArchiveError,
};
use security::{WindowsOwner, wide};
use service::Service;
use storage::recovery::{self, MoveProgress};

mod desktop;
pub(crate) mod media;
mod media_work;
mod network;
mod pipe;
pub(crate) mod security;
mod service;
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
    #[error("Choose an archive location outside the TeleVault executable folder.")]
    ArchiveInProgramFolder,
    #[error(
        "Choose a different containing folder. Its TeleVault Archive subfolder must be new or an existing private recovery copy."
    )]
    MoveDestinationPrivate,
    #[error(
        "The archive move was interrupted. Start TeleVault to check the selected folder before trying again."
    )]
    MoveInterrupted,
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

enum ServiceStatus {
    Starting { open_reader: bool },
    Started(Arc<Access>),
    Stopping,
    Stopped,
    Unavailable,
}

enum Relocation {
    WaitingForStop(PathBuf),
    Copying(ArchiveMove),
}

struct ArchiveMove {
    cancel: Arc<AtomicBool>,
    progress: watch::Receiver<MoveProgress>,
    worker: JoinHandle<Result<(), LaunchError>>,
}

enum MoveEvent {
    Progress(MoveProgress),
    Finished(Result<(), LaunchError>),
}

impl ArchiveMove {
    fn start(owner: &WindowsOwner, profile: &Path, destination: PathBuf) -> Self {
        let owner = owner.clone();
        let profile = profile.to_owned();
        let cancel = Arc::new(AtomicBool::new(false));
        let worker_cancel = Arc::clone(&cancel);
        let (report, progress) = watch::channel(MoveProgress::Preparing);
        let worker = tokio::task::spawn_blocking(move || {
            recovery::copy_observed(&owner, &profile, &destination, true, &mut |phase| {
                if worker_cancel.load(Ordering::Acquire) {
                    return Err(LaunchError::MoveInterrupted);
                }
                let displayed = match phase {
                    MoveProgress::Copying(bytes) => {
                        MoveProgress::Copying(bytes / (1024 * 1024) * (1024 * 1024))
                    }
                    phase => phase,
                };
                report.send_if_modified(|current| {
                    if *current == displayed {
                        return false;
                    }
                    *current = displayed;
                    true
                });
                Ok(())
            })
        });
        Self {
            cancel,
            progress,
            worker,
        }
    }

    async fn next(&mut self) -> MoveEvent {
        tokio::select! {
            result = &mut self.worker => MoveEvent::Finished(
                result.unwrap_or_else(|error| Err(io::Error::other(error).into())),
            ),
            Ok(()) = self.progress.changed() => MoveEvent::Progress(*self.progress.borrow_and_update()),
        }
    }
}

async fn run_instance<P: std::future::Future<Output = Result<(), LaunchError>> + Send + 'static>(
    owner: &WindowsOwner,
    name: &str,
    mut folders: storage::ProfileFolders<'_>,
    factory: Arc<dyn TransportFactory>,
    prepare: impl FnOnce(crate::archive::Archive) -> P + Send + 'static,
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
    let mut handoff = Box::pin(pipe::serve(owner, pipe, || async {
        commands
            .send(desktop::Command::Activate)
            .await
            .map_err(|_| io::ErrorKind::BrokenPipe.into())
    }));
    let end_session = window.as_ref().map(desktop::Desktop::end_session);
    let session_committed = || {
        end_session
            .as_ref()
            .is_some_and(|session| session.committed())
    };
    let os_shutdown = async {
        match &end_session {
            Some(session) => session.requested().await,
            None => std::future::pending().await,
        }
    };
    let shutdown = ui.external_shutdown();
    tokio::pin!(os_shutdown, shutdown);

    let browser = Arc::new(browser);
    refresh_folder(window.as_ref(), folders.profile);
    let mut service = None::<Service>;
    let mut relocation = None;
    let mut prepare = Some(prepare);
    let mut status = ServiceStatus::Stopped;
    let mut browser_task = JoinSet::new();
    let mut reopen_pending = false;
    let mut start_requested = true;
    let mut initial_launch = true;
    let mut exiting: Option<Result<(), LaunchError>> = None;
    let result = loop {
        if session_committed() {
            exiting.get_or_insert(Ok(()));
        }
        if exiting.is_some() {
            match &relocation {
                Some(Relocation::WaitingForStop(_)) => relocation = None,
                Some(Relocation::Copying(task)) => task.cancel.store(true, Ordering::Release),
                None => {}
            }
            stop_service(&mut service, &mut status, window.as_ref());
        }
        if service.is_none()
            && relocation.is_none()
            && let Some(exit) = exiting.take()
        {
            break exit;
        }
        if std::mem::take(&mut start_requested) {
            let open_reader = std::mem::take(&mut initial_launch);
            match Service::start(
                owner,
                storage::ProfileFolders {
                    profile: folders.profile,
                    initial_archive: folders.initial_archive,
                },
                Arc::clone(&factory),
                prepare.take(),
            ) {
                Ok(starting) => {
                    service = Some(starting);
                    status = ServiceStatus::Starting { open_reader };
                    display(window.as_ref(), "Starting TeleVault…", None);
                }
                Err(error) if window.is_some() => {
                    display(
                        window.as_ref(),
                        &error.to_string(),
                        Some(desktop::ServiceControl::Start),
                    );
                }
                Err(error) => break Err(error.into()),
            }
        }
        tokio::select! {
            event = async { service.as_mut().unwrap().next().await }, if service.is_some() => {
                match event {
                    Some(service::Event::Ready(access)) => {
                        if let ServiceStatus::Starting { open_reader } = status {
                            refresh_folder(window.as_ref(), folders.profile);
                            display(window.as_ref(), "Started", Some(desktop::ServiceControl::Stop));
                            if open_reader {
                                launch_reader(&access, &browser, &mut browser_task);
                            }
                            status = ServiceStatus::Started(access);
                        } else {
                            access.close();
                        }
                    }
                    Some(service::Event::Finished { configured, outcome }) => {
                        service = None;
                        let stopped = matches!(status, ServiceStatus::Stopping);
                        status = ServiceStatus::Stopped;
                        reopen_pending = false;
                        if configured { folders.initial_archive = None; }
                        if let Some(exit) = &mut exiting {
                            if exit.is_ok() { *exit = outcome; }
                        } else if let Some(Relocation::WaitingForStop(destination)) = relocation.take() {
                            match outcome {
                                Ok(()) => {
                                    if let Some(window) = &window { window.show_move_progress(MoveProgress::Preparing); }
                                    relocation = Some(Relocation::Copying(ArchiveMove::start(owner, folders.profile, destination)));
                                }
                                Err(error) => {
                                    status = ServiceStatus::Unavailable;
                                    finish_relocation(window.as_ref(), folders.profile, Err(error), None);
                                }
                            }
                        } else if window.is_none() {
                            break outcome;
                        } else {
                            let message = match outcome {
                                Ok(()) if stopped => "Stopped\nStart restores browser access.".into(),
                                Ok(()) => "TeleVault stopped unexpectedly. Select Start to try again.".into(),
                                Err(error) => format!("{error}\nSelect Start to try again."),
                            };
                            display(window.as_ref(), &message, Some(desktop::ServiceControl::Start));
                        }
                    }
                    None => {
                        service = None;
                        let error = io::Error::other("The service exited before confirming archive cleanup. Reopen TeleVault to retry safely.");
                        if window.is_none() || exiting.is_some() { break Err(error.into()); }
                        status = ServiceStatus::Unavailable;
                        if relocation.take().is_some() && let Some(window) = &window {
                            window.finish_move();
                        }
                        display(window.as_ref(), &error.to_string(), None);
                    }
                }
            }
            Some(command) = requests.recv(), if exiting.is_none() => {
                let browser_requested = matches!(command, desktop::Command::Activate | desktop::Command::OpenBrowser);
                match command {
                    desktop::Command::Exit if relocation.is_none() => exiting = Some(Ok(())),
                    desktop::Command::Start if relocation.is_none() && matches!(status, ServiceStatus::Stopped) => {
                        start_requested = true;
                    }
                    desktop::Command::Stop if relocation.is_none() && matches!(status, ServiceStatus::Started(_)) => {
                        stop_service(&mut service, &mut status, window.as_ref());
                        reopen_pending = false;
                    }
                    desktop::Command::Activate => {
                        if let Some(window) = &window { window.activate(); }
                    }
                    desktop::Command::FolderChosen(parent) if relocation.is_none() => {
                        if let Some(window) = &window {
                            let proposal = match status {
                                ServiceStatus::Started(_) | ServiceStatus::Stopped => recovery::propose_move(owner, folders.profile, &parent),
                                _ => Err(io::Error::other("Wait for the service to finish changing state and try again.").into()),
                            };
                            window.confirm_move(proposal, matches!(status, ServiceStatus::Started(_)));
                        }
                    }
                    desktop::Command::MoveConfirmed(destination) if relocation.is_none() => {
                        match status {
                            ServiceStatus::Started(_) => {
                                if let Some(window) = &window { window.stop_for_move(); }
                                relocation = Some(Relocation::WaitingForStop(destination));
                                stop_service(&mut service, &mut status, window.as_ref());
                                reopen_pending = false;
                            }
                            ServiceStatus::Stopped => {
                                display(window.as_ref(), "Stopped", None);
                                if let Some(window) = &window { window.show_move_progress(MoveProgress::Preparing); }
                                relocation = Some(Relocation::Copying(ArchiveMove::start(owner, folders.profile, destination)));
                            }
                            _ => {
                                if let Some(window) = &window { window.finish_move(); }
                            }
                        }
                    }
                    _ => {}
                }
                if browser_requested && relocation.is_none()
                    && let ServiceStatus::Started(access) = &status {
                    if browser_task.is_empty() {
                        launch_reader(access, &browser, &mut browser_task);
                    } else {
                        reopen_pending = true;
                    }
                }
            }
            event = async {
                match &mut relocation {
                    Some(Relocation::Copying(task)) => task.next().await,
                    _ => std::future::pending().await,
                }
            } => match event {
                MoveEvent::Progress(progress) => {
                    if let Some(window) = &window { window.show_move_progress(progress); }
                }
                MoveEvent::Finished(outcome) => {
                    relocation = None;
                    finish_relocation(window.as_ref(), folders.profile, outcome, Some(desktop::ServiceControl::Start));
                }
            },
            Some(outcome) = browser_task.join_next(), if !browser_task.is_empty() => {
                let outcome = outcome.map_err(io::Error::other).and_then(|result| result);
                if let Some(window) = &window {
                    if matches!(status, ServiceStatus::Started(_)) {
                        let status = match outcome {
                            Ok(()) => "Started".into(),
                            Err(error) => format!("Started\n{error}. Use Open browser to try again."),
                        };
                        display(Some(window), &status, Some(desktop::ServiceControl::Stop));
                    }
                } else if let Err(error) = outcome {
                    exiting = Some(Err(error.into()));
                }
                if let ServiceStatus::Started(access) = &status
                    && std::mem::take(&mut reopen_pending)
                {
                    launch_reader(access, &browser, &mut browser_task);
                }
            }
            () = &mut os_shutdown, if exiting.is_none() => exiting = Some(Ok(())),
            result = &mut handoff, if exiting.is_none() => exiting = Some(result.map_err(Into::into)),
            result = &mut shutdown, if exiting.is_none() => exiting = Some(result.map_err(Into::into)),
            result = async {
                match &mut window {
                    Some(window) => window.closed().await,
                    None => std::future::pending().await,
                }
            } => {
                window = None;
                exiting = Some(result.map_err(Into::into));
            }
        }
    };
    // During end-session, release the owner handoff before allowing the
    // window to return from WM_ENDSESSION. On normal exit keep it until the
    // old window has closed.
    let handoff = if session_committed() {
        drop(handoff);
        None
    } else {
        Some(handoff)
    };
    if let Some(session) = &end_session {
        session.completed();
    }
    let window_result = match window {
        Some(window) => window.finish().await,
        None => Ok(()),
    };
    drop(handoff);
    if session_committed() {
        Ok(())
    } else {
        window_result?;
        result
    }
}

fn refresh_folder(window: Option<&desktop::Desktop>, profile: &Path) {
    if let Some(window) = window
        && let Ok(path) = storage::selected_folder(profile)
    {
        window.set_archive_folder(path);
    }
}

fn finish_relocation(
    window: Option<&desktop::Desktop>,
    profile: &Path,
    outcome: Result<(), LaunchError>,
    service: Option<desktop::ServiceControl>,
) {
    refresh_folder(window, profile);
    let message = match outcome {
        Ok(()) => {
            "Stopped\nArchive moved and source kept. Select Start to use the new folder.".into()
        }
        Err(error) if service.is_some() => format!(
            "Stopped\nArchive move failed. {error}\nSelect Start to restore service, or try Change folder again."
        ),
        Err(error) => format!(
            "Archive move could not start because service shutdown failed. {error}\nReopen TeleVault to try again."
        ),
    };
    display(window, &message, service);
    if let Some(window) = window {
        window.finish_move();
    }
}

fn display(
    window: Option<&desktop::Desktop>,
    status: &str,
    service: Option<desktop::ServiceControl>,
) {
    if let Some(window) = window {
        window.show(desktop::View {
            status: status.into(),
            open_browser: matches!(service, Some(desktop::ServiceControl::Stop)),
            service,
        });
    }
}

fn stop_service(
    service: &mut Option<Service>,
    status: &mut ServiceStatus,
    window: Option<&desktop::Desktop>,
) {
    if let Some(service) = service
        && !matches!(status, ServiceStatus::Stopping)
    {
        if let ServiceStatus::Started(access) = status {
            access.close();
        }
        *status = ServiceStatus::Stopping;
        display(window, "Stopping TeleVault…", None);
        service.stop();
    }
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
