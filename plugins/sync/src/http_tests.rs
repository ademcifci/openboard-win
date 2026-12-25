#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use serde_json::{Value, json};

use super::http::{Request, check_code, client_sync_with, handle, handle_with, run_one, set_setup_secret, totp};
use super::tests::{Cleanup, dump, fresh_path, open, peer, tick};
use openboard_core::ProjectStore;
use std::sync::Arc;

const SECRET: &str = "correct horse battery staple";
const NOW: u64 = 1_800_000_000; // a multiple of 30

fn call(s: &ProjectStore, now: u64, method: &str, path: &str, bearer: Option<&str>, body: Value) -> (u16, Value) {
    let r = handle(
        s,
        now,
        &Request {
            method: method.into(),
            path: path.into(),
            bearer: bearer.map(Into::into),
            body: body.to_string(),
            client: None,
        },
    );
    (r.status, serde_json::from_str(&r.body).unwrap())
}

fn server() -> (Arc<ProjectStore>, Cleanup) {
    let (s, f) = peer("s");
    set_setup_secret(&s, SECRET).unwrap();
    (s, f)
}

fn seed(s: &ProjectStore) -> Vec<u8> {
    let text: String =
        s.connection().query_row("SELECT v FROM obsync_http_state WHERE k = 'seed'", [], |r| r.get(0)).unwrap();
    data_encoding::BASE32_NOPAD.decode(text.as_bytes()).unwrap()
}

fn code(s: &ProjectStore, now: u64) -> String {
    totp(&seed(s), now / 30)
}

fn login(s: &ProjectStore, now: u64, code: &str, device: &str) -> (u16, Value) {
    call(s, now, "POST", "/v1/login", None, json!({ "code": code, "name": device, "device": device }))
}

fn claimed(s: &ProjectStore, device: &str) -> String {
    let (status, v) =
        call(s, NOW, "POST", "/v1/claim", None, json!({ "secret": SECRET, "name": device, "device": device }));
    assert_eq!(status, 200, "{v}");
    v["token"].as_str().unwrap().to_string()
}

#[test]
fn the_setup_secret_claims_once_then_it_is_refused() {
    let (s, _f) = server();
    let (status, v) =
        call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": "x".repeat(30), "name": "pc", "device": "a" }));
    assert_eq!((status, v["error"]["code"].as_str()), (403, Some("refused")));
    let (status, v) =
        call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": SECRET, "name": "PC", "device": "a" }));
    assert_eq!(status, 200, "{v}");
    assert_eq!(v["device"], "s");
    assert!(v["totp"].as_str().unwrap().starts_with("otpauth://totp/OpenBoard:"));
    let token = v["token"].as_str().unwrap().to_string();
    assert_eq!(token.len(), 43); // 32 bytes, base64url
    let (status, v) =
        call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": SECRET, "name": "PC", "device": "b" }));
    assert_eq!((status, v["error"]["code"].as_str()), (403, Some("refused")));
    // Only a hash of the token is kept.
    let kept: String =
        s.connection().query_row("SELECT group_concat(hash) FROM obsync_http_token", [], |r| r.get(0)).unwrap();
    assert!(!kept.contains(&token));
}

#[test]
fn a_short_setup_secret_and_an_unset_one_get_nowhere() {
    let (s, _f) = peer("s");
    assert!(set_setup_secret(&s, "short").is_err());
    let (status, _) =
        call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": SECRET, "name": "pc", "device": "a" }));
    assert_eq!(status, 403);
    let (status, v) = call(&s, NOW, "POST", "/v1/sync", None, json!({}));
    assert_eq!((status, v["error"]["code"].as_str()), (401, Some("unauthorized")));
}

