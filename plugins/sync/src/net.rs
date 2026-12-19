//! Sync over iroh (feature `sync-net`): identity, pairing, the sync session and the service that runs them.
//!
//! One iroh endpoint per store, keyed by a secret key kept in the OS credential store. Two ALPNs:
//! - `openboard/pair/1`: open to strangers. One bounded message carrying the one-time secret from a pairing code.
//! - `openboard/sync/1`: only for keys in `obsync_peer`; refused in `after_handshake`, before any stream is read.
//!
//! Sync session (one bidirectional stream, both sides symmetric, frames are a u32 big-endian length + JSON, at most
//! 512 MB): `{protocol, vector}` both ways, then each side's `changes_since(peer vector)`, then each side applies what
//! it got, then `{vector}` both ways. A peer may instead send `{"unpair": true}` as its first frame.
//!
//! Peers are found through n0's DNS and relays, or a relay of the store's own (`sync relay`), or, in local-only mode,
//! only by mDNS on the local network with no relay.

#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::collections::{BTreeMap, HashSet};
use std::fmt::Display;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, RwLock};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use iroh::address_lookup::MemoryLookup;
use iroh::endpoint::{AfterHandshakeOutcome, Connection, EndpointHooks, QuicTransportConfig, presets};
use iroh::protocol::{AcceptError, ProtocolHandler, Router};
use iroh::{Endpoint, EndpointAddr, EndpointId, RelayMode, RelayUrl, SecretKey};
use rusqlite::Connection as Db;
use serde::{Deserialize, Serialize};
use serde_json::json;
use tokio::io::{AsyncRead, AsyncReadExt, AsyncWrite, AsyncWriteExt};

use super::exchange::{self, Head, parse};
use super::{NET_SQL, enabled, own_device};
use openboard_core::{CoreError, ProjectStore};

pub const SYNC_ALPN: &[u8] = b"openboard/sync/1";
pub const PAIR_ALPN: &[u8] = b"openboard/pair/1";
pub const KEY_SERVICE: &str = "OpenBoard sync";
/// One change set is one message. A store with 5,000 tasks, long notes and their history came to about 50 MB;
/// frames are read as they arrive, so the limit only bounds what a paired PC can make this one hold.
const MAX_MESSAGE: usize = 512 * 1024 * 1024;
const MAX_PAIR_MESSAGE: usize = 4 * 1024;
const CODE_TTL: u64 = 10 * 60;
const CONNECT_TIMEOUT: Duration = Duration::from_secs(20);
/// Between pairing dials while the other PC's address is not published yet.
const PAIR_RETRY: Duration = Duration::from_secs(1);
/// A whole exchange. Long because a first sync of a big store over a relay is slow; a vanished peer ends sooner, when
/// the connection's idle timeout closes it.
const SESSION_TIMEOUT: Duration = Duration::from_secs(30 * 60);
const POLL: Duration = Duration::from_secs(2);
const FULL_ROUND: Duration = Duration::from_secs(60);

pub(crate) fn net(e: impl Display) -> CoreError {
    crate::invalid(e.to_string())
}

pub(crate) fn unix() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs())
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

fn unhex(s: &str) -> Option<Vec<u8>> {
    if !s.is_ascii() || !s.len().is_multiple_of(2) {
        return None;
    }
    (0..s.len()).step_by(2).map(|i| u8::from_str_radix(&s[i..i + 2], 16).ok()).collect()
}

/// Compares without stopping at the first difference.
fn same(a: &[u8], b: &[u8]) -> bool {
    a.len() == b.len() && a.iter().zip(b).fold(0u8, |d, (x, y)| d | (x ^ y)) == 0
}

// MARK: Identity

/// The user value of the credential: which store this key belongs to (two stores on one PC get two identities).
pub(crate) fn key_user(store_path: &str) -> String {
    std::fs::canonicalize(store_path).map_or_else(|_| store_path.to_string(), |p| p.to_string_lossy().into_owned())
}

// Keep the existing entry names and serialize the short Windows credential calls across processes.
#[cfg(windows)]
mod credential_lock;

#[cfg(any(windows, target_os = "macos"))]
pub(crate) fn read_key(service: &str, user: &str) -> Result<Option<Vec<u8>>, CoreError> {
    #[cfg(windows)]
    let _guard = credential_lock::lock()?;
    match keyring::Entry::new(service, user).map_err(net)?.inner.get_secret() {
        Ok(bytes) => Ok(Some(bytes)),
        Err(keyring::Error::NoEntry) => Ok(None),
        Err(e) => Err(net(format!("The credential store refused the sync key: {e}"))),
    }
}

#[cfg(any(windows, target_os = "macos"))]
pub(crate) fn write_key(service: &str, user: &str, bytes: &[u8]) -> Result<(), CoreError> {
    #[cfg(windows)]
    let _guard = credential_lock::lock()?;
    keyring::Entry::new(service, user).map_err(net)?.inner.set_secret(bytes).map_err(net)
}

#[cfg(any(windows, target_os = "macos"))]
pub(crate) fn forget_user(service: &str, user: &str) -> Result<(), CoreError> {
    #[cfg(windows)]
    let _guard = credential_lock::lock()?;
    match keyring::Entry::new(service, user).map_err(net)?.inner.delete_credential() {
        Ok(()) | Err(keyring::Error::NoEntry) => Ok(()),
        Err(e) => Err(net(e)),
    }
}

// shortcut: other OSes keep the key in `<store>.sync-key` (owner-only on Unix) instead of a credential store;
// add `keyring` with that OS's backend (secret service, keyutils) when a Linux build ships.
#[cfg(not(any(windows, target_os = "macos")))]
fn key_file(user: &str) -> String {
    format!("{user}.sync-key")
}

#[cfg(not(any(windows, target_os = "macos")))]
pub(crate) fn read_key(_service: &str, user: &str) -> Result<Option<Vec<u8>>, CoreError> {
    match std::fs::read_to_string(key_file(user)) {
        Ok(text) => Ok(unhex(text.trim())),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e.into()),
    }
}

