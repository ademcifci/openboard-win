//! Native HTTP transport for the shared sync handler.

#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::collections::HashMap;
use std::net::SocketAddr;
use std::path::{Component, Path, PathBuf};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use axum::Router;
use axum::body::{Body, to_bytes};
use axum::extract::{
    ConnectInfo, State, WebSocketUpgrade,
    ws::{Message, WebSocket},
};
use axum::http::{Request as HttpRequest, Response as HttpResponse, StatusCode, header};
use axum::response::IntoResponse;
use axum::routing::{any, get, post};

use super::http::{self, Request};
use openboard_core::{CoreError, ProjectStore};

const MAX_BODY: usize = 8 << 20;
const DEFAULT_BIND: &str = "127.0.0.1:8787";

fn json_response(status: StatusCode, body: String) -> HttpResponse<Body> {
    HttpResponse::builder()
        .status(status)
        .header(header::CONTENT_TYPE, "application/json; charset=utf-8")
        .header(header::CACHE_CONTROL, "no-store")
        .header(header::X_CONTENT_TYPE_OPTIONS, "nosniff")
        .body(Body::from(body))
        .expect("the fixed headers are valid")
}

async fn handle(State(state): State<ServerState>, request: HttpRequest<Body>) -> HttpResponse<Body> {
    if !request.uri().path().starts_with("/v1/") && request.uri().path() != "/v1" {
        return static_file(state.web_root.clone(), request).await;
    }
    let store = state.store;
    // Wrong sign-in codes are counted per client address. This server only listens on loopback, so in practice a reverse
    // proxy is the peer: then its own X-Forwarded-For entry (the last one, added by the proxy we trust) names the client.
    let peer = request.extensions().get::<ConnectInfo<SocketAddr>>().map(|info| info.0.ip());
    let forwarded = request
        .headers()
        .get_all("x-forwarded-for")
        .iter()
        .next_back()
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.rsplit(',').next())
        .map(|value| value.trim().to_string());
    let client = match (peer, forwarded) {
        (Some(peer), Some(forwarded)) if peer.is_loopback() => Some(forwarded),
        (Some(peer), _) => Some(peer.to_string()),
        _ => None,
    };
    let (parts, body) = request.into_parts();
    let bytes = match to_bytes(body, MAX_BODY).await {
        Ok(bytes) => bytes,
        Err(_) => {
            return json_response(
                StatusCode::PAYLOAD_TOO_LARGE,
                r#"{"error":{"code":"too_large","message":"Request body is too large."}}"#.into(),
            );
        }
    };
    let body = match String::from_utf8(bytes.to_vec()) {
        Ok(body) => body,
        Err(_) => {
            return json_response(
                StatusCode::BAD_REQUEST,
                r#"{"error":{"code":"bad_request","message":"Request body must be UTF-8."}}"#.into(),
            );
        }
    };
    let bearer = parts.headers.get(header::AUTHORIZATION).and_then(|value| value.to_str().ok()).and_then(|value| {
        let (scheme, token) = value.split_once(' ')?;
        scheme.eq_ignore_ascii_case("bearer").then(|| token.to_string())
    });
    let request =
        Request { method: parts.method.to_string(), path: parts.uri.path().to_string(), bearer, body, client };
    let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |duration| duration.as_secs());
    match tokio::task::spawn_blocking(move || http::handle(&store, now, &request)).await {
        Ok(response) => json_response(
            StatusCode::from_u16(response.status).unwrap_or(StatusCode::INTERNAL_SERVER_ERROR),
            response.body,
        ),
        Err(_) => json_response(
            StatusCode::INTERNAL_SERVER_ERROR,
            r#"{"error":{"code":"server","message":"The server could not process the request."}}"#.into(),
        ),
    }
}

/// Sent with every page and file. `web/shared-hosting/apache.htaccess.example` carries the same headers for a PHP
/// host; a test keeps the two equal. Styles allow inline attributes (the page colours chips with them); scripts do not.
pub(crate) const CSP: &str = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; worker-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
const SECURITY_HEADERS: [(&str, &str); 3] = [
    ("X-Frame-Options", "DENY"),
    ("Referrer-Policy", "no-referrer"),
    ("Permissions-Policy", "camera=(), microphone=(), geolocation=()"),
];

