//! The client against a real local HTTP listener that wraps `http::handle` (test code only: no server is shipped).
//! The credential store entries use a service name of their own, so a real OpenBoard identity is never touched.

#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::io::{BufRead, BufReader, Read, Write};
use std::net::{SocketAddr, TcpListener, TcpStream};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread::JoinHandle;

use super::client::{self, configured, devices, forget, login, remove, rotate, server_url};
use super::http::{Request, handle, set_setup_secret, totp};
use super::net::{forget_key, unix};
use super::tests::{Cleanup, dump, peer, tick};
use openboard_core::ProjectStore;

pub(super) const SERVICE: &str = "OpenBoard sync (client unit test)";
pub(super) const SECRET: &str = "correct horse battery staple";

/// Forgets what a test put in the credential store, when the test ends (also when it fails).
pub(super) struct Credentials(pub(super) String);

impl Drop for Credentials {
    fn drop(&mut self) {
        let _ = forget_key(SERVICE, &self.0); // the server sign-in and the iroh key
    }
}

/// `handle` behind a TCP port on 127.0.0.1, one connection at a time.
pub(super) struct Listener {
    pub(super) addr: SocketAddr,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Listener {
    pub(super) fn url(&self) -> String {
        format!("http://{}", self.addr)
    }
}

impl Drop for Listener {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::SeqCst);
        let _ = TcpStream::connect(self.addr); // wakes `accept`
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

pub(super) fn serve_on(store: Arc<ProjectStore>, addr: &str) -> Listener {
    serve_under(store, addr, "")
}

/// Like `serve_on`, for a server hosted in a subfolder: only paths under `prefix` are answered (404 otherwise).
fn serve_under(store: Arc<ProjectStore>, addr: &str, prefix: &'static str) -> Listener {
    let listener = TcpListener::bind(addr).unwrap();
    let addr = listener.local_addr().unwrap();
    let stop = Arc::new(AtomicBool::new(false));
    let flag = stop.clone();
    let thread = std::thread::spawn(move || {
        for stream in listener.incoming() {
            if flag.load(Ordering::SeqCst) {
                return;
            }
            if let Ok(stream) = stream {
                answer(stream, &store, prefix);
            }
        }
    });
    Listener { addr, stop, thread: Some(thread) }
}

pub(super) fn serve(store: Arc<ProjectStore>) -> Listener {
    serve_on(store, "127.0.0.1:0")
}

fn answer(stream: TcpStream, store: &ProjectStore, prefix: &str) {
    let mut reader = BufReader::new(stream.try_clone().unwrap());
    let mut line = String::new();
    if reader.read_line(&mut line).unwrap_or(0) == 0 {
        return;
    }
    let mut parts = line.split_whitespace();
    let (method, path) = (parts.next().unwrap().to_string(), parts.next().unwrap().to_string());
    let (mut length, mut bearer) = (0, None);
    loop {
        line.clear();
        reader.read_line(&mut line).unwrap();
        if line.trim().is_empty() {
            break;
        }
        let lower = line.to_ascii_lowercase();
        if let Some(n) = lower.strip_prefix("content-length:") {
            length = n.trim().parse().unwrap();
        } else if lower.starts_with("authorization: bearer ") {
            bearer = Some(line["authorization: bearer ".len()..].trim().to_string());
        }
    }
    let mut body = vec![0; length];
    reader.read_exact(&mut body).unwrap();
    let reply = match path.strip_prefix(prefix) {
        Some(path) => handle(
            store,
            unix(),
            &Request { method, path: path.into(), bearer, body: String::from_utf8(body).unwrap(), client: None },
        ),
        None => super::http::Response { status: 404, body: "{}".into() },
    };
    let mut stream = stream;
    let _ = write!(
        stream,
        "HTTP/1.1 {} X\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
        reply.status,
        reply.body.len(),
        reply.body
    );
}

/// A server store with its setup secret, listening.
pub(super) fn server() -> (Arc<ProjectStore>, Cleanup, Listener) {
    let (s, files) = peer("s");
    set_setup_secret(&s, SECRET).unwrap();
    let listener = serve(s.clone());
    (s, files, listener)
}

fn seed(s: &ProjectStore) -> Vec<u8> {
    let text: String =
        s.connection().query_row("SELECT v FROM obsync_http_state WHERE k = 'seed'", [], |r| r.get(0)).unwrap();
    data_encoding::BASE32_NOPAD.decode(text.as_bytes()).unwrap()
}

fn client_store(id: &str) -> (Arc<ProjectStore>, Cleanup, Credentials) {
    let (s, files) = peer(id);
    let credentials = Credentials(s.path().to_string());
    (s, files, credentials)
}

#[test]
fn a_server_address_with_a_path_reaches_that_folder() {
    let (s, _fs) = peer("s");
    set_setup_secret(&s, SECRET).unwrap();
    let l = serve_under(s, "127.0.0.1:0", "/openboard");
    let (a, _fa, _ca) = client_store("a");
    assert!(client::claim(&a, SERVICE, &l.url(), SECRET).is_err(), "the site root has no server");
    client::claim(&a, SERVICE, &format!("{}/openboard/", l.url()), SECRET).unwrap();
    assert_eq!(server_url(&a.connection()).unwrap(), format!("{}/openboard", l.url()));
    assert!(devices(&a, SERVICE).is_ok(), "later calls keep the folder");
}

#[test]
fn claiming_shows_the_code_and_keeps_the_token_and_seed_in_the_credential_store_only() {
    let (s, _fs, l) = server();
    let (a, _fa, _ca) = client_store("a");
    assert!(client::claim(&a, SERVICE, &format!("{}/", l.url()), "x".repeat(30).as_str()).is_err(), "wrong secret");
    assert!(configured(&a, SERVICE).unwrap().is_none());
    let shown = client::claim(&a, SERVICE, &format!("{}/", l.url()), SECRET).unwrap();
    assert_eq!(shown["code"], totp(&seed(&s), unix() / 30));
    assert!(shown["seconds_left"].as_u64().unwrap() <= 30);
    assert!(shown["otpauth"].as_str().unwrap().starts_with("otpauth://totp/"));
    assert_eq!(client::code(&a, SERVICE).unwrap()["code"], shown["code"]);

    // Read back from the credential store; the address is in the store, the token and the seed are not.
    let server = configured(&a, SERVICE).unwrap().unwrap();
    assert_eq!(server.url, l.url(), "the trailing slash is dropped");
    assert_eq!(server_url(&a.connection()).as_deref(), Some(l.url().as_str()));
    assert_eq!(server.token.len(), 43);
    devices(&a, SERVICE).unwrap();
    let link = shown["otpauth"].as_str().unwrap();
    let secret = link.split(['?', '&']).find_map(|p| p.strip_prefix("secret=")).unwrap();
    a.connection().execute_batch("PRAGMA wal_checkpoint(TRUNCATE)").unwrap();
    let file = std::fs::read(a.path()).unwrap();
    for needle in [server.token.as_str(), secret] {
        assert!(!file.windows(needle.len()).any(|w| w == needle.as_bytes()), "{needle} is in the SQLite file");
    }
    // The server is claimed: its setup secret no longer works for another PC.
    let (b, _fb, _cb) = client_store("b");
    assert!(client::claim(&b, SERVICE, &l.url(), SECRET).is_err());
    // Plain http is only for this PC.
    assert!(client::claim(&b, SERVICE, "http://example.com", SECRET).is_err());
}

#[test]
fn another_pc_signs_in_with_a_code_from_the_seed_and_a_wrong_code_is_refused() {
    let (s, _fs, l) = server();
    let (a, _fa, _ca) = client_store("a");
    let (b, _fb, _cb) = client_store("b");
    client::claim(&a, SERVICE, &l.url(), SECRET).unwrap();
    let err = login(&b, SERVICE, &l.url(), "000000").unwrap_err().to_string();
    assert!(!err.is_empty() && configured(&b, SERVICE).unwrap().is_none(), "{err}");
    assert!(client::code(&b, SERVICE).is_err(), "only the claiming PC has the code");
    // The sign-in code, computed from the seed as an authenticator app would.
    let code = totp(&seed(&s), unix() / 30);
    login(&b, SERVICE, &l.url(), &format!(" {code} ")).unwrap();
    assert!(configured(&b, SERVICE).unwrap().is_some());
    assert!(client::code(&b, SERVICE).is_err());
    let listed = devices(&a, SERVICE).unwrap();
    assert_eq!(listed["devices"].as_array().unwrap().len(), 2, "{listed}");
    assert!(listed["devices"].as_array().unwrap().iter().all(|d| d["kind"] == "desktop"), "{listed}");
    // The same code is refused a second time.
    let (c, _fc, _cc) = client_store("c");
    assert!(login(&c, SERVICE, &l.url(), &code).is_err());
}

#[test]
fn two_clients_and_the_server_converge_over_http() {
    let (s, _fs, l) = server();
    let (a, _fa, _ca) = client_store("a");
    let (b, _fb, _cb) = client_store("b");
    client::claim(&a, SERVICE, &l.url(), SECRET).unwrap();
    login(&b, SERVICE, &l.url(), &totp(&seed(&s), unix() / 30)).unwrap();
    let p = a.create_project("From a".into()).unwrap();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    a.create_task(lane, "task from a".into(), false).unwrap();
    tick();
    let q = b.create_project("From b".into()).unwrap();
    let lane = b.lanes(q.id.clone()).unwrap()[0].id.clone();
    b.create_task(lane, "task from b".into(), false).unwrap();
    for c in [&a, &b, &a] {
        client::sync(c, &configured(c, SERVICE).unwrap().unwrap()).unwrap();
    }
    assert_eq!(dump(&a), dump(&s));
    assert_eq!(dump(&b), dump(&s));
    assert!(dump(&s).iter().any(|l| l.contains("task from a")) && dump(&s).iter().any(|l| l.contains("task from b")));
}

#[test]
fn a_signed_out_device_is_told_and_forgetting_signs_the_pc_out() {
    let (s, _fs, l) = server();
    let (a, _fa, _ca) = client_store("a");
    let (b, _fb, _cb) = client_store("b");
    client::claim(&a, SERVICE, &l.url(), SECRET).unwrap();
    login(&b, SERVICE, &l.url(), &totp(&seed(&s), unix() / 30)).unwrap();
    let server_b = configured(&b, SERVICE).unwrap().unwrap();
    client::sync(&b, &server_b).unwrap();

    remove(&a, SERVICE, "b").unwrap();
    let err = client::sync(&b, &server_b).unwrap_err().to_string();
    assert!(err.contains("unpaired"), "{err}");
    assert!(remove(&a, SERVICE, "b").is_err(), "already signed out");
    // The token is still kept: the person decides. Forgetting drops it, the address and the seed.
    assert!(configured(&b, SERVICE).unwrap().is_some());
    forget(&b, SERVICE).unwrap();
    assert!(configured(&b, SERVICE).unwrap().is_none() && server_url(&b.connection()).is_none());

    // A garbled token is a 401 too.
    let mut bad = configured(&a, SERVICE).unwrap().unwrap();
    bad.token = "nope".into();
    assert!(client::sync(&a, &bad).unwrap_err().to_string().contains("Sign in again"));

    // Rotating gives a new code and keeps this PC signed in; forgetting leaves the server's device list.
    let before = client::code(&a, SERVICE).unwrap();
    let after = rotate(&a, SERVICE).unwrap();
    assert_ne!(before["otpauth"], after["otpauth"]);
    assert_eq!(after["code"], totp(&seed(&s), unix() / 30));
    client::sync(&a, &configured(&a, SERVICE).unwrap().unwrap()).unwrap();
    forget(&a, SERVICE).unwrap();
    assert!(client::code(&a, SERVICE).is_err(), "the seed is gone with it");
    let err = devices(&a, SERVICE).unwrap_err().to_string();
    assert!(err.contains("not signed in"), "{err}");
}

#[test]
fn an_unreachable_server_is_an_error_and_forgetting_it_still_works() {
    let (_s, _fs, l) = server();
    let (a, _fa, _ca) = client_store("a");
    client::claim(&a, SERVICE, &l.url(), SECRET).unwrap();
    drop(l);
    let err = client::sync(&a, &configured(&a, SERVICE).unwrap().unwrap()).unwrap_err().to_string();
    assert!(err.contains("Could not reach the server"), "{err}");
    forget(&a, SERVICE).unwrap();
    assert!(configured(&a, SERVICE).unwrap().is_none());
}
