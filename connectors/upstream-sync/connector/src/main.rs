//! Syncs an `openboard` store with a sync server. Upstream's connector host calls `run`, `check` and
//! `remove`; `sync` does one round with everything given on the command line, for the tests.

mod changes;
mod host;
mod io;
mod lines;
mod state;
mod sync;

use std::collections::HashMap;
use std::process::ExitCode;

const USAGE: &str =
    "usage: openboard-http-sync sync --openboard EXE --store STORE --state FILE --server URL [--ca FILE]";

fn run() -> Result<(), String> {
    let mut args = std::env::args().skip(1);
    match args.next().as_deref() {
        Some("sync") => {}
        // Says why on stdout, as the host expects.
        Some("action") => {
            let id = args.next().ok_or(USAGE)?;
            return if host::call(&id) { Ok(()) } else { Err(String::new()) };
        }
        Some(command @ ("run" | "check" | "remove")) => {
            return if host::call(command) { Ok(()) } else { Err(String::new()) };
        }
        _ => return Err(USAGE.into()),
    }
    let mut flags = HashMap::new();
    while let Some(flag) = args.next() {
        let value = args.next().ok_or(USAGE)?;
        flags.insert(flag, value);
    }
    let flag = |name: &str| flags.get(name).cloned().ok_or_else(|| USAGE.to_string());

    let upstream = io::Upstream::new(flag("--openboard")?, flag("--store")?);
    let server = io::Server::new(&flag("--server")?, flags.get("--ca").map(String::as_str))?;
    let path = flag("--state")?;
    let text = std::fs::read_to_string(&path).map_err(|e| format!("{path}: {e}"))?;
    let mut state: state::State = serde_json::from_str(&text).map_err(|e| format!("{path}: {e}"))?;
    let token = state.token.clone();
    let counts = sync::sync(&upstream, &server, &mut state, &token, &path)?;
    println!("{}", serde_json::to_string(&counts).map_err(|e| e.to_string())?);
    Ok(())
}

fn main() -> ExitCode {
    match run() {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            if !error.is_empty() {
                eprintln!("{error}");
            }
            ExitCode::FAILURE
        }
    }
}
