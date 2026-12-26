//! One round: journal upstream's changes, push them, apply the server's, then move the cursors.

use crate::changes::to_changes;
use crate::io::{now_ms, save, Server, Upstream};
use crate::lines::{refs, tasks_of, to_lines};
use crate::state::*;
use serde::Serialize;
use serde_json::{json, Value};
use std::collections::{BTreeMap, BTreeSet, HashSet};

/// Bytes of changes in one request; the server refuses a body over 8 MiB.
const MAX_PUSH: usize = 4 << 20;
/// Server tables, parents first.
const RANK: [&str; 11] = [
    "project", "lane", "label", "module", "cycle", "task", "task_label", "item_link", "outside_link", "pin",
    "task_change",
];

#[derive(Serialize, Default)]
pub struct Counts {
    pushed: usize,
    applied: i64,
    older: i64,
    refused: i64,
    refusals: Vec<Value>,
}

fn max_push() -> usize {
    #[cfg(feature = "test-hooks")]
    if let Some(bytes) = std::env::var("BRIDGE_PUSH").ok().and_then(|x| x.parse().ok()) {
        return bytes;
    }
    MAX_PUSH
}

/// Lets a test fail a round at a named point.
fn crash(_point: &str) {
    #[cfg(feature = "test-hooks")]
    if std::env::var("BRIDGE_CRASH").is_ok_and(|x| x == _point) {
        std::process::exit(3);
    }
}

/// The deleted tasks upstream still has live, as the change set that sends them again.
fn revivals(state: &mut State, export: &Value) -> Result<Option<Changes>, String> {
    let rows = |key: &str| export[key].as_array().into_iter().flatten();
    let mut lines = vec![];
    for task in rows("tasks") {
        let id = text(&task["id"]);
        let Some(&tomb) = state.deleted.get(id) else { continue };
        // A task whose project or lane went too has nowhere to go on the server.
        if truthy(&task["archived_at"])
            || [&task["project_id"], &task["lane_id"]].iter().any(|x| state.deleted.contains_key(text(x)))
        {
            continue;
        }
        let wall = now_ms().max((tomb >> 16) + 1); // newer than the tombstone
        let line = |extra: Value| {
            let mut line = json!({ "clock": format!("{wall:013}-0000-revive"), "at": wall });
            if let (Some(line), Value::Object(extra)) = (line.as_object_mut(), extra) {
                line.extend(extra);
            }
            line
        };
        // A module or cycle the server deleted must not come back as a pointer on the revived task.
        let mut row = task.clone();
        for k in ["module_id", "cycle_id"] {
            if state.deleted.contains_key(text(&row[k])) {
                row[k] = Value::Null;
            }
        }
        lines.push(line(json!({ "id": format!("revive:{id}:{wall}"), "entity": "task", "entity_id": id,
            "op": "create", "new": row, "revive": true })));
        let mut lane: Vec<&Value> = rows("tasks").filter(|t| t["lane_id"] == task["lane_id"]).collect();
        lane.sort_by(|a, b| order(&a["sort_order"], &b["sort_order"]));
        lines.push(line(json!({ "entity": "lane", "entity_id": task["lane_id"], "op": "order", "field": "tasks",
            "new": lane.iter().map(|t| &t["id"]).collect::<Vec<_>>() })));
        let kept: Vec<&Value> = task["label_ids"]
            .as_array()
            .into_iter()
            .flatten()
            .filter(|label| !state.deleted.contains_key(text(label)))
            .collect();
        if !kept.is_empty() {
            lines.push(line(json!({ "entity": "task", "entity_id": id, "op": "set", "field": "label_ids",
                "old": [], "new": kept })));
        }
        state.deleted.shift_remove(id);
        // Its pins and links went with it on the server. Ones to a task still deleted wait for that task.
        for entity in ATTACHED {
            for item in rows(&export_key(entity)) {
                let waits = refs(entity, item).iter().any(|(_, i)| state.deleted.contains_key(i));
                if tasks_of(entity, item).contains(id) && !waits {
                    lines.push(line(json!({ "id": format!("revive:{}:{wall}", text(&item["id"])),
                        "entity": entity, "entity_id": item["id"], "op": "create", "new": item })));
                }
            }
        }
    }
    if lines.is_empty() {
        return Ok(None);
    }
    to_changes(state, &lines, export).map(Some)
}