#[cfg(not(any(windows, target_os = "macos")))]
pub(crate) fn write_key(_service: &str, user: &str, bytes: &[u8]) -> Result<(), CoreError> {
    use std::io::Write;
    let mut options = std::fs::OpenOptions::new();
    options.write(true).create(true).truncate(true);
    #[cfg(unix)]
    std::os::unix::fs::OpenOptionsExt::mode(&mut options, 0o600);
    options.open(key_file(user))?.write_all(hex(bytes).as_bytes())?;
    Ok(())
}

#[cfg(not(any(windows, target_os = "macos")))]
pub(crate) fn forget_user(_service: &str, user: &str) -> Result<(), CoreError> {
    match std::fs::remove_file(key_file(user)) {
        Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e.into()),
        _ => Ok(()),
    }
}

/// Removes the key (and the server sign-in, if any); the store would pair again under a new identity.
pub fn forget_key(service: &str, store_path: &str) -> Result<(), CoreError> {
    #[cfg(feature = "sync-http-client")]
    super::client::forget_credential(service, store_path)?;
    forget_user(service, &key_user(store_path))
}

/// This store's secret key under `service`; made on first use.
pub fn load_key(service: &str, store_path: &str) -> Result<SecretKey, CoreError> {
    let user = key_user(store_path);
    if let Some(bytes) = read_key(service, &user)? {
        let bytes: [u8; 32] = bytes.try_into().map_err(|_| net("The stored sync key is damaged."))?;
        return Ok(SecretKey::from_bytes(&bytes));
    }
    let key = SecretKey::generate();
    write_key(service, &user, &key.to_bytes())?;
    Ok(key)
}

// MARK: Peers and names (SQL)

fn peers_of(conn: &Db) -> Result<Vec<(String, String, i64)>, CoreError> {
    if !enabled(conn)? {
        return Ok(vec![]);
    }
    conn.execute_batch(NET_SQL)?;
    let mut statement = conn.prepare("SELECT device, name, paired_at FROM obsync_peer ORDER BY paired_at, device")?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

/// Turns sync on as `device`, or continues a store from another PC as `device` (see `rebind`).
fn adopt(conn: &Db, device: &str) -> Result<(), CoreError> {
    if enabled(conn)? {
        super::rebind(conn, device)?
    } else {
        super::enable(conn, device)?
    }
    conn.execute_batch(NET_SQL)?;
    Ok(())
}

fn add_peer(conn: &Db, device: &str, name: &str) -> Result<(), CoreError> {
    conn.execute(
        "INSERT OR REPLACE INTO obsync_peer (device, name, paired_at) VALUES (?1, ?2, ?3)",
        rusqlite::params![device, name, unix() as i64],
    )?;
    Ok(())
}

/// A name from a peer: shown in the UI, so no control characters and not long.
fn clean_name(name: &str) -> String {
    let name: String = name.chars().filter(|c| !c.is_control()).take(64).collect();
    if name.trim().is_empty() { "Unnamed device".into() } else { name.trim().into() }
}

pub fn default_name() -> String {
    ["COMPUTERNAME", "HOSTNAME"]
        .iter()
        .find_map(|k| std::env::var(k).ok().filter(|v| !v.is_empty()))
        .unwrap_or_else(|| "This device".into())
}

pub fn own_name(conn: &Db) -> String {
    conn.query_row("SELECT name FROM obsync_name", [], |r| r.get(0)).unwrap_or_else(|_| default_name())
}

/// The relay set for this store (None: n0's) and whether it syncs only on the local network.
pub fn settings(conn: &Db) -> (Option<String>, bool) {
    let get = |k: &str| {
        conn.query_row("SELECT value FROM obsync_setting WHERE key = ?1", [k], |r| r.get::<_, String>(0)).ok()
    };
    (get("relay"), get("local_only").as_deref() == Some("1"))
}

pub(crate) const SETTING_SQL: &str =
    "CREATE TABLE IF NOT EXISTS obsync_setting (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;";

/// Sets the relay (None or "" for n0's) and local-only mode; takes effect the next time sync starts.
pub fn set_settings(conn: &Db, relay: Option<&str>, local_only: bool) -> Result<(), CoreError> {
    let relay = relay.map(str::trim).filter(|r| !r.is_empty());
    if let Some(url) = relay {
        url.parse::<RelayUrl>().map_err(|e| net(format!("Bad relay address: {e}")))?;
    }
    // Its own table, not NET_SQL: settings can be made before sync is turned on.
    conn.execute_batch(SETTING_SQL)?;
    conn.execute("DELETE FROM obsync_setting WHERE key IN ('relay', 'local_only')", [])?;
    if let Some(url) = relay {
        conn.execute("INSERT INTO obsync_setting VALUES ('relay', ?1)", [url])?;
    }
    if local_only {
        conn.execute("INSERT INTO obsync_setting VALUES ('local_only', '1')", [])?;
    }
    Ok(())
}

fn set_name(conn: &Db, name: &str) -> Result<(), CoreError> {
    conn.execute_batch(NET_SQL)?;
    conn.execute("DELETE FROM obsync_name", [])?;
    conn.execute("INSERT INTO obsync_name VALUES (?1)", [clean_name(name)])?;
    Ok(())
}

// MARK: Wire

async fn write_frame<W: AsyncWrite + Unpin>(w: &mut W, body: &[u8]) -> Result<(), CoreError> {
    // shortcut: one message per change set, so a store whose changes pass MAX_MESSAGE cannot sync. Batches would need
    // a cut that keeps parents with children (`apply` removes orphans but keeps their stamps).
    if body.len() > MAX_MESSAGE {
        return Err(net(format!(
            "This store's changes ({} MB) are more than sync can send at once ({} MB).",
            body.len() / 1_000_000,
            MAX_MESSAGE / 1_000_000
        )));
    }
    w.write_all(&(body.len() as u32).to_be_bytes()).await.map_err(net)?;
    w.write_all(body).await.map_err(net)
}

async fn read_frame<R: AsyncRead + Unpin>(r: &mut R, max: usize) -> Result<Vec<u8>, CoreError> {
    let mut head = [0u8; 4];
    r.read_exact(&mut head).await.map_err(net)?;
    let len = u32::from_be_bytes(head) as usize;
    if len > max {
        return Err(net(format!("The other device sent a message of {len} bytes; the limit is {max}.")));
    }
    // Grows as the bytes arrive: a length alone must not make this PC reserve it.
    let mut body = Vec::with_capacity(len.min(1024 * 1024));
    let got = r.take(len as u64).read_to_end(&mut body).await.map_err(net)?;
    if got != len {
        return Err(net("The other device stopped in the middle of a message."));
    }
    Ok(body)
}

/// One sync exchange. `first` is the peer's first frame when the caller already had to read it (acceptor).
async fn session<R: AsyncRead + Unpin, W: AsyncWrite + Unpin>(
    store: &ProjectStore,
    r: &mut R,
    w: &mut W,
    first: Option<Vec<u8>>,
) -> Result<(), CoreError> {
    // SQLite calls block (and may wait on a busy database for seconds); `block_in_place` lets the network tasks on this
    // worker move elsewhere meanwhile, so one slow apply cannot stall every connection.
    write_frame(w, &tokio::task::block_in_place(|| exchange::hello(store))?).await?;
    let first = match first {
        Some(frame) => frame,
        None => read_frame(r, MAX_MESSAGE).await?,
    };
    let theirs = exchange::check_hello(&first)?;
    let mine = tokio::task::block_in_place(|| exchange::changes_for(store, &theirs))?;
    // Both directions at once: a big change set each way would otherwise fill the stream windows and wait on each other.
    let (sent, got) = tokio::join!(write_frame(w, mine.as_bytes()), read_frame(r, MAX_MESSAGE));
    sent?;
    tokio::task::block_in_place(|| exchange::apply(store, got?))?; // validates every row; bad ones land in its `failed` list
    write_frame(w, &tokio::task::block_in_place(|| exchange::done(store))?).await?;
    exchange::check_done(&read_frame(r, MAX_MESSAGE).await?)
}

// MARK: Pairing code

struct Code {
    id: EndpointId,
    secret: [u8; 16],
    expires: u64,
}

fn encode_code(id: &EndpointId, secret: &[u8; 16], expires: u64) -> String {
    format!("ob1-{}{}{expires:016x}", hex(id.as_bytes()), hex(secret))
}

fn decode_code(text: &str) -> Result<Code, CoreError> {
    let bad = || net("That is not an OpenBoard pairing code.");
    let bytes =
        unhex(text.trim().strip_prefix("ob1-").ok_or_else(bad)?).filter(|b| b.len() == 32 + 16 + 8).ok_or_else(bad)?;
    let id = EndpointId::from_bytes(bytes[..32].try_into().map_err(|_| bad())?).map_err(|_| bad())?;
    Ok(Code {
        id,
        secret: bytes[32..48].try_into().map_err(|_| bad())?,
        expires: u64::from_be_bytes(bytes[48..].try_into().map_err(|_| bad())?),
    })
}

#[derive(Serialize, Deserialize)]
struct PairRequest {
    secret: String,
    name: String,
}

#[derive(Serialize, Deserialize)]
struct PairReply {
    name: String,
}

// MARK: Service

#[derive(Debug)]
struct Allow(Arc<RwLock<HashSet<EndpointId>>>);

impl EndpointHooks for Allow {
    async fn after_handshake<'a>(&'a self, conn: &'a Connection) -> AfterHandshakeOutcome {
        if conn.alpn() == PAIR_ALPN || self.0.read().is_ok_and(|set| set.contains(&conn.remote_id())) {
            AfterHandshakeOutcome::Accept
        } else {
            AfterHandshakeOutcome::Reject { error_code: 403u32.into(), reason: b"not paired".to_vec() }
        }
    }
}