#[test]
fn login_takes_a_right_code_refuses_a_wrong_one_and_a_replayed_one() {
    let (s, _f) = server();
    claimed(&s, "a");
    let (status, v) = login(&s, NOW + 30, "000000", "b");
    assert_eq!((status, v["error"]["code"].as_str()), (403, Some("refused")));
    let now = NOW + 60;
    let c = code(&s, now);
    let (status, v) = login(&s, now, &c, "b");
    assert_eq!(status, 200, "{v}");
    assert!(v.get("totp").is_none());
    let (status, _) = login(&s, now + 1, &c, "c");
    assert_eq!(status, 403, "a code works once");
    let (status, _) = login(&s, now + 30, &code(&s, now + 30), "c");
    assert_eq!(status, 200);
    // The code of the step before, still inside the window, is no use after a later one signed in.
    let (status, _) = login(&s, now + 30, &totp(&seed(&s), now / 30), "d");
    assert_eq!(status, 403);
}

#[test]
fn five_wrong_codes_lock_for_15_minutes_then_30_and_a_right_code_resets() {
    let (s, _f) = server();
    claimed(&s, "a");
    let mut now = NOW + 60;
    let wrong_five = |now: u64| {
        for _ in 0..5 {
            assert_eq!(login(&s, now, "000000", "x").0, 403);
        }
    };
    wrong_five(now);
    let (status, v) = login(&s, now, &code(&s, now), "x");
    assert_eq!((status, v["error"]["code"].as_str(), v["until"].as_u64()), (429, Some("locked"), Some(now + 900)));
    now += 899;
    assert_eq!(login(&s, now, &code(&s, now), "x").0, 429, "a right code does not open a lock");
    now += 1;
    wrong_five(now);
    assert_eq!(login(&s, now, "000000", "x").1["until"].as_u64(), Some(now + 1800));
    now += 1800;
    assert_eq!(login(&s, now, &code(&s, now), "x").0, 200);
    wrong_five(now); // the right code reset the count and the doubling
    assert_eq!(login(&s, now, "000000", "x").1["until"].as_u64(), Some(now + 900));
    // Doubling stops at 24 hours.
    for _ in 0..9 {
        now += 86_400;
        wrong_five(now);
    }
    let until = login(&s, now, "000000", "x").1["until"].as_u64().unwrap();
    assert_eq!(until, now + 86_400);
}

fn login_from(s: &ProjectStore, now: u64, code: &str, client: &str) -> (u16, Value) {
    let r = handle(
        s,
        now,
        &Request {
            method: "POST".into(),
            path: "/v1/login".into(),
            bearer: None,
            body: json!({ "code": code, "name": "x", "device": "x" }).to_string(),
            client: Some(client.into()),
        },
    );
    (r.status, serde_json::from_str(&r.body).unwrap())
}

#[test]
fn addresses_are_keyed_by_ip_with_ipv6_by_its_64() {
    use super::http::client_key;
    assert_eq!(client_key(Some("203.0.113.9")), "203.0.113.9");
    assert_eq!(client_key(Some("::ffff:203.0.113.9")), "203.0.113.9");
    // Compressed and spelled-out forms of one /64 are one key, whatever the interface id or letter case.
    let keys = ["2001:db8::a:b:c:d", "2001:DB8:0:0:1:2:3:4", "2001:db8:0:0:ffff::1"].map(|ip| client_key(Some(ip)));
    assert!(keys.iter().all(|key| key == "2001:db8:0:0"), "{keys:?}");
    assert_ne!(client_key(Some("2001:db8:0:1::1")), "2001:db8:0:0");
    for odd in [None, Some(""), Some("not an address"), Some("1.2.3.4, 5.6.7.8")] {
        assert_eq!(client_key(odd), "");
    }
}

#[test]
fn one_address_locking_itself_does_not_lock_the_others() {
    let (s, _f) = server();
    claimed(&s, "a");
    let now = NOW + 60;
    for _ in 0..5 {
        assert_eq!(login_from(&s, now, "000000", "10.0.0.1").0, 403);
    }
    assert_eq!(login_from(&s, now, &code(&s, now), "10.0.0.1").0, 429, "the guesser is locked");
    assert_eq!(login_from(&s, now, &code(&s, now), "10.0.0.2").0, 200, "someone else still signs in");
}

