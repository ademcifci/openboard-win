// Throwaway spike. Usage: spike-net listen [--allow ID,ID] | dial <id> [--relay-only] | selftest | cred
use anyhow::{Result, anyhow};
use iroh::{
    Endpoint, EndpointAddr, EndpointId, RelayMode, TransportAddr,
    address_lookup::AddressLookupBuilder,
    endpoint::{AfterHandshakeOutcome, Connection, EndpointHooks, presets},
    protocol::{AcceptError, ProtocolHandler, Router},
};
use std::{collections::HashSet, sync::Arc, time::{Duration, Instant}};

const ALPN: &[u8] = b"openboard/sync/1";

/// Allowlist: runs right after the TLS handshake, before any stream can be opened by the app.
#[derive(Debug)]
struct Allow(Option<HashSet<EndpointId>>); // None = allow all (echo test)
impl EndpointHooks for Allow {
    async fn after_handshake<'a>(&'a self, conn: &'a Connection) -> AfterHandshakeOutcome {
        match &self.0 {
            Some(set) if !set.contains(&conn.remote_id()) => {
                println!("REFUSED {}", conn.remote_id().fmt_short());
                AfterHandshakeOutcome::Reject { error_code: 403u32.into(), reason: b"not paired".to_vec() }
            }
            _ => AfterHandshakeOutcome::Accept,
        }
    }
}

#[derive(Debug, Clone)]
struct Echo;
impl ProtocolHandler for Echo {
    async fn accept(&self, c: Connection) -> Result<(), AcceptError> {
        println!("accepted {} paths={}", c.remote_id().fmt_short(), path_desc(&c));
        let (mut s, mut r) = c.accept_bi().await?;
        tokio::io::copy(&mut r, &mut s).await?;
        s.finish()?;
        c.closed().await;
        Ok(())
    }
}

fn path_desc(c: &Connection) -> String {
    c.paths().iter().map(|p| format!("{}{}:{:?}", if p.is_selected() { "*" } else { "" }, if p.is_relay() { "relay" } else { "ip" }, p.remote_addr())).collect::<Vec<_>>().join(" | ")
}

async fn serve(b: iroh::endpoint::Builder, allow: Option<HashSet<EndpointId>>) -> Result<Router> {
    let ep = b.hooks(Allow(allow)).alpns(vec![ALPN.to_vec()]).bind().await?;
    Ok(Router::builder(ep).accept(ALPN, Echo).spawn())
}

/// Dial, echo, report (connect ms, echo ms, path now, path after settle).
async fn dial(ep: &Endpoint, addr: impl Into<EndpointAddr>, label: &str) -> Result<()> {
    let t = Instant::now();
    let c = ep.connect(addr, ALPN).await.map_err(|e| anyhow!("{e:#}"))?;
    let tc = t.elapsed();
    let (mut s, mut r) = c.open_bi().await?;
    s.write_all(b"hello openboard").await?;
    s.finish()?;
    let got = r.read_to_end(1000).await?;
    assert_eq!(got, b"hello openboard");
    let te = t.elapsed();
    let p0 = path_desc(&c);
    tokio::time::sleep(Duration::from_secs(4)).await;
    println!("[{label}] connect={tc:?} connect+echo={te:?}\n    paths@connect: {p0}\n    paths@+4s:     {}", path_desc(&c));
    c.close(0u32.into(), b"bye");
    ep.close().await;
    Ok(())
}

fn id_arg(s: &str) -> Result<EndpointId> { s.parse().map_err(|e| anyhow!("bad id: {e}")) }

#[tokio::main]
async fn main() -> Result<()> {
    let a: Vec<String> = std::env::args().skip(1).collect();
    match a.first().map(String::as_str) {
        Some("listen") => {
            let allow = a.iter().position(|x| x == "--allow").map(|i| a[i + 1].split(',').map(|s| id_arg(s)).collect::<Result<HashSet<_>>>()).transpose()?;
            let r = serve(Endpoint::builder(presets::N0), allow).await?;
            let t = Instant::now();
            r.endpoint().online().await;
            println!("online after {:?}\nEndpointId: {}\nbound: {:?}\nDial with: spike-net dial {}", t.elapsed(), r.endpoint().id(), r.endpoint().bound_sockets(), r.endpoint().id());
            tokio::signal::ctrl_c().await?;
            r.shutdown().await?;
        }
        Some("dial") => {
            let id = id_arg(&a[1])?;
            let relay_only = a.iter().any(|x| x == "--relay-only");
            let b = Endpoint::builder(presets::N0);
            let ep = if relay_only { b.clear_ip_transports() } else { b }.bind().await?;
            dial(&ep, id, if relay_only { "relay-only" } else { "default" }).await?;
        }
        Some("selftest") => selftest().await?,
        Some("cred") => cred()?,
        _ => println!("usage: spike-net listen [--allow ID,ID] | dial <id> [--relay-only] | selftest | cred"),
    }
    Ok(())
}

