use super::*;
use crate::store::ProjectStore;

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
