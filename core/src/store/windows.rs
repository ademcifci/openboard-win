use super::*;
use crate::model::{LinkView, normalized_reference};

pub(crate) struct NewTaskFields {
    pub title: String,
    pub notes: String,
    pub priority: Priority,
    pub kind: TaskKind,
    pub due_date: Option<String>,
    pub module_id: Option<String>,
    pub label_ids: Vec<String>,
    /// `None` leaves the parent as it is; empty clears it.
    pub parent_id: Option<String>,
}

#[derive(serde::Deserialize)]
pub(crate) struct TaskBaseline {
    title: String,
    notes: String,
    priority: Priority,
    kind: TaskKind,
    due_date: Option<String>,
    module_id: Option<String>,
    label_ids: Vec<String>,
    lane_id: String,
    #[serde(default)]
    parent_id: Option<String>,
}

impl TaskBaseline {
    fn matches(&self, task: &TaskItem) -> bool {
        let mut expected_labels = self.label_ids.clone();
        let mut actual_labels = task.label_ids.clone();
        expected_labels.sort();
        actual_labels.sort();
        task.archived_at.is_none()
            && self.title == task.title
            && self.notes == task.notes
            && self.priority == task.priority
            && self.kind == task.kind
            && self.due_date == task.due_date
            && self.module_id == task.module_id
            && expected_labels == actual_labels
            && self.lane_id == task.lane_id
            && self.parent_id == task.parent_id
    }
}

impl ProjectStore {
    pub(crate) fn save_task_with_fields(
        &self,
        project_id: &str,
        task_id: &str,
        fields: NewTaskFields,
        target_lane: Option<String>,
        expected: Option<TaskBaseline>,
    ) -> Result<TaskItem, CoreError> {
        let title = required_text(&fields.title, "Task title")?;
        if let Some(date) = &fields.due_date {
            validate_date(date)?;
        }
        let mut connection = self.connection();
        let transaction = connection.transaction()?;
        let saved = db::task(&transaction, task_id)?;
        if saved.project_id != project_id {
            return Err(CoreError::not_found(task_id));
        }
        if expected.is_some_and(|baseline| !baseline.matches(&saved)) {
            return Err(CoreError::invalid("This work item changed elsewhere. Reload it before saving your changes."));
        }
        if let Some(module_id) = &fields.module_id
            && db::module(&transaction, module_id)?.project_id != project_id
        {
            return Err(CoreError::invalid("A task can only join a module of its own project."));
        }
        for label_id in &fields.label_ids {
            if db::label(&transaction, label_id)?.project_id != project_id {
                return Err(CoreError::invalid("A task can only use labels from its own project."));
            }
        }
        if let Some(lane_id) = &target_lane
            && db::lane(&transaction, lane_id)?.project_id != project_id
        {
            return Err(CoreError::invalid("A task can only move to a lane in its own project."));
        }
        let parent_id = match fields.parent_id {
            None => saved.parent_id.clone(),
            Some(id) => Some(id).filter(|id| !id.is_empty()),
        };
        // Checked only when it changes, as upstream does.
        if let Some(parent) = &parent_id
            && parent_id != saved.parent_id
        {
            validate_parent(&transaction, task_id, project_id, parent)?;
        }
        let edited = TaskItem {
            parent_id,
            title,
            notes: fields.notes,
            priority: fields.priority,
            kind: fields.kind,
            due_date: fields.due_date,
            module_id: fields.module_id,
            ..saved.clone()
        };
        db::upsert_task(&transaction, &edited)?;
        record_edits(&transaction, &saved, &edited, &self.current_actor())?;
        db::set_task_labels(&transaction, task_id, &fields.label_ids)?;
        let labeled = db::task(&transaction, task_id)?;
        let names = |ids: &[String]| -> Result<String, CoreError> {
            let mut values = ids
                .iter()
                .map(|id| db::label(&transaction, id).map(|label| label.name))
                .collect::<Result<Vec<_>, _>>()?;
            values.sort();
            Ok(values.join(", "))
        };
        let (before, after) = (names(&saved.label_ids)?, names(&labeled.label_ids)?);
        if before != after {
            record(&transaction, task_id, "labels", &before, &after, &self.current_actor())?;
        }
        if let Some(lane_id) = target_lane.filter(|id| *id != saved.lane_id) {
            let index = db::task_ids_in_lane(&transaction, &lane_id)?.len() as u32;
            move_task(&transaction, task_id, &lane_id, index, &self.current_actor())?;
        }
        let result = db::task(&transaction, task_id)?;
        transaction.commit()?;
        Ok(result)
    }

