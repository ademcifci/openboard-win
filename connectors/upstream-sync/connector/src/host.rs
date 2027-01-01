//! Run by upstream's connector host: `run`, `check`, `remove` and the `merge` and `not-now` actions, with
//! the settings as JSON on stdin.

use crate::changes::hex16;
use crate::io::{now_ms, random_hex, Server, Upstream};
use crate::state::{int, text, State, PROTOCOL};
use crate::sync::sync;
use serde_json::{json, Value};
use std::collections::BTreeSet;
use std::io::Read;
use std::path::PathBuf;

const DAY: i64 = 24 * 60 * 60 * 1000;
/// The server's sign-in lasts this long.
const SIGN_IN_DAYS: i64 = 90;
const EXPORT_VERSION: i64 = 17;

fn say(message: Value) {
    println!("{message}");
}

/// What this computer keeps for one board and one server, outside the connector's folder, which
/// removing or updating the connector replaces.
struct Home {
    folder: PathBuf,
    key: String,
}

impl Home {
    fn new(store: &str, url: &str) -> Result<Self, String> {
        let var = |name: &str| std::env::var_os(name).filter(|v| !v.is_empty()).map(PathBuf::from);
        let base = if let Some(folder) = var("OPENBOARD_SERVER_SYNC_HOME") {
            Some(folder)
        } else if cfg!(windows) {
            var("APPDATA")
        } else if cfg!(target_os = "macos") {
            var("HOME").map(|home| home.join("Library/Application Support"))
        } else {
            var("XDG_DATA_HOME").or_else(|| var("HOME").map(|home| home.join(".local/share")))
        };
        let folder = base.ok_or("There is no folder for this user's data.")?.join("openboard-server-sync");
        std::fs::create_dir_all(&folder).map_err(|e| format!("{}: {e}", folder.display()))?;
        Ok(Self { folder, key: hex16(&format!("{store}\n{url}")) })
    }

    fn path(&self, kind: &str) -> PathBuf {
        self.folder.join(format!("{}.{kind}", self.key))
    }

    fn read(&self, kind: &str) -> Option<String> {
        std::fs::read_to_string(self.path(kind)).ok().map(|x| x.trim().to_string())
    }

    fn write(&self, kind: &str, value: &str) -> Result<(), String> {
        let path = self.path(kind);
        let mut open = std::fs::OpenOptions::new();
        open.write(true).create(true).truncate(true);
        #[cfg(unix)]
        std::os::unix::fs::OpenOptionsExt::mode(&mut open, 0o600);
        open.open(&path)
            .and_then(|mut file| std::io::Write::write_all(&mut file, value.as_bytes()))
            .map_err(|e| format!("{}: {e}", path.display()))
    }

    /// The tests keep the token in a file, so they leave the real password store alone.
    fn in_file() -> bool {
        !cfg!(any(windows, target_os = "macos"))
            || (cfg!(feature = "test-hooks") && std::env::var_os("BRIDGE_TOKEN_FILE").is_some())
    }

    #[cfg(any(windows, target_os = "macos"))]
    fn entry(&self) -> Result<keyring::Entry, String> {
        keyring::Entry::new("openboard-server-sync", &self.key).map_err(|e| format!("Password store: {e}"))
    }

    fn token(&self) -> Result<Option<String>, String> {
        #[cfg(any(windows, target_os = "macos"))]
        if !Self::in_file() {
            return match self.entry()?.inner.get_secret() {
                Ok(bytes) => Ok(String::from_utf8(bytes).ok()),
                Err(keyring::Error::NoEntry) => Ok(None),
                Err(e) => Err(format!("Password store: {e}")),
            };
        }
        Ok(self.read("token"))
    }

    fn set_token(&self, token: &str) -> Result<(), String> {
        #[cfg(any(windows, target_os = "macos"))]
        if !Self::in_file() {
            return self.entry()?.inner.set_secret(token.as_bytes()).map_err(|e| format!("Password store: {e}"));
        }
        self.write("token", token)
    }

