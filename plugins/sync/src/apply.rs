use std::collections::{BTreeMap, BTreeSet, HashSet};

use rusqlite::{Connection, OptionalExtension, params, params_from_iter, types::Value};
use serde::Serialize;

use super::{
    ChangeSet, ORDERS, RELAY_PREFIX, Stamp, TABLES, Tomb, bump, cell_cols, in_tx, keys, own_device, require_enabled,
    stamp, where_keys,
};
use openboard_core::CoreError;
use openboard_core::plugin_api as db;
use openboard_core::{TaskItem, TaskStatus};

#[derive(Default, Serialize)]
struct Summary {
    cells_applied: usize,
    cells_lost: usize,
    rows_inserted: usize,
    rows_deleted: usize,
    tombstones: usize,
    /// Cells of rows this store has no way to build (it never saw the row's `present` cell).
    skipped: usize,
    orphans_removed: usize,
    renumbered: Vec<Renumbered>,
    rescued: Vec<String>,
    /// Tasks whose title or notes lost to a remote value; the local text is kept in History.
    conflicts: Vec<Conflict>,
    /// Pins and links dropped because another with the same target and a lower id exists.
    clashes: Vec<String>,
    failed: Vec<String>,
    #[serde(skip)]
    incomplete: bool,
}

#[derive(Serialize)]
struct Renumbered {
    task: String,
    from: i64,
    to: i64,
}

#[derive(Serialize)]
struct Conflict {
    task: String,
    field: String,
}

type Columns = BTreeMap<&'static str, Vec<String>>;

pub(crate) fn apply(conn: &Connection, json: &str) -> Result<String, CoreError> {
    let set: ChangeSet = serde_json::from_str(json).map_err(|e| crate::invalid(format!("Not a change set: {e}")))?;
    require_enabled(conn)?;
    if set
        .cells
        .iter()
        .map(|c| &c.d)
        .chain(set.orders.iter().map(|o| &o.d))
        .chain(set.tombstones.iter().map(|t| &t.d))
        .any(|d| d.starts_with(RELAY_PREFIX))
    {
        return Err(crate::invalid("The other PC sent a reserved sync device id."));
    }
    if set.through.as_ref().is_some_and(|v| {
        v.iter().any(|(d, n)| !d.starts_with(RELAY_PREFIX) || *n < 0 || *n > set.vector.get(d).copied().unwrap_or(0))
    }) {
        return Err(crate::invalid("The sync page receipt exceeds the sender's known changes."));
    }
    // Names go into SQL below, so a change set from another device must name only what this store has.
    let mut columns = Columns::new();
    for t in TABLES {
        columns.insert(t, cell_cols(conn, t)?);
    }
    let row_ok = |t: &str, r: &str| r.split('|').count() == keys(t).len();
    for c in &set.cells {
        if c.seen.iter().any(|(device, counter)| device.starts_with(RELAY_PREFIX) || *counter < 0) {
            return Err(crate::invalid("The other PC sent invalid cell history."));
        }
        let known = columns.get(c.t.as_str()).is_some_and(|cols| cols.contains(&c.c));
        if !known || !row_ok(&c.t, &c.r) {
            return Err(crate::invalid(format!(
                "The other PC has a newer OpenBoard (it sends {}.{}, which this one does not know). Update OpenBoard on this PC.",
                c.t, c.c
            )));
        }
    }
    for t in &set.tombstones {
        if !TABLES.contains(&t.t.as_str()) || !row_ok(&t.t, &t.r) {
            return Err(crate::invalid(format!(
                "The other PC has a newer OpenBoard (it sends the table {}, which this one does not know). Update OpenBoard on this PC.",
                t.t
            )));
        }
    }
    if let Some(o) = set.orders.iter().find(|o| !ORDERS.contains(&o.t.as_str())) {
        return Err(crate::invalid(format!(
            "The other PC has a newer OpenBoard (it sends the order {}, which this one does not know). Update OpenBoard on this PC.",
            o.t
        )));
    }
    if set.cells.is_empty()
        && set.orders.is_empty()
        && set.tombstones.is_empty()
        && set.through.as_ref().is_none_or(|v| v.is_empty())
    {
        // Writing nothing keeps `PRAGMA data_version` still, so two settled peers do not wake each other for ever.
        return Ok(serde_json::to_string(&Summary::default()).expect("a summary serializes"));
    }
    let summary = in_tx(conn, |tx| run(tx, &set))?;
    Ok(serde_json::to_string(&summary).expect("a summary serializes"))
}

fn cell_stamp(tx: &Connection, t: &str, r: &str, c: &str) -> Result<Option<Stamp>, CoreError> {
    Ok(tx
        .prepare_cached(
            "SELECT x.hlc, d.id FROM obsync_cell x JOIN obsync_device d ON d.n = x.dev WHERE x.tbl = ?1 AND x.row_id = ?2 AND x.col = ?3",
        )?
        .query_row(params![t, r, c], |row| Ok((row.get(0)?, row.get(1)?)))
        .optional()?)
}

fn tomb_stamp(tx: &Connection, t: &str, r: &str) -> Result<Option<Stamp>, CoreError> {
    Ok(tx
        .prepare_cached(
            "SELECT x.hlc, d.id FROM obsync_tombstone x JOIN obsync_device d ON d.n = x.dev WHERE x.tbl = ?1 AND x.row_id = ?2",
        )?
        .query_row(params![t, r], |row| Ok((row.get(0)?, row.get(1)?)))
        .optional()?)
}

fn put_cell(tx: &Connection, t: &str, r: &str, c: &str, h: i64, d: &str, n: i64) -> Result<(), CoreError> {
    tx.prepare_cached(
        "INSERT INTO obsync_cell VALUES (?1, ?2, ?3, ?4, (SELECT n FROM obsync_device WHERE id = ?5), ?6)
         ON CONFLICT (tbl, row_id, col) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter",
    )?
    .execute(params![t, r, c, h, d, n])?;
    Ok(())
}

