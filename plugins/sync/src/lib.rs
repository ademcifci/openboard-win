//! Change capture and merge for syncing two stores. No networking: callers move the JSON around.
//!
//! Off by default. A store that never calls `enable` has no `obsync_*` tables or triggers. Everything lives in
//! this crate registers `before_migrations` and `after_migrations` with `openboard_core::hooks`; the `SyncStore` trait adds the `sync_*` methods to `ProjectStore`.
//!
//! Capture: triggers (built-in SQLite only) write one *cell* per (table, row, column) into `obsync_cell`, with an
//! HLC (`unix ms * 65536 + logical`), the writing device and a per-device counter. A `present` pseudo cell per
//! row marks its incarnation. Deletes write a tombstone. `sort_order` of tasks and lanes is not captured per row:
//! one *order cell* per lane (task ids) and per project (lane ids). Its triggers stamp it at edit time like any other
//! cell (moving a task may rewrite several `sort_order` values, one stamp each); the ids are read from the live rows
//! when changes are sent. The later edit wins, not the later sync.
//!
//! The wire format and the protocol are described in `PROTOCOL.md`.

use std::collections::BTreeMap;

use rusqlite::{Connection, Transaction, TransactionBehavior, params};
use serde::{Deserialize, Serialize};

use openboard_core::CoreError;

mod apply;
mod changes;
#[cfg(feature = "sync-http-client")]
pub mod client;
#[cfg(all(test, feature = "sync-http-client"))]
mod client_tests;
#[cfg_attr(not(any(test, feature = "sync-net")), allow(dead_code))] // only a transport and the tests call it
pub(crate) mod exchange;
#[cfg(feature = "sync-net")]
mod ffi;
#[cfg(feature = "sync-http")]
pub mod http;
#[cfg(all(test, feature = "sync-http"))]
mod http_tests;
#[cfg(feature = "sync-net")]
pub mod net;
#[cfg(all(feature = "serve", not(target_family = "wasm")))]
pub(crate) mod serve;
#[cfg(test)]
mod tests;

pub(crate) use apply::apply;
pub(crate) use changes::{changes_since, vector};

/// Parents first.
const TABLES: [&str; 13] = [
    "project",
    "lane",
    "label",
    "module",
    "cycle",
    "task",
    "task_time_entry",
    "task_label",
    "item_link",
    "outside_link",
    "pin",
    "task_change",
    "entity_change",
];
const HISTORY: [&str; 2] = ["task_change", "entity_change"];
const ORDERS: [&str; 2] = ["lane_tasks", "project_lanes"];
/// History columns that stay on each device: how, and from where, upstream's sync and connectors saw an edit.
const LOCAL_HISTORY: [&str; 5] = ["device", "clock", "origin", "outcome", "reason"];
const HLC: &str = "max(hlc + 1, CAST(unixepoch('subsec') * 1000 AS INTEGER) * 65536)";
type Stamp = (i64, String);

/// Installs what this crate adds to `openboard_core`: the hooks around the migrations and the `sync` and `serve`
/// subcommands. Call it first thing in a program, before any store is opened (see `openboard_core::hooks`).
pub fn register() {
    openboard_core::hooks::register_hooks(openboard_core::hooks::StoreHooks { before_migrations, after_migrations });
    openboard_core::hooks::register_command("sync", cli_sync);
    openboard_core::hooks::register_command("serve", cli_serve);
}

#[allow(dead_code)] // only a build without serve or sync-net calls it
fn cli_fail(message: &str) -> i32 {
    eprintln!("openboard: {message}");
    1
}

#[cfg(all(feature = "serve", not(target_family = "wasm")))]
fn cli_serve(store_path: &str, args: Vec<String>) -> i32 {
    serve::cli(store_path, args)
}

#[cfg(not(all(feature = "serve", not(target_family = "wasm"))))]
fn cli_serve(_store_path: &str, _args: Vec<String>) -> i32 {
    cli_fail("this build of OpenBoard has no server (it was built without the serve feature).")
}

/// `openboard sync http` (feature sync-http) answers one HTTP-binding request; the rest of `sync` is iroh.
fn cli_sync(store_path: &str, args: Vec<String>) -> i32 {
    #[cfg(feature = "sync-http")]
    if args.first().map(String::as_str) == Some("http") {
        return http::cli(store_path);
    }
    cli_sync_net(store_path, args)
}

#[cfg(feature = "sync-net")]
fn cli_sync_net(store_path: &str, args: Vec<String>) -> i32 {
    net::cli(store_path, args)
}

#[cfg(not(feature = "sync-net"))]
fn cli_sync_net(_store_path: &str, _args: Vec<String>) -> i32 {
    cli_fail("this build of OpenBoard has no sync (it was built without the sync-net feature).")
}

pub(crate) fn invalid(message: impl Into<String>) -> CoreError {
    CoreError::InvalidInput { message: message.into() }
}

/// What the store keeps crate-private; `openboard_core::plugin_api` hands it out.
pub trait StoreAccess {
    fn connection(&self) -> std::sync::MutexGuard<'_, Connection>;
    fn path(&self) -> &str;
}

impl StoreAccess for openboard_core::ProjectStore {
    fn connection(&self) -> std::sync::MutexGuard<'_, Connection> {
        openboard_core::plugin_api::connection(self)
    }

    fn path(&self) -> &str {
        openboard_core::plugin_api::store_path(self)
    }
}

/// The sync methods `ProjectStore` had while sync lived in the core crate.
pub trait SyncStore {
    /// Turns sync on for this store as `device`, an opaque id the caller keeps (see `enable`). Idempotent.
    fn sync_enable(&self, device: String) -> Result<(), CoreError>;
    /// The id already assigned to this store, if sync is on.
    fn sync_device(&self) -> Result<Option<String>, CoreError>;
    fn sync_rebind(&self, device: String) -> Result<(), CoreError>;
    fn sync_disable(&self) -> Result<(), CoreError>;
    fn sync_changes_since(&self, vector_json: String) -> Result<String, CoreError>;
    fn sync_apply(&self, changes_json: String) -> Result<String, CoreError>;
    fn sync_vector(&self) -> Result<String, CoreError>;
}

