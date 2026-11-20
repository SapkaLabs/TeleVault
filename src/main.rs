#![cfg_attr(all(windows, not(debug_assertions)), windows_subsystem = "windows")]
#![allow(non_snake_case)]

#[cfg(windows)]
#[tokio::main(flavor = "current_thread")]
async fn main() -> std::process::ExitCode {
    match televault::launch().await {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(error) => {
            televault::show_launch_error(&error.to_string());
            std::process::ExitCode::FAILURE
        }
    }
}

#[cfg(not(windows))]
fn main() {
    eprintln!("TeleVault requires Windows.");
    std::process::exit(1);
}