#[test]
fn fifty_wrong_codes_from_many_addresses_lock_everyone() {
    let (s, _f) = server();
    claimed(&s, "a");
    let now = NOW + 60;
    for n in 0..50 {
        assert_eq!(login_from(&s, now, "000000", &format!("10.0.1.{n}")).0, 403);
    }
    assert_eq!(login_from(&s, now, &code(&s, now), "10.0.9.9").0, 429);
    // A day later the table has forgotten the addresses it counted.
    let later = now + 2 * 86_400;
    assert_eq!(login_from(&s, later, "000000", "10.0.9.9").0, 403);
    let kept: i64 = s
        .connection()
        .query_row("SELECT COUNT(*) FROM obsync_http_state WHERE k LIKE 'seen@%'", [], |r| r.get(0))
        .unwrap();
    assert!(kept <= 51, "{kept} addresses kept");
}

#[test]
fn a_sign_in_expires_after_90_days_and_signing_in_again_works() {
    let (s, _f) = server();
    let token = claimed(&s, "a");
    let day = 86_400;
    assert_eq!(call(&s, NOW + 89 * day, "GET", "/v1/devices", Some(&token), Value::Null).0, 200);
    let (status, v) = call(&s, NOW + 90 * day + 1, "GET", "/v1/devices", Some(&token), Value::Null);
    assert_eq!((status, v["error"]["code"].as_str()), (401, Some("expired")));
    let now = NOW + 90 * day + 60;
    let (status, v) = login(&s, now, &code(&s, now), "a");
    assert_eq!(status, 200, "{v}");
    let fresh = v["token"].as_str().unwrap();
    assert_eq!(call(&s, now, "GET", "/v1/devices", Some(fresh), Value::Null).0, 200);
}

#[test]
fn tokens_from_before_expiry_count_from_their_last_use() {
    let (s, _f) = server();
    let conn = s.connection();
    conn.execute_batch("DROP TABLE IF EXISTS obsync_http_token; CREATE TABLE obsync_http_token (hash TEXT PRIMARY KEY, device TEXT NOT NULL, name TEXT NOT NULL, last_seen INTEGER NOT NULL, revoked INTEGER NOT NULL DEFAULT 0) WITHOUT ROWID; INSERT INTO obsync_http_token VALUES ('h', 'd', 'n', 1234, 0);").unwrap();
    super::http::ensure(&conn).unwrap();
    let issued: i64 =
        conn.query_row("SELECT issued FROM obsync_http_token WHERE hash = 'h'", [], |r| r.get(0)).unwrap();
    assert_eq!(issued, 1234);
    super::http::ensure(&conn).unwrap(); // a second run adds nothing
    let kind: Option<String> =
        conn.query_row("SELECT kind FROM obsync_http_token WHERE hash = 'h'", [], |r| r.get(0)).unwrap();
    assert_eq!(kind, None);
}

#[test]
fn a_device_says_its_kind_when_it_signs_in_or_is_listed_without_one() {
    let (s, _f) = server();
    let a = claimed(&s, "a");
    let now = NOW + 60;
    let body = json!({ "code": code(&s, now), "name": "b", "device": "b", "kind": "web" });
    assert_eq!(call(&s, now, "POST", "/v1/login", None, body).0, 200);
    let kinds = |now| {
        let (_, v) = call(&s, now, "GET", "/v1/devices", Some(&a), json!({}));
        v["devices"].as_array().unwrap().iter().map(|d| (d["device"].clone(), d["kind"].clone())).collect::<Vec<_>>()
    };
    assert_eq!(kinds(now), [(json!("a"), Value::Null), (json!("b"), json!("web"))]);
    // Signing in again replaces it.
    let now = now + 60;
    let body = json!({ "code": code(&s, now), "name": "b", "device": "b", "kind": "desktop" });
    assert_eq!(call(&s, now, "POST", "/v1/login", None, body).0, 200);
    assert_eq!(kinds(now)[1].1, json!("desktop"));
}

