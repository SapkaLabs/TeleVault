mod auth;
mod difference;
mod session;
mod updates;

use std::{env, error::Error, path::Path};

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    match args.as_slice() {
        [] => {
            session::run()?;
            updates::run()?;
            difference::run()?;
            auth::run()
        }
        [part] if part == "auth" => auth::run(),
        [part] if part == "updates" => updates::run(),
        [part] if part == "session" => session::run(),
        [part, path] if part == "session-reopen" => session::verify_child(Path::new(path)),
        _ => Err("expected auth, updates, session, or no argument for all probes".into()),
    }
}
