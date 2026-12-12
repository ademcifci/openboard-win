#[cfg(not(all(target_family = "wasm", target_os = "unknown")))]
use std::time::{SystemTime, UNIX_EPOCH};
#[cfg(all(target_family = "wasm", target_os = "unknown"))]
use web_time::{SystemTime, UNIX_EPOCH};

use rusqlite::{Connection, OptionalExtension, Row, params};

use crate::error::CoreError;
use crate::model::{
    AgentSession, Cycle, DEFAULT_PROJECT_ICON, ItemLink, Lane, LinkDirection, LinkKind, LinkView, Module,
    PROJECT_COLORS, Pin, PinKind, Project, TaskChange, TaskItem, TaskLabel, TaskStatus, suggested_key,
};

pub(crate) type Migration = fn(&Connection) -> Result<(), CoreError>;

const MIGRATIONS: &[Migration] = &[
    create_projects_and_tasks,
    add_lanes,
    add_keys_numbers_and_labels,
    add_kinds_cycles_and_modules,
    add_project_themes,
    add_pins,
    add_task_history,
    add_task_archive,
    add_task_agent,
    add_task_agent_claim,
];

pub(crate) const DEFAULT_LANES: [(&str, TaskStatus); 4] = [
    ("Backlog", TaskStatus::Backlog),
    ("To Do", TaskStatus::Todo),
    ("In Progress", TaskStatus::Doing),
    ("Done", TaskStatus::Done),
];

const PROJECT_COLUMNS: &str = "id, name, notes, archived, sort_order, created_at, key, icon, color, theme_colors, theme_mode, theme_intensity, theme_grain";
const LABEL_COLUMNS: &str = "id, project_id, name, color, sort_order";
const CYCLE_COLUMNS: &str = "id, project_id, name, start_date, end_date, sort_order";
const MODULE_COLUMNS: &str = "id, project_id, name, description, sort_order";
const LANE_COLUMNS: &str = "id, project_id, name, status, sort_order";
const TASK_COLUMNS: &str = "t.id, t.project_id, t.lane_id, t.title, t.notes, t.status, t.priority, t.due_date, \
     t.sort_order, t.created_at, t.completed_at, t.number, \
     (SELECT group_concat(tl.label_id, ',') FROM task_label tl WHERE tl.task_id = t.id), \
     t.kind, t.cycle_id, t.module_id, t.archived_at, t.agent, t.agent_session, t.agent_claim";

pub(crate) fn prepare(conn: &Connection) -> Result<(), CoreError> {
    // The app and the `openboard` command can write at once; wait for the other instead of failing.
    // A 512 KB page cache instead of SQLite's 2 MB: a store is small, and the system's file cache
    // holds the rest.
    conn.execute_batch(
        "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000; PRAGMA cache_size = -512;",
    )?;
    crate::sync::before_migrations(conn, MIGRATIONS.len())?;
    let migrated = migrate(conn, MIGRATIONS).and_then(|()| ensure_item_links(conn));
    crate::sync::after_migrations(conn)?;
    migrated
}

pub(crate) fn migrate(conn: &Connection, migrations: &[Migration]) -> Result<(), CoreError> {
    let applied: i64 = conn.query_row("PRAGMA user_version", [], |row| row.get(0))?;
    let applied = usize::try_from(applied).unwrap_or(usize::MAX);
    if applied > migrations.len() {
        return Err(CoreError::Storage {
            message: format!("The data file was written by a newer OpenBoard (schema {applied})."),
        });
    }
    if applied == migrations.len() {
        return Ok(());
    }
    // A bad migration is hard to undo, so keep a copy to go back to. An empty path is an in-memory or
    // temporary database, which has nothing to keep.
    // Not in the browser: no `std::fs` there and the always-on peer holds the board.
    #[cfg(not(all(target_family = "wasm", target_os = "unknown")))]
    if applied > 0
        && let Some(path) = conn.path().filter(|path| !path.is_empty())
    {
        let copy = format!("{path}.before-schema-{}.sqlite", applied + 1);
        match std::fs::remove_file(&copy) {
            Err(error) if error.kind() != std::io::ErrorKind::NotFound => return Err(error.into()),
            _ => {}
        }
        conn.execute(&format!("VACUUM INTO '{}'", copy.replace('\'', "''")), [])?;
    }
    // Off, so rebuilding a parent table (drop + rename) cannot cascade-delete its children. The check below
    // catches any dangling reference instead. The pragma is a no-op inside a transaction, so set it out here.
    conn.pragma_update(None, "foreign_keys", false)?;
    let result = run_migrations(conn, migrations, applied);
    conn.pragma_update(None, "foreign_keys", true)?;
    result
}

fn run_migrations(conn: &Connection, migrations: &[Migration], applied: usize) -> Result<(), CoreError> {
    let dangling = |conn: &Connection| -> Result<usize, CoreError> {
        Ok(conn.prepare("PRAGMA foreign_key_check")?.query_map([], |_| Ok(()))?.count())
    };
    // Rows already dangling before we start must not block the store from ever opening.
    // shortcut: compares counts, not rows; a migration that fixes one old dangling row and breaks another passes. Compare the row sets if that ever matters.
    let baseline = dangling(conn)?;
    for (index, migrate) in migrations.iter().enumerate().skip(applied) {
        let transaction = conn.unchecked_transaction()?;
        migrate(&transaction)?;
        if dangling(&transaction)? > baseline {
            return Err(CoreError::Storage {
                message: format!(
                    "Schema {} left rows pointing at missing rows; the data file was not changed.",
                    index + 1
                ),
            });
        }
        transaction.pragma_update(None, "user_version", index as i64 + 1)?;
        transaction.commit()?;
    }
    Ok(())
}

