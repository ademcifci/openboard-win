//! Upstream's change lines, going up: cells that keep their clocks.

use crate::state::*;
use serde_json::{json, Map, Value};
use sha2::{Digest, Sha256};
use std::collections::{BTreeSet, HashMap};

pub fn hex16(text: &str) -> String {
    Sha256::digest(text.as_bytes()).iter().take(16).map(|b| format!("{b:02x}")).collect()
}

/// An export value as the server's column holds it.
fn column(value: &Value) -> Value {
    match value {
        Value::Bool(b) => json!(u8::from(*b)),
        Value::Array(items) => json!(items.iter().map(text).collect::<Vec<_>>().join(",")),
        other => other.clone(),
    }
}

fn or_empty(value: &Value) -> Value {
    if truthy(value) { value.clone() } else { json!("") }
}

fn strings(value: &Value) -> BTreeSet<String> {
    value.as_array().into_iter().flatten().map(|v| text(v).to_string()).collect()
}

/// Where the latest History row's `at` and `new_value` cells are, while it is a title or notes edit.
struct Typed {
    field: String,
    at: usize,
    new_value: usize,
}

struct Builder<'a> {
    state: &'a mut State,
    cells: Vec<Value>,
    orders: Vec<Value>,
    tombstones: Vec<Value>,
    typed: HashMap<String, Typed>,
}

