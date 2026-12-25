//! This PC as a client of an HTTP sync server (PROTOCOL.md section 4, feature `sync-http-client`): where its sign-in is
//! kept, the calls a person makes (claim, sign in, devices, rotate, forget) and one sync round. `http::client_sync`
//! holds the conversation; this file only moves its requests, with `ureq`.
//!
//! One server per store. Its address is in `obsync_setting`; the device token and, on the PC that claimed it, the TOTP
//! link are in the OS credential store like the iroh key (a key file elsewhere), never in the SQLite store.

#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::time::Duration;

use data_encoding::BASE32_NOPAD;
use rusqlite::Connection;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

use super::http::{Request, Response, client_sync, totp};
use super::net::{SETTING_SQL, enable_store, forget_user, key_user, net, own_name, read_key, unix, write_key};
use super::{enabled, own_device};
use openboard_core::{CoreError, ProjectStore};

pub(crate) const USAGE: &str = "  server claim <url> <secret>  claim an HTTP sync server with its setup secret (once)
  server login <url> <code>    sign in to a server with a code from its owner's authenticator
  server code                  the current sign-in code and its otpauth:// link (on the PC that claimed it)
  server devices               the devices signed in to the server (JSON)
  server remove <device>       sign one of them out
  server rotate                a new code seed; the old one stops working, devices stay signed in
  server forget                sign this PC out of the server and forget it";

/// What the credential store holds for the server: the token, and the `otpauth://` link only on the claiming PC.
#[derive(Serialize, Deserialize)]
struct Credential {
    token: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    totp: Option<String>,
}

pub(crate) struct Server {
    pub url: String,
    pub token: String,
}

fn user(store_path: &str) -> String {
    format!("{}#server", key_user(store_path))
}

fn load(service: &str, store_path: &str) -> Result<Option<Credential>, CoreError> {
    read_key(service, &user(store_path))?
        .map(|bytes| serde_json::from_slice(&bytes).map_err(|_| net("The stored server sign-in is damaged.")))
        .transpose()
}

fn save(service: &str, store_path: &str, credential: &Credential) -> Result<(), CoreError> {
    write_key(service, &user(store_path), &serde_json::to_vec(credential).map_err(net)?)
}

pub(crate) fn forget_credential(service: &str, store_path: &str) -> Result<(), CoreError> {
    forget_user(service, &user(store_path))
}

/// The server's address, if one is set. Reads the store only.
pub(crate) fn server_url(conn: &Connection) -> Option<String> {
    conn.query_row("SELECT value FROM obsync_setting WHERE key = 'server'", [], |r| r.get(0)).ok()
}

fn set_url(conn: &Connection, url: Option<&str>) -> Result<(), CoreError> {
    conn.execute_batch(SETTING_SQL)?;
    conn.execute("DELETE FROM obsync_setting WHERE key = 'server'", [])?;
    if let Some(url) = url {
        conn.execute("INSERT INTO obsync_setting VALUES ('server', ?1)", [url])?;
    }
    Ok(())
}

/// The server this store syncs with and the token to do it, if both are there.
pub(crate) fn configured(store: &ProjectStore, service: &str) -> Result<Option<Server>, CoreError> {
    let Some(url) = server_url(&store.connection()) else { return Ok(None) };
    Ok(load(service, store.path())?.map(|c| Server { url, token: c.token }))
}

fn signed_in(store: &ProjectStore, service: &str) -> Result<Server, CoreError> {
    configured(store, service)?.ok_or_else(|| net("This store is not signed in to a server."))
}

/// Tokens travel in every request: https, or a server on this PC (tests, a local `openboard serve`).
fn clean_url(url: &str) -> Result<String, CoreError> {
    let url = url.trim().trim_end_matches('/');
    let local = ["http://localhost", "http://127.0.0.1", "http://[::1]"]
        .iter()
        .any(|p| url.strip_prefix(p).is_some_and(|rest| rest.is_empty() || rest.starts_with([':', '/'])));
    if url.starts_with("https://") || local {
        Ok(url.to_string())
    } else {
        Err(crate::invalid("The server address must start with https://."))
    }
}