    pub(crate) fn create_task_with_fields(
        &self,
        project_id: &str,
        lane_id: &str,
        fields: NewTaskFields,
        at_top: bool,
    ) -> Result<TaskItem, CoreError> {
        let title = required_text(&fields.title, "Task title")?;
        if let Some(date) = &fields.due_date {
            validate_date(date)?;
        }
        let mut connection = self.connection();
        let transaction = connection.transaction()?;
        let lane = db::lane(&transaction, lane_id)?;
        if lane.project_id != project_id {
            return Err(CoreError::invalid("A task can only use a lane from its own project."));
        }
        if let Some(module_id) = &fields.module_id
            && db::module(&transaction, module_id)?.project_id != lane.project_id
        {
            return Err(CoreError::invalid("A task can only join a module of its own project."));
        }
        for label_id in &fields.label_ids {
            if db::label(&transaction, label_id)?.project_id != lane.project_id {
                return Err(CoreError::invalid("A task can only use labels from its own project."));
            }
        }
        let mut order = db::task_ids_in_lane(&transaction, lane_id)?;
        let task = TaskItem {
            id: db::new_id(),
            number: db::take_task_number(&transaction, project_id)?,
            project_id: project_id.to_string(),
            lane_id: lane_id.to_string(),
            title,
            notes: fields.notes,
            status: lane.status,
            priority: fields.priority,
            due_date: fields.due_date,
            sort_order: 0,
            created_at: db::now_millis(),
            completed_at: None,
            label_ids: Vec::new(),
            kind: fields.kind,
            cycle_id: None,
            module_id: fields.module_id,
            parent_id: fields.parent_id.filter(|id| !id.is_empty()),
            archived_at: None,
            commit_id: None,
            commit_date: None,
            agent: String::new(),
            agent_session: AgentSession::None,
            agent_claim: String::new(),
        }
        .with_status(lane.status);
        if let Some(parent) = &task.parent_id {
            validate_parent(&transaction, &task.id, project_id, parent)?;
        }
        if at_top {
            order.insert(0, task.id.clone());
        } else {
            order.push(task.id.clone());
        }
        db::upsert_task(&transaction, &task)?;
        db::set_task_order(&transaction, &order)?;
        db::set_task_labels(&transaction, &task.id, &fields.label_ids)?;
        record(&transaction, &task.id, "created", "", &lane.name, &self.current_actor())?;
        let created = db::task(&transaction, &task.id)?;
        transaction.commit()?;
        Ok(created)
    }
}

#[uniffi::export]
impl ProjectStore {
    /// The task's links in both directions, oldest first.
    pub fn links(&self, task_id: String) -> Result<Vec<LinkView>, CoreError> {
        db::links_of(&self.connection(), &task_id)
    }

    /// Links `source_id` to `target`: an item id for `Blocks` and `Relates`, a URL or path for `Evidence`.
    /// The rules and the history note are `create_item_link`'s.
    pub fn add_link(&self, source_id: String, kind: LinkKind, target: String) -> Result<(), CoreError> {
        let (item, reference) = if kind == LinkKind::Evidence {
            (None, Some(normalized_reference(&target)?))
        } else {
            (Some(target), None)
        };
        self.create_item_link(source_id, kind, item, reference).map(|_| ())
    }

    /// Removes the link `source_id` `kind` `target` (a `Relates` link may be stored the other way round).
    pub fn remove_link(&self, source_id: String, kind: LinkKind, target: String) -> Result<(), CoreError> {
        let target = if kind == LinkKind::Evidence { normalized_reference(&target)? } else { target };
        let end = |link: &ItemLink| link.target_item.clone().or_else(|| link.target_ref.clone());
        let link = self
            .item_links(Some(source_id.clone()))?
            .into_iter()
            .find(|link| {
                link.kind == kind
                    && ((link.source_item == source_id && end(link).as_deref() == Some(target.as_str()))
                        || (kind == LinkKind::Relates
                            && link.source_item == target
                            && link.target_item.as_deref() == Some(source_id.as_str())))
            })
            .ok_or_else(|| CoreError::invalid("There is no such link."))?;
        self.delete_item_link(link.id)
    }

