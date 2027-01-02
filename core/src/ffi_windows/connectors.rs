//! Connectors for the Windows app: a thin C ABI over upstream's `ConnectorHub` (connector/app.rs).
//!
//! Nothing here changes an upstream file. The hub's records have no serde derives, so each is written out by
//! hand below with an exhaustive pattern (no `..`): a field upstream adds fails to compile here instead of being
//! silently dropped, and the JSON keeps upstream's field names.

use std::collections::HashMap;
use std::os::raw::c_char;
use std::panic::AssertUnwindSafe;
use std::sync::{Arc, Mutex, OnceLock};

use serde_json::{Value, json};

use super::{catch_store, finish_result, json_string, open_store, string_from_raw};
use crate::connector::app::*;
use crate::error::CoreError;

/// One hub per store file for the life of the process: it owns the scheduler and the live run status.
pub(crate) fn hub_for(path: &str) -> Result<Arc<ConnectorHub>, CoreError> {
    static HUBS: OnceLock<Mutex<HashMap<String, Arc<ConnectorHub>>>> = OnceLock::new();
    let mut hubs = HUBS.get_or_init(Default::default).lock().unwrap_or_else(|poisoned| poisoned.into_inner());
    if let Some(hub) = hubs.get(path) {
        return Ok(Arc::clone(hub));
    }
    let hub = ConnectorHub::new(open_store(path)?, path.to_string());
    hubs.insert(path.to_string(), Arc::clone(&hub));
    Ok(hub)
}

fn many<T>(items: &[T], one: impl Fn(&T) -> Value) -> Vec<Value> {
    items.iter().map(one).collect()
}

fn field(f: &ConnectorField) -> Value {
    let ConnectorField {
        key,
        label,
        kind,
        help,
        link,
        placeholder,
        default_json,
        required,
        pattern,
        min,
        max,
        options,
        options_from,
    } = f;
    json!({ "key": key, "label": label, "kind": kind, "help": help, "link": link, "placeholder": placeholder,
        "default_json": default_json, "required": required, "pattern": pattern, "min": min, "max": max,
        "options": options, "options_from": options_from })
}

fn value(v: &ConnectorValue) -> Value {
    let ConnectorValue { key, value_json, secret_saved } = v;
    json!({ "key": key, "value_json": value_json, "secret_saved": secret_saved })
}

fn permission(p: &ConnectorPermission) -> Value {
    let ConnectorPermission { name, means, is_new } = p;
    json!({ "name": name, "means": means, "is_new": is_new })
}

fn run(r: &ConnectorRun) -> Value {
    let ConnectorRun { call, started_at, ended_at, exit_code, status, error, setting } = r;
    json!({ "call": call, "started_at": started_at, "ended_at": ended_at, "exit_code": exit_code,
        "status": status, "error": error, "setting": setting })
}

fn question(q: &ConnectorQuestion) -> Value {
    let ConnectorQuestion { title, message, choices } = q;
    let choices = many(choices, |c| {
        let ConnectorChoice { action, label, destructive } = c;
        json!({ "action": action, "label": label, "destructive": destructive })
    });
    json!({ "title": title, "message": message, "choices": choices })
}

pub(crate) fn info(i: &ConnectorInfo) -> Value {
    let ConnectorInfo {
        id,
        name,
        version,
        author,
        homepage,
        mode,
        every,
        fastest,
        fastest_seconds,
        next_run,
        enabled,
        permissions,
        check,
        on_remove,
        settings,
        project_settings,
        values,
        actions,
        missing,
        projects,
        last_run,
        running,
        live_status,
        progress,
        attention,
        question: pending,
        folder,
    } = i;
    let actions = many(actions, |a| {
        let ConnectorActionInfo { id, label, input } = a;
        json!({ "id": id, "label": label, "input": input })
    });
    json!({ "id": id, "name": name, "version": version, "author": author, "homepage": homepage, "mode": mode,
        "every": every, "fastest": fastest, "fastest_seconds": fastest_seconds, "next_run": next_run,
        "enabled": enabled, "permissions": many(permissions, permission), "check": check, "on_remove": on_remove,
        "settings": many(settings, field), "project_settings": many(project_settings, field),
        "values": many(values, value), "actions": actions, "missing": missing, "projects": projects,
        "last_run": last_run.as_ref().map(run), "running": running, "live_status": live_status,
        "progress": progress, "attention": attention, "question": pending.as_ref().map(question),
        "folder": folder })
}

