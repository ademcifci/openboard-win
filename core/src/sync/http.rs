//! The HTTP binding of sync (PROTOCOL.md section 4), server and client, with no network code: `handle` answers one
//! request on a store, `client_sync` talks to a server through a function that moves one request. Callers bring the
//! transport (a CGI-style `openboard sync http`, a listener, `fetch`) and the clock, so tests are deterministic.
//!
//! State lives in `obsync_http_*` tables made on first use, outside the numbered migrations like the other
//! `obsync_*` tables: the setup secret's hash, the TOTP seed, lockout counters, tokens (hashes only), and what a
//! client remembers of each server.

use data_encoding::{BASE32_NOPAD, BASE64URL_NOPAD, HEXLOWER};
use hmac::{Hmac, KeyInit, Mac};
use rusqlite::{Connection, OptionalExtension, params};
use sha1::Sha1;
use sha2::{Digest, Sha256};
use subtle::ConstantTimeEq;

use super::in_tx;
use crate::{CoreError, ProjectStore};

const HTTP_SQL: &str = "
CREATE TABLE IF NOT EXISTS obsync_http_state (k TEXT PRIMARY KEY, v TEXT NOT NULL) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_http_token (hash TEXT PRIMARY KEY, device TEXT NOT NULL, name TEXT NOT NULL, last_seen INTEGER NOT NULL, revoked INTEGER NOT NULL DEFAULT 0) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS obsync_http_server (server TEXT PRIMARY KEY, vector TEXT NOT NULL) WITHOUT ROWID;
";

pub(crate) const SERVER_NAME: &str = "OpenBoard server";
const MIN_SECRET: usize = 20;
const WRONG_BEFORE_LOCK: u64 = 5;
const FIRST_LOCK: u64 = 15 * 60;
const MAX_LOCK: u64 = 24 * 60 * 60;

pub(crate) fn ensure(conn: &Connection) -> Result<(), CoreError> {
    Ok(conn.execute_batch(HTTP_SQL)?)
}

fn get(conn: &Connection, k: &str) -> Result<Option<String>, CoreError> {
    Ok(conn.query_row("SELECT v FROM obsync_http_state WHERE k = ?1", [k], |r| r.get(0)).optional()?)
}

fn get_u64(conn: &Connection, k: &str) -> Result<u64, CoreError> {
    Ok(get(conn, k)?.and_then(|v| v.parse().ok()).unwrap_or(0))
}

fn put(conn: &Connection, k: &str, v: impl ToString) -> Result<(), CoreError> {
    conn.execute("INSERT OR REPLACE INTO obsync_http_state (k, v) VALUES (?1, ?2)", params![k, v.to_string()])?;
    Ok(())
}

fn sha256_hex(text: &str) -> String {
    HEXLOWER.encode(Sha256::digest(text.as_bytes()).as_slice())
}

/// `uuid` is the randomness the core already has; its version and variant bytes are left out.
fn random(n: usize) -> Vec<u8> {
    let mut out = vec![];
    while out.len() < n {
        let id = uuid::Uuid::new_v4();
        out.extend(id.as_bytes().iter().enumerate().filter(|(i, _)| *i != 6 && *i != 8).map(|(_, b)| *b));
    }
    out.truncate(n);
    out
}

/// Where this server is told its setup secret (PROTOCOL.md 4.2): the caller reads it from its config or environment.
/// Only a hash is kept. Before the server is claimed this replaces the previous secret; after, it does nothing.
pub fn set_setup_secret(store: &ProjectStore, secret: &str) -> Result<(), CoreError> {
    if secret.chars().count() < MIN_SECRET {
        return Err(CoreError::invalid(format!("The setup secret must be at least {MIN_SECRET} characters.")));
    }
    let conn = store.connection();
    ensure(&conn)?;
    if get(&conn, "claimed")?.is_none() {
        put(&conn, "setup", sha256_hex(secret))?;
    }
    Ok(())
}

/// Whether a setup secret is waiting to be used.
pub fn has_setup_secret(store: &ProjectStore) -> Result<bool, CoreError> {
    let conn = store.connection();
    ensure(&conn)?;
    Ok(get(&conn, "claimed")?.is_some() || get(&conn, "setup")?.is_some())
}

/// RFC 4226 dynamic truncation of HMAC-SHA1, 6 digits, for the 30-second step number `step`.
pub(crate) fn totp(seed: &[u8], step: u64) -> String {
    let mut mac = <Hmac<Sha1> as KeyInit>::new_from_slice(seed).expect("HMAC takes any key length");
    mac.update(&step.to_be_bytes());
    let h = mac.finalize().into_bytes();
    let o = usize::from(h[19] & 15);
    let n = u32::from_be_bytes([h[o] & 0x7f, h[o + 1], h[o + 2], h[o + 3]]);
    format!("{:06}", n % 1_000_000)
}

