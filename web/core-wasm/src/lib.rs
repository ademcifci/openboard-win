//! Browser bindings for the shared core: JSON in, JSON out, one `call` for every operation.
//! Operation names follow `core/src/ffi.rs` (projects, create_project, ...). Runs in a dedicated Worker.
use std::cell::RefCell;
use std::sync::Arc;

use openboard_core::ProjectStore;
use openboard_sync::SyncStore as _;
use rsqlite_vfs::VfsFilesManager;
use serde_json::{Value, json};
use sqlite_wasm_vfs::sahpool::{OpfsSAHPoolCfg, OpfsSAHPoolUtil, install};
use wasm_bindgen::prelude::*;

thread_local! { static STORE: RefCell<Option<Arc<ProjectStore>>> = const { RefCell::new(None) }; }
thread_local! { static SYNC: RefCell<Option<openboard_sync::http::ClientSync>> = const { RefCell::new(None) }; }
thread_local! { static POOL: RefCell<Option<OpfsSAHPoolUtil>> = const { RefCell::new(None) }; }
thread_local! { static ERASE_FAILED: RefCell<bool> = const { RefCell::new(false) }; }

fn err(e: impl std::fmt::Display) -> JsError {
    JsError::new(&e.to_string())
}

/// Installs the OPFS SyncAccessHandle-pool VFS (no COOP/COEP needed) as SQLite's default, then opens the store.
#[wasm_bindgen]
pub async fn open(name: String) -> Result<(), JsError> {
    let pool = install::<sqlite_wasm_rs::WasmOsCallback>(&OpfsSAHPoolCfg::default(), true)
        .await
        .map_err(err)?;
    POOL.with(|p| *p.borrow_mut() = Some(pool));
    openboard_sync::register(); // before the first store opens
    let store = ProjectStore::open(name).map_err(err)?;
    STORE.with(|s| *s.borrow_mut() = Some(store));
    Ok(())
}

/// Close this store and remove only its database and SQLite sidecars from the shared VFS pool.
#[wasm_bindgen]
pub async fn forget_local() -> Result<(), JsError> {
    if ERASE_FAILED.with(|failed| *failed.borrow()) {
        return Err(err(
            "Clear this site's data in your browser to finish removing the local copy.",
        ));
    }
    SYNC.with(|s| *s.borrow_mut() = None);
    let had_store = STORE.with(|s| s.borrow_mut().take().is_some());
    let pool = POOL
        .with(|p| p.borrow().clone())
        .ok_or_else(|| err("open() first"))?;
    let names = pool.names().map_err(err)?;
    if had_store
        && !names
            .iter()
            .any(|name| name.trim_start_matches('/') == "openboard.sqlite")
    {
        ERASE_FAILED.with(|failed| *failed.borrow_mut() = true);
        return Err(err(
            "Could not locate the local database; clear this site's data in your browser.",
        ));
    }
    for name in names {
        let base = name.trim_start_matches('/');
        if [
            "openboard.sqlite",
            "openboard.sqlite-journal",
            "openboard.sqlite-wal",
            "openboard.sqlite-shm",
        ]
        .contains(&base)
            && pool.remove(&name).map_err(err)?
        {
            // The removed file is the last unused slot; remove that slot itself so its old bytes do not remain.
            if !matches!(pool.reduce_capacity(1).await, Ok(1)) {
                ERASE_FAILED.with(|failed| *failed.borrow_mut() = true);
                return Err(err(
                    "Could not remove a local file; clear this site's data in your browser.",
                ));
            }
        }
    }
    Ok(())
}

/// Stands in for the claim key, which stays in the core: a release names the exact claim the person saw.
fn claim_tag(task: &openboard_core::TaskItem) -> String {
    use std::hash::{Hash, Hasher};
    let mut hash = std::hash::DefaultHasher::new();
    (&task.agent, &task.agent_claim).hash(&mut hash);
    format!("{:016x}", hash.finish())
}

fn text<'a>(args: &'a Value, key: &str) -> Result<&'a str, JsError> {
    args.get(key)
        .and_then(Value::as_str)
        .ok_or_else(|| err(format!("missing {key}")))
}