#[test]
fn signing_out_a_device_gives_unpaired_and_the_others_carry_on() {
    let (s, _f) = server();
    let a = claimed(&s, "a");
    let now = NOW + 60;
    let b = login(&s, now, &code(&s, now), "b").1["token"].as_str().unwrap().to_string();
    let (status, v) = call(&s, now, "GET", "/v1/devices", Some(&a), json!({}));
    assert_eq!(status, 200);
    assert_eq!(v["devices"].as_array().unwrap().len(), 2);
    assert_eq!(call(&s, now, "DELETE", "/v1/devices/b", Some(&a), json!({})).0, 200);
    let (status, v) = call(&s, now, "GET", "/v1/devices", Some(&b), json!({}));
    assert_eq!((status, v["error"]["code"].as_str()), (401, Some("unpaired")));
    let (status, v) = call(&s, now, "GET", "/v1/devices", Some(&a), json!({}));
    assert_eq!((status, v["devices"].as_array().unwrap().len()), (200, 1));
    assert_eq!(call(&s, now, "DELETE", "/v1/devices/b", Some(&a), json!({})).0, 404);
    // A device may sign itself out, and sign in again with a code.
    assert_eq!(call(&s, now, "DELETE", "/v1/devices/a", Some(&a), json!({})).0, 200);
    assert_eq!(call(&s, now, "GET", "/v1/devices", Some(&a), json!({})).1["error"]["code"], "unpaired");
    let now = now + 30;
    assert_eq!(login(&s, now, &code(&s, now), "a").0, 200);
}

#[test]
fn rotating_the_code_keeps_tokens_and_drops_the_old_seed() {
    let (s, _f) = server();
    let a = claimed(&s, "a");
    let old = seed(&s);
    let (status, v) = call(&s, NOW, "POST", "/v1/totp/rotate", Some(&a), json!({}));
    assert_eq!(status, 200);
    assert!(v["totp"].as_str().unwrap().contains("secret="));
    assert_ne!(old, seed(&s));
    assert_eq!(call(&s, NOW, "GET", "/v1/devices", Some(&a), json!({})).0, 200);
    let now = NOW + 60;
    assert_eq!(login(&s, now, &totp(&old, now / 30), "b").0, 403);
    assert_eq!(login(&s, now, &code(&s, now), "b").0, 200);
    assert!(check_code(&seed(&s), &code(&s, now), now, 0).is_some());
}

#[test]
fn errors_use_the_documented_statuses() {
    let (s, _f) = server();
    let a = claimed(&s, "a");
    let sync = |body: Value| call(&s, NOW, "POST", "/v1/sync", Some(&a), body);
    let (status, v) = sync(json!({ "protocol": 2, "device": "a", "vector": {}, "changes": {} }));
    assert_eq!((status, v["error"]["code"].as_str(), v["protocol"].as_u64()), (409, Some("protocol"), Some(6)));
    assert!(v["error"]["message"].as_str().unwrap().contains("Update OpenBoard"));
    assert_eq!(sync(json!({ "protocol": 6, "device": "a" })).0, 400);
    let empty = json!({ "vector": {}, "cells": [], "orders": [], "tombstones": [] });
    let (status, v) = sync(json!({ "protocol": 6, "device": "b", "vector": {}, "changes": empty }));
    assert_eq!((status, v["error"]["code"].as_str()), (400, Some("bad_request")));
    let (status, v) = sync(json!({ "protocol": 6, "device": "a", "vector": {}, "changes": empty }));
    assert_eq!(status, 200, "{v}");
    assert_eq!(call(&s, NOW, "GET", "/v1/sync", Some(&a), json!({})).0, 404);
    assert_eq!(call(&s, NOW, "GET", "/v1/devices", Some("nope"), json!({})).0, 401);
    assert_eq!(call(&s, NOW, "POST", "/v1/claim", None, json!("not an object")).0, 400);
    let big = Request {
        method: "POST".into(),
        path: "/v1/sync".into(),
        bearer: Some(a.clone()),
        body: " ".repeat(9 << 20),
        client: None,
    };
    assert_eq!(handle(&s, NOW, &big).status, 413);
}

