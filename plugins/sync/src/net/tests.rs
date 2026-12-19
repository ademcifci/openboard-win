//! Network tests: in-process services on loopback, no relay and no DNS (peers found through a shared address book).
//! The one test that needs the internet is `#[ignore]`d.

use std::path::{Path, PathBuf};
#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::{Duration, Instant};

use super::*;

/// Opens a store with the hooks in place; the first open of a process fixes them for good.
fn registered_open(path: String) -> std::sync::Arc<ProjectStore> {
    crate::register();
    ProjectStore::open(path).unwrap()
}

// A service name of its own, so a real OpenBoard identity is never touched.
const SERVICE: &str = "OpenBoard sync (unit test)";
static COUNTER: AtomicUsize = AtomicUsize::new(0);

#[cfg(windows)]
#[test]
fn concurrent_credential_operations_keep_test_entries_separate() {
    let service = format!("OpenBoard concurrent credential test {}", uuid::Uuid::new_v4());
    let users: Vec<_> = (0..8)
        .map(|index| format!(r"\\?\C:\Users\test\Temp\openboard-{}\{index}.sqlite#server", std::process::id()))
        .collect();
    let barrier = Arc::new(std::sync::Barrier::new(users.len()));
    let threads: Vec<_> = users
        .iter()
        .enumerate()
        .map(|(index, user)| {
            let (service, user, barrier) = (service.clone(), user.clone(), barrier.clone());
            std::thread::spawn(move || {
                barrier.wait();
                for _ in 0..20 {
                    if write_key(&service, &user, &[index as u8]).is_err()
                        || read_key(&service, &user).ok().flatten() != Some(vec![index as u8])
                    {
                        return false;
                    }
                }
                forget_user(&service, &user).is_ok()
            })
        })
        .collect();
    let results: Vec<_> = threads.into_iter().map(|thread| thread.join().unwrap_or(false)).collect();
    // Clean every unique test entry even when an assertion fails.
    for user in &users {
        let _ = forget_user(&service, user);
    }
    assert!(results.into_iter().all(|ok| ok));
    for user in &users {
        assert!(read_key(&service, user).unwrap().is_none());
    }
}

#[cfg(windows)]
#[test]
fn credential_lock_coordinates_processes() {
    const CHILD: &str = "OPENBOARD_TEST_CREDENTIAL_LOCK_CHILD";
    if std::env::var_os(CHILD).is_some() {
        concurrent_credential_operations_keep_test_entries_separate();
        return;
    }
    let executable = std::env::current_exe().unwrap();
    let children: Vec<_> = (0..4)
        .map(|_| {
            std::process::Command::new(&executable)
                .args(["--exact", "sync::net::tests::credential_lock_coordinates_processes"])
                .env(CHILD, "1")
                .stdout(std::process::Stdio::piped())
                .stderr(std::process::Stdio::piped())
                .spawn()
                .unwrap()
        })
        .collect();
    let outputs: Vec<_> = children.into_iter().map(|child| child.wait_with_output().unwrap()).collect();
    for output in outputs {
        assert!(output.status.success(), "{}", String::from_utf8_lossy(&output.stderr));
    }
}

struct Files(Vec<PathBuf>);

impl Drop for Files {
    fn drop(&mut self) {
        for path in &self.0 {
            for suffix in ["", "-wal", "-shm"] {
                let _ = std::fs::remove_file(format!("{}{suffix}", path.display()));
            }
        }
    }
}