fn list_json(hub: &ConnectorHub) -> Result<String, CoreError> {
    json_string(&many(&hub.list()?, info))
}

/// Every installed connector as a JSON array of `ConnectorInfo`.
///
/// # Safety
/// `path` must be a valid UTF-8 null-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connectors_json(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path) = string_from_raw(path) else { return super::pass_string(r#"{"error":"invalid path"}"#) };
        finish_result(hub_for(&path).and_then(|hub| list_json(&hub)))
    }))
}

/// One connector as `ConnectorInfo`.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_json(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe { with_hub(path, id, |hub, id| json_string(&info(&hub.get(id)?))) }))
}

/// Asks the scheduler to run the connector now. `{"ok":true}` or `{"error":...}`.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_run_now(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, id, |hub, id| hub.run_now(id).map(|()| r#"{"ok":true}"#.to_string()))
    }))
}

/// Turns a connector on or off; for one project when `project_id` is not empty. `{"ok":true}` or `{"error":...}`.
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_set_enabled(
    path: *const c_char,
    id: *const c_char,
    enabled: bool,
    project_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(project) = string_from_raw(project_id) else {
            return super::pass_string(r#"{"error":"invalid argument"}"#);
        };
        with_hub(path, id, |hub, id| {
            hub.set_enabled(id, enabled, Some(project).filter(|project| !project.is_empty()))?;
            Ok(r#"{"ok":true}"#.to_string())
        })
    }))
}

/// A pace or cron line of the person's own; empty goes back to the connector's own. Refusals come back as `error`.
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_set_every(
    path: *const c_char,
    id: *const c_char,
    every: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(every) = string_from_raw(every) else { return super::pass_string(r#"{"error":"invalid argument"}"#) };
        with_hub(path, id, |hub, id| {
            hub.set_every(id, Some(every).filter(|every| !every.is_empty()))?;
            Ok(r#"{"ok":true}"#.to_string())
        })
    }))
}

/// Stops the connector's current run.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_stop_run(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, id, |hub, id| {
            hub.stop_run(id);
            Ok(r#"{"ok":true}"#.to_string())
        })
    }))
}

/// The tail of the connector's log as `{"log":"..."}`.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_log(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, id, |hub, id| Ok(json!({ "log": hub.log(id)? }).to_string()))
    }))
}

/// What adding the connector in `folder` would do: who made it and what it asks for. Nothing is changed.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_inspect_json(path: *const c_char, folder: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, folder, |hub, folder| json_string(&proposal(&hub.inspect(folder)?)))
    }))
}

/// Adds (or updates) the connector in `folder`; returns it as `ConnectorInfo`.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_add(path: *const c_char, folder: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, folder, |hub, folder| json_string(&info(&hub.add(folder)?)))
    }))
}

/// Removes the connector. `{"untidy":"..."}`: empty, or why it could not tidy up outside OpenBoard (it is removed anyway).
/// Can take up to 30 seconds.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_remove(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, id, |hub, id| Ok(json!({ "untidy": hub.remove(id)? }).to_string()))
    }))
}

/// Back to just added: settings, secrets and what it keeps are deleted and it is off. Answers as `remove`.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_reset(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        with_hub(path, id, |hub, id| Ok(json!({ "untidy": hub.reset(id)? }).to_string()))
    }))
}

/// Saves one setting. `value_json` empty clears it; `project_id` empty is the connector's own setting. A refusal comes
/// back as `error`.
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_set_value(
    path: *const c_char,
    id: *const c_char,
    key: *const c_char,
    value_json: *const c_char,
    project_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let (Ok(key), Ok(value), Ok(project)) =
            (string_from_raw(key), string_from_raw(value_json), string_from_raw(project_id))
        else {
            return super::pass_string(r#"{"error":"invalid argument"}"#);
        };
        with_hub(path, id, |hub, id| {
            hub.set_value(id, key, Some(value).filter(|v| !v.is_empty()), Some(project).filter(|p| !p.is_empty()))?;
            Ok(r#"{"ok":true}"#.to_string())
        })
    }))
}