impl SyncStore for openboard_core::ProjectStore {
    fn sync_enable(&self, device: String) -> Result<(), CoreError> {
        enable(&self.connection(), &device)
    }

    fn sync_device(&self) -> Result<Option<String>, CoreError> {
        own_device(&self.connection())
    }

    fn sync_rebind(&self, device: String) -> Result<(), CoreError> {
        rebind(&self.connection(), &device)
    }

    fn sync_disable(&self) -> Result<(), CoreError> {
        disable(&self.connection())
    }

    fn sync_changes_since(&self, vector_json: String) -> Result<String, CoreError> {
        changes_since(&self.connection(), &vector_json)
    }

    fn sync_apply(&self, changes_json: String) -> Result<String, CoreError> {
        apply(&self.connection(), &changes_json)
    }

    fn sync_vector(&self) -> Result<String, CoreError> {
        vector(&self.connection())
    }
}

#[derive(Serialize, Deserialize)]
pub(crate) struct ChangeSet {
    pub vector: BTreeMap<String, i64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub through: Option<BTreeMap<String, i64>>,
    pub cells: Vec<Cell>,
    pub orders: Vec<Order>,
    pub tombstones: Vec<Tomb>,
}

#[derive(Serialize, Deserialize)]
pub(crate) struct Cell {
    pub t: String,
    pub r: String,
    pub c: String,
    pub v: serde_json::Value,
    pub h: i64,
    pub d: String,
    pub n: i64,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub seen: BTreeMap<String, i64>,
}

#[derive(Serialize, Deserialize)]
pub(crate) struct Order {
    pub t: String,
    pub r: String,
    pub ids: Vec<String>,
    pub h: i64,
    pub d: String,
    pub n: i64,
}

#[derive(Serialize, Deserialize)]
pub(crate) struct Tomb {
    pub t: String,
    pub r: String,
    pub h: i64,
    pub d: String,
    pub n: i64,
}

/// The synced tables this store has. A store from before a table was added lacks it until the migrations run;
/// the schema stamp changes then and the next open installs it.
fn existing(conn: &Connection, tables: &[&'static str]) -> Vec<&'static str> {
    tables.iter().copied().filter(|t| conn.prepare(&format!("SELECT 1 FROM {t} LIMIT 0")).is_ok()).collect()
}

/// History tables: rows core edits and deletes, so each gets a `sync_id` of its own (`seq` is local).
fn is_history(t: &str) -> bool {
    HISTORY.contains(&t)
}

fn keys(t: &str) -> &'static [&'static str] {
    match t {
        "task_label" => &["task_id", "label_id"],
        // History rows are edited and deleted by core (typing coalesces), so they need an id of their own.
        "task_change" | "entity_change" => &["sync_id"],
        _ => &["id"],
    }
}

fn where_keys(t: &str) -> String {
    keys(t).iter().enumerate().map(|(i, k)| format!("{k} = ?{}", i + 1)).collect::<Vec<_>>().join(" AND ")
}

fn rid(t: &str, prefix: &str) -> String {
    keys(t).iter().map(|k| format!("{prefix}.{k}")).collect::<Vec<_>>().join(" || '|' || ")
}

/// A running timer stays on the device that started it: its row (alias `x`) gets no cells until it stops.
fn shared_only(t: &str) -> &'static str {
    if t == "task_time_entry" { " AND x.ended_at IS NOT NULL" } else { "" }
}

/// `present` plus every non-key column. `seq` is local; task and lane `sort_order` live in order cells.
fn cell_cols(conn: &Connection, t: &str) -> Result<Vec<String>, CoreError> {
    let mut cols = vec!["present".to_string()];
    let mut statement = conn.prepare(&format!("PRAGMA table_info({t})"))?;
    for name in statement.query_map([], |row| row.get::<_, String>(1))? {
        let name = name?;
        let local = is_history(t) && LOCAL_HISTORY.contains(&name.as_str());
        let skipped = keys(t).contains(&name.as_str())
            || name == "seq"
            || local
            || (name == "sort_order" && (t == "task" || t == "lane"));
        if !skipped {
            cols.push(name);
        }
    }
    Ok(cols)
}

fn in_tx<T>(conn: &Connection, f: impl FnOnce(&Transaction) -> Result<T, CoreError>) -> Result<T, CoreError> {
    let tx = Transaction::new_unchecked(conn, TransactionBehavior::Immediate)?;
    let out = f(&tx)?;
    tx.commit()?;
    Ok(out)
}

fn enabled(conn: &Connection) -> Result<bool, CoreError> {
    Ok(conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'obsync_self')",
        [],
        |r| r.get(0),
    )?)
}

pub(crate) fn own_device(conn: &Connection) -> Result<Option<String>, CoreError> {
    if !enabled(conn)? {
        return Ok(None);
    }
    Ok(conn.query_row("SELECT d.id FROM obsync_self s JOIN obsync_device d ON d.n = s.dev", [], |r| r.get(0)).ok())
}

fn require_enabled(conn: &Connection) -> Result<(), CoreError> {
    if enabled(conn)? { Ok(()) } else { Err(crate::invalid("Sync is not turned on for this store.")) }
}

