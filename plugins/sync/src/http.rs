//! The HTTP binding of sync (PROTOCOL.md section 4), server and client, with no network code: `handle` answers one
//! request on a store, `client_sync` talks to a server through a function that moves one request. Callers bring the
//! transport (a CGI-style `openboard sync http`, a listener, `fetch`) and the clock, so tests are deterministic.
//!
//! State lives in `obsync_http_*` tables made on first use, outside the numbered migrations like the other
//! `obsync_*` tables: the setup secret's hash, the TOTP seed, lockout counters, tokens (hashes only), and what a
//! client remembers of each server.

#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::collections::BTreeMap;

use data_encoding::{BASE32_NOPAD, BASE64URL_NOPAD, HEXLOWER};
use hmac::{Hmac, KeyInit, Mac};
use rusqlite::{Connection, OptionalExtension, params};
use serde::{Deserialize, Serialize, de::DeserializeOwned};
use serde_json::{Value, json};
use sha1::Sha1;
use sha2::{Digest, Sha256};
use subtle::ConstantTimeEq;

use super::changes::changes_page;
use super::exchange::PROTOCOL;
use super::{ChangeSet, apply, in_tx, own_device, require_enabled, vector};
use openboard_core::{CoreError, ProjectStore};

const HTTP_SQL: &str = "
CREATE TABLE IF NOT EXISTS obsync_http_state (k TEXT PRIMARY KEY, v TEXT NOT NULL) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_http_token (hash TEXT PRIMARY KEY, device TEXT NOT NULL, name TEXT NOT NULL, last_seen INTEGER NOT NULL, revoked INTEGER NOT NULL DEFAULT 0, issued INTEGER NOT NULL DEFAULT 0, kind TEXT) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_http_server (server TEXT PRIMARY KEY, vector TEXT NOT NULL) WITHOUT ROWID;
";

pub(crate) const SERVER_NAME: &str = "OpenBoard server";
const MIN_SECRET: usize = 20;
const WRONG_BEFORE_LOCK: u64 = 5;
const FIRST_LOCK: u64 = 15 * 60;
const MAX_LOCK: u64 = 24 * 60 * 60;
/// Wrong codes in a row, from anyone, before everyone is locked out. A backstop against guessing from many addresses;
/// each address is locked after `WRONG_BEFORE_LOCK` of its own, so one address cannot lock out the others.
const WRONG_BEFORE_GLOBAL_LOCK: u64 = 50;
/// A sign-in lasts this long, then the device signs in again with a code.
const TOKEN_LIFETIME: u64 = 90 * 24 * 60 * 60;

pub(crate) fn ensure(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(HTTP_SQL)?;
    // Stores from before expiry have no `issued`: count their tokens from when they were last used.
    let has_issued: bool = conn.query_row(
        "SELECT COUNT(*) > 0 FROM pragma_table_info('obsync_http_token') WHERE name = 'issued'",
        [],
        |r| r.get(0),
    )?;
    if !has_issued {
        // Another process may add it first (two PHP requests right after an upgrade): then it is there, which is all we need.
        let _ = conn.execute_batch("ALTER TABLE obsync_http_token ADD COLUMN issued INTEGER NOT NULL DEFAULT 0;");
        conn.execute("UPDATE obsync_http_token SET issued = last_seen WHERE issued = 0", [])?;
    }
    // What the device said it is when it signed in; unknown for older sign-ins.
    let has_kind: bool = conn.query_row(
        "SELECT COUNT(*) > 0 FROM pragma_table_info('obsync_http_token') WHERE name = 'kind'",
        [],
        |r| r.get(0),
    )?;
    if !has_kind {
        let _ = conn.execute_batch("ALTER TABLE obsync_http_token ADD COLUMN kind TEXT;");
    }
    Ok(())
}

fn get(conn: &Connection, k: &str) -> Result<Option<String>, CoreError> {
    Ok(conn.query_row("SELECT v FROM obsync_http_state WHERE k = ?1", [k], |r| r.get(0)).optional()?)
}

fn get_u64(conn: &Connection, k: &str) -> Result<u64, CoreError> {
    Ok(get(conn, k)?.and_then(|v| v.parse().ok()).unwrap_or(0))
}