fn put_tomb(tx: &Connection, t: &Tomb) -> Result<(), CoreError> {
    tx.execute(
        "INSERT INTO obsync_tombstone VALUES (?1, ?2, ?3, (SELECT n FROM obsync_device WHERE id = ?4), ?5)
         ON CONFLICT (tbl, row_id) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter",
        params![t.t, t.r, t.h, t.d, t.n],
    )?;
    Ok(())
}

/// A tombstone written by this store, for a row a remote batch brought in that must not exist (unique clash).
fn local_tombstone(tx: &Connection, t: &str, r: &str) -> Result<(), CoreError> {
    bump(tx, 1)?;
    tx.execute(
        "INSERT INTO obsync_tombstone SELECT ?1, ?2, hlc, dev, counter FROM obsync_self WHERE true
         ON CONFLICT (tbl, row_id) DO UPDATE SET hlc = excluded.hlc, dev = excluded.dev, counter = excluded.counter",
        params![t, r],
    )?;
    Ok(())
}

/// Gives every cell of a row a fresh stamp, so a row that peers deleted is sent whole and is newer than the tombstone.
fn restamp(tx: &Connection, t: &str, r: &str) -> Result<(), CoreError> {
    bump(tx, 1)?;
    tx.execute("INSERT INTO obsync_causal SELECT c.tbl, c.row_id, c.col, d.id, c.counter FROM obsync_cell c JOIN obsync_device d ON d.n = c.dev WHERE c.tbl = ?1 AND c.row_id = ?2 ON CONFLICT(tbl, row_id, col, device) DO UPDATE SET counter = max(counter, excluded.counter)", params![t, r])?;
    tx.execute(
        "UPDATE obsync_cell SET hlc = (SELECT hlc FROM obsync_self), dev = (SELECT dev FROM obsync_self),
            counter = (SELECT counter FROM obsync_self) WHERE tbl = ?1 AND row_id = ?2",
        params![t, r],
    )?;
    Ok(())
}

fn set_applying(tx: &Connection, on: bool) -> Result<(), CoreError> {
    tx.execute("UPDATE obsync_self SET applying = ?1", [on])?;
    Ok(())
}

fn to_sql(v: &serde_json::Value) -> Result<Value, CoreError> {
    use serde_json::Value as J;
    Ok(match v {
        J::Null => Value::Null,
        J::Bool(b) => Value::Integer(i64::from(*b)),
        J::Number(n) => n.as_i64().map_or_else(|| Value::Real(n.as_f64().unwrap_or_default()), Value::Integer),
        J::String(s) => Value::Text(s.clone()),
        _ => return Err(crate::invalid("A cell value must be null, a number or a string.")),
    })
}

fn row_exists(tx: &Connection, t: &str, r: &str) -> Result<bool, CoreError> {
    let parts: Vec<&str> = r.split('|').collect();
    Ok(tx
        .prepare_cached(&format!("SELECT EXISTS (SELECT 1 FROM {t} WHERE {})", where_keys(t)))?
        .query_row(params_from_iter(parts.iter()), |row| row.get(0))?)
}