/// Links take no schema number, so upstream's own migrations still apply on top of this store.
fn ensure_item_links(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE IF NOT EXISTS item_link (
            id           TEXT PRIMARY KEY,
            kind         TEXT NOT NULL CHECK (kind IN ('blocks', 'relates', 'evidence')),
            source_id    TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
            target_item  TEXT REFERENCES task(id) ON DELETE CASCADE,
            target_ref   TEXT,
            created_at   INTEGER NOT NULL,
            CHECK ((target_item IS NOT NULL) + (target_ref IS NOT NULL) = 1),
            CHECK ((kind = 'evidence') = (target_ref IS NOT NULL)),
            CHECK (target_item IS NULL OR target_item <> source_id)
        );
        CREATE UNIQUE INDEX IF NOT EXISTS item_link_unique ON item_link (source_id, kind, coalesce(target_item, target_ref));
        CREATE INDEX IF NOT EXISTS item_link_by_target ON item_link (target_item);
        ",
    )?;
    Ok(())
}

fn create_projects_and_tasks(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE project (
            id          TEXT PRIMARY KEY,
            name        TEXT NOT NULL,
            notes       TEXT NOT NULL DEFAULT '',
            archived    INTEGER NOT NULL DEFAULT 0,
            sort_order  INTEGER NOT NULL,
            created_at  INTEGER NOT NULL
        );
        CREATE TABLE task (
            id            TEXT PRIMARY KEY,
            project_id    TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            title         TEXT NOT NULL,
            notes         TEXT NOT NULL DEFAULT '',
            status        TEXT NOT NULL CHECK (status IN ('todo', 'doing', 'done')),
            priority      TEXT NOT NULL CHECK (priority IN ('low', 'normal', 'high')),
            due_date      TEXT,
            sort_order    INTEGER NOT NULL,
            created_at    INTEGER NOT NULL,
            completed_at  INTEGER
        );
        CREATE INDEX task_by_project ON task (project_id, sort_order);
        CREATE INDEX task_by_due_date ON task (due_date) WHERE status != 'done';
        ",
    )?;
    Ok(())
}

/// SQLite cannot change a CHECK constraint in place, so the task table is rebuilt with `lane_id`.
fn add_lanes(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE lane (
            id          TEXT PRIMARY KEY,
            project_id  TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            name        TEXT NOT NULL,
            status      TEXT NOT NULL CHECK (status IN ('backlog', 'todo', 'doing', 'done')),
            sort_order  INTEGER NOT NULL
        );
        CREATE INDEX lane_by_project ON lane (project_id, sort_order);
        ",
    )?;
    let project_ids: Vec<String> =
        conn.prepare("SELECT id FROM project")?.query_map([], |row| row.get(0))?.collect::<Result<_, _>>()?;
    for project_id in project_ids {
        insert_default_lanes(conn, &project_id)?;
    }
    conn.execute_batch(
        r"
        CREATE TABLE task_with_lane (
            id            TEXT PRIMARY KEY,
            project_id    TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            lane_id       TEXT NOT NULL REFERENCES lane(id) ON DELETE CASCADE,
            title         TEXT NOT NULL,
            notes         TEXT NOT NULL DEFAULT '',
            status        TEXT NOT NULL CHECK (status IN ('backlog', 'todo', 'doing', 'done')),
            priority      TEXT NOT NULL CHECK (priority IN ('low', 'normal', 'high')),
            due_date      TEXT,
            sort_order    INTEGER NOT NULL,
            created_at    INTEGER NOT NULL,
            completed_at  INTEGER
        );
        INSERT INTO task_with_lane
            SELECT t.id, t.project_id,
                   (SELECT l.id FROM lane l
                     WHERE l.project_id = t.project_id AND l.status = t.status
                     ORDER BY l.sort_order LIMIT 1),
                   t.title, t.notes, t.status, t.priority, t.due_date, t.sort_order, t.created_at, t.completed_at
              FROM task t;
        DROP TABLE task;
        ALTER TABLE task_with_lane RENAME TO task;
        CREATE INDEX task_by_lane ON task (lane_id, sort_order);
        CREATE INDEX task_by_due_date ON task (due_date) WHERE status != 'done';
        ",
    )?;
    Ok(())
}

/// Adds project keys, icons, colors, per-project task numbers, labels, and the five
/// priorities. The task table is rebuilt once more, this time without CHECK constraints on enums:
/// Rust already rejects unknown values, and future enum cases then need no table rebuild.
fn add_keys_numbers_and_labels(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        ALTER TABLE project ADD COLUMN key TEXT NOT NULL DEFAULT '';
        ALTER TABLE project ADD COLUMN icon TEXT NOT NULL DEFAULT '';
        ALTER TABLE project ADD COLUMN color TEXT NOT NULL DEFAULT '';
        ALTER TABLE project ADD COLUMN next_number INTEGER NOT NULL DEFAULT 1;
        CREATE TABLE label (
            id          TEXT PRIMARY KEY,
            project_id  TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            name        TEXT NOT NULL,
            color       TEXT NOT NULL,
            sort_order  INTEGER NOT NULL
        );
        CREATE INDEX label_by_project ON label (project_id, sort_order);
        CREATE TABLE task_numbered (
            id            TEXT PRIMARY KEY,
            project_id    TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            lane_id       TEXT NOT NULL REFERENCES lane(id) ON DELETE CASCADE,
            number        INTEGER NOT NULL DEFAULT 0,
            title         TEXT NOT NULL,
            notes         TEXT NOT NULL DEFAULT '',
            status        TEXT NOT NULL,
            priority      TEXT NOT NULL,
            due_date      TEXT,
            sort_order    INTEGER NOT NULL,
            created_at    INTEGER NOT NULL,
            completed_at  INTEGER
        );
        INSERT INTO task_numbered
            SELECT id, project_id, lane_id, 0, title, notes, status,
                   CASE priority WHEN 'normal' THEN 'none' ELSE priority END,
                   due_date, sort_order, created_at, completed_at
              FROM task;
        DROP TABLE task;
        ALTER TABLE task_numbered RENAME TO task;
        CREATE INDEX task_by_lane ON task (lane_id, sort_order);
        CREATE INDEX task_by_due_date ON task (due_date) WHERE status != 'done';
        CREATE TABLE task_label (
            task_id   TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
            label_id  TEXT NOT NULL REFERENCES label(id) ON DELETE CASCADE,
            PRIMARY KEY (task_id, label_id)
        );
        CREATE INDEX task_label_by_label ON task_label (label_id);
        ",
    )?;
    let projects: Vec<(String, String)> = conn
        .prepare("SELECT id, name FROM project ORDER BY sort_order, created_at")?
        .query_map([], |row| Ok((row.get(0)?, row.get(1)?)))?
        .collect::<Result<_, _>>()?;
    for (index, (id, name)) in projects.iter().enumerate() {
        let key = unique_key(conn, &suggested_key(name), id)?;
        conn.execute(
            "UPDATE project SET key = ?2, icon = ?3, color = ?4 WHERE id = ?1",
            params![id, key, DEFAULT_PROJECT_ICON, PROJECT_COLORS[index % PROJECT_COLORS.len()]],
        )?;
        conn.execute(
            "UPDATE task SET number = (
                 SELECT COUNT(*) FROM task earlier
                  WHERE earlier.project_id = task.project_id
                    AND (earlier.created_at, earlier.sort_order, earlier.id) <= (task.created_at, task.sort_order, task.id))
             WHERE project_id = ?1",
            [id],
        )?;
        sync_next_number(conn, id)?;
    }
    Ok(())
}

