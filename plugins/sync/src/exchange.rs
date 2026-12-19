//! The sync conversation, without a network: what each side says and checks, as plain functions on frames' bytes.
//! A transport (iroh in `net`) moves the frames and decides when to call these. See `PROTOCOL.md`.
//!
//! Order, both sides symmetric: `hello`, `check_hello` on theirs, `changes_for` them, `apply` theirs, `done`,
//! `check_done` on theirs. The acceptor reads the first frame before it knows it is a session (it may be an unpair),
//! so `check_hello` takes it as it arrived.

use std::collections::BTreeMap;
#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};

use serde::{Deserialize, Serialize};

use openboard_core::{CoreError, ProjectStore};

pub(crate) const PROTOCOL: u32 = 5;

#[derive(Serialize, Deserialize)]
pub(crate) struct Hello {
    protocol: u32,
    vector: BTreeMap<String, i64>,
}

#[derive(Serialize, Deserialize)]
struct Done {
    vector: BTreeMap<String, i64>,
}

#[derive(Deserialize)]
pub(crate) struct Head {
    protocol: Option<u32>,
    pub(crate) unpair: Option<bool>,
}

fn err(e: impl std::fmt::Display) -> CoreError {
    crate::invalid(e.to_string())
}

pub(crate) fn parse<T: for<'a> Deserialize<'a>>(frame: &[u8]) -> Result<T, CoreError> {
    serde_json::from_slice(frame)
        .map_err(|e| err(format!("The other device sent something this version does not understand: {e}")))
}

fn vector(store: &ProjectStore) -> Result<BTreeMap<String, i64>, CoreError> {
    parse(store.sync_vector()?.as_bytes())
}

/// Our first frame: `{protocol, vector}`.
pub(crate) fn hello(store: &ProjectStore) -> Result<Vec<u8>, CoreError> {
    serde_json::to_vec(&Hello { protocol: PROTOCOL, vector: vector(store)? }).map_err(err)
}

/// Their first frame: refuses an unpair notice and a different protocol, otherwise returns their hello.
pub(crate) fn check_hello(first: &[u8]) -> Result<Hello, CoreError> {
    let head: Head = parse(first)?;
    if head.unpair == Some(true) {
        return Err(err("The other device has unpaired this one."));
    }
    if head.protocol != Some(PROTOCOL) {
        return Err(err(format!(
            "The other device speaks sync protocol {:?}, this one speaks {PROTOCOL}. Update OpenBoard on both PCs.",
            head.protocol
        )));
    }
    parse(first)
}

/// What they lack, given their hello: the change-set JSON to send.
pub(crate) fn changes_for(store: &ProjectStore, theirs: &Hello) -> Result<String, CoreError> {
    store.sync_changes_since(serde_json::to_string(&theirs.vector).map_err(err)?)
}

/// Applies the change set they sent. Validates every row; bad ones land in the summary's `failed` list (returned).
pub(crate) fn apply(store: &ProjectStore, got: Vec<u8>) -> Result<String, CoreError> {
    store.sync_apply(String::from_utf8(got).map_err(|_| err("The changes were not text."))?)
}

/// Our last frame: `{vector}` after applying.
pub(crate) fn done(store: &ProjectStore) -> Result<Vec<u8>, CoreError> {
    serde_json::to_vec(&Done { vector: vector(store)? }).map_err(err)
}

/// Their last frame.
pub(crate) fn check_done(frame: &[u8]) -> Result<(), CoreError> {
    parse::<Done>(frame).map(drop)
}