fn violations(tx: &Connection) -> Result<Vec<(String, i64, String)>, CoreError> {
    let mut statement = tx.prepare("PRAGMA foreign_key_check")?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

/// The row that already holds the same unique target as a pin or link about to be inserted.
fn clash_with(tx: &Connection, t: &str, id: &str, v: &BTreeMap<&str, Value>) -> Result<Option<String>, CoreError> {
    let get = |k: &str| v.get(k).cloned().unwrap_or(Value::Null);
    let found = match t {
        "pin" => tx
            .query_row(
                "SELECT id FROM pin WHERE coalesce(task_id, cycle_id, module_id) = coalesce(?1, ?2, ?3) AND id <> ?4",
                params![get("task_id"), get("cycle_id"), get("module_id"), id],
                |r| r.get(0),
            )
            .optional()?,
        "item_link" => tx
            .query_row(
                "SELECT id FROM item_link WHERE source_item = ?1 AND kind = ?2
                   AND coalesce(target_item, target_ref) = coalesce(?3, ?4) AND id <> ?5",
                params![get("source_item"), get("kind"), get("target_item"), get("target_ref"), id],
                |r| r.get(0),
            )
            .optional()?,
        // Two PCs that each imported the same outside issue (or linked the same task to one connector) made two rows.
        "outside_link" => tx
            .query_row(
                "SELECT id FROM outside_link WHERE id <> ?3 AND ((connector = ?1 AND outside_id = ?2) OR (task_id = ?4 AND connector = ?1))",
                params![get("connector"), get("outside_id"), id, get("task_id")],
                |r| r.get(0),
            )
            .optional()?,
        _ => None,
    };
    Ok(found)
}

#[derive(Default)]
struct Touched {
    lanes: BTreeSet<String>,
    projects: BTreeSet<String>,
    /// Tasks and lanes that came in or moved in: not part of the order a winning cell may describe.
    arrived: HashSet<String>,
    winners: BTreeMap<(String, String), Vec<String>>,
    next_numbers: Vec<(String, i64)>,
    conflicts: Vec<(String, String, String)>,
    /// Labels and blocking links that came in: each may break a rule the app keeps (one label per name, no loop).
    labels: BTreeSet<String>,
    links: BTreeSet<String>,
    /// Tasks that got a parent: each may close a loop.
    parents: BTreeSet<String>,
    /// Assignments of a label since merged away: (task, the label that stayed).
    relabel: Vec<(String, String)>,
}

fn run(tx: &Connection, set: &ChangeSet) -> Result<Summary, CoreError> {
    let mut s = Summary::default();
    let baseline: HashSet<(String, i64)> = violations(tx)?.into_iter().map(|(child, row, _)| (child, row)).collect();
    tx.execute_batch("PRAGMA defer_foreign_keys = ON")?;
    let max_hlc = set
        .cells
        .iter()
        .map(|c| c.h)
        .chain(set.orders.iter().map(|o| o.h))
        .chain(set.tombstones.iter().map(|t| t.h))
        .max();
    tx.execute("UPDATE obsync_self SET applying = 1, hlc = max(hlc, ?1)", [max_hlc.unwrap_or(0)])?;
    let devices = set
        .cells
        .iter()
        .map(|c| &c.d)
        .chain(set.orders.iter().map(|o| &o.d))
        .chain(set.tombstones.iter().map(|t| &t.d));
    for d in devices {
        tx.execute("INSERT OR IGNORE INTO obsync_device (id) VALUES (?1)", [d])?;
    }
    let own = own_device(tx)?.unwrap_or_default();
    let mut touched = Touched::default();

    // Tombstones first, so the cells of rows that were deleted are skipped below.
    for t in &set.tombstones {
        if tomb_stamp(tx, &t.t, &t.r)?.is_none_or(|mine| mine < (t.h, t.d.clone())) {
            put_tomb(tx, t)?;
        }
        s.tombstones += 1;
    }

    let mut rows: BTreeMap<(usize, &str), Vec<&super::Cell>> = BTreeMap::new();
    for c in &set.cells {
        let order = TABLES.iter().position(|t| *t == c.t).expect("validated");
        rows.entry((order, c.r.as_str())).or_default().push(c);
    }
    for ((_, r), cells) in rows {
        apply_row(tx, r, &cells, &mut s, &mut touched)?;
    }

    for o in &set.orders {
        let table = if o.t == "lane_tasks" { "lane" } else { "project" };
        let exists: bool =
            tx.query_row(&format!("SELECT EXISTS (SELECT 1 FROM {table} WHERE id = ?1)"), [&o.r], |r| r.get(0))?;
        if !exists && tomb_stamp(tx, table, &o.r)?.is_none() {
            s.incomplete = true;
        }
        let mine = cell_stamp(tx, &o.t, &o.r, "order")?;
        if exists && mine.as_ref().is_none_or(|mine| *mine <= (o.h, o.d.clone())) {
            if mine.as_ref().is_none_or(|mine| *mine < (o.h, o.d.clone())) {
                put_cell(tx, &o.t, &o.r, "order", o.h, &o.d, o.n)?;
                s.cells_applied += 1;
            }
            touched.winners.insert((o.t.clone(), o.r.clone()), o.ids.clone());
            if o.t == "lane_tasks" { &mut touched.lanes } else { &mut touched.projects }.insert(o.r.clone());
        }
    }

    delete_rows(tx, set, &mut s, &mut touched)?;

    // Anything still pointing at a row that is gone goes the way the delete itself would have taken it: an
    // `ON DELETE SET NULL` column is cleared and the row stays, any other reference takes the row with it. Rows that
    // dangled before this apply are not ours to remove.
    loop {
        let bad: Vec<_> =
            violations(tx)?.into_iter().filter(|(child, row, _)| !baseline.contains(&(child.clone(), *row))).collect();
        if bad.is_empty() {
            break;
        }
        for (child, row, parent) in bad {
            let exists: bool =
                tx.query_row(&format!("SELECT EXISTS (SELECT 1 FROM {child} WHERE rowid = ?1)"), [row], |r| r.get(0))?;
            if !exists {
                continue;
            }
            let mut fk = tx.prepare(&format!("PRAGMA foreign_key_list({child})"))?;
            let refs = fk
                .query_map([], |r| Ok((r.get::<_, String>(2)?, r.get::<_, String>(3)?, r.get::<_, String>(6)?)))?
                .collect::<Result<Vec<_>, _>>()?;
            let mut deleted_parent = false;
            let mut unknown_parent = false;
            let mut cascade = false;
            let mut clear = vec![];
            for (_, column, on_delete) in refs.into_iter().filter(|(table, ..)| table == &parent) {
                let id: Option<String> = tx
                    .query_row(&format!("SELECT {column} FROM {child} WHERE rowid = ?1"), [row], |r| r.get(0))
                    .optional()?
                    .flatten();
                if let Some(id) = id
                    && !row_exists(tx, &parent, &id)?
                {
                    if tomb_stamp(tx, &parent, &id)?.is_some() {
                        deleted_parent = true;
                    } else {
                        unknown_parent = true;
                    }
                    if on_delete == "SET NULL" {
                        clear.push(column);
                    } else {
                        cascade = true;
                    }
                }
            }
            if !deleted_parent || unknown_parent {
                s.incomplete = true;
            }
            s.orphans_removed += 1;
            if cascade || clear.is_empty() {
                tx.execute(&format!("DELETE FROM {child} WHERE rowid = ?1"), [row])?;
            } else {
                for column in clear {
                    tx.execute(&format!("UPDATE {child} SET {column} = NULL WHERE rowid = ?1"), [row])?;
                }
            }
        }
    }

    for lane in &touched.lanes {
        normalize(tx, "lane_tasks", lane, &touched)?;
    }
    for project in &touched.projects {
        normalize(tx, "project_lanes", project, &touched)?;
    }

    if s.incomplete || !s.failed.is_empty() {
        return Err(crate::invalid(format!(
            "The sync page could not be applied safely (missing data: {}, removed orphans: {}, errors: {:?}). No changes from this page were saved. Sync the other PCs, then try again.",
            s.incomplete, s.orphans_removed, s.failed
        )));
    }
    if let Some(through) = &set.through {
        for (device, counter) in through {
            tx.execute("INSERT INTO obsync_seen VALUES (?1, ?2) ON CONFLICT(device) DO UPDATE SET counter = max(counter, excluded.counter)", params![device, counter])?;
        }
    }

    // From here on the writes are this device's own, so they are captured and travel to the peers.
    set_applying(tx, false)?;
    for (task, field, local) in &touched.conflicts {
        if !row_exists(tx, "task", task)? {
            continue; // deleted in the same apply
        }
        let remote: String =
            tx.query_row(&format!("SELECT {field} FROM task WHERE id = ?1"), [task], |r| r.get(0)).unwrap_or_default();
        db::record_change(
            tx,
            &openboard_core::TaskChange {
                task_id: task.clone(),
                at: db::now_millis(),
                field: format!("{field} replaced by sync"),
                old_value: local.clone(),
                new_value: remote,
                actor: String::new(),
                outcome: String::new(),
                seq: 0,
            },
            true,
        )?;
        s.conflicts.push(Conflict { task: task.clone(), field: field.clone() });
    }
    for (project, number) in &touched.next_numbers {
        tx.execute("UPDATE project SET next_number = max(next_number, ?2) WHERE id = ?1", params![project, number])?;
    }
    tx.execute(
        "UPDATE project SET next_number = (SELECT coalesce(max(number), 0) + 1 FROM task WHERE project_id = project.id)
         WHERE next_number <= (SELECT coalesce(max(number), 0) FROM task WHERE project_id = project.id)",
        [],
    )?;
    fix_status(tx)?;
    renumber(tx, &own, &mut s)?;
    rename_keys(tx)?;
    merge_labels(tx, &touched, &mut s)?;
    break_cycles(tx, &touched, &mut s)?;
    settle_parents(tx, &touched, &mut s)?;
    Ok(s)
}

fn apply_row(
    tx: &Connection,
    r: &str,
    cells: &[&super::Cell],
    s: &mut Summary,
    touched: &mut Touched,
) -> Result<(), CoreError> {
    let t = cells[0].t.as_str();
    let present = cells.iter().find(|c| c.c == "present");
    if let Some(ts) = tomb_stamp(tx, t, r)? {
        let theirs = present.map(|c| (c.h, c.d.clone()));
        let alive = theirs.is_some_and(|p| p > ts) || cell_stamp(tx, t, r, "present")?.is_some_and(|p| p > ts);
        if !alive {
            let text = |k: &str| cells.iter().find(|c| c.c == k).and_then(|c| c.v.as_str());
            if t == "label"
                && let (Some(name), Some(project)) = (text("name"), text("project_id"))
            {
                tx.execute("INSERT OR IGNORE INTO obsync_alias SELECT ?1, id FROM label WHERE project_id = ?2 AND lower(name) = lower(?3) AND id < ?1 ORDER BY id LIMIT 1", [r, project, name])?;
            }
            s.skipped += 1;
            return Ok(());
        }
    }
    let parts: Vec<&str> = r.split('|').collect();
    if t == "task_label"
        && present.is_some()
        && let Some(label) = alias(tx, parts[1])?
    {
        touched.relabel.push((parts[0].to_string(), label));
        local_tombstone(tx, t, r)?;
        s.skipped += 1;
        return Ok(());
    }
    let record = |c: &super::Cell| -> Result<(), CoreError> {
        put_cell(tx, t, r, &c.c, c.h, &c.d, c.n)?;
        tx.execute("DELETE FROM obsync_causal WHERE tbl = ?1 AND row_id = ?2 AND col = ?3", params![t, r, c.c])?;
        for (device, counter) in &c.seen {
            tx.execute("INSERT INTO obsync_causal VALUES (?1, ?2, ?3, ?4, ?5)", params![t, r, c.c, device, counter])?;
        }
        Ok(())
    };

    if !row_exists(tx, t, r)? {
        if present.is_none() {
            s.skipped += 1;
            s.incomplete = true;
            return Ok(());
        }
        let mut values: BTreeMap<&str, Value> = BTreeMap::new();
        for c in cells.iter().filter(|c| c.c != "present") {
            values.insert(c.c.as_str(), to_sql(&c.v)?);
        }
        if let Some(other) = clash_with(tx, t, r, &values)? {
            s.clashes.push(format!("{t} {r}"));
            if other.as_str() < r {
                local_tombstone(tx, t, r)?;
                return Ok(());
            }
            tx.execute(&format!("DELETE FROM {t} WHERE id = ?1"), [&other])?;
            local_tombstone(tx, t, &other)?;
        }
        let mut names: Vec<&str> = keys(t).to_vec();
        let mut vals: Vec<Value> = parts.iter().map(|p| Value::Text((*p).to_string())).collect();
        for (k, v) in &values {
            names.push(k);
            vals.push(v.clone());
        }
        if t == "task" || t == "lane" {
            names.push("sort_order");
            vals.push(Value::Integer(0)); // placed by `normalize`
        }
        let marks = (1..=names.len()).map(|i| format!("?{i}")).collect::<Vec<_>>().join(", ");
        tx.execute_batch("SAVEPOINT row")?;
        match tx
            .execute(&format!("INSERT INTO {t} ({}) VALUES ({marks})", names.join(", ")), params_from_iter(vals.iter()))
        {
            Ok(_) => {
                tx.execute_batch("RELEASE row")?;
                for c in cells {
                    record(c)?;
                    s.cells_applied += 1;
                }
                s.rows_inserted += 1;
                let text = |k: &str| match values.get(k) {
                    Some(Value::Text(v)) => Some(v.clone()),
                    _ => None,
                };
                if t == "label" {
                    touched.labels.insert(r.to_string());
                } else if t == "item_link" && text("kind").as_deref() == Some("blocks") {
                    touched.links.insert(r.to_string());
                }
                if t == "task" {
                    if text("parent_id").is_some() {
                        touched.parents.insert(r.to_string());
                    }
                    touched.arrived.insert(r.to_string());
                    touched.lanes.extend(text("lane_id"));
                } else if t == "lane" {
                    touched.arrived.insert(r.to_string());
                    touched.projects.extend(text("project_id"));
                }
            }
            Err(e) => {
                tx.execute_batch("ROLLBACK TO row; RELEASE row")?;
                s.failed.push(format!("insert {t} {r}: {e}"));
            }
        }
        return Ok(());
    }

    for c in cells {
        let mine = cell_stamp(tx, t, r, &c.c)?;
        if c.c == "present" {
            if mine.is_none_or(|m| m < (c.h, c.d.clone())) {
                record(c)?;
            }
            continue;
        }
        if t == "project" && c.c == "next_number" {
            // Max wins, not the last writer; applied as a local write below so the peers get the larger value.
            touched.next_numbers.push((r.to_string(), c.v.as_i64().unwrap_or(0)));
            continue;
        }
        if mine.as_ref().is_some_and(|m| *m >= (c.h, c.d.clone())) {
            s.cells_lost += 1;
            continue;
        }
        let new = to_sql(&c.v)?;
        let old: Value = tx
            .prepare_cached(&format!("SELECT {} FROM {t} WHERE {}", c.c, where_keys(t)))?
            .query_row(params_from_iter(parts.iter()), |row| row.get(0))?;
        if t == "task" && (c.c == "title" || c.c == "notes") && old != new {
            // Not a conflict when the sender had already seen the local edit (it just edited on top of it).
            let seen = mine.as_ref().is_some_and(|(_, d)| {
                let counter: i64 = tx
                    .query_row(
                        "SELECT counter FROM obsync_cell WHERE tbl = ?1 AND row_id = ?2 AND col = ?3",
                        params![t, r, c.c],
                        |row| row.get(0),
                    )
                    .unwrap_or(i64::MAX);
                c.seen.get(d).is_some_and(|v| *v >= counter)
            });
            if let (Value::Text(local), false) = (&old, seen) {
                touched.conflicts.push((r.to_string(), c.c.clone(), local.clone()));
            }
        }
        if t == "label" && c.c == "name" && old != new {
            touched.labels.insert(r.to_string());
        }
        if t == "task" && c.c == "parent_id" {
            touched.parents.insert(r.to_string());
        }
        if t == "task" && c.c == "lane_id" {
            touched.arrived.insert(r.to_string());
            touched.lanes.extend(new_text(&new));
            touched.lanes.extend(new_text(&old));
        }
        let mut p = vec![new];
        p.extend(parts.iter().map(|x| Value::Text((*x).to_string())));
        let wh = keys(t).iter().enumerate().map(|(i, k)| format!("{k} = ?{}", i + 2)).collect::<Vec<_>>().join(" AND ");
        match tx.execute(&format!("UPDATE {t} SET {} = ?1 WHERE {wh}", c.c), params_from_iter(p.iter())) {
            Ok(_) => {
                record(c)?;
                s.cells_applied += 1;
            }
            Err(e) => s.failed.push(format!("update {t} {r}.{}: {e}", c.c)),
        }
    }
    Ok(())
}

fn alias(tx: &Connection, label: &str) -> Result<Option<String>, CoreError> {
    let mut at = label.to_string();
    // Each step goes to a lower id, so this ends.
    while let Some(next) = tx
        .prepare_cached("SELECT new FROM obsync_alias WHERE old = ?1 AND new < old AND NOT EXISTS (SELECT 1 FROM label WHERE id = ?1)")?
        .query_row([&at], |r| r.get::<_, String>(0))
        .optional()?
    {
        at = next;
    }
    Ok((at != label).then_some(at))
}

/// Two projects with one key: the one created later (creation stamp, then id) gets the next free key, as upstream's
/// `apply` does, or `WEB-12` would name two tasks. Any device does it, since a project's creator may be a connector
/// that never applies a change set; two doing it at once choose the same key from the same projects. Runs with capture
/// on, so the new key reaches the peers.
fn rename_keys(tx: &Connection) -> Result<(), CoreError> {
    let shared: Vec<(String, String)> = tx
        .prepare("SELECT id, key FROM project WHERE key IN (SELECT key FROM project GROUP BY key HAVING count(*) > 1)")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<Result<_, _>>()?;
    let mut groups: BTreeMap<String, Vec<(i64, String)>> = BTreeMap::new();
    for (id, key) in shared {
        let hlc = cell_stamp(tx, "project", &id, "present")?.map_or(i64::MAX, |(hlc, _)| hlc);
        groups.entry(key).or_default().push((hlc, id));
    }
    for (key, mut projects) in groups {
        projects.sort();
        for (_, id) in projects.into_iter().skip(1) {
            tx.execute("UPDATE project SET key = ?2 WHERE id = ?1", [&id, &db::unique_key(tx, &key, &id)?])?;
        }
    }
    Ok(())
}

/// Two labels of one name in a project become one, the lower id, as for pins and links: the app's agent commands
/// find a label by name. Runs with capture on, so the moved assignments and the delete reach the peers.
fn merge_labels(tx: &Connection, touched: &Touched, s: &mut Summary) -> Result<(), CoreError> {
    let assign = "INSERT OR IGNORE INTO task_label (task_id, label_id)
         SELECT t.id, l.id FROM task t, label l WHERE t.id = ?1 AND l.id = ?2 AND t.project_id = l.project_id";
    for (task, label) in &touched.relabel {
        tx.execute(assign, [task, label])?;
    }
    for id in &touched.labels {
        // `lower` is ASCII only, as is the app's own duplicate check.
        let same: Vec<String> = tx
            .prepare_cached(
                "SELECT o.id FROM label l JOIN label o ON o.project_id = l.project_id AND lower(o.name) = lower(l.name)
                 WHERE l.id = ?1 ORDER BY o.id",
            )?
            .query_map([id], |r| r.get(0))?
            .collect::<Result<_, _>>()?;
        let Some((keep, rest)) = same.split_first() else { continue };
        for other in rest {
            let tasks: Vec<String> = tx
                .prepare_cached("SELECT task_id FROM task_label WHERE label_id = ?1")?
                .query_map([other], |r| r.get(0))?
                .collect::<Result<_, _>>()?;
            for task in tasks {
                tx.execute(assign, [&task, keep])?;
            }
            tx.execute("INSERT OR REPLACE INTO obsync_alias VALUES (?1, ?2)", [other, keep])?;
            tx.execute("DELETE FROM label WHERE id = ?1", [other])?;
            s.clashes.push(format!("label {other}"));
        }
    }
    Ok(())
}

/// The blocking links on a path from `from` to `to`, if there is one.
fn blocking_path(tx: &Connection, from: &str, to: &str) -> Result<Option<Vec<String>>, CoreError> {
    let mut next = tx.prepare_cached(
        "SELECT id, target_item FROM item_link WHERE kind = 'blocks' AND source_item = ?1 AND target_item IS NOT NULL ORDER BY id",
    )?;
    let mut queue = vec![(from.to_string(), Vec::<String>::new())];
    let mut seen = HashSet::new();
    while let Some((at, path)) = queue.pop() {
        if at == to {
            return Ok(Some(path));
        }
        if !seen.insert(at.clone()) {
            continue;
        }
        let links: Vec<(String, String)> =
            next.query_map([&at], |r| Ok((r.get(0)?, r.get(1)?)))?.collect::<Result<_, _>>()?;
        for (link, target) in links {
            let mut path = path.clone();
            path.push(link);
            queue.push((target, path));
        }
    }
    Ok(None)
}

/// Two devices can each add a blocking link that is fine alone and loops with the other. The highest id in the loop
/// goes, so every device drops the same one. The rest are re-stamped: a peer that refused one gets it again.
fn break_cycles(tx: &Connection, touched: &Touched, s: &mut Summary) -> Result<(), CoreError> {
    for id in &touched.links {
        loop {
            let ends: Option<(String, String)> = tx
                .query_row(
                    "SELECT source_item, target_item FROM item_link WHERE id = ?1 AND target_item IS NOT NULL",
                    [id],
                    |r| Ok((r.get(0)?, r.get(1)?)),
                )
                .optional()?;
            let Some((source, target)) = ends else { break };
            let Some(mut cycle) = blocking_path(tx, &target, &source)? else { break };
            cycle.push(id.clone());
            cycle.sort();
            let Some(drop) = cycle.pop() else { break };
            tx.execute("DELETE FROM item_link WHERE id = ?1", [&drop])?;
            s.clashes.push(format!("item_link {drop}"));
        }
    }
    Ok(())
}

/// Two devices can each make one task the parent of the other. Together that is a loop no edit could leave, so the
/// oldest parent in it goes, as in upstream's `apply`: every device drops the same one. Runs with capture on.
fn settle_parents(tx: &Connection, touched: &Touched, s: &mut Summary) -> Result<(), CoreError> {
    let mut up = tx.prepare("SELECT parent_id FROM task WHERE id = ?1")?;
    for start in &touched.parents {
        let mut chain = vec![start.clone()];
        while let Some(next) = up.query_row([chain.last()], |r| r.get::<_, Option<String>>(0)).optional()?.flatten() {
            if next != *start {
                if chain.contains(&next) {
                    break; // a loop further up, which `start` is not part of
                }
                chain.push(next);
                continue;
            }
            let mut oldest: Option<(Stamp, &String)> = None;
            for id in &chain {
                let stamp = cell_stamp(tx, "task", id, "parent_id")?.unwrap_or_default();
                if oldest.as_ref().is_none_or(|(best, _)| stamp < *best) {
                    oldest = Some((stamp, id));
                }
            }
            let Some((_, id)) = oldest else { break };
            let task = db::task(tx, id)?;
            let parent = db::task(tx, task.parent_id.as_deref().unwrap_or_default())?;
            let shown = format!("{}-{}", db::project(tx, &parent.project_id)?.key, parent.number);
            db::upsert_task(tx, &TaskItem { parent_id: None, ..task })?;
            db::record_change(
                tx,
                &openboard_core::TaskChange {
                    task_id: id.clone(),
                    at: db::now_millis(),
                    field: "parent".into(),
                    old_value: shown,
                    new_value: String::new(),
                    actor: String::new(),
                    outcome: "cleared".into(),
                    seq: 0,
                },
                true,
            )?;
            s.clashes.push(format!("task.parent_id {id}"));
            break;
        }
    }
    Ok(())
}

fn new_text(v: &Value) -> Option<String> {
    if let Value::Text(s) = v { Some(s.clone()) } else { None }
}

/// Tasks of `container` (a lane or project) with a cell newer than the delete.
fn edited_after(tx: &Connection, column: &str, container: &str, ts: &Stamp) -> Result<Vec<String>, CoreError> {
    let sql = format!(
        "SELECT t.id FROM task t WHERE t.{column} = ?1
           AND (SELECT max(hlc) FROM obsync_cell WHERE tbl = 'task' AND row_id = t.id) > ?2"
    );
    let ids = tx.prepare(&sql)?.query_map(params![container, ts.0], |r| r.get(0))?.collect::<Result<_, _>>()?;
    Ok(ids)
}

fn delete_rows(tx: &Connection, set: &ChangeSet, s: &mut Summary, touched: &mut Touched) -> Result<(), CoreError> {
    let mut doomed: BTreeMap<(usize, String, String), Stamp> = BTreeMap::new();
    for t in &set.tombstones {
        if !row_exists(tx, &t.t, &t.r)? {
            continue;
        }
        let ts = tomb_stamp(tx, &t.t, &t.r)?.expect("recorded above");
        if cell_stamp(tx, &t.t, &t.r, "present")?.is_some_and(|p| p > ts) {
            continue; // re-created after the delete (import Replace)
        }
        let order = TABLES.iter().position(|x| *x == t.t).expect("validated");
        doomed.insert((order, t.t.clone(), t.r.clone()), ts);
    }
    let of = |doomed: &BTreeMap<(usize, String, String), Stamp>, t: &str| {
        doomed.iter().filter(|((_, x, _), _)| x == t).map(|((_, _, r), ts)| (r.clone(), ts.clone())).collect::<Vec<_>>()
    };

    // Deletes win over edits, except that a task this store edited after the delete is kept: its project stays, and
    // so does the project's Backlog lane, where the task goes. The kept rows are re-stamped so peers get them back.
    let mut rescued: BTreeSet<String> = BTreeSet::new();
    let mut keep: Vec<(String, String)> = vec![];
    let mut moves: Vec<(String, String)> = vec![];
    for (project, ts) in of(&doomed, "project") {
        if edited_after(tx, "project_id", &project, &ts)?.is_empty() {
            continue;
        }
        let Some(backlog) = db::first_lane_with_status(tx, &project, TaskStatus::Backlog)? else { continue };
        for task in edited_after(tx, "lane_id", &backlog.id, &ts)? {
            moves.push((task, backlog.id.clone()));
        }
        keep.push(("project".into(), project));
        keep.push(("lane".into(), backlog.id));
    }
    for (t, r) in &keep {
        let order = TABLES.iter().position(|x| x == t).expect("known");
        doomed.remove(&(order, t.clone(), r.clone()));
        restamp(tx, t, r)?;
    }
    for (lane, ts) in of(&doomed, "lane") {
        if !doomed.contains_key(&(1, "lane".into(), lane.clone())) {
            continue; // kept with its project
        }
        let project: String = tx.query_row("SELECT project_id FROM lane WHERE id = ?1", [&lane], |r| r.get(0))?;
        let Some(backlog) = db::first_lane_with_status(tx, &project, TaskStatus::Backlog)? else { continue };
        if backlog.id == lane || doomed.contains_key(&(1, "lane".into(), backlog.id.clone())) {
            continue; // the whole project goes
        }
        for task in edited_after(tx, "lane_id", &lane, &ts)? {
            moves.push((task, backlog.id.clone()));
        }
    }
    set_applying(tx, false)?;
    for (task, backlog) in &moves {
        let lane = db::lane(tx, backlog)?;
        let item = db::task(tx, task)?;
        touched.lanes.insert(item.lane_id.clone());
        touched.lanes.insert(backlog.clone());
        let next: i64 =
            tx.query_row("SELECT coalesce(max(sort_order), 0) + 1 FROM task WHERE lane_id = ?1", [backlog], |r| {
                r.get(0)
            })?;
        db::upsert_task(
            tx,
            &db::with_status(TaskItem { lane_id: backlog.clone(), sort_order: next, ..item }, lane.status),
        )?;
        // The other side may have dropped it, or its history, labels, links and pins, with no word: send them all again.
        let mut family: Vec<(&str, String)> = vec![("task", task.clone())];
        let ids = |sql: &str| -> Result<Vec<String>, CoreError> {
            Ok(tx.prepare(sql)?.query_map([task], |r| r.get(0))?.collect::<Result<_, _>>()?)
        };
        for (t, sql) in [
            ("task_change", "SELECT sync_id FROM task_change WHERE task_id = ?1"),
            ("task_label", "SELECT task_id || '|' || label_id FROM task_label WHERE task_id = ?1"),
            ("item_link", "SELECT id FROM item_link WHERE source_item = ?1 OR target_item = ?1"),
            ("outside_link", "SELECT id FROM outside_link WHERE task_id = ?1"),
            ("pin", "SELECT id FROM pin WHERE task_id = ?1"),
            ("task_time_entry", "SELECT id FROM task_time_entry WHERE task_id = ?1"),
        ] {
            family.extend(ids(sql)?.into_iter().map(|id| (t, id)));
        }
        for (t, id) in family {
            restamp(tx, t, &id)?;
            doomed.remove(&(TABLES.iter().position(|x| *x == t).expect("known"), t.into(), id));
        }
        // The other side cleared its children's link when it dropped the task, and kept the stamp: stamp it anew.
        for child in ids("SELECT id FROM task WHERE parent_id = ?1")? {
            stamp(tx, "task", &child, "parent_id")?;
        }
        rescued.insert(task.clone());
    }
    set_applying(tx, true)?;
    s.rescued.extend(rescued);
    // The other side dropped what it received for a project it had deleted, and will not be sent it again unless it
    // is re-stamped: send the whole kept project once more.
    for (t, project) in &keep {
        if t != "project" {
            continue;
        }
        let rows: Vec<(String, String)> = tx
            .prepare(
                "SELECT 'lane', id FROM lane WHERE project_id = ?1 UNION ALL SELECT 'label', id FROM label WHERE project_id = ?1
                 UNION ALL SELECT 'module', id FROM module WHERE project_id = ?1 UNION ALL SELECT 'cycle', id FROM cycle WHERE project_id = ?1
                 UNION ALL SELECT 'pin', id FROM pin WHERE project_id = ?1 UNION ALL SELECT 'task', id FROM task WHERE project_id = ?1
                 UNION ALL SELECT 'task_label', task_id || '|' || label_id FROM task_label WHERE task_id IN (SELECT id FROM task WHERE project_id = ?1)
                 UNION ALL SELECT 'item_link', id FROM item_link WHERE source_item IN (SELECT id FROM task WHERE project_id = ?1)
                 UNION ALL SELECT 'outside_link', id FROM outside_link WHERE task_id IN (SELECT id FROM task WHERE project_id = ?1)
                 UNION ALL SELECT 'task_time_entry', id FROM task_time_entry WHERE task_id IN (SELECT id FROM task WHERE project_id = ?1)
                 UNION ALL SELECT 'entity_change', sync_id FROM entity_change WHERE project_id = ?1
                 UNION ALL SELECT 'task_change', sync_id FROM task_change WHERE task_id IN (SELECT id FROM task WHERE project_id = ?1)",
            )?
            .query_map([project], |r| Ok((r.get(0)?, r.get(1)?)))?
            .collect::<Result<_, _>>()?;
        for (table, id) in rows {
            let order = TABLES.iter().position(|x| *x == table).expect("known");
            if !doomed.contains_key(&(order, table.clone(), id.clone())) {
                restamp(tx, &table, &id)?;
            }
        }
    }

    // 2: a delete carried out from here on is real, so the triggers give what it cascades to a tombstone as well.
    tx.execute("UPDATE obsync_self SET applying = 2", [])?;
    for ((_, t, r), _) in doomed {
        if row_exists(tx, &t, &r)? {
            let parts: Vec<&str> = r.split('|').collect();
            tx.execute(&format!("DELETE FROM {t} WHERE {}", where_keys(&t)), params_from_iter(parts.iter()))?;
            s.rows_deleted += 1;
        }
    }
    Ok(())
}

/// Puts the tasks of a lane (or the lanes of a project) in the order of the winning order cell, or in their current
/// order when no remote cell won. Members the order does not name go last in their current order. That result is
/// this device's opinion, so it is stamped here, directly (the triggers are off while applying), as a local write that wins on the peers.
fn normalize(tx: &Connection, kind: &str, container: &str, touched: &Touched) -> Result<(), CoreError> {
    let (select, update, first) = if kind == "lane_tasks" {
        (
            "SELECT id FROM task WHERE lane_id = ?1 ORDER BY sort_order, id",
            "UPDATE task SET sort_order = ?2 WHERE id = ?1 AND sort_order IS NOT ?2",
            1,
        )
    } else {
        (
            "SELECT id FROM lane WHERE project_id = ?1 ORDER BY sort_order, id",
            "UPDATE lane SET sort_order = ?2 WHERE id = ?1 AND sort_order IS NOT ?2",
            0,
        )
    };
    let members: Vec<String> = tx.prepare(select)?.query_map([container], |r| r.get(0))?.collect::<Result<_, _>>()?;
    let winner = touched.winners.get(&(kind.to_string(), container.to_string()));
    let mut seen = HashSet::new();
    let mut order: Vec<String> = match winner {
        Some(ids) => ids.iter().filter(|id| members.contains(id) && seen.insert((*id).clone())).cloned().collect(),
        None => members
            .iter()
            .filter(|id| !touched.arrived.contains(*id))
            .inspect(|id| _ = seen.insert((*id).clone()))
            .cloned()
            .collect(),
    };
    let tail: Vec<String> = members.iter().filter(|id| !seen.contains(*id)).cloned().collect();
    order.extend(tail.iter().cloned());
    let mut statement = tx.prepare_cached(update)?;
    for (i, id) in order.iter().enumerate() {
        statement.execute(params![id, i as i64 + first])?;
    }
    if !tail.is_empty() {
        stamp(tx, kind, container, "order")?; // members exist, so the container does
    }
    Ok(())
}

/// A task's status is its lane's status (the core keeps that for local writes; a merge can break it).
fn fix_status(tx: &Connection) -> Result<(), CoreError> {
    let ids: Vec<(String, String)> = tx
        .prepare("SELECT t.id, t.lane_id FROM task t JOIN lane l ON l.id = t.lane_id WHERE t.status IS NOT l.status")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<Result<_, _>>()?;
    for (task, lane) in ids {
        let status = db::lane(tx, &lane)?.status;
        db::upsert_task(tx, &db::with_status(db::task(tx, &task)?, status))?;
    }
    let finished: Vec<String> = tx
        // Also a timer still running here: the core stops it with the claim.
        .prepare(
            "SELECT id FROM task WHERE (status = 'done' OR archived_at IS NOT NULL) AND (agent_session != ''
               OR id IN (SELECT task_id FROM task_time_entry WHERE ended_at IS NULL))",
        )?
        .query_map([], |row| row.get(0))?
        .collect::<Result<_, _>>()?;
    for id in finished {
        db::end_claim_if_finished(tx, &db::task(tx, &id)?, "sync")?;
    }
    Ok(())
}