fn add_kinds_cycles_and_modules(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE cycle (
            id          TEXT PRIMARY KEY,
            project_id  TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            name        TEXT NOT NULL,
            start_date  TEXT NOT NULL,
            end_date    TEXT NOT NULL,
            sort_order  INTEGER NOT NULL
        );
        CREATE INDEX cycle_by_project ON cycle (project_id, start_date);
        CREATE TABLE module (
            id           TEXT PRIMARY KEY,
            project_id   TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            name         TEXT NOT NULL,
            description  TEXT NOT NULL DEFAULT '',
            sort_order   INTEGER NOT NULL
        );
        CREATE INDEX module_by_project ON module (project_id, sort_order);
        ALTER TABLE task ADD COLUMN kind TEXT NOT NULL DEFAULT 'task';
        ALTER TABLE task ADD COLUMN cycle_id TEXT REFERENCES cycle(id) ON DELETE SET NULL;
        ALTER TABLE task ADD COLUMN module_id TEXT REFERENCES module(id) ON DELETE SET NULL;
        ",
    )?;
    Ok(())
}

/// Adds the window theme of a project: gradient colors (comma separated), light or dark mode,
/// intensity, and grain.
fn add_project_themes(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        ALTER TABLE project ADD COLUMN theme_colors TEXT NOT NULL DEFAULT '';
        ALTER TABLE project ADD COLUMN theme_mode TEXT NOT NULL DEFAULT 'auto';
        ALTER TABLE project ADD COLUMN theme_intensity INTEGER NOT NULL DEFAULT 50;
        ALTER TABLE project ADD COLUMN theme_grain INTEGER NOT NULL DEFAULT 0;
        ",
    )?;
    Ok(())
}

/// Archived tasks leave the board but stay in the store, ready to restore.
fn add_task_archive(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch("ALTER TABLE task ADD COLUMN archived_at INTEGER;")?;
    Ok(())
}

/// The agent that holds a task, and what it's doing with it.
fn add_task_agent(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        ALTER TABLE task ADD COLUMN agent TEXT NOT NULL DEFAULT '';
        ALTER TABLE task ADD COLUMN agent_session TEXT NOT NULL DEFAULT '';
        ",
    )?;
    Ok(())
}

/// The key of the claim that holds a task, so two sessions of one agent don't share a claim.
fn add_task_agent_claim(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch("ALTER TABLE task ADD COLUMN agent_claim TEXT NOT NULL DEFAULT '';")?;
    Ok(())
}

/// Each task keeps a list of its changes.
fn add_task_history(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE task_change (
            seq        INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id    TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
            at         INTEGER NOT NULL,
            field      TEXT NOT NULL,
            old_value  TEXT NOT NULL DEFAULT '',
            new_value  TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX task_change_by_task ON task_change (task_id, at);
        ",
    )?;
    Ok(())
}

pub(crate) fn record_change(conn: &Connection, change: &TaskChange) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO task_change (task_id, at, field, old_value, new_value) VALUES (?1, ?2, ?3, ?4, ?5)",
    )?
    .execute(params![change.task_id, change.at, change.field, change.old_value, change.new_value])?;
    Ok(())
}

/// The task's most recent change: its row number, time, field, and old value.
pub(crate) fn latest_change(conn: &Connection, task_id: &str) -> Result<Option<(i64, i64, String, String)>, CoreError> {
    let mut statement = conn.prepare_cached(
        "SELECT seq, at, field, old_value FROM task_change WHERE task_id = ?1 ORDER BY at DESC, seq DESC LIMIT 1",
    )?;
    let mut rows = statement.query([task_id])?;
    Ok(match rows.next()? {
        Some(row) => Some((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?)),
        None => None,
    })
}

/// Gives an existing change a new value and time.
pub(crate) fn extend_change(conn: &Connection, seq: i64, new_value: &str, at: i64) -> Result<(), CoreError> {
    conn.prepare_cached("UPDATE task_change SET new_value = ?2, at = ?3 WHERE seq = ?1")?
        .execute(params![seq, new_value, at])?;
    Ok(())
}

pub(crate) fn delete_change(conn: &Connection, seq: i64) -> Result<(), CoreError> {
    conn.prepare_cached("DELETE FROM task_change WHERE seq = ?1")?.execute([seq])?;
    Ok(())
}

/// A task's changes, newest first; `None` gives every task's, oldest first, for export.
pub(crate) fn task_changes(conn: &Connection, task_id: Option<&str>) -> Result<Vec<TaskChange>, CoreError> {
    let order = if task_id.is_some() { "DESC" } else { "ASC" };
    let sql = format!(
        "SELECT task_id, at, field, old_value, new_value FROM task_change
         WHERE ?1 IS NULL OR task_id = ?1 ORDER BY at {order}, seq {order}"
    );
    let changes = conn
        .prepare_cached(&sql)?
        .query_map([task_id], |row| {
            Ok(TaskChange {
                task_id: row.get(0)?,
                at: row.get(1)?,
                field: row.get(2)?,
                old_value: row.get(3)?,
                new_value: row.get(4)?,
            })
        })?
        .collect::<Result<_, _>>()?;
    Ok(changes)
}

