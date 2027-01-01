#[allow(unused_imports)]
use crate::{StoreAccess as _, SyncStore as _};
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, OnceLock};

use rusqlite::Connection;

use super::{TABLES, exchange as x};
use openboard_core::CoreError;
use openboard_core::plugin_api as db;
use openboard_core::{ImportMode, LinkKind, PinKind, ProjectStore, TaskItem, TaskStatus};

static COUNTER: AtomicUsize = AtomicUsize::new(0);

fn scratch() -> PathBuf {
    static DIR: OnceLock<PathBuf> = OnceLock::new();
    DIR.get_or_init(|| {
        let dir = std::env::temp_dir().join(format!("openboard-sync-{}", std::process::id()));
        // A folder with our process id is left over from an earlier run whose id Windows reused.
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    })
    .clone()
}

pub(super) fn fresh_path() -> PathBuf {
    scratch().join(format!("{}.sqlite", COUNTER.fetch_add(1, Ordering::Relaxed)))
}

/// Removes the files after the stores that use them are closed (fields drop in order).
pub(super) struct Cleanup(pub(super) Vec<PathBuf>);

impl Drop for Cleanup {
    fn drop(&mut self) {
        for path in &self.0 {
            for suffix in ["", "-wal", "-shm"] {
                let _ = std::fs::remove_file(format!("{}{suffix}", path.display()));
            }
        }
    }
}

struct Pair {
    a: Arc<ProjectStore>,
    b: Arc<ProjectStore>,
    _files: Cleanup,
}

pub(super) fn open(path: &Path) -> Arc<ProjectStore> {
    crate::register();
    ProjectStore::open(path.to_string_lossy().into_owned()).unwrap()
}

fn seed(s: &ProjectStore) {
    let p = s.create_project("Alpha".into()).unwrap();
    let lanes = s.lanes(p.id.clone()).unwrap();
    let mut tasks = vec![];
    for lane in &lanes[..3] {
        for n in 0..3 {
            tasks.push(s.create_task(lane.id.clone(), format!("{} {n}", lane.name), false).unwrap());
        }
    }
    let label = s.create_label(p.id.clone(), "bug".into(), "#ff0000".into()).unwrap();
    s.set_task_labels(tasks[0].id.clone(), vec![label.id]).unwrap();
    s.create_cycle(p.id.clone(), "Sprint".into(), "2026-01-01".into(), "2026-01-14".into()).unwrap();
    s.create_module(p.id.clone(), "Core".into(), "".into()).unwrap();
    s.add_link(tasks[0].id.clone(), LinkKind::Relates, tasks[1].id.clone()).unwrap();
    s.pin_item(PinKind::Task, tasks[2].id.clone()).unwrap();
    s.archive_task(tasks[8].id.clone()).unwrap();
}

pub(super) fn template() -> &'static Path {
    static T: OnceLock<PathBuf> = OnceLock::new();
    T.get_or_init(|| {
        let path = fresh_path();
        let s = open(&path.with_extension("seed"));
        seed(&s);
        s.sync_enable("a".into()).unwrap();
        s.connection().execute(&format!("VACUUM INTO '{}'", path.display()), []).unwrap();
        path
    })
}

/// Two stores that start as copies of one synced store; the second becomes device "b".
fn pair() -> Pair {
    let (pa, pb) = (fresh_path(), fresh_path());
    std::fs::copy(template(), &pa).unwrap();
    std::fs::copy(template(), &pb).unwrap();
    let (a, b) = (open(&pa), open(&pb));
    let c = b.connection();
    c.execute("INSERT INTO obsync_device (id) VALUES ('b')", []).unwrap();
    c.execute("UPDATE obsync_self SET dev = (SELECT n FROM obsync_device WHERE id = 'b'), counter = 0", []).unwrap();
    drop(c);
    Pair { a, b, _files: Cleanup(vec![pa, pb]) }
}

pub(super) fn tick() {
    std::thread::sleep(std::time::Duration::from_millis(3));
}

/// One exchange both ways; returns what `a` and `b` reported for what they applied.
fn exchange(a: &ProjectStore, b: &ProjectStore) -> (serde_json::Value, serde_json::Value) {
    let for_b = a.sync_changes_since(b.sync_vector().unwrap()).unwrap();
    let for_a = b.sync_changes_since(a.sync_vector().unwrap()).unwrap();
    let on_a = a.sync_apply(for_a).unwrap();
    let on_b = b.sync_apply(for_b).unwrap();
    (serde_json::from_str(&on_a).unwrap(), serde_json::from_str(&on_b).unwrap())
}

/// Exchanges until the dumps agree, then once more to see they stay that way.
fn converge(a: &ProjectStore, b: &ProjectStore, what: &str) {
    for _ in 0..8 {
        exchange(a, b);
        if dump(a) == dump(b) {
            exchange(a, b);
            let (da, db) = (dump(a), dump(b));
            if da != db {
                diverged(&da, &db, what);
            }
            return;
        }
    }
    diverged(&dump(a), &dump(b), what);
}

fn diverged(a: &[String], b: &[String], what: &str) -> ! {
    let only_a: Vec<_> = a.iter().filter(|x| !b.contains(x)).collect();
    let only_b: Vec<_> = b.iter().filter(|x| !a.contains(x)).collect();
    panic!("{what}: stores differ\nonly in a: {only_a:#?}\nonly in b: {only_b:#?}");
}

/// Every synced table, sorted. Task and lane order are compared as ranks, not as raw `sort_order` numbers.
pub(super) fn dump(s: &ProjectStore) -> Vec<String> {
    let conn = s.connection();
    let mut out = vec![];
    for t in TABLES {
        let mut cols: Vec<String> = conn
            .prepare(&format!("PRAGMA table_info({t})"))
            .unwrap()
            .query_map([], |r| r.get(1))
            .unwrap()
            .map(Result::unwrap)
            .collect();
        cols.retain(|c| c != "seq" && !(super::is_history(t) && super::LOCAL_HISTORY.contains(&c.as_str())));
        let exprs: Vec<String> = cols
            .iter()
            .map(|c| match (t, c.as_str()) {
                ("task", "sort_order") => "(SELECT count(*) FROM task o WHERE o.lane_id = x.lane_id AND (o.sort_order, o.id) < (x.sort_order, x.id))".into(),
                ("lane", "sort_order") => "(SELECT count(*) FROM lane o WHERE o.project_id = x.project_id AND (o.sort_order, o.id) < (x.sort_order, x.id))".into(),
                _ => format!("x.{c}"),
            })
            .collect();
        // A running timer is each device's own.
        let sql = format!(
            "SELECT {} FROM {t} x WHERE true{}",
            exprs.iter().map(|e| format!("quote({e})")).collect::<Vec<_>>().join(", "),
            super::shared_only(t)
        );
        let mut statement = conn.prepare(&sql).unwrap();
        let n = cols.len();
        for row in
            statement.query_map([], |r| (0..n).map(|i| r.get::<_, String>(i)).collect::<Result<Vec<_>, _>>()).unwrap()
        {
            out.push(format!("{t}:{}", row.unwrap().join("|")));
        }
    }
    out.sort();
    out
}

fn count(s: &ProjectStore, sql: &str) -> i64 {
    s.connection().query_row(sql, [], |r| r.get(0)).unwrap()
}

fn first_project(s: &ProjectStore) -> String {
    s.projects(true).unwrap()[0].id.clone()
}

fn lane_ids(s: &ProjectStore) -> Vec<String> {
    s.lanes(first_project(s)).unwrap().into_iter().map(|l| l.id).collect()
}

fn lane_order(s: &ProjectStore, lane: &str) -> Vec<String> {
    s.tasks(first_project(s)).unwrap().into_iter().filter(|t| t.lane_id == lane).map(|t| t.id).collect()
}

#[test]
fn sync_is_off_until_enabled_and_leaves_nothing_behind() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    seed(&s);
    let sql =
        "SELECT count(*) FROM sqlite_master WHERE name LIKE 'obsync\\_%' ESCAPE '\\' AND name <> 'task_change_sync_id'";
    assert_eq!(count(&s, sql), 0, "a fresh store has no sync tables or triggers");
    assert!(s.sync_vector().is_err());
    s.sync_enable("x".into()).unwrap();
    s.sync_enable("x".into()).unwrap();
    assert!(s.sync_enable("y".into()).is_err(), "another device id is refused");
    assert!(count(&s, "SELECT count(*) FROM sqlite_master WHERE type = 'trigger'") > 70);
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_cell WHERE tbl = 'task' AND col = 'present'"), 9);
    s.sync_disable().unwrap();
    assert_eq!(count(&s, sql), 0);
    assert_eq!(count(&s, "SELECT count(*) FROM sqlite_master WHERE type = 'trigger'"), 0);
    s.create_project("After".into()).unwrap();
}

/// A PC whose clock runs ahead wins edits until the others have synced with it; from then on their clocks start
/// from its stamps, so their next edits win again. Also with a clock that is wildly wrong (the year 2200).
#[test]
fn clock_skew_a_fast_clock_wins_until_the_others_catch_up() {
    let ms = 65_536i64; // one millisecond of HLC
    for (what, ahead) in [("an hour", 3_600_000 * ms), ("the year 2200", 174 * 365 * 86_400_000 * ms)] {
        let p = pair();
        let now: i64 =
            p.b.connection()
                .query_row("SELECT CAST(unixepoch('subsec') * 1000 AS INTEGER) * 65536", [], |r| r.get(0))
                .unwrap();
        p.b.connection().execute("UPDATE obsync_self SET hlc = ?1", [now + ahead]).unwrap();
        let project = first_project(&p.a);
        let title = |s: &ProjectStore| s.tasks(project.clone()).unwrap()[0].title.clone();
        let mut u = p.b.tasks(project.clone()).unwrap()[0].clone();
        u.title = "b, clock ahead".into();
        p.b.update_task(u).unwrap();
        tick();
        let mut t = p.a.tasks(project.clone()).unwrap()[0].clone();
        t.title = "a, later in real time".into();
        p.a.update_task(t).unwrap();
        converge(&p.a, &p.b, what);
        assert_eq!((title(&p.a), title(&p.b)), ("b, clock ahead".into(), "b, clock ahead".into()), "{what}");

        let mut t = p.a.tasks(project.clone()).unwrap()[0].clone();
        t.title = "a, after the sync".into();
        p.a.update_task(t).unwrap();
        converge(&p.a, &p.b, what);
        assert_eq!((title(&p.a), title(&p.b)), ("a, after the sync".into(), "a, after the sync".into()), "{what}");
        let hlc = |s: &ProjectStore| -> i64 {
            s.connection().query_row("SELECT hlc FROM obsync_self", [], |r| r.get(0)).unwrap()
        };
        assert!(hlc(&p.a) >= now + ahead && hlc(&p.b) >= now + ahead, "{what}: both clocks start from the fast one");
    }
}

#[test]
fn rule1_last_writer_wins_per_cell() {
    let p = pair();
    let sql = "SELECT sql FROM sqlite_master WHERE name = 'obsync_cell'";
    let ddl: String = p.a.connection().query_row(sql, [], |r| r.get(0)).unwrap();
    assert!(ddl.contains("WITHOUT ROWID"));
    let mut t = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    t.title = "from a".into();
    t.priority = openboard_core::Priority::High;
    p.a.update_task(t.clone()).unwrap();
    tick();
    t.title = "from b".into();
    t.priority = openboard_core::Priority::NoPriority;
    let mut u = p.b.tasks(first_project(&p.b)).unwrap()[0].clone();
    u.title = "from b".into();
    p.b.update_task(u).unwrap();
    converge(&p.a, &p.b, "rule 1");
    for s in [&p.a, &p.b] {
        let t = &s.tasks(first_project(s)).unwrap()[0];
        assert_eq!(t.title, "from b");
        assert_eq!(t.priority, openboard_core::Priority::High, "cells merge one by one");
    }
}

#[test]
fn rule2_order_is_one_cell_per_lane_and_unknown_ids_go_last() {
    let p = pair();
    let lane = lane_ids(&p.a)[0].clone();
    let new = p.b.create_task(lane.clone(), "new".into(), false).unwrap();
    tick();
    let last = lane_order(&p.a, &lane)[2].clone();
    p.a.move_task(last.clone(), lane.clone(), 0).unwrap();
    assert_eq!(count(&p.a, "SELECT count(*) FROM obsync_cell WHERE tbl = 'task' AND col = 'sort_order'"), 0);
    converge(&p.a, &p.b, "rule 2");
    for s in [&p.a, &p.b] {
        let order = lane_order(s, &lane);
        assert_eq!((&order[0], order.last().unwrap()), (&last, &new.id));
        assert_eq!(order.len(), 4);
    }
}

fn counter(s: &ProjectStore) -> i64 {
    count(s, "SELECT counter FROM obsync_self")
}

fn order_hlc(s: &ProjectStore, lane: &str) -> i64 {
    count(s, &format!("SELECT hlc FROM obsync_cell WHERE tbl = 'lane_tasks' AND row_id = '{lane}' AND col = 'order'"))
}

/// The later edit wins an order, whichever device reads its changes last (stamps come from the edit, not the sync).
#[test]
fn rule2_the_later_edit_wins_whichever_device_syncs_last() {
    for a_syncs_last in [true, false] {
        let p = pair();
        let lane = lane_ids(&p.a)[0].clone();
        let ids = lane_order(&p.a, &lane);
        p.a.move_task(ids[2].clone(), lane.clone(), 0).unwrap();
        tick();
        p.b.move_task(ids[1].clone(), lane.clone(), 0).unwrap();
        tick();
        let later = lane_order(&p.b, &lane);
        assert_ne!(lane_order(&p.a, &lane), later);
        let last = if a_syncs_last { &p.a } else { &p.b };
        last.sync_vector().unwrap();
        converge(&p.a, &p.b, "later edit");
        assert_eq!(
            (lane_order(&p.a, &lane), lane_order(&p.b, &lane)),
            (later.clone(), later),
            "a last: {a_syncs_last}"
        );
    }
}

