//! Local-only shared-hosting scale check. Uses temporary stores supplied by the caller.
#[cfg(feature = "sync-http")]
fn main() {
    use openboard_core::{ProjectStore, TaskItem};
    use openboard_sync::SyncStore as _;
    use openboard_sync::http::{self as sync_http, Request, Response};
    use std::io::{Read, Write};
    use std::net::TcpStream;
    use std::time::Instant;

    openboard_sync::register();
    openboard_sync::register();
    let args: Vec<String> = std::env::args().collect();
    assert_eq!(args.len(), 4, "usage: php_scale_check <127.0.0.1:port> <client-store> <server-store>");
    let address = &args[1];
    assert!(address.starts_with("127.0.0.1:"), "this check only connects to loopback");
    let secret = std::env::var("OPENBOARD_SETUP_SECRET").expect("set a temporary setup secret");
    let client = ProjectStore::open(args[2].clone()).unwrap();
    let mut requests = 0usize;
    let mut sent = 0usize;
    let mut received = 0usize;
    let mut send = |request: Request| -> Response {
        let mut stream = TcpStream::connect(address).expect("connect to local PHP server");
        stream.set_read_timeout(Some(std::time::Duration::from_secs(60))).unwrap();
        let bearer =
            request.bearer.as_ref().map_or_else(String::new, |token| format!("Authorization: Bearer {token}\r\n"));
        let head = format!(
            "{} {} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nContent-Type: application/json\r\n{}Content-Length: {}\r\n\r\n",
            request.method,
            request.path,
            bearer,
            request.body.len()
        );
        let mut encoded = head.into_bytes();
        encoded.extend_from_slice(request.body.as_bytes());
        stream.write_all(&encoded).unwrap();
        let mut bytes = Vec::new();
        if let Err(error) = stream.read_to_end(&mut bytes) {
            assert!(!bytes.is_empty(), "{} returned no response: {error}", request.path);
            eprintln!("{} connection ended after {} bytes: {error}", request.path, bytes.len());
        }
        let raw = String::from_utf8(bytes).unwrap();
        let (head, body) = raw.split_once("\r\n\r\n").expect("HTTP response");
        let status = head.lines().next().unwrap().split_whitespace().nth(1).unwrap().parse().unwrap();
        requests += 1;
        sent += request.body.len();
        received += body.len();
        Response { status, body: body.into() }
    };
    let claim = send(Request {
        method: "POST".into(),
        path: "/v1/claim".into(),
        bearer: None,
        body: serde_json::json!({"secret":secret,"device":"scale-client","name":"Scale check"}).to_string(),
        client: None,
    });
    assert_eq!(claim.status, 200, "claim failed");
    let value: serde_json::Value = serde_json::from_str(&claim.body).unwrap();
    let token = value["token"].as_str().unwrap();
    let started = Instant::now();
    let note = "Lorem ipsum dolor sit amet, consectetur adipiscing elit. ".repeat(36);
    let big = "x".repeat(200 * 1024);
    for p in 0..5 {
        let project = client.create_project(format!("Project {p}")).unwrap();
        let lanes = client.lanes(project.id.clone()).unwrap();
        for n in 0..1000 {
            let task = client.create_task(lanes[n % lanes.len()].id.clone(), format!("Task {p}-{n}"), false).unwrap();
            let notes = if p == 0 && n < 20 { big.clone() } else { format!("{note} {n}") };
            let task = client.update_task(TaskItem { notes, ..task }).unwrap();
            client.update_task(TaskItem { title: format!("Task {p}-{n} edited"), ..task }).unwrap();
        }
    }
    client.sync_enable("scale-client".into()).unwrap();
    println!("Prepared 5,000 tasks in {:.1?}", started.elapsed());
    let synced = Instant::now();
    sync_http::client_sync(&client, "php-local", token, |request| Ok(send(request))).unwrap();
    let server = ProjectStore::open(args[3].clone()).unwrap();
    let mut found = std::collections::BTreeSet::new();
    for project in server.projects(false).unwrap() {
        for task in server.tasks(project.id).unwrap() {
            let parts = task.title.strip_prefix("Task ").and_then(|s| s.strip_suffix(" edited")).unwrap();
            let (p, n) = parts.split_once('-').unwrap();
            let p: usize = p.parse().unwrap();
            let n: usize = n.parse().unwrap();
            assert!(p < 5 && n < 1000 && found.insert((p, n)), "unexpected or duplicate task");
            assert_eq!(project.name, format!("Project {p}"), "project for task {p}-{n}");
            let expected = if p == 0 && n < 20 { big.clone() } else { format!("{note} {n}") };
            assert_eq!(task.notes, expected, "notes for task {p}-{n}");
        }
    }
    assert_eq!(found.len(), 5000);
    println!(
        "PASS PHP 5,000-task first sync: {requests} requests, {:.1} MB sent, {:.1} MB received, {:.1?}",
        sent as f64 / 1e6,
        received as f64 / 1e6,
        synced.elapsed()
    );
}
#[cfg(not(feature = "sync-http"))]
fn main() {
    eprintln!("Build with --features sync-http");
    std::process::exit(2);
}