/// Sidebar pins. One column per kind of item, so deleting the item deletes its pin.
fn add_pins(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE pin (
            id          TEXT PRIMARY KEY,
            project_id  TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            task_id     TEXT REFERENCES task(id) ON DELETE CASCADE,
            cycle_id    TEXT REFERENCES cycle(id) ON DELETE CASCADE,
            module_id   TEXT REFERENCES module(id) ON DELETE CASCADE,
            sort_order  INTEGER NOT NULL,
            CHECK ((task_id IS NOT NULL) + (cycle_id IS NOT NULL) + (module_id IS NOT NULL) = 1)
        );
        CREATE UNIQUE INDEX pin_by_item ON pin (coalesce(task_id, cycle_id, module_id));
        CREATE INDEX pin_by_project ON pin (project_id, sort_order);
        ",
    )?;
    Ok(())
}

const PIN_COLUMNS: &str = "id, project_id, task_id, cycle_id, module_id, sort_order";

fn pin_from_row(row: &Row<'_>) -> rusqlite::Result<Pin> {
    let task: Option<String> = row.get(2)?;
    let cycle: Option<String> = row.get(3)?;
    let module: Option<String> = row.get(4)?;
    let (kind, item_id) = match (task, cycle, module) {
        (Some(id), _, _) => (PinKind::Task, id),
        (_, Some(id), _) => (PinKind::Cycle, id),
        (_, _, Some(id)) => (PinKind::Module, id),
        _ => (PinKind::Task, String::new()),
    };
    Ok(Pin { id: row.get(0)?, project_id: row.get(1)?, kind, item_id, sort_order: row.get(5)? })
}

pub(crate) fn pins(conn: &Connection, project_id: Option<&str>) -> Result<Vec<Pin>, CoreError> {
    let sql = format!(
        "SELECT {PIN_COLUMNS} FROM pin WHERE ?1 IS NULL OR project_id = ?1 ORDER BY project_id, sort_order, id"
    );
    let pins = conn.prepare_cached(&sql)?.query_map([project_id], pin_from_row)?.collect::<Result<_, _>>()?;
    Ok(pins)
}

pub(crate) fn pin_for_item(conn: &Connection, kind: PinKind, item_id: &str) -> Result<Option<Pin>, CoreError> {
    let column = pin_column(kind);
    let sql = format!("SELECT {PIN_COLUMNS} FROM pin WHERE {column} = ?1");
    Ok(conn.query_row(&sql, [item_id], pin_from_row).optional()?)
}

pub(crate) fn upsert_pin(conn: &Connection, pin: &Pin) -> Result<(), CoreError> {
    let id = |kind: PinKind| (pin.kind == kind).then_some(pin.item_id.as_str());
    conn.prepare_cached(
        "INSERT INTO pin (id, project_id, task_id, cycle_id, module_id, sort_order) VALUES (?1, ?2, ?3, ?4, ?5, ?6)
         ON CONFLICT (id) DO UPDATE SET
            project_id = excluded.project_id, task_id = excluded.task_id, cycle_id = excluded.cycle_id,
            module_id = excluded.module_id, sort_order = excluded.sort_order",
    )?
    .execute(params![
        pin.id,
        pin.project_id,
        id(PinKind::Task),
        id(PinKind::Cycle),
        id(PinKind::Module),
        pin.sort_order
    ])?;
    Ok(())
}

pub(crate) fn delete_pin_for_item(conn: &Connection, kind: PinKind, item_id: &str) -> Result<usize, CoreError> {
    let column = pin_column(kind);
    Ok(conn.execute(&format!("DELETE FROM pin WHERE {column} = ?1"), [item_id])?)
}

pub(crate) fn set_pin_order(conn: &Connection, ordered_ids: &[String]) -> Result<(), CoreError> {
    let mut statement = conn.prepare_cached("UPDATE pin SET sort_order = ?2 WHERE id = ?1")?;
    for (order, id) in ordered_ids.iter().enumerate() {
        statement.execute(params![id, order as i64])?;
    }
    Ok(())
}

/// The project a task, cycle, or module belongs to.
pub(crate) fn project_of_item(conn: &Connection, kind: PinKind, item_id: &str) -> Result<String, CoreError> {
    Ok(match kind {
        PinKind::Task => task(conn, item_id)?.project_id,
        PinKind::Cycle => cycle(conn, item_id)?.project_id,
        PinKind::Module => module(conn, item_id)?.project_id,
    })
}

fn pin_column(kind: PinKind) -> &'static str {
    match kind {
        PinKind::Task => "task_id",
        PinKind::Cycle => "cycle_id",
        PinKind::Module => "module_id",
    }
}

pub(crate) fn now_millis() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_millis() as i64).unwrap_or_default()
}

pub(crate) fn new_id() -> String {
    uuid::Uuid::new_v4().to_string()
}

fn split_colors(joined: &str) -> Vec<String> {
    joined.split(',').filter(|color| !color.is_empty()).map(str::to_string).collect()
}

fn project_from_row(row: &Row) -> rusqlite::Result<Project> {
    Ok(Project {
        id: row.get(0)?,
        name: row.get(1)?,
        notes: row.get(2)?,
        archived: row.get(3)?,
        sort_order: row.get(4)?,
        created_at: row.get(5)?,
        key: row.get(6)?,
        icon: row.get(7)?,
        color: row.get(8)?,
        theme_colors: split_colors(&row.get::<_, String>(9)?),
        theme_mode: row.get(10)?,
        theme_intensity: row.get(11)?,
        theme_grain: row.get(12)?,
    })
}

fn label_from_row(row: &Row) -> rusqlite::Result<TaskLabel> {
    Ok(TaskLabel {
        id: row.get(0)?,
        project_id: row.get(1)?,
        name: row.get(2)?,
        color: row.get(3)?,
        sort_order: row.get(4)?,
    })
}

