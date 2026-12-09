mod sync;
use openboard_core::*;
use rand::{Rng, SeedableRng, rngs::StdRng, seq::SliceRandom};
use rusqlite::Connection;
use std::{path::{Path, PathBuf}, sync::Arc, time::Instant};
use sync::*;

const SAMPLE: &str = "d:/dev/openboard/samples/sample-data.json";

fn tmp(name: &str) -> PathBuf {
    let d = std::env::temp_dir().join("ob-spike-db");
    std::fs::create_dir_all(&d).unwrap();
    let p = d.join(name);
    for ext in ["", "-wal", "-shm"] {
        let _ = std::fs::remove_file(format!("{}{ext}", p.display()));
    }
    p
}

fn sconn(p: &Path) -> Connection {
    let c = Connection::open(p).unwrap();
    c.execute_batch("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000").unwrap();
    c
}

fn n(c: &Connection, sql: &str) -> i64 {
    c.query_row(sql, [], |r| r.get(0)).unwrap()
}

fn counts(c: &Connection) -> String {
    format!(
        "cells={} tombstones={} counter={}",
        n(c, "select count(*) from sync_cell"),
        n(c, "select count(*) from sync_tombstone"),
        n(c, "select counter from sync_self")
    )
}

fn tomb_by_table(c: &Connection) -> String {
    let mut st = c.prepare("select tbl, count(*) from sync_tombstone group by tbl order by tbl").unwrap();
    st.query_map([], |r| Ok(format!("{}={}", r.get::<_, String>(0)?, r.get::<_, i64>(1)?))).unwrap().map(|x| x.unwrap()).collect::<Vec<_>>().join(" ")
}

fn rows(c: &Connection) -> String {
    TABLES.iter().map(|t| format!("{t}={}", n(c, &format!("select count(*) from {t}")))).collect::<Vec<_>>().join(" ")
}

fn db_bytes(c: &Connection, like: &str) -> Option<i64> {
    c.query_row(&format!("select sum(pgsize) from dbstat where name like '{like}'"), [], |r| r.get(0)).ok()
}

fn main() {
    let a: Vec<String> = std::env::args().collect();
    match a.get(1).map(String::as_str) {
        Some("demo") => demo(),
        Some("bench") => bench(),
        Some("prop") => prop(a.get(2).map_or(300, |x| x.parse().unwrap()), a.get(3).map_or(0, |x| x.parse().unwrap())),
        Some("cli") => cli(&a[2]),
        _ => eprintln!("demo | bench | prop N [seed0] | cli <openboard.exe>"),
    }
}

