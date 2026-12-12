//! The `openboard` command: read and change OpenBoard work items from a shell or an agent.
//! The app ships it as a link to its own executable, which calls [`run`] when started under that
//! name; `src/bin/openboard.rs` is the same command for `cargo run` and tests.

use std::io::{BufRead, Write};

use serde_json::Value;

use crate::ProjectStore;
use crate::agent::{self, Command};
use crate::paths;

/// Runs one command line (the arguments after the program name) and returns its exit status.
pub fn run(mut args: Vec<String>) -> i32 {
    let store_path = take_store_option(&mut args)
        .or_else(|| std::env::var("OPENBOARD_STORE").ok().filter(|path| !path.is_empty()))
        .unwrap_or_else(default_store);

    if args.first().map(String::as_str) == Some("sync") {
        return sync(&store_path, args.split_off(1));
    }
    if args.first().map(String::as_str) == Some("serve") {
        return serve(&store_path, args.split_off(1));
    }
    let command = match agent::parse_command(&args) {
        Ok(command) => command,
        Err(error) => return fail(&error.to_string()),
    };
    match command {
        Command::Help => {
            println!("{}", agent::guide());
            return 0;
        }
        Command::Refused(message) => return fail(&message),
        _ => {}
    }
    let store = match ProjectStore::open(store_path) {
        Ok(store) => store,
        Err(error) => return fail(&error.to_string()),
    };
    match command {
        Command::Mcp => serve_mcp(&store),
        Command::Tool(tool, arguments) => match agent::call(&store, tool, &arguments) {
            Ok(value) => {
                println!("{}", serde_json::to_string_pretty(&value).unwrap_or_default());
                0
            }
            Err(error) => fail(&error.to_string()),
        },
        Command::Help | Command::Refused(_) => 0,
    }
}

#[cfg(all(feature = "serve", not(target_family = "wasm")))]
fn serve(store_path: &str, args: Vec<String>) -> i32 {
    crate::sync::serve::cli(store_path, args)
}

#[cfg(not(all(feature = "serve", not(target_family = "wasm"))))]
fn serve(_store_path: &str, _args: Vec<String>) -> i32 {
    fail("this build of OpenBoard has no server (it was built without the serve feature).")
}

/// MCP over stdio: one JSON-RPC message per line in, one per line out.
fn serve_mcp(store: &std::sync::Arc<ProjectStore>) -> i32 {
    let stdin = std::io::stdin();
    let mut stdout = std::io::stdout();
    for line in stdin.lock().lines() {
        let Ok(line) = line else { break };
        if line.trim().is_empty() {
            continue;
        }
        let answer = match serde_json::from_str::<Value>(&line) {
            Ok(message) => agent::handle_mcp(store, &message),
            Err(error) => Some(serde_json::json!({
                "jsonrpc": "2.0", "id": null,
                "error": { "code": -32700, "message": format!("Parse error: {error}") }
            })),
        };
        if let Some(answer) = answer
            && writeln!(stdout, "{answer}").and_then(|_| stdout.flush()).is_err()
        {
            break;
        }
    }
    0
}

fn take_store_option(args: &mut Vec<String>) -> Option<String> {
    let index = args.iter().position(|arg| arg == "--store")?;
    args.remove(index);
    (index < args.len()).then(|| args.remove(index))
}

fn default_store() -> String {
    let path = paths::default_store_path();
    // Data kept under the app's previous name comes along the first time.
    let _ = crate::previous::adopt_data(&path);
    path.to_string_lossy().into_owned()
}

fn fail(message: &str) -> i32 {
    eprintln!("openboard: {message}");
    1
}

/// `openboard sync http` (feature sync-http) answers one HTTP-binding request; the rest of `sync` is iroh.
fn sync(store_path: &str, args: Vec<String>) -> i32 {
    #[cfg(feature = "sync-http")]
    if args.first().map(String::as_str) == Some("http") {
        return crate::sync::http::cli(store_path);
    }
    sync_net(store_path, args)
}

#[cfg(feature = "sync-net")]
fn sync_net(store_path: &str, args: Vec<String>) -> i32 {
    crate::sync::net::cli(store_path, args)
}

#[cfg(not(feature = "sync-net"))]
fn sync_net(_store_path: &str, _args: Vec<String>) -> i32 {
    fail("this build of OpenBoard has no sync (it was built without the sync-net feature).")
}