/// Validate: asks the program to check its settings. `{"ok","message","setting"}`. Up to a minute.
///
/// # Safety
/// Both pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_check(path: *const c_char, id: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe { with_hub(path, id, |hub, id| answer(&hub.check(id)?)) }))
}

/// The choices of an `options_from` menu: `[{"value","label"}]`. Runs the program, up to a minute.
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_options_json(
    path: *const c_char,
    id: *const c_char,
    name: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(name) = string_from_raw(name) else { return super::pass_string(r#"{"error":"invalid argument"}"#) };
        with_hub(path, id, |hub, id| {
            let options: Vec<Value> =
                hub.options(id, name)?.iter().map(|o| json!({ "value": o.value, "label": o.label })).collect();
            json_string(&options)
        })
    }))
}

/// One of the connector's actions, with a chosen file or folder in `input` (empty for none). `{"ok","message","setting"}`.
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_run_action(
    path: *const c_char,
    id: *const c_char,
    action: *const c_char,
    input: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let (Ok(action), Ok(input)) = (string_from_raw(action), string_from_raw(input)) else {
            return super::pass_string(r#"{"error":"invalid argument"}"#);
        };
        with_hub(path, id, |hub, id| answer(&hub.run_action(id, action, Some(input).filter(|i| !i.is_empty()))?))
    }))
}

fn answer(a: &ConnectorAnswer) -> Result<String, CoreError> {
    let ConnectorAnswer { ok, message, setting } = a;
    json_string(&json!({ "ok": ok, "message": message, "setting": setting }))
}

fn proposal(p: &ConnectorProposal) -> Value {
    let ConnectorProposal { id, name, version, author, homepage, installed_version, permissions } = p;
    json!({ "id": id, "name": name, "version": version, "author": author, "homepage": homepage,
        "installed_version": installed_version, "permissions": many(permissions, permission) })
}

/// What the connector holds for one project: `{"enabled":bool,"values":[ConnectorValue]}` (its project settings).
///
/// # Safety
/// All pointers must be valid UTF-8 null-terminated strings.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connector_project_json(
    path: *const c_char,
    id: *const c_char,
    project_id: *const c_char,
) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(project) = string_from_raw(project_id) else {
            return super::pass_string(r#"{"error":"invalid argument"}"#);
        };
        with_hub(path, id, |hub, id| {
            let ConnectorProjectInfo { enabled, values } = hub.project(id, project)?;
            json_string(&json!({ "enabled": enabled, "values": many(&values, value) }))
        })
    }))
}

/// Starts running connectors by their mode. `{"running_here":false}` when another process runs them.
///
/// # Safety
/// `path` must be a valid UTF-8 null-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connectors_start(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path) = string_from_raw(path) else { return super::pass_string(r#"{"error":"invalid path"}"#) };
        finish_result(hub_for(&path).map(|hub| json!({ "running_here": hub.start() }).to_string()))
    }))
}

/// Stops every run and the scheduler; call when the app quits.
///
/// # Safety
/// `path` must be a valid UTF-8 null-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connectors_stop(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path) = string_from_raw(path) else { return super::pass_string(r#"{"error":"invalid path"}"#) };
        finish_result(hub_for(&path).map(|hub| {
            hub.stop();
            r#"{"ok":true}"#.to_string()
        }))
    }))
}

