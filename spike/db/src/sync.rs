// Throwaway spike code: sync tables, trigger generator, changes_since, apply, dump.
use rusqlite::{Connection, OptionalExtension, params, params_from_iter, types::Value};
use std::collections::{BTreeMap, HashMap};

// parents first
pub const TABLES: &[&str] =
    &["project", "lane", "label", "module", "cycle", "task", "task_label", "item_link", "pin", "task_change"];

pub const HLC_EXPR: &str = "max(hlc + 1, CAST(unixepoch('subsec') * 1000 AS INTEGER) * 65536)";

pub fn keys(t: &str) -> Vec<&'static str> {
    match t {
        "task_label" => vec!["task_id", "label_id"],
        "task_change" => vec!["sync_id"], // history rows are edited (coalesced) and deleted: they need their own stable id
        _ => vec!["id"],
    }
}

pub fn cell_cols(conn: &Connection, t: &str) -> Vec<String> {
    // "present" is a pseudo cell written at insert: the row's incarnation, compared with tombstones
    let mut v = vec!["present".to_string()];
    if t == "task_label" {
        return v;
    }
    let k = keys(t);
    let mut st = conn.prepare(&format!("PRAGMA table_info({t})")).unwrap();
    v.extend(st.query_map([], |r| r.get::<_, String>(1)).unwrap().map(|c| c.unwrap()).filter(|c| !k.contains(&c.as_str()) && c != "seq"));
    v
}

fn rid(t: &str, p: &str) -> String {
    keys(t).iter().map(|k| format!("{p}.{k}")).collect::<Vec<_>>().join(" || '|' || ")
}