fn put(conn: &Connection, k: &str, v: impl ToString) -> Result<(), CoreError> {
    conn.execute("INSERT OR REPLACE INTO obsync_http_state (k, v) VALUES (?1, ?2)", params![k, v.to_string()])?;
    Ok(())
}

fn sha256_hex(text: &str) -> String {
    HEXLOWER.encode(Sha256::digest(text.as_bytes()).as_slice())
}

/// `uuid` is the randomness the core already has; its version and variant bytes are left out.
fn random(n: usize) -> Vec<u8> {
    let mut out = vec![];
    while out.len() < n {
        let id = uuid::Uuid::new_v4();
        out.extend(id.as_bytes().iter().enumerate().filter(|(i, _)| *i != 6 && *i != 8).map(|(_, b)| *b));
    }
    out.truncate(n);
    out
}

/// Where this server is told its setup secret (PROTOCOL.md 4.2): the caller reads it from its config or environment.
/// Only a hash is kept. Before the server is claimed this replaces the previous secret; after, it does nothing.
pub fn set_setup_secret(store: &ProjectStore, secret: &str) -> Result<(), CoreError> {
    if secret.chars().count() < MIN_SECRET {
        return Err(crate::invalid(format!("The setup secret must be at least {MIN_SECRET} characters.")));
    }
    let conn = store.connection();
    ensure(&conn)?;
    if get(&conn, "claimed")?.is_none() {
        put(&conn, "setup", sha256_hex(secret))?;
    }
    Ok(())
}

/// Whether a setup secret is waiting to be used.
pub fn has_setup_secret(store: &ProjectStore) -> Result<bool, CoreError> {
    let conn = store.connection();
    ensure(&conn)?;
    Ok(get(&conn, "claimed")?.is_some() || get(&conn, "setup")?.is_some())
}

/// RFC 4226 dynamic truncation of HMAC-SHA1, 6 digits, for the 30-second step number `step`.
pub(crate) fn totp(seed: &[u8], step: u64) -> String {
    let mut mac = <Hmac<Sha1> as KeyInit>::new_from_slice(seed).expect("HMAC takes any key length");
    mac.update(&step.to_be_bytes());
    let h = mac.finalize().into_bytes();
    let o = usize::from(h[19] & 15);
    let n = u32::from_be_bytes([h[o] & 0x7f, h[o + 1], h[o + 2], h[o + 3]]);
    format!("{:06}", n % 1_000_000)
}

/// The step `code` is right for at `now` (unix seconds, one step either side), if it is later than `used`.
/// Every candidate is compared, in constant time.
pub(crate) fn check_code(seed: &[u8], code: &str, now: u64, used: u64) -> Option<u64> {
    let mut hit = None;
    for step in (now / 30).saturating_sub(1)..=now / 30 + 1 {
        if bool::from(totp(seed, step).as_bytes().ct_eq(code.as_bytes())) && step > used {
            hit = Some(step);
        }
    }
    hit
}

pub(crate) fn otpauth(seed: &[u8]) -> String {
    let label: String = SERVER_NAME
        .bytes()
        .map(|b| if b.is_ascii_alphanumeric() { char::from(b).to_string() } else { format!("%{b:02X}") })
        .collect();
    format!(
        "otpauth://totp/OpenBoard:{label}?secret={}&issuer=OpenBoard&algorithm=SHA1&digits=6&period=30",
        BASE32_NOPAD.encode(seed)
    )
}

fn seed(conn: &Connection) -> Result<Vec<u8>, CoreError> {
    let text = get(conn, "seed")?.ok_or_else(|| crate::invalid("This server has no sign-in code yet."))?;
    BASE32_NOPAD.decode(text.as_bytes()).map_err(|e| crate::invalid(e.to_string()))
}

/// The key a request's lockout is counted under: its address, an IPv6 one by its /64 (an IPv4-mapped one as IPv4).
/// Anything that is not an address, or no address, is one shared bucket, which locks like the old single counter did.
pub(crate) fn client_key(raw: Option<&str>) -> String {
    match raw.and_then(|text| text.trim().parse::<std::net::IpAddr>().ok()) {
        Some(std::net::IpAddr::V4(ip)) => ip.to_string(),
        Some(std::net::IpAddr::V6(ip)) => match ip.to_ipv4_mapped() {
            Some(v4) => v4.to_string(),
            None => {
                let s = ip.segments();
                format!("{:x}:{:x}:{:x}:{:x}", s[0], s[1], s[2], s[3])
            }
        },
        None => String::new(),
    }
}