// shortcut: a cell keys on text (tbl, row_id, col): sync tables come to about 3.1x the data at 2,000 tasks (spec: ~2x);
// intern (tbl, row_id) into an integer in a `obsync_row` table to roughly halve that, when size matters.
const TABLES_SQL: &str = "
CREATE TABLE IF NOT EXISTS obsync_device (n INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS obsync_self (dev INTEGER NOT NULL, counter INTEGER NOT NULL, hlc INTEGER NOT NULL, applying INTEGER NOT NULL DEFAULT 0, stamp TEXT);
CREATE TABLE IF NOT EXISTS obsync_cell (tbl TEXT NOT NULL, row_id TEXT NOT NULL, col TEXT NOT NULL, hlc INTEGER NOT NULL, dev INTEGER NOT NULL, counter INTEGER NOT NULL, PRIMARY KEY (tbl, row_id, col)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_tombstone (tbl TEXT NOT NULL, row_id TEXT NOT NULL, hlc INTEGER NOT NULL, dev INTEGER NOT NULL, counter INTEGER NOT NULL, PRIMARY KEY (tbl, row_id)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_seen (device TEXT PRIMARY KEY, counter INTEGER NOT NULL) WITHOUT ROWID;
";

// Metadata keeps the original conflict stamp, while each store numbers the current values it can forward.
// shortcut: a relay may echo the first full sync back to its source; add verified inventories when transfer cost matters.
// Group same-stamp row cells when making a new relay, so pages need fewer supplemental cells.
const RELAY_SQL: &str = "
CREATE TABLE obsync_relay_clock (epoch TEXT NOT NULL, counter INTEGER NOT NULL);
INSERT INTO obsync_relay_clock VALUES (lower(hex(randomblob(16))), 0);
CREATE TABLE obsync_relay_cell (tbl TEXT NOT NULL, row_id TEXT NOT NULL, col TEXT NOT NULL, seq INTEGER NOT NULL, PRIMARY KEY (tbl, row_id, col)) WITHOUT ROWID;
CREATE TABLE obsync_relay_tomb (tbl TEXT NOT NULL, row_id TEXT NOT NULL, seq INTEGER NOT NULL, PRIMARY KEY (tbl, row_id)) WITHOUT ROWID;
CREATE TABLE obsync_causal (tbl TEXT NOT NULL, row_id TEXT NOT NULL, col TEXT NOT NULL, device TEXT NOT NULL, counter INTEGER NOT NULL, PRIMARY KEY (tbl, row_id, col, device)) WITHOUT ROWID;
CREATE INDEX obsync_relay_cell_seq ON obsync_relay_cell (seq);
CREATE INDEX obsync_relay_tomb_seq ON obsync_relay_tomb (seq);
INSERT INTO obsync_relay_cell SELECT tbl, row_id, col, row_number() OVER (ORDER BY hlc, dev, tbl, row_id, counter, col) FROM obsync_cell;
UPDATE obsync_relay_clock SET counter = (SELECT count(*) FROM obsync_relay_cell);
INSERT INTO obsync_relay_tomb SELECT tbl, row_id, (SELECT counter FROM obsync_relay_clock) + row_number() OVER (ORDER BY hlc, dev, counter, tbl, row_id) FROM obsync_tombstone;
UPDATE obsync_relay_clock SET counter = counter + (SELECT count(*) FROM obsync_relay_tomb);
CREATE TRIGGER obrelay_cell_insert AFTER INSERT ON obsync_cell BEGIN
  UPDATE obsync_relay_clock SET counter = counter + 1;
  INSERT INTO obsync_relay_cell VALUES (NEW.tbl, NEW.row_id, NEW.col, (SELECT counter FROM obsync_relay_clock)) ON CONFLICT(tbl, row_id, col) DO UPDATE SET seq = excluded.seq;
END;
CREATE TRIGGER obrelay_cell_update AFTER UPDATE ON obsync_cell WHEN OLD.hlc != NEW.hlc OR OLD.dev != NEW.dev OR OLD.counter != NEW.counter BEGIN
  UPDATE obsync_relay_clock SET counter = counter + 1;
  INSERT INTO obsync_relay_cell VALUES (NEW.tbl, NEW.row_id, NEW.col, (SELECT counter FROM obsync_relay_clock)) ON CONFLICT(tbl, row_id, col) DO UPDATE SET seq = excluded.seq;
END;
CREATE TRIGGER obrelay_cell_delete AFTER DELETE ON obsync_cell BEGIN
  DELETE FROM obsync_relay_cell WHERE tbl = OLD.tbl AND row_id = OLD.row_id AND col = OLD.col;
  DELETE FROM obsync_causal WHERE tbl = OLD.tbl AND row_id = OLD.row_id AND col = OLD.col;
END;
CREATE TRIGGER obrelay_causal_update AFTER UPDATE ON obsync_cell
WHEN (SELECT applying FROM obsync_self) = 0 AND (OLD.hlc != NEW.hlc OR OLD.dev != NEW.dev OR OLD.counter != NEW.counter) BEGIN
  INSERT INTO obsync_causal SELECT OLD.tbl, OLD.row_id, OLD.col, id, OLD.counter FROM obsync_device WHERE n = OLD.dev
  ON CONFLICT(tbl, row_id, col, device) DO UPDATE SET counter = max(counter, excluded.counter);
END;
CREATE TRIGGER obrelay_tomb_insert AFTER INSERT ON obsync_tombstone BEGIN
  UPDATE obsync_relay_clock SET counter = counter + 1;
  INSERT INTO obsync_relay_tomb VALUES (NEW.tbl, NEW.row_id, (SELECT counter FROM obsync_relay_clock)) ON CONFLICT(tbl, row_id) DO UPDATE SET seq = excluded.seq;
END;
CREATE TRIGGER obrelay_tomb_update AFTER UPDATE ON obsync_tombstone WHEN OLD.hlc != NEW.hlc OR OLD.dev != NEW.dev OR OLD.counter != NEW.counter BEGIN
  UPDATE obsync_relay_clock SET counter = counter + 1;
  INSERT INTO obsync_relay_tomb VALUES (NEW.tbl, NEW.row_id, (SELECT counter FROM obsync_relay_clock)) ON CONFLICT(tbl, row_id) DO UPDATE SET seq = excluded.seq;
END;
CREATE TRIGGER obrelay_tomb_delete AFTER DELETE ON obsync_tombstone BEGIN
  DELETE FROM obsync_relay_tomb WHERE tbl = OLD.tbl AND row_id = OLD.row_id;
END;
";

const RELAY_PREFIX: &str = "@openboard-relay:";
fn relay_key(device: &str, epoch: &str) -> String {
    format!("{RELAY_PREFIX}{device}:{epoch}")
}

fn relay_healthy(conn: &Connection) -> Result<bool, CoreError> {
    let present: bool = conn.query_row(
        "SELECT (SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('obsync_relay_clock','obsync_relay_cell','obsync_relay_tomb','obsync_causal')) = 4
            AND (SELECT count(*) FROM sqlite_master WHERE type='trigger' AND name IN ('obrelay_cell_insert','obrelay_cell_update','obrelay_cell_delete','obrelay_causal_update','obrelay_tomb_insert','obrelay_tomb_update','obrelay_tomb_delete')) = 7",
        [],
        |r| r.get(0),
    )?;
    if !present {
        return Ok(false);
    }
    for part in RELAY_SQL.split("CREATE TRIGGER ").skip(1) {
        let Some((body, _)) = part.split_once("\nEND;") else {
            return Ok(false);
        };
        let Some(name) = body.split_whitespace().next() else {
            return Ok(false);
        };
        let sql: String =
            conn.query_row("SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = ?1", [name], |r| r.get(0))?;
        if sql != format!("CREATE TRIGGER {body}\nEND") {
            return Ok(false);
        }
    }
    Ok(true)
}

fn ensure_relay(conn: &Connection) -> Result<(), CoreError> {
    if !relay_healthy(conn)? {
        let collision: bool = conn.query_row(
            "SELECT EXISTS (SELECT 1 FROM obsync_device WHERE substr(id, 1, ?1) = ?2)",
            rusqlite::params![RELAY_PREFIX.len() as i64, RELAY_PREFIX],
            |r| r.get(0),
        )?;
        if collision {
            return Err(crate::invalid("A saved sync device id uses a reserved prefix."));
        }
        conn.execute_batch("DROP TRIGGER IF EXISTS obrelay_cell_insert; DROP TRIGGER IF EXISTS obrelay_cell_update; DROP TRIGGER IF EXISTS obrelay_cell_delete; DROP TRIGGER IF EXISTS obrelay_causal_update; DROP TRIGGER IF EXISTS obrelay_tomb_insert; DROP TRIGGER IF EXISTS obrelay_tomb_update; DROP TRIGGER IF EXISTS obrelay_tomb_delete; DROP TABLE IF EXISTS obsync_relay_cell; DROP TABLE IF EXISTS obsync_relay_tomb; DROP TABLE IF EXISTS obsync_relay_clock; DROP TABLE IF EXISTS obsync_causal;")?;
        conn.execute_batch(RELAY_SQL)?;
    }
    Ok(())
}

/// Paired devices and this device's display name (at most one row). Also created on demand for stores that enabled
/// sync before M2.
/// The counter indexes ride along: `vector` and `changes_since` look up per device by counter, and this SQL runs on
/// enable, rebind and every service start, so stores that turned sync on before the indexes existed get them too.
pub(crate) const NET_SQL: &str = "
CREATE TABLE IF NOT EXISTS obsync_peer (device TEXT PRIMARY KEY, name TEXT NOT NULL, paired_at INTEGER NOT NULL) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_name (name TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS obsync_cell_counter ON obsync_cell (dev, counter);
CREATE INDEX IF NOT EXISTS obsync_tombstone_counter ON obsync_tombstone (dev, counter);
CREATE INDEX IF NOT EXISTS obsync_task_number ON task (project_id, number);
";

/// Turns sync on for this store: tables, triggers, and a cell for every existing row. Idempotent.
pub(crate) fn enable(conn: &Connection, device: &str) -> Result<(), CoreError> {
    if device.trim().is_empty() {
        return Err(crate::invalid("A sync device id can't be empty."));
    }
    if device.starts_with(RELAY_PREFIX) {
        return Err(crate::invalid("This sync device id is reserved."));
    }
    if own_device(conn)?.is_some_and(|current| current != device) {
        return Err(crate::invalid("Sync is already on for this store with another device id."));
    }
    in_tx(conn, |tx| {
        tx.execute_batch(TABLES_SQL)?;
        tx.execute_batch(NET_SQL)?;
        tx.execute("INSERT OR IGNORE INTO obsync_device (id) VALUES (?1)", [device])?;
        tx.execute(
            "INSERT INTO obsync_self (dev, counter, hlc, applying) SELECT (SELECT n FROM obsync_device WHERE id = ?1), 0, 0, 0
             WHERE NOT EXISTS (SELECT 1 FROM obsync_self)",
            [device],
        )?;
        install(tx)?;
        ensure_relay(tx)
    })
}

/// A store that came from another PC (or a backup) keeps its cells but gets this PC's device id. The old id stays a
/// known device; peers paired by the old device mean nothing to the new one, so they go. Idempotent.
pub(crate) fn rebind(conn: &Connection, device: &str) -> Result<(), CoreError> {
    require_enabled(conn)?;
    if device.trim().is_empty() {
        return Err(crate::invalid("A sync device id can't be empty."));
    }
    if device.starts_with(RELAY_PREFIX) {
        return Err(crate::invalid("This sync device id is reserved."));
    }
    if own_device(conn)?.as_deref() == Some(device) {
        return Ok(());
    }
    in_tx(conn, |tx| {
        tx.execute_batch(NET_SQL)?;
        tx.execute("INSERT OR IGNORE INTO obsync_device (id) VALUES (?1)", [device])?;
        tx.execute("INSERT INTO obsync_seen SELECT d.id, s.counter FROM obsync_self s JOIN obsync_device d ON d.n = s.dev WHERE true ON CONFLICT(device) DO UPDATE SET counter = max(counter, excluded.counter)", [])?;
        // The counter restarts: counters are per device, and a device id seen for the first time has none yet.
        tx.execute(
            "UPDATE obsync_self SET dev = (SELECT n FROM obsync_device WHERE id = ?1),
               counter = coalesce((SELECT max(counter) FROM (SELECT counter, dev FROM obsync_cell UNION ALL
                 SELECT counter, dev FROM obsync_tombstone) c WHERE c.dev = (SELECT n FROM obsync_device WHERE id = ?1)), 0)",
            [device],
        )?;
        tx.execute("DELETE FROM obsync_peer", [])?;
        Ok(())
    })
}

/// Drops the triggers and the sync tables. `task_change.sync_id` stays; it is harmless.
pub(crate) fn disable(conn: &Connection) -> Result<(), CoreError> {
    in_tx(conn, |tx| {
        for name in installed_triggers(tx)?.into_keys() {
            tx.execute_batch(&format!("DROP TRIGGER {name}"))?;
        }
        tx.execute_batch(
            "DROP TABLE IF EXISTS obsync_cell; DROP TABLE IF EXISTS obsync_tombstone; DROP TABLE IF EXISTS obsync_dirty; DROP TABLE IF EXISTS obsync_seen; DROP TABLE IF EXISTS obsync_alias;
             DROP TABLE IF EXISTS obsync_relay_cell; DROP TABLE IF EXISTS obsync_relay_tomb; DROP TABLE IF EXISTS obsync_relay_clock; DROP TABLE IF EXISTS obsync_causal;
             DROP TABLE IF EXISTS obsync_self; DROP TABLE IF EXISTS obsync_device; DROP TABLE IF EXISTS obsync_peer;
             DROP TABLE IF EXISTS obsync_name; DROP TABLE IF EXISTS obsync_setting;
             DROP TABLE IF EXISTS obsync_http_state; DROP TABLE IF EXISTS obsync_http_token; DROP TABLE IF EXISTS obsync_http_server;
             DROP INDEX IF EXISTS obsync_task_number;",
        )?;
        Ok(())
    })
}

/// Dev builds named these `sync_*`; upstream's own sync owns that prefix now. A store with exactly our old layout gets
/// everything renamed to `obsync_*` (triggers are recreated by `after_migrations`). Any other `sync_*` table is left alone.
fn upgrade_old_names(conn: &Connection) -> Result<(), CoreError> {
    let cols = |t: &str| -> Result<String, CoreError> {
        let mut st = conn.prepare(&format!("SELECT name FROM pragma_table_info('{t}')"))?;
        let names = st.query_map([], |r| r.get::<_, String>(0))?.collect::<Result<Vec<_>, _>>()?;
        Ok(names.join(","))
    };
    let ours = cols("sync_self")? == "dev,counter,hlc,applying,stamp"
        && cols("sync_device")? == "n,id"
        && cols("sync_cell")? == "tbl,row_id,col,hlc,dev,counter"
        && cols("obsync_self")?.is_empty();
    let setting = cols("sync_setting")? == "key,value" && cols("obsync_setting")?.is_empty();
    if !ours && !setting {
        return Ok(());
    }
    in_tx(conn, |tx| {
        if ours {
            let mut st = tx.prepare(
                "SELECT name FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'sync\\_%' ESCAPE '\\'",
            )?;
            let old = st.query_map([], |r| r.get::<_, String>(0))?.collect::<Result<Vec<_>, _>>()?;
            drop(st);
            for name in old {
                tx.execute_batch(&format!("DROP TRIGGER {name}"))?;
            }
            tx.execute_batch(
                "DROP INDEX IF EXISTS sync_cell_counter; DROP INDEX IF EXISTS sync_tombstone_counter;
                 DROP INDEX IF EXISTS sync_task_number;",
            )?;
            for t in ["cell", "tombstone", "dirty", "self", "device", "peer", "name"] {
                tx.execute_batch(&format!("ALTER TABLE sync_{t} RENAME TO obsync_{t}"))?;
            }
            tx.execute_batch(NET_SQL)?; // the indexes under their new names
        }
        if setting {
            tx.execute_batch("ALTER TABLE sync_setting RENAME TO obsync_setting")?;
        }
        Ok(())
    })
}

/// Upstream migrations may drop a column or rebuild a table the triggers name, which fails (or silently loses the
/// triggers). So they go away before migrating, only when a migration will run.
pub(crate) fn before_migrations(conn: &Connection, migration_count: usize) -> Result<(), CoreError> {
    upgrade_old_names(conn)?;
    if !enabled(conn)? {
        return Ok(());
    }
    let applied: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0))?;
    if usize::try_from(applied).unwrap_or(usize::MAX) >= migration_count {
        return Ok(());
    }
    in_tx(conn, |tx| {
        for name in installed_triggers(tx)?.into_keys() {
            tx.execute_batch(&format!("DROP TRIGGER {name}"))?;
        }
        Ok(())
    })
}

/// The schema plus a capture-rule version; changing the version reinstalls triggers on existing stores.
const SCHEMA_STAMP: &str = "(SELECT group_concat(type || name || sql, char(10)) || char(10) || 'cascade-tomb-v1' FROM
    (SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'trigger') ORDER BY name))";