/// A store enabled with the old (mark dirty) triggers gets the stamping triggers on reopening.
#[test]
fn a_store_with_the_old_order_triggers_is_upgraded_on_reopen() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    std::fs::copy(template(), &path).unwrap();
    let s = open(&path);
    let lane = lane_ids(&s)[0].clone();
    {
        let c = s.connection();
        c.execute_batch(
            "CREATE TABLE obsync_dirty (kind TEXT NOT NULL, id TEXT NOT NULL, PRIMARY KEY (kind, id)) WITHOUT ROWID",
        )
        .unwrap();
        for (table, kind, parent) in [("task", "lane_tasks", "lane_id"), ("lane", "project_lanes", "project_id")] {
            let mark = format!("INSERT INTO obsync_dirty VALUES ('{kind}', NEW.{parent}) ON CONFLICT DO NOTHING;");
            let idle = "WHEN (SELECT applying FROM obsync_self) = 0";
            c.execute_batch(&format!(
                "DROP TRIGGER obsync_{table}_o_i; DROP TRIGGER obsync_{table}_o_u;
                 CREATE TRIGGER obsync_{table}_o_i AFTER INSERT ON {table} {idle} BEGIN {mark} END;
                 CREATE TRIGGER obsync_{table}_o_u AFTER UPDATE OF sort_order, {parent} ON {table} {idle} \
                 AND (OLD.sort_order IS NOT NEW.sort_order OR OLD.{parent} IS NOT NEW.{parent}) BEGIN {mark} END"
            ))
            .unwrap();
        }
        c.execute("INSERT INTO obsync_dirty VALUES ('lane_tasks', ?1)", [&lane]).unwrap();
    }
    let before = order_hlc(&s, &lane);
    drop(s);
    let s = open(&path);
    assert_eq!(count(&s, "SELECT count(*) FROM sqlite_master WHERE name = 'obsync_dirty'"), 0);
    assert!(order_hlc(&s, &lane) > before, "what the old triggers left pending is stamped");
    let (hlc, n) = (order_hlc(&s, &lane), counter(&s));
    s.move_task(lane_order(&s, &lane)[2].clone(), lane.clone(), 0).unwrap();
    assert!(order_hlc(&s, &lane) > hlc && counter(&s) > n, "a move stamps the order cell at once");
}

#[test]
fn rule3_a_recreated_row_beats_its_tombstone() {
    let p = pair();
    let before = dump(&p.a);
    p.a.import_json(p.a.export_json().unwrap(), ImportMode::Replace).unwrap();
    assert!(count(&p.a, "SELECT count(*) FROM obsync_tombstone") > 20);
    converge(&p.a, &p.b, "rule 3");
    assert_eq!(count(&p.b, "SELECT count(*) FROM task"), 9);
    assert_eq!(dump(&p.b).len(), before.len());
}

#[test]
fn rule4_deletes_win_over_edits_and_cascades_are_captured() {
    let p = pair();
    let tasks = p.a.tasks(first_project(&p.a)).unwrap();
    p.a.delete_task(tasks[0].id.clone()).unwrap();
    tick();
    let mut edited = tasks[0].clone();
    edited.title = "late edit".into();
    p.b.update_task(edited).unwrap();
    converge(&p.a, &p.b, "rule 4 task");
    assert_eq!(count(&p.b, "SELECT count(*) FROM task"), 8);

    let project = first_project(&p.a);
    let mut other = p.b.tasks(project.clone()).unwrap()[0].clone();
    other.title = "older edit".into();
    p.b.update_task(other).unwrap();
    tick();
    p.a.delete_project(project).unwrap();
    converge(&p.a, &p.b, "rule 4 project");
    for table in
        ["project", "lane", "task", "label", "cycle", "module", "pin", "item_link", "outside_link", "task_change"]
    {
        assert_eq!(count(&p.b, &format!("SELECT count(*) FROM {table}")), 0, "{table}");
    }
}

#[test]
fn rule5_tasks_edited_after_a_delete_are_rescued_to_backlog() {
    let p = pair();
    let lanes = lane_ids(&p.a);
    p.a.delete_lane(lanes[1].clone(), lanes[0].clone()).unwrap();
    tick();
    let late = p.b.create_task(lanes[1].clone(), "late".into(), false).unwrap();
    // A task elsewhere hangs under it: A drops the link with the orphan, and must get it back.
    let child = lane_order(&p.b, &lanes[2])[1].clone();
    set_parent(&p.b, &child, &late.id);
    let (_, on_b) = exchange(&p.a, &p.b);
    assert_eq!(on_b["rescued"], serde_json::json!([late.id]));
    converge(&p.a, &p.b, "rule 5 lane");
    for s in [&p.a, &p.b] {
        assert_eq!(task_of(s, &child).parent_id.as_ref(), Some(&late.id));
        let t = s.tasks(first_project(s)).unwrap().into_iter().find(|t| t.id == late.id).unwrap();
        assert_eq!((t.lane_id.as_str(), t.status), (lanes[0].as_str(), TaskStatus::Backlog));
    }

    let project = first_project(&p.a);
    let moved = lane_order(&p.a, &lanes[2])[0].clone();
    p.a.delete_project(project.clone()).unwrap();
    tick();
    let mut t = p.b.tasks(project.clone()).unwrap().into_iter().find(|t| t.id == moved).unwrap();
    t.title = "kept".into();
    p.b.update_task(t).unwrap();
    converge(&p.a, &p.b, "rule 5 project");
    for s in [&p.a, &p.b] {
        let tasks = s.tasks(project.clone()).unwrap();
        assert_eq!(tasks.len(), 1);
        assert_eq!((tasks[0].title.as_str(), tasks[0].status), ("kept", TaskStatus::Backlog));
    }
}

#[test]
fn rule6_unique_clashes_keep_the_lower_id() {
    let p = pair();
    let tasks = p.a.tasks(first_project(&p.a)).unwrap();
    let (x, y) = (tasks[3].id.clone(), tasks[4].id.clone());
    for s in [&p.a, &p.b] {
        s.pin_item(PinKind::Task, x.clone()).unwrap();
        s.add_link(x.clone(), LinkKind::Blocks, y.clone()).unwrap();
    }
    converge(&p.a, &p.b, "rule 6");
    for s in [&p.a, &p.b] {
        assert_eq!(count(s, &format!("SELECT count(*) FROM pin WHERE task_id = '{x}'")), 1);
        assert_eq!(count(s, &format!("SELECT count(*) FROM item_link WHERE source_item = '{x}'")), 1);
    }
    let lowest: String =
        p.a.connection().query_row(&format!("SELECT id FROM pin WHERE task_id = '{x}'"), [], |r| r.get(0)).unwrap();
    let other: String =
        p.b.connection().query_row(&format!("SELECT id FROM pin WHERE task_id = '{x}'"), [], |r| r.get(0)).unwrap();
    assert_eq!(lowest, other);
}

#[test]
fn outside_links_sync_and_a_double_import_keeps_the_lower_id() {
    let p = pair();
    let tasks = p.a.tasks(first_project(&p.a)).unwrap();
    let (x, y) = (tasks[3].id.clone(), tasks[4].id.clone());
    p.a.connect_task(x.clone(), "github".into(), "o/r#1".into(), "https://x/1".into()).unwrap();
    converge(&p.a, &p.b, "outside link arrives");
    assert_eq!(p.b.outside_links(None, None).unwrap(), p.a.outside_links(None, None).unwrap());
    assert_eq!(count(&p.b, "SELECT count(*) FROM outside_link"), 1);

    // Both PCs import the same outside item for the same task at once: one row survives, the same one on both.
    p.a.connect_task(y.clone(), "github".into(), "o/r#2".into(), String::new()).unwrap();
    p.b.connect_task(y.clone(), "github".into(), "o/r#2".into(), String::new()).unwrap();
    converge(&p.a, &p.b, "outside link clash");
    for s in [&p.a, &p.b] {
        assert_eq!(count(s, &format!("SELECT count(*) FROM outside_link WHERE task_id = '{y}'")), 1);
    }

    p.a.disconnect_task(x.clone(), "github".into()).unwrap();
    converge(&p.a, &p.b, "outside link removed");
    assert!(p.b.outside_links(Some(x), None).unwrap().is_empty());
}

#[test]
fn history_of_modules_and_other_items_syncs_and_pairing_does_not_double_it() {
    let p = pair();
    let project = first_project(&p.a);
    // Core writes these when an agent or connector acts; a row here stands for that.
    let add = |s: &ProjectStore, field: &str| {
        s.connection()
            .execute(
                "INSERT INTO entity_change (entity, entity_id, project_id, at, field, new_value, actor, device, clock)
                 VALUES ('module', 'm', ?1, 1, ?2, 'x', 'agent', 'local-device', 'local-clock')",
                [&project, field],
            )
            .unwrap();
    };
    add(&p.a, "archived");
    converge(&p.a, &p.b, "entity history");
    let sql = "SELECT count(*) FROM entity_change WHERE entity = 'module'";
    assert_eq!((count(&p.a, sql), count(&p.b, sql)), (1, 1));
    // The columns that describe how this PC saw the edit stay here.
    let device: String = p.b.connection().query_row("SELECT device FROM entity_change", [], |r| r.get(0)).unwrap();
    assert_ne!(device, "local-device");
    add(&p.b, "restored");
    converge(&p.a, &p.b, "entity history again");
    assert_eq!((count(&p.a, sql), count(&p.b, sql)), (2, 2));
}

#[test]
fn a_store_synced_before_protocol_6_gets_history_and_outside_links_on_open() {
    let path = fresh_path();
    std::fs::copy(template(), &path).unwrap();
    {
        let a = open(&path);
        a.connect_task(
            a.tasks(first_project(&a)).unwrap()[0].id.clone(),
            "github".into(),
            "o/r#9".into(),
            String::new(),
        )
        .unwrap();
        let c = a.connection();
        c.execute("INSERT INTO entity_change (entity, entity_id, at, field) VALUES ('module', 'm', 1, 'archived')", [])
            .unwrap();
        // Back to what 0.9.6 wrote: no sync_id, no cells and no triggers for the two tables.
        let triggers: Vec<String> = c
            .prepare("SELECT name FROM sqlite_master WHERE type = 'trigger' AND (name LIKE 'obsync_entity_change%' OR name LIKE 'obsync_outside_link%')")
            .unwrap()
            .query_map([], |r| r.get(0))
            .unwrap()
            .map(Result::unwrap)
            .collect();
        for t in triggers {
            c.execute_batch(&format!("DROP TRIGGER {t}")).unwrap();
        }
        c.execute_batch(
            "DELETE FROM obsync_cell WHERE tbl IN ('entity_change', 'outside_link');
             DROP INDEX entity_change_sync_id; ALTER TABLE entity_change DROP COLUMN sync_id;",
        )
        .unwrap();
    }
    let a = open(&path);
    assert_eq!(count(&a, "SELECT count(*) FROM entity_change WHERE sync_id IS NOT NULL"), 1);
    for t in ["entity_change", "outside_link"] {
        assert_eq!(
            count(&a, &format!("SELECT count(*) FROM obsync_cell WHERE tbl = '{t}' AND col = 'present'")),
            1,
            "{t}"
        );
    }
    let _ = std::fs::remove_file(&path);
}

#[test]
fn rule7_next_number_takes_the_larger_value() {
    let p = pair();
    let lane = lane_ids(&p.a)[0].clone();
    for _ in 0..3 {
        p.b.create_task(lane.clone(), "b".into(), false).unwrap();
    }
    tick();
    p.a.create_task(lane, "a".into(), false).unwrap();
    converge(&p.a, &p.b, "rule 7");
    let next = |s: &ProjectStore| count(s, "SELECT next_number FROM project");
    assert_eq!(next(&p.a), next(&p.b));
    assert!(next(&p.a) > count(&p.a, "SELECT max(number) FROM task"));
    assert!(next(&p.a) >= 13);
}

#[test]
fn rule8_the_later_task_with_a_taken_number_is_renumbered_by_its_own_store() {
    let p = pair();
    let lane = lane_ids(&p.a)[0].clone();
    let early = p.a.create_task(lane.clone(), "early".into(), false).unwrap();
    tick();
    let late = p.b.create_task(lane, "late".into(), false).unwrap();
    assert_eq!(early.number, late.number);
    let (on_a, on_b) = exchange(&p.a, &p.b);
    assert_eq!(on_a["renumbered"], serde_json::json!([]));
    assert_eq!(on_b["renumbered"].as_array().unwrap().len(), 1);
    converge(&p.a, &p.b, "rule 8");
    for s in [&p.a, &p.b] {
        let tasks = s.tasks(first_project(s)).unwrap();
        let find = |id: &str| tasks.iter().find(|t| t.id == id).unwrap().number;
        assert_eq!(find(&early.id), early.number);
        assert_ne!(find(&late.id), late.number);
        assert!(s.task_history(late.id.clone()).unwrap().iter().any(|h| h.field.starts_with("renumbered from ")));
    }
}

#[test]
fn rule14_two_projects_with_one_key_end_up_with_two_keys() {
    let p = pair();
    p.a.create_project("Website".into()).unwrap();
    tick();
    p.b.create_project("Webshop".into()).unwrap();
    converge(&p.a, &p.b, "rule 14");
    for s in [&p.a, &p.b] {
        let keys: Vec<String> = s.projects(true).unwrap().into_iter().map(|x| x.key).collect();
        let distinct: std::collections::BTreeSet<_> = keys.iter().collect();
        assert_eq!(distinct.len(), keys.len(), "{keys:?}");
        // The earlier project keeps its key.
        let key = |name: &str| s.projects(true).unwrap().into_iter().find(|x| x.name == name).unwrap().key;
        assert_eq!(key("Website"), "WEB");
        assert_eq!(key("Webshop"), "WEB2");
    }
}

#[test]
fn rule9_status_follows_the_lane() {
    let p = pair();
    let lanes = lane_ids(&p.a);
    p.a.set_lane_status(lanes[1].clone(), TaskStatus::Done).unwrap();
    let t = lane_order(&p.b, &lanes[0])[0].clone();
    p.b.move_task(t, lanes[1].clone(), 0).unwrap();
    converge(&p.a, &p.b, "rule 9");
    for s in [&p.a, &p.b] {
        assert_eq!(
            count(s, "SELECT count(*) FROM task t JOIN lane l ON l.id = t.lane_id WHERE t.status <> l.status"),
            0
        );
    }
}