const TABLES_SQL: &str = "
CREATE TABLE IF NOT EXISTS sync_self (device TEXT NOT NULL, counter INTEGER NOT NULL, hlc INTEGER NOT NULL, applying INTEGER NOT NULL DEFAULT 0);
INSERT INTO sync_self SELECT lower(hex(randomblob(8))), 0, 0, 0 WHERE NOT EXISTS (SELECT 1 FROM sync_self);
CREATE TABLE IF NOT EXISTS sync_cell (tbl TEXT NOT NULL, row_id TEXT NOT NULL, col TEXT NOT NULL, hlc INTEGER NOT NULL, device TEXT NOT NULL, counter INTEGER NOT NULL, PRIMARY KEY (tbl, row_id, col)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS sync_cell_by_counter ON sync_cell (device, counter);
CREATE TABLE IF NOT EXISTS sync_tombstone (tbl TEXT NOT NULL, row_id TEXT NOT NULL, hlc INTEGER NOT NULL, device TEXT NOT NULL, counter INTEGER NOT NULL, PRIMARY KEY (tbl, row_id)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS sync_tombstone_by_counter ON sync_tombstone (device, counter);
";

/// All trigger (name, sql) pairs for the synced tables.
pub fn triggers(conn: &Connection) -> Vec<(String, String)> {
    let mut out = vec![];
    let bump = |n: usize| format!("UPDATE sync_self SET counter = counter + {n}, hlc = {HLC_EXPR} WHERE applying = 0;");
    for &t in TABLES {
        let cols = cell_cols(conn, t);
        let n = cols.len();
        let vals = cols
            .iter()
            .enumerate()
            .map(|(i, c)| format!("SELECT '{c}' AS col, {} AS i", i + 1))
            .collect::<Vec<_>>()
            .join(" UNION ALL ");
        let pre = if t == "task_change" { "UPDATE task_change SET sync_id = lower(hex(randomblob(16))) WHERE seq = NEW.seq AND sync_id IS NULL; " } else { "" };
        out.push((
            format!("sync_{t}_i"),
            format!(
                "CREATE TRIGGER sync_{t}_i AFTER INSERT ON {t} BEGIN {pre}{} \
                 INSERT OR REPLACE INTO sync_cell SELECT '{t}', {}, v.col, s.hlc, s.device, s.counter - {n} + v.i \
                 FROM sync_self s, ({vals}) v WHERE s.applying = 0; END",
                bump(n),
                if t == "task_change" { "(SELECT sync_id FROM task_change WHERE seq = NEW.seq)".to_string() } else { rid(t, "NEW") }
            ),
        ));
        if t != "task_label" {
            for c in cols.iter().filter(|c| *c != "present") {
                out.push((
                    format!("sync_{t}_u_{c}"),
                    format!(
                        "CREATE TRIGGER sync_{t}_u_{c} AFTER UPDATE OF {c} ON {t} WHEN OLD.{c} IS NOT NEW.{c} BEGIN {} \
                         INSERT INTO sync_cell SELECT '{t}', {}, '{c}', hlc, device, counter FROM sync_self WHERE applying = 0 ON CONFLICT (tbl, row_id, col) DO UPDATE SET hlc = excluded.hlc, device = excluded.device, counter = excluded.counter; END",
                        bump(1),
                        rid(t, "NEW")
                    ),
                ));
            }
        }
        // cells of a vanished row go always (also for remote/cascade deletes); the tombstone only for local deletes
        let tomb = if t == "task_change" {
            String::new()
        } else {
            format!(
                "{} INSERT INTO sync_tombstone SELECT '{t}', {}, hlc, device, counter FROM sync_self WHERE applying = 0 ON CONFLICT (tbl, row_id) DO UPDATE SET hlc = excluded.hlc, device = excluded.device, counter = excluded.counter;",
                bump(1),
                rid(t, "OLD")
            )
        };
        out.push((
            format!("sync_{t}_d"),
            format!(
                "CREATE TRIGGER sync_{t}_d AFTER DELETE ON {t} BEGIN DELETE FROM sync_cell WHERE tbl = '{t}' AND row_id = {}; {tomb} END",
                rid(t, "OLD")
            ),
        ));
    }
    out
}

/// Creates tables and installs missing/stale triggers. Returns (installed, dropped_stale).
pub fn ensure_sync(conn: &Connection) -> (usize, usize) {
    if std::env::var("NOIDX").is_ok() {
        let sql: String = TABLES_SQL.lines().filter(|l| !l.starts_with("CREATE INDEX")).collect::<Vec<_>>().join("
");
        conn.execute_batch(&sql).unwrap();
    } else {
        conn.execute_batch(TABLES_SQL).unwrap();
    }
    if conn.prepare("SELECT sync_id FROM task_change LIMIT 0").is_err() {
        conn.execute_batch("ALTER TABLE task_change ADD COLUMN sync_id TEXT").unwrap();
    }
    conn.execute_batch(
        "CREATE UNIQUE INDEX IF NOT EXISTS task_change_sync_id ON task_change (sync_id); UPDATE task_change SET sync_id = lower(hex(randomblob(16))) WHERE sync_id IS NULL",
    )
    .unwrap();
    let want = triggers(conn);
    let mut have: HashMap<String, String> = HashMap::new();
    let mut st = conn.prepare("SELECT name, sql FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'sync\\_%' ESCAPE '\\'").unwrap();
    for r in st.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?))).unwrap() {
        let (n, s) = r.unwrap();
        have.insert(n, s);
    }
    drop(st);
    let (mut inst, mut dropped) = (0, 0);
    for (n, s) in &want {
        match have.remove(n) {
            Some(old) if &old == s => {}
            Some(_) => {
                conn.execute_batch(&format!("DROP TRIGGER {n}")).unwrap();
                conn.execute_batch(s).unwrap();
                inst += 1;
                dropped += 1;
            }
            None => {
                conn.execute_batch(s).unwrap();
                inst += 1;
            }
        }
    }
    for (n, _) in have {
        conn.execute_batch(&format!("DROP TRIGGER {n}")).unwrap();
        dropped += 1;
    }
    (inst, dropped)
}

pub fn drop_triggers(conn: &Connection) {
    for (n, _) in triggers(conn) {
        conn.execute_batch(&format!("DROP TRIGGER IF EXISTS {n}")).unwrap();
    }
}