/// Reinstalls the triggers, drops leftovers, and gives rows written while the triggers were missing their cells.
/// Every open runs this, so the common case is one query: the schema stamp saved by the last install still matches.
/// Read-only when nothing is stale, so opening a second connection (the command line) takes no write lock.
pub(crate) fn after_migrations(conn: &Connection) -> Result<(), CoreError> {
    if !enabled(conn)? {
        return Ok(());
    }
    let current: bool =
        conn.query_row(&format!("SELECT stamp IS {SCHEMA_STAMP} FROM obsync_self"), [], |r| r.get(0))?;
    if current {
        return Ok(());
    }
    let seen_exists: bool = conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='obsync_seen')",
        [],
        |r| r.get(0),
    )?;
    if !seen_exists {
        in_tx(conn, |tx| {
            tx.execute_batch(
                "CREATE TABLE obsync_seen (device TEXT PRIMARY KEY, counter INTEGER NOT NULL) WITHOUT ROWID;",
            )?;
            let cache: bool = tx.query_row(
                "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name='obsync_http_server')",
                [],
                |r| r.get(0),
            )?;
            if cache {
                tx.execute("DELETE FROM obsync_http_server", [])?;
            }
            Ok(())
        })?;
    }
    if !relay_healthy(conn)? {
        in_tx(conn, |tx| ensure_relay(tx))?;
    }
    if stale(conn)? { in_tx(conn, |tx| install(tx)) } else { in_tx(conn, |tx| save_stamp(tx)) }
}