    fn forget_token(&self) {
        #[cfg(any(windows, target_os = "macos"))]
        if !Self::in_file() {
            if let Ok(entry) = self.entry() {
                let _ = entry.inner.delete_credential();
            }
            return;
        }
        let _ = std::fs::remove_file(self.path("token"));
    }
}

/// The name this computer signs in under, made once and kept: a sign-in replaces the one before it.
fn device(home: &Home) -> Result<String, String> {
    if let Some(device) = home.read("device") {
        return Ok(device);
    }
    let device = format!("upstream-{}", random_hex(8)?);
    home.write("device", &device)?;
    Ok(device)
}

struct Failure {
    message: String,
    /// The setting to fix, if one is at fault.
    setting: Option<&'static str>,
}

impl From<String> for Failure {
    fn from(message: String) -> Self {
        Self { message, setting: None }
    }
}

fn wants(setting: &'static str, message: &str) -> Failure {
    Failure { message: message.into(), setting: Some(setting) }
}

/// Whether `code` is one this computer has not sent: the setting keeps the last one entered.
fn unsent(home: &Home, code: &str) -> bool {
    let code = code.trim();
    !code.is_empty() && home.read("tried").is_none_or(|x| x.split(' ').next() != Some(&hex16(code)))
}

fn sign_in(server: &Server, home: &Home, code: &str) -> Result<(), Failure> {
    let code = code.trim();
    if code.len() != 6 || !code.bytes().all(|b| b.is_ascii_digit()) {
        return Err(wants("code", "Enter the six digits your authenticator app shows, then Validate."));
    }
    // Five wrong codes lock the server's sign-in, so the same one is never sent twice.
    let tried = format!("{} {}", hex16(code), now_ms() / DAY);
    if home.read("tried").as_deref() == Some(&tried) {
        return Err(wants("code", "That code was used already. Enter the one showing now."));
    }
    let name = std::env::var("COMPUTERNAME").or_else(|_| std::env::var("HOSTNAME"));
    let name = format!("{} (upstream)", name.unwrap_or_else(|_| "Computer".into()));
    let body = json!({ "code": code, "name": name, "device": device(home)?, "kind": "upstream-bridge" });
    let (status, reply) = server.request("POST", "/v1/login", Some(&body), "")?;
    home.write("tried", &tried)?;
    if status != 200 {
        let message = text(&reply["error"]["message"]);
        return Err(wants("code", if message.is_empty() { "The server refused the sign-in." } else { message }));
    }
    home.set_token(text(&reply["token"]))?;
    home.write("since", &now_ms().to_string())?;
    Ok(())
}

fn check(server: &Server, home: &Home, code: &str) -> Result<(), Failure> {
    if let Some(token) = home.token()? {
        match server.request("GET", "/v1/devices", None, &token)?.0 {
            // A new code starts the 90 days again. If it is refused, the old sign-in stays.
            200 if !unsent(home, code) => {
                say(json!({ "ok": true, "message": "Signed in." }));
                return Ok(());
            }
            200 => {}
            401 => home.forget_token(),
            status => return Err(Failure::from(format!("The server answered {status}."))),
        }
    }
    sign_in(server, home, code)?;
    say(json!({ "ok": true, "message": "Signed in." }));
    Ok(())
}

/// Projects whose key here is not the one the server holds, as (here, there). Upstream renames a second
/// project with the same key without telling anyone, so `WEB-12` can mean different tasks on each side.
fn renamed_keys<'a>(state: &'a State, export: &'a Value) -> Vec<(&'a str, &'a str)> {
    export["projects"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|p| {
            let held = state.stamps.get(&format!("project|{}|key", text(&p["id"])))?;
            (held.v != p["key"]).then(|| (text(&p["key"]), text(&held.v)))
        })
        .collect()
}

