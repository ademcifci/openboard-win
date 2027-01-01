# Working with OpenBoard tasks

OpenBoard is a local project manager. You can read and change its work items with the `openboard`
command, or with its MCP server (`openboard mcp`). Both use the same rules as the app, every change
shows in the app within a second, and each edit is kept in the task's History.

## Model preferences

- Use GPT-6.2 Sol for planning.
- Use GPT-6.1 Terra or GPT-6 Luna for implementation and tests.
- Apply these preferences when the client supports model selection or
  subagent routing. Otherwise, continue with the active model.
- Use ponytail for agents and subagents alike

## Names

- Projects have a key: `WEB`. Use it wherever a project is asked for (the name works too).
- Tasks have an id: `WEB-12` (project key, dash, number). Ids never change.
- Status is a lane. Use the lane name ("In Progress", "Review") or a status word:
  `backlog`, `todo`, `doing`, `done`. A project may have several lanes of one status.
- Labels and modules are named per project. Unknown names are refused with the list of real ones;
  run `openboard projects` to see them, or create them with `label-add` / `module-add` (`create_label` / `create_module`).
- Priority: `none`, `low`, `medium`, `high`, `urgent`. Type: `task`, `bug`, `feature`, `improvement`.
- Due dates are `YYYY-MM-DD`.

## Command

Task commands print JSON. Errors go to stderr with exit code 1 and say what to fix. The server writes status to stderr.