#[test]
fn an_agent_claim_made_on_one_store_reaches_the_other() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    let claimed = p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    converge(&p.a, &p.b, "agent claim");
    let seen = p.b.tasks(first_project(&p.b)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    assert_eq!((seen.agent.as_str(), seen.agent_session), ("claude", openboard_core::AgentSession::Working));
    assert_eq!((seen.status, seen.agent_claim), (claimed.status, claimed.agent_claim));
    // The other PC now refuses a second agent, and its release comes back the same way.
    assert!(p.b.claim_task(id.clone(), "codex".into(), None, false).is_err());
    p.b.release_task(id.clone(), None, None).unwrap();
    converge(&p.a, &p.b, "agent release");
    let back = p.a.tasks(first_project(&p.a)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    assert_eq!((back.agent.as_str(), back.agent_session), ("claude", openboard_core::AgentSession::Idle));
}

#[test]
fn disconnected_agents_can_both_claim_the_same_task() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    let a = p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    let b = p.b.claim_task(id.clone(), "codex".into(), None, false).unwrap();
    assert_ne!(a.agent_claim, b.agent_claim);
    let claims = [(a.agent, a.agent_claim), (b.agent, b.agent_claim)];
    converge(&p.a, &p.b, "concurrent agent claims");
    let a = p.a.tasks(first_project(&p.a)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    let b = p.b.tasks(first_project(&p.b)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    assert_eq!((&a.agent, a.agent_session, &a.agent_claim), (&b.agent, b.agent_session, &b.agent_claim));
    assert!(claims.contains(&(a.agent, a.agent_claim)), "the surviving owner and key must be from the same claim");
}

#[test]
fn concurrent_claims_keep_the_owner_and_key_together() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    p.a.release_task(id.clone(), None, None).unwrap();
    converge(&p.a, &p.b, "released claim");
    let other = p.b.claim_task(id.clone(), "codex".into(), None, false).unwrap();
    tick();
    let resumed = p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    converge(&p.a, &p.b, "concurrent claims");
    let seen = db::task(&p.a.connection(), &id).unwrap();
    assert!(
        (seen.agent == other.agent && seen.agent_claim == other.agent_claim)
            || (seen.agent == resumed.agent && seen.agent_claim == resumed.agent_claim),
        "claim owner and key came from different claims"
    );
}

#[test]
fn concurrent_release_and_takeover_keep_claim_fields_together() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    let first = p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    converge(&p.a, &p.b, "initial claim");
    let other = p.b.claim_task(id.clone(), "codex".into(), None, true).unwrap();
    tick();
    let released = p.a.release_task(id.clone(), Some("claude".into()), Some(first.agent_claim)).unwrap();
    converge(&p.a, &p.b, "concurrent release and takeover");
    let seen = db::task(&p.a.connection(), &id).unwrap();
    let fields = |t: &openboard_core::TaskItem| (t.agent.clone(), t.agent_session, t.agent_claim.clone());
    assert!(fields(&seen) == fields(&released) || fields(&seen) == fields(&other));
}

#[test]
fn claim_fields_have_one_stamp_and_travel_in_one_page() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    p.a.claim_task(id.clone(), "claude".into(), None, false).unwrap();
    let conn = p.a.connection();
    let stamps: Vec<(i64, i64, i64)> = conn
        .prepare(
            "SELECT hlc, dev, counter FROM obsync_cell WHERE tbl = 'task' AND row_id = ?1 \
                  AND col IN ('agent', 'agent_session', 'agent_claim') ORDER BY counter",
        )
        .unwrap()
        .query_map([&id], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))
        .unwrap()
        .collect::<Result<_, _>>()
        .unwrap();
    assert_eq!(stamps.len(), 3);
    assert!(
        stamps.windows(2).all(|pair| pair[0].0 == pair[1].0 && pair[0].1 == pair[1].1 && pair[0].2 + 1 == pair[1].2)
    );
    let epoch: String = conn.query_row("SELECT epoch FROM obsync_relay_clock", [], |row| row.get(0)).unwrap();
    let first: i64 = conn.query_row("SELECT min(seq) FROM obsync_relay_cell WHERE tbl = 'task' AND row_id = ?1 AND col IN ('agent', 'agent_session', 'agent_claim')", [&id], |row| row.get(0)).unwrap();
    let before_claim =
        serde_json::to_string(&std::collections::BTreeMap::from([(super::relay_key("a", &epoch), first - 1)])).unwrap();
    let (json, _) = super::changes::changes_page(&conn, &before_claim, 1).unwrap();
    let page: super::ChangeSet = serde_json::from_str(&json).unwrap();
    let claim_cells = page
        .cells
        .iter()
        .filter(|cell| {
            cell.t == "task" && cell.r == id && ["agent", "agent_session", "agent_claim"].contains(&cell.c.as_str())
        })
        .count();
    assert_eq!(claim_cells, 3, "claim was split across pages");
}

#[test]
fn changed_capture_rules_replace_triggers_on_existing_stores() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    seed(&s);
    s.sync_enable("x".into()).unwrap();
    let conn = s.connection();
    conn.execute_batch(
        "DROP TRIGGER obsync_task_u_claim; \
        DELETE FROM obsync_cell WHERE tbl = 'task' AND col = 'agent_claim' AND row_id = (SELECT id FROM task LIMIT 1); \
        UPDATE obsync_self SET stamp = (SELECT group_concat(type || name || sql, char(10)) FROM \
            (SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'trigger') ORDER BY name))",
    )
    .unwrap();
    drop(conn);
    drop(s);
    let reopened = open(&path);
    assert_eq!(
        count(&reopened, "SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'obsync_task_u_claim'"),
        1
    );
    assert_eq!(
        count(
            &reopened,
            "SELECT count(*) FROM task t WHERE NOT EXISTS (SELECT 1 FROM obsync_cell c \
        WHERE c.tbl = 'task' AND c.row_id = t.id AND c.col IN ('agent', 'agent_session', 'agent_claim') \
        GROUP BY c.row_id HAVING count(*) = 3 AND min(c.hlc) = max(c.hlc) AND min(c.dev) = max(c.dev) \
        AND max(c.counter) - min(c.counter) = 2)"
        ),
        0
    );
    let before = count(&reopened, "SELECT counter FROM obsync_self");
    super::install(&reopened.connection()).unwrap();
    assert_eq!(count(&reopened, "SELECT counter FROM obsync_self"), before, "valid groups must not be restamped");
}

#[test]
fn concurrent_finish_and_claim_ends_the_claim() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    p.b.claim_task(id.clone(), "codex".into(), None, false).unwrap();
    tick();
    p.a.set_task_status(id.clone(), TaskStatus::Done).unwrap();
    converge(&p.a, &p.b, "concurrent finish and claim");
    for store in [&p.a, &p.b] {
        let task = store.tasks(first_project(store)).unwrap().into_iter().find(|t| t.id == id).unwrap();
        assert_eq!(task.status, TaskStatus::Done);
        assert!(!task.agent_session.holds(), "finished task still held: {task:?}");
    }
}

#[test]
fn concurrent_archive_and_claim_ends_the_claim() {
    let p = pair();
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    p.b.claim_task(id.clone(), "codex".into(), None, false).unwrap();
    p.a.archive_task(id.clone()).unwrap();
    converge(&p.a, &p.b, "concurrent archive and claim");
    for store in [&p.a, &p.b] {
        let task = db::task(&store.connection(), &id).unwrap();
        assert!(task.archived_at.is_some());
        assert!(!task.agent_session.holds(), "archived task still held: {task:?}");
    }
}

#[test]
fn rule10_a_title_that_loses_is_kept_in_history() {
    let p = pair();
    let mut t = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    t.title = "mine".into();
    p.a.update_task(t.clone()).unwrap();
    tick();
    t.title = "theirs".into();
    p.b.update_task(t.clone()).unwrap();
    converge(&p.a, &p.b, "rule 10");
    for s in [&p.a, &p.b] {
        assert_eq!(s.tasks(first_project(s)).unwrap()[0].title, "theirs");
        let history = s.task_history(t.id.clone()).unwrap();
        assert!(history.iter().any(|h| h.field == "title replaced by sync" && h.old_value == "mine"));
    }
}

#[test]
fn rule11_history_edits_and_deletes_sync() {
    let p = pair();
    let mut t = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    let original = t.title.clone();
    t.title = "one".into();
    p.a.update_task(t.clone()).unwrap();
    t.title = "two".into(); // within the window: the same entry is extended
    p.a.update_task(t.clone()).unwrap();
    converge(&p.a, &p.b, "rule 11 edit");
    assert_eq!(p.a.task_history(t.id.clone()).unwrap(), p.b.task_history(t.id.clone()).unwrap());
    assert_eq!(p.b.task_history(t.id.clone()).unwrap()[0].new_value, "two");
    t.title = original; // typed back: the entry goes away
    p.a.update_task(t.clone()).unwrap();
    converge(&p.a, &p.b, "rule 11 delete");
    assert_eq!(p.a.task_history(t.id.clone()).unwrap(), p.b.task_history(t.id).unwrap());
}

fn drop_module_description(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch("ALTER TABLE module DROP COLUMN description")?;
    Ok(())
}

fn rebuild_lane(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        "CREATE TABLE lane_new (id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
             name TEXT NOT NULL, status TEXT NOT NULL, sort_order INTEGER NOT NULL);
         INSERT INTO lane_new SELECT id, project_id, name, status, sort_order FROM lane;
         INSERT INTO lane_new VALUES ('migrated', (SELECT id FROM project LIMIT 1), 'Migrated', 'todo', 9);
         DROP TABLE lane; ALTER TABLE lane_new RENAME TO lane;
         CREATE INDEX lane_by_project ON lane (project_id, sort_order);",
    )?;
    Ok(())
}

#[test]
fn migrations_that_drop_a_column_or_rebuild_a_table_work_with_sync_on() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    seed(&s);
    s.sync_enable("x".into()).unwrap();
    {
        let conn = s.connection();
        let mut list = db::MIGRATIONS.to_vec();
        list.extend([drop_module_description as db::Migration, rebuild_lane]);
        super::before_migrations(&conn, list.len()).unwrap();
        db::migrate(&conn, &list).unwrap();
        super::after_migrations(&conn).unwrap();
    }
    assert_eq!(
        count(&s, "SELECT count(*) FROM obsync_cell WHERE tbl = 'lane' AND row_id = 'migrated' AND col = 'present'"),
        1
    );
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_cell WHERE tbl = 'lane_tasks' AND row_id = 'migrated'"), 1);
    let counter = || count(&s, "SELECT counter FROM obsync_self");
    let before = counter();
    s.connection().execute("UPDATE lane SET name = 'renamed' WHERE id = 'migrated'", []).unwrap();
    s.connection().execute("UPDATE module SET name = 'renamed'", []).unwrap();
    assert_eq!(counter(), before + 2, "capture works after both migrations");
    assert!(s.sync_changes_since("{}".into()).unwrap().contains("renamed"));
}

#[test]
fn a_schema_changed_outside_our_migrations_is_repaired_on_the_next_open() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    seed(&s);
    s.sync_enable("x".into()).unwrap();
    let triggers =
        || count(&s, "SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'obsync_task_u_x'");
    let conn = s.connection();
    super::after_migrations(&conn).unwrap(); // matching stamp: nothing to do
    conn.execute_batch("ALTER TABLE task ADD COLUMN x TEXT").unwrap();
    drop(conn);
    assert_eq!(triggers(), 0);
    super::after_migrations(&s.connection()).unwrap();
    assert_eq!(triggers(), 1);
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_cell WHERE tbl = 'task' AND col = 'x'"), 9);
    // A lost trigger, and a row written while it was missing.
    s.connection().execute_batch("DROP TRIGGER obsync_project_i; INSERT INTO project (id, name, sort_order, created_at) VALUES ('late', 'Late', 9, 1)").unwrap();
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_cell WHERE row_id = 'late'"), 0);
    super::after_migrations(&s.connection()).unwrap();
    assert_eq!(count(&s, "SELECT count(*) FROM sqlite_master WHERE name = 'obsync_project_i'"), 1);
    assert!(count(&s, "SELECT count(*) FROM obsync_cell WHERE tbl = 'project' AND row_id = 'late'") > 5);
}

struct Rng(u64);

impl Rng {
    fn below(&mut self, n: usize) -> usize {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 % n as u64) as usize
    }
}

fn random_op(s: &ProjectStore, rng: &mut Rng) {
    let projects = s.projects(true).unwrap();
    if projects.is_empty() || rng.below(40) == 0 {
        let _ = s.create_project(format!("P{}", rng.below(100)));
        return;
    }
    let p = projects[rng.below(projects.len())].id.clone();
    let lanes = s.lanes(p.clone()).unwrap();
    let mut tasks = s.tasks(p.clone()).unwrap();
    tasks.extend(s.archived_tasks(p.clone()).unwrap());
    let lane = |rng: &mut Rng| lanes[rng.below(lanes.len())].id.clone();
    let task = |rng: &mut Rng| tasks.get(rng.below(tasks.len().max(1))).cloned();
    match rng.below(21) {
        0..=2 => _ = s.create_task(lane(rng), format!("t{}", rng.below(50)), rng.below(2) == 0),
        3 | 4 => {
            if let Some(mut t) = task(rng) {
                t.title = format!("e{}", rng.below(30));
                if rng.below(2) == 0 {
                    t.notes = format!("n{}", rng.below(30));
                }
                let _ = s.update_task(t);
            }
        }
        5 | 6 => {
            if let Some(t) = task(rng) {
                let _ = s.move_task(t.id, lane(rng), rng.below(4) as u32);
            }
        }
        7 => _ = s.move_lane(lane(rng), rng.below(4) as u32),
        8 => _ = s.create_lane(p, format!("L{}", rng.below(9)), TaskStatus::Doing),
        9 => _ = s.rename_lane(lane(rng), format!("R{}", rng.below(9))),
        10 => _ = s.delete_lane(lane(rng), lane(rng)),
        11 => {
            if let Some(t) = task(rng) {
                let _ = s.delete_task(t.id);
            }
        }
        12 => {
            if let Some(t) = task(rng) {
                let labels = s.labels(p.clone()).unwrap();
                let ids = labels.iter().filter(|_| rng.below(2) == 0).map(|l| l.id.clone()).collect();
                if labels.is_empty() || rng.below(4) == 0 {
                    let _ = s.create_label(p, format!("l{}", rng.below(9)), "#00ff00".into());
                } else {
                    let _ = s.set_task_labels(t.id, ids);
                }
            }
        }
        13 | 14 => {
            if let (Some(a), Some(b)) = (task(rng), task(rng)) {
                let _ = s.add_link(a.id, [LinkKind::Relates, LinkKind::Blocks][rng.below(2)], b.id);
            }
        }
        15 => {
            if let Some(t) = task(rng) {
                let _ = if rng.below(3) == 0 {
                    s.unpin_item(PinKind::Task, t.id)
                } else {
                    s.pin_item(PinKind::Task, t.id).map(|_| ())
                };
            }
        }
        16 => {
            if let Some(t) = task(rng) {
                let _ = if t.archived_at.is_some() { s.restore_task(t.id) } else { s.archive_task(t.id) };
            }
        }
        17 => _ = s.set_lane_status(lane(rng), [TaskStatus::Todo, TaskStatus::Done][rng.below(2)]),
        18 => {
            if rng.below(6) == 0 {
                let _ = s.delete_project(p);
            } else {
                let _ = s.create_module(p, format!("m{}", rng.below(5)), "".into());
            }
        }
        19 => {
            if rng.below(8) == 0 {
                let _ = s.import_json(s.export_json().unwrap(), ImportMode::Replace);
            }
        }
        _ => _ = s.create_cycle(p, format!("c{}", rng.below(5)), "2026-02-01".into(), "2026-02-14".into()),
    }
}