async fn selftest() -> Result<()> {
    let t = Instant::now();
    let a = serve(Endpoint::builder(presets::N0), None).await?;
    a.endpoint().online().await;
    println!("A online after {:?}, id {}, bound {:?}", t.elapsed(), a.endpoint().id().fmt_short(), a.endpoint().bound_sockets());
    let id = a.endpoint().id();
    println!("A addr: {:?}", a.endpoint().addr());

    // (a) default discovery: id only, no addresses given
    dial(&Endpoint::bind(presets::N0).await?, id, "a default id-only").await?;
    // (b) relay only: dialer has no UDP socket
    dial(&Endpoint::builder(presets::N0).clear_ip_transports().bind().await?, id, "b relay-only").await?;
    a.shutdown().await?;

    // (c) direct local: no relay, no lookup, explicit loopback address
    let a = serve(Endpoint::builder(presets::Minimal).relay_mode(RelayMode::Disabled), None).await?;
    let port = a.endpoint().bound_sockets().iter().find(|s| s.is_ipv4()).unwrap().port();
    let addr = EndpointAddr::from(a.endpoint().id()).with_ip_addr(format!("127.0.0.1:{port}").parse()?);
    let _ = TransportAddr::Ip; // (type only used for docs)
    dial(&Endpoint::builder(presets::Minimal).relay_mode(RelayMode::Disabled).bind().await?, addr, "c direct explicit 127.0.0.1").await?;
    a.shutdown().await?;

    // (d) mDNS: id only, relay off, no n0 lookup
    let mk = || Endpoint::builder(presets::Minimal).relay_mode(RelayMode::Disabled);
    let ea = mk().address_lookup(iroh_mdns_address_lookup::MdnsAddressLookup::builder());
    let a = serve(ea, None).await?;
    let eb = mk().address_lookup(iroh_mdns_address_lookup::MdnsAddressLookup::builder()).bind().await?;
    tokio::time::sleep(Duration::from_secs(2)).await;
    match tokio::time::timeout(Duration::from_secs(20), dial(&eb, a.endpoint().id(), "d mdns id-only no relay")).await {
        Ok(r) => r?, Err(_) => println!("[d mdns] TIMEOUT 20s"),
    }
    a.shutdown().await?;

    // allowlist: A only allows a stranger id; B dials and must be refused before echo
    let other = iroh::SecretKey::generate().public();
    let a = serve(Endpoint::builder(presets::N0), Some([other].into())).await?;
    a.endpoint().online().await;
    let b = Endpoint::bind(presets::N0).await?;
    let r = tokio::time::timeout(Duration::from_secs(15), async {
        let c = b.connect(a.endpoint().id(), ALPN).await.map_err(|e| anyhow!("{e:#}"))?;
        let (mut s, mut r) = c.open_bi().await?;
        s.write_all(b"x").await?; s.finish()?;
        r.read_to_end(10).await?; Ok::<_, anyhow::Error>(())
    }).await;
    println!("[allowlist] stranger result: {:?}", r.map_err(|_| "timeout"));
    a.shutdown().await?;
    Ok(())
}

fn cred() -> Result<()> {
    let e = keyring::Entry::new("OpenBoard-spike", "iroh-secret-key")?;
    let secret: Vec<u8> = (0..32u8).map(|i| i.wrapping_mul(7) ^ 0x5a).collect();
    e.inner.set_secret(&secret)?;
    let back = e.inner.get_secret()?;
    println!("stored {} bytes, read back {} bytes, equal={}", secret.len(), back.len(), back == secret);
    e.inner.delete_credential()?;
    println!("after delete: {:?}", e.inner.get_secret().map(|_| "STILL THERE").map_err(|e| e.to_string()));
    Ok(())
}
