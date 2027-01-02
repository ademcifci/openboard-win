use std::collections::{BTreeMap, BTreeSet};

use rusqlite::{Connection, OptionalExtension, params_from_iter, types::Value};

use super::{
    Cell, ChangeSet, ORDERS, Order, TABLES, Tomb, cell_cols, keys, own_device, relay_key, require_enabled, where_keys,
};
use openboard_core::CoreError;

fn vector_map(conn: &Connection) -> Result<BTreeMap<String, i64>, CoreError> {
    // Forwarding receipts are separate from the originating stamps used to resolve conflicts.
    let mut statement = conn.prepare(
        "SELECT device, max(counter) FROM (SELECT device, counter FROM obsync_seen UNION ALL
         SELECT d.id, s.counter FROM obsync_self s JOIN obsync_device d ON d.n = s.dev) GROUP BY device",
    )?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?;
    let mut vector: BTreeMap<String, i64> = rows.collect::<Result<_, _>>()?;
    let device = own_device(conn)?.ok_or_else(|| crate::invalid("Sync has no device id."))?;
    let (epoch, relay): (String, i64) =
        conn.query_row("SELECT epoch, counter FROM obsync_relay_clock", [], |r| Ok((r.get(0)?, r.get(1)?)))?;
    vector.insert(relay_key(&device, &epoch), relay);
    Ok(vector)
}

/// `{device: highest counter seen}`: what this store already has.
pub(crate) fn vector(conn: &Connection) -> Result<String, CoreError> {
    require_enabled(conn)?;
    Ok(serde_json::to_string(&vector_map(conn)?).expect("a map of numbers serializes"))
}

fn json_of(value: Value) -> Result<serde_json::Value, CoreError> {
    Ok(match value {
        Value::Null => serde_json::Value::Null,
        Value::Integer(i) => i.into(),
        Value::Real(f) => serde_json::Number::from_f64(f).map_or(serde_json::Value::Null, Into::into),
        Value::Text(s) => s.into(),
        Value::Blob(_) => return Err(crate::invalid("A synced column holds a blob.")),
    })
}

/// Everything this store can forward past the receiver's receipt, with values read from the live rows.
pub(crate) fn changes_since(conn: &Connection, vector_json: &str) -> Result<String, CoreError> {
    Ok(changes_page(conn, vector_json, usize::MAX)?.0)
}