fn run_property(seed: u64) {
    let p = pair();
    let mut rng = Rng(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15) | 1);
    let ops = 10 + rng.below(30);
    for i in 0..ops {
        random_op(if rng.below(2) == 0 { &p.a } else { &p.b }, &mut rng);
        if i == ops / 2 && rng.below(2) == 0 {
            exchange(&p.a, &p.b);
        }
    }
    let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| converge(&p.a, &p.b, "property")));
    if let Err(e) = result {
        let text = e.downcast_ref::<String>().cloned().unwrap_or_default();
        panic!("seed {seed}: {text}");
    }
}

#[test]
fn two_stores_converge_after_random_operations_on_both() {
    for seed in 1..=300 {
        run_property(seed);
    }
}

/// `cargo test --release -- --ignored --nocapture sync::tests::performance`
#[test]
#[ignore]
fn performance() {
    let time = |sync: bool| {
        let path = fresh_path();
        let _files = Cleanup(vec![path.clone()]);
        let s = open(&path);
        let p = s.create_project("Big".into()).unwrap();
        let lanes = s.lanes(p.id.clone()).unwrap();
        for i in 0..2000 {
            s.create_task(lanes[i % 4].id.clone(), format!("task {i} with a title of some length"), false).unwrap();
        }
        s.connection().execute_batch("PRAGMA wal_checkpoint(TRUNCATE); VACUUM").unwrap();
        let plain = std::fs::metadata(&path).unwrap().len();
        if sync {
            s.sync_enable("perf".into()).unwrap();
            s.connection().execute_batch("PRAGMA wal_checkpoint(TRUNCATE); VACUUM").unwrap();
        }
        let size = std::fs::metadata(&path).unwrap().len();
        let start = std::time::Instant::now();
        for i in 0..100 {
            s.create_task(lanes[1].id.clone(), format!("top {i}"), true).unwrap();
        }
        let create = start.elapsed().as_secs_f64() * 10.0;
        let tasks = s.tasks(p.id.clone()).unwrap();
        let start = std::time::Instant::now();
        for (i, t) in tasks.iter().filter(|t| t.lane_id == lanes[0].id).take(100).enumerate() {
            s.move_task(t.id.clone(), lanes[2 + i % 2].id.clone(), 0).unwrap();
        }
        let moved = start.elapsed().as_secs_f64() * 10.0;
        (create, moved, plain, size)
    };
    let open_ms = |sync: bool| {
        let path = fresh_path();
        let _files = Cleanup(vec![path.clone()]);
        let s = open(&path);
        let p = s.create_project("Big".into()).unwrap();
        let lane = s.lanes(p.id).unwrap()[0].id.clone();
        for i in 0..2000 {
            s.create_task(lane.clone(), format!("task {i}"), false).unwrap();
        }
        if sync {
            s.sync_enable("perf".into()).unwrap();
        }
        drop(s);
        let start = std::time::Instant::now();
        for _ in 0..50 {
            drop(open(&path));
        }
        let total = start.elapsed().as_secs_f64() * 20.0;
        let s = open(&path);
        let conn = s.connection();
        let start = std::time::Instant::now();
        for _ in 0..50 {
            super::after_migrations(&conn).unwrap();
        }
        println!("  after_migrations alone: {:.3} ms", start.elapsed().as_secs_f64() * 20.0);
        total
    };
    println!("open: {:.2} ms off, {:.2} ms on", open_ms(false), open_ms(true));
    let (c0, m0, data, _) = time(false);
    let (c1, m1, _, size) = time(true);
    println!("create at top: {c0:.2} ms off, {c1:.2} ms on ({:.2}x)", c1 / c0);
    println!("move to lane:  {m0:.2} ms off, {m1:.2} ms on ({:.2}x)", m1 / m0);
    println!(
        "file: {data} bytes off, {size} bytes on, sync tables {} bytes ({:.2}x the data)",
        size - data,
        (size - data) as f64 / data as f64
    );
    assert!(
        c1 / c0 <= 2.0 && m1 / m0 <= 2.0 && (size - data) as f64 / data as f64 <= 3.5,
        "the spec asks for about 2x on size; see the shortcut in TABLES_SQL"
    );
}

#[test]
fn rebind_continues_a_copied_store_as_a_new_device() {
    let path = fresh_path();
    std::fs::copy(template(), &path).unwrap();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    s.connection().execute_batch(crate::NET_SQL).unwrap();
    s.connection().execute("INSERT INTO obsync_peer VALUES ('old-peer', 'Old', 1)", []).unwrap();
    s.sync_rebind("c".into()).unwrap();
    s.sync_rebind("c".into()).unwrap(); // idempotent
    let lane = s.lanes(s.projects(false).unwrap()[0].id.clone()).unwrap()[0].id.clone();
    s.create_task(lane, "after the copy".into(), false).unwrap();
    let vector: BTreeMap<String, i64> = serde_json::from_str(&s.sync_vector().unwrap()).unwrap();
    assert!(vector["a"] > 0, "the old device stays known with its counter: {vector:?}");
    assert!(vector["c"] > 0, "new writes are stamped by the new device: {vector:?}");
    let all: serde_json::Value = serde_json::from_str(&s.sync_changes_since("{}".into()).unwrap()).unwrap();
    let cells = all["cells"].as_array().unwrap();
    assert!(cells.iter().any(|c| c["d"] == "a") && cells.iter().any(|c| c["d"] == "c"));
    let peers: i64 = s.connection().query_row("SELECT count(*) FROM obsync_peer", [], |r| r.get(0)).unwrap();
    assert_eq!(peers, 0, "peers paired by the old PC mean nothing to the new one");
}

#[test]
fn history_of_two_copies_is_not_duplicated_when_they_pair() {
    let (origin, pa, pb) = (fresh_path(), fresh_path(), fresh_path());
    let _files = Cleanup(vec![origin.clone(), pa.clone(), pb.clone()]);
    {
        let s = open(&origin);
        seed(&s);
        let p = s.projects(false).unwrap()[0].id.clone();
        for mut t in s.tasks(p).unwrap().into_iter().take(4) {
            t.title = format!("{} edited", t.title);
            s.update_task(t.clone()).unwrap();
            s.set_task_status(t.id, TaskStatus::Doing).unwrap();
        }
    }
    std::fs::copy(&origin, &pa).unwrap();
    std::fs::copy(&origin, &pb).unwrap();
    let (a, b) = (open(&pa), open(&pb));
    let rows = |s: &ProjectStore| -> i64 {
        s.connection().query_row("SELECT count(*) FROM task_change", [], |r| r.get(0)).unwrap()
    };
    let before = rows(&a);
    assert!(before >= 8, "the fixture should have history, has {before}");
    a.sync_enable("a".into()).unwrap();
    b.sync_enable("b".into()).unwrap();
    converge(&a, &b, "copies");
    assert_eq!((rows(&a), rows(&b)), (before, before));
}

/// Scale: a heavy store's first sync, applied to an empty one, then a one-task change. Prints sizes and times.
/// `cargo test --release scale_ -- --ignored --nocapture`
#[test]
#[ignore]
fn scale_a_large_store_first_sync_and_then_a_small_change() {
    let (pa, pb) = (fresh_path(), fresh_path());
    let _files = Cleanup(vec![pa.clone(), pb.clone()]);
    let (a, b) = (open(&pa), open(&pb));
    let started = std::time::Instant::now();
    let note = "Lorem ipsum dolor sit amet, consectetur adipiscing elit. ".repeat(36); // about 2 KB
    let big = "x".repeat(200 * 1024);
    for p in 0..5 {
        let project = a.create_project(format!("Project {p}")).unwrap();
        let lanes = a.lanes(project.id.clone()).unwrap();
        for n in 0..1000 {
            let task = a.create_task(lanes[n % lanes.len()].id.clone(), format!("Task {p}-{n}"), false).unwrap();
            let notes = if p == 0 && n < 20 { big.clone() } else { format!("{note} {n}") };
            let task = a.update_task(openboard_core::TaskItem { notes, ..task }).unwrap();
            a.update_task(openboard_core::TaskItem { title: format!("Task {p}-{n} edited"), ..task }).unwrap();
        }
    }
    let history: i64 = a.connection().query_row("SELECT count(*) FROM task_change", [], |r| r.get(0)).unwrap();
    let file = std::fs::metadata(&pa).unwrap().len()
        + std::fs::metadata(format!("{}-wal", pa.display())).map_or(0, |m| m.len());
    println!(
        "built 5,000 tasks, {history} history rows, store {:.1} MB, in {:.1?}",
        file as f64 / 1e6,
        started.elapsed()
    );

    let t = std::time::Instant::now();
    a.sync_enable("a".into()).unwrap();
    b.sync_enable("b".into()).unwrap();
    println!("enable (backfill): {:.1?}", t.elapsed());

    let t = std::time::Instant::now();
    let first = a.sync_changes_since(b.sync_vector().unwrap()).unwrap();
    println!("first change set: {:.1} MB in {:.1?}", first.len() as f64 / 1e6, t.elapsed());
    let t = std::time::Instant::now();
    b.sync_apply(first).unwrap();
    println!("applied on the empty store in {:.1?}", t.elapsed());

    let task = a.projects(false).unwrap().into_iter().flat_map(|p| a.tasks(p.id).unwrap()).next().unwrap();
    a.update_task(openboard_core::TaskItem { title: "one more edit".into(), ..task }).unwrap();
    let t = std::time::Instant::now();
    let small = a.sync_changes_since(b.sync_vector().unwrap()).unwrap();
    println!("after one edit: {} bytes in {:.1?}", small.len(), t.elapsed());
    let t = std::time::Instant::now();
    b.sync_apply(small).unwrap();
    let back = b.sync_changes_since(a.sync_vector().unwrap()).unwrap();
    println!("applied, and the reply is {} bytes, in {:.1?}", back.len(), t.elapsed());
    let tasks =
        |s: &ProjectStore| -> i64 { s.connection().query_row("SELECT count(*) FROM task", [], |r| r.get(0)).unwrap() };
    assert_eq!(tasks(&b), 5000);
}

#[test]
fn a_store_with_the_old_sync_names_is_renamed_on_open() {
    let path = fresh_path();
    std::fs::copy(template(), &path).unwrap();
    let _files = Cleanup(vec![path.clone()]);
    let before = {
        let s = open(&path);
        s.connection().execute_batch(crate::NET_SQL).unwrap();
        s.connection().execute("INSERT INTO obsync_peer VALUES ('p', 'Peer', 1)", []).unwrap();
        count(&s, "SELECT count(*) FROM obsync_cell")
    };
    {
        // Put the old names back by hand.
        let c = Connection::open(&path).unwrap();
        let triggers: Vec<String> = c
            .prepare("SELECT name FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'obsync\\_%' ESCAPE '\\'")
            .unwrap()
            .query_map([], |r| r.get(0))
            .unwrap()
            .collect::<Result<_, _>>()
            .unwrap();
        for t in triggers {
            c.execute_batch(&format!("DROP TRIGGER {t}")).unwrap();
        }
        c.execute_batch(
            "DROP INDEX obsync_cell_counter; DROP INDEX obsync_tombstone_counter; DROP INDEX obsync_task_number",
        )
        .unwrap();
        c.execute_batch("CREATE TABLE obsync_dirty (kind TEXT NOT NULL, id TEXT NOT NULL, PRIMARY KEY (kind, id))")
            .unwrap();
        for t in ["cell", "tombstone", "dirty", "self", "device", "peer", "name"] {
            c.execute_batch(&format!("ALTER TABLE obsync_{t} RENAME TO sync_{t}")).unwrap();
        }
        c.execute_batch("CREATE TRIGGER sync_task_i AFTER INSERT ON task BEGIN SELECT 1; END").unwrap();
    }
    let s = open(&path);
    let old = "SELECT count(*) FROM sqlite_master WHERE name LIKE 'sync\\_%' ESCAPE '\\'";
    assert_eq!(count(&s, old), 0);
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_cell"), before);
    assert_eq!(count(&s, "SELECT count(*) FROM obsync_peer"), 1);
    let lane = s.lanes(s.projects(false).unwrap()[0].id.clone()).unwrap()[0].id.clone();
    let task = s.create_task(lane, "after upgrade".into(), false).unwrap();
    let recorded = format!("SELECT count(*) FROM obsync_cell WHERE tbl = 'task' AND row_id = '{}'", task.id);
    assert!(count(&s, &recorded) > 0, "the recreated triggers record the write");
}

#[test]
fn foreign_sync_tables_are_left_alone() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    drop(open(&path));
    {
        let c = Connection::open(&path).unwrap();
        c.execute_batch("CREATE TABLE sync_device (id TEXT, name TEXT); CREATE TABLE sync_self (x INTEGER)").unwrap();
    }
    let s = open(&path);
    assert_eq!(count(&s, "SELECT count(*) FROM sqlite_master WHERE name IN ('sync_device', 'sync_self')"), 2);
}

#[test]
fn a_change_set_with_an_unknown_column_says_to_update() {
    let p = pair();
    let set = r#"{"vector":{},"cells":[{"t":"task","r":"x","c":"shiny","v":null,"h":1,"d":"z","n":1}],"orders":[],"tombstones":[]}"#;
    let e = p.a.sync_apply(set.into()).unwrap_err().to_string();
    assert!(e.contains("Update OpenBoard") && e.contains("task.shiny"), "{e}");
}

#[cfg(feature = "sync-net")]
const EXPECTED: &str = "cycle(present,project_id,name,start_date,end_date,sort_order);entity_change(present,entity,entity_id,project_id,at,field,old_value,new_value,actor,old_raw,new_raw);item_link(present,source_item,kind,target_item,target_ref,created_at);label(present,project_id,name,color,sort_order);lane(present,project_id,name,status);module(present,project_id,name,description,sort_order,archived);order:lane_tasks;order:project_lanes;outside_link(present,task_id,connector,outside_id,url,agreed,created_at,updated_at);pin(present,project_id,task_id,cycle_id,module_id,sort_order);project(present,name,notes,archived,sort_order,created_at,key,icon,color,next_number,theme_colors,theme_mode,theme_intensity,theme_grain);task(present,project_id,lane_id,number,title,notes,status,priority,due_date,created_at,completed_at,kind,cycle_id,module_id,archived_at,agent,agent_session,agent_claim,commit_id,commit_date,parent_id);task_change(present,task_id,at,field,old_value,new_value,actor,old_raw,new_raw);task_label(present);task_time_entry(present,task_id,started_at,ended_at,seconds,note)";