/// A client signed in to `s` as the device it is. Device ids must match the store's, so `b` and `c` log in by code.
fn signed_in(s: &ProjectStore, device: &str, now: u64) -> String {
    let (status, v) = login(s, now, &code(s, now), device);
    assert_eq!(status, 200, "{v}");
    v["token"].as_str().unwrap().to_string()
}

/// One client sync through `handle_with` only; returns the number of requests it took.
fn sync_via(client: &ProjectStore, s: &ProjectStore, token: &str, page: usize) -> usize {
    let mut requests = 0;
    client_sync_with(
        client,
        "http://server.test",
        token,
        |req| {
            requests += 1;
            Ok(handle_with(s, NOW, &req, page))
        },
        page,
    )
    .unwrap();
    requests
}

fn count_tasks(s: &ProjectStore) -> i64 {
    s.connection().query_row("SELECT count(*) FROM task", [], |r| r.get(0)).unwrap()
}

#[test]
fn two_clients_and_a_server_converge_through_handle_only() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let ta = claimed(&s, "a");
    let tb = signed_in(&s, "b", NOW + 60);
    let p = a.create_project("From a".into()).unwrap();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    a.create_task(lane, "task from a".into(), false).unwrap();
    tick();
    let q = b.create_project("From b".into()).unwrap();
    let lane = b.lanes(q.id.clone()).unwrap()[0].id.clone();
    b.create_task(lane, "task from b".into(), false).unwrap();
    for (c, t) in [(&a, &ta), (&b, &tb), (&a, &ta)] {
        sync_via(c, &s, t, 1000);
    }
    assert_eq!(dump(&a), dump(&s));
    assert_eq!(dump(&b), dump(&s));
    assert!(dump(&s).iter().any(|l| l.contains("task from a")) && dump(&s).iter().any(|l| l.contains("task from b")));
    // A second round with edits on both sides, one on the same card.

    tick();
    retitle(&a, &p.id, "renamed on a");
    tick();
    retitle(&b, &p.id, "renamed on b");
    for (c, t) in [(&a, &ta), (&b, &tb), (&a, &ta), (&b, &tb)] {
        sync_via(c, &s, t, 1000);
    }
    assert_eq!(dump(&a), dump(&s));
    assert_eq!(dump(&b), dump(&s));
    // Nothing left to say: one request each way.
    assert_eq!(sync_via(&a, &s, &ta, 1000), 1);
}

#[test]
fn a_retry_after_a_lost_reply_changes_nothing() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let ta = claimed(&s, "a");
    let tb = signed_in(&s, "b", NOW + 60);
    let p = a.create_project("Lossy".into()).unwrap();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    a.create_task(lane, "once".into(), false).unwrap();
    let before = count_tasks(&s);
    let lost = client_sync_with(
        &a,
        "http://server.test",
        &ta,
        |req| {
            handle_with(&s, NOW, &req, 1000); // the server took it, the reply never came back
            Err(crate::invalid("The connection dropped."))
        },
        1000,
    );
    assert!(lost.is_err());
    let after_first = dump(&s);
    assert_eq!(count_tasks(&s), before + 1);
    sync_via(&a, &s, &ta, 1000);
    assert_eq!(dump(&s), after_first);
    assert_eq!(count_tasks(&s), before + 1);
    sync_via(&b, &s, &tb, 1000);
    assert_eq!(dump(&b), dump(&s));
    assert_eq!(dump(&a), dump(&s));
}

#[test]
fn a_parent_from_one_device_and_its_child_from_another_split_across_pages_converge() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let (c, _fc) = peer("c");
    let ta = claimed(&s, "a");
    let tb = signed_in(&s, "b", NOW + 60);
    let tc = signed_in(&s, "c", NOW + 90);
    let p = a.create_project("Parent".into()).unwrap();
    sync_via(&a, &s, &ta, 4);
    tick();
    sync_via(&b, &s, &tb, 4);
    let lane = b.lanes(p.id.clone()).unwrap()[0].id.clone();
    for n in 0..3 {
        tick();
        b.create_task(lane.clone(), format!("child {n}"), false).unwrap();
    }
    sync_via(&b, &s, &tb, 4);
    let requests = sync_via(&c, &s, &tc, 4);
    assert!(requests > 3, "{requests}");
    assert_eq!(dump(&c), dump(&s));
    for (cl, t) in [(&a, &ta), (&b, &tb), (&c, &tc)] {
        sync_via(cl, &s, t, 4);
    }
    assert_eq!(dump(&a), dump(&s));
    assert_eq!(dump(&b), dump(&s));
}