#[derive(Default)]
struct PeerState {
    online: bool,
    last_sync: Option<u64>,
    last_error: Option<String>,
    fails: u32,
    retry_at: Option<Instant>,
}

struct Shared {
    ep: Endpoint,
    store: Arc<ProjectStore>,
    path: String,
    name: String,
    #[cfg_attr(not(feature = "sync-http-client"), allow(dead_code))]
    service: String,
    device: String,
    allowed: Arc<RwLock<HashSet<EndpointId>>>,
    codes: Mutex<Vec<([u8; 16], u64)>>,
    state: Mutex<BTreeMap<String, PeerState>>,
    paired: AtomicUsize,
    wake: tokio::sync::Notify,
    /// Peers this service is dialing right now (see `serve`).
    dialing: Mutex<HashSet<EndpointId>>,
    /// Set by `SyncService::close`: work in progress ends and new work is refused.
    closing: tokio::sync::watch::Sender<bool>,
    /// Held (shared) by every piece of work that may write the store; `close` takes it alone to wait them out.
    writes: tokio::sync::RwLock<()>,
}

impl std::fmt::Debug for Shared {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("Shared")
    }
}

/// How to start a service. `SyncService::start` fills it from the OS and the environment.
pub struct Options {
    pub name: String,
    pub key: SecretKey,
    /// A relay of your own instead of n0's (`OPENBOARD_SYNC_RELAY`, `--relay`).
    pub relay: Option<String>,
    /// Tests: no relay and no DNS; peers are found only through this shared address book.
    pub lookup: Option<MemoryLookup>,
    /// Sync on start, on local changes and every minute. Off for one-shot commands.
    pub background: bool,
    /// The credential store entry the HTTP server sign-in is kept under (`KEY_SERVICE`; tests use their own).
    pub service: String,
}

