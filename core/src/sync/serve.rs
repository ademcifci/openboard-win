//! Native HTTP transport for the shared sync handler.

use std::collections::HashMap;
use std::net::SocketAddr;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use axum::Router;
use axum::body::{Body, to_bytes};
use axum::extract::{
    State, WebSocketUpgrade,
    ws::{Message, WebSocket},
};
use axum::http::{Request as HttpRequest, Response as HttpResponse, StatusCode, header};
use axum::response::IntoResponse;
use axum::routing::{any, get, post};

use super::http::{self, Request};
use crate::{CoreError, ProjectStore};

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
    let store = state.store;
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
    let request = Request { method: parts.method.to_string(), path: parts.uri.path().to_string(), bearer, body };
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

#[derive(Clone)]
struct ServerState {
    store: Arc<ProjectStore>,
    tickets: Arc<Mutex<HashMap<String, (Instant, String)>>>,
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |duration| duration.as_secs())
}

fn bearer(headers: &axum::http::HeaderMap) -> Option<String> {
    let (scheme, token) = headers.get(header::AUTHORIZATION)?.to_str().ok()?.split_once(' ')?;
    scheme.eq_ignore_ascii_case("bearer").then(|| token.to_string())
}

fn authorized(store: &ProjectStore, token: &str) -> bool {
    let request =
        Request { method: "GET".into(), path: "/v1/devices".into(), bearer: Some(token.into()), body: String::new() };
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

fn router(store: Arc<ProjectStore>) -> Router {
    let state = ServerState { store, tickets: Arc::new(Mutex::new(HashMap::new())) };
    Router::new()
        .route("/v1/ticket", post(ticket))
        .route("/v1/changed", get(changed))
        .fallback(any(handle))
        .with_state(state)
}

async fn run(store: Arc<ProjectStore>, bind: SocketAddr) -> Result<(), CoreError> {
    let listener = tokio::net::TcpListener::bind(bind)
        .await
        .map_err(|e| CoreError::invalid(format!("Could not listen on {bind}: {e}")))?;
    let address =
        listener.local_addr().map_err(|e| CoreError::invalid(format!("Could not read the listening address: {e}")))?;
    eprintln!("openboard: sync server listening on http://{address}");
    axum::serve(listener, router(store))
        .with_graceful_shutdown(async {
            let _ = tokio::signal::ctrl_c().await;
        })
        .await
        .map_err(|e| CoreError::invalid(format!("The sync server stopped: {e}")))
}

pub(crate) fn cli(store_path: &str, args: Vec<String>) -> i32 {
    let result = || -> Result<(), CoreError> {
        let bind = match args.as_slice() {
            [] => DEFAULT_BIND,
            [flag, address] if flag == "--bind" => address,
            _ => return Err(CoreError::invalid("Usage: openboard [--store <path>] serve [--bind 127.0.0.1:8787]")),
        };
        let bind: SocketAddr =
            bind.parse().map_err(|_| CoreError::invalid("The bind address must be an IP address and port."))?;
        if !bind.ip().is_loopback() {
            return Err(CoreError::invalid(
                "The HTTP server binds to loopback; use an HTTPS reverse proxy for remote access.",
            ));
        }
        let store = ProjectStore::open(store_path.to_string())?;
        let secret = std::env::var("OPENBOARD_SETUP_SECRET").ok().filter(|value| !value.is_empty());
        http::prepare_server(&store, secret)?;
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .enable_all()
            .build()
            .map_err(|e| CoreError::invalid(format!("Could not start the server runtime: {e}")))?;
        runtime.block_on(run(store, bind))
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
        let mut stream = tokio::net::TcpStream::connect(addr).await.unwrap();
        let authorization = bearer.map_or_else(String::new, |token| format!("Authorization: Bearer {token}\r\n"));
        let request = format!(
            "{method} {path} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n{authorization}Content-Length: {}\r\n\r\n{body}",
            body.len()
        );
        stream.write_all(request.as_bytes()).await.unwrap();
        let mut response = Vec::new();
        stream.read_to_end(&mut response).await.unwrap();
        let response = String::from_utf8(response).unwrap();
        let status = response.lines().next().unwrap().split_whitespace().nth(1).unwrap().parse().unwrap();
        let body = response.split_once("\r\n\r\n").unwrap().1.to_string();
        (status, body)
    }

    #[tokio::test]
    async fn listener_uses_the_real_claim_and_token_checks() {
        let (store, _files) = super::super::tests::peer("listener");
        http::set_setup_secret(&store, "a sufficiently long setup secret").unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let task = tokio::spawn(async move { axum::serve(listener, router(store)).await.unwrap() });
        let body = r#"{"secret":"a sufficiently long setup secret","device":"pc","name":"Test PC"}"#;
        let (status, response) = request(address, "POST", "/v1/claim", None, body).await;
        assert_eq!(status, 200, "{response}");
        let token =
            serde_json::from_str::<serde_json::Value>(&response).unwrap()["token"].as_str().unwrap().to_string();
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
        let task = tokio::spawn(async move { axum::serve(listener, router(serving_store)).await.unwrap() });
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

    #[test]
    fn refuses_a_public_plain_http_bind() {
        assert_ne!(cli(":memory:", vec!["--bind".into(), "0.0.0.0:8787".into()]), 0);
    }
}
