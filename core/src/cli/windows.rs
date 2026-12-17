#[allow(unused_imports)] // `fail` is used only without the serve or sync-net features
use super::*;

/// Take a consistent SQLite snapshot without stopping a running sync server.
pub(super) fn backup(source: &str, destination: &str) -> Result<(), crate::CoreError> {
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
pub(super) fn serve(store_path: &str, args: Vec<String>) -> i32 {
    crate::sync::serve::cli(store_path, args)
}

#[cfg(not(all(feature = "serve", not(target_family = "wasm"))))]
pub(super) fn serve(_store_path: &str, _args: Vec<String>) -> i32 {
    fail("this build of OpenBoard has no server (it was built without the serve feature).")
}

/// `openboard sync http` (feature sync-http) answers one HTTP-binding request; the rest of `sync` is iroh.
pub(super) fn sync(store_path: &str, args: Vec<String>) -> i32 {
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
