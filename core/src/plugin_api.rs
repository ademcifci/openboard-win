//! What code outside this crate needs from it (our sync, `plugins/sync`). Thin wrappers over crate-private items, so
//! upstream's files keep their own visibility and merge cleanly. Not a public API: nothing here is stable.
//! See `docs/SYNC-PLUGIN-PLAN.md`.

use std::sync::MutexGuard;

use rusqlite::Connection;

use crate::error::CoreError;
use crate::model::{Lane, Project, TaskChange, TaskItem, TaskStatus};
use crate::{ProjectStore, db};

pub type Migration = fn(&Connection) -> Result<(), CoreError>;

pub const MIGRATIONS: &[Migration] = db::MIGRATIONS;

pub fn migrate(conn: &Connection, migrations: &[Migration]) -> Result<(), CoreError> {
    db::migrate(conn, migrations)
}

/// The store's own connection, locked.
pub fn connection(store: &ProjectStore) -> MutexGuard<'_, Connection> {
    store.connection()
}

pub fn store_path(store: &ProjectStore) -> &str {
    store.path()
}

pub fn record_change(conn: &Connection, change: &TaskChange, stamped: bool) -> Result<(), CoreError> {
    db::record_change(conn, change, stamped)
}

pub fn now_millis() -> i64 {
    db::now_millis()
}

pub fn project(conn: &Connection, id: &str) -> Result<Project, CoreError> {
    db::project(conn, id)
}

/// `base`, or `base` with the first number that makes it a key no other project has.
pub fn unique_key(conn: &Connection, base: &str, project_id: &str) -> Result<String, CoreError> {
    db::unique_key(conn, base, project_id)
}

pub fn take_task_number(conn: &Connection, project_id: &str) -> Result<i64, CoreError> {
    db::take_task_number(conn, project_id)
}

pub fn lane(conn: &Connection, id: &str) -> Result<Lane, CoreError> {
    db::lane(conn, id)
}

pub fn first_lane_with_status(
    conn: &Connection,
    project_id: &str,
    status: TaskStatus,
) -> Result<Option<Lane>, CoreError> {
    db::first_lane_with_status(conn, project_id, status)
}

pub fn task(conn: &Connection, id: &str) -> Result<TaskItem, CoreError> {
    db::task(conn, id)
}

pub fn upsert_task(conn: &Connection, task: &TaskItem) -> Result<(), CoreError> {
    db::upsert_task(conn, task)
}

pub fn end_claim_if_finished(conn: &Connection, task: &TaskItem, actor: &str) -> Result<bool, CoreError> {
    crate::store::end_claim_if_finished(conn, task, actor)
}

// The C ABI helpers `plugins/sync/src/ffi.rs` uses, so its functions answer exactly like the rest of the DLL.

use std::os::raw::c_char;
use std::sync::Arc;

pub fn open_store(path: &str) -> Result<Arc<ProjectStore>, CoreError> {
    crate::ffi_windows::open_store(path)
}

pub fn json_string<T: serde::ser::Serialize>(value: &T) -> Result<String, CoreError> {
    crate::ffi_windows::json_string(value)
}

pub fn catch_store(call: impl FnOnce() -> *mut c_char + std::panic::UnwindSafe) -> *mut c_char {
    crate::ffi_windows::catch_store(call)
}

/// # Safety
/// `path` must be null or a valid null-terminated string.
pub unsafe fn with_store(
    path: *const c_char,
    run: impl FnOnce(&ProjectStore) -> Result<String, CoreError>,
) -> *mut c_char {
    unsafe { crate::ffi_windows::with_store(path, run) }
}

/// # Safety
/// `path` and `arg` must be null or valid null-terminated strings.
pub unsafe fn with_store2(
    path: *const c_char,
    arg: *const c_char,
    run: impl FnOnce(&ProjectStore, String) -> Result<String, CoreError>,
) -> *mut c_char {
    unsafe { crate::ffi_windows::with_store2(path, arg, run) }
}

// For the tests that put a connector's `apply` and our sync on one store.

pub fn changes_for(
    store: &ProjectStore,
    since: i64,
    limit: u32,
    device: &str,
    actor: &str,
) -> Result<Vec<serde_json::Value>, CoreError> {
    store.changes_for(since, limit, device, actor)
}

/// Returns how many lines were applied and skipped.
pub fn apply_changes(store: &ProjectStore, lines: &[serde_json::Value]) -> Result<(u32, u32), CoreError> {
    let summary = store.apply_changes(lines)?;
    Ok((summary.applied, summary.skipped))
}

pub fn device(store: &ProjectStore) -> Result<String, CoreError> {
    store.device()
}

/// What opening a store does to its connection: pragmas, the hooks around the migrations, the migrations.
pub fn prepare(conn: &Connection) -> Result<(), CoreError> {
    db::prepare(conn)
}

pub fn with_status(task: TaskItem, status: TaskStatus) -> TaskItem {
    task.with_status(status)
}