/// Give existing rows cells (for a store that had data before sync was installed).
pub fn backfill(conn: &Connection) {
    let (dev, mut counter, hlc): (String, i64, i64) =
        conn.query_row("SELECT device, counter, hlc FROM sync_self", [], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).unwrap();
    let hlc = hlc + 1;
    conn.execute("UPDATE sync_self SET applying = 1", []).unwrap();
    for &t in TABLES {
        let n: i64 = conn.query_row(&format!("SELECT count(*) FROM {t}"), [], |r| r.get(0)).unwrap();
        for c in cell_cols(conn, t) {
            let sql = format!(
                "INSERT OR IGNORE INTO sync_cell SELECT '{t}', {}, '{c}', ?1, ?2, ?3 + row_number() OVER () FROM {t} AS NEW",
                rid(t, "NEW")
            );
            conn.execute(&sql, params![hlc, dev, counter]).unwrap();
            counter += n;
        }
    }
    conn.execute("UPDATE sync_self SET counter = ?1, hlc = ?2, applying = 0", params![counter, hlc]).unwrap();
}

#[derive(Debug, Clone)]
pub struct Change {
    pub tbl: String,
    pub row_id: String,
    pub col: Option<String>, // None = tombstone
    pub value: Value,
    pub hlc: i64,
    pub device: String,
    pub counter: i64,
}

pub fn vector(conn: &Connection) -> HashMap<String, i64> {
    let mut v = HashMap::new();
    let mut st = conn
        .prepare("SELECT device, max(counter) FROM (SELECT device, counter FROM sync_cell UNION ALL SELECT device, counter FROM sync_tombstone) GROUP BY device")
        .unwrap();
    for r in st.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, i64>(1)?))).unwrap() {
        let (d, c) = r.unwrap();
        v.insert(d, c);
    }
    let (d, c): (String, i64) = conn.query_row("SELECT device, counter FROM sync_self", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
    v.insert(d, c);
    v
}

pub fn changes_since(conn: &Connection, vec: &HashMap<String, i64>) -> Vec<Change> {
    let newer = |d: &str, c: i64| c > *vec.get(d).unwrap_or(&0);
    let mut out = vec![];
    let mut st = conn.prepare("SELECT tbl, row_id, hlc, device, counter FROM sync_tombstone").unwrap();
    for r in st.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?, r.get::<_, i64>(2)?, r.get::<_, String>(3)?, r.get::<_, i64>(4)?))).unwrap() {
        let (tbl, row_id, hlc, device, counter) = r.unwrap();
        if newer(&device, counter) {
            out.push(Change { tbl, row_id, col: None, value: Value::Null, hlc, device, counter });
        }
    }
    drop(st);
    let mut rows: BTreeMap<(String, String), Vec<(String, i64, String, i64)>> = BTreeMap::new();
    let mut st = conn.prepare("SELECT tbl, row_id, col, hlc, device, counter FROM sync_cell").unwrap();
    for r in st.query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?, r.get::<_, String>(2)?, r.get::<_, i64>(3)?, r.get::<_, String>(4)?, r.get::<_, i64>(5)?))).unwrap() {
        let (t, id, c, h, d, n) = r.unwrap();
        if newer(&d, n) {
            rows.entry((t, id)).or_default().push((c, h, d, n));
        }
    }
    drop(st);
    for ((t, id), cells) in rows {
        let k = keys(&t);
        let parts: Vec<&str> = id.split('|').collect();
        let cols: Vec<&str> = cells.iter().filter(|c| c.0 != "present").map(|c| c.0.as_str()).collect();
        let sel = if cols.is_empty() { "1".to_string() } else { cols.join(", ") };
        let wh = k.iter().enumerate().map(|(i, c)| format!("{c} = ?{}", i + 1)).collect::<Vec<_>>().join(" AND ");
        let vals: Option<Vec<Value>> = conn
            .prepare_cached(&format!("SELECT {sel} FROM {t} WHERE {wh} LIMIT 1"))
            .unwrap()
            .query_row(params_from_iter(parts.iter()), |r| (0..cols.len().max(1)).map(|i| r.get::<_, Value>(i)).collect())
            .optional()
            .unwrap();
        let Some(vals) = vals else { continue }; // row gone (cascade)
        let mut ci = 0;
        for (c, hlc, device, counter) in cells {
            let value = if c == "present" { Value::Integer(1) } else { ci += 1; vals[ci - 1].clone() };
            out.push(Change { tbl: t.clone(), row_id: id.clone(), col: Some(c), value, hlc, device, counter });
        }
    }
    out
}

