use super::*;
use crate::store::ProjectStore;

#[test]
fn synced_old_store_upgrades_claims_and_links_without_losing_data() {
    let conn = Connection::open_in_memory().unwrap();
    migrate(&conn, &MIGRATIONS[..8]).unwrap();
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
    crate::sync::enable(&conn, "old-device").unwrap();
    crate::sync::before_migrations(&conn, MIGRATIONS.len()).unwrap();
    rename_item_link_source(&conn).unwrap();
    migrate(&conn, MIGRATIONS).unwrap();
    crate::sync::after_migrations(&conn).unwrap();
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

fn rebuild_lane(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        "CREATE TABLE lane_new (
                 id TEXT PRIMARY KEY,
                 project_id TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
                 name TEXT NOT NULL,
                 status TEXT NOT NULL CHECK (status IN ('backlog', 'todo', 'doing', 'done')),
                 sort_order INTEGER NOT NULL
             );
             INSERT INTO lane_new SELECT id, project_id, name, status, sort_order FROM lane;
             DROP TABLE lane;
             ALTER TABLE lane_new RENAME TO lane;",
    )?;
    Ok(())
}

fn orphan_tasks(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch("DELETE FROM lane;")?;
    Ok(())
}

/// A store at the current schema holding one project with its lanes and one task.
fn seeded_store() -> (std::path::PathBuf, Connection) {
    let dir = std::env::temp_dir().join(format!("openboard-db-{}", new_id()));
    let path = dir.join("store.sqlite");
    {
        let store = ProjectStore::open(path.to_string_lossy().into_owned()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        let lane = store.lanes(project.id).unwrap().remove(0);
        store.create_task(lane.id, "Draft".into(), true).unwrap();
    }
    (path.clone(), Connection::open(path).unwrap())
}

fn count(conn: &Connection, table: &str) -> i64 {
    conn.query_row(&format!("SELECT count(*) FROM {table}"), [], |row| row.get(0)).unwrap()
}

fn with(extra: Migration) -> Vec<Migration> {
    let mut all = MIGRATIONS.to_vec();
    all.push(extra);
    all
}

#[test]
fn rebuilding_a_parent_table_keeps_its_children() {
    let (_, conn) = seeded_store();
    migrate(&conn, &with(rebuild_lane)).unwrap();
    assert_eq!(count(&conn, "task"), 1);
    assert_eq!(count(&conn, "lane"), 4);
    let version: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0)).unwrap();
    assert_eq!(version, MIGRATIONS.len() as i64 + 1);
}

#[test]
fn a_migration_leaving_dangling_rows_is_refused() {
    let (_, conn) = seeded_store();
    assert!(migrate(&conn, &with(orphan_tasks)).is_err());
    let version: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0)).unwrap();
    assert_eq!(version, MIGRATIONS.len() as i64);
    assert_eq!((count(&conn, "task"), count(&conn, "lane")), (1, 4));
    let foreign_keys: i64 = conn.query_row("PRAGMA foreign_keys", [], |row| row.get(0)).unwrap();
    assert_eq!(foreign_keys, 1);
}

#[test]
fn rows_that_already_dangled_do_not_block_a_migration() {
    let (_, conn) = seeded_store();
    conn.pragma_update(None, "foreign_keys", false).unwrap();
    conn.execute("INSERT INTO task_label (task_id, label_id) SELECT id, 'missing' FROM task", []).unwrap();
    migrate(&conn, &with(rebuild_lane)).unwrap();
    assert_eq!(count(&conn, "task_label"), 1);
}

#[test]
fn a_copy_is_written_before_migrating() {
    let (path, conn) = seeded_store();
    migrate(&conn, &with(rebuild_lane)).unwrap();
    let copy = format!("{}.before-schema-{}.sqlite", path.display(), MIGRATIONS.len() + 1);
    let old = Connection::open(copy).unwrap();
    assert_eq!(count(&old, "task"), 1);
}