#[cfg(feature = "sync-net")]
#[test]
fn synced_schema_is_pinned_to_the_protocol() {
    let p = pair();
    let c = p.a.connection();
    let mut schema: Vec<String> = TABLES
        .iter()
        .map(|t| format!("{t}({})", super::cell_cols(&c, t).unwrap().join(",")))
        .chain(super::ORDERS.iter().map(|o| format!("order:{o}")))
        .collect();
    schema.sort();
    assert_eq!(
        (x::PROTOCOL, schema.join(";")),
        (7, EXPECTED.to_string()),
        "The synced tables or columns changed. Bump PROTOCOL in plugins/sync/src/exchange.rs (older PCs will then say 'Update OpenBoard') and update this expected list."
    );
}

/// Tables that stay on each device, with why.
const NOT_SYNCED: [(&str, &str); 6] = [
    ("attachment", "local file metadata; upstream keeps it out of its feed, and the bytes don't travel"),
    ("change_feed", "upstream's own sync feed (S3 Sync, connectors); per device by design"),
    ("device", "upstream's feed device registry; per device"),
    ("field_clock", "upstream's per-field clocks for its feed; per device"),
    ("connector_state", "a connector's cursors on this device"),
    ("project_repository", "a folder path on this PC"),
];

#[test]
fn every_table_is_synced_or_says_why_not() {
    let p = pair();
    let c = p.a.connection();
    let mut statement = c
        .prepare("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name")
        .unwrap();
    let found: Vec<String> = statement.query_map([], |row| row.get(0)).unwrap().map(Result::unwrap).collect();
    let unknown: Vec<&String> = found
        .iter()
        .filter(|t| {
            !TABLES.contains(&t.as_str()) && !t.starts_with("obsync_") && !NOT_SYNCED.iter().any(|(n, _)| n == t)
        })
        .collect();
    assert!(
        unknown.is_empty(),
        "A table is neither synced nor listed as local: {unknown:?}. Add it to TABLES in plugins/sync/src/lib.rs \
         (parents first) and bump PROTOCOL in plugins/sync/src/exchange.rs, or add it to NOT_SYNCED with a reason."
    );
}

// MARK: exchange (the conversation without a network)

/// One whole session between two stores, each side's frames handed straight to the other.
fn exchange_session(a: &ProjectStore, b: &ProjectStore) -> Result<(), CoreError> {
    let (ha, hb) = (x::hello(a)?, x::hello(b)?);
    let (ta, tb) = (x::check_hello(&hb)?, x::check_hello(&ha)?); // ta: b's hello as a sees it
    let (for_b, for_a) = (x::changes_for(a, &ta)?, x::changes_for(b, &tb)?);
    x::apply(a, for_a.into_bytes())?;
    x::apply(b, for_b.into_bytes())?;
    let (da, db) = (x::done(a)?, x::done(b)?);
    x::check_done(&db)?;
    x::check_done(&da)
}

#[test]
fn two_stores_converge_through_the_functions_alone() {
    let p = pair();
    let project = first_project(&p.a);
    p.a.create_lane(project.clone(), "Review".into(), TaskStatus::Todo).unwrap();
    p.b.create_label(project, "chore".into(), "#00ff00".into()).unwrap();
    assert_ne!(dump(&p.a), dump(&p.b));
    for _ in 0..2 {
        exchange_session(&p.a, &p.b).unwrap(); // the second settles the order cells the first stamped
    }
    assert_eq!(dump(&p.a), dump(&p.b));
    converge(&p.a, &p.b, "after a session");
}

#[test]
fn hello_is_protocol_and_vector_on_the_wire() {
    let p = pair();
    let v: serde_json::Value = serde_json::from_slice(&x::hello(&p.a).unwrap()).unwrap();
    assert_eq!(v["protocol"], 7);
    assert!(v["vector"]["a"].is_number());
    assert_eq!(v.as_object().unwrap().len(), 2);
    assert_eq!(x::done(&p.a).unwrap(), format!(r#"{{"vector":{}}}"#, v["vector"]).into_bytes());
}

#[test]
fn another_protocol_is_refused_with_the_update_message() {
    let e = x::check_hello(br#"{"protocol":3,"vector":{}}"#).err().unwrap().to_string();
    assert!(e.contains("speaks sync protocol Some(3), this one speaks 7"), "{e}");
    assert!(e.contains("Update OpenBoard on both PCs."), "{e}");
    let e = x::check_hello(br#"{"vector":{}}"#).err().unwrap().to_string();
    assert!(e.contains("None"), "{e}");
}

#[test]
fn an_unpair_notice_is_refused_as_a_hello_and_garbage_is_not_understood() {
    let e = x::check_hello(br#"{"unpair":true}"#).err().unwrap().to_string();
    assert!(e.contains("The other device has unpaired this one."), "{e}");
    let unpair: x::Head = x::parse(br#"{"unpair":true}"#).unwrap();
    assert_eq!(unpair.unpair, Some(true));
    let e = x::check_hello(b"nope").err().unwrap().to_string();
    assert!(e.contains("does not understand"), "{e}");
    assert!(x::check_done(b"{}").is_err());
    let p = pair();
    assert!(x::apply(&p.a, vec![0xff, 0xfe]).unwrap_err().to_string().contains("not text"));
}

/// A store that starts as a copy of the template and continues as device `id` ("a" is the template's own).
pub(super) fn peer(id: &str) -> (Arc<ProjectStore>, Cleanup) {
    let path = fresh_path();
    std::fs::copy(template(), &path).unwrap();
    let s = open(&path);
    if id != "a" {
        let c = s.connection();
        c.execute("INSERT INTO obsync_device (id) VALUES (?1)", [id]).unwrap();
        c.execute("UPDATE obsync_self SET dev = (SELECT n FROM obsync_device WHERE id = ?1), counter = 0", [id])
            .unwrap();
    }
    (s, Cleanup(vec![path]))
}

/// Pulls `from` into `to` in pages of about `limit` items; returns the number of pages. Every page must apply clean.
fn pull(from: &ProjectStore, to: &ProjectStore, limit: usize) -> usize {
    let mut pages = 0;
    loop {
        let (json, more) = super::changes::changes_page(&from.connection(), &to.sync_vector().unwrap(), limit).unwrap();
        let summary: serde_json::Value = serde_json::from_str(&to.sync_apply(json).unwrap()).unwrap();
        assert_eq!(summary["orphans_removed"], 0, "{summary}");
        assert_eq!(summary["failed"].as_array().unwrap().len(), 0, "{summary}");
        pages += 1;
        if !more {
            return pages;
        }
    }
}

#[test]
fn pages_bring_a_parent_made_on_one_device_before_its_child_made_on_another() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let (c, _fc) = peer("c");
    let p = a.create_project("Beta".into()).unwrap();
    tick();
    exchange(&a, &b);
    tick();
    let lane = a.lanes(p.id.clone()).unwrap()[0].id.clone();
    b.create_task(lane.clone(), "child made on b".into(), false).unwrap();
    tick();
    b.create_task(lane, "another".into(), false).unwrap();
    exchange(&a, &b);
    let pages = pull(&a, &c, 4);
    assert!(pages > 2, "{pages}");
    assert_eq!(dump(&c), dump(&a));
    assert_eq!(pull(&a, &c, 4), 1); // nothing left
}

#[test]
fn existing_sync_store_replays_remote_changes_and_clears_cached_server_vector() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    let s = open(&path);
    s.sync_enable("local".into()).unwrap();
    s.create_project("Existing".into()).unwrap();
    s.connection().execute_batch("INSERT INTO obsync_device (id) VALUES ('remote'); UPDATE obsync_cell SET dev = (SELECT n FROM obsync_device WHERE id = 'remote'), counter = 99 WHERE tbl = 'project' AND col = 'present'; DROP TABLE obsync_seen; CREATE TABLE obsync_http_server (server TEXT PRIMARY KEY, vector TEXT NOT NULL); INSERT INTO obsync_http_server VALUES ('server', '{\"remote\":99}');").unwrap();
    drop(s);
    let reopened = open(&path);
    assert_eq!(count(&reopened, "SELECT count(*) FROM obsync_http_server"), 0);
    let vector: serde_json::Value = serde_json::from_str(&reopened.sync_vector().unwrap()).unwrap();
    assert!(vector.get("remote").is_none());
    assert!(vector.get("local").is_some());
}

#[test]
fn upgraded_relay_can_forward_data_from_an_offline_origin() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let (c, _fc) = peer("c");
    converge(&a, &b, "baseline b");
    converge(&a, &c, "baseline c");
    let project = a.create_project("Offline origin".into()).unwrap();
    converge(&a, &b, "origin and relay");
    let path = std::path::PathBuf::from(b.path());
    b.connection().execute_batch("DROP TRIGGER obrelay_cell_insert; DROP TRIGGER obrelay_cell_update; DROP TRIGGER obrelay_cell_delete; DROP TRIGGER obrelay_causal_update; DROP TRIGGER obrelay_tomb_insert; DROP TRIGGER obrelay_tomb_update; DROP TRIGGER obrelay_tomb_delete; DROP TABLE obsync_relay_cell; DROP TABLE obsync_relay_tomb; DROP TABLE obsync_relay_clock; DROP TABLE obsync_causal; DROP TABLE obsync_seen").unwrap();
    drop(b);
    let b = open(&path);
    c.connection().execute("INSERT INTO obsync_seen VALUES ('a', 999999999) ON CONFLICT(device) DO UPDATE SET counter=excluded.counter", []).unwrap();
    pull(&b, &c, 1000);
    assert!(c.projects(false).unwrap().iter().any(|p| p.id == project.id));
}

#[test]
fn a_missing_relay_trigger_is_repaired_and_changes_are_resent() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    converge(&a, &b, "baseline");
    let path = std::path::PathBuf::from(a.path());
    let mut task = a.tasks(first_project(&a)).unwrap()[0].clone();
    a.connection().execute_batch("DROP TRIGGER obrelay_cell_update").unwrap();
    task.title = "edited while relay trigger was missing".into();
    a.update_task(task.clone()).unwrap();
    drop(a);
    let reopened = open(&path);
    pull(&reopened, &b, 1000);
    assert!(b.tasks(first_project(&b)).unwrap().iter().any(|t| t.id == task.id && t.title == task.title));
}

#[test]
fn a_changed_relay_trigger_is_repaired_and_changes_are_resent() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    converge(&a, &b, "baseline");
    let path = std::path::PathBuf::from(a.path());
    let mut task = a.tasks(first_project(&a)).unwrap()[0].clone();
    a.connection().execute_batch("DROP TRIGGER obrelay_cell_update; CREATE TRIGGER obrelay_cell_update AFTER UPDATE ON obsync_cell BEGIN SELECT 1; END;").unwrap();
    task.title = "edited with a broken relay trigger".into();
    a.update_task(task.clone()).unwrap();
    drop(a);
    let reopened = open(&path);
    pull(&reopened, &b, 1000);
    assert!(b.tasks(first_project(&b)).unwrap().iter().any(|t| t.id == task.id && t.title == task.title));
}

#[test]
fn paged_new_task_moved_to_a_later_new_lane() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let project = a.create_project("Example".into()).unwrap();
    let first = a.lanes(project.id.clone()).unwrap()[0].id.clone();
    let task = a.create_task(first, "Moved".into(), false).unwrap();
    let later = a.create_lane(project.id, "Later".into(), TaskStatus::Doing).unwrap();
    a.move_task(task.id, later.id, 0).unwrap();
    pull(&a, &b, 1);
    converge(&a, &b, "later parent");
}

#[test]
fn a_relay_must_not_acknowledge_beyond_its_received_prefix() {
    let (a, _fa) = peer("a");
    let (b, _fb) = peer("b");
    let (c, _fc) = peer("c");
    converge(&a, &b, "relay baseline b");
    converge(&a, &c, "relay baseline c");
    let project = a.create_project("Relay".into()).unwrap();
    let first = a.lanes(project.id.clone()).unwrap()[0].id.clone();
    for n in 0..8 {
        a.create_task(first.clone(), format!("Task {n}"), false).unwrap();
    }
    let mut saw_supplement = false;
    for _ in 0..400 {
        let (json, more) = super::changes::changes_page(&a.connection(), &b.sync_vector().unwrap(), 1).unwrap();
        let value: serde_json::Value = serde_json::from_str(&json).unwrap();
        let top = value["through"].as_object().unwrap().values().next().and_then(|v| v.as_i64()).unwrap_or(0);
        saw_supplement = value["cells"].as_array().unwrap().iter().any(|cell| {
            let seq: i64 = a
                .connection()
                .query_row(
                    "SELECT seq FROM obsync_relay_cell WHERE tbl = ?1 AND row_id = ?2 AND col = ?3",
                    rusqlite::params![cell["t"].as_str(), cell["r"].as_str(), cell["c"].as_str()],
                    |r| r.get(0),
                )
                .unwrap();
            seq > top
        });
        b.sync_apply(json).unwrap();
        if saw_supplement || !more {
            break;
        }
    }
    assert!(saw_supplement);
    pull(&b, &c, 1);
    pull(&a, &b, 1);
    pull(&b, &c, 1);
    assert_eq!(count(&c, &format!("SELECT count(*) FROM task WHERE project_id = '{}'", project.id)), 8);
    converge(&a, &b, "relay source");
    converge(&a, &c, "relay destination");
}

#[test]
fn paged_move_does_not_repeat_a_losing_order() {
    let p = pair();
    converge(&p.a, &p.b, "paging baseline");
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    p.a.set_task_status(id, TaskStatus::Doing).unwrap();
    for _ in 0..20 {
        let before = p.b.sync_vector().unwrap();
        let (json, more) = super::changes::changes_page(&p.a.connection(), &before, 1).unwrap();
        let summary: serde_json::Value = serde_json::from_str(&p.b.sync_apply(json).unwrap()).unwrap();
        assert_eq!(summary["skipped"], 0);
        assert_eq!(summary["failed"].as_array().unwrap().len(), 0);
        if !more {
            converge(&p.a, &p.b, "paged move");
            return;
        }
        assert_ne!(before, p.b.sync_vector().unwrap(), "paging stalled on an ordinary move");
    }
    panic!("paging did not finish");
}

