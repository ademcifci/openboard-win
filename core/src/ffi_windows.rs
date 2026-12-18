//! A small C ABI for the Windows WinUI app until UniFFI has C# bindings.

use std::alloc::{self, Layout};
use std::collections::HashMap;
use std::ffi::CStr;
use std::os::raw::c_char;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::Path;
use std::sync::{Arc, Mutex, OnceLock};

use crate::ProjectStore;
use crate::error::CoreError;
use crate::model::{AgentSession, Lane, LinkKind, Priority, TaskItem, TaskKind, TaskStatus, ThemeMode, validate_date};
use crate::paths;
use crate::transfer::ImportMode;

#[derive(serde::Serialize)]
struct BoardJson {
    lanes: Vec<Lane>,
    tasks: Vec<TaskItem>,
    data_version: i64,
    /// Per task id: how many unfinished, unarchived items block it. Tasks nothing blocks are left out.
    blocked: HashMap<String, u32>,
}

#[derive(serde::Serialize)]
struct ProjectContextJson {
    labels: Vec<crate::model::TaskLabel>,
    modules: Vec<crate::model::Module>,
}

#[derive(serde::Deserialize)]
struct SaveTaskPayload {
    title: String,
    notes: String,
    priority: String,
    kind: String,
    #[serde(default)]
    module_id: Option<String>,
    #[serde(default)]
    due_date: Option<String>,
    #[serde(default)]
    label_ids: Vec<String>,
    #[serde(default)]
    move_to_lane_id: Option<String>,
    #[serde(default)]
    expected: Option<crate::store::TaskBaseline>,
}

/// # Safety
/// All pointers must be valid UTF-8 strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_task_json(
    path: *const c_char,
    project_id: *const c_char,
    lane_id: *const c_char,
    payload_json: *const c_char,
    at_top: bool,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let (Ok(path), Ok(project_id), Ok(lane_id), Ok(payload_json)) = (
            string_from_raw(path),
            string_from_raw(project_id),
            string_from_raw(lane_id),
            string_from_raw(payload_json),
        ) else {
            return pass_string(r#"{"error":"invalid input"}"#);
        };
        let store = match open_store(&path) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        finish_result((|| {
            let payload: SaveTaskPayload =
                serde_json::from_str(&payload_json).map_err(|error| CoreError::invalid(error.to_string()))?;
            let fields = crate::store::NewTaskFields {
                title: payload.title,
                notes: payload.notes,
                priority: parse_priority(&payload.priority)?,
                kind: parse_kind(&payload.kind)?,
                module_id: payload.module_id.filter(|id| !id.is_empty()),
                due_date: payload.due_date.filter(|date| !date.is_empty()),
                label_ids: payload.label_ids,
            };
            json_string(&store.create_task_with_fields(&project_id, &lane_id, fields, at_top)?)
        })())
    }))
}

fn apply_save_task(
    store: &ProjectStore,
    project_id: &str,
    task_id: &str,
    payload: SaveTaskPayload,
) -> Result<String, CoreError> {
    let fields = crate::store::NewTaskFields {
        title: payload.title,
        notes: payload.notes,
        priority: parse_priority(&payload.priority)?,
        kind: parse_kind(&payload.kind)?,
        module_id: payload.module_id.filter(|id| !id.is_empty()),
        due_date: payload.due_date.filter(|date| !date.is_empty()),
        label_ids: payload.label_ids,
    };
    store.save_task_with_fields(
        project_id,
        task_id,
        fields,
        payload.move_to_lane_id.filter(|id| !id.is_empty()),
        payload.expected,
    )?;

    board_json(store, project_id)
}

unsafe fn string_from_raw(raw: *const c_char) -> Result<String, *mut c_char> {
    if raw.is_null() {
        return Err(std::ptr::null_mut());
    }
    unsafe { CStr::from_ptr(raw) }.to_str().map(|text| text.to_owned()).map_err(|_| std::ptr::null_mut())
}

/// UTF-8 null-terminated buffer for the caller; free with [`openboard_string_free`].
fn pass_string(text: &str) -> *mut c_char {
    let size = text.len() + 1;
    let layout = Layout::array::<u8>(size).expect("layout");
    let pointer = unsafe { alloc::alloc(layout) };
    if pointer.is_null() {
        alloc::handle_alloc_error(layout);
    }
    unsafe {
        std::ptr::copy_nonoverlapping(text.as_bytes().as_ptr(), pointer, text.len());
        *pointer.add(text.len()) = 0;
    }
    pointer as *mut c_char
}