fn fresh() -> PathBuf {
    let dir = std::env::temp_dir().join(format!("openboard-net-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let path = dir.join(format!("{}.sqlite", COUNTER.fetch_add(1, Ordering::Relaxed)));
    // Windows reuses process ids, and a killed run leaves its files: never start from someone else's data.
    drop(Files(vec![path.clone()]));
    path
}

fn path_str(p: &Path) -> String {
    p.to_string_lossy().into_owned()
}

fn opts(name: &str, lookup: &MemoryLookup, background: bool) -> Options {
    Options {
        name: name.into(),
        key: SecretKey::generate(),
        relay: None,
        lookup: Some(lookup.clone()),
        background,
        service: SERVICE.into(),
    }
}

fn titles(s: &ProjectStore) -> Vec<String> {
    let mut out = vec![];
    for p in s.projects(false).unwrap() {
        out.extend(s.tasks(p.id).unwrap().into_iter().map(|t| t.title));
    }
    out.sort();
    out
}

/// A store with one project and the given task titles.
fn store_with(path: &Path, tasks: &[&str]) -> Arc<ProjectStore> {
    let s = registered_open(path_str(path));
    let p = s.create_project("Board".into()).unwrap();
    let lane = s.lanes(p.id).unwrap().remove(0).id;
    for t in tasks {
        s.create_task(lane.clone(), (*t).into(), false).unwrap();
    }
    s
}

fn wait(what: &str, mut ok: impl FnMut() -> bool) {
    let until = Instant::now() + Duration::from_secs(20);
    while !ok() {
        assert!(Instant::now() < until, "timed out waiting for {what}");
        std::thread::sleep(Duration::from_millis(100));
    }
}

fn peer_count(path: &Path) -> i64 {
    let s = registered_open(path_str(path));
    let conn = s.connection();
    conn.query_row("SELECT count(*) FROM obsync_peer", [], |r| r.get(0)).unwrap_or(0)
}

#[test]
fn pair_then_sync_both_ways_and_stay_quiet() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["from a"]), store_with(&pb, &["from b"]));
    let book = MemoryLookup::new();
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book, false)).unwrap();

    let code = sa.pair_code();
    assert_eq!(sb.pair(&code).unwrap(), "PC A");
    wait("A to record the pairing", || sa.pairings() == 1);
    assert!(sa.status().contains("PC B") && sb.status().contains("PC A"));

    let first = sb.sync_now();
    assert!(
        first.iter().all(|r| r.1.is_ok()),
        "{:?}",
        first.iter().map(|r| r.1.as_ref().err().map(ToString::to_string)).collect::<Vec<_>>()
    );
    assert_eq!(titles(&a), ["from a", "from b"]);
    assert_eq!(titles(&b), ["from a", "from b"]);

    // The other direction: A dials B.
    let task = b
        .projects(false)
        .unwrap()
        .into_iter()
        .flat_map(|p| b.tasks(p.id).unwrap())
        .find(|t| t.title == "from b")
        .unwrap();
    b.update_task(openboard_core::TaskItem { title: "edited on b".into(), ..task }).unwrap();
    assert!(sa.sync_now().iter().all(|r| r.1.is_ok()));
    assert_eq!(titles(&a), ["edited on b", "from a"]);
    assert!(sa.status().contains("\"online\":true"));
    drop((a, b));
}

#[test]
fn an_unpaired_key_is_refused_and_changes_nothing() {
    let (pa, pc) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pc.clone()]);
    let a = store_with(&pa, &["secret work"]);
    a.sync_enable("seed".into()).unwrap();
    let book = MemoryLookup::new();
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
    let c = store_with(&pc, &["stranger"]);
    let sc = SyncService::start_with(&path_str(&pc), opts("Stranger", &book, false)).unwrap();
    let id: EndpointId = sa.device().parse().unwrap();
    sc.sh.allow(id, true); // the stranger is willing; A must still say no
    let result = sc.rt.block_on(sc.sh.sync_with(id));
    assert!(result.is_err(), "a key that is not in obsync_peer must be refused");
    assert_eq!(titles(&a), ["secret work"]);
    assert_eq!(titles(&c), ["stranger"]);
}

