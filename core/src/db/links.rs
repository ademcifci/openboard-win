use super::*;
use crate::model::{LinkDirection, LinkView};

/// The task's links in both directions, oldest first.
pub(crate) fn links_of(conn: &Connection, task_id: &str) -> Result<Vec<LinkView>, CoreError> {
    let sql = "SELECT l.id, l.kind, l.source_item = ?1, o.id, o.project_id, p.key || '-' || o.number, o.title,
                      o.status = 'done', o.archived_at IS NOT NULL, l.target_ref
               FROM item_link l
               LEFT JOIN task o ON o.id = CASE WHEN l.source_item = ?1 THEN l.target_item ELSE l.source_item END
               LEFT JOIN project p ON p.id = o.project_id
               WHERE l.source_item = ?1 OR l.target_item = ?1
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
pub(crate) fn blocked_counts(conn: &Connection, project_id: &str) -> Result<HashMap<String, u32>, CoreError> {
    let counts = conn
        .prepare_cached(
            "SELECT l.target_item, COUNT(*) FROM item_link l
             JOIN task s ON s.id = l.source_item
             JOIN task t ON t.id = l.target_item
             WHERE l.kind = 'blocks' AND t.project_id = ?1 AND s.status <> 'done' AND s.archived_at IS NULL
             GROUP BY l.target_item",
        )?
        .query_map([project_id], |row| Ok((row.get(0)?, row.get(1)?)))?
        .collect::<Result<_, _>>()?;
    Ok(counts)
}