impl Shared {
    async fn bind(store: Arc<ProjectStore>, path: &str, o: &Options) -> Result<(Arc<Self>, Router), CoreError> {
        let device = o.key.public().to_string();
        let (allowed, (stored_relay, local_only)) = {
            let conn = store.connection();
            if enabled(&conn)? {
                adopt(&conn, &device)?; // a copied store becomes this PC's, keeping its cells
            }
            let allowed = peers_of(&conn)?.iter().filter_map(|p| p.0.parse().ok()).collect::<HashSet<EndpointId>>();
            (allowed, settings(&conn))
        };
        let allowed = Arc::new(RwLock::new(allowed));
        let mut builder = match &o.lookup {
            Some(book) => {
                Endpoint::builder(presets::Minimal).relay_mode(RelayMode::Disabled).address_lookup(book.clone())
            }
            // No relay and no DNS: peers are found by mDNS on this network and reached directly.
            None if local_only => Endpoint::builder(presets::Minimal)
                .relay_mode(RelayMode::Disabled)
                .address_lookup(iroh_mdns_address_lookup::MdnsAddressLookup::builder()),
            None => Endpoint::builder(presets::N0),
        };
        if let (Some(url), None, false) = (o.relay.as_ref().or(stored_relay.as_ref()), &o.lookup, local_only) {
            let url: RelayUrl = url.parse().map_err(|e| net(format!("Bad relay address: {e}")))?;
            builder = builder.relay_mode(RelayMode::custom([url]));
        }
        // Segmentation offload batches several packets into one UDP send. On this Windows 11 build (26300) the
        // batches are sometimes lost on loopback and a multi-packet message then stalls until the connection times
        // out; sync messages are small, so the saving is not worth it.
        let ep = builder
            .transport_config(QuicTransportConfig::builder().enable_segmentation_offload(false).build())
            .secret_key(o.key.clone())
            .hooks(Allow(allowed.clone()))
            .bind()
            .await
            .map_err(|e| net(format!("Could not start sync networking: {e}")))?;
        if let Some(book) = &o.lookup {
            let port = ep.bound_sockets().iter().find(|s| s.is_ipv4()).map(|s| s.port());
            if let Some(port) = port {
                book.set_endpoint_info(EndpointAddr::from(ep.id()).with_ip_addr(([127, 0, 0, 1], port).into()));
            }
        }
        let sh = Arc::new(Self {
            ep: ep.clone(),
            store,
            path: path.to_string(),
            name: o.name.clone(),
            service: o.service.clone(),
            device,
            allowed,
            codes: Mutex::default(),
            state: Mutex::default(),
            paired: AtomicUsize::new(0),
            wake: tokio::sync::Notify::new(),
            dialing: Mutex::default(),
            closing: tokio::sync::watch::Sender::new(false),
            writes: tokio::sync::RwLock::new(()),
        });
        let router = Router::builder(ep)
            .accept(SYNC_ALPN, SyncHandler(sh.clone()))
            .accept(PAIR_ALPN, PairHandler(sh.clone()))
            .spawn();
        Ok((sh, router))
    }

    fn peers(&self) -> Result<Vec<(String, String, i64)>, CoreError> {
        peers_of(&self.store.connection())
    }

    /// Runs `work` (anything that may write the store) unless the service is closed, and cuts it short when `close`
    /// is called meanwhile. Without this a pair finishing after "Turn off" would turn sync back on (`adopt`).
    async fn guarded<T>(&self, work: impl Future<Output = Result<T, CoreError>>) -> Result<T, CoreError> {
        let _open = self.writes.read().await;
        let mut closing = self.closing.subscribe();
        tokio::select! {
            biased;
            _ = closing.wait_for(|closed| *closed) => Err(net("Sync was stopped.")),
            result = work => result,
        }
    }

    fn record(&self, device: &str, result: &Result<(), CoreError>) {
        let mut state = self.state.lock().unwrap_or_else(|e| e.into_inner());
        let peer = state.entry(device.to_string()).or_default();
        peer.online = result.is_ok();
        match result {
            Ok(()) => {
                peer.last_sync = Some(unix());
                (peer.last_error, peer.fails, peer.retry_at) = (None, 0, None);
            }
            Err(e) => {
                peer.last_error = Some(e.to_string());
                peer.fails += 1;
                let wait = (5u64 << peer.fails.min(6)).min(300);
                peer.retry_at = Some(Instant::now() + Duration::from_secs(wait));
            }
        }
    }

    fn due(&self, device: &str) -> bool {
        let state = self.state.lock().unwrap_or_else(|e| e.into_inner());
        state.get(device).and_then(|p| p.retry_at).is_none_or(|at| at <= Instant::now())
    }

    /// A failed peer whose backoff is over.
    fn retry_due(&self) -> bool {
        let state = self.state.lock().unwrap_or_else(|e| e.into_inner());
        state.values().any(|p| p.retry_at.is_some_and(|at| at <= Instant::now()))
    }

    fn allow(&self, id: EndpointId, yes: bool) {
        if let Ok(mut set) = self.allowed.write() {
            if yes {
                set.insert(id)
            } else {
                set.remove(&id)
            };
        }
    }

    /// Dials a paired peer and runs one session.
    async fn sync_with(&self, id: EndpointId) -> Result<(), CoreError> {
        if !self.dialing.lock().unwrap_or_else(|e| e.into_inner()).insert(id) {
            return Ok(()); // already in a session with it
        }
        let result = self.guarded(self.dial(id)).await;
        self.dialing.lock().unwrap_or_else(|e| e.into_inner()).remove(&id);
        result
    }

    async fn dial(&self, id: EndpointId) -> Result<(), CoreError> {
        let conn = tokio::time::timeout(CONNECT_TIMEOUT, self.ep.connect(id, SYNC_ALPN))
            .await
            .map_err(|_| net("Could not reach the other device (timed out)."))?
            .map_err(|e| net(format!("Could not reach the other device: {e}")))?;
        let (mut send, mut recv) = conn.open_bi().await.map_err(net)?;
        tokio::time::timeout(SESSION_TIMEOUT, session(&self.store, &mut recv, &mut send, None))
            .await
            .map_err(|_| net("The sync took too long."))??;
        let _ = send.finish();
        let _ = tokio::time::timeout(Duration::from_secs(5), conn.closed()).await; // the acceptor closes
        Ok(())
    }