#[test]
fn cells_with_one_stamp_are_not_split_across_pages() {
    let p = pair();
    converge(&p.a, &p.b, "baseline");
    let mut task = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    task.title = "Group title".into();
    task.notes = "Group notes".into();
    p.a.update_task(task.clone()).unwrap();
    p.a.connection().execute("UPDATE obsync_cell SET hlc=(SELECT hlc FROM obsync_self), dev=(SELECT dev FROM obsync_self) WHERE tbl='task' AND row_id=?1 AND col IN ('title','notes')", [&task.id]).unwrap();
    for _ in 0..100 {
        let (json, more) = super::changes::changes_page(&p.a.connection(), &p.b.sync_vector().unwrap(), 1).unwrap();
        let value: serde_json::Value = serde_json::from_str(&json).unwrap();
        let cells = value["cells"].as_array().unwrap();
        let title = cells.iter().any(|c| c["r"] == task.id && c["c"] == "title");
        let notes = cells.iter().any(|c| c["r"] == task.id && c["c"] == "notes");
        assert_eq!(title, notes, "a shared stamp must stay together");
        p.b.sync_apply(json).unwrap();
        if title {
            return;
        }
        assert!(more, "the grouped fields did not arrive");
    }
    panic!("the grouped fields did not arrive");
}

#[test]
fn skipped_cells_do_not_advance_the_received_counter() {
    let p = pair();
    let json = serde_json::json!({ "vector": {}, "cells": [
        { "t": "task", "r": "missing", "c": "title", "v": "x", "h": 1, "d": "remote", "n": 50 }
    ], "orders": [], "tombstones": [] })
    .to_string();
    assert!(p.b.sync_apply(json).is_err());
    let vector: serde_json::Value = serde_json::from_str(&p.b.sync_vector().unwrap()).unwrap();
    assert!(vector.get("remote").is_none());
}

#[test]
fn a_skipped_cell_is_not_acknowledged_by_a_later_accepted_cell() {
    let p = pair();
    let id = p.b.tasks(first_project(&p.b)).unwrap()[0].id.clone();
    let h: i64 = p.b.connection().query_row("SELECT hlc FROM obsync_self", [], |row| row.get(0)).unwrap();
    let json = serde_json::json!({ "vector": {}, "cells": [
        { "t": "task", "r": "missing", "c": "title", "v": "x", "h": h + 1, "d": "remote", "n": 50 },
        { "t": "task", "r": id, "c": "title", "v": "accepted", "h": h + 2, "d": "remote", "n": 51 }
    ], "orders": [], "tombstones": [] })
    .to_string();
    assert!(p.b.sync_apply(json).is_err());
    let vector: serde_json::Value = serde_json::from_str(&p.b.sync_vector().unwrap()).unwrap();
    assert!(vector.get("remote").is_none(), "a later accepted cell acknowledged the skipped one: {vector}");
}

#[test]
fn obsolete_cells_behind_a_tombstone_are_acknowledged() {
    let p = pair();
    let mut task = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    task.title = "older edit".into();
    p.a.update_task(task.clone()).unwrap();
    tick();
    p.b.delete_task(task.id).unwrap();
    let before = p.b.sync_vector().unwrap();
    let json = p.a.sync_changes_since(before.clone()).unwrap();
    let summary: serde_json::Value = serde_json::from_str(&p.b.sync_apply(json).unwrap()).unwrap();
    assert!(summary["skipped"].as_u64().unwrap() > 0, "{summary}");
    assert_ne!(before, p.b.sync_vector().unwrap(), "obsolete cells should not be retried forever: {summary}");
}

#[test]
fn a_missing_history_parent_does_not_advance_the_received_counter() {
    let p = pair();
    let fields = [
        ("present", serde_json::Value::Null),
        ("task_id", serde_json::json!("missing")),
        ("at", serde_json::json!(1)),
        ("field", serde_json::json!("title")),
        ("old_value", serde_json::json!("old")),
        ("new_value", serde_json::json!("new")),
    ];
    let cells: Vec<_> = fields
        .into_iter()
        .enumerate()
        .map(|(i, (c, v))| {
            serde_json::json!({
                "t": "task_change", "r": "remote-history", "c": c, "v": v,
                "h": 900000000000000000_i64, "d": "remote", "n": i + 1
            })
        })
        .collect();
    let json = serde_json::json!({ "vector": {}, "cells": cells, "orders": [], "tombstones": [] }).to_string();
    assert!(p.b.sync_apply(json).is_err());
    let vector: serde_json::Value = serde_json::from_str(&p.b.sync_vector().unwrap()).unwrap();
    assert!(vector.get("remote").is_none(), "an orphan with a missing parent was acknowledged: {vector}");
}

#[test]
fn a_deleted_link_endpoint_does_not_hide_another_missing_endpoint() {
    let p = pair();
    let deleted = p.b.tasks(first_project(&p.b)).unwrap()[0].id.clone();
    p.b.delete_task(deleted.clone()).unwrap();
    let h: i64 = p.b.connection().query_row("SELECT hlc FROM obsync_self", [], |r| r.get(0)).unwrap();
    let fields = [
        ("present", serde_json::Value::Null),
        ("kind", serde_json::json!("relates")),
        ("source_item", serde_json::json!(deleted)),
        ("target_item", serde_json::json!("unknown-task")),
        ("target_ref", serde_json::Value::Null),
        ("created_at", serde_json::json!(1)),
    ];
    let cells: Vec<_> = fields
        .into_iter()
        .enumerate()
        .map(|(i, (c, v))| {
            serde_json::json!({
                "t": "item_link", "r": "remote-link", "c": c, "v": v, "h": h + i as i64 + 1,
                "d": "remote", "n": i + 1
            })
        })
        .collect();
    let json = serde_json::json!({ "vector": {}, "cells": cells, "orders": [], "tombstones": [] }).to_string();
    assert!(p.b.sync_apply(json).is_err());
    let vector: serde_json::Value = serde_json::from_str(&p.b.sync_vector().unwrap()).unwrap();
    assert!(vector.get("remote").is_none());
}

#[test]
fn sequential_title_edits_do_not_create_a_false_conflict() {
    let p = pair();
    converge(&p.a, &p.b, "baseline");
    let mut task = p.b.tasks(first_project(&p.b)).unwrap()[0].clone();
    task.title = "first".into();
    p.b.update_task(task.clone()).unwrap();
    converge(&p.a, &p.b, "first edit");
    let mut on_a = p.a.tasks(first_project(&p.a)).unwrap().into_iter().find(|t| t.id == task.id).unwrap();
    on_a.title = "second".into();
    p.a.update_task(on_a).unwrap();
    converge(&p.a, &p.b, "second edit");
    assert_eq!(count(&p.b, "SELECT count(*) FROM task_change WHERE field = 'title replaced by sync'"), 0);
}

#[test]
fn a_relay_can_recover_a_writers_missing_row() {
    let p = pair();
    converge(&p.a, &p.b, "baseline");
    let project = p.a.create_project("Recover me".into()).unwrap();
    let outgoing = p.a.sync_changes_since(p.b.sync_vector().unwrap()).unwrap();
    p.b.sync_apply(outgoing).unwrap();
    {
        let conn = p.a.connection();
        conn.execute("UPDATE obsync_self SET applying = 1", []).unwrap();
        conn.execute("DELETE FROM project WHERE id = ?1", [&project.id]).unwrap();
        conn.execute("UPDATE obsync_self SET applying = 0", []).unwrap();
    }
    let reply = p.b.sync_changes_since(p.a.sync_vector().unwrap()).unwrap();
    p.a.sync_apply(reply).unwrap();
    assert!(p.a.projects(false).unwrap().iter().any(|p| p.id == project.id));
}

#[test]
fn an_unrelated_high_counter_does_not_hide_a_real_title_conflict() {
    let p = pair();
    converge(&p.a, &p.b, "baseline");
    let id = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    let mut local = p.b.tasks(first_project(&p.b)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    local.title = "local".into();
    p.b.update_task(local).unwrap();
    tick();
    let mut remote = p.a.tasks(first_project(&p.a)).unwrap().into_iter().find(|t| t.id == id).unwrap();
    remote.title = "remote".into();
    p.a.update_task(remote).unwrap();
    let json = p.a.sync_changes_since(p.b.sync_vector().unwrap()).unwrap();
    let mut value: serde_json::Value = serde_json::from_str(&json).unwrap();
    value["vector"]["b"] = serde_json::json!(999999999);
    p.b.sync_apply(value.to_string()).unwrap();
    assert_eq!(
        count(&p.b, "SELECT count(*) FROM task_change WHERE field = 'title replaced by sync' AND old_value = 'local'"),
        1
    );
}

#[test]
fn one_default_size_paged_move_completes() {
    let p = pair();
    let mut task = p.a.tasks(first_project(&p.a)).unwrap()[0].clone();
    let moved = task.id.clone();
    {
        let conn = p.a.connection();
        let tx = conn.unchecked_transaction().unwrap();
        for n in 0..1000 {
            task.id = format!("padding-{n:04}");
            task.number = 10000 + n;
            task.sort_order = 100 + n;
            db::upsert_task(&tx, &task).unwrap();
        }
        tx.commit().unwrap();
    }
    converge(&p.a, &p.b, "seed page boundary");
    {
        let conn = p.a.connection();
        let tx = conn.unchecked_transaction().unwrap();
        for n in 0..998 {
            tx.execute("UPDATE task SET title = 'edited' WHERE id = ?1", [format!("padding-{n:04}")]).unwrap();
        }
        tx.commit().unwrap();
    }
    p.a.set_task_status(moved, TaskStatus::Doing).unwrap();
    for _ in 0..20 {
        let before = p.b.sync_vector().unwrap();
        let (json, more) = super::changes::changes_page(&p.a.connection(), &before, 1000).unwrap();
        let summary: serde_json::Value = serde_json::from_str(&p.b.sync_apply(json).unwrap()).unwrap();
        assert_eq!(summary["skipped"], 0, "{summary}");
        assert_eq!(summary["failed"].as_array().unwrap().len(), 0, "{summary}");
        if !more {
            return;
        }
        assert_ne!(before, p.b.sync_vector().unwrap(), "default-size paging stalled");
    }
    panic!("default-size paging did not finish");
}

#[test]
fn a_store_made_before_upstreams_core_keeps_its_link_and_syncs_it() {
    let path = fresh_path();
    let _files = Cleanup(vec![path.clone()]);
    {
        // What the last build before the merge wrote: schema 10, item_link with source_id, sync on.
        let conn = Connection::open(&path).unwrap();
        db::migrate(&conn, &db::MIGRATIONS[..10]).unwrap();
        conn.execute_batch(
            "CREATE TABLE item_link (
                 id TEXT PRIMARY KEY, kind TEXT NOT NULL CHECK (kind IN ('blocks', 'relates', 'evidence')),
                 source_id TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
                 target_item TEXT REFERENCES task(id) ON DELETE CASCADE, target_ref TEXT, created_at INTEGER NOT NULL,
                 CHECK ((target_item IS NOT NULL) + (target_ref IS NOT NULL) = 1),
                 CHECK ((kind = 'evidence') = (target_ref IS NOT NULL)),
                 CHECK (target_item IS NULL OR target_item <> source_id));
             CREATE UNIQUE INDEX item_link_unique ON item_link (source_id, kind, coalesce(target_item, target_ref));
             CREATE INDEX item_link_by_target ON item_link (target_item);
             INSERT INTO project (id,name,sort_order,created_at,key,next_number) VALUES ('p','Project',0,1,'PRJ',3);
             INSERT INTO lane (id,project_id,name,status,sort_order) VALUES ('l','p','Backlog','backlog',0);
             INSERT INTO task (id,project_id,lane_id,number,title,status,priority,sort_order,created_at)
                 VALUES ('t','p','l',1,'One','backlog','none',0,1), ('u','p','l',2,'Two','backlog','none',1,1);
             INSERT INTO item_link (id,kind,source_id,target_item,created_at) VALUES ('k','blocks','t','u',1);",
        )
        .unwrap();
        super::enable(&conn, "a").unwrap();
    }
    let a = open(&path);
    assert_eq!(a.links("t".into()).unwrap().len(), 1);
    assert_eq!(a.item_links(None).unwrap()[0].source_item, "t");
    // A second device, started from nothing, gets the link by sync; a link made there comes back.
    let other = fresh_path();
    let _other_files = Cleanup(vec![other.clone()]);
    let b = open(&other);
    b.sync_enable("b".into()).unwrap();
    exchange(&a, &b);
    assert_eq!(b.item_links(None).unwrap().len(), 1);
    b.add_link("u".into(), LinkKind::Evidence, "https://example.com".into()).unwrap();
    exchange(&a, &b);
    // (The column order of the two item_link tables differs, so compare through the API, not the dump.)
    assert_eq!(a.item_links(None).unwrap().len(), 2);
    assert_eq!(a.item_links(None).unwrap(), b.item_links(None).unwrap());
}

// MARK: moved from the core crate: tests that need both the migrations and sync