#[test]
fn a_big_store_syncs_in_many_pages() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let ta = claimed(&s, "a");
    let tb = signed_in(&s, "b", NOW + 60);
    let p = a.create_project("Big".into()).unwrap();
    let lanes = a.lanes(p.id.clone()).unwrap();
    for n in 0..150 {
        let t = a.create_task(lanes[n % 3].id.clone(), format!("card {n}"), false).unwrap();
        let mut t = t;
        t.title = format!("card {n} edited");
        a.update_task(t).unwrap();
    }
    let up = sync_via(&a, &s, &ta, 40);
    assert!(up > 20, "{up}");
    assert_eq!(dump(&s), dump(&a));
    let down = sync_via(&b, &s, &tb, 40);
    assert!(down > 20, "{down}");
    assert_eq!(dump(&b), dump(&a));
    assert_eq!(count_tasks(&b), count_tasks(&a));
}

#[test]
fn large_notes_fit_under_the_http_request_limit() {
    let (server, _fs) = server();
    let (client, _fc) = peer("large-notes");
    let token = claimed(&server, "large-notes");
    let project = client.create_project("Large notes".into()).unwrap();
    let lane = client.lanes(project.id.clone()).unwrap()[0].id.clone();
    let note = "x".repeat(256 * 1024);
    for n in 0..55 {
        let task = client.create_task(lane.clone(), format!("Card {n}"), false).unwrap();
        client.update_task(openboard_core::TaskItem { notes: note.clone(), ..task }).unwrap();
    }
    let initial = super::changes::changes_page(&client.connection(), &server.sync_vector().unwrap(), 1000).unwrap().0;
    assert!(initial.len() > 8 * 1024 * 1024, "the test must exercise page reduction");
    let requests = sync_via(&client, &server, &token, 1000);
    assert!(requests > 1);
    let tasks = server.tasks(project.id).unwrap();
    assert_eq!(tasks.len(), 55);
    assert!(tasks.iter().all(|t| t.notes == note));
}

#[test]
fn large_notes_fit_under_the_http_response_limit() {
    let (server, _fs) = server();
    let (client, _fc) = peer("large-download");
    let token = claimed(&server, "large-download");
    let project = server.create_project("Large download".into()).unwrap();
    let lane = server.lanes(project.id.clone()).unwrap()[0].id.clone();
    let note = "x".repeat(256 * 1024);
    for n in 0..55 {
        let task = server.create_task(lane.clone(), format!("Card {n}"), false).unwrap();
        server.update_task(openboard_core::TaskItem { notes: note.clone(), ..task }).unwrap();
    }
    let initial = super::changes::changes_page(&server.connection(), &client.sync_vector().unwrap(), 1000).unwrap().0;
    assert!(initial.len() > 8 * 1024 * 1024, "the test must exercise response page reduction");
    let mut pages = 0;
    client_sync_with(
        &client,
        "http://server.test",
        &token,
        |request| {
            pages += 1;
            let response = handle_with(&server, NOW, &request, 1000);
            assert!(response.body.len() <= 8 * 1024 * 1024, "response exceeded the HTTP limit");
            Ok(response)
        },
        1000,
    )
    .unwrap();
    assert!(pages > 1);
    let tasks = client.tasks(project.id).unwrap();
    assert_eq!(tasks.len(), 55);
    assert!(tasks.iter().all(|task| task.notes == note));
}