fn save_stamp(conn: &Connection) -> Result<(), CoreError> {
    conn.execute(&format!("UPDATE obsync_self SET stamp = {SCHEMA_STAMP}"), [])?;
    Ok(())
}

fn installed_triggers(conn: &Connection) -> Result<BTreeMap<String, String>, CoreError> {
    let mut statement = conn
        .prepare("SELECT name, sql FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'obsync\\_%' ESCAPE '\\'")?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

/// Triggers to create (new or changed) and names to drop (changed or leftover).
type TriggerDiff = (Vec<(String, String)>, Vec<String>);
fn trigger_diff(conn: &Connection) -> Result<TriggerDiff, CoreError> {
    let mut have = installed_triggers(conn)?;
    let (mut create, mut drop) = (vec![], vec![]);
    for (name, sql) in triggers(conn)? {
        match have.remove(&name) {
            Some(old) if old == sql => {}
            Some(_) => {
                drop.push(name.clone());
                create.push((name, sql));
            }
            None => create.push((name, sql)),
        }
    }
    drop.extend(have.into_keys());
    Ok((create, drop))
}

fn has_sync_id(conn: &Connection) -> bool {
    existing(conn, &HISTORY).iter().all(|t| conn.prepare(&format!("SELECT sync_id FROM {t} LIMIT 0")).is_ok())
}

fn stale(conn: &Connection) -> Result<bool, CoreError> {
    let (create, drop) = trigger_diff(conn)?;
    if !create.is_empty() || !drop.is_empty() || !has_sync_id(conn) {
        return Ok(true);
    }
    for t in existing(conn, &TABLES) {
        let sql = format!(
            "SELECT EXISTS (SELECT 1 FROM {t} x WHERE {} NOT EXISTS
               (SELECT 1 FROM obsync_cell WHERE tbl = '{t}' AND row_id = {} AND col = 'present'){})",
            if is_history(t) { "x.sync_id IS NULL OR" } else { "" },
            rid(t, "x"),
            shared_only(t)
        );
        if conn.query_row(&sql, [], |r| r.get::<_, bool>(0))? {
            return Ok(true);
        }
    }
    missing_orders(conn)
}