#[test]
fn synced_old_store_upgrades_claims_and_links_without_losing_data() {
    crate::register();
    let conn = Connection::open_in_memory().unwrap();
    db::migrate(&conn, &db::MIGRATIONS[..8]).unwrap();
    // The table as shipped before upstream's core (item_link with source_id and a unique index).
    conn.execute_batch(
        "CREATE TABLE item_link (
                 id TEXT PRIMARY KEY, kind TEXT NOT NULL CHECK (kind IN ('blocks', 'relates', 'evidence')),
                 source_id TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
                 target_item TEXT REFERENCES task(id) ON DELETE CASCADE, target_ref TEXT, created_at INTEGER NOT NULL,
                 CHECK ((target_item IS NOT NULL) + (target_ref IS NOT NULL) = 1),
                 CHECK ((kind = 'evidence') = (target_ref IS NOT NULL)),
                 CHECK (target_item IS NULL OR target_item <> source_id));
             CREATE UNIQUE INDEX item_link_unique ON item_link (source_id, kind, coalesce(target_item, target_ref));
             CREATE INDEX item_link_by_target ON item_link (target_item);",
    )
    .unwrap();
    conn.execute_batch("INSERT INTO project (id,name,sort_order,created_at) VALUES ('p','Project',0,1);
            INSERT INTO lane (id,project_id,name,status,sort_order) VALUES ('l','p','Backlog','backlog',0);
            INSERT INTO task (id,project_id,lane_id,title,status,priority,sort_order,created_at) VALUES ('t','p','l','Keep me','backlog','none',0,1);
            INSERT INTO task (id,project_id,lane_id,title,status,priority,sort_order,created_at) VALUES ('u','p','l','Other','backlog','none',0,1);
            INSERT INTO item_link (id,kind,source_id,target_item,created_at) VALUES ('k','blocks','t','u',1);").unwrap();
    super::enable(&conn, "old-device").unwrap();
    db::prepare(&conn).unwrap();
    // The link survives under its new column name, and so do its sync cells.
    let source: String = conn.query_row("SELECT source_item FROM item_link WHERE id='k'", [], |r| r.get(0)).unwrap();
    assert_eq!(source, "t");
    let cells = |col: &str| -> i64 {
        conn.query_row("SELECT count(*) FROM obsync_cell WHERE tbl='item_link' AND row_id='k' AND col=?1", [col], |r| {
            r.get(0)
        })
        .unwrap()
    };
    assert_eq!((cells("source_item"), cells("source_id")), (1, 0));
    let index: i64 =
        conn.query_row("SELECT count(*) FROM sqlite_master WHERE name='item_link_unique'", [], |r| r.get(0)).unwrap();
    assert_eq!(index, 0);
    let title: String = conn.query_row("SELECT title FROM task WHERE id='t'", [], |r| r.get(0)).unwrap();
    assert_eq!(title, "Keep me");
    let claims: i64 = conn.query_row("SELECT count(*) FROM obsync_cell WHERE tbl='task' AND row_id='t' AND col IN ('agent','agent_session','agent_claim')", [], |r| r.get(0)).unwrap();
    assert_eq!(claims, 3);
    let violations: i64 = conn.query_row("SELECT count(*) FROM pragma_foreign_key_check", [], |r| r.get(0)).unwrap();
    assert_eq!(violations, 0);
}

/// Our built-in sync and a connector's `apply` share one store; changes applied by a connector are captured by
/// sync once, relayed to a third PC, and a repeat apply adds nothing.
#[test]
fn changes_applied_by_a_connector_reach_a_synced_pc_once() {
    crate::register();
    let store = || ProjectStore::open(":memory:".into()).unwrap();
    // Sends what `from` has that `to` didn't make, the way a sync connector would; returns how many were applied.
    let connector = |from: &ProjectStore, to: &ProjectStore| -> u32 {
        let lines = db::changes_for(from, 0, 100_000, &db::device(to).unwrap(), "").unwrap();
        db::apply_changes(to, &lines).unwrap().0
    };
    let (a, b, c) = (store(), store(), store());
    let project = a.create_project("Web".into()).unwrap();
    let todo = a.lanes(project.id.clone()).unwrap().into_iter().find(|l| l.status == TaskStatus::Todo).unwrap();
    a.create_task(todo.id, "Ship".into(), false).unwrap();
    b.sync_enable("b".into()).unwrap();
    c.sync_enable("c".into()).unwrap();

    connector(&a, &b);
    let after_first = b.sync_vector().unwrap();
    assert_eq!(connector(&a, &b), 0);
    assert_eq!(b.sync_vector().unwrap(), after_first, "a repeat apply must not make new sync changes");

    let changes = b.sync_changes_since("{}".into()).unwrap();
    c.sync_apply(changes).unwrap();
    assert_eq!(c.tasks(project.id.clone()).unwrap(), a.tasks(project.id.clone()).unwrap());
}

#[test]
fn syncing_a_task_leaves_the_other_sides_attachments_alone() {
    let p = pair();
    let task = p.a.tasks(first_project(&p.a)).unwrap()[0].id.clone();
    let file = Cleanup(vec![fresh_path()]);
    std::fs::write(&file.0[0], "bytes").unwrap();
    p.a.add_attachment(task.clone(), file.0[0].to_string_lossy().into_owned(), Some("brief.txt".into())).unwrap();
    p.b.connection().execute("UPDATE task SET title = 'from b' WHERE id = ?1", [&task]).unwrap();
    converge(&p.a, &p.b, "attachment on one side");
    assert_eq!(p.a.attachments(task.clone()).unwrap().len(), 1);
    assert!(p.b.attachments(task).unwrap().is_empty());
}

/// Applies to `to` what `from` has that `to` lacks, one way only.
fn send(from: &ProjectStore, to: &ProjectStore) {
    to.sync_apply(from.sync_changes_since(to.sync_vector().unwrap()).unwrap()).unwrap();
}

#[test]
fn a_late_edit_of_a_row_removed_by_a_cascade_is_dropped_not_refused() {
    let p = pair();
    let task = p.a.tasks(first_project(&p.a)).unwrap()[3].id.clone();
    // Only `a` has these rows when `b` deletes the task, so `b` sends no tombstone for them.
    p.a.connect_task(task.clone(), "github".into(), "o/r#1".into(), "https://x/1".into()).unwrap();
    let before = p.a.sync_changes_since(p.b.sync_vector().unwrap()).unwrap();
    tick();
    p.b.delete_task(task).unwrap();
    send(&p.b, &p.a);
    assert_eq!(count(&p.a, "SELECT count(*) FROM outside_link"), 0);

    // A peer that has not heard of the delete edits the link: cells alone, with no `present`.
    let mut late: serde_json::Value = serde_json::from_str(&before).unwrap();
    let cells = late["cells"].as_array_mut().unwrap();
    cells.retain(|c| c["t"] == "outside_link" && c["c"] != "present");
    assert!(!cells.is_empty());
    for c in cells {
        c["h"] = serde_json::json!(c["h"].as_i64().unwrap() + (60_000 << 16));
    }
    late["orders"] = serde_json::json!([]);
    late["tombstones"] = serde_json::json!([]);
    late.as_object_mut().unwrap().remove("through");
    p.a.sync_apply(late.to_string()).unwrap();
    converge(&p.a, &p.b, "cascade tombstone");
}

#[test]
fn labels_of_one_name_become_one_and_keep_their_tasks() {
    let p = pair();
    let project = first_project(&p.a);
    let tasks = p.a.tasks(project.clone()).unwrap();
    let ids: Vec<String> = [3, 4, 5].iter().map(|i| tasks[*i].id.clone()).collect();
    let x = p.a.create_label(project.clone(), "Same".into(), "#111111".into()).unwrap();
    let y = p.b.create_label(project.clone(), "same".into(), "#222222".into()).unwrap();
    p.a.set_task_labels(ids[0].clone(), vec![x.id.clone()]).unwrap();
    p.b.set_task_labels(ids[1].clone(), vec![y.id.clone()]).unwrap();
    let (keep, lost) = if x.id < y.id { (&x, &y) } else { (&y, &x) };
    // The store that holds the label that stays hears first and merges; the other has not heard yet and uses the
    // old one again.
    let (first, late) = if x.id < y.id { (&p.a, &p.b) } else { (&p.b, &p.a) };
    send(late, first);
    tick();
    late.set_task_labels(ids[2].clone(), vec![lost.id.clone()]).unwrap();
    converge(&p.a, &p.b, "label merge");
    for s in [&p.a, &p.b] {
        assert_eq!(count(s, "SELECT count(*) FROM label WHERE lower(name) = 'same'"), 1);
        for id in &ids {
            let labels = s.tasks(project.clone()).unwrap().into_iter().find(|t| &t.id == id).unwrap().label_ids;
            assert_eq!(labels, vec![keep.id.clone()]);
        }
    }

    // A rename onto a taken name merges too.
    let mut other = p.b.create_label(project.clone(), "Other".into(), "#333333".into()).unwrap();
    converge(&p.a, &p.b, "label rename");
    other.name = "BUG".into();
    p.b.update_label(other).unwrap();
    converge(&p.a, &p.b, "label rename onto a name");
    assert_eq!(count(&p.a, "SELECT count(*) FROM label WHERE lower(name) = 'bug'"), 1);
}

#[test]
fn a_loop_of_blocking_links_loses_its_highest_id_on_every_store() {
    for length in [2, 3] {
        let p = pair();
        let tasks = p.a.tasks(first_project(&p.a)).unwrap();
        let ids: Vec<String> = (0..length).map(|i| tasks[3 + i].id.clone()).collect();
        for i in 0..length - 1 {
            p.a.add_link(ids[i].clone(), LinkKind::Blocks, ids[i + 1].clone()).unwrap();
        }
        p.b.add_link(ids[length - 1].clone(), LinkKind::Blocks, ids[0].clone()).unwrap();
        let blocks = |s: &ProjectStore| -> Vec<String> {
            let conn = s.connection();
            let mut rows = conn.prepare("SELECT id FROM item_link WHERE kind = 'blocks' ORDER BY id").unwrap();
            rows.query_map([], |r| r.get(0)).unwrap().collect::<Result<_, _>>().unwrap()
        };
        let mut all: Vec<String> = blocks(&p.a).into_iter().chain(blocks(&p.b)).collect();
        all.sort();
        all.pop();
        converge(&p.a, &p.b, "blocking loop");
        assert_eq!(blocks(&p.a), all);
        assert_eq!(blocks(&p.b), all);
    }
}

fn label_id(s: &ProjectStore, id: &str, name: &str) {
    let p = first_project(s);
    let l = s.create_label(p, name.into(), "#111111".into()).unwrap();
    // same row, chosen id
    let c = s.connection();
    c.execute("UPDATE label SET name = 'tmpx' WHERE id = ?1", [&l.id]).unwrap();
    let cols: Vec<String> = c
        .prepare("SELECT name FROM pragma_table_info('label') WHERE name <> 'id' AND name <> 'name'")
        .unwrap()
        .query_map([], |r| r.get(0))
        .unwrap()
        .collect::<Result<_, _>>()
        .unwrap();
    let cols = cols.join(",");
    c.execute(
        &format!("INSERT INTO label (id, name, {cols}) SELECT ?1, ?3, {cols} FROM label WHERE id = ?2"),
        rusqlite::params![id, l.id, name],
    )
    .unwrap();
    c.execute("DELETE FROM label WHERE id = ?1", [&l.id]).unwrap();
}
fn labels_of(s: &ProjectStore, t: &str) -> Vec<String> {
    s.tasks(first_project(s)).unwrap().into_iter().find(|x| x.id == t).unwrap().label_ids
}
fn copy_of(s: &ProjectStore, dev: &str) -> (Arc<ProjectStore>, Cleanup) {
    let path = fresh_path();
    s.connection().execute(&format!("VACUUM INTO '{}'", path.display()), []).unwrap();
    let n = open(&path);
    n.sync_rebind(dev.into()).unwrap();
    (n, Cleanup(vec![path]))
}

#[test]
fn a_page_cut_after_a_lane_delete_keeps_the_task_that_moved_out() {
    let mut lost = vec![];
    for limit in [1, 2, 4, 11, 22] {
        let p = pair();
        converge(&p.a, &p.b, "base");
        let lanes = lane_ids(&p.a);
        let t = lane_order(&p.a, &lanes[1])[0].clone();
        p.a.delete_lane(lanes[1].clone(), lanes[0].clone()).unwrap();
        p.a.move_task(t.clone(), lanes[2].clone(), 0).unwrap();
        let mut fail = String::new();
        for _ in 0..200 {
            let (json, more) =
                super::changes::changes_page(&p.a.connection(), &p.b.sync_vector().unwrap(), limit).unwrap();
            if let Err(e) = p.b.sync_apply(json) {
                fail = e.to_string();
                break;
            }
            if !more {
                break;
            }
        }
        if !fail.is_empty() {
            println!("limit {limit}: page refused: {fail}");
            lost.push((limit, (-1, -1)));
            continue;
        }
        for _ in 0..3 {
            exchange(&p.a, &p.b);
        }
        let n = (count(&p.a, "SELECT count(*) FROM task"), count(&p.b, "SELECT count(*) FROM task"));
        if n != (9, 9) {
            lost.push((limit, n));
        }
    }
    assert!(lost.is_empty(), "{lost:?}");
}

#[test]
fn rule5_a_new_backlog_task_in_a_deleted_project_is_kept() {
    for one_way_first in [false, true] {
        let p = pair();
        let project = first_project(&p.a);
        let lanes = lane_ids(&p.a);
        p.a.delete_project(project.clone()).unwrap();
        tick();
        let t = p.b.create_task(lanes[0].clone(), "new".into(), false).unwrap();
        if one_way_first {
            send(&p.b, &p.a);
        }
        converge(&p.a, &p.b, "new backlog task");
        assert_eq!(
            count(&p.b, &format!("SELECT count(*) FROM task WHERE id='{}'", t.id)),
            1,
            "one_way_first {one_way_first}, projects {}",
            count(&p.b, "SELECT count(*) FROM project")
        );
    }
}

#[test]
fn breaking_a_loop_does_not_bring_back_a_deleted_link() {
    let mut seen = 0;
    while seen < 3 {
        let p = pair();
        let ts = p.a.tasks(first_project(&p.a)).unwrap();
        let id = |i: usize| ts[i].id.clone();
        p.a.add_link(id(3), LinkKind::Blocks, id(4)).unwrap();
        converge(&p.a, &p.b, "base");
        let l1: String =
            p.a.connection().query_row("SELECT id FROM item_link WHERE kind='blocks'", [], |r| r.get(0)).unwrap();
        let (c, _f) = copy_of(&p.a, "c");
        converge(&p.a, &c, "base c");
        c.delete_item_link(l1.clone()).unwrap();
        tick();
        p.a.add_link(id(4), LinkKind::Blocks, id(5)).unwrap();
        p.b.add_link(id(5), LinkKind::Blocks, id(3)).unwrap();
        converge(&p.a, &p.b, "loop");
        let had = count(&p.a, &format!("SELECT count(*) FROM item_link WHERE id='{l1}'"));
        if had == 0 {
            continue;
        }
        seen += 1;
        converge(&p.a, &c, "c");
        converge(&p.a, &p.b, "ab");
        assert_eq!(count(&c, &format!("SELECT count(*) FROM item_link WHERE id='{l1}'")), 0, "had {had}");
    }
}

#[test]
fn an_import_replace_that_restores_a_merged_label_keeps_its_assignments() {
    let p = pair();
    let t = p.a.tasks(first_project(&p.a)).unwrap()[3].id.clone();
    label_id(&p.a, "zz", "same");
    p.a.set_task_labels(t.clone(), vec!["zz".into()]).unwrap();
    let backup = p.a.export_json().unwrap();
    label_id(&p.b, "00", "same");
    converge(&p.a, &p.b, "merge");
    assert_eq!(labels_of(&p.a, &t), vec!["00".to_string()]);
    tick();
    p.a.import_json(backup, ImportMode::Replace).unwrap();
    assert_eq!(labels_of(&p.a, &t), vec!["zz".to_string()]);
    for _ in 0..4 {
        exchange(&p.a, &p.b);
    }
    assert_eq!((labels_of(&p.a, &t), labels_of(&p.b, &t)), (vec!["zz".to_string()], vec!["zz".to_string()]));
}