#[test]
fn an_existing_large_store_backfill_can_be_paged_without_restamping() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let client = open(&path);
    let project = client.create_project("Existing data".into()).unwrap();
    let lane = client.lanes(project.id.clone()).unwrap()[0].id.clone();
    let note = "x".repeat(256 * 1024);
    for n in 0..55 {
        let task = client.create_task(lane.clone(), format!("Card {n}"), false).unwrap();
        client.update_task(openboard_core::TaskItem { notes: note.clone(), ..task }).unwrap();
    }
    client.sync_enable("backfill".into()).unwrap();
    let (server, _server_files) = server();
    let token = claimed(&server, "backfill");
    let (first, more) = super::changes::changes_page(&client.connection(), &server.sync_vector().unwrap(), 1).unwrap();
    assert!(more, "unrelated rows sharing a backfill stamp must not become one indivisible page");
    assert!(first.len() < 8 * 1024 * 1024);
    let first_page: Value = serde_json::from_str(&first).unwrap();
    let receipt = first_page["through"].as_object().unwrap().values().next().unwrap().as_i64().unwrap();
    assert_eq!(receipt, 1, "supplemental cells must not advance the acknowledged prefix");
    let mut pages = 0;
    let mut sent = 0;
    client_sync_with(
        &client,
        "http://server.test",
        &token,
        |request| {
            pages += 1;
            sent += request.body.len();
            Ok(handle_with(&server, NOW, &request, 1000))
        },
        1000,
    )
    .unwrap();
    assert!(pages > 1);
    assert!(sent < note.len() * 55 * 5 / 2, "backfill repeatedly sent the same notes: {sent} bytes");
    let tasks = server.tasks(project.id).unwrap();
    assert_eq!(tasks.len(), 55);
    assert!(tasks.iter().all(|task| task.notes == note));
}

#[test]
fn a_local_edit_during_a_request_is_sent_before_sync_returns() {
    let (server, _fs) = server();
    let (client, _fc) = peer("in-flight");
    let token = claimed(&server, "in-flight");
    sync_via(&client, &server, &token, 1000);
    let project = client.projects(false).unwrap()[0].id.clone();
    let lane = client.lanes(project.clone()).unwrap()[0].id.clone();
    let mut first = true;
    client_sync_with(
        &client,
        "http://server.test",
        &token,
        |request| {
            if first {
                first = false;
                client.create_task(lane.clone(), "Added in flight".into(), false).unwrap();
            }
            Ok(handle_with(&server, NOW, &request, 1000))
        },
        1000,
    )
    .unwrap();
    assert!(server.tasks(project).unwrap().iter().any(|t| t.title == "Added in flight"));
}

#[test]
fn the_cli_turns_sync_on_answers_a_request_and_generates_a_secret_once() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    let claim = |secret: &str| {
        let body = json!({ "secret": secret, "name": "PC", "device": "a" }).to_string();
        json!({ "method": "POST", "path": "/v1/claim", "body": body }).to_string()
    };
    let stored = || -> String {
        s.connection().query_row("SELECT v FROM obsync_http_state WHERE k = 'setup'", [], |r| r.get(0)).unwrap()
    };
    // No secret anywhere: one is generated and stored, so a guess is refused (and the answer is still JSON).
    let r = run_one(&s, None, &claim("guess guess guess guess guess"), NOW).unwrap();
    assert_eq!(r.status, 403);
    let first = stored();
    run_one(&s, None, &claim("guess guess guess guess guess"), NOW).unwrap();
    assert_eq!(first, stored());
    // The environment's secret replaces it and claims.
    let r = run_one(&s, Some(SECRET.into()), &claim(SECRET), NOW).unwrap();
    assert_eq!(r.status, 200, "{}", r.body);
    assert!(serde_json::from_str::<Value>(&r.body).unwrap()["token"].is_string());
    assert_eq!(run_one(&s, Some(SECRET.into()), &claim(SECRET), NOW).unwrap().status, 403);
    assert!(run_one(&s, None, "not json", NOW).is_err());
}

fn retitle(s: &ProjectStore, project: &str, title: &str) {
    let mut t = s.tasks(project.to_string()).unwrap()[0].clone();
    t.title = title.into();
    s.update_task(t).unwrap();
}