/// Moves one request with `ureq` (rustls, the ring provider iroh uses). A status other than 2xx is a reply, not an
/// error: `client_sync` and `call` read the server's message from it.
fn transport(base: &str) -> impl FnMut(Request) -> Result<Response, CoreError> {
    #[allow(deprecated)] // no post-quantum key exchange; iroh makes the same choice
    let provider = std::sync::Arc::new(rustls::crypto::ring::default_provider());
    let agent: ureq::Agent = ureq::Agent::config_builder()
        .http_status_as_error(false)
        .tls_config(
            ureq::tls::TlsConfig::builder()
                .provider(ureq::tls::TlsProvider::Rustls)
                .unversioned_rustls_crypto_provider(provider)
                .build(),
        )
        .timeout_connect(Some(Duration::from_secs(10)))
        .timeout_global(Some(Duration::from_secs(60)))
        .build()
        .into();
    let base = base.to_string();
    move |r| {
        let mut request = ureq::http::Request::builder()
            .method(r.method.as_str())
            .uri(format!("{base}{}", r.path))
            .header("Content-Type", "application/json");
        if let Some(token) = &r.bearer {
            request = request.header("Authorization", format!("Bearer {token}"));
        }
        let mut reply = agent
            .run(request.body(r.body).map_err(net)?)
            .map_err(|e| net(format!("Could not reach the server: {e}")))?;
        let status = reply.status().as_u16();
        let body = reply
            .body_mut()
            .with_config()
            .limit(64 << 20)
            .read_to_string()
            .map_err(|e| net(format!("Could not read the server's reply: {e}")))?;
        Ok(Response { status, body })
    }
}

/// One call that is not a sync page; the reply's JSON, or the server's own message as the error.
fn call(url: &str, token: Option<&str>, method: &str, path: &str, body: Value) -> Result<Value, CoreError> {
    let sent = Request {
        method: method.into(),
        path: path.into(),
        bearer: token.map(Into::into),
        client: None,
        body: if body.is_null() { String::new() } else { body.to_string() },
    };
    let reply = transport(url)(sent)?;
    let json: Value = serde_json::from_str(&reply.body).unwrap_or(Value::Null);
    if reply.status == 200 {
        return Ok(json);
    }
    let message = json["error"]["message"]
        .as_str()
        .map_or_else(|| format!("The server answered {}.", reply.status), str::to_string);
    Err(crate::invalid(message))
}

/// Syncs with the server now: what `SyncService` calls on its schedule and after a local change.
pub(crate) fn sync(store: &ProjectStore, server: &Server) -> Result<(), CoreError> {
    client_sync(store, &server.url, &server.token, transport(&server.url))
}

/// This device's id and name for the server; turns sync on first if it is off.
fn identity(store: &ProjectStore, service: &str) -> Result<(String, String), CoreError> {
    if !enabled(&store.connection())? {
        enable_store(store, service, store.path(), None)?;
    }
    let conn = store.connection();
    Ok((own_device(&conn)?.unwrap_or_default(), own_name(&conn)))
}

/// The reply of claim or login: keep the token (and the link, when the reply has one) and the address.
fn keep(store: &ProjectStore, service: &str, url: &str, reply: &Value) -> Result<(), CoreError> {
    let token = reply["token"].as_str().ok_or_else(|| net("The server's reply had no token."))?;
    let totp = reply["totp"].as_str().map(str::to_string);
    save(service, store.path(), &Credential { token: token.into(), totp })?;
    set_url(&store.connection(), Some(url))
}

/// The code for `uri` (an `otpauth://` link) at `now`, with the seconds it stays good and the link itself.
fn code_info(uri: &str, now: u64) -> Result<Value, CoreError> {
    let secret =
        uri.split(['?', '&']).find_map(|p| p.strip_prefix("secret=")).ok_or_else(|| net("Bad sign-in link."))?;
    let seed = BASE32_NOPAD.decode(secret.as_bytes()).map_err(|_| net("Bad sign-in link."))?;
    Ok(json!({ "code": totp(&seed, now / 30), "seconds_left": 30 - now % 30, "otpauth": uri }))
}