#[test]
fn wrong_expired_and_reused_secrets_are_refused() {
    let (pa, pb, pc) = (fresh(), fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone(), pc.clone()]);
    let _ = (store_with(&pa, &["a"]), store_with(&pb, &["b"]), store_with(&pc, &["c"]));
    let book = MemoryLookup::new();
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book, false)).unwrap();
    let sc = SyncService::start_with(&path_str(&pc), opts("PC C", &book, false)).unwrap();
    let id: EndpointId = sa.device().parse().unwrap();

    let code = decode_code(&sa.pair_code()).unwrap();
    let mut wrong = code.secret;
    wrong[0] ^= 1;
    assert!(sb.rt.block_on(sb.sh.pair_with(id, &wrong)).is_err(), "wrong secret");

    let short = decode_code(&sa.sh.new_code(1)).unwrap();
    std::thread::sleep(Duration::from_millis(2100));
    assert!(sb.rt.block_on(sb.sh.pair_with(id, &short.secret)).is_err(), "expired secret");
    assert!(sb.pair("not a code").is_err());
    assert_eq!((peer_count(&pa), peer_count(&pb)), (0, 0), "nothing is stored after a refusal");

    assert!(sb.rt.block_on(sb.sh.pair_with(id, &code.secret)).is_ok(), "the right secret works once");
    assert!(sc.rt.block_on(sc.sh.pair_with(id, &code.secret)).is_err(), "reused secret");
    wait("A to record the pairing", || sa.pairings() == 1);
    assert_eq!((peer_count(&pa), peer_count(&pc)), (1, 0));
}

#[test]
fn a_restarted_pair_catches_up() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["one"]), store_with(&pb, &[]));
    let (key_a, key_b) = (SecretKey::generate(), SecretKey::generate());
    let start = |path: &Path, key: &SecretKey, book: &MemoryLookup| {
        let options = Options {
            name: "PC".into(),
            key: key.clone(),
            relay: None,
            lookup: Some(book.clone()),
            background: false,
            service: SERVICE.into(),
        };
        SyncService::start_with(&path_str(path), options).unwrap()
    };
    let book = MemoryLookup::new();
    let (sa, sb) = (start(&pa, &key_a, &book), start(&pb, &key_b, &book));
    sb.pair(&sa.pair_code()).unwrap();
    assert!(sb.sync_now().iter().all(|r| r.1.is_ok()));
    assert_eq!(titles(&b), ["one"]);

    // Both go away and a change is made while they are down; they come back on new ports with the same keys.
    sa.stop();
    sb.stop();
    let lane = a.lanes(a.projects(false).unwrap()[0].id.clone()).unwrap().remove(0).id;
    a.create_task(lane, "two".into(), false).unwrap();
    let book = MemoryLookup::new();
    let (sa, sb) = (start(&pa, &key_a, &book), start(&pb, &key_b, &book));
    let again = sb.sync_now();
    let shown: Vec<_> = again.iter().map(|r| r.1.as_ref().err().map(ToString::to_string)).collect();
    assert!(shown.iter().all(Option::is_none) && !shown.is_empty(), "the pairing survives a restart: {shown:?}");
    assert_eq!(titles(&b), ["one", "two"]);
    drop(sa);
}

/// Both services run their own loops. Whoever starts first fails to find the other once; backoff retries.
#[test]
fn background_sync_converges_and_then_goes_quiet() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["one"]), store_with(&pb, &[]));
    let book = MemoryLookup::new();
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, true)).unwrap();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book, true)).unwrap();
    sb.pair(&sa.pair_code()).unwrap();
    wait("B to get A's task", || titles(&b) == ["one"]);
    let lane = a.lanes(a.projects(false).unwrap()[0].id.clone()).unwrap().remove(0).id;
    a.create_task(lane, "two".into(), false).unwrap(); // a local change reaches B without anyone asking
    wait("B to get the new task", || titles(&b) == ["one", "two"]);

    // Settled: nobody writes any more, so the store's version must stop moving even though both sides keep syncing.
    std::thread::sleep(Duration::from_secs(5));
    let watcher = rusqlite::Connection::open(&pb).unwrap();
    let version = || watcher.query_row("PRAGMA data_version", [], |r| r.get::<_, i64>(0)).unwrap();
    let before = version();
    std::thread::sleep(Duration::from_secs(8));
    assert_eq!(version(), before, "an idle pair keeps writing to the store");
    drop((sa, sb));
}