/// The `backup` command, which is both the snapshot and (reversed) the restore.
fn snapshot(s: &ProjectStore) -> (Arc<ProjectStore>, Cleanup) {
    let from: String = s.connection().query_row("SELECT file FROM pragma_database_list", [], |r| r.get(0)).unwrap();
    let to = fresh_path();
    let args = ["--store", &from, "backup", &to.to_string_lossy()].map(str::to_string);
    assert_eq!(openboard_core::cli::run(args.to_vec()), 0);
    (open(&to), Cleanup(vec![to]))
}

fn titles(s: &ProjectStore, project: &str) -> Vec<String> {
    s.tasks(project.to_string()).unwrap().into_iter().map(|t| t.title).collect()
}

#[test]
fn a_restored_server_gets_everything_back_in_one_sync() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let token = claimed(&s, "a");
    let p = a.create_project("Restore".into()).unwrap();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    sync_via(&a, &s, &token, 1000);
    let (old, _fo) = snapshot(&s);
    a.create_task(lane, "after the snapshot".into(), false).unwrap();
    sync_via(&a, &s, &token, 1000);
    // A device that signed in after the snapshot is unknown to it, and is told only this.
    let late = signed_in(&s, "late", NOW + 60);
    let (status, v) = call(&old, NOW + 60, "POST", "/v1/sync", Some(&late), json!({}));
    assert_eq!((status, v["error"]["message"].as_str()), (401, Some("Sign in again.")));
    sync_via(&a, &old, &token, 1000);
    assert_eq!(titles(&old, &p.id), ["after the snapshot"]);
}

#[test]
fn clients_receive_changes_made_after_a_restore() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let ta = claimed(&s, "a");
    let tb = signed_in(&s, "b", NOW + 60);
    let p = b.create_project("Restore".into()).unwrap();
    let lane = b.lanes(p.id.clone()).unwrap()[0].id.clone();
    b.create_task(lane.clone(), "first".into(), false).unwrap();
    sync_via(&b, &s, &tb, 1000);
    sync_via(&a, &s, &ta, 1000);
    let (old, _fo) = snapshot(&s);
    // Enough after the snapshot that the server's old numbering is far ahead of the restored one.
    for n in 0..50 {
        tick();
        retitle(&b, &p.id, &format!("title {n}"));
        sync_via(&b, &s, &tb, 1000);
    }
    sync_via(&a, &s, &ta, 1000);
    b.create_task(lane, "after the restore".into(), false).unwrap();
    sync_via(&b, &old, &tb, 1000);
    sync_via(&a, &old, &ta, 1000);
    assert!(titles(&a, &p.id).contains(&"after the restore".to_string()), "{:?}", titles(&a, &p.id));
}

#[test]
fn pending_is_durable_and_clears_only_on_acknowledgement() {
    let (s, _fs) = server();
    let (a, _fa) = peer("a");
    let token = claimed(&s, "a");
    let at = "http://server.test";
    let waiting = |c: &ProjectStore| super::http::pending(c, at).unwrap();
    let p = a.create_project("Pending".into()).unwrap();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    assert!(waiting(&a));
    sync_via(&a, &s, &token, 1000);
    assert!(!waiting(&a));
    a.create_task(lane, "edit".into(), false).unwrap();
    let lost = client_sync_with(
        &a,
        at,
        &token,
        |req| {
            handle_with(&s, NOW, &req, 1000);
            Err(crate::invalid("The connection dropped."))
        },
        1000,
    );
    assert!(lost.is_err());
    let path: String = a.connection().query_row("SELECT file FROM pragma_database_list", [], |r| r.get(0)).unwrap();
    assert!(waiting(&open(std::path::Path::new(&path))), "unacknowledged, also after reopening");
    sync_via(&a, &s, &token, 1000);
    assert!(!waiting(&a));
    a.delete_task(a.tasks(p.id.clone()).unwrap()[0].id.clone()).unwrap();
    assert!(waiting(&a), "a delete counts");
    sync_via(&a, &s, &token, 1000);
    assert!(!waiting(&a));
}
