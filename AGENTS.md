# Working with OpenBoard tasks

OpenBoard is a local project manager. You can read and change its work items with the `openboard`
command, or with its MCP server (`openboard mcp`). Both use the same rules as the app, every change
shows in the app within a second, and each edit is kept in the task's History.

## Names

- Projects have a key: `WEB`. Use it wherever a project is asked for (the name works too).
- Tasks have an id: `WEB-12` (project key, dash, number). Ids never change.
- Status is a lane. Use the lane name ("In Progress", "Review") or a status word:
  `backlog`, `todo`, `doing`, `done`. A project may have several lanes of one status.
- Labels and modules are named per project. Unknown names are refused with the list of real ones;
  run `openboard projects` to see them. Agents can't create labels or modules.
- Priority: `none`, `low`, `medium`, `high`, `urgent`. Type: `task`, `bug`, `feature`, `improvement`.
- Due dates are `YYYY-MM-DD`.

## Command

Every command prints JSON. Errors go to stderr with exit code 1 and say what to fix.

```
openboard projects                                  projects, keys, lanes, labels, modules
openboard tasks WEB [--status doing] [--label Bug] [--module Launch] [--all] [--archived]
              [--blocked | --unblocked]             open work items in board order (--all adds done,
                                                    --archived lists the archived ones instead,
                                                    --unblocked only open items with no open blocker,
                                                    --blocked only open items that have one)
openboard show WEB-12                               one item with notes, links, and change history
openboard search "header bug" [--limit 20]          search every project
openboard add WEB "Title" [--notes …] [--status todo] [--priority high] [--type bug]
              [--due 2026-12-01] [--label Bug] [--label Design] [--module Launch] [--top]
openboard edit WEB-12 [--title …] [--notes …] [--append-notes …] [--status doing]
              [--priority …] [--type …] [--due 2026-12-01 | --no-due]
              [--label …]… [--add-label …] [--remove-label …] [--module … | --no-module]
openboard move WEB-12 "In Progress"                 same as edit --status
openboard done WEB-12                               move to the Done lane
openboard archive WEB-12                            hide it from the board; kept, with its history
openboard restore WEB-12                            bring an archived item back to its lane
openboard link WEB-12 blocks WEB-14                 WEB-12 blocks WEB-14 (WEB-14 is blocked until WEB-12 is done)
openboard link WEB-12 relates WEB-14                the two are related
openboard link WEB-12 evidence <url-or-path>        point to proof: a URL or a file path
openboard unlink WEB-12 blocks WEB-14               remove that link (same kind and target)
openboard delete WEB-12 --yes                       delete for good (no undo); prefer archive
openboard mcp                                       run as an MCP server on stdin and stdout
```

Notes are Markdown (headings, lists, `- [ ]` checklists, quotes, code, bold, italic, links); the app shows them formatted.

Links: `blocks` and `relates` join two items (they may be in different projects), `evidence` points to
a URL or file path. Refused: an item linked to itself, a duplicate, and `blocks` loops. An item is
*blocked* while an item that blocks it is neither done nor archived; each item in `tasks` shows
`blocked`, the number of such blockers, and `show` lists `links` as `blocks`, `blocked_by`,
`relates`, and `evidence`. Archiving an item keeps its links; deleting it removes them. A link
is only information: nothing stops you from starting a blocked item.

`--label` repeats; on `edit` it replaces all labels, while `--add-label` and `--remove-label`
change some. `--append-notes` adds a paragraph to the notes; prefer it to rewriting `--notes`.

## MCP

Add it to Claude Code with `claude mcp add openboard -- openboard mcp`. Tools: `list_projects`,
`list_tasks`, `get_task`, `search_tasks`, `create_task`, `update_task`, `archive_task`,
`restore_task`, `link_tasks`, `unlink_tasks` (`id`, `kind`, `target`; `list_tasks` also takes
`blocked: true | false`). They take the same fields as the command, in snake_case (`append_notes`,
`add_labels`, `include_done`, `archived`). There is no delete tool: archive instead, which the user
can undo in the app.

## Good habits

- Read before you write: `show` the task, or `tasks` the lane, so you don't duplicate work.
- Keep titles short and put detail in notes. Add what you did with `append_notes`.
- Before starting work, `tasks WEB --unblocked` lists what nothing is holding up.
- Move a task to `doing` when you start it and to `done` when it's finished.
- The data is the user's own. To get rid of a duplicate or dropped item, archive it; delete only
  when the user asks.

## Where the data is

`~/Library/Application Support/OpenBoard/OpenBoard.sqlite`. Pass `--store <path>` or set
`OPENBOARD_STORE` to use another file, for example a copy in `/tmp` for trying things out.

<!-- The app's built-in guide (`openboard help`, the MCP server's instructions) ends above this line. -->

# Working on OpenBoard's code

For agents and people changing OpenBoard itself. A native Windows project manager for one person: a WinUI 3 app
(`windows/`) over a Rust core (`core/`), local SQLite data, no server. The Mac app this started from, by igorsyrbu,
is kept in `mac-reference/` (see its README) to read, not to edit or build; do not copy its Mac-only chrome
(`CLAUDE.md`).