```
openboard projects                                  projects, keys, lanes, labels, modules
openboard backup <new-file>                         consistent SQLite snapshot; never overwrites a file
openboard repository WEB /absolute/path/to/repo     link local working tree (empty path unlinks)
openboard tasks WEB [--status doing] [--label Bug] [--module Launch] [--blocked | --unblocked]
              [--parent WEB-1] [--all] [--archived] [--agent claude] [--session working]
                                                    open work items in board order (--blocked shows only blocked items,
                                                    --unblocked only open items with no open blocker,
                                                    --parent filters subtasks,
                                                    --all adds done, --archived lists the archived ones instead)
openboard next [WEB] [--label Bug] [--module Launch] top open To Do item by priority, due date, and position
                                                    (skips items blocked by an unfinished one)
openboard show WEB-12                               one item with notes, links, attachments, and change history (each entry includes `actor`)
openboard search "header bug" [--limit 20]          search every project
openboard add WEB "Title" [--notes …] [--status todo] [--priority high] [--type bug]
              [--commit-id abc1234]
              [--due 2026-12-01] [--label Bug] [--label Design] [--module Launch] [--parent WEB-1] [--top]
openboard label-add WEB "Perf" [--color orange]     create a label in a project
openboard module-add WEB "Checkout" [--description …] create a module in a project
openboard label-edit WEB Bug [--name …] [--color …] rename or recolor a label
openboard module-edit WEB Launch [--name …] [--description …]
openboard project-add "Mobile App" [--key APP] [--icon …] [--color teal]
openboard project-edit WEB [--name …] [--key …] [--icon …] [--color …] [--notes …]
openboard lane-add WEB Review --status doing [--index N]
                                                    a board lane (todo, doing, done); N counts from
                                                    0 after the backlog
openboard lane-edit WEB Review [--name …] [--status …] [--index N]
                                                    tasks in it follow a new status
openboard edit WEB-12 [--title …] [--notes …] [--append-notes …] [--status doing]
              [--priority …] [--type …] [--due 2026-12-01 | --no-due]
              [--commit-id abc1234 | --no-commit-id]
              [--label …]… [--add-label …] [--remove-label …] [--module … | --no-module]
              [--parent WEB-1 | --no-parent]
              [--agent-session blocked | working --agent claude --claim KEY]
openboard claim WEB-12 --agent claude [--force]     take it before you start: moves it to In Progress;
                                                    prints the claim KEY, yours alone
openboard release WEB-12 [--agent claude --claim KEY]
                                                    hand it back unfinished, for another agent
openboard move WEB-12 "In Progress"                 same as edit --status
openboard done WEB-12                               move to the Done lane
openboard time WEB-12                               list logged time entries and total
openboard time-log WEB-12 30m [--note …]            log time spent (30m, 1h30m, 90s)
openboard time-start WEB-12 [--note …]              start a timer; one runs at a time, so another one stops
                                                    first (done and archive stop it too)
openboard time-stop WEB-12                          stop the running timer and log its time
openboard time-delete WEB-12 <entry-id>             delete a time entry by its id from `time`
openboard archive WEB-12                            hide it from the board; kept, with its history
openboard restore WEB-12                            bring an archived item back to its lane
openboard history WEB-12 [--actor codex]            the item's History; each entry has a `change` id
openboard history WEB [--actor codex]               History of the project, its lanes, labels, modules
openboard restore-change t12                        set back the value that History entry set, as a
                                                    new edit (brings back an item deleted elsewhere)
openboard link WEB-12 blocks WEB-15                 link items (`blocks`, `relates`) or add `evidence` (<url-or-path>)
openboard unlink WEB-12 <link-id>                   remove a link by its id from `show`
openboard attach WEB-12 /path/to/file [--name …]    copy a local file (up to 100 MB) onto an item
openboard attachments WEB-12                        list an item's attachments with `path` and `exists`
openboard detach WEB-12 <attachment-id>             remove an attachment by its id from `show` or `attachments`
openboard connect WEB-12 github "o/r#24" [--url …]  for connectors (command only): tie an item to one
                                                    outside item per connector (again moves it)
openboard connections [WEB-12] [--connector github] [--outside-id "o/r#24"]
                                                    outside links; with --outside-id, the item it's tied to
openboard connect-state WEB-12 github '{"title":"…"}'
                                                    what both sides last agreed on ('' clears)
openboard disconnect WEB-12 github                  untie it; nothing changes over there
openboard delete WEB-12 --yes                       delete for good (no undo); prefer archive
openboard export [FILE] [--project WEB]             all data, or one project, as an export file
                                                    (printed when there is no FILE)
openboard import FILE [--replace --yes]             add an export file's items (same ids are
                                                    overwritten); --replace deletes everything first;
                                                    attached files come back from `attachments/`
                                                    beside FILE or from the app's backups
openboard import-file WEB export.csv                import Jira CSV, Linear CSV, or GitHub gh JSON offline
openboard changes [--since SEQ] [--follow] [--skip-device ID] [--connector NAME]
                                                    every change after SEQ, one JSON line each
                                                    (--follow keeps printing new ones; leave out
                                                    what device ID made), for sync and connectors;
                                                    --connector starts at its saved position and
                                                    leaves out its own writes (OPENBOARD_ACTOR=NAME)
openboard connector-state github [--position SEQ] [--set KEY=VALUE]… [--unset KEY]… [--clear]
                                                    what a connector keeps on this device: its place
                                                    in the feed and small values (not synced or
                                                    exported); in a batch it saves with the writes
openboard apply < CHANGES                           apply change lines from another device: per
                                                    field the newest edit wins, older ones are kept
                                                    in History
openboard batch < CALLS                             many calls, one transaction: JSON lines like
                                                    {"tool": "update_task", "args": {"id": "WEB-12", …}};
                                                    "$1.id" is call 1's answer's id; the first failure
                                                    saves nothing (no delete, detach, export, or import)
openboard connector list | show ID                  installed connectors, their settings and last run
openboard connector add FOLDER [--yes]              shows what it asks for; --yes adds it (an update
                                                    keeps its settings and secrets)
openboard connector set ID KEY [VALUE] [--project P] [--unset]
                                                    a setting; a secret is read from stdin
openboard connector enable|disable ID [--project P] turn it, or its work for a project, on or off
openboard connector every ID 10m|"0 9 * * 1-5"|default
                                                    run a scheduled connector less often, or at the
                                                    times of a cron line (local time)
openboard connector run ID [--check | --options NAME | --action ID [--input PATH]]
openboard connector log ID | remove ID --yes
openboard connector serve                           run turned-on connectors by their mode until stopped
                                                    (when the app isn't open; one of the two at a time)
openboard mcp                                       run as an MCP server on stdin and stdout
openboard serve [--bind 127.0.0.1:8787] [--web-root <directory>] [--iroh]
                                                    serve sync and optional web files (serve feature)
```

A connector is a folder with `connector.json` and a program, kept beside the store (`Connectors/`).
When it runs, it gets `OPENBOARD` (this command), `OPENBOARD_STORE`, `OPENBOARD_CONNECTOR`, and
`OPENBOARD_ACTOR` set to its id, its settings as JSON on stdin, and may only make the calls its
permissions allow (`read`, `write-tasks`, `links`, `create`, `delete`, `apply`).

Notes are Markdown (headings, lists, `- [ ]` checklists, quotes, code, bold, italic, links); the app shows them formatted.

Attachments are local copies (up to 100 MB) stored in `attachments/` beside the database; `attachments` and `show` include each file's `path` and `exists` flag, and `detach` / `remove_attachment` refuse ids from another item.

Link each project to a local Git working tree in Project Settings or with `openboard repository`. Commit IDs resolve to a full commit hash and Git's exact committer timestamp (ISO 8601 with timezone). The timestamp is read-only; only its visibility changes. The UI shows seven characters and copies the full hash; agent output and exports retain the full hash. `--no-commit-id` unlinks the commit and clears its derived timestamp. Repository paths are machine-local and excluded from exports. Existing resolved commits remain readable when the repository is offline.