/// Two tasks with one number in a project: the one created later (creation stamp, then id) gets the next free number,
/// but only on the device that created it, so just one side writes.
// shortcut: a loser whose creating device never syncs again keeps the duplicate number; show both ids then.
fn renumber(tx: &Connection, own: &str, s: &mut Summary) -> Result<(), CoreError> {
    let dups: Vec<(String, String, i64)> = tx
        .prepare(
            // One pass over (project_id, number) instead of a lookup per task.
            "SELECT t.id, t.project_id, t.number FROM task t JOIN
               (SELECT project_id, number FROM task GROUP BY project_id, number HAVING count(*) > 1) d
               ON d.project_id = t.project_id AND d.number = t.number",
        )?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?
        .collect::<Result<_, _>>()?;
    type Creation = (i64, String, String); // stamp, task id, creating device
    let mut groups: BTreeMap<(String, i64), Vec<Creation>> = BTreeMap::new();
    for (id, project, number) in dups {
        let (hlc, device) = cell_stamp(tx, "task", &id, "present")?.unwrap_or((i64::MAX, String::new()));
        groups.entry((project, number)).or_default().push((hlc, id, device));
    }
    for ((project, number), mut tasks) in groups {
        tasks.sort();
        for (_, id, _) in tasks.into_iter().skip(1).filter(|(_, _, device)| device == own) {
            let new = db::take_task_number(tx, &project)?;
            tx.execute("UPDATE task SET number = ?2 WHERE id = ?1", params![id, new])?;
            let key = db::project(tx, &project)?.key;
            db::record_change(
                tx,
                &openboard_core::TaskChange {
                    task_id: id.clone(),
                    at: db::now_millis(),
                    field: format!("renumbered from {key}-{number}"),
                    old_value: format!("{key}-{number}"),
                    new_value: format!("{key}-{new}"),
                    actor: String::new(),
                    outcome: String::new(),
                    seq: 0,
                },
                true,
            )?;
            s.renumbered.push(Renumbered { task: id, from: number, to: new });
        }
    }
    Ok(())
}
