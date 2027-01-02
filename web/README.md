# OpenBoard on the web

## Local sync listener (under development)

From `full/` (the core with the sync plugin), run `cargo run --features serve -- --store <store-path> serve`. The listener defaults to
`127.0.0.1:8787`; `--bind` accepts another loopback address and port. Set `OPENBOARD_SETUP_SECRET` to a secret of at
least 20 characters, or copy the generated secret printed on first startup. Keep the store outside the web root.
Use an HTTPS reverse proxy for access from another device. Pass `--web-root <directory>` to serve built web files from
a dedicated directory; keep stores, backups, secrets and configuration outside it. The server supports the HTTP sync
API and authenticated WebSocket notices. The browser spike can claim or sign in to this same-origin server and sync
its local store. Projects can be selected and tasks viewed by list or lane with a details and history panel. The task editor
supports title, notes, lane, priority, type, due date, module and labels. In notes, Enter continues Markdown lists,
checklists and quotes (an empty item ends the list). The details panel renders notes as GitHub-flavoured Markdown
(micromark; raw HTML is shown as text). Checklist boxes can be ticked; images show their alt text and only http(s)
links are clickable, as on the desktop. Tasks can be filtered by type, priority and label (several at once: any of the ticked values) and by module, with done tasks hidden or only those due within a week shown. Filters and the Display menu's card options are remembered per project. Search uses the shared core across projects
and tasks (the sidebar box). `Ctrl+K` opens a command palette: about 30 commands (go Home, new project, views, filters, the open project's and the focused task's actions) and the search results in one list, including setting a task's priority, moving it to a named lane and New module.
A task an agent holds shows "Held: name" on its card; Release (card menu, task details or palette) ends the hold, and is refused if this browser has since received a newer claim. An offline release can still override a claim made elsewhere that has not arrived yet. Claiming stays on the desktop and CLI.
On the Kanban board, Up from a lane's first task reaches its Lane actions button; Left and Right move between lanes and Down returns to the tasks.
A task's details show when it was created and completed, and a linked Git commit's short hash and date with a Copy button (linking a commit stays on the desktop). Its History names who made each change and what sync did with it, and has Restore this value on each entry (a new edit, as on the desktop; refused with "changed elsewhere" if the field has a newer entry than the History you are looking at), and its Links show read-only Outside links made by connectors (only http(s) addresses are links). A device that is not synced is reminded to download a backup after a week without one (Settings › Data shows the last). Display › Done lane is Expanded, Collapsed (a rail you can open or drop onto) or Hidden, per project, and each Kanban lane header has a Lane actions button. While editing notes, Preview while editing shows the rendered Markdown under the field (its checkboxes are read only; off by default, per browser).
A project theme set on the desktop (up to three colours, intensity, grain) tints the sidebar; Project › Edit theme… sets the colours, intensity and grain here, with presets and a preview in the dialog. A forced light or dark sidebar chosen on the desktop is drawn but cannot be chosen here; High Contrast turns the tint off. A project with no theme colours is tinted with its own colour. Display › Swimlanes groups the Kanban board into rows by Module, Priority or Label, per project: arrow keys move between rows, and dropping a card in another row changes its module, priority or label (in Label mode a task with several labels shows in several rows). Projects can be reordered, and their name, key and notes edited with conflict detection. Projects and tasks
can be archived and restored, tasks can be deleted (details button or `Delete` on a focused task), and blocks, relates and evidence links can be
added or removed. Project lanes, labels and modules can be created, renamed and deleted. A module can be archived and restored: archived ones sit in an Archived group on the Modules tab and leave the sidebar and pins, but stay in pickers, filters and search. Board lanes can be reordered, and dropping a card onto another places it above or below that card.
Tasks and modules can be pinned and reordered in the project's pinned list.
Parent items are read only: a parent's card shows how many of its direct subtasks are done (archived ones are not
counted; done means a done lane), and the task details name the parent and list the subtasks. Setting a parent stays on
the desktop and CLI.
The interface follows the Windows app's look (`src/app.css`, values from `windows/OpenBoard.Win/Design`): a sidebar
tinted with the project colour, rounded lanes, cards with priority, type, label and due chips, and the task details on
the right. It follows the system's light or dark theme unless Appearance says otherwise; on phones the panes stack with the board after the project list.
New tasks are added from a dialog; due-date fields there and in the editor have the desktop's presets. A project's
colour and icon (the desktop's emoji set, or a colour dot) are set in the header's Project menu (Edit project…) and shown in the sidebar. The
task details have Mark done (also `Ctrl+Enter` on a focused card) and Copy ID, and cards with an open blocker show a
Blocked chip.
Lane status, label color and
module description can also be edited; other management controls are still in progress. Deleting a lane moves its tasks
to a lane chosen by the user.
Kanban cards can be dragged between lanes, or moved without dragging: a card's Task actions menu has Move up, Move down, Move to top, Move to bottom (among the cards shown) and the lane choices, and the lane menu moves whole lanes. Touch screens get 44 px targets for these menus. With a task
focused, arrow keys move between cards, F2 opens its editor and Ctrl+[ or Ctrl+] moves it between lanes. The list and
Kanban views can be filtered by task type and priority.
Export JSON downloads the whole store, and Export project (in the Project menu) downloads one project. Import JSON merges a
file into the store (never replaces it, so a wipe cannot sync to every device) and reports what was added or updated.
The browser remembers the last project, each project's List or Kanban layout and tab and whether the sidebar is hidden (in local
storage, per browser). Hide sidebar / Show sidebar at the top of the content, or `Ctrl+\`, collapses the sidebar (on phones, the
stacked block).
Settings (the sidebar button, or `Ctrl+,`) has pages for General, Board, Appearance, Sync, Data and Shortcuts, and a search box that goes to a setting; the command palette finds settings too. Open on launch, Confirm before deleting a task, Add new tasks to the top of the lane, the
default layout for projects with none remembered, Show modules and labels in the sidebar, and Appearance (System, Light or Dark) are kept per browser.
Data › Load sample data adds five example projects (after asking); when signed in the browser syncs first, and they sync to every device. It will not load them a second time. New project (sidebar button, or `Ctrl+Alt+O`) asks for name, key, colour and icon. The web app does not show cycles; the data stays and syncs.
Each card and list row has a Task actions (`…`) button right after it in tab order, opening a menu (arrow keys, Esc) with Open
details, Edit, Mark done, Pin, Copy ID, Add link, Priority, Lane, Type, Labels, Archive and Delete. `Alt+N` opens New task and
`Ctrl+Shift+L` adds a link to the focused or open task; both are ignored while typing or in a dialog. The Display menu's Done lane shows (Last 7 days, Last 30 days by default, All completed) hides older
done tasks. High Contrast themes get system-colour borders and outlines. The menu closes when the page
scrolls. After a delete, archive or Mark done keyboard focus moves to the next card (else the previous one, else the lane header), and to
the new or restored card after New task or Restore, so a keyboard user keeps their place; quick add stays in its text box.
Home (the sidebar item above the projects, and the start page until a project has been opened) shows a tile per project with
its open and done counts, and the open tasks due within a week or overdue (marked, with the year when it is not this one) across projects. Each project has Overview, Board, Modules and Labels
tabs under its title (remembered per project; a project opens on Board, as on the desktop). Overview shows open, in progress,
overdue and done counts, progress, due soon, recently completed, and labels and modules with done counts; a label or module
opens the Board filtered by it. Modules and labels are managed on their own tabs, while lanes and the
project's fields stay in the Project menu.
A formatting toolbar above the notes field (in the editor and the New task dialog: Bold, Italic, Heading, Quote, Checklist,
Inline code; one tab stop, arrow keys between buttons, `Ctrl+B` and `Ctrl+I` in the field) wraps the selection or prefixes its
lines. Fenced code blocks in notes show their language, a Copy button and the desktop's syntax colours (keywords, strings,
comments, numbers) for light and dark; the code is shown as text, never as markup.
Signing out first syncs, revokes the browser and removes its local store. If the sync cannot finish, local data is kept.
Signed-in devices can be listed, with each one's type (Desktop or Web, once it has signed in with this version) and when it was last seen, and other devices signed out from the Sync section. The sign-in key can also be
rotated there; add the replacement key to an authenticator before signing out.
An interrupted sign-out resumes on the next visit; if local removal fails, clear the site's browser data as instructed.
On a secure origin, the app caches its static assets for offline reopen; API responses are not cached. Changes made
offline sync when the connection returns. The local database is held by one tab at a time; another tab reports that
the store is in use. Browser storage can be cleared by the browser or user, so keep a tested server backup.

For a consistent server snapshot while sync is running, use `openboard --store <store-path> backup <new-file>`.
The destination must not already exist, and its filesystem must support hard links. The command writes a temporary
snapshot beside it and publishes the completed file without replacing an existing one. Keep it in a private directory
outside the web root: the snapshot includes
board data and server authentication state. On Unix the new file is created with owner-only permissions; on Windows
the destination directory must have private ACLs. Back up any separately stored desktop peer credentials as well.
Two different things are called a backup here:

- **JSON export** (Settings › Data): board data only. Importing it merges; it does not roll anything back.
- **Full server snapshot** (the `backup` command): the whole store, including signed-in devices and the sign-in key. Only
  whoever runs the server can make one, so schedule it: see [Scheduled snapshots](shared-hosting/README.md#scheduled-snapshots),
  or on a Windows server run the same `backup` command daily from Task Scheduler. Copy snapshots off that machine, encrypted.

To restore, run the same command in reverse. Practise on a copy first: restore into a new path, run
`openboard --store <copy> projects` and compare. For the real thing, stop every process using the store (on shared
hosting, take `sync.php` offline), move the database and its `-wal` and `-shm` sidecars aside together, run
`openboard --store <snapshot> backup <store-path>`, and start the server. Then check that each device says **Synced** and
"All changes on this device have reached the server": devices send back what the snapshot had lost. Review signed-in
devices and rotate the key, since an older snapshot can bring back old sign-ins or an old key. Devices added after the
snapshot must sign in again. Always restore with `backup` rather than copying the file: it makes devices compare afresh.

For desktop peers, build with `--features serve-iroh` and add `--iroh` to `serve`. The server prints a single-use
desktop pairing code to the terminal on startup; it expires after ten minutes. Restart the server to obtain another
code. Treat the code as a secret. The desktop-peer identity is stored in the OS credential store, or beside the store
on platforms without a credential-store backend.

The [shared-hosting adapter](shared-hosting/README.md) and [Cloudflare feasibility check](CLOUDFLARE.md) describe
their respective host checks and current limitations.

## Server packages

The "Package sync server" workflow builds the web app and the server program and zips them for Linux, Windows, macOS
and shared hosting, each with a SHA-256 file. The guides inside are [install/](install/). To build one by hand, build the
web app and an `openboard` with `--features serve` for the destination, then from `web/`:

```
python package.py OUT-DIR windows=<path-to-openboard.exe>
```

The kinds are `linux`, `windows`, `macos` and `shared` (which takes the Linux program). The command refuses to overwrite
an existing package. With the Windows debug binary and PHP installed, `package-check.ps1` builds disposable packages
and exercises them through isolated browser stores.

A throwaway page proving the shared Rust core runs in a browser Web Worker, with SQLite persisted in OPFS
(sqlite-wasm-rs SyncAccessHandle-pool VFS, so no COOP/COEP headers are needed).

- `core-wasm/`: bindings crate (wasm-bindgen, JSON in and out: `open(name)`, `call(op, json)`).
- `app/`: Vite + TypeScript + lit-html page; `src/worker.ts` hosts the wasm.

## Prerequisites
- Rust 1.91 or later with `rustup target add wasm32-unknown-unknown`
- `cargo install wasm-bindgen-cli --version 0.2.130 --locked` (must match the `wasm-bindgen` version in `core-wasm/Cargo.lock`)
- **clang** on PATH (for example LLVM): sqlite-wasm-rs compiles SQLite for wasm with it. Not needed for native builds.
- Node 22 or later

## Build and run
```
cd web/app
npm install
npm run wasm        # cargo build + wasm-bindgen into core-wasm/pkg
npm run build       # vite build into dist/
npm run preview     # http://localhost:4173, plain static server
```

## Browser check
`npm install` then `npx playwright install firefox`, `npm run build`, `npm run spike-check`. It serves `dist/` with
`vite preview`, creates a project and two tasks, reloads, checks they are still listed and exports JSON, in Chrome,
Edge (installed) and Firefox (Playwright's).

`npm run parents-check` (after `npm run build`; Chrome, or set `OPENBOARD_TEST_BROWSER`) checks the subtask counts, the
parent and subtask rows and that saving a task keeps its parent.

For the sync check, build the native server (`cargo build --features serve` in `full/`), run `npm run wasm` and
`npm run build`, then `npm run sync-check` in `web/app/`. It starts a local server and checks two isolated browser
stores, setup, sign-in, synchronization in both directions and persistence after reload.

For a Windows Hyper-V cross-machine check, build `full/` with `cargo build --features serve,sync-http-client`, build
the web assets, and run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\two-vm-check.ps1` from `web/app/`.
It defaults to VMs `Win 11 Dev VM` and `Win 11 Dev VM 2` (override with `-BrowserVmName` and `-DesktopVmName`). Both
need signed-in desktops, Hyper-V PowerShell Direct access and the saved VM credential at
`%LOCALAPPDATA%\OpenBoard-dev\vm-cred.xml`; the browser VM also needs Edge. The test stages temporary stores and
uses a temporary firewall rule restricted to the desktop VM. A test-only TCP tunnel carries synthetic data between
the VMs without TLS, so run it only on a trusted test network. It checks the browser and desktop sync service, not the
Windows app's UI or an HTTPS reverse proxy. The reported times use the VMs' clocks and are approximate.

## Results (Windows 11, 2026-12-11)
| Browser | Version | Keeps data across reload | Export JSON |
|---|---|---|---|
| Chrome | installed stable | pass | pass |
| Edge | installed stable | pass | pass |
| Firefox | 162 (Playwright) | pass | pass |
| Safari | not testable here | to check on a Mac | |

Wasm: 2,410,344 bytes raw, 889,122 gzip (core + SQLite + sahpool VFS, release, opt-level s, lto).
Reload to first list: about 125-160 ms on a warm cache; first list rendered 65-145 ms after page load (local server).