impl Builder<'_> {
    /// The line's clock as a stamp: (h, device, n).
    fn stamp(&mut self, line: &Value) -> Result<(i64, String, i64), String> {
        let clock = text(&line["clock"]);
        let bad = || format!("bad clock in a change line: {clock}");
        let mut parts = clock.splitn(3, '-');
        let wall: i64 = parts.next().and_then(|x| x.parse().ok()).ok_or_else(bad)?;
        let counter = parts.next().and_then(|x| i64::from_str_radix(x, 16).ok()).ok_or_else(bad)?;
        let d = format!("{}{}", self.state.own(), parts.next().ok_or_else(bad)?);
        let n = self.state.counters.entry(d.clone()).or_insert(0);
        *n += 1;
        Ok((wall * 65536 + counter, d, *n))
    }

    fn cell(&mut self, entity: &str, r: &str, c: &str, v: &Value, line: &Value) -> Result<(), String> {
        let key = format!("{entity}|{r}|{c}");
        let v = column(v);
        let (h, d, n) = self.stamp(line)?;
        let mut new = json!({ "t": table(entity), "r": r, "c": c, "v": v, "h": h, "d": d, "n": n });
        // What this edit was made on top of, so the server does not report a sequential edit as a clash.
        if let Some(old) = self.state.stamps.get(&key) {
            if line["op"] == "set" && same(&old.v, &column(&line["old"])) {
                let mut seen = Map::new();
                seen.insert(old.d.clone(), json!(old.n));
                new["seen"] = Value::Object(seen);
            }
        }
        self.state.stamps.insert(key, Stamp { h, d, n, v });
        self.cells.push(new);
        Ok(())
    }

    /// One History row. As in the app, typing within a minute extends the last title or notes row.
    fn history(
        &mut self,
        line: &Value,
        field: &str,
        old: Value,
        new: Value,
        old_raw: &str,
        new_raw: &str,
    ) -> Result<(), String> {
        let task = text(&line["entity_id"]).to_string();
        let typing = field == "title" || field == "notes";
        let last = self.typed.remove(&task);
        if let Some(last) = last {
            if typing && last.field == field && int(&line["at"]) - int(&self.cells[last.at]["v"]) < 60_000 {
                self.cells[last.at]["v"] = line["at"].clone();
                self.cells[last.new_value]["v"] = new;
                self.typed.insert(task, last);
                return Ok(());
            }
        }
        let sync_id = hex16(&format!("{}|{field}", text(&line["id"])));
        let row = [
            ("present", Value::Null),
            ("task_id", line["entity_id"].clone()),
            ("at", line["at"].clone()),
            ("field", json!(field)),
            ("old_value", old),
            ("new_value", new),
            ("actor", json!("upstream")),
            ("old_raw", json!(old_raw)),
            ("new_raw", json!(new_raw)),
        ];
        let first = self.cells.len();
        for (c, v) in row {
            let (h, d, n) = self.stamp(line)?;
            self.cells.push(json!({ "t": "task_change", "r": sync_id, "c": c, "v": v, "h": h, "d": d, "n": n }));
        }
        if typing {
            self.typed.insert(task, Typed { field: field.into(), at: first + 2, new_value: first + 5 });
        }
        Ok(())
    }

    fn name(&self, id: &Value) -> Value {
        self.state.names.get(text(id)).cloned().unwrap_or_else(|| json!(""))
    }

    /// The History row for one edited task field, worded as the app words it.
    fn edited(&mut self, line: &Value) -> Result<(), String> {
        let (old, new) = (&line["old"], &line["new"]);
        match text(&line["field"]) {
            field @ ("title" | "notes") => self.history(line, field, or_empty(old), or_empty(new), "", ""),
            field @ ("kind" | "priority") => {
                let shown = |v: &Value| {
                    let v = text(v);
                    if v == "none" {
                        return json!("No priority");
                    }
                    let mut letters = v.chars();
                    let first: String = letters.next().map(|c| c.to_uppercase().collect()).unwrap_or_default();
                    json!(first + &letters.as_str().to_lowercase())
                };
                let label = if field == "kind" { "type" } else { field };
                self.history(line, label, shown(old), shown(new), "", "")
            }
            field @ ("due_date" | "commit_id" | "commit_date") => {
                let label = match field {
                    "due_date" => "due date",
                    "commit_id" => "commit ID",
                    _ => "commit date",
                };
                self.history(line, label, or_empty(old), or_empty(new), "", "")
            }
            field @ ("lane_id" | "module_id" | "cycle_id" | "parent_id") => {
                let label = if field == "lane_id" { "status" } else { &field[..field.len() - 3] };
                let (before, after) = (self.name(old), self.name(new));
                self.history(line, label, before, after, &old.to_string(), &new.to_string())
            }
            _ => Ok(()),
        }
    }

    fn line(&mut self, line: &Value) -> Result<(), String> {
        let (t, r, op) = (text(&line["entity"]), text(&line["entity_id"]), text(&line["op"]));
        if op == "order" {
            match text(&line["field"]) {
                field @ ("lanes" | "tasks") => {
                    let kind = if field == "lanes" { "project_lanes" } else { "lane_tasks" };
                    let (h, d, n) = self.stamp(line)?;
                    self.orders.push(json!({ "t": kind, "r": r, "ids": line["new"], "h": h, "d": d, "n": n }));
                }
                // The server keeps these orders on each row.
                field @ ("projects" | "pins") => {
                    for (index, id) in line["new"].as_array().into_iter().flatten().enumerate() {
                        self.cell(&field[..field.len() - 1], text(id), "sort_order", &json!(index), line)?;
                    }
                }
                _ => {}
            }
            return Ok(());
        }
        if !ENTITIES.contains(&t) {
            return Ok(()); // not carried
        }
        match op {
            "create" => {
                let mut row = line["new"].as_object().cloned().unwrap_or_default();
                row.shift_remove("id");
                row.shift_remove("label_ids");
                if t == "task" || t == "lane" {
                    row.shift_remove("sort_order"); // travels as an order
                }
                if t == "pin" {
                    let kind = row.shift_remove("kind").unwrap_or_default();
                    let item = row.shift_remove("item_id").unwrap_or_default();
                    for k in PIN_KINDS {
                        let target = if kind == k { item.clone() } else { Value::Null };
                        row.insert(format!("{k}_id"), target);
                    }
                }
                let mut full = Map::new();
                full.insert("present".into(), Value::Null);
                full.extend(row);
                // Local to each side: the server's own defaults, never upstream's values.
                if t == "project" {
                    full.insert("next_number".into(), json!(1));
                }
                if t == "task" {
                    for c in ["agent", "agent_session", "agent_claim"] {
                        full.insert(c.into(), json!(""));
                    }
                }
                for (c, v) in &full {
                    self.cell(t, r, c, v, line)?;
                }
                // Old rows are not news for History.
                if t == "task" && !truthy(&line["base"]) {
                    if truthy(&line["revive"]) {
                        self.history(line, "restored", json!(""), json!(""), "", "")?;
                    } else {
                        let lane = self.name(&line["new"]["lane_id"]);
                        self.history(line, "created", json!(""), lane, "", "")?;
                    }
                }
            }
            "set" if line["field"] == "label_ids" => {
                let (old, new) = (strings(&line["old"]), strings(&line["new"]));
                // A revival's labels line is the bridge's own, not an edit.
                if old != new && line.get("id").is_some() {
                    let shown = |ids: &BTreeSet<String>| {
                        let mut names: Vec<String> =
                            ids.iter().map(|x| text(&self.name(&json!(x))).to_string()).collect();
                        names.sort();
                        json!(names.join(", "))
                    };
                    let (before, after) = (shown(&old), shown(&new));
                    let (old_raw, new_raw) = (json!(old).to_string(), json!(new).to_string());
                    self.history(line, "labels", before, after, &old_raw, &new_raw)?;
                }
                for label in old.symmetric_difference(&new) {
                    let pair = format!("{r}|{label}");
                    let (h, d, n) = self.stamp(line)?;
                    self.state.pairs.insert(pair.clone(), h);
                    let newest = self.state.label_h.entry(r.to_string()).or_insert(0);
                    *newest = h.max(*newest);
                    let mut change = json!({ "t": "task_label", "r": pair, "h": h, "d": d, "n": n });
                    if new.contains(label) {
                        change["c"] = json!("present");
                        change["v"] = Value::Null;
                        self.cells.push(change);
                    } else {
                        self.tombstones.push(change);
                    }
                }
            }
            "set" => {
                self.cell(t, r, text(&line["field"]), &line["new"], line)?;
                if t == "task" {
                    self.edited(line)?;
                }
            }
            "archive" | "restore" => {
                let field = if t == "task" { "archived_at" } else { "archived" };
                // `at` of the line is when it was recorded, which is not always the task's archive time.
                let value = if t != "task" {
                    json!(op == "archive")
                } else if op == "restore" {
                    Value::Null
                } else if truthy(&line["archived_at"]) {
                    line["archived_at"].clone()
                } else {
                    line["at"].clone()
                };
                self.cell(t, r, field, &value, line)?;
                if t == "task" {
                    let what = if op == "archive" { "archived" } else { "restored" };
                    self.history(line, what, json!(""), json!(""), "", "")?;
                }
            }
            "delete" => {
                let (h, d, n) = self.stamp(line)?;
                self.tombstones.push(json!({ "t": table(t), "r": r, "h": h, "d": d, "n": n }));
            }
            _ => {}
        }
        Ok(())
    }
}

/// Upstream change lines as one change set.
pub fn to_changes(state: &mut State, lines: &[Value], export: &Value) -> Result<Changes, String> {
    // Kept in the state, so a row can still name a lane or label deleted in the same batch.
    for key in ["lanes", "labels", "modules", "cycles"] {
        for x in export[key].as_array().into_iter().flatten() {
            state.names.insert(text(&x["id"]).to_string(), x["name"].clone());
        }
    }
    // A parent is named as people see it: `WEB-12`.
    let keys: HashMap<&str, &str> =
        export["projects"].as_array().into_iter().flatten().map(|p| (text(&p["id"]), text(&p["key"]))).collect();
    for t in export["tasks"].as_array().into_iter().flatten() {
        let key = keys.get(text(&t["project_id"])).copied().unwrap_or("");
        state.names.insert(text(&t["id"]).to_string(), json!(format!("{key}-{}", t["number"])));
    }
    let mut builder =
        Builder { state, cells: vec![], orders: vec![], tombstones: vec![], typed: HashMap::new() };
    for line in lines {
        builder.line(line)?;
    }
    Ok(Changes {
        vector: Map::new(),
        cells: builder.cells,
        orders: builder.orders,
        tombstones: builder.tombstones,
    })
}
