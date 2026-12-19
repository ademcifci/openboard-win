//! C ABI for the Windows app: one running sync service per store, JSON in and out like the rest of `openboard_core`.
//! Compiled with `sync-net`. The symbols reach the DLL only because the top crate references this crate.

use std::collections::HashMap;
use std::os::raw::c_char;
use std::panic::AssertUnwindSafe;
use std::sync::{Arc, Mutex, OnceLock};

use openboard_core::plugin_api::{catch_store, json_string, with_store, with_store2};
use openboard_core::{CoreError, ProjectStore};
use crate::{StoreAccess as _, SyncStore as _};
use crate::net::{self, KEY_SERVICE, SyncService};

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
        return Err(crate::invalid("Sync is off for this store."));
    }
    let started = Arc::new(SyncService::start_as(service, store.path(), &net::stored_name(store))?);
    map.insert(key(store), started.clone());
    Ok(started)
}

pub(crate) fn status(store: &ProjectStore) -> Result<String, CoreError> {
    let running = services().get(&key(store)).cloned();
    net::status_json(store, running.as_deref())
}

pub(crate) fn enable(service: &str, store: &ProjectStore, name: &str) -> Result<String, CoreError> {
    net::enable_store(store, service, store.path(), Some(name).filter(|n| !n.trim().is_empty()))?;
    status(store)
}

pub(crate) fn start(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
    if net::is_enabled(store)? {
        running(service, store)?;
    }
    status(store)
}

/// Blocks up to about 2 s while the service shuts down; the lock is not held meanwhile. A pair or sync still in
/// progress on another thread ends with an error, and nothing it was doing is written afterwards.
pub(crate) fn stop(store: &ProjectStore) -> Result<String, CoreError> {
    let stopped = services().remove(&key(store));
    if let Some(service) = &stopped {
        service.close();
    }
    drop(stopped);
    status(store)
}

pub(crate) fn pair_code(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
    let code = running(service, store)?.pair_code();
    json_string(&serde_json::json!({ "code": code, "expires": net::code_expires(&code)? }))
}

pub(crate) fn pair(service: &str, store: &ProjectStore, code: &str) -> Result<String, CoreError> {
    json_string(&serde_json::json!({ "name": running(service, store)?.pair(code)? }))
}

pub(crate) fn unpair(service: &str, store: &ProjectStore, device: &str) -> Result<String, CoreError> {
    running(service, store)?.unpair(device)?;
    status(store)
}

pub(crate) fn now(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
    let report: Vec<_> = running(service, store)?
        .sync_now()
        .into_iter()
        .map(|(device, r)| serde_json::json!({ "device": device, "synced": r.is_ok(), "error": r.err().map(|e| e.to_string()) }))
        .collect();
    json_string(&report)
}

/// `{"relay": "https://..." or null, "local_only": bool}`; a running service restarts to use them.
pub(crate) fn settings(service: &str, store: &ProjectStore, json: &str) -> Result<String, CoreError> {
    #[derive(serde::Deserialize)]
    struct Settings {
        relay: Option<String>,
        #[serde(default)]
        local_only: bool,
    }
    let s: Settings = serde_json::from_str(json).map_err(|e| crate::invalid(format!("Bad settings: {e}")))?;
    net::set_settings(&store.connection(), s.relay.as_deref(), s.local_only)?;
    if services().contains_key(&key(store)) {
        stop(store)?;
        start(service, store)?;
    }
    status(store)
}

/// The other PCs keep their data; this store forgets its peers and its key.
pub(crate) fn disable(service: &str, store: &ProjectStore) -> Result<String, CoreError> {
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
    serde_json::from_str(json).map_err(|e| crate::invalid(format!("Bad server details: {e}")))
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
            json_string(&crate::client::claim(store, KEY_SERVICE, &s.url, &s.secret)?)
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
            crate::client::login(store, KEY_SERVICE, &s.url, &s.code)?;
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
    unsafe { call(path, |store| json_string(&crate::client::code(store, KEY_SERVICE)?)) }
}

/// `{"devices": [{device, name, last_seen}]}`.
///
/// # Safety
/// Pointers must be valid UTF-8.
#[cfg(feature = "sync-http-client")]
#[unsafe(no_mangle)]
pub unsafe extern "C" fn openboard_sync_server_devices(path: *const c_char) -> *mut c_char {
    unsafe { call(path, |store| json_string(&crate::client::devices(store, KEY_SERVICE)?)) }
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
            crate::client::remove(store, KEY_SERVICE, &device)?;
            json_string(&crate::client::devices(store, KEY_SERVICE)?)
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
    unsafe { call(path, |store| json_string(&crate::client::rotate(store, KEY_SERVICE)?)) }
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
            crate::client::forget(store, KEY_SERVICE)?;
            status(store)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::plugin_api;

    fn open_store(path: &str) -> Result<std::sync::Arc<ProjectStore>, CoreError> {
        crate::register();
        plugin_api::open_store(path)
    }

    #[cfg(feature = "sync-http-client")]
    #[test]
    fn server_calls_without_a_server_say_so_and_forget_is_harmless() {
        let store = open_store(":memory:").unwrap();
        assert!(crate::client::devices(&store, "OpenBoard sync (ffi unit test)").is_err());
        assert!(sign_in("{").is_err() && sign_in(r#"{"url": "https://x"}"#).is_ok());
        let status: serde_json::Value = serde_json::from_str(&status(&store).unwrap()).unwrap();
        assert!(status["server"].is_null());
    }

    // Its own service name: a real "OpenBoard sync" identity is never touched.
    const TEST_SERVICE: &str = "OpenBoard sync (ffi unit test)";

    #[test]
    fn the_service_map_starts_stops_and_disable_forgets_the_key() {
        let dir = std::env::temp_dir().join(format!("openboard-ffi-sync-{}", uuid::Uuid::new_v4()));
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
