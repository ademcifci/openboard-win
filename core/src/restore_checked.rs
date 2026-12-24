//! openboard-win: a restore that refuses to run from an out-of-date History view.
//!
//! A plain restore gets a fresh clock and wins on every device, so restoring from a stale view
//! would silently overwrite newer edits. The caller passes the highest entry number its view
//! showed; if the same field has a newer entry now, nothing is written.

use rusqlite::OptionalExtension;

use crate::error::CoreError;
use crate::store::ProjectStore;

impl ProjectStore {
    /// `restore_change`, but refused ("changed elsewhere") when the entry's field has an entry
    /// newer than `seen_seq`, the highest entry number the caller's History view showed.
    pub fn restore_change_checked(&self, change: String, seen_seq: i64) -> Result<(), CoreError> {
        let seq: i64 = change.get(1..).and_then(|seq| seq.parse().ok()).unwrap_or(-1);
        let newer: Option<i64> = {
            let connection = self.connection();
            match change.chars().next() {
                Some('t') => connection.query_row(
                    "SELECT MAX(n.seq) FROM task_change c JOIN task_change n ON n.task_id = c.task_id AND n.field = c.field \
                     WHERE c.seq = ?1 AND n.seq > ?2",
                    [seq, seen_seq],
                    |row| row.get(0),
                ),
                Some('e') => connection.query_row(
                    "SELECT MAX(n.seq) FROM entity_change c JOIN entity_change n \
                     ON n.entity = c.entity AND n.entity_id = c.entity_id AND n.field = c.field \
                     WHERE c.seq = ?1 AND n.seq > ?2",
                    [seq, seen_seq],
                    |row| row.get(0),
                ),
                _ => Ok(None),
            }
            .optional()?
            .flatten()
        };
        if newer.is_some() {
            return Err(CoreError::invalid("This value changed elsewhere since History was drawn. Reopen History and try again."));
        }
        self.restore_change(change)
    }
}

#[cfg(test)]
mod tests {
    use crate::model::{Priority, TaskItem};
    use crate::store::IN_MEMORY;

    use super::*;

    #[test]
    fn a_restore_from_a_stale_history_view_is_refused() {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let lane = store.lanes(project.id.clone()).unwrap().remove(0);
        let made = store.create_task(lane.id, "Ship".into(), false).unwrap();
        let edit = |priority| {
            let task = store.tasks(project.id.clone()).unwrap().into_iter().find(|t| t.id == made.id).unwrap();
            store.update_task(TaskItem { priority, ..task }).unwrap();
        };
        edit(Priority::High);
        edit(Priority::Low);
        let history = store.task_history(made.id.clone()).unwrap();
        let seen = history.iter().map(|c| c.seq).max().unwrap();
        let first = history.iter().filter(|c| c.field == "priority").map(|c| c.seq).min().unwrap();
        edit(Priority::Urgent); // an edit the view did not show
        let error = store.restore_change_checked(format!("t{first}"), seen).unwrap_err();
        assert!(error.to_string().contains("changed elsewhere"));
        let now = store.task_history(made.id.clone()).unwrap().iter().map(|c| c.seq).max().unwrap();
        store.restore_change_checked(format!("t{first}"), now).unwrap();
    }
}