async fn static_file(root: Option<PathBuf>, request: HttpRequest<Body>) -> HttpResponse<Body> {
    let not_found = || {
        json_response(
            StatusCode::NOT_FOUND,
            r#"{"error":{"code":"not_found","message":"There is nothing at that address."}}"#.into(),
        )
    };
    if request.method() != axum::http::Method::GET {
        return not_found();
    }
    let Some(root) = root else {
        return not_found();
    };
    let path = request.uri().path().trim_start_matches('/');
    let path = if path.is_empty() { "index.html" } else { path };
    let relative = Path::new(path).to_path_buf();
    if relative.components().any(|part| !matches!(part, Component::Normal(_))) || path.contains('\\') {
        return not_found();
    }
    let mime = match relative.extension().and_then(|ext| ext.to_str()) {
        Some("html") => "text/html; charset=utf-8",
        Some("js" | "mjs") => "text/javascript; charset=utf-8",
        Some("css") => "text/css; charset=utf-8",
        Some("wasm") => "application/wasm",
        Some("json") => "application/json",
        Some("svg") => "image/svg+xml",
        Some("png") => "image/png",
        Some("ico") => "image/x-icon",
        Some("woff2") => "font/woff2",
        _ => return not_found(),
    };
    let file = tokio::task::spawn_blocking(move || {
        let resolved = root.join(&relative).canonicalize().ok()?;
        if !resolved.starts_with(&root) || !resolved.is_file() {
            return None;
        }
        std::fs::read(resolved).ok()
    })
    .await
    .ok()
    .flatten();
    match file {
        Some(bytes) => {
            let mut response = HttpResponse::builder()
                .status(StatusCode::OK)
                .header(header::CONTENT_TYPE, mime)
                .header(header::X_CONTENT_TYPE_OPTIONS, "nosniff")
                .header(header::CONTENT_SECURITY_POLICY, CSP)
                .header(header::CACHE_CONTROL, "no-cache");
            for (name, value) in SECURITY_HEADERS {
                response = response.header(name, value);
            }
            response.body(Body::from(bytes)).expect("fixed headers")
        }
        None => not_found(),
    }
}

#[derive(Clone)]
struct ServerState {
    store: Arc<ProjectStore>,
    tickets: Arc<Mutex<HashMap<String, (Instant, String)>>>,
    web_root: Option<PathBuf>,
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |duration| duration.as_secs())
}

fn bearer(headers: &axum::http::HeaderMap) -> Option<String> {
    let (scheme, token) = headers.get(header::AUTHORIZATION)?.to_str().ok()?.split_once(' ')?;
    scheme.eq_ignore_ascii_case("bearer").then(|| token.to_string())
}

fn authorized(store: &ProjectStore, token: &str) -> bool {
    let request = Request {
        method: "GET".into(),
        path: "/v1/devices".into(),
        bearer: Some(token.into()),
        body: String::new(),
        client: None,
    };
    http::handle(store, now(), &request).status == 200
}

async fn ticket(State(state): State<ServerState>, headers: axum::http::HeaderMap) -> HttpResponse<Body> {
    let Some(token) = bearer(&headers) else {
        return json_response(
            StatusCode::UNAUTHORIZED,
            r#"{"error":{"code":"unauthorized","message":"Sign in again."}}"#.into(),
        );
    };
    let store = state.store.clone();
    let check = token.clone();
    if !tokio::task::spawn_blocking(move || authorized(&store, &check)).await.unwrap_or(false) {
        return json_response(
            StatusCode::UNAUTHORIZED,
            r#"{"error":{"code":"unauthorized","message":"Sign in again."}}"#.into(),
        );
    }
    let mut tickets = state.tickets.lock().expect("ticket lock");
    tickets.retain(|_, (expires, _)| *expires > Instant::now());
    if tickets.len() >= 1024 {
        return json_response(
            StatusCode::TOO_MANY_REQUESTS,
            r#"{"error":{"code":"busy","message":"Too many pending tickets."}}"#.into(),
        );
    }
    let value = format!("{}{}", uuid::Uuid::new_v4().simple(), uuid::Uuid::new_v4().simple());
    tickets.insert(value.clone(), (Instant::now() + Duration::from_secs(60), token));
    json_response(StatusCode::OK, serde_json::json!({ "ticket": value }).to_string())
}