#[test]
fn a_retry_does_not_bring_back_a_removed_merged_label() {
    let p = pair();
    let ts = p.a.tasks(first_project(&p.a)).unwrap();
    let t = ts[3].id.clone();
    label_id(&p.a, "00", "same");
    label_id(&p.b, "zz", "same");
    send(&p.b, &p.a);
    p.b.set_task_labels(t.clone(), vec!["zz".into()]).unwrap();
    let set = p.b.sync_changes_since(p.a.sync_vector().unwrap()).unwrap();
    p.a.sync_apply(set.clone()).unwrap();
    assert_eq!(labels_of(&p.a, &t), vec!["00".to_string()]);
    tick();
    p.a.set_task_labels(t.clone(), vec![]).unwrap();
    p.a.sync_apply(set).unwrap(); // retry after a lost reply
    let after = labels_of(&p.a, &t);
    converge(&p.a, &p.b, "retried assignment");
    assert!(after.is_empty() && labels_of(&p.b, &t).is_empty(), "{after:?}");
}

#[test]
fn a_late_assignment_follows_a_merge_through_a_relay() {
    let p = pair(); // a merges; c made zz; b hears of the merge from a only
    let t = p.a.tasks(first_project(&p.a)).unwrap()[3].id.clone();
    let (c, _f) = copy_of(&p.a, "c");
    label_id(&p.a, "00", "same");
    label_id(&c, "zz", "same");
    send(&c, &p.a);
    tick();
    c.set_task_labels(t.clone(), vec!["zz".into()]).unwrap();
    converge(&p.a, &p.b, "ab");
    converge(&p.b, &c, "bc");
    converge(&p.a, &p.b, "ab");
    converge(&p.a, &c, "ac");
    assert_eq!(labels_of(&c, &t), vec!["00".to_string()]);
}

#[test]
fn a_paged_swap_of_label_names_merges_nothing() {
    let mut bad = vec![];
    for limit in 1..6 {
        let p = pair();
        let ts = p.a.tasks(first_project(&p.a)).unwrap();
        label_id(&p.a, "00", "one");
        label_id(&p.a, "zz", "two");
        p.a.set_task_labels(ts[3].id.clone(), vec!["00".into()]).unwrap();
        p.a.set_task_labels(ts[4].id.clone(), vec!["zz".into()]).unwrap();
        converge(&p.a, &p.b, "base");
        let get = |id: &str| p.a.labels(first_project(&p.a)).unwrap().into_iter().find(|l| l.id == id).unwrap();
        for (id, name) in [("00", "tmp"), ("zz", "one"), ("00", "two")] {
            let mut l = get(id);
            l.name = name.into();
            p.a.update_label(l).unwrap();
        }
        pull(&p.a, &p.b, limit);
        converge(&p.a, &p.b, "swap");
        if labels_of(&p.a, &ts[4].id) != vec!["zz".to_string()] {
            bad.push(limit);
        }
    }
    assert!(bad.is_empty(), "{bad:?}");
}

#[test]
fn random_blocking_loops_on_three_stores_converge() {
    for seed in 0..25u64 {
        let p = pair();
        let (c, _f) = copy_of(&p.a, "c");
        let ts = p.a.tasks(first_project(&p.a)).unwrap();
        let mut rng = Rng(seed + 1);
        let stores = [&p.a, &p.b, &c];
        for _ in 0..40 {
            let (i, j, k) = (rng.below(3), rng.below(5), rng.below(5));
            _ = stores[i].add_link(ts[j].id.clone(), LinkKind::Blocks, ts[k].id.clone());
            if rng.below(6) == 0 {
                send(stores[i], stores[(i + 1) % 3]);
            }
        }
        for _ in 0..12 {
            exchange(&p.a, &p.b);
            exchange(&p.b, &c);
            exchange(&c, &p.a);
        }
        assert_eq!(dump(&p.a), dump(&p.b), "seed {seed}");
        assert_eq!(dump(&p.a), dump(&c), "seed {seed}");
        let links: Vec<(String, String)> =
            p.a.connection()
                .prepare("SELECT source_item, target_item FROM item_link WHERE kind='blocks'")
                .unwrap()
                .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))
                .unwrap()
                .collect::<Result<_, _>>()
                .unwrap();
        let mut left = links.clone();
        loop {
            let n = left.len();
            let l2 = left.clone();
            left.retain(|(_, t)| l2.iter().any(|(s, _)| s == t));
            if left.len() == n {
                break;
            }
        }
        assert!(left.is_empty(), "loop remains, seed {seed}");
    }
}

/// A task column that refers to another task and is cleared, not cascaded, when that one is deleted, added to a
/// synced store the way an upgrade adds it. Core has only cycle and module columns of this kind so far.
fn add_task_reference(s: &ProjectStore) {
    let conn = s.connection();
    conn.execute_batch("ALTER TABLE task ADD COLUMN up TEXT REFERENCES task(id) ON DELETE SET NULL").unwrap();
    super::after_migrations(&conn).unwrap();
}

#[test]
fn a_delete_clears_a_set_null_reference_made_elsewhere_and_keeps_the_row() {
    let p = pair();
    add_task_reference(&p.a);
    add_task_reference(&p.b);
    let tasks = p.a.tasks(first_project(&p.a)).unwrap();
    let (parent, child) = (tasks[3].id.clone(), tasks[4].id.clone());
    p.a.delete_task(parent.clone()).unwrap();
    tick();
    p.b.connection().execute("UPDATE task SET up = ?1 WHERE id = ?2", [&parent, &child]).unwrap();
    converge(&p.a, &p.b, "set null reference");
    for s in [&p.a, &p.b] {
        assert_eq!(count(s, &format!("SELECT count(*) FROM task WHERE id = '{parent}'")), 0);
        assert_eq!(count(s, &format!("SELECT count(*) FROM task WHERE id = '{child}' AND up IS NULL")), 1);
    }
}

#[test]
fn a_later_upgrade_does_not_clear_a_value_set_in_a_new_column() {
    let p = pair();
    let tasks = p.a.tasks(first_project(&p.a)).unwrap();
    let (parent, child) = (tasks[3].id.clone(), tasks[4].id.clone());
    add_task_reference(&p.a);
    p.a.connection().execute("UPDATE task SET up = ?1 WHERE id = ?2", [&parent, &child]).unwrap();
    tick();
    add_task_reference(&p.b);
    converge(&p.a, &p.b, "staggered upgrade");
    for s in [&p.a, &p.b] {
        assert_eq!(count(s, &format!("SELECT count(*) FROM task WHERE id = '{child}' AND up = '{parent}'")), 1);
    }
}

// MARK: parent tasks and logged time (protocol 7)

fn task_of(s: &ProjectStore, id: &str) -> TaskItem {
    s.tasks(first_project(s)).unwrap().into_iter().find(|t| t.id == id).unwrap()
}

fn set_parent(s: &ProjectStore, child: &str, parent: &str) {
    s.update_task(TaskItem { parent_id: Some(parent.into()), ..task_of(s, child) }).unwrap();
}

/// The first two tasks on the board of the template store.
fn two_tasks(s: &ProjectStore) -> (String, String) {
    let tasks = s.tasks(first_project(s)).unwrap();
    (tasks[0].id.clone(), tasks[1].id.clone())
}

fn running(s: &ProjectStore) -> i64 {
    count(s, "SELECT count(*) FROM task_time_entry WHERE ended_at IS NULL")
}

#[test]
fn a_parent_deleted_on_one_device_and_assigned_on_another_keeps_the_child() {
    let p = pair();
    let (parent, child) = two_tasks(&p.a);
    p.a.delete_task(parent.clone()).unwrap();
    tick();
    set_parent(&p.b, &child, &parent);
    converge(&p.a, &p.b, "parent deleted and assigned");
    for s in [&p.a, &p.b] {
        assert_eq!(task_of(s, &child).parent_id, None);
    }
}

#[test]
fn two_tasks_made_parents_of_each_other_lose_the_oldest_parent() {
    let p = pair();
    let (x, y) = two_tasks(&p.a);
    set_parent(&p.a, &x, &y);
    tick();
    set_parent(&p.b, &y, &x);
    converge(&p.a, &p.b, "parent loop");
    for s in [&p.a, &p.b] {
        assert_eq!(task_of(s, &x).parent_id, None);
        assert_eq!(task_of(s, &y).parent_id.as_ref(), Some(&x));
        assert!(s.task_history(x.clone()).unwrap().iter().any(|c| c.field == "parent"));
    }
}

#[test]
fn a_page_brings_a_new_parent_numbered_after_the_link_to_it() {
    let (a, _fa) = peer("a");
    let (relay, _fb) = peer("b");
    let (late, _fc) = peer("c");
    let project = first_project(&a);
    let child = a.tasks(project.clone()).unwrap().into_iter().map(|t| t.id).min().unwrap();
    let lane = task_of(&a, &child).lane_id;
    exchange(&a, &relay);
    pull(&relay, &late, usize::MAX); // everything before the change, as on a PC already in sync
    // A relay numbers what it received by row id, so a parent with the higher id comes after the child's link.
    let parent = loop {
        let task = a.create_task(lane.clone(), "parent".into(), false).unwrap();
        if task.id > child {
            break task.id;
        }
    };
    set_parent(&a, &child, &parent);
    exchange(&a, &relay);
    pull(&relay, &late, 1);
    assert_eq!(task_of(&late, &child).parent_id, Some(parent));
}

#[test]
fn a_running_timer_stays_on_its_device_until_it_stops() {
    let p = pair();
    let (task, other) = two_tasks(&p.a);
    p.a.start_timer(task.clone(), "a".into()).unwrap();
    p.b.start_timer(task.clone(), "b".into()).unwrap();
    converge(&p.a, &p.b, "running timers");
    for s in [&p.a, &p.b] {
        assert_eq!((s.time_entries(task.clone()).unwrap().len(), running(s)), (1, 1));
    }

    // Reopening (which re-captures what has no cells) leaves it alone.
    add_task_reference(&p.a);
    add_task_reference(&p.b);
    {
        let conn = p.a.connection();
        assert!(!super::stale(&conn).unwrap(), "a running timer must not look uncaptured");
        super::backfill(&conn).unwrap();
    }
    assert_eq!(count(&p.a, "SELECT count(*) FROM obsync_cell WHERE tbl = 'task_time_entry'"), 0);

    // Deleting a running timer says nothing to the others.
    p.a.start_timer(other.clone(), String::new()).unwrap(); // stops the first, which is then synced
    let second = p.a.time_entries(other.clone()).unwrap()[0].id.clone();
    p.a.delete_time_entry(second).unwrap();
    assert_eq!(count(&p.a, "SELECT count(*) FROM obsync_tombstone WHERE tbl = 'task_time_entry'"), 0);

    converge(&p.a, &p.b, "stopped timer");
    assert_eq!((p.b.time_entries(task.clone()).unwrap().len(), running(&p.b)), (2, 1));

    // A finished entry's delete goes over.
    let done = p.a.time_entries(task.clone()).unwrap().into_iter().find(|e| e.note == "a").unwrap();
    p.b.delete_time_entry(done.id).unwrap();
    converge(&p.a, &p.b, "deleted entry");
    assert!(p.a.time_entries(task).unwrap().is_empty());
}

#[test]
fn a_task_finished_on_another_device_stops_the_timer_here() {
    let p = pair();
    let (task, _) = two_tasks(&p.a);
    p.b.start_timer(task.clone(), String::new()).unwrap();
    let project = first_project(&p.a);
    let done = p.a.lanes(project).unwrap().into_iter().find(|l| l.status == TaskStatus::Done).unwrap();
    tick();
    p.a.move_task(task.clone(), done.id, 0).unwrap();
    converge(&p.a, &p.b, "finished elsewhere");
    assert_eq!(running(&p.b), 0);
    for s in [&p.a, &p.b] {
        assert_eq!(s.time_entries(task.clone()).unwrap().len(), 1);
    }
}

#[test]
fn a_rescued_task_keeps_its_logged_time() {
    let p = pair();
    let (task, _) = two_tasks(&p.a);
    let entry = p.a.log_time(task.clone(), 60, "kept".into()).unwrap();
    converge(&p.a, &p.b, "logged");
    let project = first_project(&p.a);
    p.a.delete_project(project).unwrap();
    tick();
    p.b.update_task(TaskItem { title: "kept".into(), ..task_of(&p.b, &task) }).unwrap();
    converge(&p.a, &p.b, "rescued with time");
    for s in [&p.a, &p.b] {
        assert_eq!(s.time_entries(task.clone()).unwrap(), std::slice::from_ref(&entry));
    }
}

#[test]
fn a_synced_schema_24_store_upgrades_and_still_syncs() {
    let path = fresh_path();
    std::fs::copy(template(), &path).unwrap();
    let files = Cleanup(vec![path.clone()]);
    {
        // Back to what the last release left: no parent column, no time table, no triggers or cells for either.
        let c = Connection::open(&path).unwrap();
        let triggers: Vec<String> = c
            .prepare("SELECT name FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'obsync\\_%' ESCAPE '\\'")
            .unwrap()
            .query_map([], |r| r.get(0))
            .unwrap()
            .collect::<Result<_, _>>()
            .unwrap();
        for t in triggers {
            c.execute_batch(&format!("DROP TRIGGER {t}")).unwrap();
        }
        c.execute_batch(
            "DROP TABLE task_time_entry; DROP INDEX task_by_parent; ALTER TABLE task DROP COLUMN parent_id;
             DELETE FROM obsync_cell WHERE col = 'parent_id' OR tbl = 'task_time_entry';
             PRAGMA user_version = 24;",
        )
        .unwrap();
    }
    let s = open(&path);
    let (other, _other_files) = peer("b");
    let (parent, child) = two_tasks(&s);
    tick();
    set_parent(&s, &child, &parent);
    s.log_time(child.clone(), 60, String::new()).unwrap();
    converge(&s, &other, "upgraded from schema 24");
    assert_eq!(task_of(&other, &child).parent_id, Some(parent));
    assert_eq!(other.time_entries(child).unwrap().len(), 1);
    drop(s);
    drop(files);
}