#[test]
fn a_store_from_another_pc_continues_under_this_pcs_key() {
    let (origin, copy) = (fresh(), fresh());
    let _files = Files(vec![origin.clone(), copy.clone()]);
    {
        let s = store_with(&origin, &["kept"]);
        s.sync_enable("the-other-pc".into()).unwrap();
    }
    std::fs::copy(&origin, &copy).unwrap();
    let book = MemoryLookup::new();
    let service = SyncService::start_with(&path_str(&copy), opts("PC", &book, false)).unwrap();
    let s = registered_open(path_str(&copy));
    assert_eq!(own_device(&s.connection()).unwrap().as_deref(), Some(service.device()));
    assert_eq!(titles(&s), ["kept"]);
    let vector: BTreeMap<String, i64> = serde_json::from_str(&s.sync_vector().unwrap()).unwrap();
    assert!(vector.contains_key("the-other-pc"), "the old device stays known");
}

#[test]
fn unpair_tells_the_other_pc_shuts_the_door_and_pairing_again_works() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["from a"]), store_with(&pb, &["from b"]));
    let book = MemoryLookup::new();
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book, false)).unwrap();
    sb.pair(&sa.pair_code()).unwrap();
    assert!(sb.sync_now().iter().all(|r| r.1.is_ok()));

    sa.unpair(sb.device()).unwrap();
    assert_eq!(peer_count(&pa), 0);
    wait("B to hear it was unpaired", || peer_count(&pb) == 0);
    assert!(sb.sync_now().is_empty(), "B has no one left to sync with");
    let a_id: EndpointId = sa.device().parse().unwrap();
    assert!(sb.rt.block_on(sb.sh.sync_with(a_id)).is_err(), "A refuses B now");
    let b_id: EndpointId = sb.device().parse().unwrap();
    assert!(sa.rt.block_on(sa.sh.sync_with(b_id)).is_err(), "and B refuses A");

    let edit = a.projects(false).unwrap().into_iter().flat_map(|p| a.tasks(p.id).unwrap()).next().unwrap();
    a.update_task(openboard_core::TaskItem { title: "after the break".into(), ..edit }).unwrap();
    sb.pair(&sa.pair_code()).unwrap();
    assert!(sb.sync_now().iter().all(|r| r.1.is_ok()));
    assert_eq!(titles(&a), titles(&b));
    assert!(titles(&b).contains(&"after the break".to_string()));
}

#[test]
fn a_pc_that_lost_its_key_pairs_again_and_keeps_its_data() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["from a"]), store_with(&pb, &["from b"]));
    let book = MemoryLookup::new();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book, false)).unwrap();
    let old_a = {
        let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
        sb.pair(&sa.pair_code()).unwrap();
        assert!(sb.sync_now().iter().all(|r| r.1.is_ok()));
        sa.device().to_string()
    }; // A stops; its key is gone (a new Windows install, a wiped credential store)

    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book, false)).unwrap();
    assert_ne!(sa.device(), old_a, "a new key is a new device");
    assert_eq!(peer_count(&pa), 0, "the store forgot the peers its old key had");
    let task = a.projects(false).unwrap().into_iter().flat_map(|p| a.tasks(p.id).unwrap()).next().unwrap();
    a.update_task(openboard_core::TaskItem { title: "edited under the new key".into(), ..task }).unwrap();

    sb.pair(&sa.pair_code()).unwrap();
    let results = sb.sync_now();
    let by_device = |d: &str| results.iter().find(|r| r.0 == d).map(|r| r.1.is_ok());
    assert_eq!(by_device(sa.device()), Some(true), "the new key syncs");
    assert_eq!(by_device(&old_a), Some(false), "the old one is just unreachable");
    assert_eq!(titles(&a), titles(&b));
    assert_eq!(titles(&b).len(), 2, "no task arrives twice");
    assert!(titles(&b).contains(&"edited under the new key".to_string()));

    sb.unpair(&old_a).unwrap(); // best effort to tell it; the old key is gone, so nobody answers
    assert_eq!(peer_count(&pb), 1);
}