// ---------- Q1,2,3,5,6 ----------
fn demo() {
    let p = tmp("demo.db");
    let store = ProjectStore::open(p.display().to_string()).unwrap();
    let c = sconn(&p);
    println!("sqlite {}", rusqlite::version());
    let (inst, dropped) = ensure_sync(&c);
    println!("ensure_sync: installed {inst}, dropped {dropped}; triggers in db: {}", n(&c, "select count(*) from sqlite_master where type='trigger'"));
    println!("second ensure_sync (idempotent): {:?}", ensure_sync(&c));

    // Q1/Q5: ops through ProjectStore, count captured counter delta after each
    let mut last = n(&c, "select counter from sync_self");
    let mut step = |name: &str, c: &Connection| {
        let now = n(c, "select counter from sync_self");
        println!("  {name:<28} counter +{}", now - last);
        assert!(now > last, "{name} was not captured");
        last = now;
    };
    let pr = store.create_project("Spike".into()).unwrap();
    step("create_project", &c);
    let lanes = store.lanes(pr.id.clone()).unwrap();
    let todo = lanes[1].id.clone();
    let doing = lanes[2].id.clone();
    let nl = store.create_lane(pr.id.clone(), "Review".into(), TaskStatus::Doing).unwrap();
    step("create_lane", &c);
    store.rename_lane(nl.id.clone(), "QA".into()).unwrap();
    step("rename_lane", &c);
    store.move_lane(nl.id.clone(), 0).unwrap();
    step("move_lane (reorder)", &c);
    let t1 = store.create_task(todo.clone(), "one".into(), false).unwrap();
    step("create_task", &c);
    let t2 = store.create_task(todo.clone(), "two".into(), true).unwrap();
    step("create_task at top", &c);
    let mut t = t1.clone();
    t.title = "one edited".into();
    t.notes = "notes".into();
    t.priority = Priority::High;
    t.due_date = Some("2026-12-31".into());
    store.update_task(t).unwrap();
    step("update_task", &c);
    store.move_task(t1.id.clone(), doing.clone(), 0).unwrap();
    step("move_task other lane", &c);
    store.set_task_status(t2.id.clone(), TaskStatus::Done).unwrap();
    step("set_task_status", &c);
    let lb = store.create_label(pr.id.clone(), "bug".into(), "#FF0000".into()).unwrap();
    step("create_label", &c);
    store.set_task_labels(t1.id.clone(), vec![lb.id.clone()]).unwrap();
    step("set_task_labels", &c);
    store.add_link(t1.id.clone(), LinkKind::Blocks, t2.id.clone()).unwrap();
    step("add_link blocks", &c);
    store.add_link(t1.id.clone(), LinkKind::Evidence, "https://example.com".into()).unwrap();
    step("add_link evidence", &c);
    store.pin_item(PinKind::Task, t1.id.clone()).unwrap();
    step("pin_item", &c);
    let cy = store.create_cycle(pr.id.clone(), "C1".into(), "2026-12-01".into(), "2026-12-14".into()).unwrap();
    step("create_cycle", &c);
    let md = store.create_module(pr.id.clone(), "M1".into(), "d".into()).unwrap();
    step("create_module", &c);
    let mut t = store.tasks(pr.id.clone()).unwrap().into_iter().find(|x| x.id == t1.id).unwrap();
    t.cycle_id = Some(cy.id.clone());
    t.module_id = Some(md.id.clone());
    store.update_task(t).unwrap();
    step("update_task cycle+module", &c);
    store.archive_task(t2.id.clone()).unwrap();
    step("archive_task", &c);
    store.restore_task(t2.id.clone()).unwrap();
    step("restore_task", &c);
    store.set_project_archived(pr.id.clone(), true).unwrap();
    step("set_project_archived", &c);
    store.set_project_archived(pr.id.clone(), false).unwrap();
    store.remove_link(t1.id.clone(), LinkKind::Blocks, t2.id.clone()).unwrap();
    step("remove_link", &c);
    store.unpin_item(PinKind::Task, t1.id.clone()).unwrap();
    step("unpin_item", &c);

    // Q3: SET NULL action and cascades. cycle delete -> task.cycle_id SET NULL: is the cell updated?
    let before = n(&c, "select counter from sync_self");
    store.delete_cycle(cy.id.clone()).unwrap();
    println!("Q3 delete_cycle (task.cycle_id SET NULL): counter +{}, task cycle cell now NULL in table: {}; tombstones: {}",
        n(&c, "select counter from sync_self") - before,
        n(&c, &format!("select cycle_id is null from task where id='{}'", t1.id)),
        tomb_by_table(&c));
    let (cell_hlc_ok): i64 = n(&c, &format!("select count(*) from sync_cell where tbl='task' and row_id='{}' and col='cycle_id' and hlc=(select max(hlc) from sync_cell where tbl='task' and row_id='{}')", t1.id, t1.id));
    println!("   cycle_id cell is the newest cell of the task: {}", cell_hlc_ok == 1);

    // Q3 cascade: lane delete (raw SQL, lane with tasks, labels, links, pins) and project delete
    let c2 = sconn(&p);
    c2.execute_batch("PRAGMA foreign_keys=ON").unwrap();
    println!("Q3 before raw lane delete: {} | {}", rows(&c), tomb_by_table(&c));
    let tombs0 = n(&c, "select count(*) from sync_tombstone");
    c2.execute("DELETE FROM lane WHERE id = ?1", [&doing]).unwrap();
    println!("   after DELETE lane (holds t1 with label, evidence link, history): {} | new tombstones +{} | {}", rows(&c), n(&c, "select count(*) from sync_tombstone") - tombs0, tomb_by_table(&c));
    let tombs0 = n(&c, "select count(*) from sync_tombstone");
    let cells0 = n(&c, "select count(*) from sync_cell");
    c2.execute("DELETE FROM project WHERE id = ?1", [&pr.id]).unwrap();
    println!("   after DELETE project: {} | new tombstones +{} | cells {} -> {} | {}", rows(&c), n(&c, "select count(*) from sync_tombstone") - tombs0, cells0, n(&c, "select count(*) from sync_cell"), tomb_by_table(&c));
    println!("   leftover sync_cell rows for deleted project rows: {}", n(&c, "select count(*) from sync_cell where tbl in ('lane','task','label','module') "));

    // Q2 suppression: apply flag. Another connection writing meanwhile blocks (single writer) and is not affected.
    let pb = tmp("demo-b.db");
    let sb = ProjectStore::open(pb.display().to_string()).unwrap();
    let cb = sconn(&pb);
    ensure_sync(&cb);
    // generate some remote changes on a third store
    let pa = tmp("demo-a.db");
    let sa = ProjectStore::open(pa.display().to_string()).unwrap();
    let ca = sconn(&pa);
    ensure_sync(&ca);
    let pra = sa.create_project("Remote".into()).unwrap();
    let la = sa.lanes(pra.id.clone()).unwrap();
    for i in 0..5 {
        sa.create_task(la[1].id.clone(), format!("r{i}"), false).unwrap();
    }
    let ch = changes_since(&ca, &vector(&cb));
    println!("Q2 changes from A: {}", ch.len());
    let c_before = n(&cb, "select counter from sync_self");
    // open a reader connection that observes the flag during the apply transaction
    let reader = sconn(&pb);
    reader.execute_batch("BEGIN").unwrap();
    let seen = n(&reader, "select count(*) from task"); // takes the read snapshot before the apply
    let st = apply(&cb, &ch).unwrap();
    println!("   applied: {st:?}");
    println!("   B local counter before/after apply: {} / {} (unchanged = not recorded as local)", c_before, n(&cb, "select counter from sync_self"));
    println!("   B cells after apply: {} (remote cells stored with their own device/counter)", n(&cb, "select count(*) from sync_cell"));
    println!("   reader snapshot taken before apply still sees applying={} and {} tasks (was {seen}) (snapshot isolation)", n(&reader, "select applying from sync_self"), n(&reader, "select count(*) from task"));
    reader.execute_batch("COMMIT").unwrap();
    println!("   after: applying={} (flag never visible as 1 outside the txn)", n(&cb, "select applying from sync_self"));
    // other connection (ProjectStore on B) writes right after: recorded as local
    let before = n(&cb, "select counter from sync_self");
    sb.create_project("LocalAfter".into()).unwrap();
    println!("   local write on B after apply: counter +{}", n(&cb, "select counter from sync_self") - before);
    // rollback case: apply failing mid-way leaves flag 0
    let bad = vec![Change { tbl: "task".into(), row_id: "x".into(), col: Some("present".into()), value: rusqlite::types::Value::Integer(1), hlc: 1, device: "z".into(), counter: 1 }];
    let r = apply(&cb, &bad);
    println!("   apply of an incomplete task row: {:?}; applying flag afterwards={}", r.map(|s| s.failed), n(&cb, "select applying from sync_self"));
    drop((sa, sb));

    // Q5 completeness: replay everything captured so far in `demo.db` into a fresh store
    drop(store);
    let pd = tmp("demo-replay.db");
    let sd = ProjectStore::open(pd.display().to_string()).unwrap();
    let cd = sconn(&pd);
    ensure_sync(&cd);
    // The demo store has deleted everything; use a richer one: sample import + ops, see Q6 section.
    let _ = sd;

    // Q6 Import Replace
    println!("\nQ6 import Replace");
    let pi = tmp("import.db");
    let si = ProjectStore::open(pi.display().to_string()).unwrap();
    let ci = sconn(&pi);
    ensure_sync(&ci);
    let json = std::fs::read_to_string(SAMPLE).unwrap();
    let t0 = Instant::now();
    let sum = si.import_json(json.clone(), ImportMode::Replace).unwrap();
    println!("  first import into empty synced store: {} projects {} tasks in {:?}; {}; rows: {}", sum.projects, sum.tasks, t0.elapsed(), counts(&ci), rows(&ci));
    println!("  sync table bytes: cells {:?}, tombstone {:?}, whole file {} KB", db_bytes(&ci, "sync_cell%"), db_bytes(&ci, "sync_tombstone%"), std::fs::metadata(&pi).map(|m| m.len() / 1024).unwrap_or(0));
    let tc0 = n(&ci, "select count(*) from sync_cell");
    let c0 = n(&ci, "select counter from sync_self");
    let t0 = Instant::now();
    si.import_json(json.clone(), ImportMode::Replace).unwrap();
    println!("  second import Replace (same ids): {:?}; {}; counter +{}; cells {tc0} -> {}", t0.elapsed(), counts(&ci), n(&ci, "select counter from sync_self") - c0, n(&ci, "select count(*) from sync_cell"));
    println!("  tombstones by table: {}", tomb_by_table(&ci));
    println!("  rows now: {}", rows(&ci));
    println!("  re-created rows have a tombstone AND a newer present cell: {}",
        n(&ci, "select count(*) from sync_tombstone t join sync_cell c on c.tbl=t.tbl and c.row_id=t.row_id and c.col='present' where c.hlc > t.hlc"));
    println!("  Merge-mode import over existing rows (upsert -> UPDATE triggers):");
    let c0 = n(&ci, "select counter from sync_self");
    si.import_json(json.clone(), ImportMode::Merge).unwrap();
    println!("   Merge same file: counter +{} (only changed cells)", n(&ci, "select counter from sync_self") - c0);

    // Q5 completeness replay of the imported store into an empty one
    let pr2 = tmp("replay.db");
    let _s2 = ProjectStore::open(pr2.display().to_string()).unwrap();
    let c2r = sconn(&pr2);
    ensure_sync(&c2r);
    let ch = changes_since(&ci, &vector(&c2r));
    let st = apply(&c2r, &ch).unwrap();
    println!("  replay of import into empty store: {} changes, {:?}", ch.len(), (st.rows_inserted, st.failed.len(), st.orphans_removed));
    println!("  dumps equal: {}", dump(&ci) == dump(&c2r));

    // Q6 table rebuild like past migrations
    println!("\nQ6 table rebuild");
    let trg = |c: &Connection, t: &str| n(c, &format!("select count(*) from sqlite_master where type='trigger' and tbl_name='{t}'"));
    println!("  lane triggers before: {}", trg(&ci, "lane"));
    let sql: String = ci.query_row("select sql from sqlite_master where name='lane' and type='table'", [], |r| r.get(0)).unwrap();
    let tomb0 = n(&ci, "select count(*) from sync_tombstone");
    let tasks_before = n(&ci, "select count(*) from task");
    ci.execute_batch("PRAGMA foreign_keys=OFF").unwrap();
    let tx = ci.unchecked_transaction().unwrap();
    tx.execute_batch(&sql.replacen("CREATE TABLE lane", "CREATE TABLE lane_new", 1)).unwrap();
    let cells0 = n(&tx, "select count(*) from sync_cell");
    tx.execute_batch("INSERT INTO lane_new SELECT * FROM lane; DROP TABLE lane; ALTER TABLE lane_new RENAME TO lane;").unwrap();
    println!("  (FK off) copy inserts fired triggers: {} (cells {} -> {}); tombstones +{}", n(&tx, "select count(*) from sync_cell") != cells0, cells0, n(&tx, "select count(*) from sync_cell"), n(&tx, "select count(*) from sync_tombstone") - tomb0);
    tx.commit().unwrap();
    println!("  lane triggers after rebuild: {} (lost); tasks {} -> {}", trg(&ci, "lane"), tasks_before, n(&ci, "select count(*) from task"));
    println!("  a write now is invisible to sync:");
    let c0 = n(&ci, "select counter from sync_self");
    ci.execute("UPDATE lane SET name = name || 'x' WHERE rowid = (select min(rowid) from lane)", []).unwrap();
    println!("   counter +{}", n(&ci, "select counter from sync_self") - c0);
    println!("  ensure_sync after rebuild: {:?}; lane triggers: {}", ensure_sync(&ci), trg(&ci, "lane"));
    // FK ON variant
    ci.execute_batch("PRAGMA foreign_keys=ON").unwrap();
    let cnt0 = n(&ci, "select counter from sync_self");
    let tx = ci.unchecked_transaction().unwrap();
    tx.execute_batch(&sql.replacen("CREATE TABLE lane", "CREATE TABLE lane_new", 1)).unwrap();
    tx.execute_batch("INSERT INTO lane_new SELECT * FROM lane; DROP TABLE lane; ALTER TABLE lane_new RENAME TO lane;").unwrap();
    let cnt0_unused = n(&ci, "select counter from sync_self");
    tx.commit().unwrap();
    println!("  (FK ON, legacy rebuild) tasks {} -> {} (DROP TABLE lane cascades!), task delete triggers fired: counter +{}", tasks_before, n(&ci, "select count(*) from task"), n(&ci, "select counter from sync_self") - cnt0);
    // ALTER TABLE tests
    println!("  ALTER TABLE ADD COLUMN with triggers: {:?}", ci.execute_batch("ALTER TABLE task ADD COLUMN spike_x TEXT"));
    println!("  ensure_sync afterwards: {:?} (new column synced: {})", ensure_sync(&ci), n(&ci, "select count(*) from sqlite_master where name='sync_task_u_spike_x'") == 1);
    println!("  ALTER TABLE DROP COLUMN spike_x with trigger: {:?}", ci.execute_batch("ALTER TABLE task DROP COLUMN spike_x"));
    println!("  ALTER TABLE RENAME COLUMN notes->body with triggers: {:?}", ci.execute_batch("ALTER TABLE task RENAME COLUMN notes TO body"));
    println!("   -> trigger sql afterwards mentions body: {}", n(&ci, "select sql like '%body%' from sqlite_master where name='sync_task_u_notes'") == 1);
    ci.execute_batch("ALTER TABLE task RENAME COLUMN body TO notes").unwrap();
    println!("  ensure_sync after renames: {:?}", ensure_sync(&ci));
}