`--label` repeats; on `edit` it replaces all labels, while `--add-label` and `--remove-label`
change some. `--append-notes` adds a paragraph to the notes; prefer it to rewriting `--notes`.
Each change records an `actor` in History: set `OPENBOARD_ACTOR` on the CLI (defaults to `"cli"`),
while MCP records the client's `clientInfo.name` and app edits record `""`.

## MCP

Add it to Claude Code with `claude mcp add openboard -- openboard mcp`. Tools: `set_project_repository`, `list_projects`,
`list_tasks`, `next_task`, `get_task`, `search_tasks`, `create_task`, `create_tasks`, `create_label`, `create_module`,
`update_task`, `claim_task`, `release_task`, `log_time`, `start_timer`, `stop_timer`, `list_time`, `archive_task`, `restore_task`, `link_task`, `unlink_task`,
`list_attachments`, `add_attachment`, `remove_attachment`, `get_history`, `restore_change`. They take the same fields as the command, in snake_case (`append_notes`,
`add_labels`, `include_done`, `archived`, `agent_session`, `blocked`). There is no delete tool: archive instead, which
the user can undo in the app. Export, import, connector links (`connect` and the rest), and creating or editing
projects and lanes (and editing labels and modules) are on the command only;
`get_task` shows an item's `outside_links`.

## Claiming work

When more than one agent works on a board, claim an item before you start, so no other agent takes
it. `claim_task` with your agent name (`claude`, `codex`; letters, digits, `.`, `-`, `_`) moves the
item to In Progress and marks it `working` for you; task details show who holds it. The answer has a
`claim` key, given only to you: keep it for as long as you hold the item, and never use a key you
didn't get from your own claim. Another session with the same agent name has its own key, so it
can't take or change your claim. If another agent or session holds the item, the claim is refused:
pick another item. Set `agent_session` to `blocked` (with your `agent` and `claim`) when you're stuck
and keep the item; claiming it again with your `claim`, or setting `working`, goes on. When you
finish, move it to `done`, which ends the claim; to stop without finishing, `release_task` it with
your `agent` and `claim`. `force` takes over an item another agent or session left behind (a lost
key included); use it only when the user asks. To see what you hold, list your items with `agent`
and `session`.

Claims are atomic only within one store. PCs that have not synced can both claim the same item;
a later sync resolves the conflicting fields, but cannot stop both agents from starting work.

## Good habits

- Read before you write: `show` the task, or `tasks` the lane, so you don't duplicate work.
- Keep titles short and put detail in notes. Add what you did with `append_notes`.
- Before starting work, `tasks WEB --unblocked` lists what nothing is holding up.
- Claim a task (or move it to `doing`) when you start it and move it to `done` when it's finished.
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
  - `src/feed.rs` the change feed (every edit writes a row; `openboard changes` and connectors read it), `src/clock.rs` edit clocks, `src/apply.rs` applying a change from another device or a connector, `src/restore.rs` restore a History entry, `src/git.rs` commit lookup for a linked repository, `src/connector/` connectors (manifest, runner, scheduler, secrets; `CONNECTORS.md`). `src/sync/` is our own sync (`PROTOCOL.md`); it writes rows directly, so what arrives by sync is not in the change feed.
  - `src/agent.rs` what agents use: tools (`list_projects`, `list_tasks`, `get_task`, `search_tasks`, `create_task`, `update_task`, `claim_task`, `release_task`, `archive_task`, `restore_task`, `link_task`, `unlink_task`, `get_history`, `restore_change`, plus `delete_task` for the command only: agents archive instead) that take names people see (`WEB-12`, lane names, label names), the MCP handler, and the command-line parser. `src/bin/openboard.rs` is the `openboard` command (`openboard mcp` serves MCP on stdio). The first part of `AGENTS.md` (above its marker line) is the guide built into the binary (`openboard help`, MCP `instructions`), so keep it in step with the tools.
