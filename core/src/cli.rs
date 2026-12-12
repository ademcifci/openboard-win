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
    if args.first().map(String::as_str) == Some("backup") {
        return match args.as_slice() {
            [_, destination] => match backup(&store_path, destination) {
                Ok(()) => {
                    println!("{}", serde_json::json!({ "backup": destination }));
                    0
                }
                Err(error) => fail(&error.to_string()),
            },
            _ => fail("usage: openboard backup <new-file>"),
        };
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

/// Take a consistent SQLite snapshot without stopping a running sync server.
fn backup(source: &str, destination: &str) -> Result<(), crate::CoreError> {
    use rusqlite::{Connection, OpenFlags};
    use std::fs::OpenOptions;
    use std::path::{Path, PathBuf};

    struct Temporary(PathBuf);
    impl Drop for Temporary {
        fn drop(&mut self) {
            let _ = std::fs::remove_file(&self.0);
        }
    }

    if !std::fs::metadata(source)?.is_file() {
        return Err(crate::CoreError::invalid("The source store must be an existing file."));
    }
    let connection = Connection::open_with_flags(source, OpenFlags::SQLITE_OPEN_READ_ONLY)?;
    match std::fs::symlink_metadata(destination) {
        Ok(_) => return Err(crate::CoreError::invalid("The backup destination already exists.")),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
        Err(error) => return Err(error.into()),
    }
    let parent = Path::new(destination).parent().filter(|path| !path.as_os_str().is_empty()).unwrap_or(Path::new("."));
    let temporary = Temporary(parent.join(format!(".openboard-backup-{}.tmp", uuid::Uuid::new_v4())));
    let mut options = OpenOptions::new();
    options.write(true).create_new(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600);
    }
    // Build beside the destination, then publish with a no-replace hard link. A crash cannot
    // leave a partial snapshot under the requested backup name.
    drop(options.open(&temporary.0)?);
    let path = temporary.0.to_str().ok_or_else(|| crate::CoreError::invalid("The backup path is not valid text."))?;
    connection.execute("VACUUM INTO ?1", [path])?;
    std::fs::hard_link(&temporary.0, destination)?;
    std::fs::remove_file(&temporary.0).map_err(|error| crate::CoreError::Storage {
        message: format!("Backup was saved, but its temporary file could not be removed: {error}"),
    })?;
    Ok(())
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

#[cfg(all(test, not(target_family = "wasm")))]
mod backup_tests {
    use super::backup;
    use rusqlite::Connection;

    struct Directory(std::path::PathBuf);
    impl Directory {
        fn new() -> Self {
            let path = std::env::temp_dir().join(format!("openboard-backup-{}", uuid::Uuid::new_v4()));
            std::fs::create_dir(&path).unwrap();
            Self(path)
        }
    }
    impl Drop for Directory {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn backup_captures_live_wal_and_preserves_existing_files() {
        let dir = Directory::new();
        let source = dir.0.join("source.sqlite");
        let target = dir.0.join("backup.sqlite");
        let source_path = source.to_str().unwrap();
        let target_path = target.to_str().unwrap();
        let live = Connection::open(&source).unwrap();
        live.execute_batch("PRAGMA journal_mode=WAL; CREATE TABLE test_data(value TEXT); INSERT INTO test_data VALUES ('before'); CREATE TABLE obsync_test(value TEXT); INSERT INTO obsync_test VALUES ('sync');").unwrap();

        backup(source_path, target_path).unwrap();
        live.execute("INSERT INTO test_data VALUES ('after')", []).unwrap();
        let snapshot = Connection::open(&target).unwrap();
        let count: i64 = snapshot.query_row("SELECT count(*) FROM test_data", [], |row| row.get(0)).unwrap();
        let sync: String = snapshot.query_row("SELECT value FROM obsync_test", [], |row| row.get(0)).unwrap();
        let integrity: String = snapshot.query_row("PRAGMA integrity_check", [], |row| row.get(0)).unwrap();
        assert_eq!((count, sync.as_str(), integrity.as_str()), (1, "sync", "ok"));
        assert!(backup(source_path, target_path).is_err());
        assert!(backup(source_path, source_path).is_err());
        assert_eq!(snapshot.query_row("SELECT count(*) FROM test_data", [], |row| row.get::<_, i64>(0)).unwrap(), 1);
        assert!(
            backup(
                dir.0.join("missing.sqlite").to_str().unwrap(),
                dir.0.join("missing-backup.sqlite").to_str().unwrap()
            )
            .is_err()
        );
        assert!(!dir.0.join("missing-backup.sqlite").exists());
        let corrupt = dir.0.join("corrupt.sqlite");
        std::fs::write(&corrupt, b"not a database").unwrap();
        let failed = dir.0.join("failed.sqlite");
        assert!(backup(corrupt.to_str().unwrap(), failed.to_str().unwrap()).is_err());
        assert!(!failed.exists());
        assert!(
            !std::fs::read_dir(&dir.0).unwrap().any(|entry| entry
                .unwrap()
                .file_name()
                .to_string_lossy()
                .starts_with(".openboard-backup-"))
        );
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            assert_eq!(std::fs::metadata(&target).unwrap().permissions().mode() & 0o777, 0o600);
        }
    }
}