/// The first request's worth of a change set, and the rest (None if it all fits).
///
/// A row's cells stay together. Removed pins, links and labels go first, so a replacement does not clash
/// with what it replaces; other deletes go last, after whatever moved out of the deleted row.
fn split(changes: Changes, limit: usize) -> (Changes, Option<Changes>) {
    let mut rows: BTreeMap<(usize, String), Vec<Value>> = BTreeMap::new();
    for c in changes.cells {
        let rank = RANK.iter().position(|t| c["t"] == *t).unwrap_or(RANK.len());
        rows.entry((rank, text(&c["r"]).into())).or_default().push(c);
    }
    let early = |x: &Value| ["task_label", "item_link", "outside_link", "pin"].iter().any(|t| x["t"] == *t);
    let (first, last): (Vec<Value>, Vec<Value>) = changes.tombstones.into_iter().partition(early);

    enum Kind {
        Cells,
        Orders,
        Tombstones,
    }
    let units = first
        .into_iter()
        .map(|x| (Kind::Tombstones, vec![x]))
        .chain(rows.into_values().map(|cells| (Kind::Cells, cells)))
        .chain(changes.orders.into_iter().map(|x| (Kind::Orders, vec![x])))
        .chain(last.into_iter().map(|x| (Kind::Tombstones, vec![x])));

    let (mut head, mut rest, mut size) = (Changes::default(), Changes::default(), 0);
    for (kind, mut items) in units {
        if size <= limit {
            // Once over, the size only grows: no need to measure the others.
            size += serde_json::to_string(&items).map_or(0, |s| s.len());
        }
        let target = if size <= limit || head.is_empty() { &mut head } else { &mut rest };
        match kind {
            Kind::Cells => target.cells.append(&mut items),
            Kind::Orders => target.orders.append(&mut items),
            Kind::Tombstones => target.tombstones.append(&mut items),
        }
    }
    (head, (!rest.is_empty()).then_some(rest))
}

fn collect(inbox: &mut Inbox, changes: &Value) {
    let held: [(&str, &[&str], &mut indexmap::IndexMap<String, Value>); 3] = [
        ("cells", &["t", "r", "c"], &mut inbox.cells),
        ("orders", &["t", "r"], &mut inbox.orders),
        ("tombstones", &["t", "r"], &mut inbox.tombstones),
    ];
    for (key, fields, into) in held {
        for x in changes[key].as_array().into_iter().flatten() {
            let id: Vec<&str> = fields.iter().map(|f| text(&x[*f])).collect();
            into.insert(id.join("|"), x.clone());
        }
    }
}

/// The archive lines with each task's own archive time, which the line does not carry.
fn archive_times(lines: &mut [Value], export: &Value) {
    for line in lines {
        if line["op"] != "archive" || line["entity"] != "task" {
            continue;
        }
        let task = export["tasks"].as_array().into_iter().flatten().find(|t| t["id"] == line["entity_id"]);
        line["archived_at"] = task.map_or(Value::Null, |t| t["archived_at"].clone());
    }
}

/// An order line for each lane that new tasks went into.
///
/// Upstream records none for tasks that came in through `apply`, and without one the server makes up
/// an order and sends it back.
fn lane_orders(lines: &[Value], export: &Value) -> Vec<Value> {
    let lanes: BTreeSet<&str> = lines
        .iter()
        .filter(|x| x["entity"] == "task" && x["op"] == "create")
        .map(|x| text(&x["new"]["lane_id"]))
        .collect();
    let newest = lines.iter().map(|x| text(&x["clock"])).max().unwrap_or("");
    lanes
        .into_iter()
        .map(|lane| {
            let mut tasks: Vec<&Value> =
                export["tasks"].as_array().into_iter().flatten().filter(|t| t["lane_id"] == lane).collect();
            tasks.sort_by(|a, b| order(&a["sort_order"], &b["sort_order"]));
            json!({ "clock": newest, "entity": "lane", "entity_id": lane, "op": "order", "field": "tasks",
                "new": tasks.iter().map(|t| &t["id"]).collect::<Vec<_>>() })
        })
        .collect()
}

/// Step 1: what upstream changed is stamped and saved before any request, so a retry sends the same stamps.
fn journal(upstream: &Upstream, state: &mut State, path: &str) -> Result<(), String> {
    let lines = upstream
        .run(&["changes", "--since", &state.seq.to_string()], None)?
        .lines()
        .map(serde_json::from_str::<Value>)
        .collect::<Result<Vec<_>, _>>()
        .map_err(|e| format!("openboard changes: {e}"))?;
    let Some(last) = lines.last() else { return Ok(()) };
    state.seq = int(&last["seq"]);
    let mut theirs: Vec<Value> =
        lines.into_iter().filter(|x| !state.ours.iter().any(|d| x["device"] == d.as_str())).collect();
    let export = upstream.export()?;
    archive_times(&mut theirs, &export);
    theirs.extend(lane_orders(&theirs, &export));
    state.pending = Some(to_changes(state, &theirs, &export)?);
    save(path, state)
}

