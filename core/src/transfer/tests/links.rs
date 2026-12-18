use super::*;
use crate::model::LinkKind;

/// Website WEB-1 blocks WEB-2 and has evidence; Book's BOO-1 relates to WEB-1.
fn linked_store() -> std::sync::Arc<ProjectStore> {
    let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
    let web = store.create_project("Website".into()).unwrap();
    let book = store.create_project("Book".into()).unwrap();
    let todo = lane(&store, &web.id, TaskStatus::Todo).id;
    let first = store.create_task(todo.clone(), "One".into(), false).unwrap();
    let second = store.create_task(todo, "Two".into(), false).unwrap();
    let outline = store.create_task(lane(&store, &book.id, TaskStatus::Todo).id, "Outline".into(), false).unwrap();
    store.add_link(first.id.clone(), LinkKind::Blocks, second.id).unwrap();
    store.add_link(first.id.clone(), LinkKind::Evidence, "https://example.com".into()).unwrap();
    store.add_link(outline.id, LinkKind::Relates, first.id).unwrap();
    store
}

fn all_links_of(store: &ProjectStore) -> Vec<(LinkKind, String)> {
    let mut found: Vec<_> = store
        .projects(true)
        .unwrap()
        .iter()
        .flat_map(|p| store.tasks(p.id.clone()).unwrap())
        .flat_map(|t| store.links(t.id).unwrap())
        .map(|l| (l.kind, format!("{:?} {}{}", l.direction, l.display_id, l.target_ref)))
        .collect();
    found.sort_by_key(|(_, text)| text.clone());
    found
}

#[test]
fn export_round_trip_keeps_links_and_the_format_version() {
    let source = linked_store();
    let json = source.export_json().unwrap();
    assert!(json.contains("\"version\": 14") && json.contains("\"links\""));
    let target = ProjectStore::open(IN_MEMORY.into()).unwrap();
    target.import_json(json.clone(), ImportMode::Replace).unwrap();
    assert_eq!(all_links_of(&target), all_links_of(&source));
    assert_eq!(all_links_of(&target).len(), 5);
    // Importing again over the same ids keeps one of each.
    target.import_json(json, ImportMode::Merge).unwrap();
    assert_eq!(all_links_of(&target).len(), 5);
}

#[test]
fn files_without_links_import_and_stores_without_links_leave_the_field_out() {
    let plain = seeded_store().export_json().unwrap();
    let target = linked_store();
    target.import_json(plain, ImportMode::Merge).unwrap();
    assert_eq!(all_links_of(&target).len(), 5, "a merge without links leaves existing links alone");
    // A version 8 file exported before links existed has no such field at all.
    target.import_json(include_str!("../../../../samples/sample-data.json").into(), ImportMode::Replace).unwrap();
    assert!(all_links_of(&target).is_empty(), "Replace clears links");
}

#[test]
fn project_export_keeps_links_inside_the_project() {
    let source = linked_store();
    let web = source.projects(true).unwrap().remove(0);
    let target = ProjectStore::open(IN_MEMORY.into()).unwrap();
    target.import_json(source.export_project_json(web.id).unwrap(), ImportMode::Replace).unwrap();
    // WEB-1 blocks WEB-2 and has evidence; BOO-1's link to WEB-1 starts outside the project.
    assert_eq!(all_links_of(&target).len(), 3);
    // The other project's export drops its link to an item that is not in the file.
    let book = source.projects(true).unwrap().remove(1);
    let alone = ProjectStore::open(IN_MEMORY.into()).unwrap();
    alone.import_json(source.export_project_json(book.id).unwrap(), ImportMode::Replace).unwrap();
    assert!(all_links_of(&alone).is_empty());
}

#[test]
fn imported_links_that_dangle_or_do_not_fit_are_dropped() {
    let source = linked_store();
    let mut file: serde_json::Value = serde_json::from_str(&source.export_json().unwrap()).unwrap();
    let task = file["tasks"][0]["id"].as_str().unwrap().to_string();
    let links = file["links"].as_array_mut().unwrap();
    let bad = |kind: &str, item: Option<&str>, reference: Option<&str>, source: &str| {
        serde_json::json!({ "id": crate::db::new_id(), "kind": kind, "source_id": source,
            "target_item": item, "target_ref": reference, "created_at": 1 })
    };
    links.push(bad("blocks", Some("missing"), None, &task));
    links.push(bad("blocks", None, Some("ref"), &task));
    links.push(bad("evidence", Some(&task), None, &task));
    links.push(bad("blocks", Some(&task), None, &task));
    links.push(bad("evidence", None, Some("   "), &task));
    links.push(bad("blocks", Some(&task), None, "missing"));
    let target = ProjectStore::open(IN_MEMORY.into()).unwrap();
    target.import_json(file.to_string(), ImportMode::Replace).unwrap();
    assert_eq!(all_links_of(&target), all_links_of(&source));
}

#[test]
fn a_version_9_export_with_links_still_imports() {
    let source = linked_store();
    let mut file: serde_json::Value = serde_json::from_str(&source.export_json().unwrap()).unwrap();
    // What the last build before version 13 wrote: version 9, links keyed by source_id, nothing about outside links.
    file["version"] = serde_json::json!(9);
    file.as_object_mut().unwrap().remove("outside_links");
    for link in file["links"].as_array_mut().unwrap() {
        let object = link.as_object_mut().unwrap();
        let source = object.remove("source_item").unwrap();
        object.insert("source_id".into(), source);
    }
    let target = ProjectStore::open(IN_MEMORY.into()).unwrap();
    target.import_json(file.to_string(), ImportMode::Replace).unwrap();
    assert_eq!(all_links_of(&target), all_links_of(&source));
    assert_eq!(all_links_of(&target).len(), 5);
}