fn lane_from_row(row: &Row) -> rusqlite::Result<Lane> {
    Ok(Lane {
        id: row.get(0)?,
        project_id: row.get(1)?,
        name: row.get(2)?,
        status: row.get(3)?,
        sort_order: row.get(4)?,
    })
}

fn task_from_row(row: &Row) -> rusqlite::Result<TaskItem> {
    Ok(TaskItem {
        id: row.get(0)?,
        project_id: row.get(1)?,
        lane_id: row.get(2)?,
        title: row.get(3)?,
        notes: row.get(4)?,
        status: row.get(5)?,
        priority: row.get(6)?,
        due_date: row.get(7)?,
        sort_order: row.get(8)?,
        created_at: row.get(9)?,
        completed_at: row.get(10)?,
        number: row.get(11)?,
        label_ids: row
            .get::<_, Option<String>>(12)?
            .map(|joined| {
                let mut ids: Vec<String> = joined.split(',').map(str::to_string).collect();
                ids.sort();
                ids
            })
            .unwrap_or_default(),
        kind: row.get(13)?,
        cycle_id: row.get(14)?,
        module_id: row.get(15)?,
        archived_at: row.get(16)?,
        agent: row.get(17)?,
        agent_session: row.get(18)?,
        agent_claim: row.get(19)?,
    })
}

fn cycle_from_row(row: &Row) -> rusqlite::Result<Cycle> {
    Ok(Cycle {
        id: row.get(0)?,
        project_id: row.get(1)?,
        name: row.get(2)?,
        start_date: row.get(3)?,
        end_date: row.get(4)?,
        sort_order: row.get(5)?,
    })
}

fn module_from_row(row: &Row) -> rusqlite::Result<Module> {
    Ok(Module {
        id: row.get(0)?,
        project_id: row.get(1)?,
        name: row.get(2)?,
        description: row.get(3)?,
        sort_order: row.get(4)?,
    })
}

pub(crate) fn cycles(conn: &Connection, project_id: Option<&str>) -> Result<Vec<Cycle>, CoreError> {
    let sql = format!(
        "SELECT {CYCLE_COLUMNS} FROM cycle WHERE ?1 IS NULL OR project_id = ?1 ORDER BY project_id, start_date, sort_order"
    );
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], cycle_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn cycle(conn: &Connection, id: &str) -> Result<Cycle, CoreError> {
    let sql = format!("SELECT {CYCLE_COLUMNS} FROM cycle WHERE id = ?1");
    conn.query_row(&sql, [id], cycle_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn upsert_cycle(conn: &Connection, cycle: &Cycle) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO cycle (id, project_id, name, start_date, end_date, sort_order) VALUES (?1, ?2, ?3, ?4, ?5, ?6)
         ON CONFLICT (id) DO UPDATE SET
             project_id = excluded.project_id, name = excluded.name, start_date = excluded.start_date,
             end_date = excluded.end_date, sort_order = excluded.sort_order",
    )?
    .execute(params![
        cycle.id,
        cycle.project_id,
        cycle.name,
        cycle.start_date,
        cycle.end_date,
        cycle.sort_order
    ])?;
    Ok(())
}

pub(crate) fn modules(conn: &Connection, project_id: Option<&str>) -> Result<Vec<Module>, CoreError> {
    let sql = format!(
        "SELECT {MODULE_COLUMNS} FROM module WHERE ?1 IS NULL OR project_id = ?1 ORDER BY project_id, sort_order, name"
    );
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], module_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn module(conn: &Connection, id: &str) -> Result<Module, CoreError> {
    let sql = format!("SELECT {MODULE_COLUMNS} FROM module WHERE id = ?1");
    conn.query_row(&sql, [id], module_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn upsert_module(conn: &Connection, module: &Module) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO module (id, project_id, name, description, sort_order) VALUES (?1, ?2, ?3, ?4, ?5)
         ON CONFLICT (id) DO UPDATE SET
             project_id = excluded.project_id, name = excluded.name,
             description = excluded.description, sort_order = excluded.sort_order",
    )?
    .execute(params![module.id, module.project_id, module.name, module.description, module.sort_order])?;
    Ok(())
}

pub(crate) fn next_order(conn: &Connection, table: &str, project_id: &str) -> Result<i64, CoreError> {
    let sql = format!("SELECT COALESCE(MAX(sort_order), 0) + 1 FROM {table} WHERE project_id = ?1");
    Ok(conn.query_row(&sql, [project_id], |row| row.get(0))?)
}