pub fn sync(upstream: &Upstream, server: &Server, state: &mut State, path: &str) -> Result<Counts, String> {
    let mut counts = Counts::default();
    if state.pending.is_none() {
        journal(upstream, state, path)?;
    }

    loop {
        let (mut changes, mut rest) = split(state.pending.clone().unwrap_or_default(), max_push());
        // In a split upload, rows reach the server before the order that lists them, and it stamps an order of
        // its own. So the order is dated when it is sent, and the server's interim one is stale on the way down.
        state.split = state.split || rest.is_some();
        for change in &mut changes.orders {
            if state.split {
                change["h"] = json!(int(&change["h"]).max(now_ms() * 65536));
            }
            let key = format!("{}|{}", text(&change["t"]), text(&change["r"]));
            let newest = state.order_h.entry(key).or_insert(0);
            *newest = int(&change["h"]).max(*newest);
        }
        let sent = changes.len();
        let body = json!({ "protocol": PROTOCOL, "device": state.device, "vector": state.vector,
            "changes": changes });
        let (status, reply) = server.post("/v1/sync", &body, &state.token)?;
        if status != 200 {
            return Err(format!("server {status}: {reply}"));
        }
        crash("after-push");
        counts.pushed += sent;

        let held_pages = state.inbox.is_some();
        let mut inbox = state.inbox.take().unwrap_or_default();
        collect(&mut inbox, &reply["changes"]);
        let through = reply["changes"]["through"].as_object().cloned().unwrap_or_default();
        if truthy(&reply["more"]) {
            // Held, not applied, until the last page. Saved with the cursor that asks for the next one.
            (state.inbox, state.pending) = (Some(inbox), rest);
            state.vector.extend(through);
            save(path, state)?;
            continue;
        }

        let unsent: HashSet<String> = rest
            .iter()
            .flat_map(|r| &r.orders)
            .map(|o| format!("{}|{}", text(&o["t"]), text(&o["r"])))
            .collect();
        let export = upstream.export()?;
        let mut lines = to_lines(state, &inbox, &export, &unsent);
        for gone in inbox.tombstones.values() {
            if gone["t"] == "item_link" {
                state.held.shift_remove(text(&gone["r"]));
            }
        }
        // Pages already held stay in the state until the cursors move: their own cursor has moved past them.
        state.inbox = held_pages.then_some(inbox);
        let coming: HashSet<String> = lines.iter().map(|x| text(&x["entity_id"]).into()).collect();
        // Last: after what may break the loop.
        lines.extend(state.held.iter().filter(|(link, _)| !coming.contains(*link)).map(|(_, x)| x.clone()));
        let mut looped: HashSet<String> = HashSet::new();
        if !lines.is_empty() {
            save(path, state)?; // the made-up device ids must survive a crash, or their lines echo back
            crash("before-apply");
            let input: String = lines.iter().map(|x| format!("{x}\n")).collect();
            let summary: Value = serde_json::from_str(&upstream.run(&["apply"], Some(&input))?)
                .map_err(|e| format!("openboard apply: {e}"))?;
            counts.applied += int(&summary["applied"]);
            counts.older += int(&summary["older"]);
            counts.refused += int(&summary["refused"]);
            for refusal in summary["refusals"].as_array().into_iter().flatten() {
                if text(&refusal["reason"]).contains("blocking cycle") {
                    looped.insert(text(&refusal["id"]).into());
                }
                counts.refusals.push(refusal.clone());
            }
        }
        crash("after-apply");
        state.held = lines
            .into_iter()
            .filter(|x| x["entity"] == "link" && looped.contains(text(&x["id"])))
            .map(|x| (text(&x["entity_id"]).to_string(), x))
            .collect();

        // Step 2: only now move the cursors. Revivals are queued in the same save.
        let queued = if state.deleted.is_empty() {
            None
        } else {
            let export = upstream.export()?;
            revivals(state, &export)?
        };
        if let Some(queued) = queued {
            rest.get_or_insert_with(Changes::default).append(queued);
        }
        (state.pending, state.inbox) = (rest, None);
        state.vector.extend(through);
        save(path, state)?;
        if state.pending.is_none() {
            state.split = false;
            save(path, state)?;
            return Ok(counts);
        }
    }
}
