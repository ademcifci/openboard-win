//! `openboard-http-sync sync`: one round between an `openboard` store and a sync server.

mod changes;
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
    if args.next().as_deref() != Some("sync") {
        return Err(USAGE.into());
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
    let mut state = serde_json::from_str(&text).map_err(|e| format!("{path}: {e}"))?;
    let counts = sync::sync(&upstream, &server, &mut state, &path)?;
    println!("{}", serde_json::to_string(&counts).map_err(|e| e.to_string())?);
    Ok(())
}

fn main() -> ExitCode {
    match run() {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("{error}");
            ExitCode::FAILURE
        }
    }
}