pub(crate) fn projects(conn: &Connection, include_archived: bool) -> Result<Vec<Project>, CoreError> {
    let sql = format!("SELECT {PROJECT_COLUMNS} FROM project WHERE archived = 0 OR ?1 ORDER BY sort_order, created_at");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([include_archived], project_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn project(conn: &Connection, id: &str) -> Result<Project, CoreError> {
    let sql = format!("SELECT {PROJECT_COLUMNS} FROM project WHERE id = ?1");
    conn.query_row(&sql, [id], project_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn project_exists(conn: &Connection, id: &str) -> Result<bool, CoreError> {
    Ok(conn.query_row("SELECT 1 FROM project WHERE id = ?1", [id], |_| Ok(())).optional()?.is_some())
}

pub(crate) fn next_project_order(conn: &Connection) -> Result<i64, CoreError> {
    Ok(conn.query_row("SELECT COALESCE(MAX(sort_order), 0) + 1 FROM project", [], |row| row.get(0))?)
}

pub(crate) fn upsert_project(conn: &Connection, project: &Project) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO project (id, name, notes, archived, sort_order, created_at, key, icon, color,
                              theme_colors, theme_mode, theme_intensity, theme_grain)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13)
         ON CONFLICT (id) DO UPDATE SET
             name = excluded.name, notes = excluded.notes, archived = excluded.archived,
             sort_order = excluded.sort_order, created_at = excluded.created_at,
             key = excluded.key, icon = excluded.icon, color = excluded.color,
             theme_colors = excluded.theme_colors, theme_mode = excluded.theme_mode,
             theme_intensity = excluded.theme_intensity,
             theme_grain = excluded.theme_grain",
    )?
    .execute(params![
        project.id,
        project.name,
        project.notes,
        project.archived,
        project.sort_order,
        project.created_at,
        project.key,
        project.icon,
        project.color,
        project.theme_colors.join(","),
        project.theme_mode,
        project.theme_intensity,
        project.theme_grain
    ])?;
    Ok(())
}

pub(crate) fn project_count(conn: &Connection) -> Result<usize, CoreError> {
    Ok(conn.query_row("SELECT COUNT(*) FROM project", [], |row| row.get::<_, i64>(0))? as usize)
}

/// `base`, or `base` with a number when another project already uses it.
pub(crate) fn unique_key(conn: &Connection, base: &str, project_id: &str) -> Result<String, CoreError> {
    if !key_is_taken(conn, base, project_id)? {
        return Ok(base.to_string());
    }
    for suffix in 2.. {
        let digits = suffix.to_string();
        let candidate = format!("{}{digits}", &base[..base.len().min(5 - digits.len())]);
        if !key_is_taken(conn, &candidate, project_id)? {
            return Ok(candidate);
        }
    }
    unreachable!("an unused key always exists")
}

pub(crate) fn key_is_taken(conn: &Connection, key: &str, project_id: &str) -> Result<bool, CoreError> {
    Ok(conn
        .query_row("SELECT 1 FROM project WHERE key = ?1 AND id != ?2", params![key, project_id], |_| Ok(()))
        .optional()?
        .is_some())
}

/// Hands out the project's next task number and advances the counter.
pub(crate) fn take_task_number(conn: &Connection, project_id: &str) -> Result<i64, CoreError> {
    let number: i64 =
        conn.query_row("SELECT next_number FROM project WHERE id = ?1", [project_id], |row| row.get(0))?;
    conn.execute("UPDATE project SET next_number = ?2 WHERE id = ?1", params![project_id, number + 1])?;
    Ok(number)
}

/// Keeps the counter above every number in use, for example after an import.
pub(crate) fn sync_next_number(conn: &Connection, project_id: &str) -> Result<(), CoreError> {
    conn.execute(
        "UPDATE project SET next_number = MAX(next_number,
             (SELECT COALESCE(MAX(number), 0) + 1 FROM task WHERE project_id = ?1))
         WHERE id = ?1",
        [project_id],
    )?;
    Ok(())
}