// ---------- Q4 ----------
fn bench() {
    // base store: 2000 tasks, no triggers
    let base = tmp("bench-base.db");
    {
        let s = ProjectStore::open(base.display().to_string()).unwrap();
        s.import_json(std::fs::read_to_string(SAMPLE).unwrap(), ImportMode::Replace).unwrap();
        let p = s.create_project("Big".into()).unwrap();
        let lanes = s.lanes(p.id.clone()).unwrap();
        let t0 = Instant::now();
        for i in 0..2000 {
            s.create_task(lanes[i % 4].id.clone(), format!("task number {i}"), false).unwrap();
        }
        println!("built 2000 tasks without triggers in {:?}", t0.elapsed());
    }
    let mut results = vec![];
    for with in [false, true] {
        let p = tmp(if with { "bench-trig.db" } else { "bench-plain.db" });
        std::fs::copy(&base, &p).unwrap();
        let size0 = std::fs::metadata(&p).unwrap().len();
        let s = ProjectStore::open(p.display().to_string()).unwrap();
        let c = sconn(&p);
        if with {
            ensure_sync(&c);
            let t0 = Instant::now();
            backfill(&c);
            println!("backfill existing {} cells in {:?}", n(&c, "select count(*) from sync_cell"), t0.elapsed());
            c.execute_batch("PRAGMA wal_checkpoint(TRUNCATE)").unwrap();
            println!("  after backfill: {} | sync_cell bytes {:?} | file {} KB (was {} KB)", counts(&c), db_bytes(&c, "sync_cell%"), std::fs::metadata(&p).unwrap().len() / 1024, size0 / 1024);
        }
        let big = s.projects(false).unwrap().into_iter().find(|x| x.name == "Big").unwrap();
        let lanes = s.lanes(big.id.clone()).unwrap();
        let tasks = s.tasks(big.id.clone()).unwrap();
        let mut rng = StdRng::seed_from_u64(7);
        let reps = 200;
        let mut times = vec![];
        let mut time = |name: &str, f: &mut dyn FnMut(usize)| {
            let t0 = Instant::now();
            for i in 0..reps {
                f(i);
            }
            times.push((name.to_string(), t0.elapsed().as_secs_f64() * 1000.0 / reps as f64));
        };
        let mut created = vec![];
        time("create_task (bottom)", &mut |i| created.push(s.create_task(lanes[i % 4].id.clone(), format!("new {i}"), false).unwrap()));
        time("create_task (top: reorders lane)", &mut |i| created.push(s.create_task(lanes[i % 4].id.clone(), format!("newtop {i}"), true).unwrap()));
        let notes = "lorem ipsum dolor sit amet ".repeat(80);
        time("edit title+notes (2KB)", &mut |i| {
            let mut t = s.tasks(big.id.clone()).map(|v| v[i].clone()).unwrap();
            t.title = format!("edited {i}");
            t.notes = notes.clone();
            s.update_task(t).unwrap();
        });
        time("move_task to other lane @top", &mut |i| {
            let t = &tasks[(i * 7) % tasks.len()];
            s.move_task(t.id.clone(), lanes[(rng.gen_range(0..4) + 1) % 4].id.clone(), 0).unwrap();
        });
        time("move_lane reorder", &mut |i| {
            s.move_lane(lanes[1 + i % 3].id.clone(), (i % 4) as u32).unwrap();
        });
        time("delete_task", &mut |i| s.delete_task(created[i + 200].id.clone()).unwrap());
        results.push((with, times));
        if with {
            c.execute_batch("PRAGMA wal_checkpoint(TRUNCATE)").unwrap();
            println!("after batch: {} | sync_cell bytes {:?} sync_tombstone {:?} | file {} KB", counts(&c), db_bytes(&c, "sync_cell%"), db_bytes(&c, "sync_tombstone%"), std::fs::metadata(&p).unwrap().len() / 1024);
        }
    }
    println!("\nms per op (avg of 200; each op includes a tasks() read where noted)");
    println!("{:<34}{:>10}{:>10}{:>8}", "op", "plain", "triggers", "x");
    for i in 0..results[0].1.len() {
        let (nm, a) = &results[0].1[i];
        let b = results[1].1[i].1;
        println!("{nm:<34}{a:>10.3}{b:>10.3}{:>8.2}", b / a);
    }
}