/// A PC that takes a pairing request and answers it, but only after `delay`.
#[derive(Debug, Clone)]
struct SlowPairer(Duration);

impl ProtocolHandler for SlowPairer {
    async fn accept(&self, conn: Connection) -> Result<(), AcceptError> {
        let Ok((mut send, mut recv)) = conn.accept_bi().await else { return Ok(()) };
        if read_frame(&mut recv, MAX_PAIR_MESSAGE).await.is_ok() {
            tokio::time::sleep(self.0).await;
            let reply = serde_json::to_vec(&PairReply { name: "Slow PC".into() }).unwrap();
            let _ = write_frame(&mut send, &reply).await;
            let _ = send.finish();
            let _ = conn.closed().await;
        }
        Ok(())
    }
}

#[test]
fn close_ends_a_pair_in_progress_and_it_cannot_turn_sync_back_on() {
    let pb = fresh();
    let _files = Files(vec![pb.clone()]);
    let _ = store_with(&pb, &["b"]);
    let book = MemoryLookup::new();
    let sb = Arc::new(SyncService::start_with(&path_str(&pb), opts("PC B", &book, false)).unwrap());
    let (slow, _router) = sb.rt.block_on(async {
        let ep = Endpoint::builder(presets::Minimal)
            .relay_mode(RelayMode::Disabled)
            .address_lookup(book.clone())
            .transport_config(QuicTransportConfig::builder().enable_segmentation_offload(false).build())
            .bind()
            .await
            .unwrap();
        let port = ep.bound_sockets().iter().find(|s| s.is_ipv4()).map(|s| s.port()).unwrap();
        book.set_endpoint_info(EndpointAddr::from(ep.id()).with_ip_addr(([127, 0, 0, 1], port).into()));
        (ep.id(), Router::builder(ep).accept(PAIR_ALPN, SlowPairer(Duration::from_secs(3))).spawn())
    });
    let code = encode_code(&slow, &[7; 16], unix() + 600);
    let pairing = {
        let sb = sb.clone();
        std::thread::spawn(move || sb.pair(&code))
    };
    std::thread::sleep(Duration::from_millis(700)); // B has sent its request and waits for the answer

    let closing = Instant::now();
    sb.close();
    let result = pairing.join().unwrap();
    assert!(closing.elapsed() < Duration::from_secs(2), "close waited for the pair: {:?}", closing.elapsed());
    assert!(result.is_err(), "a pair cut short by close must fail: {result:?}");
    std::thread::sleep(Duration::from_secs(3)); // past the moment the slow PC answers
    let b = registered_open(path_str(&pb));
    assert!(!enabled(&b.connection()).unwrap(), "the pair turned sync back on after close");
    assert_eq!(peer_count(&pb), 0);
    assert!(sb.pair(&encode_code(&slow, &[8; 16], unix() + 600)).is_err(), "a closed service refuses new pairs");
}

#[test]
fn a_code_used_before_the_other_pc_is_findable_still_pairs() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let _ = (store_with(&pa, &["a"]), store_with(&pb, &["b"]));
    let (book_a, book_b) = (MemoryLookup::new(), MemoryLookup::new());
    let sa = SyncService::start_with(&path_str(&pa), opts("PC A", &book_a, false)).unwrap();
    let sb = SyncService::start_with(&path_str(&pb), opts("PC B", &book_b, false)).unwrap();
    let code = sa.pair_code();

    // B learns where A is only after 2 s, as when A has not published its address yet.
    let port = sa.sh.ep.bound_sockets().iter().find(|s| s.is_ipv4()).map(|s| s.port()).unwrap();
    let a_addr = EndpointAddr::from(sa.sh.ep.id()).with_ip_addr(([127, 0, 0, 1], port).into());
    let late = std::thread::spawn(move || {
        std::thread::sleep(Duration::from_secs(2));
        book_b.set_endpoint_info(a_addr);
    });
    let started = Instant::now();
    assert_eq!(sb.pair(&code).unwrap(), "PC A");
    assert!(started.elapsed() >= Duration::from_secs(2), "paired before A could be found: {:?}", started.elapsed());
    late.join().unwrap();
    wait("A to record the pairing", || sa.pairings() == 1);
}