/// The ids of the projects the server holds, read without sending or keeping anything.
fn server_projects(server: &Server, device: &str, token: &str) -> Result<BTreeSet<String>, String> {
    let (mut projects, mut vector) = (BTreeSet::new(), serde_json::Map::new());
    loop {
        let body = json!({ "protocol": PROTOCOL, "device": device, "vector": vector,
            "changes": { "vector": {}, "cells": [], "orders": [], "tombstones": [] } });
        let (status, reply) = server.post("/v1/sync", &body, token)?;
        if status != 200 {
            return Err(format!("server {status}: {reply}"));
        }
        let changes = &reply["changes"];
        for cell in changes["cells"].as_array().into_iter().flatten() {
            if cell["t"] == "project" {
                projects.insert(text(&cell["r"]).to_string());
            }
        }
        vector.extend(changes["through"].as_object().cloned().unwrap_or_default());
        if reply["more"] != true {
            return Ok(projects);
        }
    }
}

fn question(mine: usize, theirs: usize) {
    let count = |n: usize| if n == 1 { "1 project".to_string() } else { format!("{n} projects") };
    say(json!({ "status": "Waiting for you: merge the boards?" }));
    say(json!({ "question": {
        "title": "Merge the two boards?",
        "message": format!(
            "This computer has {} and your server has {}. Merge puts them all together on both, and saves a copy of \
             this computer's board first. Projects with the same name stay separate. Not Now leaves both as they are.",
            count(mine), count(theirs)),
        "choices": [{ "action": "merge", "label": "Merge" }, { "action": "not-now", "label": "Not Now" }],
    } }));
}

/// Whether this first contact may go ahead. Boards that both hold projects, and not the same ones, are
/// merged only when the person says so.
fn may_join(
    upstream: &Upstream,
    server: &Server,
    home: &Home,
    token: &str,
    merge: bool,
) -> Result<bool, Failure> {
    let export = upstream.export()?;
    if merge {
        let copy = home.path("before-merge.json");
        std::fs::write(&copy, export.to_string()).map_err(|e| format!("{}: {e}", copy.display()))?;
        eprintln!("This computer's board before merging: {}", copy.display());
        return Ok(true);
    }
    let waiting = "Not syncing until you choose Merge Boards";
    match home.read("ask").as_deref() {
        Some("not-now") => say(json!({ "status": waiting })),
        // Asked already: ask again without reading the whole server every minute.
        Some(counts) => {
            let (mine, theirs) = counts.split_once(' ').unwrap_or_default();
            question(mine.parse().unwrap_or(0), theirs.parse().unwrap_or(0));
        }
        None => {
            let mine: BTreeSet<String> =
                export["projects"].as_array().into_iter().flatten().map(|p| text(&p["id"]).into()).collect();
            if mine.is_empty() {
                return Ok(true);
            }
            let theirs = server_projects(server, &device(home)?, token)?;
            if theirs.is_empty() || theirs == mine {
                return Ok(true);
            }
            home.write("ask", &format!("{} {}", mine.len(), theirs.len()))?;
            question(mine.len(), theirs.len());
        }
    }
    Ok(false)
}