/// A counter that rises whenever a connector's state changes: poll it, reload the list when it moves.
///
/// # Safety
/// `path` must be a valid UTF-8 null-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_connectors_generation(path: *const c_char) -> *mut c_char {
    catch_store(AssertUnwindSafe(|| unsafe {
        let Ok(path) = string_from_raw(path) else { return super::pass_string(r#"{"error":"invalid path"}"#) };
        finish_result(hub_for(&path).map(|hub| json!({ "generation": hub.generation() }).to_string()))
    }))
}

unsafe fn with_hub(
    path: *const c_char,
    id: *const c_char,
    run: impl FnOnce(&ConnectorHub, String) -> Result<String, CoreError>,
) -> *mut c_char {
    let Ok(path) = (unsafe { string_from_raw(path) }) else { return super::pass_string(r#"{"error":"invalid path"}"#) };
    let Ok(id) = (unsafe { string_from_raw(id) }) else { return super::pass_string(r#"{"error":"invalid argument"}"#) };
    finish_result(hub_for(&path).and_then(|hub| run(&hub, id)))
}

#[cfg(test)]
mod tests {
    use std::ffi::{CStr, CString};

    use super::*;

    fn call(raw: *mut c_char) -> Value {
        let text = unsafe { CStr::from_ptr(raw) }.to_str().unwrap().to_owned();
        unsafe { super::super::openboard_string_free(raw) };
        serde_json::from_str(&text).unwrap_or_else(|error| panic!("{error}: {text}"))
    }

    #[cfg(windows)]
    #[test]
    fn the_hub_is_reachable_through_the_c_abi() {
        let dir = std::env::temp_dir().join(format!("openboard-ffi-conn-{}", crate::db::new_id()));
        let source = dir.join("src");
        std::fs::create_dir_all(&source).unwrap();
        let manifest = json!({ "id": "echo", "name": "Echo", "version": "1.0.0", "run": { "windows": "run.cmd" },
            "mode": "manual", "permissions": ["read"], "contract": 1,
            "settings": [{ "key": "token", "label": "Token", "type": "secret" }] });
        std::fs::write(source.join("connector.json"), manifest.to_string()).unwrap();
        std::fs::write(source.join("run.cmd"), "@echo off\r\necho {\"status\": \"Ran\"}\r\n").unwrap();
        let store = dir.join("OpenBoard.sqlite");
        let store = store.to_str().unwrap();
        let path = CString::new(store).unwrap();
        let echo = CString::new("echo").unwrap();

        assert_eq!(call(unsafe { openboard_connectors_json(path.as_ptr()) }), json!([]));
        hub_for(store).unwrap().add(source.to_str().unwrap().to_string()).unwrap();
        let listed = call(unsafe { openboard_connectors_json(path.as_ptr()) });
        assert_eq!(
            (listed[0]["id"].as_str(), listed[0]["settings"][0]["kind"].as_str()),
            (Some("echo"), Some("secret"))
        );
        assert_eq!(listed[0]["values"][0]["secret_saved"], json!(false));
        assert!(call(unsafe { openboard_connector_run_now(path.as_ptr(), echo.as_ptr()) })["error"].is_string());

        assert_eq!(call(unsafe { openboard_connectors_start(path.as_ptr()) })["running_here"], json!(true));
        assert_eq!(call(unsafe { openboard_connector_run_now(path.as_ptr(), echo.as_ptr()) })["ok"], json!(true));
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(15);
        loop {
            let got = call(unsafe { openboard_connector_json(path.as_ptr(), echo.as_ptr()) });
            if got["last_run"]["status"] == json!("Ran") {
                break;
            }
            assert!(std::time::Instant::now() < deadline, "the run never ended: {got}");
            std::thread::sleep(std::time::Duration::from_millis(50));
        }
        assert!(call(unsafe { openboard_connectors_generation(path.as_ptr()) })["generation"].as_u64().unwrap() > 0);
        let empty = CString::new("").unwrap();
        let every = CString::new("5m").unwrap();
        assert!(
            call(unsafe { openboard_connector_set_every(path.as_ptr(), echo.as_ptr(), every.as_ptr()) })["error"]
                .is_string(),
            "a manual connector has no pace"
        );
        assert_eq!(
            call(unsafe { openboard_connector_set_enabled(path.as_ptr(), echo.as_ptr(), true, empty.as_ptr()) })["ok"],
            json!(true)
        );
        assert_eq!(call(unsafe { openboard_connector_json(path.as_ptr(), echo.as_ptr()) })["enabled"], json!(true));
        assert!(
            call(unsafe { openboard_connector_log(path.as_ptr(), echo.as_ptr()) })["log"]
                .as_str()
                .unwrap()
                .contains("--- exit 0 ---")
        );
        assert_eq!(call(unsafe { openboard_connector_stop_run(path.as_ptr(), echo.as_ptr()) })["ok"], json!(true));

        let proposed = call(unsafe {
            openboard_connector_inspect_json(path.as_ptr(), CString::new(source.to_str().unwrap()).unwrap().as_ptr())
        });
        assert_eq!((proposed["id"].as_str(), proposed["installed_version"].as_str()), (Some("echo"), Some("1.0.0")));
        let token = CString::new("token").unwrap();
        let secret = CString::new("\"s3cret\"").unwrap();
        assert_eq!(
            call(unsafe {
                openboard_connector_set_value(
                    path.as_ptr(),
                    echo.as_ptr(),
                    token.as_ptr(),
                    secret.as_ptr(),
                    empty.as_ptr(),
                )
            })["ok"],
            json!(true)
        );
        let saved = call(unsafe { openboard_connector_json(path.as_ptr(), echo.as_ptr()) });
        assert_eq!(
            saved["values"][0],
            json!({ "key": "token", "value_json": null, "secret_saved": true }),
            "a secret is never sent back"
        );
        let none = call(unsafe {
            openboard_connector_project_json(
                path.as_ptr(),
                echo.as_ptr(),
                CString::new("no-such-project").unwrap().as_ptr(),
            )
        });
        assert!(
            none["error"].is_string() || none["enabled"] == json!(false),
            "an unknown project is refused or off: {none}"
        );
        assert_eq!(call(unsafe { openboard_connector_reset(path.as_ptr(), echo.as_ptr()) })["untidy"], json!(""));
        assert_eq!(
            call(unsafe { openboard_connector_json(path.as_ptr(), echo.as_ptr()) })["values"][0]["secret_saved"],
            json!(false)
        );
        assert_eq!(call(unsafe { openboard_connector_remove(path.as_ptr(), echo.as_ptr()) })["untidy"], json!(""));
        assert_eq!(call(unsafe { openboard_connectors_json(path.as_ptr()) }), json!([]));
        call(unsafe { openboard_connectors_stop(path.as_ptr()) });
        let missing = CString::new("nope").unwrap();
        assert!(call(unsafe { openboard_connector_json(path.as_ptr(), missing.as_ptr()) })["error"].is_string());
        let _ = std::fs::remove_dir_all(dir);
    }

    #[cfg(windows)]
    #[test]
    fn stopping_a_run_ends_what_its_script_started() {
        let dir = std::env::temp_dir().join(format!("openboard-ffi-stop-{}", crate::db::new_id()));
        let source = dir.join("src");
        std::fs::create_dir_all(&source).unwrap();
        let manifest = json!({ "id": "slow", "name": "Slow", "version": "1.0.0", "run": { "windows": "run.cmd" },
            "mode": "manual", "permissions": ["read"], "contract": 1 });
        std::fs::write(source.join("connector.json"), manifest.to_string()).unwrap();
        // The script starts a child that writes late.txt after 3 s, then waits: stopping must end that child too.
        // `&&`: taskkill ends the child's ping first, and with `&` its cmd could still run the echo.
        let late = dir.join("late.txt");
        let script = format!(
            "@echo off\r\nstart \"\" /b cmd /c \"ping -n 4 127.0.0.1 >nul && echo late> \"{}\"\"\r\nping -n 30 127.0.0.1 >nul\r\n",
            late.display()
        );
        std::fs::write(source.join("run.cmd"), script).unwrap();
        let store = dir.join("OpenBoard.sqlite");
        let store = store.to_str().unwrap();
        let path = CString::new(store).unwrap();
        let slow = CString::new("slow").unwrap();
        hub_for(store).unwrap().add(source.to_str().unwrap().to_string()).unwrap();
        call(unsafe { openboard_connectors_start(path.as_ptr()) });
        assert_eq!(call(unsafe { openboard_connector_run_now(path.as_ptr(), slow.as_ptr()) })["ok"], json!(true));
        std::thread::sleep(std::time::Duration::from_millis(1000));
        call(unsafe { openboard_connector_stop_run(path.as_ptr(), slow.as_ptr()) });
        std::thread::sleep(std::time::Duration::from_secs(6));
        let started = late.exists();
        call(unsafe { openboard_connectors_stop(path.as_ptr()) });
        let _ = std::fs::remove_dir_all(dir);
        assert!(!started, "what the script started kept running after the stop");
    }
}
