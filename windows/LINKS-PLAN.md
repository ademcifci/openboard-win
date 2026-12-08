# Plan: item links (upstream issue igorsyrbu/openboard#28)

Status: planned, nothing built. Issue: "Link work items to each other and to evidence (blocks, relates to, evidence)". Upstream has no comments, branches or PRs on it, and neither the Mac reference nor upstream implements links.

## Goal

Typed links between work items, or from an item to a URL or file path. The card badge only informs; it never stops anything.

## Decisions (defaults, to confirm)

- Kinds: `blocks`, `relates`, `evidence`. "Blocked by" is the same `blocks` link read from the other end.
- The kind decides the target: `evidence` points to a reference (URL or path); `blocks` and `relates` point to an item. The CLI and MCP never guess.
- Rules live in the core: no self-links, no duplicates, no `blocks` cycles. A `relates` link is a duplicate if the reverse link exists.
- Links may cross projects (display ids like WEB-12 already resolve anywhere).
- **Blocked** = at least one incoming `blocks` link whose source is not done and not archived. Core computes it so CLI, MCP and app agree.
- Archiving keeps links; permanent delete removes them (`ON DELETE CASCADE`). Task upserts use `ON CONFLICT DO UPDATE`, so saving or importing never cascades links away.
- History: each add/remove writes an entry on both tasks when the target is an item (field `link`, e.g. "blocks WEB-14" / "blocked by WEB-12"; removal puts the text in the old value).
- Shortcut for Add link: Ctrl+L (unused today; notes is a plain TextBox). Fallback Ctrl+Shift+L.

## Data model (`core/src/db.rs`)

Append `add_item_links` as the LAST entry of `MIGRATIONS` (schema 9):

```sql
CREATE TABLE item_link (
  id TEXT PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('blocks','relates','evidence')),
  source_id   TEXT NOT NULL REFERENCES task(id) ON DELETE CASCADE,
  target_item TEXT REFERENCES task(id) ON DELETE CASCADE,
  target_ref  TEXT,
  created_at  INTEGER NOT NULL,
  CHECK ((target_item IS NOT NULL) + (target_ref IS NOT NULL) = 1),
  CHECK ((kind = 'evidence') = (target_ref IS NOT NULL)),
  CHECK (target_item IS NULL OR target_item <> source_id)
);
CREATE UNIQUE INDEX item_link_unique ON item_link (source_id, kind, coalesce(target_item, target_ref));
CREATE INDEX item_link_by_target ON item_link (target_item);
```

- Cycle check: a recursive CTE follows `blocks` edges from the target and fails if it reaches the source.
- Reference check (`model.rs`): trimmed, not empty, at most 2048 characters, no control characters. Whether the URL or path exists is out of scope.
- `model.rs`: `LinkKind` (`as_str`/`parse`), `ItemLink`, `LinkView {id, kind, direction out|in, task_id, display_id, title, done, archived, target_ref}`.
- `store.rs`: `add_link` (one transaction: checks + history), `remove_link`, `links(task_id)` (both directions), `blocked_counts(project_id)` (one query).
- `transfer.rs`: `VERSION` 9, `#[serde(default)] links` in `ExportFile`; Replace deletes `item_link`; import drops links whose source or target is missing (like pins), `INSERT OR IGNORE` for duplicates; project export keeps links whose source is in the project and drops item targets in other projects; v8 files still import.

## API surface

- CLI and MCP (`core/src/agent.rs`, the built-in guide above the marker line, `AGENTS.md`):
  - `openboard link WEB-12 blocks|relates WEB-14`, `openboard link WEB-12 evidence <url-or-path>`
  - `openboard unlink WEB-12 <kind> <target>` (by the triple, no link ids exposed)
  - `openboard tasks WEB --blocked`
  - MCP tools `link_tasks`, `unlink_tasks`; no other delete. `get_task` gains `links`; `list_tasks` gains `blocked: n` and a `blocked` filter.