fn missing_orders(conn: &Connection) -> Result<bool, CoreError> {
    Ok(conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM lane l WHERE EXISTS (SELECT 1 FROM task WHERE lane_id = l.id) AND NOT EXISTS
             (SELECT 1 FROM obsync_cell WHERE tbl = 'lane_tasks' AND row_id = l.id))
         OR EXISTS (SELECT 1 FROM project p WHERE EXISTS (SELECT 1 FROM lane WHERE project_id = p.id) AND NOT EXISTS
             (SELECT 1 FROM obsync_cell WHERE tbl = 'project_lanes' AND row_id = p.id))",
        [],
        |r| r.get(0),
    )?)
}

fn install(conn: &Connection) -> Result<(), CoreError> {
    // Labels merged into another of the same name, so a late assignment of the old one still lands. Local, not synced.
    conn.execute_batch(
        "CREATE TABLE IF NOT EXISTS obsync_alias (old TEXT PRIMARY KEY, new TEXT NOT NULL) WITHOUT ROWID",
    )?;
    for t in existing(conn, &HISTORY) {
        if conn.prepare(&format!("SELECT sync_id FROM {t} LIMIT 0")).is_err() {
            conn.execute_batch(&format!("ALTER TABLE {t} ADD COLUMN sync_id TEXT"))?;
        }
        conn.execute_batch(&format!("CREATE UNIQUE INDEX IF NOT EXISTS {t}_sync_id ON {t} (sync_id)"))?;
        history_ids(conn, t)?;
    }
    let (create, drop) = trigger_diff(conn)?;
    for name in drop {
        conn.execute_batch(&format!("DROP TRIGGER {name}"))?;
    }
    for (_, sql) in create {
        conn.execute_batch(&sql)?;
    }
    drain_old_dirty(conn)?;
    backfill(conn)?;
    save_stamp(conn)
}

/// Ids for history rows from before sync come from their content (not at random), so two copies of one store
/// give the same id to the same row and pairing them does not double the history. Identical rows are told apart
/// by their order of appearance, which copies share.
fn history_ids(conn: &Connection, t: &str) -> Result<(), CoreError> {
    // FNV-1a: stable on every platform and build, unlike std's hasher.
    fn fnv(parts: &[&str], mut h: u64) -> u64 {
        for part in parts {
            for b in part.bytes().chain([0xff]) {
                h = (h ^ u64::from(b)).wrapping_mul(0x0100_0000_01b3);
            }
        }
        h
    }
    // What identifies a row: the same columns task_change always hashed, and for entity_change its entity too.
    let columns = if t == "task_change" {
        "task_id, at, field, old_value, new_value"
    } else {
        "entity, entity_id, at, field, old_value, new_value"
    };
    let mut statement = conn.prepare(&format!("SELECT seq, {columns} FROM {t} WHERE sync_id IS NULL ORDER BY seq"))?;
    let width = statement.column_count() - 1;
    let rows: Vec<(i64, Vec<String>)> = statement
        .query_map([], |r| {
            let content = (1..=width)
                .map(|i| r.get::<_, rusqlite::types::Value>(i))
                .collect::<Result<Vec<_>, rusqlite::Error>>()?;
            let content = content
                .into_iter()
                .map(|v| match v {
                    rusqlite::types::Value::Integer(n) => n.to_string(),
                    rusqlite::types::Value::Text(s) => s,
                    _ => String::new(),
                })
                .collect();
            Ok((r.get(0)?, content))
        })?
        .collect::<Result<_, _>>()?;
    let mut seen: BTreeMap<Vec<String>, u32> = BTreeMap::new();
    let mut set = conn.prepare(&format!("UPDATE {t} SET sync_id = ?2 WHERE seq = ?1"))?;
    for (seq, content) in rows {
        let nth = seen.entry(content.clone()).and_modify(|n| *n += 1).or_insert(0).to_string();
        let mut parts: Vec<&str> = content.iter().map(String::as_str).collect();
        parts.push(&nth);
        set.execute(params![
            seq,
            format!("{:016x}{:016x}", fnv(&parts, 0xcbf2_9ce4_8422_2325), fnv(&parts, 0x9e37_79b9_7f4a_7c15))
        ])?;
    }
    Ok(())
}