## Layout

- `core/` Rust crate `openboard-core`: models, rules, SQLite (`rusqlite`, bundled), JSON export and import. All logic and validation live here.
  - `src/store.rs` the `ProjectStore` object exported to Swift; task edits record a `TaskChange` each (the task's history). `src/db.rs` schema migrations and queries. `src/transfer.rs` export and import. `src/search.rs` the ⌘K search: every word must match somewhere (title, notes, id, labels, module, cycle, project), ranked, any script.
  - `src/agent.rs` what agents use: tools (`list_projects`, `list_tasks`, `get_task`, `search_tasks`, `create_task`, `update_task`, `archive_task`, `restore_task`, `link_tasks`, `unlink_tasks`, plus `delete_task` for the command only: agents archive instead) that take names people see (`WEB-12`, lane names, label names), the MCP handler, and the command-line parser. `src/bin/openboard.rs` is the `openboard` command (`openboard mcp` serves MCP on stdio). The first part of `AGENTS.md` (above its marker line) is the guide built into the binary (`openboard help`, MCP `instructions`), so keep it in step with the tools.
- `windows/` the app: WinUI 3 (`OpenBoard.Win`) over the same Rust core through a small C interface (`core/src/ffi.rs`, called from `OpenBoard.Core`), not UniFFI. It is native to Windows, not a copy of the Mac app (`CLAUDE.md`). `windows/PARITY.md` lists every feature, where it lives and how it is tested; `windows/README.md` has the build, test and release commands. Where things are: `MainWindow.xaml(.cs)` the shell, title bar, sidebar and palette routing; `AppSession.cs` shared state and the store poll; `BoardPage*.cs` board, list, card menu and drag; `TaskPanelPage` the panel; `LiveMarkdownNotesControl`, `MarkdownPreview`, `ChecklistText`, `ListContinuation` the notes; `ShellNoticeBar` the title-bar notice; `Themes/` and `Design/` the styles. Release: `windows/VERSION`, `package.ps1 [-Installer] [-Msi]`, `installer/` (Inno Setup and WiX).
- `samples/sample-data.json` is an export file with test data (5 projects, cycles, modules, labels). A Rust test imports it, so keep it in step with the export format.
- Lanes: every project has one Backlog lane plus board lanes typed To Do, In Progress, or Done. A task's status is always its lane's type; Rust keeps them in sync.
- `mac-reference/` the original Mac app, its website and its Mac-only build and test scripts, archived. Nothing in `windows/` or `core/` depends on it; its code map is `mac-reference/AGENTS.md`.

## Toolchain

- Rust (stable, via `rustup`), the .NET 10 SDK and Windows 10 1809 or later. Inno Setup 6 or later is needed only for `package.ps1 -Installer`; WiX for the MSI comes from NuGet.
- Run cargo from inside `core/`. `core/.cargo/config.toml` and `core/uniffi.toml` are for the Mac build and do nothing on Windows.

## Build and check

- Rust tests: `cd core && cargo test`. Every rule gets a test here first. The core is formatted with `cargo fmt` (`core/rustfmt.toml`) and has no clippy warnings; CI checks both (`cargo clippy --all-targets -- -D warnings`).
- From `windows/`, `.\build.ps1` builds (Rust core, then the app; warnings are errors). A Windows change is done when `cargo test` passes, the build is clean, `.\tools\win-smoke.ps1` and `.\tools\win-keys.ps1 -Debug` pass, and you looked at the result on screen. `win-keys.ps1` drives the real mouse and keyboard, so leave the machine alone while it runs; `PresetCheck` and `BackupCheck` (`dotnet run --project tools\...`) check pure logic and backups; `win-installers.ps1` really installs and removes the installers after `package.ps1 -Installer -Msi`. The Windows FFI opens a connection per call, so the change token the app polls (`board_json`'s `data_version`) comes from one long-lived connection per store (`watched_data_version` in `core/src/ffi.rs`): `PRAGMA data_version` means nothing on a fresh connection, so keep it, and its test. Tests use temporary stores and preferences; never touch `%LOCALAPPDATA%\OpenBoard`.

## Rules

- New fields get a migration appended to `MIGRATIONS` in `db.rs` with a default value, so existing data keeps loading. Migrations run with foreign keys off and must pass `foreign_key_check`, and the store is copied to `<store>.before-schema-N.sqlite` first. Item links are the exception: the `item_link` table is created by `ensure_item_links` on every open and takes no schema number, and `links` in the export file is optional, so upstream's own migrations and export version still fit; keep both that way. Bump the export `VERSION` in `transfer.rs` when the file shape changes, and keep importing older versions.
- Design to 800 x 600 effective pixels at the smallest. Use Fluent controls and the system accent. Every action has a menu item and a shortcut; plain-key shortcuts (Delete, F2, digits) must not fire while a text box has focus (`IsTyping()`). One dialog at a time (`ShellDialogs`). The `TitleBar` control marks its slots clickable once, so anything interactive placed in the title bar needs its own clickable region (see `UpdateNoticePlacement`). Installers are per user, never delete the user's projects, and keep `AppId` (Inno Setup) and `UpgradeCode` (WiX) unchanged.
