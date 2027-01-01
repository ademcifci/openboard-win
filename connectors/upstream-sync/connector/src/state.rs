//! What a bridge keeps between runs, and the few value rules everything else shares.

use indexmap::IndexMap;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};
use std::cmp::Ordering;

pub const PROTOCOL: u64 = 7;
/// Starts the stamps any bridge pushes; `own` narrows it to one.
const MINE: &str = "upstream:";
const RELAY: &str = "@openboard-relay:";
/// Hang off tasks: they stay on the archived copy of a deleted one.
pub const ATTACHED: [&str; 4] = ["time", "link", "outside", "pin"];
/// Upstream names, parents first.
pub const ENTITIES: [&str; 10] =
    ["project", "lane", "label", "module", "cycle", "task", "time", "link", "outside", "pin"];
pub const PIN_KINDS: [&str; 3] = ["task", "cycle", "module"];

pub fn table(entity: &str) -> &str {
    match entity {
        "link" => "item_link",
        "outside" => "outside_link",
        "time" => "task_time_entry",
        other => other,
    }
}

pub fn name_of(table: &str) -> &str {
    match table {
        "item_link" => "link",
        "outside_link" => "outside",
        "task_time_entry" => "time",
        other => other,
    }
}

pub fn export_key(entity: &str) -> String {
    match entity {
        "link" => "links".into(),
        "outside" => "outside_links".into(),
        "time" => "time_entries".into(),
        other => format!("{other}s"),
    }
}

#[derive(Serialize, Deserialize, Clone)]
pub struct Stamp {
    pub h: i64,
    pub d: String,
    pub n: i64,
    pub v: Value,
}

#[derive(Serialize, Deserialize, Default, Clone)]
pub struct Changes {
    pub vector: Map<String, Value>,
    pub cells: Vec<Value>,
    pub orders: Vec<Value>,
    pub tombstones: Vec<Value>,
}

impl Changes {
    pub fn is_empty(&self) -> bool {
        self.cells.is_empty() && self.orders.is_empty() && self.tombstones.is_empty()
    }

    pub fn len(&self) -> usize {
        self.cells.len() + self.orders.len() + self.tombstones.len()
    }

    pub fn append(&mut self, mut other: Changes) {
        self.cells.append(&mut other.cells);
        self.orders.append(&mut other.orders);
        self.tombstones.append(&mut other.tombstones);
    }
}

/// Reply pages held until the last one, a later copy of a cell, order or tombstone replacing an earlier one.
#[derive(Serialize, Deserialize, Default)]
pub struct Inbox {
    pub cells: IndexMap<String, Value>,
    pub orders: IndexMap<String, Value>,
    pub tombstones: IndexMap<String, Value>,
}

#[derive(Serialize, Deserialize, Default)]
pub struct State {
    pub instance: String,
    /// Only the tests' `sync` keeps it here; under the host it is in the password store.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub token: String,
    pub device: String,
    pub vector: Map<String, Value>,
    pub seq: i64,
    pub counters: IndexMap<String, i64>,
    pub stamps: IndexMap<String, Stamp>,
    pub pending: Option<Changes>,
    pub ours: Vec<String>,
    pub inbox: Option<Inbox>,
    /// An upload in parts, and the newest order sent per list.
    pub split: bool,
    pub order_h: IndexMap<String, i64>,
    /// Server tombstones: id -> HLC.
    pub deleted: IndexMap<String, i64>,
    /// Newest label change pushed, per task|label and per task.
    pub pairs: IndexMap<String, i64>,
    pub label_h: IndexMap<String, i64>,
    #[serde(default)]
    pub names: IndexMap<String, Value>,
    /// Whether rows older than the feed have gone up.
    #[serde(default)]
    pub based: bool,
    /// Line id -> {line, tries, due}: refused by upstream, to offer again.
    #[serde(default)]
    pub held: IndexMap<String, Value>,
    /// The id of the feed line at `seq`: a restored store has lost it.
    #[serde(default)]
    pub last: String,
    /// What we left on the server last: a restored server holds less.
    #[serde(default)]
    pub mark: i64,
    /// The server was restored: the next journal sends what came from it too.
    #[serde(default)]
    pub resend: bool,
}

impl State {
    /// What this bridge's stamps start with, so they alone are not sent back down to it.
    pub fn own(&self) -> String {
        format!("{MINE}{}:", self.instance)
    }

    /// Where the mark is kept. The server takes receipts for its relay keys only.
    fn mark_key(&self) -> String {
        format!("{RELAY}{}mark", self.own())
    }

    /// Records a new mark and returns it as the receipt to send.
    pub fn next_mark(&self, now: i64) -> (i64, Value) {
        let mark = now.max(self.mark + 1);
        (mark, Value::Object([(self.mark_key(), Value::from(mark))].into_iter().collect()))
    }

    /// Whether the server holds less than it did: our mark, or its own count of changes, is lower.
    pub fn went_back(&self, vector: &Value) -> bool {
        (self.mark > 0 && int(&vector[self.mark_key()]) < self.mark)
            || self.vector.iter().any(|(k, n)| k.starts_with(RELAY) && int(&vector[k]) < int(n))
    }

    /// Forgets what was sent and received, so the next round compares everything again. Stamps come from
    /// the feed's own clocks, so what is sent twice changes nothing.
    pub fn rewind(&mut self) {
        *self = State {
            instance: std::mem::take(&mut self.instance),
            token: std::mem::take(&mut self.token),
            device: std::mem::take(&mut self.device),
            counters: std::mem::take(&mut self.counters),
            ours: std::mem::take(&mut self.ours),
            names: std::mem::take(&mut self.names),
            resend: self.resend,
            ..State::default()
        };
    }
}

pub fn text(value: &Value) -> &str {
    value.as_str().unwrap_or("")
}

pub fn int(value: &Value) -> i64 {
    value.as_i64().unwrap_or(0)
}

pub fn truthy(value: &Value) -> bool {
    match value {
        Value::Null => false,
        Value::Bool(b) => *b,
        Value::Number(n) => n.as_f64() != Some(0.0),
        Value::String(s) => !s.is_empty(),
        Value::Array(a) => !a.is_empty(),
        Value::Object(o) => !o.is_empty(),
    }
}

/// An export holds `true` where the server's column holds 1.
pub fn same(a: &Value, b: &Value) -> bool {
    let number = |v: &Value| v.as_bool().map(|b| f64::from(u8::from(b))).or_else(|| v.as_f64());
    match (number(a), number(b)) {
        (Some(x), Some(y)) => x == y,
        _ => a == b,
    }
}

/// Positions and creation times, which may be numbers or text.
pub fn order(a: &Value, b: &Value) -> Ordering {
    match (a.as_f64(), b.as_f64()) {
        (Some(x), Some(y)) => x.total_cmp(&y),
        _ => text(a).cmp(text(b)),
    }
}
