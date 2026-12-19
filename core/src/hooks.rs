//! Extension points for code that lives next to the core instead of inside it (our sync, see
//! `docs/SYNC-PLUGIN-PLAN.md`). Ours, not upstream's: nothing here changes what upstream's code does.
//!
//! Two seams: store hooks that run around the migrations in `db::prepare`, and extra `openboard` subcommands.
//! Without a registration the defaults are `StoreHooks::NONE`; `openboard-sync` registers the real ones.

use std::sync::{Mutex, OnceLock};

use rusqlite::Connection;

use crate::error::CoreError;

/// Runs a subcommand: the store path and the arguments after its name; returns the exit status.
pub type Command = fn(&str, Vec<String>) -> i32;

/// What must happen around the migrations. `before` gets the number of migrations this build knows.
#[derive(Clone, Copy)]
pub struct StoreHooks {
    pub before_migrations: fn(&Connection, usize) -> Result<(), CoreError>,
    pub after_migrations: fn(&Connection) -> Result<(), CoreError>,
}

impl StoreHooks {
    /// For a program that has no sync. A store with sync on must not be migrated by it: the sync triggers would
    /// record the migration's own writes as edits. Opening without a pending migration is safe, the triggers live
    /// in the database and keep capturing.
    pub const NONE: StoreHooks =
        StoreHooks { before_migrations: refuse_pending_migration, after_migrations: |_| Ok(()) };
}

static HOOKS: OnceLock<StoreHooks> = OnceLock::new();

/// The registered hooks, else `NONE`. Not fixed by the first use: registering after a store was opened still takes
/// effect for the next open (the open before it ran without the hooks).
fn current() -> &'static StoreHooks {
    HOOKS.get().unwrap_or(&StoreHooks::NONE)
}
static COMMANDS: Mutex<Vec<(&'static str, Command)>> = Mutex::new(Vec::new());

/// Installs the hooks. Call once, first thing, so no store is opened without them; false if some are installed already.
pub fn register_hooks(hooks: StoreHooks) -> bool {
    HOOKS.set(hooks).is_ok()
}

/// Adds an `openboard <name> ...` subcommand. A later registration of the same name replaces the earlier one.
pub fn register_command(name: &'static str, run: Command) {
    let mut commands = COMMANDS.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
    commands.retain(|(known, _)| *known != name);
    commands.push((name, run));
}

#[allow(dead_code)] // the command line is not built for wasm
pub(crate) fn command(name: &str) -> Option<Command> {
    let commands = COMMANDS.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
    commands.iter().find(|(known, _)| *known == name).map(|(_, run)| *run)
}

pub(crate) fn before_migrations(conn: &Connection, migration_count: usize) -> Result<(), CoreError> {
    (current().before_migrations)(conn, migration_count)
}

pub(crate) fn after_migrations(conn: &Connection) -> Result<(), CoreError> {
    (current().after_migrations)(conn)
}

fn refuse_pending_migration(conn: &Connection, migration_count: usize) -> Result<(), CoreError> {
    let sync_on: bool = conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'obsync_self')",
        [],
        |row| row.get(0),
    )?;
    let applied: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0))?;
    if sync_on && usize::try_from(applied).unwrap_or(usize::MAX) < migration_count {
        return Err(CoreError::invalid(
            "This store has sync turned on and needs updating. Open it with the OpenBoard app, or an `openboard` that includes sync, so the update is not synced as edits.",
        ));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn store_with_sync(user_version: i64) -> Connection {
        let conn = Connection::open_in_memory().unwrap();
        conn.execute_batch(&format!("CREATE TABLE obsync_self (dev INTEGER); PRAGMA user_version = {user_version};"))
            .unwrap();
        conn
    }

    #[test]
    fn a_program_without_sync_will_not_migrate_a_store_with_sync_on() {
        let conn = store_with_sync(3);
        let error = (StoreHooks::NONE.before_migrations)(&conn, 10).unwrap_err().to_string();
        assert!(error.contains("sync turned on"), "{error}");
        let version: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0)).unwrap();
        assert_eq!(version, 3, "a refusal must leave the store as it was");
    }

    #[test]
    fn without_sync_or_without_a_pending_migration_it_opens() {
        let current = store_with_sync(10);
        assert!((StoreHooks::NONE.before_migrations)(&current, 10).is_ok());
        let plain = Connection::open_in_memory().unwrap();
        assert!((StoreHooks::NONE.before_migrations)(&plain, 10).is_ok());
    }

    #[test]
    fn a_registered_command_is_found_and_replaced_by_name() {
        register_command("hooks-test", |_, _| 7);
        assert_eq!(command("hooks-test").map(|run| run("", vec![])), Some(7));
        register_command("hooks-test", |_, _| 8);
        assert_eq!(command("hooks-test").map(|run| run("", vec![])), Some(8));
        assert!(command("no-such-command").is_none());
    }
}