fn run(upstream: &Upstream, server: &Server, home: &Home, merge: bool) -> Result<(), Failure> {
    let lock = std::fs::File::create(home.path("lock")).map_err(|e| format!("Cannot lock: {e}"))?;
    if lock.try_lock().is_err() {
        say(json!({ "status": "Another sync is running" }));
        return Ok(());
    }
    let signed_out = || wants("code", "Not signed in. Enter a sign-in code, then Validate.");
    let token = home.token()?.ok_or_else(signed_out)?;
    if int(&upstream.export()?["version"]) != EXPORT_VERSION {
        return Err(Failure::from("This version of OpenBoard is newer or older than Server Sync knows. Update both.".to_string()));
    }
    let path = home.path("json").to_string_lossy().into_owned();
    // With no state, this computer has never synced with this server.
    if !home.path("json").exists() && !may_join(upstream, server, home, &token, merge)? {
        return Ok(());
    }
    let mut state: State = match std::fs::read_to_string(&path) {
        Ok(text) => serde_json::from_str(&text).map_err(|e| format!("{path}: {e}"))?,
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
            State { instance: random_hex(4)?, device: device(home)?, ..State::default() }
        }
        Err(e) => return Err(Failure::from(format!("{path}: {e}"))),
    };
    let counts = match sync(upstream, server, &mut state, &token, &path) {
        Ok(counts) => counts,
        Err(error) if error.starts_with("server 401") => {
            home.forget_token();
            return Err(wants("code", "The sign-in ended. Enter a new code, then Validate. Nothing is lost."));
        }
        Err(error) => return Err(Failure::from(error)),
    };
    for refusal in &counts.refusals {
        eprintln!("refused {}: {}", text(&refusal["id"]), text(&refusal["reason"]));
    }
    let mut parts = vec![];
    if counts.restored {
        parts.push("a backup was restored, so everything was compared again".to_string());
    }
    if counts.pushed > 0 {
        parts.push("sent changes".to_string());
    }
    if counts.applied > 0 {
        parts.push(format!("received {}", counts.applied));
    }
    for (here, there) in renamed_keys(&state, &upstream.export()?) {
        parts.push(format!("{here} here is {there} on your server: two projects share a key, so rename one"));
    }
    if counts.held > 0 {
        parts.push(format!("{} not applied yet (see the log)", counts.held));
    }
    let since: i64 = home.read("since").and_then(|x| x.parse().ok()).unwrap_or_else(now_ms);
    let left = SIGN_IN_DAYS - (now_ms() - since) / DAY;
    if left <= 7 {
        parts.push(format!("sign in again within {} days (enter a new code, then Validate)", left.max(0)));
    }
    let status = if parts.is_empty() { "up to date".into() } else { parts.join(", ") };
    say(json!({ "status": format!("{}{}", status[..1].to_uppercase(), &status[1..]) }));
    Ok(())
}

/// Before the connector is removed or reset: signs this computer out. What it kept stays.
fn remove(server: &Server, home: &Home) -> Result<(), Failure> {
    if let (Some(token), Some(device)) = (home.token()?, home.read("device")) {
        let reply = server.request("DELETE", &format!("/v1/devices/{device}"), None, &token);
        home.forget_token();
        reply?;
    }
    say(json!({ "status": "Signed out" }));
    Ok(())
}

fn answer(command: &str) -> Result<(), Failure> {
    let mut given = String::new();
    std::io::stdin().read_to_string(&mut given).map_err(|e| format!("stdin: {e}"))?;
    let given: Value = serde_json::from_str(&given).map_err(|e| format!("stdin: {e}"))?;
    let settings = &given["settings"];
    let var = |name: &str| std::env::var(name).map_err(|_| format!("{name} is not set: OpenBoard runs this."));
    let upstream = Upstream::new(var("OPENBOARD")?, var("OPENBOARD_STORE")?);
    let url = text(&settings["server"]).trim().trim_end_matches('/');
    let server = Server::new(url, None).map_err(|e| wants("server", &e))?;
    let home = Home::new(&var("OPENBOARD_STORE")?, url)?;
    match command {
        "check" => check(&server, &home, text(&settings["code"])),
        "run" => run(&upstream, &server, &home, false),
        "merge" => run(&upstream, &server, &home, true),
        "not-now" => {
            if !home.path("json").exists() {
                home.write("ask", "not-now")?;
            }
            say(json!({ "status": "Not syncing until you choose Merge Boards" }));
            Ok(())
        }
        "remove" => remove(&server, &home),
        other => Err(Failure::from(format!("Server Sync doesn't know '{other}'."))),
    }
}

/// Answers one call from the host; false if it failed.
pub fn call(command: &str) -> bool {
    let Err(failure) = answer(command) else { return true };
    if command == "check" {
        say(json!({ "ok": false, "message": failure.message }));
    }
    let mut report = json!({ "error": failure.message });
    if let Some(setting) = failure.setting {
        report["setting"] = json!(setting);
    }
    say(report);
    false
}
