//! The server's changes, coming down: change lines for `openboard apply`.

use crate::changes::hex16;
use crate::io::now_ms;
use crate::state::*;
use indexmap::IndexMap;
use serde_json::{json, Map, Value};
use std::collections::{BTreeSet, HashMap, HashSet};

type Rows = HashMap<&'static str, IndexMap<String, Value>>;

/// The rows a pin or link needs, as (entity, id).
pub fn refs(entity: &str, row: &Value) -> Vec<(String, String)> {
    match entity {
        "pin" => vec![(text(&row["kind"]).into(), text(&row["item_id"]).into())],
        "outside" | "time" => vec![("task".into(), text(&row["task_id"]).into())],
        "link" => ["source_item", "target_item"]
            .iter()
            .filter(|k| truthy(&row[**k]))
            .map(|k| ("task".into(), text(&row[*k]).into()))
            .collect(),
        _ => vec![],
    }
}

pub fn tasks_of(entity: &str, row: &Value) -> BTreeSet<String> {
    refs(entity, row).into_iter().filter(|(kind, _)| kind == "task").map(|(_, id)| id).collect()
}

/// Two pins or links that share any of these keys clash.
fn clash_keys(entity: &str, row: &Value) -> Vec<String> {
    let key = |parts: &[&str]| json!(parts.iter().map(|k| &row[*k]).collect::<Vec<_>>()).to_string();
    match entity {
        "time" => vec![],
        "outside" => ["outside_id", "task_id"].iter().map(|k| format!("{k}{}", key(&["connector", k]))).collect(),
        "pin" => vec![key(&["kind", "item_id"])],
        _ => vec![key(&["source_item", "kind", "target_item", "target_ref"])],
    }
}

fn project_of(here: &Rows, entity: &str, row: &Value, id: &str) -> String {
    match entity {
        "project" => id.into(),
        "link" | "outside" | "time" => tasks_of(entity, row)
            .iter()
            .next()
            .and_then(|task| here["task"].get(task))
            .map_or_else(String::new, |task| text(&task["project_id"]).into()),
        _ => text(&row["project_id"]).into(),
    }
}

/// One change line, stamped as a made-up device so upstream's echo of it can be told from a real edit.
#[allow(clippy::too_many_arguments)]
fn push(
    state: &mut State,
    lines: &mut Vec<Value>,
    stamped: &Value,
    entity: &str,
    entity_id: &str,
    project_id: &str,
    op: &str,
    rest: Value,
) {
    let h = int(&stamped["h"]);
    let (wall, counter) = (h >> 16, h & 0xFFFF);
    let device = hex16(text(&stamped["d"]))[..16].to_string();
    if !state.ours.contains(&device) {
        state.ours.push(device.clone());
    }
    let mut line = json!({
        "id": format!("{device}:{}", int(&stamped["n"])),
        "clock": format!("{wall:013}-{counter:04x}-{device}"),
        "at": wall, "device": device, "actor": "sync", "entity": entity,
        "entity_id": entity_id, "project_id": project_id, "op": op,
    });
    if let (Some(line), Value::Object(rest)) = (line.as_object_mut(), rest) {
        line.extend(rest);
    }
    lines.push(line);
}

/// The first of the largest by (h, n).
fn newest(cells: &[Value]) -> &Value {
    let rank = |c: &Value| (int(&c["h"]), int(&c["n"]));
    cells.iter().skip(1).fold(&cells[0], |best, c| if rank(c) > rank(best) { c } else { best })
}