#[test]
fn oversized_and_unknown_messages_are_refused() {
    let rt = tokio::runtime::Builder::new_multi_thread().worker_threads(2).build().unwrap();
    rt.block_on(async {
        let (mut near, mut far) = tokio::io::duplex(64);
        far.write_all(&(MAX_MESSAGE as u32 + 1).to_be_bytes()).await.unwrap();
        let err = read_frame(&mut near, MAX_MESSAGE).await.unwrap_err().to_string();
        assert!(err.contains("limit"), "{err}");

        let (mut near, mut far) = tokio::io::duplex(64);
        far.write_all(&(MAX_PAIR_MESSAGE as u32 + 1).to_be_bytes()).await.unwrap();
        assert!(read_frame(&mut near, MAX_PAIR_MESSAGE).await.is_err(), "a stranger's message is capped much lower");

        // A length under the cap, then nothing: an error, and only what arrived was held.
        let (mut near, mut far) = tokio::io::duplex(64);
        far.write_all(&(400u32 * 1024 * 1024).to_be_bytes()).await.unwrap();
        far.write_all(b"only this").await.unwrap();
        drop(far);
        let err = read_frame(&mut near, MAX_MESSAGE).await.unwrap_err().to_string();
        assert!(err.contains("stopped in the middle"), "{err}");

        // A peer that speaks another protocol version is told so.
        let store = registered_open(":memory:".into());
        store.sync_enable("me".into()).unwrap();
        let (mut mine, mut theirs) = tokio::io::duplex(4096);
        write_frame(&mut theirs, br#"{"protocol":2,"vector":{}}"#).await.unwrap();
        let (mut read, mut write) = tokio::io::split(&mut mine);
        let err = session(&store, &mut read, &mut write, None).await.unwrap_err().to_string();
        assert!(err.contains("protocol"), "{err}");
    });
}

#[cfg(any(windows, target_os = "macos"))]
#[test]
fn the_key_lives_in_the_credential_store_and_is_stable() {
    // A service name of its own, so a real OpenBoard identity is never touched.
    let service = "OpenBoard sync (unit test)";
    let path = path_str(&fresh());
    let first = load_key(service, &path).unwrap();
    let second = load_key(service, &path);
    forget_key(service, &path).unwrap();
    assert_eq!(first.to_bytes(), second.unwrap().to_bytes());
    assert!(read_key(service, &key_user(&path)).unwrap().is_none(), "cleaned up");
}

/// Needs the internet: n0's relays and DNS. `cargo test --features sync-net -- --ignored`.
#[test]
#[ignore]
fn pair_and_sync_over_the_n0_relay() {
    let (pa, pb) = (fresh(), fresh());
    let _files = Files(vec![pa.clone(), pb.clone()]);
    let (a, b) = (store_with(&pa, &["over the relay"]), store_with(&pb, &[]));
    let key = |_: ()| SecretKey::generate();
    let start = |p: &Path, name: &str| {
        SyncService::start_with(
            &path_str(p),
            Options {
                name: name.into(),
                key: key(()),
                relay: None,
                lookup: None,
                background: false,
                service: SERVICE.into(),
            },
        )
        .unwrap()
    };
    let (sa, sb) = (start(&pa, "A"), start(&pb, "B"));
    sb.pair(&sa.pair_code()).unwrap();
    assert!(sb.sync_now().iter().all(|r| r.1.is_ok()));
    assert_eq!(titles(&a), titles(&b));
}

#[test]
fn relay_and_local_only_settings_round_trip_and_a_local_only_service_starts() {
    let path = fresh();
    let _files = Files(vec![path.clone()]);
    let store = store_with(&path, &[]);
    assert_eq!(settings(&store.connection()), (None, false));
    assert!(set_settings(&store.connection(), Some("not a url"), false).is_err());
    set_settings(&store.connection(), Some(" https://relay.example.com/ "), true).unwrap();
    assert_eq!(settings(&store.connection()), (Some("https://relay.example.com/".into()), true));
    set_settings(&store.connection(), Some(""), true).unwrap();
    assert_eq!(settings(&store.connection()), (None, true));
    // Real mDNS, no relay: it starts, and the status says so.
    let o = Options {
        name: "PC".into(),
        key: SecretKey::generate(),
        relay: None,
        lookup: None,
        background: false,
        service: SERVICE.into(),
    };
    let service = SyncService::start_with(&path_str(&path), o).unwrap();
    let status: serde_json::Value = serde_json::from_str(&status_json(&store, Some(&service)).unwrap()).unwrap();
    assert_eq!((status["local_only"].as_bool(), status["relay"].is_null()), (Some(true), true));
    service.close();
}

#[cfg(feature = "sync-http-client")]
#[test]
fn an_unreachable_server_backs_off_without_touching_the_peers_in_the_status() {
    use crate::client_tests::{Credentials, SECRET, SERVICE, serve_on, server};
    let (server_store, _fs, listener) = server();
    let (url, addr) = (listener.url(), listener.addr.to_string());
    let path = fresh();
    let _files = Files(vec![path.clone()]);
    let _credentials = Credentials(path_str(&path));
    let store = store_with(&path, &["x"]);
    // The service's own identity is the key claim turned sync on with.
    let key = load_key(SERVICE, &path_str(&path)).unwrap();
    crate::client::claim(&store, SERVICE, &url, SECRET).unwrap();
    let other = SecretKey::generate().public().to_string();
    add_peer(&store.connection(), &other, "Other PC").unwrap();
    let o = Options {
        name: "PC".into(),
        key,
        relay: None,
        lookup: Some(MemoryLookup::new()),
        background: false,
        service: SERVICE.into(),
    };
    let service = SyncService::start_with(&path_str(&path), o).unwrap();
    let (sh, rt) = (&service.sh, &service.rt);
    let status = || serde_json::from_str::<serde_json::Value>(&status_json(&store, Some(&service)).unwrap()).unwrap();

    assert!(rt.block_on(sh.sync_server(false)).unwrap().1.is_ok());
    assert_eq!(status()["server"]["online"], true);
    drop(listener);
    let (key_of_result, result) = rt.block_on(sh.sync_server(true)).unwrap();
    assert_eq!(key_of_result, url);
    assert!(result.unwrap_err().to_string().contains("Could not reach the server"));
    assert!(!sh.due(&url) && !sh.retry_due(), "backing off");
    assert!(rt.block_on(sh.sync_server(false)).is_none(), "a round that is not forced leaves it alone");
    let s = status();
    assert_eq!(s["server"]["online"], false);
    assert!(s["server"]["last_error"].as_str().unwrap().contains("reach"));
    assert_eq!(
        (s["peers"][0]["name"].as_str(), s["peers"][0]["device"].as_str()),
        (Some("Other PC"), Some(other.as_str()))
    );
    assert_eq!(s["device"], service.device());

    let _back = serve_on(server_store, &addr);
    assert!(rt.block_on(sh.sync_server(true)).unwrap().1.is_ok());
    assert!(sh.due(&url));
    let s = status();
    assert_eq!((s["server"]["online"].as_bool(), s["server"]["last_error"].is_null()), (Some(true), true));
    service.close();
}