#[wasm_bindgen]
pub fn call(op: &str, args_json: &str) -> Result<String, JsError> {
    let store = STORE
        .with(|s| s.borrow().clone())
        .ok_or_else(|| err("open() first"))?;
    let args: Value = serde_json::from_str(args_json).map_err(err)?;
    let out = match op {
        "projects" => serde_json::to_string(&store.projects(false).map_err(err)?),
        "projects_all" => serde_json::to_string(&store.projects(true).map_err(err)?),
        "move_project" => {
            let projects = store.projects(false).map_err(err)?;
            let expected: Vec<String> = serde_json::from_value(
                args.get("expected")
                    .cloned()
                    .ok_or_else(|| err("missing project order"))?,
            )
            .map_err(err)?;
            if projects
                .iter()
                .map(|project| &project.id)
                .ne(expected.iter())
            {
                return Err(err("Project order changed elsewhere. Try again."));
            }
            let index = args
                .get("index")
                .and_then(Value::as_u64)
                .and_then(|index| u32::try_from(index).ok())
                .ok_or_else(|| err("invalid project position"))?;
            serde_json::to_string(
                &store
                    .move_project(text(&args, "id")?.into(), index)
                    .map_err(err)?,
            )
        }
        "set_project_archived" => {
            let id = text(&args, "id")?;
            let project = store
                .projects(true)
                .map_err(err)?
                .into_iter()
                .find(|project| project.id == id)
                .ok_or_else(|| err("Project no longer exists."))?;
            let archived = args
                .get("archived")
                .and_then(Value::as_bool)
                .ok_or_else(|| err("missing archived state"))?;
            if project.archived == archived {
                return Err(err("The project changed elsewhere. Refresh and try again."));
            }
            serde_json::to_string(
                &store
                    .set_project_archived(project.id, archived)
                    .map_err(err)?,
            )
        }
        "delete_project" => {
            store.delete_project(text(&args, "id")?.to_string()).map_err(err)?;
            Ok("null".to_string())
        }
        "update_project_fields" => {
            let id = text(&args, "id")?;
            let project = store
                .projects(false)
                .map_err(err)?
                .into_iter()
                .find(|project| project.id == id)
                .ok_or_else(|| err("Project no longer exists."))?;
            if project.name != text(&args, "expected_name")?
                || project.key != text(&args, "expected_key")?
                || project.notes != text(&args, "expected_notes")?
                || project.color != text(&args, "expected_color")?
                || project.icon != text(&args, "expected_icon")?
            {
                return Err(err(
                    "The project changed elsewhere. Copy your edits and reopen the form.",
                ));
            }
            serde_json::to_string(
                &store
                    .update_project(openboard_core::Project {
                        name: text(&args, "name")?.into(),
                        key: text(&args, "key")?.into(),
                        notes: text(&args, "notes")?.into(),
                        color: text(&args, "color")?.into(),
                        icon: text(&args, "icon")?.into(),
                        ..project
                    })
                    .map_err(err)?,
            )
        }
        // The theme (up to three #RRGGBB colours, intensity, grain), checked against what the editor started from; the sidebar mode is left as stored.
        "update_project_theme" => {
            let id = text(&args, "id")?;
            let project = store
                .projects(false)
                .map_err(err)?
                .into_iter()
                .find(|project| project.id == id)
                .ok_or_else(|| err("Project no longer exists."))?;
            let colors = |key: &str| -> Result<Vec<String>, JsError> {
                serde_json::from_value(args.get(key).cloned().ok_or_else(|| err(format!("missing {key}")))?).map_err(err)
            };
            let number = |key: &str| args.get(key).and_then(Value::as_i64).ok_or_else(|| err(format!("missing {key}")));
            if project.theme_colors != colors("expected_colors")?
                || project.theme_intensity != number("expected_intensity")?
                || project.theme_grain != number("expected_grain")?
            {
                return Err(err("The theme changed elsewhere. Reopen the editor."));
            }
            serde_json::to_string(
                &store
                    .update_project(openboard_core::Project {
                        theme_colors: colors("theme_colors")?,
                        theme_intensity: number("theme_intensity")?,
                        theme_grain: number("theme_grain")?,
                        ..project
                    })
                    .map_err(err)?,
            )
        }
        // Key, icon and colour are optional; empty picks the core's own default.
        "create_project" => {
            let optional = |key: &str| args.get(key).and_then(Value::as_str).unwrap_or("").to_string();
            let mut draft = openboard_core::NewProject::named(text(&args, "name")?.into());
            (draft.key, draft.icon, draft.color) = (optional("key"), optional("icon"), optional("color"));
            serde_json::to_string(&store.create_project_from(draft).map_err(err)?)
        }
        "suggest_project_key" => serde_json::to_string(
            &store
                .suggest_project_key(text(&args, "name")?.into())
                .map_err(err)?,
        ),
        "tasks" => {
            let tasks = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?;
            let mut rows = serde_json::to_value(&tasks).map_err(|e| err(e.to_string()))?;
            for (index, task) in tasks.iter().enumerate() {
                if task.agent_session.holds() {
                    rows[index]["claim_tag"] = json!(claim_tag(task));
                }
            }
            serde_json::to_string(&rows)
        }
        "lanes" => serde_json::to_string(
            &store
                .lanes(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "labels" => serde_json::to_string(
            &store
                .labels(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "modules" => serde_json::to_string(
            &store
                .modules(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "cycles" => serde_json::to_string(
            &store
                .cycles(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "pins" => {
            serde_json::to_string(&store.pins(text(&args, "project_id")?.into()).map_err(err)?)
        }
        "set_pin" => {
            let project = text(&args, "project_id")?;
            let item_id = text(&args, "id")?;
            let kind: openboard_core::PinKind = serde_json::from_value(
                args.get("kind")
                    .cloned()
                    .ok_or_else(|| err("missing pin kind"))?,
            )
            .map_err(err)?;
            let exists = match kind {
                openboard_core::PinKind::Task => store
                    .tasks(project.into())
                    .map_err(err)?
                    .iter()
                    .any(|item| item.id == item_id),
                openboard_core::PinKind::Cycle => store
                    .cycles(project.into())
                    .map_err(err)?
                    .iter()
                    .any(|item| item.id == item_id),
                openboard_core::PinKind::Module => store
                    .modules(project.into())
                    .map_err(err)?
                    .iter()
                    .any(|item| item.id == item_id),
            };
            if !exists {
                return Err(err("The item no longer exists in this project."));
            }
            let present = store
                .pins(project.into())
                .map_err(err)?
                .iter()
                .any(|pin| pin.kind == kind && pin.item_id == item_id);
            let expected = args
                .get("expected")
                .and_then(Value::as_bool)
                .ok_or_else(|| err("missing expected pin state"))?;
            if present != expected {
                return Err(err("The pin changed elsewhere. Refresh and try again."));
            }
            if present {
                store.unpin_item(kind, item_id.into()).map_err(err)?;
            } else {
                store.pin_item(kind, item_id.into()).map_err(err)?;
            }
            return Ok("{}".into());
        }
        "move_pin" => {
            let pins = store.pins(text(&args, "project_id")?.into()).map_err(err)?;
            let expected: Vec<String> = serde_json::from_value(
                args.get("expected")
                    .cloned()
                    .ok_or_else(|| err("missing pin order"))?,
            )
            .map_err(err)?;
            if pins.iter().map(|pin| &pin.id).ne(expected.iter()) {
                return Err(err("Pin order changed elsewhere. Try again."));
            }
            let id = text(&args, "id")?;
            if !pins.iter().any(|pin| pin.id == id) {
                return Err(err("Pin no longer exists."));
            }
            let index = args
                .get("index")
                .and_then(Value::as_u64)
                .and_then(|n| u32::try_from(n).ok())
                .ok_or_else(|| err("invalid pin position"))?;
            serde_json::to_string(&store.move_pin(id.into(), index).map_err(err)?)
        }
        "create_cycle" => serde_json::to_string(
            &store
                .create_cycle(
                    text(&args, "project_id")?.into(),
                    text(&args, "name")?.into(),
                    text(&args, "start_date")?.into(),
                    text(&args, "end_date")?.into(),
                )
                .map_err(err)?,
        ),
        "update_cycle" | "delete_cycle" => {
            let cycle = store
                .cycles(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|cycle| cycle.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Cycle no longer exists."))?;
            if cycle.name != text(&args, "expected_name")?
                || cycle.start_date != text(&args, "expected_start_date")?
                || cycle.end_date != text(&args, "expected_end_date")?
            {
                return Err(err("The cycle changed elsewhere. Refresh and try again."));
            }
            if op == "delete_cycle" {
                store.delete_cycle(cycle.id).map_err(err)?;
                return Ok("{}".into());
            }
            serde_json::to_string(
                &store
                    .update_cycle(openboard_core::Cycle {
                        name: text(&args, "name")?.into(),
                        start_date: text(&args, "start_date")?.into(),
                        end_date: text(&args, "end_date")?.into(),
                        ..cycle
                    })
                    .map_err(err)?,
            )
        }
        "set_task_cycle" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|task| task.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("This task no longer exists."))?;
            let expected = match args.get("expected") {
                Some(Value::Null) => None,
                Some(Value::String(id)) => Some(id.as_str()),
                _ => return Err(err("missing expected cycle")),
            };
            if task.cycle_id.as_deref() != expected {
                return Err(err(
                    "The task's cycle changed elsewhere. Refresh and try again.",
                ));
            }
            let cycle_id = text(&args, "cycle_id")?;
            serde_json::to_string(
                &store
                    .update_task(openboard_core::TaskItem {
                        cycle_id: if cycle_id.is_empty() {
                            None
                        } else {
                            Some(cycle_id.into())
                        },
                        ..task
                    })
                    .map_err(err)?,
            )
        }
        "task_history" => {
            serde_json::to_string(&store.task_history(text(&args, "id")?.into()).map_err(err)?)
        }
        // `change` is `t<seq>` from a history entry; the restore is a new edit.
        "restore_change" => {
            // `seen` (highest entry number the History view showed) refuses a restore from a stale view.
            match args.get("seen").and_then(Value::as_i64) {
                Some(seen) => store.restore_change_checked(text(&args, "change")?.into(), seen),
                None => store.restore_change(text(&args, "change")?.into()),
            }
            .map_err(err)?;
            Ok("null".to_string())
        }
        "outside_links" => serde_json::to_string(
            &store.outside_links(Some(text(&args, "id")?.into()), None).map_err(err)?,
        ),
        "agent_update_task" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|task| task.id == text(&args, "task_uuid").unwrap_or_default())
                .ok_or_else(|| err("This task no longer exists."))?;
            let current = serde_json::to_value(task).map_err(err)?;
            let expected = args
                .get("expected")
                .ok_or_else(|| err("missing expected task"))?;
            let changes = args
                .get("changes")
                .and_then(Value::as_object)
                .ok_or_else(|| err("missing changes"))?;
            for field in changes.keys().filter(|field| field.as_str() != "id") {
                let stored = match field.as_str() {
                    "status" => "lane_id",
                    "type" => "kind",
                    "due" => "due_date",
                    "labels" => "label_ids",
                    "module" => "module_id",
                    "title" | "notes" | "priority" => field.as_str(),
                    _ => return Err(err("unsupported task field")),
                };
                if current.get(stored) != expected.get(stored) {
                    return Err(err(
                        "This task changed elsewhere while you were editing. Cancel and reopen it to review the new values.",
                    ));
                }
            }
            serde_json::to_string(
                &openboard_core::agent::call(
                    &store,
                    "update_task",
                    &Value::Object(changes.clone()),
                )
                .map_err(err)?,
            )
        }
        // `expected` is the target lane's order; a drop from another lane does not contain the task yet.
        "move_task_edge" | "move_task_to" => {
            let project_id = text(&args, "project_id")?;
            let lane_id = text(&args, "lane_id")?;
            let task_id = text(&args, "id")?;
            let tasks = store.tasks(project_id.into()).map_err(err)?;
            let expected: Vec<String> = serde_json::from_value(
                args.get("expected")
                    .cloned()
                    .ok_or_else(|| err("missing task order"))?,
            )
            .map_err(err)?;
            let actual: Vec<&str> = tasks
                .iter()
                .filter(|task| task.lane_id == lane_id)
                .map(|task| task.id.as_str())
                .collect();
            if actual
                .iter()
                .copied()
                .ne(expected.iter().map(String::as_str))
                || (op == "move_task_edge" && !actual.contains(&task_id))
            {
                return Err(err("Task order changed elsewhere. Try again."));
            }
            let index = if op == "move_task_to" {
                args.get("index")
                    .and_then(Value::as_u64)
                    .and_then(|index| u32::try_from(index).ok())
                    .ok_or_else(|| err("invalid task position"))?
            } else {
                match text(&args, "edge")? {
                    "top" => 0,
                    "bottom" => u32::MAX,
                    _ => return Err(err("invalid task position")),
                }
            };
            // Dropping a card into another swimlane row also changes its module, priority or label (one transaction).
            let swimlane = match args.get("swimlane").filter(|value| !value.is_null()) {
                None => None,
                Some(change) => {
                    let id = |key: &str| change.get(key).and_then(Value::as_str).filter(|text| !text.is_empty()).map(str::to_string);
                    Some(match change.get("kind").and_then(Value::as_str) {
                        Some("module") => openboard_core::SwimlaneMove::Module { module_id: id("to") },
                        Some("priority") => openboard_core::SwimlaneMove::Priority {
                            priority: serde_json::from_value(json!(id("to").ok_or_else(|| err("A priority is required."))?)).map_err(err)?,
                        },
                        Some("label") => openboard_core::SwimlaneMove::Label { from_label_id: id("from"), to_label_id: id("to") },
                        _ => return Err(err("Unknown swimlane kind.")),
                    })
                }
            };
            serde_json::to_string(
                &store
                    .move_task_to_swimlane(task_id.into(), lane_id.into(), index, swimlane)
                    .map_err(err)?,
            )
        }
        "search" => serde_json::to_string(
            &store
                .search(text(&args, "query")?.into(), 100)
                .map_err(err)?,
        ),
        "archived_tasks" => serde_json::to_string(
            &store
                .archived_tasks(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "archive_task" => {
            serde_json::to_string(&store.archive_task(text(&args, "id")?.into()).map_err(err)?)
        }
        "restore_task" => {
            serde_json::to_string(&store.restore_task(text(&args, "id")?.into()).map_err(err)?)
        }
        // The agent's create_task validates every field and creates the task in one step.
        "create_task_with" => serde_json::to_string(
            &openboard_core::agent::call(&store, "create_task", &args).map_err(err)?,
        ),
        "blocked_counts" => serde_json::to_string(
            &store
                .blocked_counts(text(&args, "project_id")?.into())
                .map_err(err)?,
        ),
        "mark_done" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|task| task.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("This task no longer exists."))?;
            if task.lane_id != text(&args, "expected_lane")? {
                return Err(err("The task moved elsewhere. Try again."));
            }
            serde_json::to_string(
                &store
                    .set_task_status(task.id, openboard_core::TaskStatus::Done)
                    .map_err(err)?,
            )
        }
        "release_task" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|task| task.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("This task no longer exists."))?;
            if !task.agent_session.holds() || claim_tag(&task) != text(&args, "expected")? {
                return Err(err("The hold changed elsewhere. Check who has it now and try again."));
            }
            // With neither agent nor claim the core releases any hold; a claim from older data has no key.
            let claim = Some(task.agent_claim).filter(|key| !key.is_empty());
            serde_json::to_string(
                &store
                    .release_task(task.id, Some(task.agent), claim)
                    .map_err(err)?,
            )
        }
        "delete_task" => {
            store.delete_task(text(&args, "id")?.into()).map_err(err)?;
            Ok("{}".into())
        }
        "links" => serde_json::to_string(&store.links(text(&args, "id")?.into()).map_err(err)?),
        "link_task" | "unlink_task" => {
            serde_json::to_string(&openboard_core::agent::call(&store, op, &args).map_err(err)?)
        }
        "create_lane" => {
            let status = serde_json::from_value(
                args.get("status")
                    .cloned()
                    .ok_or_else(|| err("missing status"))?,
            )
            .map_err(err)?;
            serde_json::to_string(
                &store
                    .create_lane(
                        text(&args, "project_id")?.into(),
                        text(&args, "name")?.into(),
                        status,
                    )
                    .map_err(err)?,
            )
        }
        "create_label" => serde_json::to_string(
            &store
                .create_label(
                    text(&args, "project_id")?.into(),
                    text(&args, "name")?.into(),
                    text(&args, "color")?.into(),
                )
                .map_err(err)?,
        ),
        "create_module" => serde_json::to_string(
            &store
                .create_module(
                    text(&args, "project_id")?.into(),
                    text(&args, "name")?.into(),
                    text(&args, "description")?.into(),
                )
                .map_err(err)?,
        ),
        "set_lane_status" => {
            let lane = store
                .lanes(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|lane| lane.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Lane no longer exists."))?;
            let expected = serde_json::from_value(
                args.get("expected")
                    .cloned()
                    .ok_or_else(|| err("missing expected status"))?,
            )
            .map_err(err)?;
            if lane.status != expected {
                return Err(err("The lane changed elsewhere. Refresh and try again."));
            }
            let status = serde_json::from_value(
                args.get("status")
                    .cloned()
                    .ok_or_else(|| err("missing status"))?,
            )
            .map_err(err)?;
            serde_json::to_string(&store.set_lane_status(lane.id, status).map_err(err)?)
        }
        "move_lane" => {
            let lanes = store
                .lanes(text(&args, "project_id")?.into())
                .map_err(err)?;
            let expected: Vec<String> = serde_json::from_value(
                args.get("expected")
                    .cloned()
                    .ok_or_else(|| err("missing lane order"))?,
            )
            .map_err(err)?;
            if lanes.iter().map(|lane| &lane.id).ne(expected.iter()) {
                return Err(err("Lane order changed elsewhere. Try again."));
            }
            let id = text(&args, "id")?;
            if !lanes.iter().any(|lane| lane.id == id) {
                return Err(err("Lane no longer exists."));
            }
            let index = args
                .get("index")
                .and_then(Value::as_u64)
                .and_then(|index| u32::try_from(index).ok())
                .ok_or_else(|| err("invalid lane position"))?;
            serde_json::to_string(&store.move_lane(id.into(), index).map_err(err)?)
        }
        "set_label_color" => {
            let label = store
                .labels(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|label| label.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Label no longer exists."))?;
            if label.color != text(&args, "expected")? {
                return Err(err("The label changed elsewhere. Refresh and try again."));
            }
            let color = text(&args, "color")?;
            if !["gray", "pink", "indigo", "blue", "green", "orange", "red"].contains(&color) {
                return Err(err("Unknown label color."));
            }
            serde_json::to_string(
                &store
                    .update_label(openboard_core::TaskLabel {
                        color: color.into(),
                        ..label
                    })
                    .map_err(err)?,
            )
        }
        "set_module_archived" => {
            let module = store
                .modules(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|module| module.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Module no longer exists."))?;
            let archived = args
                .get("archived")
                .and_then(Value::as_bool)
                .ok_or_else(|| err("missing archived state"))?;
            if module.archived == archived {
                return Err(err("The module changed elsewhere. Refresh and try again."));
            }
            serde_json::to_string(&store.set_module_archived(module.id, archived).map_err(err)?)
        }
        "set_module_description" => {
            let module = store
                .modules(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|module| module.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Module no longer exists."))?;
            if module.description != text(&args, "expected")? {
                return Err(err("The module changed elsewhere. Refresh and try again."));
            }
            serde_json::to_string(
                &store
                    .update_module(openboard_core::Module {
                        description: text(&args, "description")?.into(),
                        ..module
                    })
                    .map_err(err)?,
            )
        }
        "rename_lane" | "delete_lane" => {
            let lane = store
                .lanes(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|lane| lane.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Lane no longer exists."))?;
            if lane.name != text(&args, "expected_name")? {
                return Err(err("The lane changed elsewhere. Refresh and try again."));
            }
            if op == "rename_lane" {
                serde_json::to_string(
                    &store
                        .rename_lane(lane.id, text(&args, "name")?.into())
                        .map_err(err)?,
                )
            } else {
                store
                    .delete_lane(lane.id, text(&args, "move_to")?.into())
                    .map_err(err)?;
                return Ok("{}".into());
            }
        }
        "rename_label" | "delete_label" => {
            let label = store
                .labels(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|label| label.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Label no longer exists."))?;
            if label.name != text(&args, "expected_name")? {
                return Err(err("The label changed elsewhere. Refresh and try again."));
            }
            if op == "rename_label" {
                serde_json::to_string(
                    &store
                        .update_label(openboard_core::TaskLabel {
                            name: text(&args, "name")?.into(),
                            ..label
                        })
                        .map_err(err)?,
                )
            } else {
                store.delete_label(label.id).map_err(err)?;
                return Ok("{}".into());
            }
        }
        "rename_module" | "delete_module" => {
            let module = store
                .modules(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|module| module.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("Module no longer exists."))?;
            if module.name != text(&args, "expected_name")? {
                return Err(err("The module changed elsewhere. Refresh and try again."));
            }
            if op == "rename_module" {
                serde_json::to_string(
                    &store
                        .update_module(openboard_core::Module {
                            name: text(&args, "name")?.into(),
                            ..module
                        })
                        .map_err(err)?,
                )
            } else {
                store.delete_module(module.id).map_err(err)?;
                return Ok("{}".into());
            }
        }
        "create_task" => {
            let lanes = store
                .lanes(text(&args, "project_id")?.into())
                .map_err(err)?;
            let lane = lanes.first().ok_or_else(|| err("project has no lane"))?;
            serde_json::to_string(
                &store
                    .create_task(
                        lane.id.clone(),
                        text(&args, "title")?.into(),
                        args.get("top").and_then(Value::as_bool).unwrap_or(false),
                    )
                    .map_err(err)?,
            )
        }
        "update_task_title" => {
            let task = store
                .tasks(text(&args, "project_id")?.into())
                .map_err(err)?
                .into_iter()
                .find(|t| t.id == text(&args, "id").unwrap_or_default())
                .ok_or_else(|| err("no such task"))?;
            let title = text(&args, "title")?.into();
            serde_json::to_string(
                &store
                    .update_task(openboard_core::TaskItem { title, ..task })
                    .map_err(err)?,
            )
        }
        "sync_identity" => {
            let id = match store.sync_device().map_err(err)? {
                Some(id) => id,
                None => {
                    let id = uuid::Uuid::new_v4().to_string();
                    store.sync_enable(id.clone()).map_err(err)?;
                    id
                }
            };
            serde_json::to_string(&id)
        }
        "sync_begin" => {
            let session = openboard_sync::http::ClientSync::new(
                &store,
                text(&args, "server")?,
                text(&args, "token")?,
            )
            .map_err(err)?;
            SYNC.with(|s| *s.borrow_mut() = Some(session));
            return Ok("{}".into());
        }
        "sync_request" => {
            let request = SYNC.with(|s| {
                s.borrow_mut()
                    .as_mut()
                    .ok_or_else(|| err("sync_begin first"))?
                    .next_request(&store)
                    .map_err(err)
            })?;
            serde_json::to_string(&request)
        }
        "sync_accept" => {
            let response = serde_json::from_value(args).map_err(err)?;
            let done = SYNC.with(|s| {
                s.borrow_mut()
                    .as_mut()
                    .ok_or_else(|| err("sync_begin first"))?
                    .accept(&store, response)
                    .map_err(err)
            })?;
            serde_json::to_string(&done)
        }
        "sync_pending" => serde_json::to_string(
            &openboard_sync::http::pending(&store, text(&args, "server")?).map_err(err)?,
        ),
        "sync_end" => {
            SYNC.with(|s| *s.borrow_mut() = None);
            return Ok("{}".into());
        }
        "export_json" => return store.export_json().map_err(err),
        "export_project_json" => {
            return store
                .export_project_json(text(&args, "project_id")?.into())
                .map_err(err);
        }
        // shortcut: Merge only, Replace would sync a wipe to every device; add it only behind a strong confirm
        "import_json" => serde_json::to_string(
            &store
                .import_json(
                    text(&args, "json")?.into(),
                    openboard_core::ImportMode::Merge,
                )
                .map_err(err)?,
        ),
        _ => return Err(err(json!({ "unknown_op": op }))),
    };
    out.map_err(err)
}
