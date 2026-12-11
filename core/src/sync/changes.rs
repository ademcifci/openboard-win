use std::collections::{BTreeMap, BTreeSet};

use rusqlite::{Connection, params, params_from_iter, types::Value};

use super::{Cell, ChangeSet, ORDERS, Order, TABLES, Tomb, cell_cols, keys, require_enabled, where_keys};
use crate::error::CoreError;

fn vector_map(conn: &Connection) -> Result<BTreeMap<String, i64>, CoreError> {
    // Per device, so each max is an index lookup (dev, counter) instead of a scan of every cell. A device with no
    // cell, tombstone or self row is left out, as before.
    let mut statement = conn.prepare(
        "SELECT id, m FROM (SELECT d.id, max(
               coalesce((SELECT max(counter) FROM obsync_cell WHERE dev = d.n), -1),
               coalesce((SELECT max(counter) FROM obsync_tombstone WHERE dev = d.n), -1),
               coalesce((SELECT max(counter) FROM obsync_self WHERE dev = d.n), -1)) AS m
             FROM obsync_device d) WHERE m >= 0",
    )?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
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
        Value::Blob(_) => return Err(CoreError::invalid("A synced column holds a blob.")),
    })
}

/// Everything this store has that a store with `vector_json` lacks, with values read from the live rows.
/// Per device, only the cells and tombstones past the other store's counter are read (index `(dev, counter)`).
pub(crate) fn changes_since(conn: &Connection, vector_json: &str) -> Result<String, CoreError> {
    Ok(changes_page(conn, vector_json, usize::MAX)?.0)
}

/// `changes_since`, cut to about `limit` items (cells, orders and tombstones) when there are more; the flag says it
/// was cut. The page is a prefix by HLC across all devices, so a parent comes before its children whichever device
/// made them (HLC is causal) and, per device, counters and HLC rise together: the page is a prefix per device, so
/// the receiver's vector claims only counters the page carried. A row's creation is never split (a run of one
/// device's consecutive counters on one row stays together), so a page may run a little over `limit`. See
/// PROTOCOL.md 4.4.
pub(crate) fn changes_page(conn: &Connection, vector_json: &str, limit: usize) -> Result<(String, bool), CoreError> {
    require_enabled(conn)?;
    let have: BTreeMap<String, i64> = serde_json::from_str(vector_json)
        .map_err(|e| CoreError::invalid(format!("The vector is not {{device: counter}}: {e}")))?;
    let tx = conn.unchecked_transaction()?; // one snapshot for all the reads below
    let mut set = ChangeSet { vector: vector_map(&tx)?, cells: vec![], orders: vec![], tombstones: vec![] };
    let devices: Vec<(i64, String)> = tx
        .prepare("SELECT n, id FROM obsync_device")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<Result<_, _>>()?;

    type Stamped = (String, i64, String, i64); // column, hlc, device, counter
    let mut rows: BTreeMap<(String, String), Vec<Stamped>> = BTreeMap::new();
    let mut found: Vec<(String, String, String, i64, String, i64)> = vec![];
    for (dev, d) in &devices {
        let after = have.get(d).copied().unwrap_or(0);
        let mut statement = tx
            .prepare_cached("SELECT tbl, row_id, hlc, counter FROM obsync_tombstone WHERE dev = ?1 AND counter > ?2")?;
        for row in statement.query_map(params![dev, after], |r| {
            Ok(Tomb { t: r.get(0)?, r: r.get(1)?, h: r.get(2)?, d: d.clone(), n: r.get(3)? })
        })? {
            set.tombstones.push(row?);
        }
        let mut statement = tx
            .prepare_cached("SELECT tbl, row_id, col, hlc, counter FROM obsync_cell WHERE dev = ?1 AND counter > ?2")?;
        for row in statement.query_map(params![dev, after], |r| {
            Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, d.clone(), r.get(4)?))
        })? {
            found.push(row?);
        }
    }
    let mut cut = false;
    if found.len() + set.tombstones.len() > limit {
        // (hlc, device, counter) is unique; a row is (table, row id).
        let mut all: Vec<((i64, &str, i64), (&str, &str))> = found
            .iter()
            .map(|f| ((f.3, f.4.as_str(), f.5), (f.0.as_str(), f.1.as_str())))
            .chain(set.tombstones.iter().map(|t| ((t.h, t.d.as_str(), t.n), (t.t.as_str(), t.r.as_str()))))
            .collect();
        all.sort();
        let mut end = limit.max(1);
        loop {
            // Do not cut a device's run of consecutive counters inside one row: that is how a row is created, and a
            // page with some of its cells but not all could not build it (and would be asked for again, the same).
            let kept: BTreeMap<&str, usize> = all[..end].iter().enumerate().map(|(i, x)| (x.0.1, i)).collect();
            let mut seen = BTreeSet::new();
            let mut grow = end;
            for (j, x) in all.iter().enumerate().skip(end) {
                if seen.insert(x.0.1) && kept.get(x.0.1).is_some_and(|&i| all[i].1 == x.1 && all[i].0.2 + 1 == x.0.2) {
                    grow = j + 1;
                }
            }
            if grow == end {
                break;
            }
            end = grow;
        }
        let top = (all[end - 1].0.0, all[end - 1].0.1.to_string(), all[end - 1].0.2);
        cut = end < all.len();
        let within = |h: i64, d: &str, n: i64| (h, d.to_string(), n) <= top;
        found.retain(|f| within(f.3, &f.4, f.5));
        set.tombstones.retain(|t| within(t.h, &t.d, t.n));
    }
    // The same order as the full scan this replaced (the cell table's key), so change sets read the same.
    found.sort_by(|x, y| (&x.0, &x.1, &x.2).cmp(&(&y.0, &y.1, &y.2)));
    set.tombstones.sort_by(|x, y| (&x.t, &x.r).cmp(&(&y.t, &y.r)));

    for (t, r, c, h, d, n) in found {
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
            set.cells.push(Cell { t: t.clone(), r: r.clone(), c, v, h, d, n });
        }
    }
    Ok((serde_json::to_string(&set).expect("a change set serializes"), cut))
}