/// A prefix of this store's forwarding sequence, with any row, parent and order cells needed to apply it.
/// Supplemental cells do not advance the page receipt. See PROTOCOL.md 4.4.
pub(crate) fn changes_page(conn: &Connection, vector_json: &str, limit: usize) -> Result<(String, bool), CoreError> {
    require_enabled(conn)?;
    let have: BTreeMap<String, i64> = serde_json::from_str(vector_json)
        .map_err(|e| crate::invalid(format!("The vector is not {{device: counter}}: {e}")))?;
    let tx = conn.unchecked_transaction()?; // one snapshot for all the reads below
    let mut set =
        ChangeSet { vector: vector_map(&tx)?, through: None, cells: vec![], orders: vec![], tombstones: vec![] };
    let own = own_device(&tx)?.ok_or_else(|| crate::invalid("Sync has no device id."))?;
    let epoch: String = tx.query_row("SELECT epoch FROM obsync_relay_clock", [], |r| r.get(0))?;
    let relay = relay_key(&own, &epoch);
    let after = have.get(&relay).copied().unwrap_or(0);

    type Stamped = (String, i64, String, i64); // column, hlc, device, counter
    let mut rows: BTreeMap<(String, String), Vec<Stamped>> = BTreeMap::new();
    let mut found: Vec<(String, String, String, i64, String, i64, i64)> = tx
        .prepare(
            "SELECT c.tbl, c.row_id, c.col, c.hlc, d.id, c.counter, f.seq FROM obsync_cell c
         JOIN obsync_relay_cell f ON (f.tbl, f.row_id, f.col) = (c.tbl, c.row_id, c.col)
         JOIN obsync_device d ON d.n = c.dev WHERE f.seq > ?1",
        )?
        .query_map([after], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?, r.get(5)?, r.get(6)?)))?
        .collect::<Result<_, _>>()?;
    let tombs: Vec<(Tomb, i64)> = tx
        .prepare(
            "SELECT t.tbl, t.row_id, t.hlc, d.id, t.counter, f.seq FROM obsync_tombstone t
         JOIN obsync_relay_tomb f ON (f.tbl, f.row_id) = (t.tbl, t.row_id)
         JOIN obsync_device d ON d.n = t.dev WHERE f.seq > ?1",
        )?
        .query_map([after], |r| {
            Ok((Tomb { t: r.get(0)?, r: r.get(1)?, h: r.get(2)?, d: r.get(3)?, n: r.get(4)? }, r.get(5)?))
        })?
        .collect::<Result<_, _>>()?;
    let mut all: Vec<_> = found.iter().map(|f| f.6).chain(tombs.iter().map(|(_, seq)| *seq)).collect();
    all.sort();
    let end = limit.max(1).min(all.len());
    let cut = end < all.len();
    if end > 0 {
        let top = all[end - 1];
        // A stamp groups cells within a row (not every unrelated row sharing a backfill clock).
        // Include the rest of a group as supplemental cells without acknowledging their later
        // relay sequence numbers, just as we do for a new row and its parents below.
        let groups: BTreeSet<_> =
            found.iter().filter(|f| f.6 <= top).map(|f| (f.0.clone(), f.1.clone(), f.3, f.4.clone())).collect();
        let presents: BTreeSet<_> =
            found.iter().filter(|f| f.2 == "present").map(|f| (f.0.clone(), f.1.clone())).collect();
        let mut created: BTreeSet<_> = found
            .iter()
            .filter(|f| f.6 <= top && TABLES.contains(&f.0.as_str()))
            .filter(|f| presents.contains(&(f.0.clone(), f.1.clone())))
            .map(|f| (f.0.clone(), f.1.clone()))
            .collect();
        let mut extra_orders = BTreeSet::new();
        for (table, row) in &created {
            let (kind, column) = match table.as_str() {
                "lane" => ("project_lanes", "project_id"),
                "task" => ("lane_tasks", "lane_id"),
                _ => continue,
            };
            let parent: Option<String> =
                tx.query_row(&format!("SELECT {column} FROM {table} WHERE id = ?1"), [row], |r| r.get(0)).optional()?;
            if let Some(parent) = parent {
                extra_orders.insert((kind.to_string(), parent));
            }
        }
        for (kind, parent) in &extra_orders {
            if !found.iter().any(|f| f.0 == *kind && f.1 == *parent) {
                let order = tx
                    .query_row(
                        "SELECT c.tbl, c.row_id, c.col, c.hlc, d.id, c.counter, f.seq
                    FROM obsync_cell c JOIN obsync_relay_cell f ON (f.tbl,f.row_id,f.col)=(c.tbl,c.row_id,c.col)
                    JOIN obsync_device d ON d.n=c.dev WHERE c.tbl=?1 AND c.row_id=?2 AND c.col='order'",
                        [kind, parent],
                        |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?, r.get(5)?, r.get(6)?)),
                    )
                    .optional()?;
                if let Some(order) = order {
                    found.push(order);
                }
            }
        }
        for order in found.iter().filter(|f| f.6 <= top && ORDERS.contains(&f.0.as_str())) {
            let table = if order.0 == "lane_tasks" { "lane" } else { "project" };
            if presents.contains(&(table.to_string(), order.1.clone())) {
                created.insert((table.to_string(), order.1.clone()));
            }
        }
        if tombs.iter().any(|(t, seq)| *seq <= top && t.t == "lane") {
            created
                .extend(found.iter().filter(|f| f.0 == "task" && f.2 == "lane_id").map(|f| (f.0.clone(), f.1.clone())));
        }
        let labels =
            found.iter().any(|f| f.0 == "label" && (f.6 <= top || created.contains(&(f.0.clone(), f.1.clone()))));
        if labels {
            created.extend(found.iter().filter(|f| f.0 == "label").map(|f| (f.0.clone(), f.1.clone())));
        }
        let mut pending: Vec<_> = created.iter().cloned().collect();
        // A task's parent can be numbered after the link to it (a relay numbers what it received in id order).
        pending.extend(
            found
                .iter()
                .filter(|f| f.0 == "task" && f.2 == "parent_id")
                .filter(|f| f.6 <= top || groups.contains(&(f.0.clone(), f.1.clone(), f.3, f.4.clone())))
                .map(|f| (f.0.clone(), f.1.clone())),
        );
        while let Some((table, row)) = pending.pop() {
            let mut statement = tx.prepare(&format!("PRAGMA foreign_key_list({table})"))?;
            let references = statement
                .query_map([], |r| Ok((r.get::<_, String>(2)?, r.get::<_, String>(3)?)))?
                .collect::<Result<Vec<_>, _>>()?;
            for (parent, column) in references {
                if !TABLES.contains(&parent.as_str()) {
                    continue;
                }
                let parts: Vec<_> = row.split('|').collect();
                let value: Option<Value> = tx
                    .query_row(
                        &format!("SELECT {column} FROM {table} WHERE {}", where_keys(&table)),
                        params_from_iter(parts),
                        |r| r.get(0),
                    )
                    .optional()?;
                if let Some(Value::Text(id)) = value {
                    let key = (parent, id);
                    if presents.contains(&key) && created.insert(key.clone()) {
                        pending.push(key);
                    }
                }
            }
        }
        set.through = Some(BTreeMap::from([(relay, top)]));
        found.retain(|f| {
            f.6 <= top
                || groups.contains(&(f.0.clone(), f.1.clone(), f.3, f.4.clone()))
                || created.contains(&(f.0.clone(), f.1.clone()))
                || extra_orders.contains(&(f.0.clone(), f.1.clone()))
        });
        set.tombstones =
            tombs.into_iter().filter(|(t, seq)| *seq <= top || (labels && t.t == "label")).map(|(t, _)| t).collect();
    } else {
        found.clear();
    }
    // The same order as the full scan this replaced (the cell table's key), so change sets read the same.
    found.sort_by(|x, y| (&x.0, &x.1, &x.2).cmp(&(&y.0, &y.1, &y.2)));
    set.tombstones.sort_by(|x, y| (&x.t, &x.r).cmp(&(&y.t, &y.r)));

    for (t, r, c, h, d, n, _) in found {
        if ORDERS.contains(&t.as_str()) {
            let sql = if t == "lane_tasks" {
                "SELECT id FROM task WHERE lane_id = ?1 ORDER BY sort_order, id"
            } else {
                "SELECT id FROM lane WHERE project_id = ?1 ORDER BY sort_order, id"
            };
            let ids = tx.prepare_cached(sql)?.query_map([&r], |row| row.get(0))?.collect::<Result<_, _>>()?;
            set.orders.push(Order { t, r, ids, h, d, n });
        } else if TABLES.contains(&t.as_str()) {
            rows.entry((t, r)).or_default().push((c, h, d, n));
        }
    }

    for ((t, r), cells) in rows {
        let cols = cell_cols(&tx, &t)?;
        let wanted: Vec<&str> = cells.iter().map(|c| c.0.as_str()).filter(|c| *c != "present").collect();
        if !wanted.iter().all(|c| cols.iter().any(|known| known == c)) {
            continue; // a cell of a column that no longer exists
        }
        let sql = format!(
            "SELECT {} FROM {t} WHERE {}",
            if wanted.is_empty() { "1".to_string() } else { wanted.join(", ") },
            where_keys(&t)
        );
        let parts: Vec<&str> = r.split('|').collect();
        if parts.len() != keys(&t).len() {
            continue;
        }
        let values: Option<Vec<Value>> = {
            let mut statement = tx.prepare_cached(&sql)?;
            let mut found = statement.query(params_from_iter(parts.iter()))?;
            match found.next()? {
                Some(row) => Some((0..wanted.len()).map(|i| row.get::<_, Value>(i)).collect::<Result<_, _>>()?),
                None => None,
            }
        };
        let Some(values) = values else { continue }; // the row went away (a cascade): its tombstone says so
        let mut next = values.into_iter();
        for (c, h, d, n) in cells {
            let v = if c == "present" {
                serde_json::Value::Null
            } else {
                json_of(next.next().expect("one value per cell"))?
            };
            let seen: BTreeMap<String, i64> = tx
                .prepare_cached(
                    "SELECT device, counter FROM obsync_causal WHERE tbl = ?1 AND row_id = ?2 AND col = ?3",
                )?
                .query_map(rusqlite::params![t, r, c], |row| Ok((row.get(0)?, row.get(1)?)))?
                .collect::<Result<_, _>>()?;
            set.cells.push(Cell { t: t.clone(), r: r.clone(), c, v, h, d, n, seen });
        }
    }
    Ok((serde_json::to_string(&set).expect("a change set serializes"), cut))
}
