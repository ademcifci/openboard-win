use std::collections::BTreeMap;

use rusqlite::{Connection, params_from_iter, types::Value};

use super::{Cell, ChangeSet, ORDERS, Order, TABLES, Tomb, cell_cols, flush, keys, require_enabled, where_keys};
use crate::error::CoreError;

fn vector_map(conn: &Connection) -> Result<BTreeMap<String, i64>, CoreError> {
    let mut statement = conn.prepare(
        "SELECT d.id, max(c.counter) FROM (SELECT dev, counter FROM sync_cell UNION ALL
             SELECT dev, counter FROM sync_tombstone UNION ALL SELECT dev, counter FROM sync_self) c
         JOIN sync_device d ON d.n = c.dev GROUP BY d.id",
    )?;
    let rows = statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

/// `{device: highest counter seen}`: what this store already has.
pub(crate) fn vector(conn: &Connection) -> Result<String, CoreError> {
    require_enabled(conn)?;
    flush(conn)?;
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
// shortcut: scans every cell and filters in Rust (tens of ms at 50k cells); add a (dev, counter) index if that hurts.
pub(crate) fn changes_since(conn: &Connection, vector_json: &str) -> Result<String, CoreError> {
    require_enabled(conn)?;
    let have: BTreeMap<String, i64> = serde_json::from_str(vector_json)
        .map_err(|e| CoreError::invalid(format!("The vector is not {{device: counter}}: {e}")))?;
    flush(conn)?;
    let newer = |d: &str, n: i64| n > have.get(d).copied().unwrap_or(0);
    let tx = conn.unchecked_transaction()?; // one snapshot for all the reads below
    let mut set = ChangeSet { vector: vector_map(&tx)?, cells: vec![], orders: vec![], tombstones: vec![] };

    let mut statement = tx.prepare(
        "SELECT x.tbl, x.row_id, x.hlc, d.id, x.counter FROM sync_tombstone x JOIN sync_device d ON d.n = x.dev",
    )?;
    for row in statement
        .query_map([], |r| Ok(Tomb { t: r.get(0)?, r: r.get(1)?, h: r.get(2)?, d: r.get(3)?, n: r.get(4)? }))?
    {
        let tomb = row?;
        if newer(&tomb.d, tomb.n) {
            set.tombstones.push(tomb);
        }
    }

    type Stamped = (String, i64, String, i64); // column, hlc, device, counter
    let mut rows: BTreeMap<(String, String), Vec<Stamped>> = BTreeMap::new();
    let mut statement = tx.prepare(
        "SELECT x.tbl, x.row_id, x.col, x.hlc, d.id, x.counter FROM sync_cell x JOIN sync_device d ON d.n = x.dev",
    )?;
    for row in statement.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?, r.get(5)?)))? {
        let (t, r, c, h, d, n): (String, String, String, i64, String, i64) = row?;
        if !newer(&d, n) {
            continue;
        }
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
    Ok(serde_json::to_string(&set).expect("a change set serializes"))
}
