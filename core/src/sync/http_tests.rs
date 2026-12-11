use serde_json::{Value, json};

use super::http::{Request, check_code, handle, set_setup_secret, totp};
use super::tests::{Cleanup, peer};
use crate::ProjectStore;
use std::sync::Arc;

const SECRET: &str = "correct horse battery staple";
const NOW: u64 = 1_800_000_000; // a multiple of 30

fn call(s: &ProjectStore, now: u64, method: &str, path: &str, bearer: Option<&str>, body: Value) -> (u16, Value) {
    let r = handle(
        s,
        now,
        &Request { method: method.into(), path: path.into(), bearer: bearer.map(Into::into), body: body.to_string() },
    );
    (r.status, serde_json::from_str(&r.body).unwrap())
}

fn server() -> (Arc<ProjectStore>, Cleanup) {
    let (s, f) = peer("s");
    set_setup_secret(&s, SECRET).unwrap();
    (s, f)
}

fn seed(s: &ProjectStore) -> Vec<u8> {
    let text: String = s
        .connection()
        .query_row("SELECT v FROM obsync_http_state WHERE k = 'seed'", [], |r| r.get(0))
        .unwrap();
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
    let (status, v) = call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": "x".repeat(30), "name": "pc", "device": "a" }));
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
    let kept: String = s.connection().query_row("SELECT group_concat(hash) FROM obsync_http_token", [], |r| r.get(0)).unwrap();
    assert!(!kept.contains(&token));
}


#[test]
fn a_short_setup_secret_and_an_unset_one_get_nowhere() {
    let (s, _f) = peer("s");
    assert!(set_setup_secret(&s, "short").is_err());
    let (status, _) = call(&s, NOW, "POST", "/v1/claim", None, json!({ "secret": SECRET, "name": "pc", "device": "a" }));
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
    assert_eq!((status, v["error"]["code"].as_str(), v["protocol"].as_u64()), (409, Some("protocol"), Some(1)));
    assert!(v["error"]["message"].as_str().unwrap().contains("Update OpenBoard"));
    assert_eq!(sync(json!({ "protocol": 1, "device": "a" })).0, 400);
    let empty = json!({ "vector": {}, "cells": [], "orders": [], "tombstones": [] });
    let (status, v) = sync(json!({ "protocol": 1, "device": "b", "vector": {}, "changes": empty }));
    assert_eq!((status, v["error"]["code"].as_str()), (400, Some("bad_request")));
    let (status, v) = sync(json!({ "protocol": 1, "device": "a", "vector": {}, "changes": empty }));
    assert_eq!(status, 200, "{v}");
    assert_eq!(call(&s, NOW, "GET", "/v1/sync", Some(&a), json!({})).0, 404);
    assert_eq!(call(&s, NOW, "GET", "/v1/devices", Some("nope"), json!({})).0, 401);
    assert_eq!(call(&s, NOW, "POST", "/v1/claim", None, json!("not an object")).0, 400);
    let big = Request { method: "POST".into(), path: "/v1/sync".into(), bearer: Some(a.clone()), body: " ".repeat(9 << 20) };
    assert_eq!(handle(&s, NOW, &big).status, 413);
}