    /// For each task of the project, how many unfinished, unarchived items block it. Tasks nothing blocks are left out.
    pub fn blocked_counts(&self, project_id: String) -> Result<std::collections::HashMap<String, u32>, CoreError> {
        db::blocked_counts(&self.connection(), &project_id)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::LinkDirection;

    fn store() -> Arc<ProjectStore> {
        ProjectStore::open(IN_MEMORY.into()).unwrap()
    }

    fn lane(store: &ProjectStore, project: &Project, status: TaskStatus) -> Lane {
        store.lanes(project.id.clone()).unwrap().into_iter().find(|lane| lane.status == status).unwrap()
    }

    #[test]
    fn create_task_with_fields_is_atomic() {
        let store = store();
        let project = store.create_project("Atomic".into()).unwrap();
        let other = store.create_project("Other".into()).unwrap();
        let target = lane(&store, &project, TaskStatus::Todo);
        let foreign_label = store.create_label(other.id, "Foreign".into(), "red".into()).unwrap();
        let fields = |labels| NewTaskFields {
            title: "Task".into(),
            notes: "Notes".into(),
            priority: Priority::Urgent,
            kind: TaskKind::Bug,
            due_date: Some("2026-12-05".into()),
            module_id: None,
            label_ids: labels,
            parent_id: None,
        };
        assert!(store.create_task_with_fields(&project.id, &target.id, fields(vec![foreign_label.id]), false).is_err());
        assert!(store.tasks(project.id.clone()).unwrap().is_empty());
        let label = store.create_label(project.id.clone(), "Local".into(), "blue".into()).unwrap();
        let created =
            store.create_task_with_fields(&project.id, &target.id, fields(vec![label.id.clone()]), false).unwrap();
        assert_eq!(created.number, 1);
        assert_eq!(created.notes, "Notes");
        assert_eq!(created.label_ids, vec![label.id]);
        assert_eq!(created.priority, Priority::Urgent);
    }

    #[test]
    fn save_task_with_fields_rolls_back_invalid_changes() {
        let store = store();
        let project = store.create_project("One".into()).unwrap();
        let other = store.create_project("Two".into()).unwrap();
        let source = lane(&store, &project, TaskStatus::Todo);
        let destination = lane(&store, &project, TaskStatus::Done);
        let foreign = lane(&store, &other, TaskStatus::Todo);
        let task = store.create_task(source.id, "Before".into(), false).unwrap();
        let label = store.create_label(other.id, "Foreign".into(), "red".into()).unwrap();
        let fields = |ids| NewTaskFields {
            title: "After".into(),
            notes: "Updated".into(),
            priority: Priority::Urgent,
            kind: TaskKind::Bug,
            due_date: None,
            module_id: None,
            label_ids: ids,
            parent_id: None,
        };
        assert!(
            store
                .save_task_with_fields(
                    &project.id,
                    &task.id,
                    fields(vec![label.id]),
                    Some(destination.id.clone()),
                    None
                )
                .is_err()
        );
        assert!(store.save_task_with_fields(&project.id, &task.id, fields(vec![]), Some(foreign.id), None).is_err());
        let unchanged = store.tasks(project.id.clone()).unwrap().remove(0);
        assert_eq!(unchanged.title, "Before");
        assert_eq!(unchanged.lane_id, task.lane_id);
        assert_eq!(store.task_history(task.id.clone()).unwrap().len(), 1);
        let updated = store
            .save_task_with_fields(&project.id, &task.id, fields(vec![]), Some(destination.id.clone()), None)
            .unwrap();
        assert_eq!(updated.title, "After");
        assert_eq!(updated.lane_id, destination.id);
        assert_eq!(updated.status, TaskStatus::Done);
    }

    #[test]
    fn saving_the_task_panel_keeps_the_parent() {
        let store = store();
        let project = store.create_project("Project".into()).unwrap();
        let lane = lane(&store, &project, TaskStatus::Todo);
        let parent = store.create_task(lane.id.clone(), "Parent".into(), false).unwrap();
        let child = store.create_task_with_parent(lane.id, "Child".into(), false, Some(parent.id.clone())).unwrap();
        let fields = NewTaskFields {
            title: "Renamed".into(),
            notes: String::new(),
            priority: child.priority,
            kind: child.kind,
            due_date: None,
            module_id: None,
            label_ids: vec![],
            parent_id: None,
        };
        let saved = store.save_task_with_fields(&project.id, &child.id, fields, None, None).unwrap();
        assert_eq!(saved.parent_id.as_ref(), Some(&parent.id));

        let set = |task: &TaskItem, parent: &str| NewTaskFields {
            title: task.title.clone(),
            notes: String::new(),
            priority: task.priority,
            kind: task.kind,
            due_date: None,
            module_id: None,
            label_ids: vec![],
            parent_id: Some(parent.into()),
        };
        let save = |task: &TaskItem, to: &str| {
            store.save_task_with_fields(&project.id, &task.id, set(task, to), None, None)
        };
        assert!(save(&parent, &child.id).is_err(), "a loop");
        assert!(save(&child, &child.id).is_err(), "its own parent");
        assert_eq!(save(&saved, "").unwrap().parent_id, None);
        assert_eq!(save(&saved, &parent.id).unwrap().parent_id, Some(parent.id));
    }

    #[test]
    fn save_task_rejects_stale_baseline_without_losing_external_changes() {
        let store = store();
        let project = store.create_project("Project".into()).unwrap();
        let lane = lane(&store, &project, TaskStatus::Todo);
        let original = store.create_task(lane.id, "Original".into(), false).unwrap();
        let baseline: TaskBaseline = serde_json::from_value(serde_json::to_value(&original).unwrap()).unwrap();
        store.update_task(TaskItem { notes: "Changed externally".into(), ..original.clone() }).unwrap();
        let fields = NewTaskFields {
            title: "Local edit".into(),
            notes: original.notes.clone(),
            priority: original.priority,
            kind: original.kind,
            due_date: None,
            module_id: None,
            label_ids: vec![],
            parent_id: None,
        };
        assert!(store.save_task_with_fields(&project.id, &original.id, fields, None, Some(baseline)).is_err());
        let saved = store.tasks(project.id).unwrap().remove(0);
        assert_eq!(saved.title, "Original");
        assert_eq!(saved.notes, "Changed externally");
    }

    #[test]
    fn a_write_waits_for_another_connections_write_instead_of_failing() {
        let dir = std::env::temp_dir().join(format!("openboard-test-{}", db::new_id()));
        let path = dir.join("store.sqlite").to_string_lossy().into_owned();
        let store = ProjectStore::open(path.clone()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        let todo = lane(&store, &project, TaskStatus::Todo).id;
        // Another connection (the app's other call, or the `openboard` command) holds the write lock briefly.
        let other = Connection::open(&path).unwrap();
        other.execute_batch("BEGIN IMMEDIATE; UPDATE project SET notes = 'busy';").unwrap();
        let holder = std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(300));
            other.execute_batch("COMMIT").unwrap();
        });
        // A deferred transaction reads first, and its later upgrade to a writer fails at once with
        // "database is locked" without waiting out busy_timeout.
        store.create_task(todo, "Draft".into(), true).unwrap();
        holder.join().unwrap();
        drop(store);
        std::fs::remove_dir_all(dir).unwrap();
    }

    /// Three tasks, A (Done lane), B, C, in one project, plus a second project's task D.
    fn linkable() -> (Arc<ProjectStore>, Vec<TaskItem>) {
        let store = store();
        let web = store.create_project("Website".into()).unwrap();
        let other = store.create_project("Book".into()).unwrap();
        let todo = lane(&store, &web, TaskStatus::Todo).id;
        let mut tasks: Vec<TaskItem> = ["A", "B", "C"]
            .iter()
            .map(|title| store.create_task(todo.clone(), (*title).into(), false).unwrap())
            .collect();
        tasks.push(store.create_task(lane(&store, &other, TaskStatus::Todo).id, "D".into(), false).unwrap());
        (store, tasks)
    }

    fn refused(result: Result<(), CoreError>, words: &str) {
        let message = result.unwrap_err().to_string();
        assert!(message.contains(words), "{message}");
    }

    #[test]
    fn links_list_in_both_directions_across_projects() {
        let (store, t) = linkable();
        store.add_link(t[0].id.clone(), LinkKind::Blocks, t[1].id.clone()).unwrap();
        store.add_link(t[3].id.clone(), LinkKind::Relates, t[0].id.clone()).unwrap();
        store.add_link(t[0].id.clone(), LinkKind::Evidence, "  https://example.com/spec  ".into()).unwrap();

        let a = store.links(t[0].id.clone()).unwrap();
        let shape: Vec<_> = a.iter().map(|l| (l.kind, l.direction, l.display_id.as_str())).collect();
        assert_eq!(
            shape,
            [
                (LinkKind::Blocks, LinkDirection::Out, "WEB-2"),
                (LinkKind::Relates, LinkDirection::In, "BOO-1"),
                (LinkKind::Evidence, LinkDirection::Out, "")
            ]
        );
        assert_eq!((a[0].title.as_str(), a[0].project_id.as_str()), ("B", t[1].project_id.as_str()));
        assert_eq!(a[2].target_ref, "https://example.com/spec");
        let b = store.links(t[1].id.clone()).unwrap();
        assert_eq!(
            (b[0].kind, b[0].direction, b[0].display_id.as_str()),
            (LinkKind::Blocks, LinkDirection::In, "WEB-1")
        );
    }

    #[test]
    fn bad_links_are_refused_and_change_nothing() {
        let (store, t) = linkable();
        let id = |n: usize| t[n].id.clone();
        refused(store.add_link(id(0), LinkKind::Blocks, id(0)), "itself");
        refused(store.add_link(id(0), LinkKind::Relates, id(0)), "itself");
        store.add_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        refused(store.add_link(id(0), LinkKind::Blocks, id(1)), "already exists");
        store.add_link(id(0), LinkKind::Relates, id(2)).unwrap();
        refused(store.add_link(id(2), LinkKind::Relates, id(0)), "already exists");
        store.add_link(id(1), LinkKind::Blocks, id(2)).unwrap();
        // B blocks C, A blocks B: C blocking A closes the loop; so does B blocking A.
        refused(store.add_link(id(2), LinkKind::Blocks, id(0)), "cycle");
        refused(store.add_link(id(1), LinkKind::Blocks, id(0)), "cycle");
        // The same two items may still be related, and a loop-free chain may grow.
        store.add_link(id(1), LinkKind::Relates, id(0)).unwrap();
        // Evidence needs a clean reference; item kinds need an item.
        refused(store.add_link(id(0), LinkKind::Evidence, "  ".into()), "empty");
        refused(store.add_link(id(0), LinkKind::Evidence, "a\nb".into()), "control");
        refused(store.add_link(id(0), LinkKind::Evidence, "x".repeat(2049)), "2048");
        assert!(store.add_link(id(0), LinkKind::Blocks, "missing".into()).is_err());
        assert!(store.add_link("missing".into(), LinkKind::Evidence, "ref".into()).is_err());
        assert_eq!(store.links(id(0)).unwrap().len(), 3);
    }

    #[test]
    fn the_table_rejects_links_that_break_its_rules() {
        let (store, t) = linkable();
        let connection = store.connection();
        let insert = |kind: &str, target_item: Option<&str>, target_ref: Option<&str>, source: &str| {
            connection.execute(
                "INSERT INTO item_link (id, kind, source_item, target_item, target_ref, created_at) VALUES (?1, ?2, ?3, ?4, ?5, 1)",
                rusqlite::params![db::new_id(), kind, source, target_item, target_ref],
            )
        };
        assert!(insert("blocks", Some(&t[1].id), None, &t[0].id).is_ok());
        assert!(insert("blocks", None, Some("ref"), &t[0].id).is_err(), "blocks needs an item");
        assert!(insert("evidence", Some(&t[1].id), None, &t[0].id).is_err(), "evidence needs a reference");
        assert!(insert("evidence", Some(&t[1].id), Some("ref"), &t[0].id).is_err(), "one target only");
        assert!(insert("mentions", Some(&t[2].id), None, &t[0].id).is_err(), "unknown kind");
    }

    #[test]
    fn removing_links_by_kind_and_target() {
        let (store, t) = linkable();
        let id = |n: usize| t[n].id.clone();
        store.add_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        store.add_link(id(0), LinkKind::Relates, id(2)).unwrap();
        store.add_link(id(0), LinkKind::Evidence, "C:\\specs\\a.md".into()).unwrap();
        refused(store.remove_link(id(1), LinkKind::Blocks, id(0)), "no such link");
        store.remove_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        // A relates link is the same from either end.
        store.remove_link(id(2), LinkKind::Relates, id(0)).unwrap();
        store.remove_link(id(0), LinkKind::Evidence, " C:\\specs\\a.md ".into()).unwrap();
        assert!(store.links(id(0)).unwrap().is_empty());
        // Once removed, the loop it would have made is allowed.
        store.add_link(id(1), LinkKind::Blocks, id(0)).unwrap();
    }

    #[test]
    fn archive_keeps_links_and_delete_removes_them() {
        let (store, t) = linkable();
        let id = |n: usize| t[n].id.clone();
        store.add_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        store.add_link(id(2), LinkKind::Evidence, "ref".into()).unwrap();
        store.archive_task(id(0)).unwrap();
        let links = store.links(id(1)).unwrap();
        assert_eq!(links.len(), 1);
        assert!(links[0].archived);
        store.restore_task(id(0)).unwrap();
        store.delete_task(id(0)).unwrap();
        assert!(store.links(id(1)).unwrap().is_empty());
        store.delete_task(id(2)).unwrap();
        let count: i64 = store.connection().query_row("SELECT COUNT(*) FROM item_link", [], |r| r.get(0)).unwrap();
        assert_eq!(count, 0);
    }

    #[test]
    fn saving_a_task_keeps_its_links() {
        let (store, t) = linkable();
        store.add_link(t[0].id.clone(), LinkKind::Blocks, t[1].id.clone()).unwrap();
        for task in [&t[0], &t[1]] {
            let current = store.tasks(task.project_id.clone()).unwrap().into_iter().find(|x| x.id == task.id).unwrap();
            store.update_task(TaskItem { notes: "edited".into(), ..current }).unwrap();
            store.set_task_status(task.id.clone(), TaskStatus::Doing).unwrap();
        }
        assert_eq!(store.links(t[0].id.clone()).unwrap().len(), 1);
    }

    #[test]
    fn blocked_counts_ignore_done_and_archived_blockers() {
        let (store, t) = linkable();
        let id = |n: usize| t[n].id.clone();
        let project = t[0].project_id.clone();
        store.add_link(id(0), LinkKind::Blocks, id(2)).unwrap();
        store.add_link(id(1), LinkKind::Blocks, id(2)).unwrap();
        store.add_link(id(0), LinkKind::Relates, id(1)).unwrap();
        store.add_link(id(3), LinkKind::Blocks, id(1)).unwrap();
        let counts = store.blocked_counts(project.clone()).unwrap();
        assert_eq!((counts.get(&id(2)), counts.get(&id(1)), counts.get(&id(0))), (Some(&2), Some(&1), None));
        store.set_task_status(id(0), TaskStatus::Done).unwrap();
        store.archive_task(id(1)).unwrap();
        // Only D (other project, still open) blocks B; A is done and so no longer blocks C.
        assert_eq!(store.blocked_counts(project.clone()).unwrap(), std::collections::HashMap::from([(id(1), 1)]));
        store.restore_task(id(1)).unwrap();
        store.set_task_status(id(0), TaskStatus::Todo).unwrap();
        assert_eq!(store.blocked_counts(project).unwrap().get(&id(2)), Some(&2));
    }

    #[test]
    fn links_write_history_on_their_source() {
        let (store, t) = linkable();
        let id = |n: usize| t[n].id.clone();
        let link_rows = |n: usize| -> Vec<(String, String)> {
            store
                .task_history(id(n))
                .unwrap()
                .into_iter()
                .filter(|c| c.field == "links")
                .map(|c| (c.old_value, c.new_value))
                .collect()
        };
        store.add_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        store.add_link(id(0), LinkKind::Evidence, "https://example.com".into()).unwrap();
        assert_eq!(link_rows(0).len(), 2);
        assert!(link_rows(0).contains(&("".into(), "blocks WEB-2".into())));
        assert!(link_rows(0).contains(&("".into(), "evidence https://example.com".into())));
        assert_eq!(link_rows(1), []);
        store.remove_link(id(0), LinkKind::Blocks, id(1)).unwrap();
        assert!(link_rows(0).contains(&("blocks WEB-2".into(), "".into())));
    }
}