pub(crate) fn labels(conn: &Connection, project_id: &str) -> Result<Vec<TaskLabel>, CoreError> {
    let sql = format!("SELECT {LABEL_COLUMNS} FROM label WHERE project_id = ?1 ORDER BY sort_order, name");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], label_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn all_labels(conn: &Connection) -> Result<Vec<TaskLabel>, CoreError> {
    let sql = format!("SELECT {LABEL_COLUMNS} FROM label ORDER BY project_id, sort_order, name");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([], label_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn label(conn: &Connection, id: &str) -> Result<TaskLabel, CoreError> {
    let sql = format!("SELECT {LABEL_COLUMNS} FROM label WHERE id = ?1");
    conn.query_row(&sql, [id], label_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn upsert_label(conn: &Connection, label: &TaskLabel) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO label (id, project_id, name, color, sort_order) VALUES (?1, ?2, ?3, ?4, ?5)
         ON CONFLICT (id) DO UPDATE SET
             project_id = excluded.project_id, name = excluded.name,
             color = excluded.color, sort_order = excluded.sort_order",
    )?
    .execute(params![label.id, label.project_id, label.name, label.color, label.sort_order])?;
    Ok(())
}

pub(crate) fn next_label_order(conn: &Connection, project_id: &str) -> Result<i64, CoreError> {
    Ok(conn.query_row(
        "SELECT COALESCE(MAX(sort_order), 0) + 1 FROM label WHERE project_id = ?1",
        [project_id],
        |row| row.get(0),
    )?)
}

pub(crate) fn set_task_labels(conn: &Connection, task_id: &str, label_ids: &[String]) -> Result<(), CoreError> {
    conn.execute("DELETE FROM task_label WHERE task_id = ?1", [task_id])?;
    let mut statement = conn.prepare_cached("INSERT OR IGNORE INTO task_label (task_id, label_id) VALUES (?1, ?2)")?;
    for label_id in label_ids {
        statement.execute(params![task_id, label_id])?;
    }
    Ok(())
}

pub(crate) fn insert_default_lanes(conn: &Connection, project_id: &str) -> Result<Vec<Lane>, CoreError> {
    let mut lanes = Vec::with_capacity(DEFAULT_LANES.len());
    for (order, (name, status)) in DEFAULT_LANES.into_iter().enumerate() {
        let lane = Lane {
            id: new_id(),
            project_id: project_id.to_string(),
            name: name.to_string(),
            status,
            sort_order: order as i64,
        };
        upsert_lane(conn, &lane)?;
        lanes.push(lane);
    }
    Ok(lanes)
}

pub(crate) fn lanes(conn: &Connection, project_id: &str) -> Result<Vec<Lane>, CoreError> {
    let sql = format!("SELECT {LANE_COLUMNS} FROM lane WHERE project_id = ?1 ORDER BY sort_order");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], lane_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn all_lanes(conn: &Connection) -> Result<Vec<Lane>, CoreError> {
    let sql = format!("SELECT {LANE_COLUMNS} FROM lane ORDER BY project_id, sort_order");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([], lane_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn lane(conn: &Connection, id: &str) -> Result<Lane, CoreError> {
    let sql = format!("SELECT {LANE_COLUMNS} FROM lane WHERE id = ?1");
    conn.query_row(&sql, [id], lane_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn first_lane_with_status(
    conn: &Connection,
    project_id: &str,
    status: TaskStatus,
) -> Result<Option<Lane>, CoreError> {
    let sql =
        format!("SELECT {LANE_COLUMNS} FROM lane WHERE project_id = ?1 AND status = ?2 ORDER BY sort_order LIMIT 1");
    Ok(conn.query_row(&sql, params![project_id, status], lane_from_row).optional()?)
}

pub(crate) fn upsert_lane(conn: &Connection, lane: &Lane) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO lane (id, project_id, name, status, sort_order) VALUES (?1, ?2, ?3, ?4, ?5)
         ON CONFLICT (id) DO UPDATE SET
             project_id = excluded.project_id, name = excluded.name,
             status = excluded.status, sort_order = excluded.sort_order",
    )?
    .execute(params![lane.id, lane.project_id, lane.name, lane.status, lane.sort_order])?;
    Ok(())
}

pub(crate) fn set_project_order(conn: &Connection, ordered_ids: &[String]) -> Result<(), CoreError> {
    let mut statement = conn.prepare_cached("UPDATE project SET sort_order = ?2 WHERE id = ?1")?;
    for (order, id) in ordered_ids.iter().enumerate() {
        statement.execute(params![id, order as i64])?;
    }
    Ok(())
}

pub(crate) fn set_lane_order(conn: &Connection, ordered_ids: &[String]) -> Result<(), CoreError> {
    let mut statement = conn.prepare_cached("UPDATE lane SET sort_order = ?2 WHERE id = ?1")?;
    for (order, id) in ordered_ids.iter().enumerate() {
        statement.execute(params![id, order as i64])?;
    }
    Ok(())
}

pub(crate) fn tasks_in_project(conn: &Connection, project_id: &str) -> Result<Vec<TaskItem>, CoreError> {
    let sql = format!(
        "SELECT {TASK_COLUMNS} FROM task t WHERE t.project_id = ?1 AND t.archived_at IS NULL ORDER BY t.sort_order"
    );
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], task_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

/// The project's archived tasks, most recently archived first.
pub(crate) fn archived_tasks_in_project(conn: &Connection, project_id: &str) -> Result<Vec<TaskItem>, CoreError> {
    let sql = format!(
        "SELECT {TASK_COLUMNS} FROM task t WHERE t.project_id = ?1 AND t.archived_at IS NOT NULL ORDER BY t.archived_at DESC"
    );
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([project_id], task_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn task_ids_in_lane(conn: &Connection, lane_id: &str) -> Result<Vec<String>, CoreError> {
    let mut statement = conn.prepare_cached("SELECT id FROM task WHERE lane_id = ?1 ORDER BY sort_order")?;
    let rows = statement.query_map([lane_id], |row| row.get(0))?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn set_task_order(conn: &Connection, ordered_ids: &[String]) -> Result<(), CoreError> {
    let mut statement = conn.prepare_cached("UPDATE task SET sort_order = ?2 WHERE id = ?1")?;
    for (order, id) in ordered_ids.iter().enumerate() {
        statement.execute(params![id, order as i64 + 1])?;
    }
    Ok(())
}

pub(crate) fn all_tasks(conn: &Connection) -> Result<Vec<TaskItem>, CoreError> {
    let sql = format!("SELECT {TASK_COLUMNS} FROM task t ORDER BY t.project_id, t.lane_id, t.sort_order");
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map([], task_from_row)?;
    Ok(rows.collect::<Result<_, _>>()?)
}

pub(crate) fn task(conn: &Connection, id: &str) -> Result<TaskItem, CoreError> {
    let sql = format!("SELECT {TASK_COLUMNS} FROM task t WHERE t.id = ?1");
    conn.query_row(&sql, [id], task_from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

pub(crate) fn upsert_task(conn: &Connection, task: &TaskItem) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO task (id, project_id, lane_id, title, notes, status, priority, due_date, sort_order,
                           created_at, completed_at, number, kind, cycle_id, module_id, archived_at,
                           agent, agent_session)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18)
         ON CONFLICT (id) DO UPDATE SET
             project_id = excluded.project_id, lane_id = excluded.lane_id, title = excluded.title,
             notes = excluded.notes, status = excluded.status, priority = excluded.priority,
             due_date = excluded.due_date, sort_order = excluded.sort_order,
             created_at = excluded.created_at, completed_at = excluded.completed_at,
             number = excluded.number, kind = excluded.kind, cycle_id = excluded.cycle_id,
             module_id = excluded.module_id, archived_at = excluded.archived_at",
    )?
    .execute(params![
        task.id,
        task.project_id,
        task.lane_id,
        task.title,
        task.notes,
        task.status,
        task.priority,
        task.due_date,
        task.sort_order,
        task.created_at,
        task.completed_at,
        task.number,
        task.kind,
        task.cycle_id,
        task.module_id,
        task.archived_at,
        task.agent,
        task.agent_session
    ])?;
    Ok(())
}

const LINK_COLUMNS: &str = "id, kind, source_id, target_item, target_ref, created_at";

fn link_from_row(row: &Row<'_>) -> rusqlite::Result<ItemLink> {
    Ok(ItemLink {
        id: row.get(0)?,
        kind: row.get(1)?,
        source_id: row.get(2)?,
        target_item: row.get(3)?,
        target_ref: row.get(4)?,
        created_at: row.get(5)?,
    })
}

/// Every link, or the ones whose source is in `project_id`, oldest first.
pub(crate) fn all_links(conn: &Connection, project_id: Option<&str>) -> Result<Vec<ItemLink>, CoreError> {
    let sql = format!(
        "SELECT {LINK_COLUMNS} FROM item_link
         WHERE ?1 IS NULL OR source_id IN (SELECT id FROM task WHERE project_id = ?1) ORDER BY created_at, rowid"
    );
    Ok(conn.prepare_cached(&sql)?.query_map([project_id], link_from_row)?.collect::<Result<_, _>>()?)
}

pub(crate) fn find_link(
    conn: &Connection,
    source_id: &str,
    kind: LinkKind,
    target: &str,
) -> Result<Option<ItemLink>, CoreError> {
    let sql = format!(
        "SELECT {LINK_COLUMNS} FROM item_link WHERE source_id = ?1 AND kind = ?2 AND coalesce(target_item, target_ref) = ?3"
    );
    Ok(conn.query_row(&sql, params![source_id, kind, target], link_from_row).optional()?)
}

/// Inserts a link; a duplicate (same source, kind, target) is ignored.
pub(crate) fn insert_link(conn: &Connection, link: &ItemLink) -> Result<(), CoreError> {
    conn.prepare_cached(&format!("INSERT OR IGNORE INTO item_link ({LINK_COLUMNS}) VALUES (?1, ?2, ?3, ?4, ?5, ?6)"))?
        .execute(params![link.id, link.kind, link.source_id, link.target_item, link.target_ref, link.created_at])?;
    Ok(())
}

pub(crate) fn delete_link(conn: &Connection, id: &str) -> Result<(), CoreError> {
    conn.execute("DELETE FROM item_link WHERE id = ?1", [id])?;
    Ok(())
}

/// Whether `to` can be reached from `from` through `blocks` links, so that `to` blocking `from` would close a loop.
pub(crate) fn blocks_reach(conn: &Connection, from: &str, to: &str) -> Result<bool, CoreError> {
    Ok(conn
        .query_row(
            "WITH RECURSIVE reach(id) AS (
                 SELECT ?1
                 UNION
                 SELECT l.target_item FROM item_link l JOIN reach r ON l.source_id = r.id WHERE l.kind = 'blocks'
             ) SELECT 1 FROM reach WHERE id = ?2",
            params![from, to],
            |_| Ok(()),
        )
        .optional()?
        .is_some())
}

/// The task's links in both directions, oldest first.
pub(crate) fn links_of(conn: &Connection, task_id: &str) -> Result<Vec<LinkView>, CoreError> {
    let sql = "SELECT l.id, l.kind, l.source_id = ?1, o.id, o.project_id, p.key || '-' || o.number, o.title,
                      o.status = 'done', o.archived_at IS NOT NULL, l.target_ref
               FROM item_link l
               LEFT JOIN task o ON o.id = CASE WHEN l.source_id = ?1 THEN l.target_item ELSE l.source_id END
               LEFT JOIN project p ON p.id = o.project_id
               WHERE l.source_id = ?1 OR l.target_item = ?1
               ORDER BY l.created_at, l.rowid";
    let views = conn
        .prepare_cached(sql)?
        .query_map([task_id], |row| {
            Ok(LinkView {
                id: row.get(0)?,
                kind: row.get(1)?,
                direction: if row.get(2)? { LinkDirection::Out } else { LinkDirection::In },
                task_id: row.get::<_, Option<String>>(3)?.unwrap_or_default(),
                project_id: row.get::<_, Option<String>>(4)?.unwrap_or_default(),
                display_id: row.get::<_, Option<String>>(5)?.unwrap_or_default(),
                title: row.get::<_, Option<String>>(6)?.unwrap_or_default(),
                done: row.get::<_, Option<bool>>(7)?.unwrap_or(false),
                archived: row.get::<_, Option<bool>>(8)?.unwrap_or(false),
                target_ref: row.get::<_, Option<String>>(9)?.unwrap_or_default(),
            })
        })?
        .collect::<Result<_, _>>()?;
    Ok(views)
}

/// For each task of the project, how many `blocks` links point at it from a source that is neither done nor archived.
pub(crate) fn blocked_counts(
    conn: &Connection,
    project_id: &str,
) -> Result<std::collections::HashMap<String, u32>, CoreError> {
    let counts = conn
        .prepare_cached(
            "SELECT l.target_item, COUNT(*) FROM item_link l
             JOIN task s ON s.id = l.source_id
             JOIN task t ON t.id = l.target_item
             WHERE l.kind = 'blocks' AND t.project_id = ?1 AND s.status <> 'done' AND s.archived_at IS NULL
             GROUP BY l.target_item",
        )?
        .query_map([project_id], |row| Ok((row.get(0)?, row.get(1)?)))?
        .collect::<Result<_, _>>()?;
    Ok(counts)
}

/// Sets who holds a task. The agent fields change only here: `upsert_task` writes them for a new
/// row and leaves them alone on an existing one, so a save from a copy read before a claim can't
/// undo that claim.
pub(crate) fn set_task_agent(
    conn: &Connection,
    id: &str,
    agent: &str,
    session: AgentSession,
    claim: &str,
) -> Result<(), CoreError> {
    conn.prepare_cached("UPDATE task SET agent = ?2, agent_session = ?3, agent_claim = ?4 WHERE id = ?1")?
        .execute(params![id, agent, session, claim])?;
    Ok(())
}

#[cfg(test)]
pub(crate) fn create_version_one_schema(conn: &Connection) -> Result<(), CoreError> {
    create_projects_and_tasks(conn)?;
    conn.pragma_update(None, "user_version", 1)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::ProjectStore;

    #[test]
    fn synced_version_eight_store_upgrades_claims_without_losing_data() {
        let conn = Connection::open_in_memory().unwrap();
        migrate(&conn, &MIGRATIONS[..8]).unwrap();
        ensure_item_links(&conn).unwrap();
        conn.execute_batch("INSERT INTO project (id,name,sort_order,created_at) VALUES ('p','Project',0,1);
            INSERT INTO lane (id,project_id,name,status,sort_order) VALUES ('l','p','Backlog','backlog',0);
            INSERT INTO task (id,project_id,lane_id,title,status,priority,sort_order,created_at) VALUES ('t','p','l','Keep me','backlog','none',0,1);").unwrap();
        crate::sync::enable(&conn, "old-device").unwrap();
        crate::sync::before_migrations(&conn, MIGRATIONS.len()).unwrap();
        migrate(&conn, MIGRATIONS).unwrap();
        crate::sync::after_migrations(&conn).unwrap();
        let title: String = conn.query_row("SELECT title FROM task WHERE id='t'", [], |r| r.get(0)).unwrap();
        assert_eq!(title, "Keep me");
        let claims: i64 = conn.query_row("SELECT count(*) FROM obsync_cell WHERE tbl='task' AND row_id='t' AND col IN ('agent','agent_session','agent_claim')", [], |r| r.get(0)).unwrap();
        assert_eq!(claims, 3);
        let violations: i64 =
            conn.query_row("SELECT count(*) FROM pragma_foreign_key_check", [], |r| r.get(0)).unwrap();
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
}