/// The step `code` is right for at `now` (unix seconds, one step either side), if it is later than `used`.
/// Every candidate is compared, in constant time.
pub(crate) fn check_code(seed: &[u8], code: &str, now: u64, used: u64) -> Option<u64> {
    let mut hit = None;
    for step in (now / 30).saturating_sub(1)..=now / 30 + 1 {
        if bool::from(totp(seed, step).as_bytes().ct_eq(code.as_bytes())) && step > used {
            hit = Some(step);
        }
    }
    hit
}

pub(crate) fn otpauth(seed: &[u8]) -> String {
    let label: String = SERVER_NAME
        .bytes()
        .map(|b| if b.is_ascii_alphanumeric() { char::from(b).to_string() } else { format!("%{b:02X}") })
        .collect();
    format!(
        "otpauth://totp/OpenBoard:{label}?secret={}&issuer=OpenBoard&algorithm=SHA1&digits=6&period=30",
        BASE32_NOPAD.encode(seed)
    )
}

fn seed(conn: &Connection) -> Result<Vec<u8>, CoreError> {
    let text = get(conn, "seed")?.ok_or_else(|| CoreError::invalid("This server has no sign-in code yet."))?;
    BASE32_NOPAD.decode(text.as_bytes()).map_err(|e| CoreError::invalid(e.to_string()))
}

/// Until when sign-in is locked, if it is at `now`.
pub(crate) fn locked_until(conn: &Connection, now: u64) -> Result<Option<u64>, CoreError> {
    Ok(Some(get_u64(conn, "locked_until")?).filter(|until| *until > now))
}

/// Counts a wrong code or secret. The 5th wrong in a row locks for 15 minutes, each further lock doubles, up to 24 h.
pub(crate) fn wrong(conn: &Connection, now: u64) -> Result<(), CoreError> {
    let fails = get_u64(conn, "fails")? + 1;
    if fails < WRONG_BEFORE_LOCK {
        return put(conn, "fails", fails);
    }
    let level = get_u64(conn, "level")? + 1;
    put(conn, "fails", 0)?;
    put(conn, "level", level)?;
    put(conn, "locked_until", now + (FIRST_LOCK << (level - 1).min(7)).min(MAX_LOCK))
}

pub(crate) fn right(conn: &Connection) -> Result<(), CoreError> {
    put(conn, "fails", 0)?;
    put(conn, "level", 0)
}

/// A new token for `device` (replacing its old ones). 32 random bytes, base64url; only the hash is stored.
pub(crate) fn issue(conn: &Connection, device: &str, name: &str, now: u64) -> Result<String, CoreError> {
    let token = BASE64URL_NOPAD.encode(&random(32));
    conn.execute("DELETE FROM obsync_http_token WHERE device = ?1", [device])?;
    conn.execute(
        "INSERT INTO obsync_http_token (hash, device, name, last_seen) VALUES (?1, ?2, ?3, ?4)",
        params![sha256_hex(&token), device, name, now.cast_signed()],
    )?;
    Ok(token)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rfc_6238_sha1_vectors() {
        let seed = b"12345678901234567890";
        // The RFC's 8-digit values, last 6 digits.
        for (t, code) in [
            (59, "287082"),
            (1_111_111_109, "081804"),
            (1_111_111_111, "050471"),
            (1_234_567_890, "005924"),
            (2_000_000_000, "279037"),
            (20_000_000_000, "353130"),
        ] {
            assert_eq!(totp(seed, t / 30), code, "T = {t}");
        }
    }

    #[test]
    fn a_code_is_taken_one_step_either_side_and_only_once() {
        let seed = b"12345678901234567890";
        let code = totp(seed, 100);
        assert_eq!(check_code(seed, &code, 3000, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 - 30, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 + 59, 0), Some(100));
        assert_eq!(check_code(seed, &code, 3000 + 60, 0), None);
        assert_eq!(check_code(seed, &code, 3000, 100), None);
        assert_eq!(check_code(seed, "12345", 3000, 0), None);
    }

    #[test]
    fn random_tokens_differ_and_the_uri_names_the_seed() {
        assert_ne!(random(32), random(32));
        assert_eq!(random(32).len(), 32);
        let uri = otpauth(b"12345678901234567890");
        assert!(uri.starts_with("otpauth://totp/OpenBoard:OpenBoard%20server?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&"));
    }
}