    /// Syncs with every paired peer (those in backoff only when `force`).
    async fn round(&self, force: bool) -> Vec<(String, Result<(), CoreError>)> {
        let mut out = vec![];
        for (device, _, _) in self.peers().unwrap_or_default() {
            if !force && !self.due(&device) {
                continue;
            }
            let result = match device.parse::<EndpointId>() {
                Ok(id) => self.sync_with(id).await,
                Err(e) => Err(net(e)),
            };
            self.record(&device, &result);
            out.push((device, result));
        }
        out.extend(self.sync_server(force).await);
        out
    }

    /// Syncs with the HTTP server, if one is set and signed in (in backoff only when `force`). Keyed by its address.
    #[cfg(feature = "sync-http-client")]
    async fn sync_server(&self, force: bool) -> Option<(String, Result<(), CoreError>)> {
        let server = super::client::configured(&self.store, &self.service).unwrap_or_default()?;
        if !force && !self.due(&server.url) {
            return None;
        }
        // The request and the SQLite work block, like the iroh session's.
        let result =
            self.guarded(async { tokio::task::block_in_place(|| super::client::sync(&self.store, &server)) }).await;
        self.record(&server.url, &result);
        Some((server.url, result))
    }

    #[cfg(not(feature = "sync-http-client"))]
    async fn sync_server(&self, _force: bool) -> Option<(String, Result<(), CoreError>)> {
        None
    }

    fn take_code(&self, secret: &[u8]) -> bool {
        let mut codes = self.codes.lock().unwrap_or_else(|e| e.into_inner());
        let now = unix();
        codes.retain(|c| c.1 > now);
        let mut hit = None;
        for (i, c) in codes.iter().enumerate() {
            if same(&c.0, secret) {
                hit = Some(i);
            }
        }
        hit.map(|i| codes.remove(i)).is_some()
    }

    fn new_code(&self, ttl: u64) -> String {
        let secret: [u8; 16] = SecretKey::generate().to_bytes()[..16].try_into().expect("16 of 32 bytes"); // OS random
        let expires = unix() + ttl;
        self.codes.lock().unwrap_or_else(|e| e.into_inner()).push((secret, expires));
        encode_code(&self.ep.id(), &secret, expires)
    }

    /// Dials the PC that showed a code, trying again for up to `CONNECT_TIMEOUT`: a code used within seconds of being
    /// shown finds no address yet ("No addressing information available"), because A is still publishing it.
    async fn dial_for_pairing(&self, id: EndpointId) -> Result<Connection, CoreError> {
        let deadline = tokio::time::Instant::now() + CONNECT_TIMEOUT;
        loop {
            let left = deadline.saturating_duration_since(tokio::time::Instant::now());
            let error = match tokio::time::timeout(left, self.ep.connect(id, PAIR_ALPN)).await {
                Ok(Ok(conn)) => return Ok(conn),
                Ok(Err(e)) => net(format!("Could not reach the other PC: {e}")),
                Err(_) => net("Could not reach the other PC (timed out). Is OpenBoard running there?"),
            };
            if tokio::time::Instant::now() + PAIR_RETRY >= deadline {
                return Err(error);
            }
            tokio::time::sleep(PAIR_RETRY).await;
        }
    }

    /// B's side of pairing: dial A, prove the secret, store each other.
    async fn pair_with(&self, id: EndpointId, secret: &[u8; 16]) -> Result<String, CoreError> {
        let refused = || net("The other PC refused the code. It may be wrong, expired or already used.");
        let conn = self.dial_for_pairing(id).await?;
        let (mut send, mut recv) = conn.open_bi().await.map_err(net)?;
        let request = PairRequest { secret: hex(secret), name: self.name.clone() };
        write_frame(&mut send, &serde_json::to_vec(&request).map_err(net)?).await.map_err(|_| refused())?;
        let reply = tokio::time::timeout(Duration::from_secs(10), read_frame(&mut recv, MAX_PAIR_MESSAGE))
            .await
            .map_err(|_| refused())?
            .map_err(|_| refused())?;
        let name = clean_name(&parse::<PairReply>(&reply)?.name);
        {
            let conn = self.store.connection();
            adopt(&conn, &self.device)?;
            add_peer(&conn, &id.to_string(), &name)?;
        }
        self.allow(id, true);
        conn.close(0u32.into(), b"paired");
        self.wake.notify_one();
        Ok(name)
    }
}

#[derive(Debug, Clone)]
struct PairHandler(Arc<Shared>);

impl PairHandler {
    async fn pair(&self, conn: &Connection) -> Result<(), CoreError> {
        let (mut send, mut recv) = conn.accept_bi().await.map_err(net)?;
        let request: PairRequest = parse(
            &tokio::time::timeout(Duration::from_secs(10), read_frame(&mut recv, MAX_PAIR_MESSAGE))
                .await
                .map_err(net)??,
        )?;
        let secret = unhex(&request.secret).unwrap_or_default();
        if !self.0.take_code(&secret) {
            conn.close(403u32.into(), b"refused");
            return Err(net("A pairing attempt with a wrong, expired or used code was refused."));
        }
        let sh = &self.0;
        {
            let db = sh.store.connection();
            adopt(&db, &sh.device)?;
            add_peer(&db, &conn.remote_id().to_string(), &clean_name(&request.name))?;
        }
        sh.allow(conn.remote_id(), true);
        write_frame(&mut send, &serde_json::to_vec(&PairReply { name: sh.name.clone() }).map_err(net)?).await?;
        let _ = send.finish();
        let _ = tokio::time::timeout(Duration::from_secs(5), send.stopped()).await;
        sh.paired.fetch_add(1, Ordering::SeqCst);
        sh.wake.notify_one();
        conn.close(0u32.into(), b"paired");
        Ok(())
    }
}

impl ProtocolHandler for PairHandler {
    async fn accept(&self, conn: Connection) -> Result<(), AcceptError> {
        // Refusals are expected traffic, not a failure of the handler.
        let _ = self.0.guarded(self.pair(&conn)).await;
        Ok(())
    }
}

#[derive(Debug, Clone)]
struct SyncHandler(Arc<Shared>);