/// Claims the server with its setup secret; this PC is then signed in and shows the code (`code_info`).
pub fn claim(store: &ProjectStore, service: &str, url: &str, secret: &str) -> Result<Value, CoreError> {
    let url = clean_url(url)?;
    let (device, name) = identity(store, service)?;
    let reply = call(
        &url,
        None,
        "POST",
        "/v1/claim",
        json!({ "secret": secret, "name": name, "device": device, "kind": "desktop" }),
    )?;
    keep(store, service, &url, &reply)?;
    code(store, service)
}

/// Signs in with a code from an authenticator (or `code`, on the claiming PC).
pub fn login(store: &ProjectStore, service: &str, url: &str, code: &str) -> Result<(), CoreError> {
    let url = clean_url(url)?;
    let (device, name) = identity(store, service)?;
    let reply = call(
        &url,
        None,
        "POST",
        "/v1/login",
        json!({ "code": code.trim(), "name": name, "device": device, "kind": "desktop" }),
    )?;
    keep(store, service, &url, &reply)
}

/// `{code, seconds_left, otpauth}`: only the PC that claimed the server (or rotated its seed) has the link.
pub fn code(store: &ProjectStore, service: &str) -> Result<Value, CoreError> {
    let link = load(service, store.path())?.and_then(|c| c.totp).ok_or_else(|| {
        net("This PC did not claim the server, so it has no code to show. Use the PC that did, or an authenticator app.")
    })?;
    code_info(&link, unix())
}

/// `{"devices": [{device, name, last_seen, kind}]}` as the server lists them.
pub fn devices(store: &ProjectStore, service: &str) -> Result<Value, CoreError> {
    let server = signed_in(store, service)?;
    call(&server.url, Some(&server.token), "GET", "/v1/devices", Value::Null)
}

/// Signs `device` out of the server (its next call is refused).
pub fn remove(store: &ProjectStore, service: &str, device: &str) -> Result<(), CoreError> {
    let server = signed_in(store, service)?;
    call(&server.url, Some(&server.token), "DELETE", &format!("/v1/devices/{device}"), Value::Null).map(drop)
}

/// A new code seed (the old one stops working); this PC keeps it and shows the new code.
pub fn rotate(store: &ProjectStore, service: &str) -> Result<Value, CoreError> {
    let server = signed_in(store, service)?;
    let reply = call(&server.url, Some(&server.token), "POST", "/v1/totp/rotate", json!({}))?;
    keep(store, service, &server.url, &json!({ "token": server.token, "totp": reply["totp"] }))?;
    code(store, service)
}

/// Signs this PC out of the server (best effort: it may be unreachable) and forgets it, token and seed too.
pub fn forget(store: &ProjectStore, service: &str) -> Result<(), CoreError> {
    if let Some(server) = configured(store, service)? {
        let me = own_device(&store.connection())?.unwrap_or_default();
        let _ = call(&server.url, Some(&server.token), "DELETE", &format!("/v1/devices/{me}"), Value::Null);
        let _ = store.connection().execute("DELETE FROM obsync_http_server WHERE server = ?1", [&server.url]);
    }
    forget_credential(service, store.path())?;
    set_url(&store.connection(), None)
}

/// `openboard sync server ...`
pub(crate) fn cli(store: &ProjectStore, service: &str, args: &[&str]) -> Result<i32, CoreError> {
    let pretty = |v: &Value| serde_json::to_string_pretty(v).map_err(net);
    match args {
        ["claim", url, secret] => {
            let c = claim(store, service, url, secret)?;
            println!(
                "Claimed {url}. Sign-in code {} ({} s left). For an authenticator app:\n{}",
                c["code"], c["seconds_left"], c["otpauth"]
            );
        }
        ["login", url, code] => {
            login(store, service, url, code)?;
            println!("Signed in to {url}.");
        }
        ["code"] => println!("{}", pretty(&code(store, service)?)?),
        ["devices"] => println!("{}", pretty(&devices(store, service)?)?),
        ["remove", device] => {
            remove(store, service, device)?;
            println!("Signed {device} out.");
        }
        ["rotate"] => println!("{}", pretty(&rotate(store, service)?)?),
        ["forget"] => {
            forget(store, service)?;
            println!("Signed out and forgot the server.");
        }
        _ => {
            eprintln!("usage: openboard sync\n{USAGE}");
            return Ok(1);
        }
    }
    Ok(0)
}
