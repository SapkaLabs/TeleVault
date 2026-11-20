use std::{future::Future, io, sync::Arc};

use tokio::sync::{mpsc, oneshot, watch};

use crate::{
    access::Access,
    accounts::{Accounts, credentials::Credentials, transport::TransportFactory},
    archive::{Archive, ArchiveError},
    http,
    work::Scheduler,
};

use super::{
    LaunchError, Listeners, WindowsOwner, media::MediaStore, media_work::ArchiveWorkers, storage,
};

pub(super) enum Event {
    Ready(Arc<Access>),
    Finished {
        configured: bool,
        outcome: Result<(), LaunchError>,
    },
}

pub(super) struct Service {
    shutdown: Option<oneshot::Sender<()>>,
    events: mpsc::UnboundedReceiver<Event>,
}

impl Service {
    pub fn start<P>(
        owner: &WindowsOwner,
        folders: storage::ProfileFolders<'_>,
        factory: Arc<dyn TransportFactory>,
        prepare: Option<impl FnOnce(Archive) -> P + Send + 'static>,
    ) -> io::Result<Self>
    where
        P: Future<Output = Result<(), LaunchError>> + Send + 'static,
    {
        let owner = owner.clone();
        let profile = folders.profile.to_path_buf();
        let selected = folders.initial_archive.map(std::path::Path::to_path_buf);
        let (send_events, events) = mpsc::unbounded_channel();
        let (shutdown, stopping) = oneshot::channel();
        std::thread::Builder::new()
            .name("televault-service".into())
            .spawn(move || {
                let mut writer = None;
                let outcome = (|| {
                    // This runtime owns detached network, account and protected-session work as well
                    // as the supervised loops. Shutdown waits for running blocking work to finish.
                    let runtime = tokio::runtime::Builder::new_multi_thread()
                        .enable_all()
                        .thread_name("televault-worker")
                        .build()?;
                    runtime.block_on(serve(
                        &owner,
                        storage::ProfileFolders {
                            profile: &profile,
                            initial_archive: selected.as_deref(),
                        },
                        factory,
                        prepare,
                        &send_events,
                        stopping,
                        &mut writer,
                    ))
                })();
                let configured = writer.is_some();
                let closed = writer.map_or(Ok(()), Archive::close);
                let _ = send_events.send(Event::Finished {
                    configured,
                    outcome: closed.map_err(LaunchError::from).and(outcome),
                });
            })?;
        Ok(Self {
            shutdown: Some(shutdown),
            events,
        })
    }

    pub fn stop(&mut self) {
        if let Some(shutdown) = self.shutdown.take() {
            let _ = shutdown.send(());
        }
    }

    pub async fn next(&mut self) -> Option<Event> {
        self.events.recv().await
    }
}

async fn serve<P: Future<Output = Result<(), LaunchError>>>(
    owner: &WindowsOwner,
    folders: storage::ProfileFolders<'_>,
    factory: Arc<dyn TransportFactory>,
    prepare: Option<impl FnOnce(Archive) -> P>,
    events: &mpsc::UnboundedSender<Event>,
    mut shutdown: oneshot::Receiver<()>,
    writer: &mut Option<Archive>,
) -> Result<(), LaunchError> {
    let listeners = Listeners::bind(0)?;
    let access = Arc::new(Access::for_port(listeners.port)?);
    let archive = storage::open(owner, folders.profile, folders.initial_archive).await?;
    *writer = Some(archive.clone());
    if let Some(prepare) = prepare {
        prepare(archive.clone()).await?;
    }
    let private = folders.profile.join("protected");
    owner.private_directory(&private, true)?;
    let credentials = Credentials::new(private, archive.identity().to_owned())?;
    owner.private_directory(credentials.directory(), true)?;
    let accounts = Accounts::open(archive.clone(), credentials, factory).await?;
    let media = Arc::new(MediaStore::new(
        archive.directory(),
        archive.identity().to_owned(),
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
    let workers = Arc::new(ArchiveWorkers {
        archive: archive.clone(),
        accounts: accounts.clone(),
        media,
    });
    let scheduler = Scheduler::new(archive.clone(), workers.clone());
    let (stop_work, shutdown_worker) = watch::channel(false);

    if events.send(Event::Ready(Arc::clone(&access))).is_err() {
        return Ok(());
    }

    let schedule = scheduler.run(shutdown_worker);
    tokio::pin!(schedule);
    // On Stop, drop the accept loops and source supervision immediately. Wait for the
    // scheduler to publish yielded attempts before tearing down the worker runtime.
    let outcome = tokio::select! {
        biased;
        _ = &mut shutdown => Ok(()),
        result = listeners.serve(router) => result.map_err(LaunchError::from),
        result = reconcile_policy(archive.clone()) => result.map_err(LaunchError::from),
        result = accounts.supervise_capture() => result.map_err(LaunchError::from),
        result = workers.recheck_storage() => result.map_err(LaunchError::from),
        result = &mut schedule => {
            access.close();
            archive.stop_intake();
            return result.map_err(LaunchError::from);
        }
    };
    access.close();
    archive.stop_intake();
    stop_work.send_replace(true);
    let drained = schedule.await;
    outcome.and(drained.map_err(LaunchError::from))
}

async fn reconcile_policy(archive: Archive) -> Result<(), ArchiveError> {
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
