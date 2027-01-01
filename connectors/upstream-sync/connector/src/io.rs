//! The two documented interfaces the bridge uses: the `openboard` command and the server's HTTP API.

use crate::state::State;
use serde_json::{json, Value};
use std::io::Write;
use std::process::{Command, Stdio};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

pub fn now_ms() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_millis() as i64)
}

/// Lets a test stop the run just before or after its Nth state save, command or request.
#[cfg(feature = "test-hooks")]
fn step<T>(run: impl FnOnce() -> T) -> T {
    use std::sync::atomic::{AtomicU64, Ordering};
    static STEPS: AtomicU64 = AtomicU64::new(0);
    let die = std::env::var("BRIDGE_DIE").unwrap_or_default();
    let (at, when) = die.split_once(':').unwrap_or(("0", ""));
    let here = STEPS.fetch_add(1, Ordering::SeqCst) + 1 == at.parse().unwrap_or(0);
    if here && when == "before" {
        std::process::exit(9);
    }
    let result = run();
    if here && when == "after" {
        std::process::exit(9);
    }
    result
}

#[cfg(not(feature = "test-hooks"))]
fn step<T>(run: impl FnOnce() -> T) -> T {
    run()
}

pub struct Upstream {
    exe: String,
    store: String,
}

impl Upstream {
    pub fn new(exe: String, store: String) -> Self {
        Self { exe, store }
    }

    pub fn run(&self, args: &[&str], stdin: Option<&str>) -> Result<String, String> {
        step(|| self.spawn(args, stdin))
    }

    fn spawn(&self, args: &[&str], stdin: Option<&str>) -> Result<String, String> {
        let failed = |e: std::io::Error| format!("openboard {args:?}: {e}");
        let mut child = Command::new(&self.exe)
            .args(["--store", &self.store])
            .args(args)
            .stdin(if stdin.is_some() { Stdio::piped() } else { Stdio::null() })
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .map_err(failed)?;
        let pipe = child.stdin.take();
        // Written from its own thread, so a full output pipe cannot stall the input.
        let done = std::thread::scope(|scope| {
            if let (Some(mut pipe), Some(input)) = (pipe, stdin) {
                scope.spawn(move || pipe.write_all(input.as_bytes()));
            }
            child.wait_with_output()
        })
        .map_err(failed)?;
        if !done.status.success() {
            return Err(format!("openboard {args:?}: {}", String::from_utf8_lossy(&done.stderr)));
        }
        String::from_utf8(done.stdout).map_err(|e| format!("openboard {args:?}: {e}"))
    }

    pub fn export(&self) -> Result<Value, String> {
        serde_json::from_str(&self.run(&["export"], None)?).map_err(|e| format!("openboard export: {e}"))
    }
}

pub struct Server {
    base: String,
    agent: ureq::Agent,
}

impl Server {
    /// `https`, or plain `http` to this computer only. `ca` trusts that certificate instead of the system's.
    pub fn new(base: &str, ca: Option<&str>) -> Result<Self, String> {
        let base = base.trim_end_matches('/').to_string();
        let local = ["http://localhost", "http://127.0.0.1", "http://[::1]"]
            .iter()
            .any(|p| base.strip_prefix(p).is_some_and(|rest| rest.is_empty() || rest.starts_with([':', '/'])));
        if !base.starts_with("https://") && !local {
            return Err("The server address must start with https://.".into());
        }
        let roots = match ca {
            Some(path) => {
                let pem = std::fs::read(path).map_err(|e| format!("{path}: {e}"))?;
                let cert = ureq::tls::Certificate::from_pem(&pem).map_err(|e| format!("{path}: {e}"))?;
                ureq::tls::RootCerts::new_with_certs(&[cert])
            }
            None => ureq::tls::RootCerts::PlatformVerifier,
        };
        let agent = ureq::Agent::config_builder()
            .timeout_global(Some(Duration::from_secs(60)))
            .http_status_as_error(false)
            // A redirect would carry the token wherever it points.
            .max_redirects(0)
            .max_redirects_will_error(false)
            .tls_config(ureq::tls::TlsConfig::builder().root_certs(roots).build())
            .build()
            .into();
        Ok(Self { base, agent })
    }

    pub fn post(&self, path: &str, body: &Value, token: &str) -> Result<(u16, Value), String> {
        step(|| self.request("POST", path, Some(body), token))
    }

    pub fn request(&self, method: &str, path: &str, body: Option<&Value>, token: &str) -> Result<(u16, Value), String> {
        // The person reads the sentence; the cause goes to the connector's log.
        let failed = |e: ureq::Error| {
            eprintln!("server: {e}");
            format!("Can't reach your server at {}. Nothing is lost: changes sync once it answers.", self.base)
        };
        let mut request = ureq::http::Request::builder()
            .method(method)
            .uri(format!("{}{path}", self.base))
            .header("Content-Type", "application/json")
            .header("User-Agent", "openboard-http-sync");
        if !token.is_empty() {
            request = request.header("Authorization", format!("Bearer {token}"));
        }
        let request = request
            .body(body.map_or_else(String::new, Value::to_string))
            .map_err(|e| format!("server: {e}"))?;
        let mut reply = self.agent.run(request).map_err(failed)?;
        let status = reply.status().as_u16();
        let text = reply.body_mut().with_config().limit(128 << 20).read_to_string().map_err(failed)?;
        match serde_json::from_str(&text) {
            Ok(value) => Ok((status, value)),
            // A proxy's own page, or a redirect.
            Err(_) => Ok((status, json!({ "error": text.chars().take(200).collect::<String>() }))),
        }
    }
}

/// Replaces the state file as a whole: a kill leaves the old state or the new one, never part of one.
pub fn save(path: &str, state: &State) -> Result<(), String> {
    step(|| {
        let failed = |e: std::io::Error| format!("{path}: {e}");
        let temporary = format!("{path}.tmp");
        let mut out = std::fs::File::create(&temporary).map_err(failed)?;
        out.write_all(&serde_json::to_vec(state).map_err(|e| e.to_string())?).map_err(failed)?;
        out.sync_all().map_err(failed)?;
        drop(out);
        std::fs::rename(&temporary, path).map_err(failed)
    })
}

pub fn random_hex(bytes: usize) -> Result<String, String> {
    let mut data = vec![0; bytes];
    getrandom::fill(&mut data).map_err(|e| format!("No random numbers: {e}"))?;
    Ok(data.iter().map(|b| format!("{b:02x}")).collect())
}