// ---------- Q5 CLI ----------
fn cli(exe: &str) {
    let p = tmp("cli.db");
    let s = ProjectStore::open(p.display().to_string()).unwrap();
    s.import_json(std::fs::read_to_string(SAMPLE).unwrap(), ImportMode::Replace).unwrap();
    let c = sconn(&p);
    ensure_sync(&c);
    backfill(&c);
    let key: String = c.query_row("select key from project order by sort_order limit 1", [], |r| r.get(0)).unwrap();
    let ids: Vec<String> = {
        let mut st = c.prepare("select key || '-' || number from task join project on project.id=task.project_id where project.key=?1 and archived_at is null order by number limit 4").unwrap();
        st.query_map([&key], |r| r.get(0)).unwrap().map(|x| x.unwrap()).collect()
    };
    println!("project {key} tasks {ids:?}");
    let run = |args: &[&str]| {
        let before = n(&c, "select counter from sync_self");
        let out = std::process::Command::new(exe).arg("--store").arg(&p).args(args).output().unwrap();
        println!("  openboard {:<48} exit={} counter +{}", args.join(" "), out.status.code().unwrap(), n(&c, "select counter from sync_self") - before);
        if !out.status.success() {
            println!("    {}", String::from_utf8_lossy(&out.stderr));
        }
    };
    run(&["add", &key, "from the cli", "--notes", "hello"]);
    run(&["move", &ids[0], "done"]);
    run(&["edit", &ids[1], "--title", "cli edited", "--priority", "high"]);
    run(&["link", &ids[0], "relates", &ids[1]]);
    run(&["link", &ids[2], "evidence", "https://example.com/x"]);
    run(&["unlink", &ids[0], "relates", &ids[1]]);
    run(&["archive", &ids[3]]);
    run(&["restore", &ids[3]]);
    run(&["delete", &ids[2], "--yes"]);
    // replay into empty store, compare
    let p2 = tmp("cli-replay.db");
    let _s2 = ProjectStore::open(p2.display().to_string()).unwrap();
    let c2 = sconn(&p2);
    ensure_sync(&c2);
    let st = apply(&c2, &changes_since(&c, &vector(&c2))).unwrap();
    println!("replay into empty store: failed={:?} equal={}", st.failed, dump(&c) == dump(&c2));
}