/// Server cells the bridge did not push, as change lines for upstream. `unsent` names the lists whose
/// order is still waiting to go up: the server's order for them is about to be replaced.
pub fn to_lines(state: &mut State, inbox: &Inbox, export: &Value, unsent: &HashSet<String>) -> Vec<Value> {
    let own = state.own();
    let mine = |x: &Value| text(&x["d"]).starts_with(&own);
    let mut here: Rows = ENTITIES
        .iter()
        .map(|t| {
            let rows = export[export_key(t)].as_array().into_iter().flatten();
            (*t, rows.map(|row| (text(&row["id"]).to_string(), row.clone())).collect())
        })
        .collect();
    let renamed = |items: &IndexMap<String, Value>| {
        items
            .values()
            .map(|x| {
                let mut x = x.clone();
                x["t"] = json!(name_of(text(&x["t"])));
                x
            })
            .collect::<Vec<Value>>()
    };
    let (all_cells, tombstones) = (renamed(&inbox.cells), renamed(&inbox.tombstones));
    let mut lines = vec![];
    // (order, project) -> a stamp that moved one of its rows
    let mut moved: IndexMap<(&str, String), Value> = IndexMap::new();
    // task created by these lines -> its clock, which its labels must follow
    let mut born: HashMap<String, i64> = HashMap::new();
    // task -> the cell that gives it a parent, or takes it away
    let mut parents: IndexMap<String, Value> = IndexMap::new();
    // pin or link entity -> clash key -> ids, so each new one is not compared with all of them
    let mut taken: HashMap<&str, HashMap<String, BTreeSet<String>>> = HashMap::new();
    for t in ATTACHED {
        let keys = taken.entry(t).or_default();
        for (id, row) in &here[t] {
            for key in clash_keys(t, row) {
                keys.entry(key).or_default().insert(id.clone());
            }
        }
    }

    for tomb in &tombstones {
        if ENTITIES.contains(&text(&tomb["t"])) && !mine(tomb) {
            state.deleted.insert(text(&tomb["r"]).into(), int(&tomb["h"]));
        }
    }

    let mut rows: IndexMap<(usize, String), Vec<Value>> = IndexMap::new();
    for c in all_cells.iter() {
        let Some(index) = ENTITIES.iter().position(|t| c["t"] == *t) else { continue };
        rows.entry((index, text(&c["r"]).into())).or_default().push(c.clone());
        if !mine(c) {
            let key = format!("{}|{}|{}", text(&c["t"]), text(&c["r"]), text(&c["c"]));
            // The reply is from before this request: a position upstream has since changed is stale.
            if c["c"] == "sort_order" && state.stamps.get(&key).is_some_and(|s| int(&c["h"]) < s.h) {
                continue;
            }
            let stamp =
                Stamp { h: int(&c["h"]), d: text(&c["d"]).into(), n: int(&c["n"]), v: c["v"].clone() };
            state.stamps.insert(key, stamp);
        }
    }

    rows.sort_by(|a, _, b, _| a.0.cmp(&b.0));
    for ((index, r), mut cells) in rows {
        let t = ENTITIES[index];
        cells.retain(|c| !mine(c));
        if t == "project" || t == "pin" {
            let sent = state.stamps.get(&format!("{t}|{r}|sort_order")).map(|s| s.h);
            cells.retain(|c| !(c["c"] == "sort_order" && sent.is_some_and(|h| int(&c["h"]) < h)));
        }
        if cells.is_empty() {
            continue;
        }
        let local: &[&str] = match t {
            "project" => &["present", "next_number"],
            "task" => &["present", "agent", "agent_session", "agent_claim"],
            _ => &["present"],
        };
        let mut values: Map<String, Value> = cells
            .iter()
            .filter(|c| !local.contains(&text(&c["c"])))
            .map(|c| (text(&c["c"]).to_string(), c["v"].clone()))
            .collect();
        if let Some(v) = values.get_mut("archived") {
            *v = json!(truthy(v));
        }
        if let Some(v) = values.get_mut("theme_colors") {
            *v = json!(text(v).split(',').filter(|x| !x.is_empty()).collect::<Vec<_>>());
        }
        let Some(old) = here[t].get(&r).cloned() else {
            // A new row always has `present`. Without it this is an edit to a row deleted meanwhile.
            if !cells.iter().any(|c| c["c"] == "present") {
                continue;
            }
            let mut row = Map::new();
            row.insert("id".into(), json!(r));
            row.extend(values);
            if t == "task" {
                row.insert("label_ids".into(), json!([]));
                // Upstream drops a parent it has not got yet, so it follows once every task is there.
                row.shift_remove("parent_id");
                if let Some(c) = cells.iter().find(|c| c["c"] == "parent_id" && truthy(&c["v"])) {
                    parents.insert(r.clone(), c.clone());
                }
            }
            if t == "pin" {
                let targets: Vec<(&str, Value)> = PIN_KINDS
                    .iter()
                    .map(|k| (*k, row.shift_remove(&format!("{k}_id")).unwrap_or_default()))
                    .collect();
                let Some((kind, item)) = targets.into_iter().find(|(_, v)| truthy(v)) else { continue };
                row.insert("kind".into(), json!(kind));
                row.insert("item_id".into(), item);
            }
            if t != "link" && t != "outside" && t != "time" {
                row.entry("sort_order").or_insert(json!(0));
            }
            let row = Value::Object(row);
            // The parent's own line takes its cell's id, so the create must not.
            let own: Vec<Value> = cells.iter().filter(|c| c["c"] != "parent_id").cloned().collect();
            let newest = newest(&own).clone();
            if ATTACHED.contains(&t) {
                // Its target was deleted upstream meanwhile.
                let gone = |(kind, id): &(String, String)| {
                    here.get(kind.as_str()).is_none_or(|rows| !rows.contains_key(id))
                };
                if refs(t, &row).iter().any(gone) {
                    continue;
                }
                let keys = clash_keys(t, &row);
                let twins: BTreeSet<String> =
                    keys.iter().filter_map(|k| taken[t].get(k)).flatten().cloned().collect();
                if twins.iter().any(|id| *id < r) {
                    continue; // the server keeps ours and will drop this one
                }
                for id in twins {
                    let Some(twin) = here[t].get(&id).cloned() else { continue };
                    let now = json!({ "h": int(&newest["h"]).max(now_ms() * 65536), "d": "clash", "n": newest["n"] });
                    let project = project_of(&here, t, &twin, &id);
                    push(state, &mut lines, &now, t, &id, &project, "delete", json!({}));
                    if let Some(rows) = here.get_mut(t) {
                        rows.shift_remove(&id);
                    }
                    for key in clash_keys(t, &twin) {
                        if let Some(ids) = taken.get_mut(t).and_then(|keys| keys.get_mut(&key)) {
                            ids.remove(&id);
                        }
                    }
                }
                for key in keys {
                    taken.entry(t).or_default().entry(key).or_default().insert(r.clone());
                }
            }
            if let Some(rows) = here.get_mut(t) {
                rows.insert(r.clone(), row.clone());
            }
            born.insert(r.clone(), int(&newest["h"]));
            let project = project_of(&here, t, &row, &r);
            push(state, &mut lines, &newest, t, &r, &project, "create", json!({ "new": row }));
            continue;
        };
        let project = project_of(&here, t, &old, &r);
        if t == "project" || t == "pin" {
            for c in &cells {
                if c["c"] == "sort_order" && !same(&c["v"], &old["sort_order"]) {
                    if let Some(row) = here.get_mut(t).and_then(|rows| rows.get_mut(&r)) {
                        row["sort_order"] = c["v"].clone();
                    }
                    let list = if t == "project" { ("projects", String::new()) } else { ("pins", project.clone()) };
                    moved.insert(list, c.clone());
                }
            }
            if t == "pin" {
                continue;
            }
        }
        // A move sets completed_at itself, so the lane goes first and the real time lands on top.
        cells.sort_by_key(|c| c["c"] != "lane_id");
        for c in &cells {
            let field = text(&c["c"]);
            let before = here[t].get(&r).map_or(Value::Null, |row| row[field].clone());
            // Positions never travel as a field: projects and pins go as orders, lanes and tasks have their own.
            let Some(value) = values.get(field) else { continue };
            if field == "sort_order" || same(&before, value) {
                continue;
            }
            if field == "parent_id" {
                parents.insert(r.clone(), c.clone());
                continue;
            }
            // Deleted upstream meanwhile: the reply can still point a task at it.
            if (field == "module_id" || field == "cycle_id")
                && truthy(value)
                && !here[&field[..field.len() - 3]].contains_key(text(value))
            {
                continue;
            }
            match field {
                // upstream takes the archive time from the line's `at`
                "archived_at" if truthy(value) => {
                    push(state, &mut lines, c, t, &r, &project, "archive", json!({ "at": value }))
                }
                "archived_at" => push(state, &mut lines, c, t, &r, &project, "restore", json!({})),
                "archived" => {
                    let op = if truthy(value) { "archive" } else { "restore" };
                    push(state, &mut lines, c, t, &r, &project, op, json!({}))
                }
                _ => {
                    let rest = json!({ "field": field, "old": before, "new": value });
                    push(state, &mut lines, c, t, &r, &project, "set", rest)
                }
            }
        }
    }

    // A deleted parent lets go of its children on the server without a cell to say so.
    let fresh: HashSet<&str> = tombstones.iter().filter(|x| !mine(x)).map(|x| text(&x["r"])).collect();
    let now = now_ms() * 65536;
    for (n, (id, task)) in here["task"].iter().enumerate() {
        let parent = text(&task["parent_id"]);
        let archived = here["task"].get(parent).is_some_and(|p| truthy(&p["archived_at"]));
        if state.deleted.contains_key(parent)
            && (archived || fresh.contains(parent))
            && !state.deleted.contains_key(id)
            && !parents.contains_key(id)
        {
            parents.insert(id.clone(), json!({ "h": now, "d": "orphan", "n": now + n as i64, "v": null }));
        }
    }
    // Parents, after every task they name; the ones taken away first, so no loop forms on the way.
    parents.sort_by(|_, a, _, b| truthy(&a["v"]).cmp(&truthy(&b["v"])));
    for (id, cell) in &parents {
        let (Some(task), value) = (here["task"].get(id), &cell["v"]) else { continue };
        // Deleted upstream meanwhile.
        if task["parent_id"] == *value || (truthy(value) && !here["task"].contains_key(text(value))) {
            continue;
        }
        let mut stamped = cell.clone();
        stamped["h"] = json!(int(&cell["h"]).max(born.get(id).copied().unwrap_or(0) + 1));
        let project = text(&task["project_id"]).to_string();
        let rest = json!({ "field": "parent_id", "old": task["parent_id"], "new": value });
        push(state, &mut lines, &stamped, "task", id, &project, "set", rest);
    }

    // Labels, after the rows they join: the newest server add or remove of each pair.
    let mut pairs: IndexMap<String, (&Value, bool)> = IndexMap::new();
    for (on, items) in [(true, &all_cells), (false, &tombstones)] {
        for x in items {
            let pair = text(&x["r"]);
            if x["t"] == "task_label"
                && !mine(x)
                && int(&x["h"]) >= state.pairs.get(pair).copied().unwrap_or(0)
                && pairs.get(pair).is_none_or(|(other, _)| int(&x["h"]) > int(&other["h"]))
            {
                pairs.insert(pair.into(), (x, on));
            }
        }
    }
    let mut by_task: IndexMap<&str, Vec<(&str, &Value, bool)>> = IndexMap::new();
    for (pair, (change, on)) in &pairs {
        if let Some((task, label)) = pair.split_once('|') {
            by_task.entry(task).or_default().push((label, change, *on));
        }
    }
    for (task, edits) in by_task {
        // A deleted task keeps its labels on the archived copy upstream.
        if state.deleted.contains_key(task) {
            continue;
        }
        let Some(row) = here["task"].get(task) else { continue };
        let old: BTreeSet<String> =
            row["label_ids"].as_array().into_iter().flatten().map(|v| text(v).to_string()).collect();
        let mut new = old.clone();
        for (label, _, on) in &edits {
            if !on {
                new.remove(*label);
            } else if here["label"].contains_key(*label) {
                new.insert((*label).into());
            }
        }
        if new != old {
            let Some(newest) = edits.iter().map(|e| e.1).max_by_key(|x| int(&x["h"])) else { continue };
            // The server has already merged what upstream sent, so this must not lose to it.
            let h = int(&newest["h"])
                .max(state.label_h.get(task).copied().unwrap_or(0) + 1)
                .max(born.get(task).copied().unwrap_or(0) + 1);
            let mut stamped = newest.clone();
            stamped["h"] = json!(h);
            let project = text(&row["project_id"]).to_string();
            let rest = json!({ "field": "label_ids", "old": old, "new": new });
            push(state, &mut lines, &stamped, "task", task, &project, "set", rest);
        }
    }

    for ((field, project), stamped) in moved {
        let (entity, tie) = if field == "projects" { ("project", "created_at") } else { ("pin", "id") };
        let mut listed: Vec<&Value> = here[entity]
            .values()
            .filter(|x| field == "projects" || x["project_id"] == project.as_str())
            .collect();
        listed.sort_by(|a, b| order(&a["sort_order"], &b["sort_order"]).then_with(|| order(&a[tie], &b[tie])));
        let ids: Vec<&Value> = listed.iter().map(|x| &x["id"]).collect();
        let rest = json!({ "field": field, "old": [], "new": ids });
        push(state, &mut lines, &stamped, "project", &project, &project, "order", rest);
    }

    for change in inbox.orders.values() {
        let key = format!("{}|{}", text(&change["t"]), text(&change["r"]));
        if mine(change) || unsent.contains(&key) || int(&change["h"]) < state.order_h.get(&key).copied().unwrap_or(0)
        {
            continue;
        }
        let (entity, field) =
            if change["t"] == "project_lanes" { ("project", "lanes") } else { ("lane", "tasks") };
        let id = text(&change["r"]);
        if let Some(owner) = here[entity].get(id) {
            let project = if entity == "project" { id.to_string() } else { text(&owner["project_id"]).into() };
            let rest = json!({ "field": field, "old": [], "new": change["ids"] });
            // Upstream ignores an order older than the row it orders, and the server's can be.
            let mut stamped = change.clone();
            stamped["h"] = json!(int(&change["h"]).max(born.get(id).copied().unwrap_or(0) + 1));
            push(state, &mut lines, &stamped, entity, id, &project, "order", rest);
        }
    }
    for tomb in &tombstones {
        let t = text(&tomb["t"]);
        if !ENTITIES.contains(&t) || mine(tomb) {
            continue;
        }
        let id = text(&tomb["r"]);
        let Some(old) = here[t].get(id) else { continue };
        // A deleted task keeps its pins and links on the archived copy upstream.
        if ATTACHED.contains(&t) && tasks_of(t, old).iter().any(|task| state.deleted.contains_key(task)) {
            continue;
        }
        let project = project_of(&here, t, old, id);
        push(state, &mut lines, tomb, t, id, &project, "delete", json!({}));
    }
    lines
}
