use std::{ffi::c_void, future::Future, io, os::windows::io::AsRawHandle, time::Duration};

use tokio::{
    io::{AsyncReadExt, AsyncWriteExt},
    net::windows::named_pipe::{ClientOptions, NamedPipeClient, NamedPipeServer, ServerOptions},
    time::{sleep, timeout},
};
use windows_sys::Win32::{
    Foundation::{ERROR_ACCESS_DENIED, ERROR_PIPE_BUSY},
    Storage::FileSystem::SECURITY_IDENTIFICATION,
    UI::WindowsAndMessaging::AllowSetForegroundWindow,
};

use super::security::WindowsOwner;

const ACTIVATE: u8 = 1;
const ACCEPTED: u8 = 2;
const RECEIVED: u8 = 3;

pub enum Instance {
    First(NamedPipeServer),
    Existing,
}

pub async fn connect_or_claim(
    owner: &WindowsOwner,
    name: &str,
    activate_existing: bool,
) -> io::Result<Instance> {
    let first = {
        let descriptor = owner.security("", "GA")?;
        let mut attributes = descriptor.attributes();
        let mut options = ServerOptions::new();
        options
            .first_pipe_instance(true)
            .max_instances(1)
            .reject_remote_clients(true)
            .in_buffer_size(64)
            .out_buffer_size(64);
        // The descriptor and attributes outlive the synchronous CreateNamedPipeW call.
        unsafe {
            options
                .create_with_security_attributes_raw(name, (&raw mut attributes).cast::<c_void>())
        }
    };
    match first {
        Ok(pipe) => Ok(Instance::First(pipe)),
        Err(error)
            if matches!(
                error.raw_os_error().map(|code| code as u32),
                Some(ERROR_ACCESS_DENIED | ERROR_PIPE_BUSY)
            ) =>
        {
            if !activate_existing {
                return Err(io::Error::new(
                    io::ErrorKind::AlreadyExists,
                    "Close the running TeleVault before changing or copying its archive folder.",
                ));
            }
            timeout(Duration::from_secs(8), activate(owner, name)).await??;
            Ok(Instance::Existing)
        }
        Err(error) => Err(error),
    }
}

async fn activate(owner: &WindowsOwner, name: &str) -> io::Result<()> {
    let mut client: NamedPipeClient = loop {
        match ClientOptions::new()
            .security_qos_flags(SECURITY_IDENTIFICATION)
            .open(name)
        {
            Ok(client) => break client,
            Err(error) if error.raw_os_error() == Some(ERROR_PIPE_BUSY as i32) => {
                sleep(Duration::from_millis(50)).await;
            }
            Err(error) => return Err(error),
        }
    };
    let server = owner
        .verify_pipe_server(client.as_raw_handle())
        .map_err(|error| {
            io::Error::other(format!("Could not verify the running instance: {error}"))
        })?;
    // Explorer may have given this launch permission to set the foreground window.
    unsafe { AllowSetForegroundWindow(server) };
    client.write_u8(ACTIVATE).await?;
    if client.read_u8().await? != ACCEPTED {
        return Err(io::Error::other(
            "the running instance did not accept activation",
        ));
    }
    client.write_u8(RECEIVED).await
}

pub async fn serve<F: Future<Output = io::Result<()>>>(
    owner: &WindowsOwner,
    mut pipe: NamedPipeServer,
    activate: impl Fn() -> F,
) -> io::Result<()> {
    loop {
        pipe.connect().await?;
        let outcome = timeout(Duration::from_secs(5), async {
            if pipe.read_u8().await? != ACTIVATE {
                return Err(io::ErrorKind::InvalidData.into());
            }
            owner
                .verify_pipe_client(pipe.as_raw_handle())
                .map_err(|error| {
                    io::Error::other(format!("Could not verify the requesting process: {error}"))
                })?;
            activate().await?;
            pipe.write_u8(ACCEPTED).await?;
            if pipe.read_u8().await? != RECEIVED {
                return Err(io::ErrorKind::InvalidData.into());
            }
            Ok::<_, io::Error>(())
        })
        .await;
        #[cfg(test)]
        if let Ok(Err(error)) = &outcome {
            eprintln!("Local handoff rejected: {error:?}");
        }
        let _ = outcome;
        pipe.disconnect()?;
    }
}