/// Cells for rows that have none (data from before sync, or written while the triggers were missing).
/// A column an upgrade added to a row that already has cells is stamped as old as the row (its `present` time), so a
/// PC upgraded later cannot beat, with the column's default, a value set since on a PC upgraded earlier.
fn backfill(conn: &Connection) -> Result<(), CoreError> {
    conn.execute(&format!("UPDATE obsync_self SET hlc = {HLC}"), [])?;
    let (dev, mut counter, hlc): (i64, i64, i64) =
        conn.query_row("SELECT dev, counter, hlc FROM obsync_self", [], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?;
    let task_cols = cell_cols(conn, "task")?;
    let claim_cols = ["agent", "agent_session", "agent_claim"];
    let grouped_claim = claim_cols.iter().all(|name| task_cols.iter().any(|col| col == name));
    for t in existing(conn, &TABLES) {
        for c in cell_cols(conn, t)? {
            if t == "task" && grouped_claim && claim_cols.contains(&c.as_str()) {
                continue;
            }
            let missing = format!(
                "FROM {t} AS x WHERE NOT EXISTS (SELECT 1 FROM obsync_cell WHERE tbl = '{t}' AND row_id = {} AND col = '{c}'){}",
                rid(t, "x"),
                shared_only(t)
            );
            let n: i64 = conn.query_row(&format!("SELECT count(*) {missing}"), [], |r| r.get(0))?;
            if n > 0 {
                conn.execute(
                    &format!(
                        "INSERT INTO obsync_cell SELECT '{t}', {row}, '{c}',
                           coalesce((SELECT hlc FROM obsync_cell p WHERE p.tbl = '{t}' AND p.row_id = {row} AND p.col = 'present'), ?1),
                           ?2, ?3 + row_number() OVER () {missing}",
                        row = rid(t, "x")
                    ),
                    params![hlc, dev, counter],
                )?;
                counter += n;
            }
        }
    }
    if grouped_claim {
        let ids: Vec<String> = conn
            .prepare(
                "SELECT t.id FROM task t WHERE NOT EXISTS (SELECT 1 FROM obsync_cell c \
                 WHERE c.tbl = 'task' AND c.row_id = t.id AND c.col IN ('agent', 'agent_session', 'agent_claim') \
                 GROUP BY c.row_id HAVING count(*) = 3 AND min(c.hlc) = max(c.hlc) AND min(c.dev) = max(c.dev) \
                 AND max(c.counter) - min(c.counter) = 2)",
            )?
            .query_map([], |row| row.get(0))?
            .collect::<Result<_, _>>()?;
        let mut insert = conn.prepare_cached(
            "INSERT INTO obsync_cell (tbl, row_id, col, hlc, dev, counter) \
             SELECT 'task', ?1, v.col, ?2, ?3, ?4 + v.i FROM \
                (SELECT 'agent' AS col, 1 AS i UNION ALL SELECT 'agent_session', 2 UNION ALL SELECT 'agent_claim', 3) v \
             WHERE true ON CONFLICT (tbl, row_id, col) DO UPDATE SET \
                hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter",
        )?;
        for id in ids {
            insert.execute(params![id, hlc, dev, counter])?;
            counter += 3;
        }
    }
    conn.execute("UPDATE obsync_self SET counter = ?1", [counter])?;
    for (kind, sql) in [
        (
            "lane_tasks",
            "SELECT l.id FROM lane l WHERE NOT EXISTS (SELECT 1 FROM obsync_cell WHERE tbl = 'lane_tasks' AND row_id = l.id)",
        ),
        (
            "project_lanes",
            "SELECT p.id FROM project p WHERE NOT EXISTS (SELECT 1 FROM obsync_cell WHERE tbl = 'project_lanes' AND row_id = p.id)",
        ),
    ] {
        let ids = conn.prepare(sql)?.query_map([], |r| r.get::<_, String>(0))?.collect::<Result<Vec<_>, _>>()?;
        for id in ids {
            stamp(conn, kind, &id, "order")?;
        }
    }
    Ok(())
}

fn bump(conn: &Connection, n: usize) -> Result<(), CoreError> {
    conn.execute(&format!("UPDATE obsync_self SET counter = counter + {n}, hlc = {HLC}"), [])?;
    Ok(())
}

/// Gives one cell a fresh stamp from this device.
fn stamp(conn: &Connection, t: &str, r: &str, c: &str) -> Result<(), CoreError> {
    bump(conn, 1)?;
    conn.execute(
        "INSERT INTO obsync_cell SELECT ?1, ?2, ?3, hlc, dev, counter FROM obsync_self WHERE true
         ON CONFLICT (tbl, row_id, col) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter",
        params![t, r, c],
    )?;
    Ok(())
}

/// Older triggers only marked order cells dirty in `obsync_dirty` and a later read stamped them. Stamp what such a
/// store still has pending, then drop the table: nothing writes it any more.
fn drain_old_dirty(conn: &Connection) -> Result<(), CoreError> {
    let has: bool = conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'obsync_dirty')",
        [],
        |r| r.get(0),
    )?;
    if !has {
        return Ok(());
    }
    let dirty: Vec<(String, String)> = conn
        .prepare("SELECT kind, id FROM obsync_dirty")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<Result<_, _>>()?;
    for (kind, id) in dirty {
        let table = if kind == "lane_tasks" { "lane" } else { "project" };
        let alive: bool =
            conn.query_row(&format!("SELECT EXISTS (SELECT 1 FROM {table} WHERE id = ?1)"), [&id], |r| r.get(0))?;
        if alive {
            stamp(conn, &kind, &id, "order")?;
        }
    }
    conn.execute_batch("DROP TABLE obsync_dirty")?;
    Ok(())
}