#[derive(Debug, Default, Clone)]
pub struct Stats {
    pub rows_inserted: usize,
    pub cells_applied: usize,
    pub cells_lost: usize,
    pub tombstones: usize,
    pub failed: Vec<String>,
    pub orphans_removed: usize,
}

pub fn apply(conn: &Connection, changes: &[Change]) -> Result<Stats, rusqlite::Error> {
    let mut s = Stats::default();
    let tx = rusqlite::Transaction::new_unchecked(conn, rusqlite::TransactionBehavior::Immediate)?;
    tx.execute_batch("PRAGMA defer_foreign_keys = ON")?;
    let maxh = changes.iter().map(|c| c.hlc).max().unwrap_or(0);
    tx.execute("UPDATE sync_self SET applying = 1, hlc = max(hlc, ?1)", [maxh])?;
    let key_where = |t: &str| keys(t).iter().enumerate().map(|(i, c)| format!("{c} = ?{}", i + 1)).collect::<Vec<_>>().join(" AND ");
    let cell_of = |t: &str, id: &str, col: &str| -> Option<(i64, String)> {
        tx.query_row("SELECT hlc, device FROM sync_cell WHERE tbl=?1 AND row_id=?2 AND col=?3", params![t, id, col], |r| Ok((r.get(0)?, r.get(1)?))).optional().unwrap()
    };
    let tomb_of = |t: &str, id: &str| -> Option<(i64, String)> {
        tx.query_row("SELECT hlc, device FROM sync_tombstone WHERE tbl=?1 AND row_id=?2", params![t, id], |r| Ok((r.get(0)?, r.get(1)?))).optional().unwrap()
    };
    let order = |t: &str| TABLES.iter().position(|x| *x == t).unwrap();
    // phase 1: record tombstones (so cells for dead rows are skipped); phase 2 cells; phase 3 delete rows,
    // after cells so that a lane's tasks moved away elsewhere are not cascaded with it
    let mut to_delete: Vec<&Change> = vec![];
    for c in changes.iter().filter(|c| c.col.is_none()) {
        let mine = tomb_of(&c.tbl, &c.row_id);
        let theirs = (c.hlc, c.device.clone());
        if mine.as_ref().is_none_or(|m| *m < theirs) {
            tx.execute("INSERT OR REPLACE INTO sync_tombstone VALUES (?1,?2,?3,?4,?5)", params![c.tbl, c.row_id, c.hlc, c.device, c.counter])?;
        }
        s.tombstones += 1;
        to_delete.push(c);
    }
    let mut groups: BTreeMap<(usize, String), Vec<&Change>> = BTreeMap::new();
    for c in changes.iter().filter(|c| c.col.is_some()) {
        groups.entry((order(&c.tbl), c.row_id.clone())).or_default().push(c);
    }
    for ((_, id), cs) in groups {
        let t = cs[0].tbl.as_str();
        if let Some(ts) = tomb_of(t, &id) {
            let alive = cs.iter().any(|c| c.col.as_deref() == Some("present") && (c.hlc, c.device.clone()) > ts);
            if !alive {
                continue;
            }
        }
        let parts: Vec<&str> = id.split('|').collect();
        let exists: bool = tx.query_row(&format!("SELECT EXISTS (SELECT 1 FROM {t} WHERE {})", key_where(t)), params_from_iter(parts.iter()), |r| r.get(0))?;
        let mut record = |c: &Change| {
            tx.execute("INSERT OR REPLACE INTO sync_cell VALUES (?1,?2,?3,?4,?5,?6)", params![c.tbl, c.row_id, c.col, c.hlc, c.device, c.counter]).unwrap();
        };
        if !exists {
            let real: Vec<&&Change> = cs.iter().filter(|c| c.col.as_deref() != Some("present")).collect();
            let mut names: Vec<&str> = keys(t);
            names.extend(real.iter().map(|c| c.col.as_deref().unwrap()));
            let mut vals: Vec<Value> = parts.iter().map(|p| Value::Text(p.to_string())).collect();
            vals.extend(real.iter().map(|c| c.value.clone()));
            let ph = (1..=names.len()).map(|i| format!("?{i}")).collect::<Vec<_>>().join(",");
            match tx.execute(&format!("INSERT INTO {t} ({}) VALUES ({ph})", names.join(",")), params_from_iter(vals.iter())) {
                Ok(_) => {
                    s.rows_inserted += 1;
                    for c in &cs {
                        record(c);
                        s.cells_applied += 1;
                    }
                }
                Err(e) => s.failed.push(format!("insert {t} {id}: {e}{}", if std::env::var("SHOWFAIL").is_ok() { format!(" cols={:?} tomb={:?}", names, tomb_of(t, &id)) } else { String::new() })),
            }
        } else {
            for c in cs {
                let col = c.col.as_deref().unwrap();
                let wins = cell_of(t, &id, col).is_none_or(|m| m < (c.hlc, c.device.clone()));
                if !wins {
                    s.cells_lost += 1;
                    continue;
                }
                if col != "present" {
                    let mut p: Vec<Value> = vec![c.value.clone()];
                    p.extend(parts.iter().map(|x| Value::Text(x.to_string())));
                    let wh = keys(t).iter().enumerate().map(|(i, k)| format!("{k} = ?{}", i + 2)).collect::<Vec<_>>().join(" AND ");
                    if let Err(e) = tx.execute(&format!("UPDATE {t} SET {col} = ?1 WHERE {wh}"), params_from_iter(p.iter())) {
                        s.failed.push(format!("update {t} {id}.{col}: {e}"));
                        continue;
                    }
                }
                record(c);
                s.cells_applied += 1;
            }
        }
    }
    for c in to_delete {
        let theirs = (c.hlc, c.device.clone());
        if cell_of(&c.tbl, &c.row_id, "present").is_some_and(|m| m > theirs) {
            continue; // re-created after the delete
        }
        let parts: Vec<&str> = c.row_id.split('|').collect();
        tx.execute(&format!("DELETE FROM {} WHERE {}", c.tbl, key_where(&c.tbl)), params_from_iter(parts.iter()))?;
    }
    // dangling parents (a lane deleted on one side while the other moved a task in): cascade / set null
    loop {
        let bad: Vec<(String, i64, String)> = {
            let mut st = tx.prepare("PRAGMA foreign_key_check")?;
            st.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?.collect::<Result<_, _>>()?
        };
        if bad.is_empty() {
            break;
        }
        for (child, rowid, parent) in bad {
            s.orphans_removed += 1;
            if child == "task" && (parent == "cycle" || parent == "module") {
                tx.execute(&format!("UPDATE task SET {parent}_id = NULL WHERE rowid = ?1"), [rowid])?;
            } else {
                tx.execute(&format!("DELETE FROM {child} WHERE rowid = ?1"), [rowid])?;
            }
        }
    }
    tx.execute("UPDATE sync_self SET applying = 0", [])?;
    tx.commit()?;
    Ok(s)
}

/// Full dump of all synced tables (seq dropped), sorted: for equality checks.
pub fn dump(conn: &Connection) -> Vec<String> {
    let mut out = vec![];
    for &t in TABLES {
        let mut cols: Vec<String> = conn
            .prepare(&format!("PRAGMA table_info({t})"))
            .unwrap()
            .query_map([], |r| r.get::<_, String>(1))
            .unwrap()
            .map(|c| c.unwrap())
            .collect();
        cols.retain(|c| c != "seq");
        let mut st = conn.prepare(&format!("SELECT {} FROM {t}", cols.join(","))).unwrap();
        let mut rows: Vec<String> = st
            .query_map([], |r| {
                Ok((0..cols.len()).map(|i| format!("{:?}", r.get::<_, Value>(i).unwrap())).collect::<Vec<_>>().join("|"))
            })
            .unwrap()
            .map(|x| format!("{t}:{}", x.unwrap()))
            .collect();
        out.append(&mut rows);
    }
    out.sort();
    out
}