// ---------- Q7 ----------
fn random_op(s: &Arc<ProjectStore>, rng: &mut StdRng) {
    let projects = s.projects(true).unwrap();
    if projects.is_empty() {
        s.create_project("P".into()).ok();
        return;
    }
    let p = projects.choose(rng).unwrap().clone();
    let lanes = s.lanes(p.id.clone()).unwrap();
    let tasks = s.tasks(p.id.clone()).unwrap();
    let task = tasks.choose(rng).cloned();
    let lane = lanes.choose(rng).cloned();
    let w = rng.gen_range(0..100);
    let r: Result<(), CoreError> = (|| {
        match w {
            0..=17 => { s.create_task(lane.ok_or(nop())?.id, format!("t{}", rng.gen_range(0..1000)), rng.gen_bool(0.5))?; }
            18..=29 => { let mut t = task.ok_or(nop())?; t.title = format!("title {}", rng.gen_range(0..1000)); s.update_task(t)?; }
            30..=37 => { let mut t = task.ok_or(nop())?; t.notes = format!("notes {}", rng.gen_range(0..1000)); t.priority = [Priority::Low, Priority::High, Priority::Urgent][rng.gen_range(0..3)]; s.update_task(t)?; }
            38..=51 => { s.move_task(task.ok_or(nop())?.id, lane.ok_or(nop())?.id, rng.gen_range(0..4))?; }
            52..=57 => { s.delete_task(task.ok_or(nop())?.id)?; }
            58..=60 => { s.create_lane(p.id.clone(), format!("L{}", rng.gen_range(0..100)), TaskStatus::Doing)?; }
            61..=62 => { s.rename_lane(lane.ok_or(nop())?.id, format!("R{}", rng.gen_range(0..100)))?; }
            63..=65 => { s.move_lane(lane.ok_or(nop())?.id, rng.gen_range(0..4))?; }
            66..=67 => { let l = lane.ok_or(nop())?; let to = lanes.iter().find(|x| x.id != l.id).ok_or(nop())?; s.delete_lane(l.id, to.id.clone())?; }
            68..=71 => { s.create_label(p.id.clone(), format!("lb{}", rng.gen_range(0..100)), "#00FF00".into())?; }
            72..=76 => { let t = task.ok_or(nop())?; let ls = s.labels(p.id.clone())?; let pick: Vec<String> = ls.iter().filter(|_| rng.gen_bool(0.5)).map(|l| l.id.clone()).collect(); s.set_task_labels(t.id, pick)?; }
            77..=80 => { let a = task.ok_or(nop())?; let b = tasks.choose(rng).unwrap(); s.add_link(a.id, if rng.gen_bool(0.5) { LinkKind::Relates } else { LinkKind::Blocks }, b.id.clone())?; }
            81..=82 => { let a = task.ok_or(nop())?; s.add_link(a.id, LinkKind::Evidence, format!("https://x/{}", rng.gen_range(0..5)))?; }
            83..=85 => { s.pin_item(PinKind::Task, task.ok_or(nop())?.id)?; }
            86 => { s.unpin_item(PinKind::Task, task.ok_or(nop())?.id)?; }
            87..=89 => { let t = task.ok_or(nop())?; if t.archived_at.is_some() { s.restore_task(t.id)?; } else { s.archive_task(t.id)?; } }
            90 => { s.create_project(format!("NP{}", rng.gen_range(0..100)))?; }
            91 => { s.rename_project(p.id.clone(), format!("PN{}", rng.gen_range(0..100)))?; }
            92 => { s.delete_project(p.id.clone())?; }
            93..=94 => { s.create_module(p.id.clone(), format!("m{}", rng.gen_range(0..100)), "".into())?; }
            95..=96 => { s.create_cycle(p.id.clone(), format!("c{}", rng.gen_range(0..100)), "2026-01-01".into(), "2026-01-14".into())?; }
            97 => { let ms = s.modules(p.id.clone())?; let mut t = task.ok_or(nop())?; t.module_id = ms.choose(rng).map(|m| m.id.clone()); s.update_task(t)?; }
            98 => { let ms = s.modules(p.id.clone())?; if let Some(m) = ms.choose(rng) { s.delete_module(m.id.clone())?; } }
            _ => { let cs = s.cycles(p.id.clone())?; if let Some(c) = cs.choose(rng) { s.delete_cycle(c.id.clone())?; } }
        }
        Ok(())
    })();
    let _ = r;
}