fn panic_string() -> *mut c_char {
    pass_string(r#"{"error":"internal panic"}"#)
}

fn escape_json(text: &str) -> String {
    text.replace('\\', "\\\\").replace('"', "\\\"")
}

fn json_string<T: serde::ser::Serialize>(value: &T) -> Result<String, CoreError> {
    serde_json::to_string(value).map_err(|error| CoreError::invalid(error.to_string()))
}

fn finish(mut result: String) -> *mut c_char {
    let out = pass_string(&result);
    result.clear();
    out
}

fn finish_result(result: Result<String, CoreError>) -> *mut c_char {
    match result {
        Ok(json) => finish(json),
        Err(error) => pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
    }
}

fn open_store(path: &str) -> Result<Arc<ProjectStore>, CoreError> {
    let _ = crate::previous::adopt_data(Path::new(path));
    ProjectStore::open(path.to_string())
}

/// A change token for the store that works across calls.
///
/// Every call in this module opens its own connection and closes it. SQLite's `PRAGMA data_version` only means
/// something on one connection that stays open (two reads on it differ when any other connection committed in
/// between), so on a fresh connection it never shows another process's writes. One connection per store file is
/// therefore kept open for the life of the process, and only that pragma is read from it. A write by this app's own
/// per-call connections counts as "another connection" too, which costs at most one extra reload.
fn watched_data_version(store: &ProjectStore) -> Result<i64, CoreError> {
    let path = store.path();
    if path == crate::store::IN_MEMORY {
        return store.data_version();
    }

    static WATCHERS: OnceLock<Mutex<HashMap<String, rusqlite::Connection>>> = OnceLock::new();
    let mut watchers = WATCHERS.get_or_init(Default::default).lock().unwrap_or_else(|poisoned| poisoned.into_inner());
    if !watchers.contains_key(path) {
        watchers.insert(path.to_string(), rusqlite::Connection::open(path)?);
    }

    Ok(watchers[path].query_row("PRAGMA data_version", [], |row| row.get(0))?)
}

fn board_json(store: &ProjectStore, project_id: &str) -> Result<String, CoreError> {
    let lanes = store.lanes(project_id.to_string())?;
    let tasks = store.tasks(project_id.to_string())?;
    let data_version = watched_data_version(store)?;
    let blocked = store.blocked_counts(project_id.to_string())?;
    json_string(&BoardJson { lanes, tasks, data_version, blocked })
}

unsafe fn with_store(path: *const c_char, run: impl FnOnce(&ProjectStore) -> Result<String, CoreError>) -> *mut c_char {
    let Ok(path) = (unsafe { string_from_raw(path) }) else {
        return pass_string(r#"{"error":"invalid path"}"#);
    };
    let store = match open_store(&path) {
        Ok(store) => store,
        Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
    };
    let out = finish_result(run(&store));
    drop(store);
    out
}

unsafe fn with_store2(
    path: *const c_char,
    arg: *const c_char,
    run: impl FnOnce(&ProjectStore, String) -> Result<String, CoreError>,
) -> *mut c_char {
    let Ok(path) = (unsafe { string_from_raw(path) }) else {
        return pass_string(r#"{"error":"invalid path"}"#);
    };
    let Ok(arg) = (unsafe { string_from_raw(arg) }) else {
        return pass_string(r#"{"error":"invalid argument"}"#);
    };
    let store = match open_store(&path) {
        Ok(store) => store,
        Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
    };
    let out = finish_result(run(&store, arg));
    drop(store);
    out
}

fn catch_store(call: impl FnOnce() -> *mut c_char + panic::UnwindSafe) -> *mut c_char {
    match catch_unwind(call) {
        Ok(result) => result,
        Err(_) => panic_string(),
    }
}

use std::panic;

/// Frees a string returned by this module.
///
/// # Safety
/// `raw` must be a pointer from this module's string-returning functions, and must only be freed once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_string_free(raw: *mut c_char) {
    if raw.is_null() {
        return;
    }
    unsafe {
        let mut length = 0usize;
        while *raw.add(length) != 0 {
            length += 1;
        }
        let size = length + 1;
        let layout = Layout::array::<u8>(size).expect("layout");
        alloc::dealloc(raw as *mut u8, layout);
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn openboard_default_store_path() -> *mut c_char {
    pass_string(&paths::default_store_path().to_string_lossy())
}

/// # Safety
/// `path` must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_projects_json(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store(path, |store| {
            let projects = store.projects(false)?;
            json_string(&projects)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_project(path: *const c_char, name: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, name, |store, name| {
            store.create_project(name)?;
            json_string(&store.projects(false)?)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_board_json(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, project_id, |store, project_id| board_json(store, &project_id))
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_task(
    path: *const c_char,
    lane_id: *const c_char,
    title: *const c_char,
) -> *mut c_char {
    unsafe { openboard_create_task_at(path, lane_id, title, true) }
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_task_at(
    path: *const c_char,
    lane_id: *const c_char,
    title: *const c_char,
    at_top: bool,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let Ok(title) = string_from_raw(title) else {
            return pass_string(r#"{"error":"invalid title"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let task = store.create_task(lane_id, title, at_top)?;
            board_json(&store, &task.project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_move_task(
    path: *const c_char,
    task_id: *const c_char,
    lane_id: *const c_char,
    index: u32,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let task = store.move_task(task_id, lane_id, index)?;
            board_json(&store, &task.project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_update_task(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
    title: *const c_char,
    notes: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(title) = string_from_raw(title) else {
            return pass_string(r#"{"error":"invalid title"}"#);
        };
        let Ok(notes) = string_from_raw(notes) else {
            return pass_string(r#"{"error":"invalid notes"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let mut task = store
                .tasks(project_id.clone())?
                .into_iter()
                .find(|task| task.id == task_id)
                .ok_or_else(|| CoreError::not_found(&task_id))?;
            task.title = title;
            task.notes = notes;
            store.update_task(task)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

fn parse_import_mode(mode: &str) -> Result<ImportMode, CoreError> {
    match mode.to_lowercase().as_str() {
        "replace" => Ok(ImportMode::Replace),
        "merge" => Ok(ImportMode::Merge),
        _ => Err(CoreError::invalid("import mode must be merge or replace")),
    }
}

fn parse_status(status: &str) -> Result<TaskStatus, CoreError> {
    match status.to_lowercase().as_str() {
        "backlog" => Ok(TaskStatus::Backlog),
        "todo" => Ok(TaskStatus::Todo),
        "doing" => Ok(TaskStatus::Doing),
        "done" => Ok(TaskStatus::Done),
        _ => Err(CoreError::invalid("status must be backlog, todo, doing, or done")),
    }
}

fn parse_priority(text: &str) -> Result<Priority, CoreError> {
    let text = text.trim().to_lowercase();
    let text = if text.is_empty() || text == "no priority" { "none".to_string() } else { text };
    Priority::parse(&text).ok_or_else(|| CoreError::invalid("priority must be none, low, medium, high, or urgent"))
}

fn parse_kind(text: &str) -> Result<TaskKind, CoreError> {
    let text = text.trim().to_lowercase();
    TaskKind::parse(&text).ok_or_else(|| CoreError::invalid("type must be task, bug, feature, or improvement"))
}

/// `null` means leave unchanged; valid UTF-8 means set (empty clears optional strings).
unsafe fn optional_arg(raw: *const c_char) -> Result<Option<String>, *mut c_char> {
    if raw.is_null() {
        return Ok(None);
    }
    unsafe { string_from_raw(raw).map(Some) }
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_search_json(path: *const c_char, query: *const c_char, limit: u32) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(query) = string_from_raw(query) else {
            return pass_string(r#"{"error":"invalid query"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| json_string(&store.search(query, limit)?))());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_export_json(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe { with_store(path, |store| store.export_json()) }))
}

/// # Safety
/// Pointers must be valid UTF-8. `mode` is `merge` or `replace`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_import_json(
    path: *const c_char,
    json: *const c_char,
    mode: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(json) = string_from_raw(json) else {
            return pass_string(r#"{"error":"invalid json"}"#);
        };
        let Ok(mode) = string_from_raw(mode) else {
            return pass_string(r#"{"error":"invalid mode"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let summary = store.import_json(json, parse_import_mode(&mode)?)?;
            json_string(&summary)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_archive_task(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.archive_task(task_id)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. Permanently removes the task (no undo).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_delete_task(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.delete_task(task_id)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `payload_json` is a JSON object: title, notes, priority, kind, module_id, due_date, label_ids, move_to_lane_id.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_save_task_json(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
    payload_json: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(payload_json) = string_from_raw(payload_json) else {
            return pass_string(r#"{"error":"invalid payload"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let payload: SaveTaskPayload =
                serde_json::from_str(&payload_json).map_err(|error| CoreError::invalid(error.to_string()))?;
            apply_save_task(&store, &project_id, &task_id, payload)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_archived_tasks_json(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, project_id, |store, project_id| {
            let tasks = store.archived_tasks(project_id)?;
            json_string(&tasks)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_restore_task(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.restore_task(task_id)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// Reads a nullable argument: null means none. Invalid UTF-8 is an error the caller gets back as null.
unsafe fn nullable(raw: *const c_char) -> Result<Option<String>, CoreError> {
    unsafe { optional_arg(raw) }.map_err(|_| CoreError::invalid("argument is not valid UTF-8"))
}

/// Gives a task to an agent; returns the task. The claim key is never serialized, so a caller that must
/// resume a claim passes the key it already has in `claim` (null for none).
///
/// # Safety
/// Pointers must be valid UTF-8; `claim` may be null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_claim_task(
    path: *const c_char,
    task_id: *const c_char,
    agent: *const c_char,
    claim: *const c_char,
    force: bool,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store(path, |store| {
            let id = string_from_raw(task_id).map_err(|_| CoreError::invalid("invalid task"))?;
            let agent = string_from_raw(agent).map_err(|_| CoreError::invalid("invalid agent"))?;
            json_string(&store.claim_task(id, agent, nullable(claim)?, force)?)
        })
    }))
}

/// Hands a task back (idle); returns the task. Null `agent` and `claim` release whoever holds it.
///
/// # Safety
/// Pointers must be valid UTF-8; `agent` and `claim` may be null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_release_task(
    path: *const c_char,
    task_id: *const c_char,
    agent: *const c_char,
    claim: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store(path, |store| {
            let id = string_from_raw(task_id).map_err(|_| CoreError::invalid("invalid task"))?;
            json_string(&store.release_task(id, nullable(agent)?, nullable(claim)?)?)
        })
    }))
}

/// Marks a held task `working` or `blocked`; returns the task.
///
/// # Safety
/// Pointers must be valid UTF-8; `agent` and `claim` may be null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_set_agent_session(
    path: *const c_char,
    task_id: *const c_char,
    session: *const c_char,
    agent: *const c_char,
    claim: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store(path, |store| {
            let id = string_from_raw(task_id).map_err(|_| CoreError::invalid("invalid task"))?;
            let session = string_from_raw(session).map_err(|_| CoreError::invalid("invalid session"))?;
            let session = AgentSession::parse(session.trim())
                .ok_or_else(|| CoreError::invalid("session must be working or blocked"))?;
            json_string(&store.set_agent_session(id, session, nullable(agent)?, nullable(claim)?)?)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_project_context_json(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, project_id, |store, project_id| {
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. `color` may be null (defaults to `gray`).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_label(
    path: *const c_char,
    project_id: *const c_char,
    name: *const c_char,
    color: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let Ok(color) = optional_arg(color) else {
            return pass_string(r#"{"error":"invalid color"}"#);
        };
        let color = color.unwrap_or_else(|| "gray".into());
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.create_label(project_id.clone(), name, color)?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_update_label(
    path: *const c_char,
    project_id: *const c_char,
    label_id: *const c_char,
    name: *const c_char,
    color: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(label_id) = string_from_raw(label_id) else {
            return pass_string(r#"{"error":"invalid label"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let Ok(color) = optional_arg(color) else {
            return pass_string(r#"{"error":"invalid color"}"#);
        };
        let color = color.unwrap_or_else(|| "gray".into());
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let existing = store.labels(project_id.clone())?.into_iter().find(|label| label.id == label_id);
            let Some(existing) = existing else {
                return Err(CoreError::not_found(&label_id));
            };
            store.update_label(crate::model::TaskLabel {
                id: label_id,
                name,
                color,
                project_id: existing.project_id,
                sort_order: existing.sort_order,
            })?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_delete_label(
    path: *const c_char,
    project_id: *const c_char,
    label_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(label_id) = string_from_raw(label_id) else {
            return pass_string(r#"{"error":"invalid label"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.delete_label(label_id)?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. `description` may be null (empty).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_module(
    path: *const c_char,
    project_id: *const c_char,
    name: *const c_char,
    description: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let Ok(description) = optional_arg(description) else {
            return pass_string(r#"{"error":"invalid description"}"#);
        };
        let description = description.unwrap_or_default();
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.create_module(project_id.clone(), name, description)?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. `description` may be null (empty).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_update_module(
    path: *const c_char,
    project_id: *const c_char,
    module_id: *const c_char,
    name: *const c_char,
    description: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(module_id) = string_from_raw(module_id) else {
            return pass_string(r#"{"error":"invalid module"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let Ok(description) = optional_arg(description) else {
            return pass_string(r#"{"error":"invalid description"}"#);
        };
        let description = description.unwrap_or_default();
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let existing = store
                .modules(project_id.clone())?
                .into_iter()
                .find(|module| module.id == module_id)
                .ok_or_else(|| CoreError::not_found(&module_id))?;
            store.update_module(crate::model::Module {
                id: module_id,
                name,
                description,
                project_id: existing.project_id,
                sort_order: existing.sort_order,
                archived: existing.archived, // openboard-win: keep upstream archive flag
            })?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_delete_module(
    path: *const c_char,
    project_id: *const c_char,
    module_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(module_id) = string_from_raw(module_id) else {
            return pass_string(r#"{"error":"invalid module"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.delete_module(module_id)?;
            let context =
                ProjectContextJson { labels: store.labels(project_id.clone())?, modules: store.modules(project_id)? };
            json_string(&context)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `path` and `project_id` must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_export_project_json(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, project_id, |store, project_id| store.export_project_json(project_id))
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_delete_project(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.delete_project(project_id)?;
            json_string(&store.projects(false)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_task_history_json(path: *const c_char, task_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, task_id, |store, task_id| {
            let history = store.task_history(task_id)?;
            json_string(&history)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_task_links_json(path: *const c_char, task_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, task_id, |store, task_id| json_string(&store.links(task_id)?))
    }))
}

unsafe fn change_link(
    path: *const c_char,
    project_id: *const c_char,
    source_id: *const c_char,
    kind: *const c_char,
    target: *const c_char,
    add: bool,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(source_id) = string_from_raw(source_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(kind) = string_from_raw(kind) else {
            return pass_string(r#"{"error":"invalid kind"}"#);
        };
        let Ok(target) = string_from_raw(target) else {
            return pass_string(r#"{"error":"invalid target"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let kind =
                LinkKind::parse(&kind).ok_or_else(|| CoreError::invalid(format!("Unknown link kind '{kind}'.")))?;
            if add {
                store.add_link(source_id, kind, target)?;
            } else {
                store.remove_link(source_id, kind, target)?;
            }
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `kind` is `blocks`, `relates`, or `evidence`. `target` is a task id, or for `evidence` a URL or path.
/// Returns the board of `project_id`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_add_link(
    path: *const c_char,
    project_id: *const c_char,
    source_id: *const c_char,
    kind: *const c_char,
    target: *const c_char,
) -> *mut c_char {
    unsafe { change_link(path, project_id, source_id, kind, target, true) }
}

/// # Safety
/// Same arguments as [`openboard_add_link`]. Returns the board of `project_id`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_remove_link(
    path: *const c_char,
    project_id: *const c_char,
    source_id: *const c_char,
    kind: *const c_char,
    target: *const c_char,
) -> *mut c_char {
    unsafe { change_link(path, project_id, source_id, kind, target, false) }
}

/// # Safety
/// `label_ids_json` is a JSON array of label ids, for example `["id1","id2"]`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_set_task_labels(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
    label_ids_json: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(label_ids_json) = string_from_raw(label_ids_json) else {
            return pass_string(r#"{"error":"invalid labels"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let label_ids: Vec<String> =
                serde_json::from_str(&label_ids_json).map_err(|error| CoreError::invalid(error.to_string()))?;
            store.set_task_labels(task_id, label_ids)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Null `priority`, `kind`, `module_id`, or `due_date` leaves that field unchanged.
/// Empty `module_id` or `due_date` clears the module or due date.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_update_task_fields(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
    priority: *const c_char,
    kind: *const c_char,
    module_id: *const c_char,
    due_date: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let priority_text = match optional_arg(priority) {
            Ok(value) => value,
            Err(error) => return error,
        };
        let kind_text = match optional_arg(kind) {
            Ok(value) => value,
            Err(error) => return error,
        };
        let module_text = match optional_arg(module_id) {
            Ok(value) => value,
            Err(error) => return error,
        };
        let due_text = match optional_arg(due_date) {
            Ok(value) => value,
            Err(error) => return error,
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let mut task = store
                .tasks(project_id.clone())?
                .into_iter()
                .find(|task| task.id == task_id)
                .ok_or_else(|| CoreError::not_found(&task_id))?;
            if let Some(text) = priority_text {
                task.priority = parse_priority(&text)?;
            }
            if let Some(text) = kind_text {
                task.kind = parse_kind(&text)?;
            }
            if let Some(text) = module_text {
                task.module_id = if text.is_empty() { None } else { Some(text) };
            }
            if let Some(text) = due_text {
                task.due_date = if text.is_empty() {
                    None
                } else {
                    validate_date(&text)?;
                    Some(text)
                };
            }
            store.update_task(task)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

#[derive(serde::Deserialize)]
struct ProjectThemePatch {
    project_id: String,
    #[serde(default)]
    theme_colors: Option<Vec<String>>,
    #[serde(default)]
    theme_intensity: Option<i64>,
    #[serde(default)]
    theme_grain: Option<i64>,
    #[serde(default)]
    theme_mode: Option<String>,
    #[serde(default)]
    name: Option<String>,
    #[serde(default)]
    key: Option<String>,
    #[serde(default)]
    icon: Option<String>,
    #[serde(default)]
    notes: Option<String>,
}

fn parse_pin_kind(text: &str) -> Result<crate::model::PinKind, CoreError> {
    match text.to_lowercase().as_str() {
        "task" => Ok(crate::model::PinKind::Task),
        "module" => Ok(crate::model::PinKind::Module),
        _ => Err(CoreError::invalid("pin kind must be task or module")),
    }
}

fn parse_theme_mode(text: &str) -> Result<ThemeMode, CoreError> {
    ThemeMode::parse(text).ok_or_else(|| CoreError::invalid("theme_mode must be auto, light, or dark"))
}

/// # Safety
/// `path` and `json` must be valid UTF-8. JSON shape: `ProjectThemePatch`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_update_project_json(path: *const c_char, json: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(json_text) = string_from_raw(json) else {
            return pass_string(r#"{"error":"invalid json"}"#);
        };
        let patch: ProjectThemePatch = match serde_json::from_str(&json_text) {
            Ok(patch) => patch,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            let projects = store.projects(false)?;
            let mut project = projects
                .into_iter()
                .find(|project| project.id == patch.project_id)
                .ok_or_else(|| CoreError::not_found(&patch.project_id))?;
            if let Some(colors) = patch.theme_colors {
                project.theme_colors = colors;
            }
            if let Some(intensity) = patch.theme_intensity {
                project.theme_intensity = intensity;
            }
            if let Some(grain) = patch.theme_grain {
                project.theme_grain = grain;
            }
            if let Some(mode) = patch.theme_mode.as_deref() {
                project.theme_mode = parse_theme_mode(mode)?;
            }
            if let Some(name) = patch.name {
                project.name = name;
            }
            if let Some(key) = patch.key {
                project.key = key;
            }
            if let Some(icon) = patch.icon {
                project.icon = icon;
            }
            if let Some(notes) = patch.notes {
                project.notes = notes;
            }
            store.update_project(project)?;
            json_string(&store.projects(false)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_pins_json(path: *const c_char, project_id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store2(path, project_id, |store, project_id| {
            let pins = store.pins(project_id)?;
            json_string(&pins)
        })
    }))
}

/// # Safety
/// `kind` is `task` or `module`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_pin_item(
    path: *const c_char,
    project_id: *const c_char,
    kind: *const c_char,
    item_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(kind) = string_from_raw(kind) else {
            return pass_string(r#"{"error":"invalid kind"}"#);
        };
        let Ok(item_id) = string_from_raw(item_id) else {
            return pass_string(r#"{"error":"invalid item"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.pin_item(parse_pin_kind(&kind)?, item_id)?;
            json_string(&store.pins(project_id)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `kind` is `task` or `module`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_unpin_item(
    path: *const c_char,
    project_id: *const c_char,
    kind: *const c_char,
    item_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(kind) = string_from_raw(kind) else {
            return pass_string(r#"{"error":"invalid kind"}"#);
        };
        let Ok(item_id) = string_from_raw(item_id) else {
            return pass_string(r#"{"error":"invalid item"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.unpin_item(parse_pin_kind(&kind)?, item_id)?;
            json_string(&store.pins(project_id)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `status` is `todo`, `doing`, or `done` (not `backlog`).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_create_lane(
    path: *const c_char,
    project_id: *const c_char,
    name: *const c_char,
    status: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let Ok(status) = string_from_raw(status) else {
            return pass_string(r#"{"error":"invalid status"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.create_lane(project_id.clone(), name, parse_status(&status)?)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_rename_lane(
    path: *const c_char,
    project_id: *const c_char,
    lane_id: *const c_char,
    name: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let Ok(name) = string_from_raw(name) else {
            return pass_string(r#"{"error":"invalid name"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.rename_lane(lane_id, name)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. `status` is `backlog`, `todo`, `doing`, or `done`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_set_task_status(
    path: *const c_char,
    project_id: *const c_char,
    task_id: *const c_char,
    status: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(task_id) = string_from_raw(task_id) else {
            return pass_string(r#"{"error":"invalid task"}"#);
        };
        let Ok(status) = string_from_raw(status) else {
            return pass_string(r#"{"error":"invalid status"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.set_task_status(task_id, parse_status(&status)?)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8. `status` is `todo`, `doing`, or `done` (not `backlog`).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_set_lane_status(
    path: *const c_char,
    project_id: *const c_char,
    lane_id: *const c_char,
    status: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let Ok(status) = string_from_raw(status) else {
            return pass_string(r#"{"error":"invalid status"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.set_lane_status(lane_id, parse_status(&status)?)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_move_lane(
    path: *const c_char,
    project_id: *const c_char,
    lane_id: *const c_char,
    index: u32,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.move_lane(lane_id, index)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_move_pin(
    path: *const c_char,
    project_id: *const c_char,
    pin_id: *const c_char,
    index: u32,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(pin_id) = string_from_raw(pin_id) else {
            return pass_string(r#"{"error":"invalid pin"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.move_pin(pin_id, index)?;
            json_string(&store.pins(project_id)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `include_archived` is 0 or 1.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_projects_all_json(path: *const c_char, include_archived: u8) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_store(path, |store| {
            let projects = store.projects(include_archived != 0)?;
            json_string(&projects)
        })
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_set_project_archived(
    path: *const c_char,
    project_id: *const c_char,
    archived: u8,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.set_project_archived(project_id, archived != 0)?;
            json_string(&store.projects(false)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// Pointers must be valid UTF-8.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_move_project(
    path: *const c_char,
    project_id: *const c_char,
    index: u32,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.move_project(project_id, index)?;
            json_string(&store.projects(false)?)
        })());
        drop(store);
        out
    }))
}

/// # Safety
/// `move_tasks_to` must be another lane in the same project.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_delete_lane(
    path: *const c_char,
    project_id: *const c_char,
    lane_id: *const c_char,
    move_tasks_to: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path_text) = string_from_raw(path) else {
            return pass_string(r#"{"error":"invalid path"}"#);
        };
        let Ok(project_id) = string_from_raw(project_id) else {
            return pass_string(r#"{"error":"invalid project"}"#);
        };
        let Ok(lane_id) = string_from_raw(lane_id) else {
            return pass_string(r#"{"error":"invalid lane"}"#);
        };
        let Ok(move_tasks_to) = string_from_raw(move_tasks_to) else {
            return pass_string(r#"{"error":"invalid target lane"}"#);
        };
        let store = match open_store(&path_text) {
            Ok(store) => store,
            Err(error) => return pass_string(&format!(r#"{{"error":"{}"}}"#, escape_json(&error.to_string()))),
        };
        let out = finish_result((|| {
            store.delete_lane(lane_id, move_tasks_to)?;
            board_json(&store, &project_id)
        })());
        drop(store);
        out
    }))
}

/// Sync for the app (feature `sync-net`): one running service per canonical store path, JSON in and out like the rest.
#[cfg(feature = "sync-net")]
mod sync {
    use super::*;
    use crate::sync::net::{self, KEY_SERVICE, SyncService};

    type Services = Mutex<HashMap<String, Arc<SyncService>>>;

    fn services() -> std::sync::MutexGuard<'static, HashMap<String, Arc<SyncService>>> {
        static SERVICES: OnceLock<Services> = OnceLock::new();
        SERVICES.get_or_init(Default::default).lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    fn key(store: &ProjectStore) -> String {
        std::fs::canonicalize(store.path())
            .map_or_else(|_| store.path().to_string(), |p| p.to_string_lossy().into_owned())
    }

    /// The running service, started first when sync is on for the store and it is stopped.
    fn running(service: &str, store: &ProjectStore) -> Result<Arc<SyncService>, CoreError> {
        let mut map = services();
        if let Some(running) = map.get(&key(store)) {
            return Ok(running.clone());
        }
        if !net::is_enabled(store)? {
            return Err(CoreError::invalid("Sync is off for this store."));
        }
        let started = Arc::new(SyncService::start_as(service, store.path(), &net::stored_name(store))?);
        map.insert(key(store), started.clone());
        Ok(started)
    }

    pub(super) fn status(store: &ProjectStore) -> Result<String, CoreError> {
        let running = services().get(&key(store)).cloned();
        net::status_json(store, running.as_deref())
    }

    pub(super) fn enable(service: &str, store: &ProjectStore, name: &str) -> Result<String, CoreError> {
        net::enable_store(store, service, store.path(), Some(name).filter(|n| !n.trim().is_empty()))?;
        status(store)
    }

    pub(super) fn start(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
        if net::is_enabled(store)? {
            running(service, store)?;
        }
        status(store)
    }

    /// Blocks up to about 2 s while the service shuts down; the lock is not held meanwhile. A pair or sync still in
    /// progress on another thread ends with an error, and nothing it was doing is written afterwards.
    pub(super) fn stop(store: &ProjectStore) -> Result<String, CoreError> {
        let stopped = services().remove(&key(store));
        if let Some(service) = &stopped {
            service.close();
        }
        drop(stopped);
        status(store)
    }

    pub(super) fn pair_code(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
        let code = running(service, store)?.pair_code();
        json_string(&serde_json::json!({ "code": code, "expires": net::code_expires(&code)? }))
    }

    pub(super) fn pair(service: &str, store: &ProjectStore, code: &str) -> Result<String, CoreError> {
        json_string(&serde_json::json!({ "name": running(service, store)?.pair(code)? }))
    }

    pub(super) fn unpair(service: &str, store: &ProjectStore, device: &str) -> Result<String, CoreError> {
        running(service, store)?.unpair(device)?;
        status(store)
    }

    pub(super) fn now(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
        let report: Vec<_> = running(service, store)?
            .sync_now()
            .into_iter()
            .map(|(device, r)| serde_json::json!({ "device": device, "synced": r.is_ok(), "error": r.err().map(|e| e.to_string()) }))
            .collect();
        json_string(&report)
    }

    /// `{"relay": "https://..." or null, "local_only": bool}`; a running service restarts to use them.
    pub(super) fn settings(service: &str, store: &ProjectStore, json: &str) -> Result<String, CoreError> {
        #[derive(serde::Deserialize)]
        struct Settings {
            relay: Option<String>,
            #[serde(default)]
            local_only: bool,
        }
        let s: Settings = serde_json::from_str(json).map_err(|e| CoreError::invalid(format!("Bad settings: {e}")))?;
        net::set_settings(&store.connection(), s.relay.as_deref(), s.local_only)?;
        if services().contains_key(&key(store)) {
            stop(store)?;
            start(service, store)?;
        }
        status(store)
    }

    /// The other PCs keep their data; this store forgets its peers and its key.
    pub(super) fn disable(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
        // Closed first so an unfinished pair cannot turn sync back on; left in the map until sync is off so a call
        // in between finds the closed service instead of starting a new one.
        let k = key(store);
        let closed = services().get(&k).cloned();
        if let Some(running) = &closed {
            running.close();
        }
        let off = store.sync_disable();
        let removed = services().remove(&k);
        drop((removed, closed)); // the lock is not held while it shuts down
        off?;
        net::forget_key(service, store.path())?;
        status(store)
    }

    unsafe fn call(path: *const c_char, run: impl FnOnce(&ProjectStore) -> Result<String, CoreError>) -> *mut c_char {
        catch_store(AssertUnwindSafe(|| unsafe { with_store(path, run) }))
    }

    unsafe fn call2(
        path: *const c_char,
        arg: *const c_char,
        run: impl FnOnce(&ProjectStore, String) -> Result<String, CoreError>,
    ) -> *mut c_char {
        catch_store(AssertUnwindSafe(|| unsafe { with_store2(path, arg, run) }))
    }

    /// # Safety
    /// Pointers must be valid UTF-8.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_status(path: *const c_char) -> *mut c_char {
        unsafe { call(path, status) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_enable(path: *const c_char, name: *const c_char) -> *mut c_char {
        unsafe { call2(path, name, |store, name| enable(KEY_SERVICE, store, &name)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_start(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| start(KEY_SERVICE, store)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. Blocks up to about 2 s: call it off the UI thread.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_stop(path: *const c_char) -> *mut c_char {
        unsafe { call(path, stop) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_pair_code(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| pair_code(KEY_SERVICE, store)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. Blocks up to about 30 s: call it off the UI thread.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_pair(path: *const c_char, code: *const c_char) -> *mut c_char {
        unsafe { call2(path, code, |store, code| pair(KEY_SERVICE, store, &code)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. May block for several seconds (it tells the other PC).
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_unpair(path: *const c_char, device: *const c_char) -> *mut c_char {
        unsafe { call2(path, device, |store, device| unpair(KEY_SERVICE, store, &device)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. Blocks while it syncs: call it off the UI thread.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_now(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| now(KEY_SERVICE, store)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. Blocks about 2 s when sync is running: call it off the UI thread.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_settings(path: *const c_char, json: *const c_char) -> *mut c_char {
        unsafe { call2(path, json, |store, json| settings(KEY_SERVICE, store, &json)) }
    }

    /// # Safety
    /// Pointers must be valid UTF-8. Blocks about 2 s: call it off the UI thread.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_disable(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| disable(KEY_SERVICE, store)) }
    }

    // An HTTP sync server (feature `sync-http-client`; PROTOCOL.md section 4). The sign-in lives in the credential
    // store, the address in the store; the background service, when running, syncs with it by itself.
    // claim, login, devices, remove, rotate and forget call the server: call them off the UI thread.

    /// `{"url", "secret"}` or `{"url", "code"}`.
    #[cfg(feature = "sync-http-client")]
    #[derive(serde::Deserialize)]
    struct ServerSignIn {
        url: String,
        #[serde(default)]
        secret: String,
        #[serde(default)]
        code: String,
    }

    #[cfg(feature = "sync-http-client")]
    fn sign_in(json: &str) -> Result<ServerSignIn, CoreError> {
        serde_json::from_str(json).map_err(|e| CoreError::invalid(format!("Bad server details: {e}")))
    }

    /// Claims the server with its setup secret (once). Returns `{code, seconds_left, otpauth}`.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_claim(path: *const c_char, json: *const c_char) -> *mut c_char {
        unsafe {
            call2(path, json, |store, json| {
                let s = sign_in(&json)?;
                json_string(&crate::sync::client::claim(store, KEY_SERVICE, &s.url, &s.secret)?)
            })
        }
    }

    /// Signs in with a code. Returns the sync status.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_login(path: *const c_char, json: *const c_char) -> *mut c_char {
        unsafe {
            call2(path, json, |store, json| {
                let s = sign_in(&json)?;
                crate::sync::client::login(store, KEY_SERVICE, &s.url, &s.code)?;
                status(store)
            })
        }
    }

    /// `{code, seconds_left, otpauth}`; an error on a PC that did not claim the server. No network.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_code(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| json_string(&crate::sync::client::code(store, KEY_SERVICE)?)) }
    }

    /// `{"devices": [{device, name, last_seen}]}`.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_devices(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| json_string(&crate::sync::client::devices(store, KEY_SERVICE)?)) }
    }

    /// Signs a device out of the server. Returns the device list.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_remove(path: *const c_char, device: *const c_char) -> *mut c_char {
        unsafe {
            call2(path, device, |store, device| {
                crate::sync::client::remove(store, KEY_SERVICE, &device)?;
                json_string(&crate::sync::client::devices(store, KEY_SERVICE)?)
            })
        }
    }

    /// A new code seed. Returns `{code, seconds_left, otpauth}`.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_rotate(path: *const c_char) -> *mut c_char {
        unsafe { call(path, |store| json_string(&crate::sync::client::rotate(store, KEY_SERVICE)?)) }
    }

    /// Signs this PC out of the server and forgets it, token and seed too. Returns the sync status.
    ///
    /// # Safety
    /// Pointers must be valid UTF-8.
    #[cfg(feature = "sync-http-client")]
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn openboard_sync_server_forget(path: *const c_char) -> *mut c_char {
        unsafe {
            call(path, |store| {
                crate::sync::client::forget(store, KEY_SERVICE)?;
                status(store)
            })
        }
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[cfg(feature = "sync-http-client")]
        #[test]
        fn server_calls_without_a_server_say_so_and_forget_is_harmless() {
            let store = open_store(":memory:").unwrap();
            assert!(crate::sync::client::devices(&store, "OpenBoard sync (ffi unit test)").is_err());
            assert!(sign_in("{").is_err() && sign_in(r#"{"url": "https://x"}"#).is_ok());
            let status: serde_json::Value = serde_json::from_str(&status(&store).unwrap()).unwrap();
            assert!(status["server"].is_null());
        }

        // Its own service name: a real "OpenBoard sync" identity is never touched.
        const TEST_SERVICE: &str = "OpenBoard sync (ffi unit test)";

        #[test]
        fn the_service_map_starts_stops_and_disable_forgets_the_key() {
            let dir = std::env::temp_dir().join(format!("openboard-ffi-sync-{}", crate::db::new_id()));
            std::fs::create_dir_all(&dir).unwrap();
            let path = dir.join("OpenBoard.sqlite").to_string_lossy().into_owned();
            let store = open_store(&path).unwrap();
            let parse = |json: String| serde_json::from_str::<serde_json::Value>(&json).unwrap();

            let off = parse(status(&store).unwrap());
            assert_eq!((off["enabled"].as_bool(), off["running"].as_bool()), (Some(false), Some(false)));
            assert!(pair_code(TEST_SERVICE, &store).is_err(), "sync is off: no code");

            let on = parse(enable(TEST_SERVICE, &store, "Test PC").unwrap());
            assert_eq!(
                (on["enabled"].as_bool(), on["running"].as_bool(), on["name"].as_str()),
                (Some(true), Some(false), Some("Test PC"))
            );
            for _ in 0..2 {
                assert_eq!(parse(start(TEST_SERVICE, &store).unwrap())["running"], true);
            }
            assert_eq!(services().values().filter(|s| s.device() == on["device"].as_str().unwrap()).count(), 1);
            assert!(parse(pair_code(TEST_SERVICE, &store).unwrap())["code"].as_str().unwrap().starts_with("ob1-"));
            for _ in 0..2 {
                let stopped = parse(stop(&store).unwrap());
                assert_eq!(
                    (stopped["running"].as_bool(), stopped["peers"].as_array().map(Vec::len)),
                    (Some(false), Some(0))
                );
            }

            start(TEST_SERVICE, &store).unwrap();
            let gone = parse(disable(TEST_SERVICE, &store).unwrap());
            assert_eq!((gone["enabled"].as_bool(), gone["running"].as_bool()), (Some(false), Some(false)));
            assert!(net::read_key(TEST_SERVICE, &net::key_user(&path)).unwrap().is_none(), "the key is forgotten");
            drop(store);
            let _ = std::fs::remove_dir_all(dir);
        }
    }
}

#[cfg(test)]
mod tests {
    use std::ffi::{CStr, CString};
    use std::os::raw::c_char;

    use super::*;

    fn temp_store() -> (std::path::PathBuf, CString) {
        let dir = std::env::temp_dir().join(format!("openboard-ffi-{}", crate::db::new_id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let store = dir.join("OpenBoard.sqlite");
        (dir, CString::new(store.to_str().unwrap()).unwrap())
    }

    fn board_version(path: &CString, project_id: &str) -> i64 {
        let project_id_c = CString::new(project_id).unwrap();
        let raw =
            unsafe { openboard_board_json(path.as_ptr() as *const c_char, project_id_c.as_ptr() as *const c_char) };
        let text = unsafe { CStr::from_ptr(raw) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(raw) };
        let board: serde_json::Value = serde_json::from_str(&text).unwrap();
        board["data_version"].as_i64().unwrap_or_else(|| panic!("no data_version in {text}"))
    }

    // Every call here opens its own connection, so the board's version must come from something that outlives
    // them: PRAGMA data_version on a fresh connection says nothing about other connections' writes.
    #[test]
    fn board_version_changes_when_another_connection_writes_and_only_then() {
        let (dir, path) = temp_store();
        let store = open_store(path.to_str().unwrap()).unwrap();
        let project = store.create_project("Pickup".to_string()).unwrap();
        let lane_id = store.lanes(project.id.clone()).unwrap()[0].id.clone();

        let first = board_version(&path, &project.id);
        assert_eq!(board_version(&path, &project.id), first, "nothing changed, so the version must not");

        // The `openboard` command, an agent, or a second window: another connection commits.
        let writer = open_store(path.to_str().unwrap()).unwrap();
        writer.create_task(lane_id, "Added elsewhere".to_string(), true).unwrap();
        drop(writer);

        let after = board_version(&path, &project.id);
        assert_ne!(after, first, "a commit from another connection must change the version");
        assert_eq!(board_version(&path, &project.id), after, "and it must settle again once nothing else writes");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn claim_block_and_release_through_the_c_interface() {
        let (dir, path) = temp_store();
        let store = open_store(path.to_str().unwrap()).unwrap();
        let project = store.create_project("Claims".to_string()).unwrap();
        let lane_id = store.lanes(project.id.clone()).unwrap()[0].id.clone();
        let task = store.create_task(lane_id, "Ship".to_string(), true).unwrap();
        drop(store);
        let call = |raw: *mut c_char| -> serde_json::Value {
            let text = unsafe { CStr::from_ptr(raw) }.to_str().unwrap().to_owned();
            unsafe { openboard_string_free(raw) };
            serde_json::from_str(&text).unwrap()
        };
        let id = CString::new(task.id).unwrap();
        let agent = CString::new("Claude").unwrap();
        let null = std::ptr::null();
        let claimed = call(unsafe { openboard_claim_task(path.as_ptr(), id.as_ptr(), agent.as_ptr(), null, false) });
        assert_eq!((claimed["agent"].as_str(), claimed["agent_session"].as_str()), (Some("claude"), Some("working")));
        assert!(claimed.get("agent_claim").is_none(), "the claim key must not cross the C interface");
        let other = CString::new("codex").unwrap();
        let refused = call(unsafe { openboard_claim_task(path.as_ptr(), id.as_ptr(), other.as_ptr(), null, false) });
        assert!(refused["error"].is_string(), "{refused}");
        let blocked = CString::new("blocked").unwrap();
        let state =
            call(unsafe { openboard_set_agent_session(path.as_ptr(), id.as_ptr(), blocked.as_ptr(), null, null) });
        assert_eq!(state["agent_session"], "blocked");
        let released = call(unsafe { openboard_release_task(path.as_ptr(), id.as_ptr(), null, null) });
        assert_eq!((released["agent"].as_str(), released["agent_session"].as_str()), (Some("claude"), Some("idle")));
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn create_project_and_board_round_trip() {
        let (dir, path) = temp_store();
        let name = CString::new("Website").unwrap();
        let raw = unsafe { openboard_create_project(path.as_ptr() as *const c_char, name.as_ptr() as *const c_char) };
        let json = unsafe { CStr::from_ptr(raw) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(raw) };
        assert!(json.contains("Website"));

        let projects_raw = unsafe { openboard_projects_json(path.as_ptr() as *const c_char) };
        let projects_text = unsafe { CStr::from_ptr(projects_raw) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(projects_raw) };
        let projects: Vec<serde_json::Value> = serde_json::from_str(&projects_text).unwrap();
        let project_id = projects[0]["id"].as_str().unwrap();

        let project_id_c = CString::new(project_id).unwrap();
        let board_raw =
            unsafe { openboard_board_json(path.as_ptr() as *const c_char, project_id_c.as_ptr() as *const c_char) };
        let board = unsafe { CStr::from_ptr(board_raw) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(board_raw) };
        assert!(board.contains("lanes"));
        assert!(board.contains("Backlog"));

        let board_value: serde_json::Value = serde_json::from_str(&board).unwrap();
        let lane_id = board_value["lanes"][0]["id"].as_str().unwrap();
        let title = CString::new("Ship Windows build").unwrap();
        let lane_c = CString::new(lane_id).unwrap();
        let after_create = unsafe {
            openboard_create_task(
                path.as_ptr() as *const c_char,
                lane_c.as_ptr() as *const c_char,
                title.as_ptr() as *const c_char,
            )
        };
        let created = unsafe { CStr::from_ptr(after_create) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(after_create) };
        assert!(created.contains("Ship Windows build"), "{created}");
        for (text, at_top) in [("Bottom task", false), ("Top task", true)] {
            let title = CString::new(text).unwrap();
            let result = unsafe { openboard_create_task_at(path.as_ptr(), lane_c.as_ptr(), title.as_ptr(), at_top) };
            let response = unsafe { CStr::from_ptr(result) }.to_str().unwrap().to_owned();
            unsafe { openboard_string_free(result) };
            assert!(!response.contains("\"error\""), "{response}");
        }
        let store = open_store(path.to_str().unwrap()).unwrap();
        let mut tasks = store.tasks(project_id.to_string()).unwrap();
        tasks.sort_by_key(|task| task.sort_order);
        assert_eq!(
            tasks.iter().map(|task| task.title.as_str()).collect::<Vec<_>>(),
            ["Top task", "Ship Windows build", "Bottom task"]
        );
        drop(store);
        let payload =
            CString::new(r#"{"title":"Atomic FFI","notes":"Details","priority":"high","kind":"bug","label_ids":[]}"#)
                .unwrap();
        let result = unsafe {
            openboard_create_task_json(path.as_ptr(), project_id_c.as_ptr(), lane_c.as_ptr(), payload.as_ptr(), false)
        };
        let result_text = unsafe { CStr::from_ptr(result) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(result) };
        let task: serde_json::Value = serde_json::from_str(&result_text).unwrap();
        assert_eq!(task["title"], "Atomic FFI");
        assert_eq!(task["notes"], "Details");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn update_project_theme_json() {
        let (dir, path) = temp_store();
        let name = CString::new("Colors").unwrap();
        unsafe {
            openboard_string_free(openboard_create_project(
                path.as_ptr() as *const c_char,
                name.as_ptr() as *const c_char,
            ));
        };
        let projects_raw = unsafe { openboard_projects_json(path.as_ptr() as *const c_char) };
        let projects: Vec<serde_json::Value> =
            serde_json::from_str(unsafe { CStr::from_ptr(projects_raw) }.to_str().unwrap()).unwrap();
        unsafe { openboard_string_free(projects_raw) };
        let project_id = projects[0]["id"].as_str().unwrap();
        let patch_body = serde_json::json!({
            "project_id": project_id,
            "theme_colors": ["#AABBCC", "#112233"],
            "theme_intensity": 70,
            "theme_grain": 25,
            "theme_mode": "light"
        });
        let patch = CString::new(patch_body.to_string()).unwrap();
        let out =
            unsafe { openboard_update_project_json(path.as_ptr() as *const c_char, patch.as_ptr() as *const c_char) };
        let text = unsafe { CStr::from_ptr(out) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(out) };
        assert!(text.contains("#AABBCC"));
        assert!(text.contains("light"));
        let patch = CString::new(serde_json::json!({"project_id": project_id, "name": "Renamed"}).to_string()).unwrap();
        let out = unsafe { openboard_update_project_json(path.as_ptr(), patch.as_ptr()) };
        let text = unsafe { CStr::from_ptr(out) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(out) };
        assert!(text.contains("#AABBCC"));
        let patch =
            CString::new(serde_json::json!({"project_id": project_id, "theme_colors": []}).to_string()).unwrap();
        let out = unsafe { openboard_update_project_json(path.as_ptr(), patch.as_ptr()) };
        let text = unsafe { CStr::from_ptr(out) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(out) };
        let projects: Vec<serde_json::Value> = serde_json::from_str(&text).unwrap();
        assert_eq!(projects[0]["theme_colors"], serde_json::json!([]));
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn call_text(raw: *mut c_char) -> serde_json::Value {
        let text = unsafe { CStr::from_ptr(raw) }.to_str().unwrap().to_owned();
        unsafe { openboard_string_free(raw) };
        serde_json::from_str(&text).unwrap_or_else(|_| panic!("not json: {text}"))
    }

    #[test]
    fn links_add_list_and_remove_through_the_c_interface() {
        let (dir, path) = temp_store();
        let store = open_store(path.to_str().unwrap()).unwrap();
        let project = store.create_project("Pickup".to_string()).unwrap();
        let lane_id = store.lanes(project.id.clone()).unwrap()[1].id.clone();
        let first = store.create_task(lane_id.clone(), "First".to_string(), false).unwrap();
        let second = store.create_task(lane_id, "Second".to_string(), false).unwrap();
        drop(store);
        let c = |text: &str| CString::new(text).unwrap();
        let (project_id, first_id, second_id, blocks) = (c(&project.id), c(&first.id), c(&second.id), c("blocks"));

        let board = call_text(unsafe {
            openboard_add_link(
                path.as_ptr(),
                project_id.as_ptr(),
                first_id.as_ptr(),
                blocks.as_ptr(),
                second_id.as_ptr(),
            )
        });
        assert_eq!(board["blocked"], serde_json::json!({ second.id.clone(): 1 }), "{board}");

        let links = call_text(unsafe { openboard_task_links_json(path.as_ptr(), second_id.as_ptr()) });
        assert_eq!((links[0]["kind"].as_str(), links[0]["direction"].as_str()), (Some("blocks"), Some("in")));
        assert_eq!(links[0]["display_id"], format!("{}-1", project.key));

        let again = call_text(unsafe {
            openboard_add_link(
                path.as_ptr(),
                project_id.as_ptr(),
                first_id.as_ptr(),
                blocks.as_ptr(),
                second_id.as_ptr(),
            )
        });
        assert!(again["error"].as_str().unwrap().contains("already exists"), "{again}");
        let bad_kind = c("mentions");
        let error = call_text(unsafe {
            openboard_add_link(
                path.as_ptr(),
                project_id.as_ptr(),
                first_id.as_ptr(),
                bad_kind.as_ptr(),
                second_id.as_ptr(),
            )
        });
        assert!(error["error"].is_string());

        let evidence = c("evidence");
        let reference = c("https://example.com");
        call_text(unsafe {
            openboard_add_link(
                path.as_ptr(),
                project_id.as_ptr(),
                first_id.as_ptr(),
                evidence.as_ptr(),
                reference.as_ptr(),
            )
        });
        let first_links = call_text(unsafe { openboard_task_links_json(path.as_ptr(), first_id.as_ptr()) });
        assert_eq!(first_links.as_array().unwrap().len(), 2);

        let board = call_text(unsafe {
            openboard_remove_link(
                path.as_ptr(),
                project_id.as_ptr(),
                first_id.as_ptr(),
                blocks.as_ptr(),
                second_id.as_ptr(),
            )
        });
        assert_eq!(board["blocked"], serde_json::json!({}));
        let _ = std::fs::remove_dir_all(dir);
    }
}