impl SyncHandler {
    async fn serve(&self, conn: &Connection) -> Result<(), CoreError> {
        let sh = &self.0;
        let peer = conn.remote_id();
        if !sh.allowed.read().is_ok_and(|set| set.contains(&peer)) {
            return Err(net("not paired")); // the hook already refused; this is the second lock on the door
        }
        let (mut send, mut recv) = conn.accept_bi().await.map_err(net)?;
        let first = read_frame(&mut recv, MAX_MESSAGE).await?;
        if parse::<Head>(&first).is_ok_and(|h| h.unpair == Some(true)) {
            sh.allow(peer, false);
            sh.state.lock().unwrap_or_else(|e| e.into_inner()).remove(&peer.to_string());
            sh.store.connection().execute("DELETE FROM obsync_peer WHERE device = ?1", [peer.to_string()])?;
            conn.close(0u32.into(), b"unpaired");
            return Ok(());
        }
        let result = session(&sh.store, &mut recv, &mut send, Some(first)).await;
        sh.record(&peer.to_string(), &result);
        result?;
        let _ = send.finish();
        let _ = tokio::time::timeout(Duration::from_secs(5), send.stopped()).await;
        conn.close(0u32.into(), b"done");
        Ok(())
    }
}

impl ProtocolHandler for SyncHandler {
    async fn accept(&self, conn: Connection) -> Result<(), AcceptError> {
        let _ = self.0.guarded(self.serve(&conn)).await; // recorded in the peer's state
        Ok(())
    }
}

/// Syncs when the store changes (another connection committed) and every minute, with backoff on failure.
async fn background(sh: Arc<Shared>) {
    let poller = Db::open(&sh.path).ok();
    let version =
        |db: &Option<Db>| db.as_ref().and_then(|c| c.query_row("PRAGMA data_version", [], |r| r.get::<_, i64>(0)).ok());
    let mut last = Instant::now();
    let mut seen = version(&poller);
    sh.round(false).await;
    let mut tick = tokio::time::interval(POLL);
    loop {
        tokio::select! { _ = tick.tick() => {}, () = sh.wake.notified() => {} }
        let now = version(&poller);
        // The version is read before the round: what the round itself writes (a pull) starts one more round, which
        // finds nothing to apply and writes nothing, so it settles.
        if now != seen || last.elapsed() >= FULL_ROUND || sh.retry_due() {
            seen = now;
            last = Instant::now();
            sh.round(false).await;
        }
    }
}

pub struct SyncService {
    sh: Arc<Shared>,
    rt: tokio::runtime::Handle,
    stop: Option<tokio::sync::oneshot::Sender<()>>,
    thread: Option<std::thread::JoinHandle<()>>,
}

impl SyncService {
    /// Starts sync for the store at `store_path`: key from the OS credential store, relay from `OPENBOARD_SYNC_RELAY`.
    pub fn start(store_path: &str, device_name: &str) -> Result<Self, CoreError> {
        Self::start_as(KEY_SERVICE, store_path, device_name)
    }

    /// `start` with the key kept under `service` (tests use their own, never the real one).
    pub fn start_as(service: &str, store_path: &str, device_name: &str) -> Result<Self, CoreError> {
        // Test hook: with OPENBOARD_SYNC_LOCAL set there is no relay and no DNS; services in this process find each
        // other (SyncCheck pairs two stores offline this way).
        static LOCAL: std::sync::OnceLock<MemoryLookup> = std::sync::OnceLock::new();
        let local = std::env::var_os("OPENBOARD_SYNC_LOCAL").is_some();
        Self::start_with(
            store_path,
            Options {
                name: device_name.to_string(),
                key: load_key(service, store_path)?,
                relay: std::env::var("OPENBOARD_SYNC_RELAY").ok().filter(|v| !v.is_empty()),
                lookup: local.then(|| LOCAL.get_or_init(MemoryLookup::new).clone()),
                background: true,
                service: service.to_string(),
            },
        )
    }

    pub fn start_with(store_path: &str, o: Options) -> Result<Self, CoreError> {
        let store = ProjectStore::open(store_path.to_string())?;
        let path = store_path.to_string();
        let (ready, started) = std::sync::mpsc::channel();
        let (stop, stopped) = tokio::sync::oneshot::channel::<()>();
        // The runtime lives on its own thread so callers (a UI thread, the CLI) never run inside it.
        let thread = std::thread::Builder::new().name("openboard-sync".into()).spawn(move || {
            let rt = match tokio::runtime::Builder::new_multi_thread().worker_threads(4).enable_all().build() {
                Ok(rt) => rt,
                Err(e) => return drop(ready.send(Err(net(e)))),
            };
            rt.block_on(async {
                match Shared::bind(store, &path, &o).await {
                    Err(e) => drop(ready.send(Err(e))),
                    Ok((sh, router)) => {
                        drop(ready.send(Ok((sh.clone(), tokio::runtime::Handle::current()))));
                        if o.background {
                            tokio::spawn(background(sh));
                        }
                        let _ = stopped.await; // a dropped sender also stops us
                        let _ = router.shutdown().await;
                    }
                }
            });
            rt.shutdown_timeout(Duration::from_secs(2));
        })?;
        let (sh, rt) = started.recv().map_err(|_| net("Sync stopped while starting."))??;
        Ok(Self { sh, rt, stop: Some(stop), thread: Some(thread) })
    }

    /// This PC's id for the store (the key's EndpointId).
    pub fn device(&self) -> &str {
        &self.sh.device
    }

    /// JSON: device id, name, every paired peer with name, online, last sync time (unix seconds) and last error, and the
    /// HTTP server (`null`, or url with the same three fields).
    pub fn status(&self) -> String {
        let state = self.sh.state.lock().unwrap_or_else(|e| e.into_inner());
        let peers: Vec<_> = self
            .sh
            .peers()
            .unwrap_or_default()
            .into_iter()
            .map(|(device, name, paired_at)| {
                let p = state.get(&device);
                json!({ "device": device, "name": name, "paired_at": paired_at,
                    "online": p.is_some_and(|p| p.online), "last_sync": p.and_then(|p| p.last_sync),
                    "last_error": p.and_then(|p| p.last_error.clone()) })
            })
            .collect();
        let server = server_json(&self.sh.store.connection(), &state);
        json!({ "device": self.sh.device, "name": self.sh.name, "peers": peers, "server": server }).to_string()
    }