fn invariants(c: &Connection) -> Vec<&'static str> {
    let mut v = vec![];
    if n(c, "select count(*) from (select 1 from task group by project_id, number having count(*) > 1)") > 0 { v.push("dup task number"); }
    if n(c, "select count(*) from task t join lane l on l.id=t.lane_id where t.status != l.status") > 0 { v.push("status!=lane status"); }
    if n(c, "select count(*) from (select 1 from task where archived_at is null group by lane_id, sort_order having count(*) > 1)") > 0 { v.push("dup sort_order in lane"); }
    if n(c, "select count(*) from project p where next_number <= (select coalesce(max(number),0) from task where project_id=p.id)") > 0 { v.push("next_number <= max(number)"); }
    if n(c, "select count(*) from (select 1 from lane group by project_id, sort_order having count(*)>1)") > 0 { v.push("dup lane sort_order"); }
    v
}

fn prop(runs: u64, seed0: u64) {
    let seed = tmp("seed.db");
    {
        let s = ProjectStore::open(seed.display().to_string()).unwrap();
        let c = sconn(&seed);
        ensure_sync(&c);
        s.import_json(std::fs::read_to_string(SAMPLE).unwrap(), ImportMode::Replace).unwrap();
        c.execute_batch("PRAGMA wal_checkpoint(TRUNCATE)").unwrap();
    }
    let mut converged1 = 0;
    let mut converged2 = 0;
    let mut diff_tables: std::collections::BTreeMap<String, u32> = Default::default();
    let mut fails: std::collections::BTreeMap<String, u32> = Default::default();
    let mut inv: std::collections::BTreeMap<&str, u32> = Default::default();
    let mut orphans = 0;
    let t0 = Instant::now();
    for run in seed0..seed0 + runs {
        let mut rng = StdRng::seed_from_u64(run);
        let (pa, pb) = (tmp("pa.db"), tmp("pb.db"));
        std::fs::copy(&seed, &pa).unwrap();
        std::fs::copy(&seed, &pb).unwrap();
        let sa = ProjectStore::open(pa.display().to_string()).unwrap();
        let sb = ProjectStore::open(pb.display().to_string()).unwrap();
        let (ca, cb) = (sconn(&pa), sconn(&pb));
        cb.execute("UPDATE sync_self SET device = lower(hex(randomblob(8)))", []).unwrap();
        let ops = rng.gen_range(10..60);
        for _ in 0..ops {
            let side = rng.gen_bool(0.5);
            random_op(if side { &sa } else { &sb }, &mut rng);
            std::thread::sleep(std::time::Duration::from_millis(2)); // history key is (task, at-ms, field)
        }
        let mut stats = vec![];
        for round in 0..2 {
            let ab = changes_since(&ca, &vector(&cb));
            let ba = changes_since(&cb, &vector(&ca));
            stats.push(apply(&cb, &ab).unwrap());
            stats.push(apply(&ca, &ba).unwrap());
            let same = dump(&ca) == dump(&cb);
            if round == 0 && same { converged1 += 1; }
            if round == 1 {
                if same { converged2 += 1; } else {
                    let (da, db) = (dump(&ca), dump(&cb));
                    let mut tabs = std::collections::BTreeSet::new();
                    for l in da.iter().filter(|l| !db.contains(l)).chain(db.iter().filter(|l| !da.contains(l))) {
                        tabs.insert(l.split(':').next().unwrap().to_string());
                    }
                    for t in tabs { *diff_tables.entry(t).or_default() += 1; }
                    if std::env::var("SHOWDIFF").is_ok() {
                        println!("--- run {run} diff");
                        for l in da.iter().filter(|l| !db.contains(l)).take(4) { println!("A only {}", &l[..l.len().min(200)]); }
                        for l in db.iter().filter(|l| !da.contains(l)).take(4) { println!("B only {}", &l[..l.len().min(200)]); }
                    }
                }
            }
        }
        for s in &stats {
            orphans += s.orphans_removed;
            for f in &s.failed {
                if std::env::var("SHOWFAIL").is_ok() { println!("run {run}: {f}"); }
                // strip ids
                let k = f.split(": ").nth(1).unwrap_or(f).to_string();
                *fails.entry(k).or_default() += 1;
            }
        }
        for i in invariants(&ca) { *inv.entry(i).or_default() += 1; }
        drop((sa, sb, ca, cb));
    }
    println!("runs {runs} (seeds {seed0}..) in {:?}", t0.elapsed());
    println!("converged after 1 exchange: {converged1}; after 2: {converged2}; not converged: {}", runs as usize - converged2);
    println!("diff tables (of non-converged): {diff_tables:?}");
    println!("apply failures by message: {fails:#?}");
    println!("orphan rows fixed up (dangling FK): {orphans}");
    println!("invariant violations in converged-or-not A after exchange (runs affected): {inv:#?}");
}

fn nop() -> CoreError {
    CoreError::Storage { message: "skip".into() }
}
