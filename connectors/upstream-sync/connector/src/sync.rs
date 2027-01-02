//! One round: journal upstream's changes, push them, apply the server's, then move the cursors.

use crate::changes::to_changes;
use crate::io::{now_ms, random_hex, save, Server, Upstream};
use crate::lines::{refs, tasks_of, to_lines};
use crate::state::*;
use serde::Serialize;
use serde_json::{json, Value};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};

/// Bytes of changes in one request; the server refuses a body over 8 MiB.
const MAX_PUSH: usize = 4 << 20;
/// Server tables, parents first.
const RANK: [&str; 12] = [
    "project", "lane", "label", "module", "cycle", "task", "task_time_entry", "task_label", "item_link",
    "outside_link", "pin", "task_change",
];

#[derive(Serialize, Default)]
pub struct Counts {
    pub pushed: usize,
    pub applied: i64,
    older: i64,
    refused: i64,
    pub refusals: Vec<Value>,
    pub held: usize,
    /// A backup was found restored, on either side.
    pub restored: bool,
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
        // A module, cycle or parent the server deleted must not come back as a pointer on the revived task.
        let mut row = task.clone();
        for k in ["module_id", "cycle_id"] {
            if state.deleted.contains_key(text(&row[k])) {
                row[k] = Value::Null;
            }
        }
        // A parent that is live here is revived too, so it stays.
        let archived = |id: &Value| rows("tasks").any(|t| t["id"] == *id && truthy(&t["archived_at"]));
        if state.deleted.contains_key(text(&row["parent_id"])) && archived(&row["parent_id"]) {
            row["parent_id"] = Value::Null;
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
/// A row's cells stay together, but for a task's parent: it goes after every row, since the server refuses a
/// request naming a parent it has not got yet. Removed pins, links and labels go first, so a replacement does not clash
/// with what it replaces; other deletes go last, after whatever moved out of the deleted row.
fn split(changes: Changes, limit: usize) -> (Changes, Option<Changes>) {
    let mut rows: BTreeMap<(usize, String), Vec<Value>> = BTreeMap::new();
    let (parents, cells): (Vec<Value>, Vec<Value>) =
        changes.cells.into_iter().partition(|c| c["t"] == "task" && c["c"] == "parent_id" && !c["v"].is_null());
    for c in cells {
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
        .chain(parents.into_iter().map(|x| (Kind::Cells, vec![x])))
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

/// An order line for each lane that new tasks went into, and for each project that got new lanes.
///
/// Upstream records none for tasks that came in through `apply`, or for a new project's lanes, and
/// without one the server makes up an order and sends it back.
fn lane_orders(lines: &[Value], export: &Value) -> Vec<Value> {
    let newest = lines.iter().map(|x| text(&x["clock"])).max().unwrap_or("");
    let orders = |of: &str, key: &str, entity: &str, field: &str, rows: &str, owner: &str| {
        let owners: BTreeSet<&str> = lines
            .iter()
            .filter(|x| x["entity"] == of && x["op"] == "create")
            .map(|x| text(&x["new"][key]))
            .collect();
        owners
            .into_iter()
            .map(|id| {
                let mut listed: Vec<&Value> =
                    export[rows].as_array().into_iter().flatten().filter(|x| x[owner] == id).collect();
                listed.sort_by(|a, b| order(&a["sort_order"], &b["sort_order"]));
                json!({ "clock": newest, "entity": entity, "entity_id": id, "op": "order", "field": field,
                    "new": listed.iter().map(|x| &x["id"]).collect::<Vec<_>>() })
            })
            .collect::<Vec<_>>()
    };
    let mut made = orders("lane", "project_id", "project", "lanes", "lanes", "project_id");
    made.extend(orders("task", "lane_id", "lane", "tasks", "tasks", "lane_id"));
    made
}

/// What the first round sends besides `lines`; drops from `lines` the edits to rows that are gone.
///
/// Rows with no `create` in the feed go up as `create` lines at the oldest clock. An edit to such a row
/// that has since gone would reach the server with no row to land on, and it would refuse the page.
fn older_than_feed(feed: &[Value], lines: &mut Vec<Value>, export: &Value) -> Vec<Value> {
    let rows = |entity: &str| export[export_key(entity)].as_array().into_iter().flatten();
    let made: HashSet<&str> =
        feed.iter().filter(|x| x["op"] == "create").map(|x| text(&x["entity_id"])).collect();
    let here: HashSet<&str> = ENTITIES.iter().flat_map(|t| rows(t)).map(|row| text(&row["id"])).collect();
    lines.retain(|x| {
        let id = text(&x["entity_id"]);
        x["op"] == "delete" || id.is_empty() || made.contains(id) || here.contains(id)
    });
    let tasks: HashMap<&str, &Value> = rows("task").map(|t| (text(&t["id"]), &t["project_id"])).collect();
    let old: Vec<(&str, &Value)> = ENTITIES
        .iter()
        .flat_map(|t| rows(t).map(|row| (*t, row)))
        .filter(|(_, row)| !made.contains(text(&row["id"])))
        .collect();

    let line = |entity: &str, id: &Value, project: &Value, op: &str, counter: u8, rest: Value| {
        let mut line = json!({ "clock": format!("{:013}-{counter:04x}-base", 1), "entity": entity,
            "entity_id": id, "project_id": project, "op": op });
        if let (Some(line), Value::Object(rest)) = (line.as_object_mut(), rest) {
            line.extend(rest);
        }
        line
    };
    let mut base = vec![];
    for (entity, row) in &old {
        let id = &row["id"];
        let project = if *entity == "project" {
            id.clone()
        } else if truthy(&row["project_id"]) {
            row["project_id"].clone()
        } else {
            let task = if truthy(&row["source_item"]) { &row["source_item"] } else { &row["task_id"] };
            tasks.get(text(task)).map_or_else(|| json!(""), |p| (*p).clone())
        };
        let at = if truthy(&row["created_at"]) { row["created_at"].clone() } else { json!(0) };
        let rest = json!({ "new": row, "base": true, "id": format!("base:{}", text(id)), "at": at });
        base.push(line(entity, id, &project, "create", 0, rest));
        if *entity == "task" && truthy(&row["label_ids"]) {
            let labels: BTreeSet<&str> = row["label_ids"].as_array().into_iter().flatten().map(text).collect();
            let rest = json!({ "field": "label_ids", "old": [], "new": labels, "at": 0 });
            base.push(line(entity, id, &project, "set", 1, rest));
        }
    }
    let ordered = |entity: &str, key: &str, owner: &str| {
        let mut listed: Vec<&Value> = rows(entity).filter(|x| x[key] == owner).collect();
        listed.sort_by(|a, b| order(&a["sort_order"], &b["sort_order"]));
        listed.iter().map(|x| x["id"].clone()).collect::<Vec<_>>()
    };
    let owners = |entity: &str, key: &str| -> BTreeSet<&str> {
        old.iter().filter(|(t, _)| *t == entity).map(|(_, row)| text(&row[key])).collect()
    };
    for project in owners("lane", "project_id") {
        let rest = json!({ "field": "lanes", "new": ordered("lane", "project_id", project) });
        base.push(line("project", &json!(project), &json!(project), "order", 0, rest));
    }
    let covered: HashSet<&str> = lines
        .iter()
        .filter(|x| x["entity"] == "task" && x["op"] == "create")
        .map(|x| text(&x["new"]["lane_id"]))
        .collect();
    for lane in owners("task", "lane_id") {
        if !covered.contains(lane) {
            let rest = json!({ "field": "tasks", "new": ordered("task", "lane_id", lane) });
            base.push(line("lane", &json!(lane), &json!(""), "order", 0, rest));
        }
    }
    base
}

/// What a line writes: a newer one that writes the same makes a held one pointless.
fn replaces(line: &Value) -> (String, String, bool, String) {
    let op = text(&line["op"]);
    let what = match op {
        "archive" | "restore" => "archived",
        _ if truthy(&line["field"]) => text(&line["field"]),
        _ => op,
    };
    (text(&line["entity"]).into(), text(&line["entity_id"]).into(), op == "order", what.into())
}

/// Step 1: what upstream changed is stamped and saved before any request, so a retry sends the same stamps.
fn journal(upstream: &Upstream, state: &mut State, path: &str, restored: &mut bool) -> Result<(), String> {
    let read = |since: i64| {
        upstream
            .run(&["changes", "--since", &since.to_string()], None)?
            .lines()
            .map(serde_json::from_str::<Value>)
            .collect::<Result<Vec<_>, _>>()
            .map_err(|e| format!("openboard changes: {e}"))
    };
    let mut since = state.seq;
    let mut lines = read((since - 1).max(0))?;
    if since > 0 {
        // The last line read must still be there: a restored store has lost it, or has another in its place.
        let kept = lines.first().is_some_and(|x| int(&x["seq"]) == since && (state.last.is_empty() || x["id"] == state.last.as_str()));
        if kept {
            lines.remove(0);
        } else {
            state.rewind();
            // A new name for this side: what it sent before the backup must come back down.
            state.instance = random_hex(4)?;
            (*restored, since) = (true, 0);
            lines = read(0)?;
        }
    }
    let first = !state.based;
    if lines.is_empty() && !first {
        return Ok(());
    }
    if let Some(last) = lines.last() {
        state.seq = int(&last["seq"]);
        state.last = text(&last["id"]).into();
    }
    // Lines that came from the server are not echoed back, unless a restored server has lost them.
    let mut theirs: Vec<Value> = lines
        .iter()
        .filter(|x| state.resend || !state.ours.iter().any(|d| x["device"] == d.as_str()))
        .cloned()
        .collect();
    let export = upstream.export()?;
    let mut all = vec![];
    if first {
        let whole = if since == 0 { lines } else { read(0)? };
        all = older_than_feed(&whole, &mut theirs, &export);
        state.based = true;
    }
    archive_times(&mut theirs, &export);
    theirs.extend(lane_orders(&theirs, &export));
    all.append(&mut theirs);
    state.pending = Some(to_changes(state, &all, &export)?);
    state.resend = false;
    save(path, state)
}

pub fn sync(
    upstream: &Upstream,
    server: &Server,
    state: &mut State,
    token: &str,
    path: &str,
) -> Result<Counts, String> {
    let mut counts = Counts::default();
    let request = |state: &State, changes: Value| {
        let body = json!({ "protocol": PROTOCOL, "device": state.device, "vector": state.vector,
            "changes": changes });
        let (status, reply) = server.post("/v1/sync", &body, token)?;
        if status != 200 {
            return Err(format!("server {status}: {reply}"));
        }
        Ok(reply)
    };
    // Asked before anything is sent, which would put the mark back.
    if state.mark > 0 && state.went_back(&request(state, json!(Changes::default()))?["vector"]) {
        state.rewind();
        state.resend = true;
        counts.restored = true;
        save(path, state)?;
    }
    if state.pending.is_none() {
        journal(upstream, state, path, &mut counts.restored)?;
    }
    let seen = state.vector.clone();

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
        let new_project = changes.cells.iter().any(|c| c["t"] == "project" && c["c"] == "present");
        let reply = request(state, json!(changes))?;
        crash("after-push");
        counts.pushed += sent;

        let held_pages = state.inbox.is_some();
        let mut inbox = state.inbox.take().unwrap_or_default();
        collect(&mut inbox, &reply["changes"]);
        let through = reply["changes"]["through"].as_object().cloned().unwrap_or_default();
        // The reply is from before these changes: what the server does about a new project (a taken key is
        // changed) is only in the next one, and applying the two apart would rename the wrong project.
        if truthy(&reply["more"]) || new_project {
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
        let mut export = upstream.export()?;
        for entry in state.held.values() {
            // A row whose create was refused still takes the server's edits.
            let line = &entry["line"];
            if line["op"] == "create" {
                if let Some(rows) = export[export_key(text(&line["entity"]))].as_array_mut() {
                    if rows.iter().all(|x| x["id"] != line["entity_id"]) {
                        rows.push(line["new"].clone());
                    }
                }
            }
        }
        let lines = to_lines(state, &inbox, &export, &unsent);
        let gone: HashSet<&str> = inbox.tombstones.values().map(|x| text(&x["r"])).collect();
        let coming: HashSet<_> = lines.iter().map(replaces).collect();
        state.held.retain(|_, entry| {
            let line = &entry["line"];
            !gone.contains(text(&line["entity_id"])) && !coming.contains(&replaces(line))
        });
        // Pages already held stay in the state until the cursors move: their own cursor has moved past them.
        state.inbox = held_pages.then_some(inbox);
        let now = now_ms();
        // A link refused as a loop goes last, after what may break the loop; a refused create goes first.
        let (last, mut ordered): (Vec<Value>, Vec<Value>) = state
            .held
            .values()
            .filter(|entry| int(&entry["due"]) <= now)
            .map(|entry| entry["line"].clone())
            .partition(|line| line["entity"] == "link");
        ordered.extend(lines);
        ordered.extend(last);
        // A key is given up before another project arrives with it, so upstream renames nothing itself.
        ordered.sort_by_key(|x| !(x["entity"] == "project" && x["op"] == "set" && x["field"] == "key"));
        let lines = ordered;
        let mut reasons: HashMap<String, String> = HashMap::new();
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
                reasons.insert(text(&refusal["id"]).into(), text(&refusal["reason"]).into());
                counts.refusals.push(refusal.clone());
            }
        }
        crash("after-apply");
        for line in lines {
            let id = text(&line["id"]).to_string();
            let entry = state.held.shift_remove(&id);
            let Some(reason) = reasons.get(&id) else { continue };
            let tries = entry.map_or(0, |e| int(&e["tries"]) + 1);
            // Again next round, then ever less often: upstream writes a History row for each refusal.
            let wait = if tries == 0 || reason.contains("blocking cycle") {
                0
            } else {
                (60_000_i64 << (tries - 1).min(20)).min(86_400_000)
            };
            state.held.insert(id, json!({ "line": line, "tries": tries, "due": now + wait }));
        }
        counts.held = state.held.len();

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
            if counts.pushed > 0 || state.vector != seen {
                // Left on the server after anything happened, so a later restore of an older copy shows.
                let (mark, receipt) = state.next_mark(now_ms());
                let mut changes = json!(Changes::default());
                (changes["vector"], changes["through"]) = (receipt.clone(), receipt);
                request(state, changes)?;
                state.mark = mark;
                save(path, state)?;
            }
            return Ok(counts);
        }
    }
}