- FFI (`core/src/ffi.rs`): `openboard_task_links_json`, `openboard_add_link`, `openboard_remove_link` (both return `board_json`); `BoardJson` gains `blocked: {task_id: n}`.
- C# (`windows/OpenBoard.Core`): `LinkModels.cs`, `StoreClient.LoadLinks/AddLink/RemoveLink`, `NativeMethods.cs`, `StoreJsonContext.cs`, `BoardSnapshot.Blocked`.

## UI (Windows-native)

- Task panel Details tab, between Labels and Notes (`TaskPanelPage.xaml(.cs)`): "Links" heading; groups Blocked by, Blocks, Related, Evidence. Each item row is a subtle Button ("WEB-14 Fix header") that selects that item (switching project if needed), with a Remove button named "Remove link: blocked by WEB-9 Fix header". An "Add link…" button closes the section.
- Evidence rows: http(s) opens in the browser (`Launcher`); a file path only offers Show in Explorer (`explorer /select`), never ShellExecute (agents can write references).
- `AddLinkDialog.cs` (via `DialogChrome` and `ShellDialogs`, one dialog at a time): kind ComboBox (Blocks / Blocked by / Relates to / Evidence; "Blocked by" swaps source and target); items use an AutoSuggestBox over `StoreClient.Search` (like `CommandPaletteDialog`); evidence uses a TextBox plus Browse… (`FileOpenPicker`); core errors shown inline as text.
- Card badge (`BoardPage.Drag.cs` `BuildCardContent`, `BoardPage.List.cs`): a "Blocked" text chip with an icon (`TaskChrome.CreateTextChip`), so not colour alone; tooltip "Blocked by WEB-9, WEB-10". First in the chips row so it is not clipped at 800 px or in compact density. `BoardNav.CardName` gains `blockedBy` and appends ", blocked by N".
- Commands: Task menu "Add link…" (Ctrl+L), card `...` menu (`BoardPage.Menu.cs`), palette `task-add-link` (`PaletteCommands.ForContext`, routed in `MainWindow.Dialogs.cs`). All act on `CommandTarget()`.

## Keyboard and accessibility

- Link rows are ordinary Buttons in tab order; hover, focus and High Contrast come from the shared button style.
- Focus rules (add to `windows/FOCUS.md`): add link from board/menu/palette = `Keep` (focus stays on the same card; the badge appears on the target card); add from the panel = focus the new row's link button; remove link = next row, else previous, else "Add link…" (pure helper `LinkFocus.After(index, count)` in `OpenBoard.Shell`).
- "Link added" / "Link removed" announced through the panel status text as a polite live region.

## Tests per layer

- cargo: add and list both directions; self-link, duplicate, reversed `relates`, 3-node `blocks` cycle refused; kind/target CHECKs; reference validation; archive keeps and delete removes; blocked counts ignore done/archived blockers; history on both tasks; v8 store migrates to 9; export/import round trip, v8 file imports, project export filtering, Replace clears links; agent link/unlink, `--blocked`, parser, MCP tool list; ffi test (add link, `blocked` in `board_json`).
- xunit (`windows/tests/OpenBoard.Shell.Tests`): StoreClient add/load/remove over the real core; `CardName` with blocked; `LinkFocus`.
- Self-test: new `CheckLinksAsync` (badge text and accessible name in both layouts and compact density; panel rows; focus after remove; never the menu bar).
- win-keys: "Ctrl+L adds a blocks link", "Remove a link with the keyboard", badge on the 800 px subset. `win-mcp-smoke.ps1`: call `link_tasks`.

## PRs

1. Core + CLI + MCP + `AGENTS.md` (about 700 lines, half tests). `db.rs`, `agent.rs` and `transfer.rs` are byte-identical or near-identical to upstream main, so this part can go upstream.
2. FFI + app + docs (PARITY, FOCUS, README shortcuts) (about 900 lines). Store and FFI are ours.

## Risks

- Schema number clash: if upstream lands another migration as schema 9, stores and exports from the two forks stop matching. Comment on #28 before merging, or land upstream first.
- Future sync: two machines can each add one side of a `blocks` cycle. Merge must tolerate it; the badge still works.
- History text holds display ids, so it reads stale after a project key rename. Acceptable.

## Order

Links come before sync because they are small and sync has to cover `item_link` (sync plan is separate and not written down yet).