fn locked_in(conn: &Connection, now: u64, sfx: &str) -> Result<Option<u64>, CoreError> {
    Ok(Some(get_u64(conn, &format!("locked_until{sfx}"))?).filter(|until| *until > now))
}

/// Until when sign-in is locked for this client (or for everyone), if it is at `now`.
pub(crate) fn locked_until(conn: &Connection, now: u64, client: &str) -> Result<Option<u64>, CoreError> {
    Ok(locked_in(conn, now, &format!("@{client}"))?.max(locked_in(conn, now, "")?))
}

fn wrong_in(conn: &Connection, now: u64, sfx: &str, limit: u64) -> Result<(), CoreError> {
    let fails = get_u64(conn, &format!("fails{sfx}"))? + 1;
    if fails < limit {
        return put(conn, &format!("fails{sfx}"), fails);
    }
    let level = get_u64(conn, &format!("level{sfx}"))? + 1;
    put(conn, &format!("fails{sfx}"), 0)?;
    put(conn, &format!("level{sfx}"), level)?;
    put(conn, &format!("locked_until{sfx}"), now + (FIRST_LOCK << (level - 1).min(7)).min(MAX_LOCK))
}

/// Counts a wrong code or secret. A client's 5th wrong in a row locks that client for 15 minutes, each further lock
/// doubles, up to 24 h; the 50th wrong in a row from anyone does the same to everyone.
pub(crate) fn wrong(conn: &Connection, now: u64, client: &str) -> Result<(), CoreError> {
    wrong_in(conn, now, &format!("@{client}"), WRONG_BEFORE_LOCK)?;
    wrong_in(conn, now, "", WRONG_BEFORE_GLOBAL_LOCK)?;
    put(conn, &format!("seen@{client}"), now)?;
    // Forget clients not seen for a day, so a flood of addresses cannot grow the table without end.
    let stale: Vec<String> = conn
        .prepare("SELECT k FROM obsync_http_state WHERE k LIKE 'seen@%' AND CAST(v AS INTEGER) < ?1 LIMIT 100")?
        .query_map([now.saturating_sub(MAX_LOCK).cast_signed()], |r| r.get(0))?
        .collect::<Result<_, _>>()?;
    for key in stale {
        let who = &key["seen".len()..];
        for name in ["seen", "fails", "level", "locked_until"] {
            conn.execute("DELETE FROM obsync_http_state WHERE k = ?1", [format!("{name}{who}")])?;
        }
    }
    Ok(())
}

pub(crate) fn right(conn: &Connection, client: &str) -> Result<(), CoreError> {
    for sfx in [format!("@{client}"), String::new()] {
        put(conn, &format!("fails{sfx}"), 0)?;
        put(conn, &format!("level{sfx}"), 0)?;
    }
    Ok(())
}

/// A new token for `device` (replacing its old ones). 32 random bytes, base64url; only the hash is stored.
pub(crate) fn issue(
    conn: &Connection,
    device: &str,
    name: &str,
    kind: Option<&str>,
    now: u64,
) -> Result<String, CoreError> {
    let token = BASE64URL_NOPAD.encode(&random(32));
    conn.execute("DELETE FROM obsync_http_token WHERE device = ?1", [device])?;
    conn.execute(
        "INSERT INTO obsync_http_token (hash, device, name, last_seen, issued, kind) VALUES (?1, ?2, ?3, ?4, ?4, ?5)",
        params![sha256_hex(&token), device, name, now.cast_signed(), kind],
    )?;
    Ok(token)
}

/// One request as the transport saw it: `bearer` is the token from `Authorization: Bearer <token>`.
#[derive(Clone, Debug, Default, Serialize, Deserialize)]
pub struct Request {
    pub method: String,
    pub path: String,
    #[serde(default)]
    pub bearer: Option<String>,
    #[serde(default)]
    pub body: String,
    /// Who is asking (the transport's view of the address), only to count wrong codes per client.
    #[serde(default)]
    pub client: Option<String>,
}

/// What to send back: the status and the JSON body.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Response {
    pub status: u16,
    pub body: String,
}

/// The largest request body answered (PROTOCOL.md 4.7); a page is far below it.
const MAX_BODY: usize = 8 << 20;
/// Items in one sync page, about 1 to 2 MiB of JSON for ordinary cards.
// shortcut: counts items, not bytes, so a page of very long notes can be big; cut by size when that is seen.
pub(crate) const PAGE: usize = 1000;