    /// A pairing code for another PC to use within 10 minutes, once. Needs the service running (it listens).
    pub fn pair_code(&self) -> String {
        self.sh.new_code(CODE_TTL)
    }

    /// Completed pairings where this PC showed the code (the CLI waits on it).
    pub fn pairings(&self) -> usize {
        self.sh.paired.load(Ordering::SeqCst)
    }

    /// Pairs with the PC that showed `code`; returns its name.
    pub fn pair(&self, code: &str) -> Result<String, CoreError> {
        let code = decode_code(code)?;
        if code.expires <= unix() {
            return Err(net("That pairing code has expired. Ask for a new one."));
        }
        self.rt.block_on(self.sh.guarded(self.sh.pair_with(code.id, &code.secret)))
    }

    /// Removes the peer here and tells it, if it can be reached (best effort).
    pub fn unpair(&self, device: &str) -> Result<(), CoreError> {
        let id: EndpointId = device.parse().map_err(|_| net("Not a device id."))?;
        let sh = &self.sh;
        let told = async {
            let conn = tokio::time::timeout(Duration::from_secs(5), sh.ep.connect(id, SYNC_ALPN)).await.ok()?.ok()?;
            let (mut send, _recv) = conn.open_bi().await.ok()?;
            write_frame(&mut send, br#"{"unpair":true}"#).await.ok()?;
            send.finish().ok()?;
            tokio::time::timeout(Duration::from_secs(3), send.stopped()).await.ok()?.ok()?;
            Some(())
        };
        self.rt.block_on(sh.guarded(async {
            let _ = told.await; // the notice goes out before the door closes on this peer
            sh.allow(id, false);
            sh.state.lock().unwrap_or_else(|e| e.into_inner()).remove(device);
            sh.store.connection().execute("DELETE FROM obsync_peer WHERE device = ?1", [device])?;
            Ok(())
        }))
    }

    /// Syncs with every paired peer now, backoff or not. One entry per peer.
    pub fn sync_now(&self) -> Vec<(String, Result<(), CoreError>)> {
        self.rt.block_on(self.sh.round(true))
    }

    /// Ends pairs and syncs in progress and refuses new ones. When it returns this service writes nothing more to the
    /// store, even while other callers still hold it (it stays alive until they let go). Do not call from a UI thread.
    pub fn close(&self) {
        self.sh.closing.send_replace(true);
        drop(self.rt.block_on(self.sh.writes.write()));
    }

    /// Stops listening and closes connections (about 2 s). Do not call from a UI thread.
    pub fn stop(self) {}
}

impl Drop for SyncService {
    fn drop(&mut self) {
        self.stop.take();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

// MARK: Store-level operations (the CLI and the app's FFI share these)

/// Turns sync on for the store (making this PC's key on first use) and names this device. Returns (device, name).
pub fn enable_store(
    store: &ProjectStore,
    service: &str,
    store_path: &str,
    name: Option<&str>,
) -> Result<(String, String), CoreError> {
    let device = load_key(service, store_path)?.public().to_string();
    let conn = store.connection();
    adopt(&conn, &device)?;
    if let Some(name) = name {
        set_name(&conn, name)?;
    }
    Ok((device, own_name(&conn)))
}

pub fn is_enabled(store: &ProjectStore) -> Result<bool, CoreError> {
    enabled(&store.connection())
}

pub fn stored_name(store: &ProjectStore) -> String {
    own_name(&store.connection())
}

/// When a pairing code stops working (unix seconds).
pub fn code_expires(code: &str) -> Result<u64, CoreError> {
    Ok(decode_code(code)?.expires)
}

/// Whether sync is on, this PC's id and name, and the paired devices. With the service running the peers carry
/// online, last sync and last error; without it they are read from the store and those are empty.
pub fn status_json(store: &ProjectStore, service: Option<&SyncService>) -> Result<String, CoreError> {
    let conn = store.connection();
    let mut server = server_json(&conn, &BTreeMap::new());
    let peers: serde_json::Value = match service {
        Some(s) => {
            let status = serde_json::from_str::<serde_json::Value>(&s.status()).map_err(net)?;
            server = status["server"].clone();
            status["peers"].clone()
        }
        None => peers_of(&conn)?
            .into_iter()
            .map(|(device, name, paired_at)| {
                json!({ "device": device, "name": name, "paired_at": paired_at,
                "online": false, "last_sync": null, "last_error": null })
            })
            .collect(),
    };
    let (relay, local_only) = settings(&conn);
    Ok(json!({ "enabled": enabled(&conn)?, "running": service.is_some(), "device": own_device(&conn)?,
        "name": own_name(&conn), "relay": relay, "local_only": local_only, "peers": peers, "server": server })
    .to_string())
}

// MARK: Command line

const USAGE: &str = "usage: openboard sync <command> [--relay URL]
  status               this device, its id and its paired devices (no network)
  enable [--name N]    turn sync on for this store and name this device
  pair-code            print a pairing code and wait (10 minutes) for another PC to use it
  pair <code>          pair with the PC that printed the code
  peers                paired devices (JSON)
  unpair <device>      forget a paired device (and tell it, if it is reachable)
  run --once           sync with every reachable paired device, then exit (1 if none was reached)
  serve                stay online and sync until Ctrl+C (an always-on peer: run it on a PC that stays up)
  relay <URL|default>  use your own relay for this store, or n0's again
  local-only <on|off>  find paired PCs only on this network (mDNS), with no relay
Do not run pair-code, pair, run or serve for a store while the OpenBoard app is running it (one key, two services).
Relays: n0's by default; `relay`, --relay URL or OPENBOARD_SYNC_RELAY for your own. Settings apply at the next start.";

#[cfg(feature = "sync-http-client")]
fn usage() -> String {
    format!("{USAGE}\n{}", super::client::USAGE)
}

#[cfg(not(feature = "sync-http-client"))]
fn usage() -> String {
    USAGE.to_string()
}

fn flag(args: &mut Vec<String>, name: &str) -> Option<String> {
    let at = args.iter().position(|a| a == name)?;
    args.remove(at);
    (at < args.len()).then(|| args.remove(at))
}

/// `openboard sync ...`; returns the exit status.
pub fn cli(store_path: &str, mut args: Vec<String>) -> i32 {
    let fail = |m: &dyn Display| {
        eprintln!("openboard: {m}");
        1
    };
    let relay =
        flag(&mut args, "--relay").or_else(|| std::env::var("OPENBOARD_SYNC_RELAY").ok().filter(|v| !v.is_empty()));
    let name = flag(&mut args, "--name");
    let once = args.iter().any(|a| a == "--once");
    let words: Vec<&str> = args.iter().map(String::as_str).filter(|a| *a != "--once").collect();
    let (Some(&command), rest) = (words.first(), words.get(1..).unwrap_or_default()) else {
        println!("{}", usage());
        return 0;
    };
    let store = match ProjectStore::open(store_path.to_string()) {
        Ok(store) => store,
        Err(e) => return fail(&e),
    };
    let stored_name = || own_name(&store.connection());
    let start = |background: bool| -> Result<SyncService, CoreError> {
        SyncService::start_with(
            store_path,
            Options {
                name: stored_name(),
                key: load_key(KEY_SERVICE, store_path)?,
                relay: relay.clone(),
                lookup: None,
                background,
                service: KEY_SERVICE.to_string(),
            },
        )
    };
    let result: Result<i32, CoreError> = (|| match (command, rest) {
        ("help" | "--help" | "-h", _) => {
            println!("{}", usage());
            Ok(0)
        }
        ("status", []) => {
            let conn = store.connection();
            let on = enabled(&conn)?;
            let (relay, local_only) = settings(&conn);
            let status = json!({ "enabled": on, "device": own_device(&conn)?, "name": own_name(&conn),
                "relay": relay, "local_only": local_only, "peers": peers_json(&conn)? });
            println!("{}", serde_json::to_string_pretty(&status).map_err(net)?);
            Ok(0)
        }
        ("enable", []) => {
            let (device, name) = enable_store(&store, KEY_SERVICE, store_path, name.as_deref())?;
            println!("{}", json!({ "enabled": true, "device": device, "name": name }));
            Ok(0)
        }
        ("relay", [url]) => {
            let conn = store.connection();
            let url = (*url != "default").then_some(*url);
            set_settings(&conn, url, settings(&conn).1)?;
            println!("Relay: {}", url.unwrap_or("n0's"));
            Ok(0)
        }
        ("local-only", [on @ ("on" | "off")]) => {
            let conn = store.connection();
            set_settings(&conn, settings(&conn).0.as_deref(), *on == "on")?;
            println!("Local network only: {on}");
            Ok(0)
        }
        ("peers", []) => {
            println!("{}", serde_json::to_string_pretty(&peers_json(&store.connection())?).map_err(net)?);
            Ok(0)
        }
        ("pair-code", []) => {
            let service = start(false)?;
            let code = service.pair_code();
            println!(
                "{code}\nOn the other PC run: openboard sync pair {code}\nWaiting up to 10 minutes (Ctrl+C to cancel)..."
            );
            let until = Instant::now() + Duration::from_secs(CODE_TTL);
            while service.pairings() == 0 && Instant::now() < until {
                std::thread::sleep(Duration::from_millis(200));
            }
            if service.pairings() == 0 {
                return Err(net("The code expired before it was used."));
            }
            println!("Paired.\n{}", service.status());
            Ok(0)
        }
        ("pair", [code]) => {
            let service = start(false)?;
            let peer = service.pair(code)?;
            println!("Paired with {peer}.");
            Ok(0)
        }
        ("unpair", [device]) => {
            start(false)?.unpair(device)?;
            println!("Unpaired {device}.");
            Ok(0)
        }
        ("run", []) if once => {
            let service = start(false)?;
            let results = service.sync_now();
            let reached = results.iter().filter(|r| r.1.is_ok()).count();
            let report: Vec<_> = results
                .iter()
                .map(|(d, r)| json!({ "device": d, "synced": r.is_ok(), "error": r.as_ref().err().map(ToString::to_string) }))
                .collect();
            println!("{}", serde_json::to_string_pretty(&report).map_err(net)?);
            Ok(i32::from(reached == 0))
        }
        ("serve", []) => {
            let service = start(true)?;
            println!("Serving as {}. Ctrl+C to stop.", service.device());
            let rt = tokio::runtime::Builder::new_current_thread().enable_all().build()?;
            rt.block_on(tokio::signal::ctrl_c())?;
            Ok(0)
        }
        #[cfg(feature = "sync-http-client")]
        ("server", rest) => super::client::cli(&store, KEY_SERVICE, rest),
        _ => {
            eprintln!("{}", usage());
            Ok(1)
        }
    })();
    result.unwrap_or_else(|e| fail(&e))
}

/// The configured HTTP server (url, online, last sync, last error), or null. Reads the store only, no credentials.
#[cfg(feature = "sync-http-client")]
fn server_json(conn: &Db, state: &BTreeMap<String, PeerState>) -> serde_json::Value {
    let Some(url) = super::client::server_url(conn) else { return serde_json::Value::Null };
    let p = state.get(&url);
    json!({ "url": url, "online": p.is_some_and(|p| p.online), "last_sync": p.and_then(|p| p.last_sync),
        "last_error": p.and_then(|p| p.last_error.clone()) })
}

#[cfg(not(feature = "sync-http-client"))]
fn server_json(_: &Db, _: &BTreeMap<String, PeerState>) -> serde_json::Value {
    serde_json::Value::Null
}

fn peers_json(conn: &Db) -> Result<serde_json::Value, CoreError> {
    Ok(peers_of(conn)?
        .into_iter()
        .map(|(device, name, paired_at)| json!({ "device": device, "name": name, "paired_at": paired_at }))
        .collect())
}

#[cfg(test)]
mod tests;