- `windows/` the app: WinUI 3 (`OpenBoard.Win`) over the same Rust core through a small C interface (`core/src/ffi.rs`, called from `OpenBoard.Core`), not UniFFI. It is native to Windows, not a copy of the Mac app (`CLAUDE.md`). `windows/PARITY.md` lists every feature, where it lives and how it is tested; `windows/README.md` has the build, test and release commands. Where things are: `MainWindow.xaml(.cs)` the shell, title bar, sidebar and palette routing; `AppSession.cs` shared state and the store poll; `BoardPage*.cs` board, list, card menu and drag; `TaskPanelPage` the panel; `LiveMarkdownNotesControl`, `MarkdownPreview`, `OpenBoard.Shell/CodeTokens.cs` (per-language code colours), `ChecklistText`, `ListContinuation` the notes; `ShellNoticeBar` the title-bar notice; `Themes/` and `Design/` the styles. Release: `windows/VERSION` (stamped into the exe as its version; `package.ps1` also stamps the release date that About shows), `package.ps1 [-Installer] [-Msi]`, `installer/` (Inno Setup and WiX).
- `samples/sample-data.json` is an export file with test data (5 projects, cycles, modules, labels). A Rust test imports it, so keep it in step with the export format.
- Agent claims: a task's `agent` and `agent_session` (`working`, `blocked`, `idle`, or empty) change only through `claim_task`, `release_task`, and `set_agent_session` in `store.rs`, which take an expected owner (agent name and claim key) and check it inside the transaction. The claim key (`agent_claim`, made by `claim_task` and cleared when the claim ends) tells apart two sessions with one agent name; only the `claim_task` answer shows it, and it is never exported or sent over the C ABI. Every agent is its own process with its own connection, so the store opens its connection with `BEGIN IMMEDIATE` as the default: a write transaction takes the file's write lock before it reads, and a store method that changes tasks, lanes, or their order reads what it changes inside its transaction. `upsert_task` leaves both columns alone on an existing row, so a save from an older copy can't undo a claim. Every path that finishes or archives a task (moves, lane retypes and deletes, archive) ends its claim through `end_claim_if_finished`. Import keeps a claim live in the store, brings a file's held claims in as `idle`, and drops invalid names.
- Lanes: every project has one Backlog lane plus board lanes typed To Do, In Progress, or Done. A task's status is always its lane's type; Rust keeps them in sync.
- `mac-reference/` the original Mac app, its website and its Mac-only build and test scripts, archived. Nothing in `windows/` or `core/` depends on it; its code map is `mac-reference/AGENTS.md`.

## Toolchain

- Rust (stable, via `rustup`), the .NET 10 SDK and Windows 10 1809 or later. Inno Setup 6 or later is needed only for `package.ps1 -Installer`; WiX for the MSI comes from NuGet.
- Run cargo from inside `core/`. `core/.cargo/config.toml` and `core/uniffi.toml` are for the Mac build and do nothing on Windows.

## Build and check

- Rust tests: `cd core && cargo test`. Every rule gets a test here first. The core is formatted with `cargo fmt` (`core/rustfmt.toml`) and has no clippy warnings; CI checks both (`cargo clippy --all-targets -- -D warnings`).
- From `windows/`, `.\build.ps1` builds (Rust core, then the app; warnings are errors). A Windows change is done when `cargo test` passes, the build is clean, `.\tools\test-vm.ps1` passes (Release build; the smoke, keys, narrow, seedtwo, corrupt, mcp and installers suites run in the Hyper-V VM, because `win-keys.ps1` drives the real mouse and keyboard), and you looked at the result on screen; `PresetCheck` and `BackupCheck` (`dotnet run --project tools\...`) check pure logic and backups; `win-installers.ps1` really installs and removes the installers after `package.ps1 -Installer -Msi`. The Windows FFI opens a connection per call, so the change token the app polls (`board_json`'s `data_version`) comes from one long-lived connection per store (`watched_data_version` in `core/src/ffi.rs`): `PRAGMA data_version` means nothing on a fresh connection, so keep it, and its test. Tests use temporary stores and preferences; never touch `%LOCALAPPDATA%\OpenBoard`.

## Rules

- New fields get a migration appended to `MIGRATIONS` in `db.rs` with a default value, so existing data keeps loading. Migrations run with foreign keys off and must pass `foreign_key_check`, and the store is copied to `<store>.before-schema-N.sqlite` first. `MIGRATIONS` is exactly upstream's list, in its order and numbering (core merged from upstream in one go): take its new migrations as they come and never put one of ours between them. The one thing outside it is `rename_item_link_source` (stores we shipped before the merge named the link column `source_id`). Export `VERSION` and `ItemLink` are upstream's too. Bump the export `VERSION` in `transfer.rs` when the file shape changes, and keep importing older versions.
- Design to 800 x 600 effective pixels at the smallest. Use Fluent controls and the system accent. Every action has a menu item and a shortcut; plain-key shortcuts (Delete, F2, digits) must not fire while a text box has focus (`IsTyping()`). One dialog at a time (`ShellDialogs`). The `TitleBar` control marks its slots clickable once, so anything interactive placed in the title bar needs its own clickable region (see `UpdateNoticePlacement`). Installers are per user, never delete the user's projects, and keep `AppId` (Inno Setup) and `UpgradeCode` (WiX) unchanged.