struct Fail {
    status: u16,
    code: &'static str,
    message: String,
    extra: Option<(&'static str, Value)>,
}

fn fail(status: u16, code: &'static str, message: impl Into<String>) -> Fail {
    Fail { status, code, message: message.into(), extra: None }
}

impl From<CoreError> for Fail {
    fn from(e: CoreError) -> Self {
        match e {
            CoreError::InvalidInput { message } => fail(400, "bad_request", message),
            e => fail(500, "server", e.to_string()),
        }
    }
}

impl From<rusqlite::Error> for Fail {
    fn from(e: rusqlite::Error) -> Self {
        CoreError::from(e).into()
    }
}

fn parse<T: DeserializeOwned>(body: &str) -> Result<T, Fail> {
    serde_json::from_str(body).map_err(|e| fail(400, "bad_request", format!("The request was not understood: {e}")))
}

fn locked(now: u64, until: u64) -> Fail {
    let mut f =
        fail(429, "locked", format!("Too many wrong codes. Try again in {} minutes.", (until - now).div_ceil(60)));
    f.extra = Some(("until", until.into()));
    f
}

/// Answers one request on `store` (a store with sync turned on). `now` is unix seconds.
pub fn handle(store: &ProjectStore, now: u64, req: &Request) -> Response {
    handle_with(store, now, req, PAGE)
}

pub(crate) fn handle_with(store: &ProjectStore, now: u64, req: &Request, page: usize) -> Response {
    match route(store, now, req, page) {
        Ok(body) => Response { status: 200, body },
        Err(f) => {
            let mut v = json!({ "error": { "code": f.code, "message": f.message } });
            if let Some((k, x)) = f.extra {
                v[k] = x;
            }
            Response { status: f.status, body: v.to_string() }
        }
    }
}

fn route(store: &ProjectStore, now: u64, req: &Request, page: usize) -> Result<String, Fail> {
    if req.body.len() > MAX_BODY {
        return Err(fail(413, "too_large", "The request is too big."));
    }
    let conn = store.connection();
    require_enabled(&conn).map_err(|e| fail(500, "server", e.to_string()))?;
    ensure(&conn)?;
    let (method, path) = (req.method.as_str(), req.path.split('?').next().unwrap_or_default());
    match (method, path) {
        // Lets a page show "Sign in" or "Set up server" without guessing; nothing secret, and it counts as no attempt.
        ("GET", "/v1/status") => return Ok(json!({ "claimed": get(&conn, "claimed")?.is_some() }).to_string()),
        ("POST", "/v1/claim") => return claim(&conn, now, &client_key(req.client.as_deref()), &req.body),
        ("POST", "/v1/login") => return login(&conn, now, &client_key(req.client.as_deref()), &req.body),
        ("GET", "/v1/devices") | ("POST", "/v1/totp/rotate" | "/v1/sync") => {}
        ("DELETE", p) if p.starts_with("/v1/devices/") => {}
        _ => return Err(fail(404, "not_found", "There is nothing at that address.")),
    }
    let me = auth(&conn, req.bearer.as_deref(), now)?;
    match (method, path) {
        ("GET", _) => {
            let mut statement = conn.prepare(
                "SELECT device, name, last_seen, kind FROM obsync_http_token WHERE revoked = 0 AND issued + ?1 >= ?2 ORDER BY name, device",
            )?;
            let devices = statement
                .query_map(params![TOKEN_LIFETIME.cast_signed(), now.cast_signed()], |r| {
                    Ok(json!({ "device": r.get::<_, String>(0)?, "name": r.get::<_, String>(1)?, "last_seen": r.get::<_, i64>(2)?, "kind": r.get::<_, Option<String>>(3)? }))
                })?
                .collect::<Result<Vec<_>, _>>()?;
            Ok(json!({ "devices": devices }).to_string())
        }
        ("DELETE", p) => {
            let gone = conn.execute(
                "UPDATE obsync_http_token SET revoked = 1 WHERE device = ?1 AND revoked = 0",
                [&p["/v1/devices/".len()..]],
            )?;
            if gone == 0 {
                Err(fail(404, "not_found", "No device with that id is signed in."))
            } else {
                Ok("{}".into())
            }
        }
        ("POST", "/v1/totp/rotate") => {
            let seed = random(20);
            put(&conn, "seed", BASE32_NOPAD.encode(&seed))?;
            put(&conn, "used_step", 0)?;
            Ok(json!({ "totp": otpauth(&seed) }).to_string())
        }
        _ => sync(&conn, &me, &req.body, page),
    }
}

fn auth(conn: &Connection, bearer: Option<&str>, now: u64) -> Result<String, Fail> {
    let hash = sha256_hex(bearer.unwrap_or_default());
    let row: Option<(String, bool, i64)> = conn
        .query_row("SELECT device, revoked, issued FROM obsync_http_token WHERE hash = ?1", [&hash], |r| {
            Ok((r.get(0)?, r.get(1)?, r.get(2)?))
        })
        .optional()?;
    match row {
        None => Err(fail(401, "unauthorized", "Sign in again.")),
        Some((_, true, _)) => Err(fail(401, "unpaired", "The other device has unpaired this one.")),
        Some((_, false, issued)) if now > issued.cast_unsigned().saturating_add(TOKEN_LIFETIME) => {
            Err(fail(401, "expired", "Your sign-in has expired. Sign in again."))
        }
        Some((device, false, _)) => {
            conn.execute(
                "UPDATE obsync_http_token SET last_seen = ?2 WHERE hash = ?1",
                params![hash, now.cast_signed()],
            )?;
            Ok(device)
        }
    }
}

#[derive(Deserialize)]
struct SignIn {
    #[serde(default)]
    secret: String,
    #[serde(default)]
    code: String,
    name: String,
    device: String,
    #[serde(default)]
    kind: Option<String>,
}

fn sign_in(body: &str) -> Result<SignIn, Fail> {
    let b: SignIn = parse(body)?;
    if b.device.trim().is_empty() || b.name.trim().is_empty() {
        return Err(fail(400, "bad_request", "A device id and a name are needed."));
    }
    Ok(b)
}

/// Runs `f` as one transaction whose `Err(Fail)` still commits (a wrong code must count).
fn decide(
    conn: &Connection,
    f: impl FnOnce(&Connection) -> Result<Result<String, Fail>, CoreError>,
) -> Result<String, Fail> {
    in_tx(conn, |tx| f(tx))?
}

fn claim(conn: &Connection, now: u64, client: &str, body: &str) -> Result<String, Fail> {
    let b = sign_in(body)?;
    decide(conn, |tx| {
        if get(tx, "claimed")?.is_some() {
            return Ok(Err(fail(403, "refused", "This server is already set up.")));
        }
        if let Some(until) = locked_until(tx, now, client)? {
            return Ok(Err(locked(now, until)));
        }
        let want = get(tx, "setup")?.unwrap_or_default();
        if want.is_empty() || !bool::from(want.as_bytes().ct_eq(sha256_hex(&b.secret).as_bytes())) {
            wrong(tx, now, client)?;
            return Ok(Err(fail(403, "refused", "That setup secret is not right.")));
        }
        right(tx, client)?;
        let seed = random(20);
        put(tx, "seed", BASE32_NOPAD.encode(&seed))?;
        put(tx, "used_step", 0)?;
        put(tx, "claimed", 1)?;
        tx.execute("DELETE FROM obsync_http_state WHERE k = 'setup'", [])?;
        let token = issue(tx, &b.device, &b.name, b.kind.as_deref(), now)?;
        Ok(Ok(json!({ "token": token, "name": SERVER_NAME, "device": own_device(tx)?, "totp": otpauth(&seed) })
            .to_string()))
    })
}

fn login(conn: &Connection, now: u64, client: &str, body: &str) -> Result<String, Fail> {
    let b = sign_in(body)?;
    decide(conn, |tx| {
        if get(tx, "claimed")?.is_none() {
            return Ok(Err(fail(403, "refused", "This server has not been set up yet.")));
        }
        if let Some(until) = locked_until(tx, now, client)? {
            return Ok(Err(locked(now, until)));
        }
        let Some(step) = check_code(&seed(tx)?, &b.code, now, get_u64(tx, "used_step")?) else {
            wrong(tx, now, client)?;
            return Ok(Err(fail(403, "refused", "That code is not right.")));
        };
        right(tx, client)?;
        put(tx, "used_step", step)?;
        let token = issue(tx, &b.device, &b.name, b.kind.as_deref(), now)?;
        Ok(Ok(json!({ "token": token, "name": SERVER_NAME, "device": own_device(tx)? }).to_string()))
    })
}

#[derive(Deserialize)]
struct SyncBody {
    device: String,
    vector: BTreeMap<String, i64>,
    changes: ChangeSet,
}

/// PROTOCOL.md 4.3: the reply is computed from the client's vector before its changes are applied.
fn sync(conn: &Connection, me: &str, body: &str, page: usize) -> Result<String, Fail> {
    let v: Value = parse(body)?;
    if v["protocol"] != json!(PROTOCOL) {
        let mut f = fail(
            409,
            "protocol",
            format!(
                "The server speaks sync protocol {PROTOCOL}, this device speaks {}. Update OpenBoard on both sides.",
                v["protocol"]
            ),
        );
        f.extra = Some(("protocol", PROTOCOL.into()));
        return Err(f);
    }
    let b: SyncBody = serde_json::from_value(v).map_err(|e| fail(400, "bad_request", e.to_string()))?;
    if b.device != me {
        return Err(fail(400, "bad_request", "The device id is not the one this sign-in belongs to."));
    }
    let theirs = json!(b.vector).to_string();
    let mut page_limit = page.max(1);
    let (changes, more) = loop {
        let (changes, more) = changes_page(conn, &theirs, page_limit)?;
        let reply =
            format!(r#"{{"protocol":{PROTOCOL},"vector":{},"changes":{changes},"more":{more}}}"#, vector(conn)?);
        if reply.len() <= MAX_BODY {
            break (changes, more);
        }
        if page_limit == 1 {
            return Err(fail(
                413,
                "too_large",
                "A sync change is too large for the server. Reduce its size and try again.",
            ));
        }
        page_limit = (page_limit / 2).max(1);
    };
    apply(conn, &serde_json::to_string(&b.changes).expect("a change set serializes"))?;
    let reply = format!(r#"{{"protocol":{PROTOCOL},"vector":{},"changes":{changes},"more":{more}}}"#, vector(conn)?);
    if reply.len() > MAX_BODY {
        return Err(fail(413, "too_large", "The sync response is too large. Try syncing again."));
    }
    Ok(reply)
}

/// `openboard sync http`: one request as JSON on stdin (`{"method", "path", "bearer", "body"}`, body a string), the
/// response as JSON on stdout (`{"status", "body"}`), for `sync.php` and tests. Turns sync on for a new store. The setup
/// secret is `OPENBOARD_SETUP_SECRET`; with none set and none stored, one is generated and printed to stderr once.
pub(crate) fn cli(store_path: &str) -> i32 {
    let run = || -> Result<Response, CoreError> {
        let store = ProjectStore::open(store_path.to_string())?;
        let mut input = String::new();
        std::io::Read::read_to_string(&mut std::io::stdin(), &mut input)?;
        let secret = std::env::var("OPENBOARD_SETUP_SECRET").ok().filter(|s| !s.is_empty());
        let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_secs());
        run_one(&store, secret, &input, now)
    };
    match run() {
        Ok(response) => {
            println!("{}", serde_json::to_string(&response).expect("a response serializes"));
            0
        }
        Err(e) => {
            eprintln!("openboard: {e}");
            1
        }
    }
}

pub(crate) fn run_one(
    store: &ProjectStore,
    secret: Option<String>,
    input: &str,
    now: u64,
) -> Result<Response, CoreError> {
    let req: Request = serde_json::from_str(input).map_err(|e| {
        crate::invalid(format!("Expected {{\"method\", \"path\", \"bearer\", \"body\"}} on stdin: {e}"))
    })?;
    prepare_server(store, secret)?;
    Ok(handle(store, now, &req))
}

/// Initialises the HTTP peer and its one-time setup secret before accepting requests.
pub(crate) fn prepare_server(store: &ProjectStore, secret: Option<String>) -> Result<(), CoreError> {
    if own_device(&store.connection())?.is_none() {
        store.sync_enable(uuid::Uuid::new_v4().to_string())?;
    }
    match secret {
        Some(secret) => set_setup_secret(store, &secret)?,
        None if !has_setup_secret(store)? => {
            let secret = BASE32_NOPAD.encode(&random(20));
            set_setup_secret(store, &secret)?;
            eprintln!(
                "openboard: this server has no setup secret yet. Use this one to claim it (shown once): {secret}"
            );
        }
        None => {}
    }
    Ok(())
}

#[derive(Deserialize)]
struct Reply {
    protocol: u32,
    vector: BTreeMap<String, i64>,
    changes: ChangeSet,
    #[serde(default)]
    more: bool,
}

/// More round trips than this means the server is not taking what is sent (a page it cannot apply, sent again).
const MAX_ROUNDS: usize = 10_000;

/// Syncs `store` with the server at `server` (only a key for what is remembered), signed in with `token`.
/// `send` moves one request and returns the reply (`Err` when it never arrived: nothing changes, call again).
/// The server's last vector is kept per `server`, so only what it lacks is sent, a page at a time; the loop ends
/// when neither side says `more`. The same function serves the desktop, the CLI and (through `fetch`) the browser.
pub fn client_sync(
    store: &ProjectStore,
    server: &str,
    token: &str,
    send: impl FnMut(Request) -> Result<Response, CoreError>,
) -> Result<(), CoreError> {
    client_sync_with(store, server, token, send, PAGE)
}

/// Whether this store has changes the server's vector does not cover: what the next request would send.
fn unsent(conn: &Connection, theirs: &str) -> Result<bool, CoreError> {
    let have: BTreeMap<String, i64> = serde_json::from_str(theirs).map_err(|e| crate::invalid(e.to_string()))?;
    let epoch: String = conn.query_row("SELECT epoch FROM obsync_relay_clock", [], |r| r.get(0))?;
    let key = super::relay_key(&own_device(conn)?.unwrap_or_default(), &epoch);
    Ok(conn.query_row(
        "SELECT EXISTS (SELECT 1 FROM obsync_relay_cell WHERE seq > ?1) OR EXISTS (SELECT 1 FROM obsync_relay_tomb WHERE seq > ?1)",
        [have.get(&key).copied().unwrap_or(0)],
        |r| r.get(0),
    )?)
}

fn server_vector(conn: &Connection, server: &str) -> Result<String, CoreError> {
    let stored =
        conn.query_row("SELECT vector FROM obsync_http_server WHERE server = ?1", [server], |r| r.get(0)).optional()?;
    Ok(stored.unwrap_or_else(|| "{}".to_string()))
}

/// Whether `server` has not yet acknowledged some change made here. Reads only what is saved, so it works offline.
pub fn pending(store: &ProjectStore, server: &str) -> Result<bool, CoreError> {
    let conn = store.connection();
    require_enabled(&conn)?;
    ensure(&conn)?;
    unsent(&conn, &server_vector(&conn, server)?)
}

/// One HTTP sync exchange, split into request and response steps for asynchronous transports such as fetch.
/// A request must be accepted before the next is made; a failed transport can discard the session and retry safely.
pub struct ClientSync {
    server: String,
    token: String,
    device: String,
    theirs: String,
    page_limit: usize,
    rounds: usize,
    pending: Option<bool>,
}

impl ClientSync {
    pub fn new(store: &ProjectStore, server: &str, token: &str) -> Result<Self, CoreError> {
        Self::with_page(store, server, token, PAGE)
    }

    fn with_page(store: &ProjectStore, server: &str, token: &str, page: usize) -> Result<Self, CoreError> {
        let conn = store.connection();
        require_enabled(&conn)?;
        ensure(&conn)?;
        let theirs = server_vector(&conn, server)?;
        Ok(Self {
            server: server.into(),
            token: token.into(),
            device: own_device(&conn)?.unwrap_or_default(),
            theirs,
            page_limit: page.max(1),
            rounds: 0,
            pending: None,
        })
    }

    pub fn next_request(&mut self, store: &ProjectStore) -> Result<Request, CoreError> {
        if self.pending.is_some() {
            return Err(crate::invalid("A sync request is already in flight."));
        }
        if self.rounds >= MAX_ROUNDS {
            return Err(crate::invalid("The server did not finish taking the changes. Try again later."));
        }
        let (body, more) = loop {
            let conn = store.connection();
            let (changes, more) = changes_page(&conn, &self.theirs, self.page_limit)?;
            let mine = vector(&conn)?;
            let body = format!(
                r#"{{"protocol":{PROTOCOL},"device":{},"vector":{mine},"changes":{changes}}}"#,
                json!(self.device)
            );
            if body.len() <= MAX_BODY {
                break (body, more);
            }
            if self.page_limit == 1 {
                return Err(crate::invalid(
                    "A sync change is too large for the server. Reduce its size and try again.",
                ));
            }
            self.page_limit = (self.page_limit / 2).max(1);
        };
        self.rounds += 1;
        self.pending = Some(more);
        Ok(Request {
            method: "POST".into(),
            path: "/v1/sync".into(),
            bearer: Some(self.token.clone()),
            body,
            client: None,
        })
    }

    /// Applies a response and returns true when both sides are caught up.
    pub fn accept(&mut self, store: &ProjectStore, response: Response) -> Result<bool, CoreError> {
        let more = self.pending.take().ok_or_else(|| crate::invalid("There is no sync request in flight."))?;
        if response.status != 200 {
            let message = serde_json::from_str::<Value>(&response.body)
                .ok()
                .and_then(|v| v["error"]["message"].as_str().map(str::to_string));
            return Err(crate::invalid(message.unwrap_or_else(|| format!("The server answered {}.", response.status))));
        }
        let reply: Reply = serde_json::from_str(&response.body)
            .map_err(|e| crate::invalid(format!("The server sent something this version does not understand: {e}")))?;
        if reply.protocol != PROTOCOL {
            return Err(crate::invalid(format!(
                "The server speaks sync protocol {}, this one speaks {PROTOCOL}. Update OpenBoard on both sides.",
                reply.protocol
            )));
        }
        let conn = store.connection();
        apply(&conn, &serde_json::to_string(&reply.changes).expect("a change set serializes"))?;
        self.theirs = json!(reply.vector).to_string();
        conn.execute(
            "INSERT OR REPLACE INTO obsync_http_server (server, vector) VALUES (?1, ?2)",
            params![self.server, self.theirs],
        )?;
        // Also true after an edit made during the request, or a server restored to before changes it had taken.
        Ok(!more && !reply.more && !unsent(&conn, &self.theirs)?)
    }
}

pub(crate) fn client_sync_with(
    store: &ProjectStore,
    server: &str,
    token: &str,
    mut send: impl FnMut(Request) -> Result<Response, CoreError>,
    page: usize,
) -> Result<(), CoreError> {
    let mut session = ClientSync::with_page(store, server, token, page)?;
    loop {
        let request = session.next_request(store)?;
        let response = send(request)?;
        if session.accept(store, response)? {
            return Ok(());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn asynchronous_client_requires_one_response_per_request() {
        let (store, _files) = super::super::tests::peer("async-client");
        let mut session = ClientSync::new(&store, "server", "token").unwrap();
        assert!(session.accept(&store, Response { status: 200, body: "{}".into() }).is_err());
        session.next_request(&store).unwrap();
        assert!(session.next_request(&store).is_err());
        assert!(session.accept(&store, Response { status: 401, body: "{}".into() }).is_err());
        assert!(session.next_request(&store).is_ok());
    }

    #[test]
    fn rfc_6238_sha1_vectors() {
        let seed = b"12345678901234567890";
        // The RFC's 8-digit values, last 6 digits.
        for (t, code) in [
            (59, "287082"),
            (1_111_111_109, "081804"),
            (1_111_111_111, "050471"),
            (1_234_567_890, "005924"),
            (2_000_000_000, "279037"),
            (20_000_000_000, "353130"),
        ] {
            assert_eq!(totp(seed, t / 30), code, "T = {t}");
        }
    }

    #[test]
    fn a_code_is_taken_one_step_either_side_and_only_once() {
        let seed = b"12345678901234567890";
        let code = totp(seed, 100);
        assert_eq!(check_code(seed, &code, 3000, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 - 30, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 + 59, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 + 60, 0), None);
        assert_eq!(check_code(seed, &code, 3000, 100), None);
        assert_eq!(check_code(seed, "12345", 3000, 0), None);
    }

    #[test]
    fn random_tokens_differ_and_the_uri_names_the_seed() {
        assert_ne!(random(32), random(32));
        assert_eq!(random(32).len(), 32);
        let uri = otpauth(b"12345678901234567890");
        assert!(
            uri.starts_with("otpauth://totp/OpenBoard:OpenBoard%20server?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&")
        );
    }
}