fn triggers(conn: &Connection) -> Result<Vec<(String, String)>, CoreError> {
    let mut out = vec![];
    let bump = |n: usize, extra: &str| {
        format!("UPDATE obsync_self SET counter = counter + {n}, hlc = {HLC} WHERE applying = 0{extra};")
    };
    let upsert = "ON CONFLICT (tbl, row_id, col) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter";
    let idle = "WHEN (SELECT applying FROM obsync_self) = 0";
    for t in existing(conn, &TABLES) {
        let cols = cell_cols(conn, t)?;
        let n = cols.len();
        let values = cols
            .iter()
            .enumerate()
            .map(|(i, c)| format!("SELECT '{c}' AS col, {} AS i", i + 1))
            .collect::<Vec<_>>()
            .join(" UNION ALL ");
        let (prefix, row) = if is_history(t) {
            (
                format!(
                    "UPDATE {t} SET sync_id = lower(hex(randomblob(16))) WHERE seq = NEW.seq AND sync_id IS NULL; "
                ),
                format!("(SELECT sync_id FROM {t} WHERE seq = NEW.seq)"),
            )
        } else {
            (String::new(), rid(t, "NEW"))
        };
        let whole = format!(
            "BEGIN {prefix}{} INSERT INTO obsync_cell SELECT '{t}', {row}, v.col, s.hlc, s.dev, s.counter - {n} + v.i \
             FROM obsync_self s, ({values}) v WHERE s.applying = 0 {upsert}; END",
            bump(n, "")
        );
        // A running timer (no `ended_at`) is not captured; stopping it stamps the whole row.
        let timer = t == "task_time_entry";
        let (on_insert, on_update, on_delete) = if timer {
            (
                " WHEN NEW.ended_at IS NOT NULL",
                " AND OLD.ended_at IS NOT NULL AND NEW.ended_at IS NOT NULL",
                " WHEN OLD.ended_at IS NOT NULL",
            )
        } else {
            ("", "", "")
        };
        out.push((
            format!("obsync_{t}_i"),
            format!("CREATE TRIGGER obsync_{t}_i AFTER INSERT ON {t}{on_insert} {whole}"),
        ));
        if timer {
            out.push((
                format!("obsync_{t}_stop"),
                format!(
                    "CREATE TRIGGER obsync_{t}_stop AFTER UPDATE OF ended_at ON {t} \
                     WHEN OLD.ended_at IS NULL AND NEW.ended_at IS NOT NULL {whole}"
                ),
            ));
        }
        let claim_cols = ["agent", "agent_session", "agent_claim"];
        let grouped_claim = t == "task" && claim_cols.iter().all(|name| cols.iter().any(|col| col == name));
        for c in cols.iter().filter(|c| *c != "present" && !(grouped_claim && claim_cols.contains(&c.as_str()))) {
            out.push((
                format!("obsync_{t}_u_{c}"),
                format!(
                    "CREATE TRIGGER obsync_{t}_u_{c} AFTER UPDATE OF {c} ON {t} WHEN OLD.{c} IS NOT NEW.{c}{on_update} BEGIN {} \
                     INSERT INTO obsync_cell SELECT '{t}', {}, '{c}', hlc, dev, counter FROM obsync_self WHERE applying = 0 {upsert}; END",
                    bump(1, ""),
                    rid(t, "NEW")
                ),
            ));
        }
        if grouped_claim {
            out.push((
                "obsync_task_u_claim".into(),
                format!(
                    "CREATE TRIGGER obsync_task_u_claim AFTER UPDATE OF agent, agent_session, agent_claim ON task \
                     WHEN OLD.agent IS NOT NEW.agent OR OLD.agent_session IS NOT NEW.agent_session \
                          OR OLD.agent_claim IS NOT NEW.agent_claim BEGIN {} \
                     INSERT INTO obsync_cell SELECT 'task', NEW.id, v.col, s.hlc, s.dev, s.counter - 3 + v.i \
                     FROM obsync_self s, (SELECT 'agent' AS col, 1 AS i UNION ALL \
                          SELECT 'agent_session', 2 UNION ALL SELECT 'agent_claim', 3) v \
                     WHERE s.applying = 0 {upsert}; END",
                    bump(3, "")
                ),
            ));
        }
        // A row a cascade removes while a remote change is applied gets a tombstone too, or a peer's later edit of it
        // is refused on every retry. It is dated just after the row it removes, so a re-stamped (rescued) row beats it.
        let cascaded = format!(
            "UPDATE obsync_self SET counter = counter + 1 WHERE applying = 2; \
             INSERT INTO obsync_tombstone SELECT '{t}', {row}, c.hlc + 1, s.dev, s.counter FROM obsync_self s, obsync_cell c \
             WHERE s.applying = 2 AND c.tbl = '{t}' AND c.row_id = {row} AND c.col = 'present' ON CONFLICT (tbl, row_id) DO NOTHING;",
            row = rid(t, "OLD")
        );
        let orders = match t {
            "lane" => "DELETE FROM obsync_cell WHERE tbl = 'lane_tasks' AND row_id = OLD.id; ",
            "project" => "DELETE FROM obsync_cell WHERE tbl = 'project_lanes' AND row_id = OLD.id; ",
            _ => "",
        };
        out.push((
            format!("obsync_{t}_d"),
            format!(
                "CREATE TRIGGER obsync_{t}_d AFTER DELETE ON {t}{on_delete} BEGIN {cascaded} \
                 DELETE FROM obsync_cell WHERE tbl = '{t}' AND row_id = {}; {orders}{} \
                 INSERT INTO obsync_tombstone SELECT '{t}', {}, hlc, dev, counter FROM obsync_self WHERE applying = 0 \
                 ON CONFLICT (tbl, row_id) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter; END",
                rid(t, "OLD"),
                bump(1, ""),
                rid(t, "OLD")
            ),
        ));
    }
    for (table, kind, parent) in [("task", "lane_tasks", "lane_id"), ("lane", "project_lanes", "project_id")] {
        let mark = format!(
            "{} INSERT INTO obsync_cell SELECT '{kind}', NEW.{parent}, 'order', hlc, dev, counter FROM obsync_self WHERE applying = 0 {upsert};",
            bump(1, "")
        );
        out.push((
            format!("obsync_{table}_o_i"),
            format!("CREATE TRIGGER obsync_{table}_o_i AFTER INSERT ON {table} {idle} BEGIN {mark} END"),
        ));
        out.push((
            format!("obsync_{table}_o_u"),
            format!(
                "CREATE TRIGGER obsync_{table}_o_u AFTER UPDATE OF sort_order, {parent} ON {table} {idle} \
                 AND (OLD.sort_order IS NOT NEW.sort_order OR OLD.{parent} IS NOT NEW.{parent}) BEGIN {mark} END"
            ),
        ));
    }
    Ok(out)
}