async fn changed(
    State(state): State<ServerState>,
    uri: axum::http::Uri,
    ws: WebSocketUpgrade,
) -> axum::response::Response {
    let ticket = uri.query().and_then(|query| query.strip_prefix("ticket="));
    let entry = ticket.and_then(|ticket| state.tickets.lock().expect("ticket lock").remove(ticket));
    let Some((_expires, token)) = entry.filter(|(expires, _)| *expires > Instant::now()) else {
        return json_response(
            StatusCode::UNAUTHORIZED,
            r#"{"error":{"code":"unauthorized","message":"Sign in again."}}"#.into(),
        )
        .into_response();
    };
    let store = state.store.clone();
    let check = token.clone();
    if !tokio::task::spawn_blocking(move || authorized(&store, &check)).await.unwrap_or(false) {
        return json_response(
            StatusCode::UNAUTHORIZED,
            r#"{"error":{"code":"unauthorized","message":"Sign in again."}}"#.into(),
        )
        .into_response();
    }
    ws.on_upgrade(move |socket| watch(socket, state.store, token)).into_response()
}

async fn watch(mut socket: WebSocket, store: Arc<ProjectStore>, token: String) {
    let mut previous = None;
    let mut interval = tokio::time::interval(Duration::from_secs(2));
    loop {
        tokio::select! {
            _ = interval.tick() => {
                let store = store.clone();
                let token = token.clone();
                let state = tokio::task::spawn_blocking(move || {
                    if !authorized(&store, &token) { return None; }
                    let conn = store.connection();
                    conn.query_row("SELECT epoch, counter FROM obsync_relay_clock", [], |r| Ok((r.get::<_, String>(0)?, r.get::<_, i64>(1)?))).ok()
                }).await.ok().flatten();
                let Some(clock) = state else { break; };
                // The first notice prompts a catch-up after the clock is sampled, closing
                // the gap between the client's last sync and the WebSocket upgrade.
                if previous.as_ref().is_none_or(|old| old != &clock)
                    && socket.send(Message::Text(r#"{"changed":true}"#.into())).await.is_err() { break; }
                previous = Some(clock);
            }
            message = socket.recv() => if !matches!(message, Some(Ok(_))) { break; }
        }
    }
}

fn router(store: Arc<ProjectStore>, web_root: Option<PathBuf>) -> Router {
    let state = ServerState { store, tickets: Arc::new(Mutex::new(HashMap::new())), web_root };
    Router::new()
        .route("/v1/ticket", post(ticket))
        .route("/v1/changed", get(changed))
        .fallback(any(handle))
        .with_state(state)
}

async fn run(store: Arc<ProjectStore>, bind: SocketAddr, web_root: Option<PathBuf>) -> Result<(), CoreError> {
    let listener = tokio::net::TcpListener::bind(bind)
        .await
        .map_err(|e| crate::invalid(format!("Could not listen on {bind}: {e}")))?;
    let address =
        listener.local_addr().map_err(|e| crate::invalid(format!("Could not read the listening address: {e}")))?;
    eprintln!("openboard: sync server listening on http://{address}");
    axum::serve(listener, router(store, web_root).into_make_service_with_connect_info::<SocketAddr>())
        .with_graceful_shutdown(async {
            let _ = tokio::signal::ctrl_c().await;
        })
        .await
        .map_err(|e| crate::invalid(format!("The sync server stopped: {e}")))
}

pub(crate) fn cli(store_path: &str, args: Vec<String>) -> i32 {
    let result = || -> Result<(), CoreError> {
        let mut bind = DEFAULT_BIND.to_string();
        let mut web_root = None;
        let mut iroh = false;
        let mut args = args.into_iter();
        while let Some(flag) = args.next() {
            match flag.as_str() {
                "--bind" => bind = args.next().ok_or_else(|| crate::invalid("--bind requires an address."))?,
                "--web-root" => {
                    web_root = Some(args.next().ok_or_else(|| crate::invalid("--web-root requires a directory."))?)
                }
                "--iroh" => iroh = true,
                _ => {
                    return Err(crate::invalid(
                        "Usage: openboard [--store <path>] serve [--bind 127.0.0.1:8787] [--web-root <directory>] [--iroh]",
                    ));
                }
            }
        }
        let bind: SocketAddr =
            bind.parse().map_err(|_| crate::invalid("The bind address must be an IP address and port."))?;
        if !bind.ip().is_loopback() {
            return Err(crate::invalid(
                "The HTTP server binds to loopback; use an HTTPS reverse proxy for remote access.",
            ));
        }
        #[cfg(not(feature = "serve-iroh"))]
        if iroh {
            return Err(crate::invalid("This build has no desktop-peer support; build with the serve-iroh feature."));
        }
        let store = ProjectStore::open(store_path.to_string())?;
        let secret = std::env::var("OPENBOARD_SETUP_SECRET").ok().filter(|value| !value.is_empty());
        let web_root = web_root
            .map(|path| -> Result<PathBuf, CoreError> {
                let root = Path::new(&path)
                    .canonicalize()
                    .map_err(|e| crate::invalid(format!("Cannot open web root: {e}")))?;
                if !root.is_dir() {
                    return Err(crate::invalid("The web root must be a directory."));
                }
                let database = Path::new(store_path)
                    .canonicalize()
                    .map_err(|e| crate::invalid(format!("Cannot resolve the store path: {e}")))?;
                if database.starts_with(&root) {
                    return Err(crate::invalid("Keep the store and its backups outside the web root."));
                }
                Ok(root)
            })
            .transpose()?;
        http::prepare_server(&store, secret)?;
        #[cfg(feature = "serve-iroh")]
        let _iroh_service = if iroh {
            let service = super::net::SyncService::start(store_path, "OpenBoard server")?;
            eprintln!("openboard: desktop pairing code (valid once for 10 minutes): {}", service.pair_code());
            Some(service)
        } else {
            None
        };
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .enable_all()
            .build()
            .map_err(|e| crate::invalid(format!("Could not start the server runtime: {e}")))?;
        runtime.block_on(run(store, bind, web_root))
    };
    match result() {
        Ok(()) => 0,
        Err(error) => {
            eprintln!("openboard: {error}");
            1
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tokio::io::{AsyncReadExt, AsyncWriteExt};

    async fn request(addr: SocketAddr, method: &str, path: &str, bearer: Option<&str>, body: &str) -> (u16, String) {
        let response = raw_request(addr, method, path, bearer, body).await;
        let status = response.lines().next().unwrap().split_whitespace().nth(1).unwrap().parse().unwrap();
        (status, response.split_once("\r\n\r\n").unwrap().1.to_string())
    }

    async fn raw_request(addr: SocketAddr, method: &str, path: &str, bearer: Option<&str>, body: &str) -> String {
        let mut stream = tokio::net::TcpStream::connect(addr).await.unwrap();
        let authorization = bearer.map_or_else(String::new, |token| format!("Authorization: Bearer {token}\r\n"));
        let request = format!(
            "{method} {path} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n{authorization}Content-Length: {}\r\n\r\n{body}",
            body.len()
        );
        stream.write_all(request.as_bytes()).await.unwrap();
        let mut response = Vec::new();
        stream.read_to_end(&mut response).await.unwrap();
        String::from_utf8(response).unwrap()
    }

    #[tokio::test]
    async fn listener_uses_the_real_claim_and_token_checks() {
        let (store, _files) = super::super::tests::peer("listener");
        http::set_setup_secret(&store, "a sufficiently long setup secret").unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let task = tokio::spawn(async move { axum::serve(listener, router(store, None)).await.unwrap() });
        let body = r#"{"secret":"a sufficiently long setup secret","device":"pc","name":"Test PC"}"#;
        assert_eq!(request(address, "GET", "/v1/status", None, "").await, (200, r#"{"claimed":false}"#.to_string()));
        let (status, response) = request(address, "POST", "/v1/claim", None, body).await;
        assert_eq!(status, 200, "{response}");
        let token =
            serde_json::from_str::<serde_json::Value>(&response).unwrap()["token"].as_str().unwrap().to_string();
        assert_eq!(request(address, "GET", "/v1/status", None, "").await, (200, r#"{"claimed":true}"#.to_string()));
        assert_eq!(request(address, "GET", "/v1/devices", None, "").await.0, 401);
        assert_eq!(request(address, "GET", "/v1/devices", Some(&token), "").await.0, 200);
        assert_eq!(request(address, "POST", "/v1/claim", None, body).await.0, 403);
        task.abort();
    }

    #[tokio::test]
    async fn websocket_tickets_are_single_use_and_revocation_closes_the_socket() {
        use futures_util::StreamExt;
        let (store, _files) = super::super::tests::peer("notices");
        http::set_setup_secret(&store, "a sufficiently long setup secret").unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let serving_store = store.clone();
        let task = tokio::spawn(async move { axum::serve(listener, router(serving_store, None)).await.unwrap() });
        let body = r#"{"secret":"a sufficiently long setup secret","device":"pc","name":"Test PC"}"#;
        let (_, response) = request(address, "POST", "/v1/claim", None, body).await;
        let token =
            serde_json::from_str::<serde_json::Value>(&response).unwrap()["token"].as_str().unwrap().to_string();
        assert_eq!(request(address, "POST", "/v1/ticket", None, "").await.0, 401);
        let (status, response) = request(address, "POST", "/v1/ticket", Some(&token), "").await;
        assert_eq!(status, 200);
        let ticket =
            serde_json::from_str::<serde_json::Value>(&response).unwrap()["ticket"].as_str().unwrap().to_string();
        let url = format!("ws://{address}/v1/changed?ticket={ticket}");
        let (mut socket, _) = tokio_tungstenite::connect_async(&url).await.unwrap();
        let message = tokio::time::timeout(Duration::from_secs(3), socket.next()).await.unwrap().unwrap().unwrap();
        assert_eq!(message.to_text().unwrap(), r#"{"changed":true}"#);
        assert!(tokio_tungstenite::connect_async(&url).await.is_err());
        tokio::time::sleep(Duration::from_millis(250)).await;
        store.create_project("A new project".into()).unwrap();
        let message = tokio::time::timeout(Duration::from_secs(5), socket.next()).await.unwrap().unwrap().unwrap();
        assert_eq!(message.to_text().unwrap(), r#"{"changed":true}"#);
        assert_eq!(request(address, "DELETE", "/v1/devices/pc", Some(&token), "").await.0, 200);
        let closed = tokio::time::timeout(Duration::from_secs(5), socket.next()).await.unwrap();
        assert!(closed.is_none() || closed.unwrap().is_err());
        task.abort();
    }

    #[tokio::test]
    async fn static_files_are_confined_and_api_routes_stay_private() {
        let dir = std::env::temp_dir().join(format!("openboard-web-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir(&dir).unwrap();
        std::fs::write(dir.join("index.html"), "<h1>OpenBoard</h1>").unwrap();
        std::fs::write(dir.join("private.sqlite"), "secret").unwrap();
        let (store, _files) = super::super::tests::peer("static");
        let root = dir.canonicalize().unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let task = tokio::spawn(async move { axum::serve(listener, router(store, Some(root))).await.unwrap() });
        let (status, body) = request(address, "GET", "/", None, "").await;
        assert_eq!((status, body.as_str()), (200, "<h1>OpenBoard</h1>"));
        let page = raw_request(address, "GET", "/", None, "").await.to_lowercase();
        for header in [
            format!("content-security-policy: {}", CSP.to_lowercase()),
            "x-frame-options: deny".into(),
            "referrer-policy: no-referrer".into(),
            "x-content-type-options: nosniff".into(),
        ] {
            assert!(page.contains(&header), "missing {header}");
        }
        assert_eq!(request(address, "GET", "/private.sqlite", None, "").await.0, 404);
        assert_eq!(request(address, "GET", "/../private.sqlite", None, "").await.0, 404);
        assert_eq!(request(address, "GET", "/v1/devices", None, "").await.0, 401);
        task.abort();
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[tokio::test]
    async fn behind_a_proxy_the_forwarded_address_is_the_one_that_gets_locked() {
        let (store, _files) = super::super::tests::peer("forwarded");
        http::set_setup_secret(&store, "a sufficiently long setup secret").unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let task = tokio::spawn(async move {
            axum::serve(listener, router(store, None).into_make_service_with_connect_info::<SocketAddr>())
                .await
                .unwrap()
        });
        let claim = r#"{"secret":"a sufficiently long setup secret","device":"pc","name":"Test PC"}"#;
        assert_eq!(request(address, "POST", "/v1/claim", None, claim).await.0, 200);
        let login = |client: &'static str| async move {
            let body = r#"{"code":"000000","device":"x","name":"x"}"#;
            let mut stream = tokio::net::TcpStream::connect(address).await.unwrap();
            let text = format!(
                "POST /v1/login HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nX-Forwarded-For: {client}\r\nContent-Length: {}\r\n\r\n{body}",
                body.len()
            );
            stream.write_all(text.as_bytes()).await.unwrap();
            let mut response = Vec::new();
            stream.read_to_end(&mut response).await.unwrap();
            String::from_utf8(response).unwrap().lines().next().unwrap().split_whitespace().nth(1).unwrap().to_string()
        };
        // The last entry is the proxy's own; what a client put in front of it does not choose its bucket.
        for _ in 0..5 {
            assert_eq!(login("6.6.6.6, 203.0.113.9").await, "403");
        }
        assert_eq!(login("7.7.7.7, 203.0.113.9").await, "429", "the guesser stays locked whatever it prepends");
        assert_eq!(login("198.51.100.4").await, "403", "another client is counted on its own");
        task.abort();
    }

    #[test]
    fn the_php_host_headers_match_the_native_ones() {
        let example = include_str!("../../../web/shared-hosting/apache.htaccess.example");
        assert!(
            example.contains(&format!("Content-Security-Policy \"{CSP}\"")),
            "the example's CSP differs from serve.rs"
        );
        for (name, value) in SECURITY_HEADERS {
            assert!(example.contains(&format!("{name} \"{value}\"")), "the example lacks {name}");
        }
    }

    #[test]
    fn refuses_a_store_inside_the_web_root() {
        let dir = std::env::temp_dir().join(format!("openboard-web-store-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir(&dir).unwrap();
        let store = dir.join("store.sqlite");
        assert_ne!(cli(store.to_str().unwrap(), vec!["--web-root".into(), dir.to_str().unwrap().into()]), 0);
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[cfg(feature = "serve-iroh")]
    #[test]
    fn http_and_desktop_peers_share_the_same_server_store() {
        use super::super::net::{Options, SyncService};
        use iroh::{SecretKey, address_lookup::MemoryLookup};

        let (server, _server_files) = super::super::tests::peer("bridge-server");
        let (desktop, _desktop_files) = super::super::tests::peer("bridge-desktop");
        let (browser, _browser_files) = super::super::tests::peer("bridge-browser");
        http::set_setup_secret(&server, "a sufficiently long setup secret").unwrap();
        let lookup = MemoryLookup::new();
        let options = |name: &str| Options {
            name: name.into(),
            key: SecretKey::generate(),
            relay: None,
            lookup: Some(lookup.clone()),
            background: false,
            service: "OpenBoard bridge test".into(),
        };
        let host = SyncService::start_with(server.path(), options("Server")).unwrap();
        let peer = SyncService::start_with(desktop.path(), options("Desktop")).unwrap();
        peer.pair(&host.pair_code()).unwrap();
        let claim = Request { method: "POST".into(), path: "/v1/claim".into(), bearer: None,
            body: serde_json::json!({"secret":"a sufficiently long setup secret", "device":browser.sync_device().unwrap().unwrap(), "name":"Browser"}).to_string(), client: None };
        let response = http::handle(&server, now(), &claim);
        assert_eq!(response.status, 200);
        let token =
            serde_json::from_str::<serde_json::Value>(&response.body).unwrap()["token"].as_str().unwrap().to_string();
        browser.create_project("Browser project".into()).unwrap();
        http::client_sync(&browser, "server", &token, |request| Ok(http::handle(&server, now(), &request))).unwrap();
        let round = peer.sync_now();
        assert!(!round.is_empty() && round.iter().all(|(_, result)| result.is_ok()));
        assert!(desktop.projects(false).unwrap().iter().any(|project| project.name == "Browser project"));
        desktop.create_project("Desktop project".into()).unwrap();
        let round = peer.sync_now();
        assert!(!round.is_empty() && round.iter().all(|(_, result)| result.is_ok()));
        http::client_sync(&browser, "server", &token, |request| Ok(http::handle(&server, now(), &request))).unwrap();
        assert!(browser.projects(false).unwrap().iter().any(|project| project.name == "Desktop project"));
    }

    #[test]
    fn refuses_a_public_plain_http_bind() {
        assert_ne!(cli(":memory:", vec!["--bind".into(), "0.0.0.0:8787".into()]), 0);
    }
}
