//! Browser bindings for the shared core: JSON in, JSON out, one `call` for every operation.
//! Operation names follow `core/src/ffi.rs` (projects, create_project, ...). Runs in a dedicated Worker.
use std::cell::RefCell;
use std::sync::Arc;

use openboard_core::ProjectStore;
use serde_json::{Value, json};
use sqlite_wasm_vfs::sahpool::{OpfsSAHPoolCfg, install};
use wasm_bindgen::prelude::*;

thread_local! { static STORE: RefCell<Option<Arc<ProjectStore>>> = const { RefCell::new(None) }; }

fn err(e: impl std::fmt::Display) -> JsError {
    JsError::new(&e.to_string())
}

/// Installs the OPFS SyncAccessHandle-pool VFS (no COOP/COEP needed) as SQLite's default, then opens the store.
#[wasm_bindgen]
pub async fn open(name: String) -> Result<(), JsError> {
    install::<sqlite_wasm_rs::WasmOsCallback>(&OpfsSAHPoolCfg::default(), true).await.map_err(err)?;
    let store = ProjectStore::open(name).map_err(err)?;
    STORE.with(|s| *s.borrow_mut() = Some(store));
    Ok(())
}

fn text<'a>(args: &'a Value, key: &str) -> Result<&'a str, JsError> {
    args.get(key).and_then(Value::as_str).ok_or_else(|| err(format!("missing {key}")))
}

#[wasm_bindgen]
pub fn call(op: &str, args_json: &str) -> Result<String, JsError> {
    let store = STORE.with(|s| s.borrow().clone()).ok_or_else(|| err("open() first"))?;
    let args: Value = serde_json::from_str(args_json).map_err(err)?;
    let out = match op {
        "projects" => serde_json::to_string(&store.projects(false).map_err(err)?),
        "create_project" => serde_json::to_string(&store.create_project(text(&args, "name")?.into()).map_err(err)?),
        "tasks" => serde_json::to_string(&store.tasks(text(&args, "project_id")?.into()).map_err(err)?),
        "create_task" => {
            let lanes = store.lanes(text(&args, "project_id")?.into()).map_err(err)?;
            let lane = lanes.first().ok_or_else(|| err("project has no lane"))?;
            serde_json::to_string(&store.create_task(lane.id.clone(), text(&args, "title")?.into(), false).map_err(err)?)
        }
        "update_task_title" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|t| t.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("no such task"))?;
            let title = text(&args, "title")?.into();
            serde_json::to_string(&store.update_task(openboard_core::TaskItem { title, ..task }).map_err(err)?)
        }
        "export_json" => return store.export_json().map_err(err),
        _ => return Err(err(json!({ "unknown_op": op }))),
    };
    out.map_err(err)
}
