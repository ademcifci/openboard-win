# OpenBoard: Mac vs Windows parity

How to read this. The Windows port is not a clone of the Mac app (see `CLAUDE.md`). It follows Windows
guidance and skips Mac-only features on purpose. This list shows where the two differ so gaps are visible.

- **Windows status**: `Same` (equivalent behavior, code found), `Windows-native` (different on purpose, code found),
  `Missing` (Mac has it, Windows does not), `Skipped by design`, `Unchecked` (not looked at in code yet).
- Same / Windows-native were only written after finding the code under `windows/OpenBoard.Win/`.
- **How tested**: `cargo test` (core rules), `win-keys` (`tools/win-keys.ps1`, real keystrokes and clicks via UI
  Automation), `PresetCheck` (pure logic: due presets, PATH, checklist and list-continuation rules), `BackupCheck`
  (backups, stale saves, a damaged data file), `win-smoke` (`tools/win-smoke.ps1`: build, CLI, and the in-app
  self-test of navigation, dialogs, notes, shell layout), `win-installers` (`tools/win-installers.ps1`: real
  installs, upgrades and uninstalls), or `Manual only`.
- Win-keys covers: Ctrl+, (and not twice), Ctrl+K and Esc, Alt+1, Ctrl+0 home, Ctrl+1/Ctrl+2 tabs, right-click on a
  card (does nothing), clicking the
  selected card's title (renames), the palette's task commands, the card `...` menu items, Delete (asks first, Esc
  keeps) and Delete in the title field (does nothing), F2, ticking a checklist box saves the note, the small round
  buttons are square, Enter continues lists, and a task added with the command line appears.
- Rows were checked by reading code, not by running every feature; `Manual only` means no automated test exists.
  The UI tests drive the real mouse and keyboard, so they run in the Hyper-V VM through `tools/test-vm.ps1`
  (suites `smoke`, `keys`, `narrow`, `seedtwo`, `corrupt`, `mcp`, `installers`; it needs a Release build, and
  `installers` also needs `package.ps1 -Installer -Msi`), never on the desktop. `narrow` runs a layout subset at
  800 px. The pure-logic tests (cargo, xUnit, `PresetCheck`, `BackupCheck`, `SyncCheck`) stay on this PC in
  `tools/test-windows.ps1`. Last full VM run: 0.16.5, every suite passed except one keys step, "Ctrl+click in
  the notes ticks the checklist item", which failed once and passed alone and in the other full runs (a flake; see
  `tools/vm-flakes.ps1`).
- Not yet built or run: the ARM64 build (`build.ps1 -Arch arm64`); this machine is x64 with no ARM64 Rust target.
  The installers are unsigned and were tested only on x64, for the current user.
- Mac source: `mac-reference/AGENTS.md`, `mac-reference/Sources/OpenBoard/*.swift`. Windows source: `windows/OpenBoard.Win`.

## Navigation

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Sidebar with projects, resizable, hide (Ctrl/Cmd+S); on Home the project rows reorder by drag or Alt+Shift+Up/Down | yes | Windows-native (menu "Hide sidebar") | `MainWindow.xaml` (`MenuToggleSidebarItem`), `SidebarProjectRow.cs` | win-smoke (navigation) |
| Arc-style project pages, swipe paging, sidebar peek | yes | Skipped by design | n/a | n/a |
| Project dots at the bottom of the sidebar (one coloured dot per project, click to open, tooltip with key and name; Alt+Shift+Left/Right on a focused dot reorders (mouse drag on a dot is deliberately skipped, see below); each dot says its place, "2 of 5"; keyboard focus stays on the moved project's dot) | yes (keyboard only; mouse drag deliberately skipped) | Same | `MainWindow.xaml.cs` (`RebuildSpaceDots`), `MainWindow.Sidebar.cs` (`MoveProjectAsync`), `OpenBoard.Shell/ShellKeys.cs` (`ProjectMove`) | `ShellKeysTests`; win-keys seedtwo (Alt+Shift+Right moves it and focus stays); self-test `CheckProjectDotsReorderAsync` (wiring, focus kept). **Mouse drag of a dot is deliberately skipped: it does not start by hand (the dots are Buttons, probably swallowing the press; fix would be a Border), and synthetic input cannot test it. The dot still has CanDrag/AllowDrop wired and a drag help text** |
| Home page; a right-click, Shift+F10 or the Menu key on a task row opens Open, Mark done, Copy ID, Archive and Delete… (project tiles have their own menu) | yes | Same | `MainPage.xaml.cs`, `HomeProjectTile.cs`, `HomeTaskRow.cs`, `MainWindow.Tasks.cs` (`RunHomeTaskCommandAsync`) | win-smoke; win-keys (Shift+F10 on a Home task row) |
| Project tabs: Overview, Board, Modules, Labels | yes | Same | `ProjectPage.xaml.cs`, `OverviewPage`, `ModulesPage`, `LabelsPage` | win-smoke |
| Pins (tasks, modules) in sidebar, reorder by drag or Move up/down | yes | Same | `MainWindow.xaml.cs` (`AddSidebarPinsSection`, `AddSidebarPinRow`) | Manual only (drag not tested) |
| Sidebar sections for modules and labels | yes | Same (setting "Show modules and labels in the sidebar") | `AppSettingsDialog.cs` | Manual only |
| Project list (Cmd+P) | yes | Same | `ProjectPickerDialog.cs`, palette "All projects..." | Manual only |
| Next/previous project | swipe | Windows-native (Alt+1..9; Ctrl+Alt+→ / ←; View → Next/Previous project). Ctrl+Tab is skipped by design: on Windows it means "next tab" | `MainWindow.Accelerators.cs` (`OnRootPreviewKeyDown`), `OpenBoard.Shell/ShellKeys.cs`, `MainWindow.Navigation.cs` (`CycleProject`) | win-keys (Alt+1, Alt+2, Ctrl+Alt+→ / ← with `-SeedTwo`); ShellKeys unit tests |
| Open on launch option | yes | Same | `AppSettingsDialog.cs`, `AppPreferences.cs` | Manual only |

## Projects

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Create project (key, name, icon, color; the sidebar composer has an Icon button and a Colors box with the four theme presets, free hex stays in Edit theme) | yes (New Project page) | Windows-native (composer) | `MainWindow.xaml.cs` (`OnMenuNewProjectClick`), Ctrl+Alt+O | win-smoke, win-keys (New project suggests a key), win-keys -Narrow (composer fits) |
| Rename project | yes | Same (a dialog; there is no inline editor) | Ctrl+Alt+R, or F2 on a focused sidebar project row or dot (renames that project, not the active one; focus returns to it), `BeginRenameProjectAsync`, `RenameKeyAsync` | win-keys seedtwo (F2 on a project dot and a sidebar row); `ShellShortcutsTests` |
| Change icon (emoji / symbol) | yes | Same | `IconPickerDialog.cs`, Ctrl+Alt+I | Manual only |
| Project settings (name, key, labels) | yes | Same | `ProjectSettingsDialog.cs` | Manual only |
| Manage projects: reorder by drag or Move up/down, archive, restore | yes | Same | `ManageProjectsDialog.cs`, Ctrl+Alt+P | win-keys seedtwo (drag, Move up puts it back); narrow (fits 800x600) |
| Archive / delete project | yes | Same | File menu items | cargo test (core rules) |
| Per-project theme editor (colors, grain, sidebar mode; named presets; Color 1 is also the project dot, so there is no separate colour picker) | yes | Windows-native (a theme editor exists) | `ThemeEditorDialog.cs`, Ctrl+Shift+T | Manual only |
| Theme colors setting: Window and sidebar / Sidebar only (default) / Off; Window tints the title bar and page-frame gutter, never the page card; always off in High Contrast (the shell colours themselves are still fixed in High Contrast, a known gap) | yes | Windows-native | `ObChrome.cs`, `Contrast.cs`, `AppSettingsDialog.cs`, `SettingsCatalog.cs` | `ContrastTests`, self-test, win-keys (Theme colors setting) |
| One project menu (the menu bar's Project menu) on sidebar rows, project dots and Home tiles: right-click, Shift+F10 or the Menu key; a command on another project opens it first | yes | Windows-native (no right-click-only path) | `MainWindow.ProjectMenu.cs`, `MainPage.xaml.cs` | self-test `CheckProjectMenu`, win-keys (Shift+F10, narrow 800x600) |
| Per-project accent choice, glass card styles | yes | Skipped by design | n/a | n/a |
| Modules: create, edit, delete | yes | Same | `ModulesPage.xaml.cs`, `ModuleListRow.cs` | cargo test (core rules) |
| Labels: create, edit, delete | yes | Same | `LabelsPage.xaml.cs`, `LabelListRow.cs` | cargo test (core rules) |
| Cycles | removed from app | Skipped by design | n/a | n/a |

## Work items

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Create item (title, notes, lane, priority, type, due, labels, module) | yes | Same | `NewTaskDialog.cs` | cargo test (core rules) |
| Edit in the sheet (Cmd+O) | yes | Same | File/Task "Open...", `NewTaskDialog.cs` | Manual only |
| Add new items to top of lane (setting) | yes | Same | `AppSettingsDialog.cs` | Manual only |
| Due-date presets (Today, Tomorrow, In a week, In two weeks, No due date) | yes | Same (task panel button and new-task dialog) | `DuePresets.cs`, `TaskPanelPage.xaml(.cs)`, `NewTaskDialog.cs` | PresetCheck (dates); win-keys (Today, Tomorrow, In a week via CLI) |
| Archive / restore | yes | Same | `ArchivedTasksDialog.cs`, Task menu | cargo test (core rules); win-keys (palette and card menu archive) |
| Delete with confirmation | yes | Same (setting to skip confirm). Acts on the keyboard-focused card, otherwise the selected one | `MainWindow.xaml.cs` (Delete accelerator), `MainWindow.Tasks.cs` (`DeleteKeyAsync`) | win-keys (confirm on and off) |
| Rename (F2, or click the selected card's title) | yes | Windows-native (moves the cursor into the task panel's title field; the card itself is not edited in place) | `MainWindow.xaml.cs` (F2), `MainWindow.Tasks.cs` (`RenameKeyAsync`), `BoardPage.Drag.cs`. F2 acts on the keyboard-focused card, otherwise the selected one | win-keys (F2, palette Rename task); win-smoke (focused card) |
| Move to next/previous lane, mark done | yes | Same | Task menu in `MainWindow.xaml`, `MainWindow.Tasks.cs` (Ctrl+Enter, Ctrl+[ / Ctrl+]); these act on the keyboard-focused card, otherwise the selected one | win-keys (mark done; Ctrl+bracket lane nudge; Delete on the focused card); win-smoke (focused card) |
| Copy ID (card menu and task panel) | yes | Same | `BoardPage.Menu.cs`, `TaskPanelPage.xaml` | win-keys (Copy ID on clipboard) |
| Item links: blocks, blocked by, relates to, evidence (URL or file path); "Blocked" chip on cards and rows; Add link (Ctrl+Shift+L, Task menu, card menu, palette); Links section in the task panel. **Windows-first: the Mac app and upstream have no links** (upstream issue #28; the core part is built to be upstreamable) | no | Windows-native | `core/src/{db,store,model,transfer,agent,ffi}.rs`, `OpenBoard.Core/LinkModels.cs`, `AddLinkDialog.cs`, `TaskPanelPage.Links.cs`, `Design/TaskChrome.cs` (`CreateBlockedChip`), `BoardPage.Drag.cs`/`BoardPage.List.cs`, `OpenBoard.Shell/LinkFocus.cs`; see `FOCUS.md` | cargo test; StoreLinks, CardName and LinkFocus unit tests; win-smoke (`CheckLinksAsync`); win-mcp-smoke (`link_task`); win-keys (two Link steps); Narrator Manual |
| Sub-tasks, estimates, extra fields | no | n/a | n/a | n/a |

## Board

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Kanban board, backlog as first column | yes | Same | `BoardPage.xaml.cs`, `BoardPage.Loading.cs` | win-smoke |
| List layout; Kanban or List is remembered per project (Settings › Board › Default board layout is the default for the rest) | yes | Same | `BoardPage.List.cs`, `AppSettingsDialog.cs` | win-keys (palette list/Kanban); win-smoke (session list toggle) |
| Drag cards between lanes / reorder; in List a group header (first in that lane) and the collapsed Done row (mark done) are drop targets; empty lanes are not drawn in List, so move into one with Ctrl+] / Ctrl+[ or the Status menu | yes | Windows-native (own drag code) | `BoardPage.Drag.cs`, `BoardPage.xaml.cs` (`RenderList`) | self-test `CheckListDropTargetsAsync`; win-keys (List drag with the mouse, Ctrl+[ back); Kanban drag manual |
| Card actions: `...` button, top right (Open editor, Rename, Mark done, Status, Priority, Type, Labels, Pin, Copy ID, Archive, Delete); no right-click menu | yes | Windows-native | `BoardPage.Menu.cs` | win-keys (Mark done, Copy ID, Archive, Pin via palette); Labels Manual |
| Priority chip on cards and rows: a coloured dot (red urgent, orange high, amber medium, blue low) before the priority text; grey on done cards | yes | Windows-native (the text stays, so colour is never the only cue; dot colours are fixed, not High Contrast aware) | `Design/TaskChrome.cs` (`CreatePriorityChip`), `BoardPage.Drag.cs`, `BoardPage.List.cs` | Checked by eye in light and dark; High Contrast Manual |
| Board display kept per project: card display toggles (ID, priority, due, labels, module), compact cards, backlog column, Done window. A project nobody changed uses the old global values | Mac: one set for all projects | Windows-native (stored in `preferences.json`, not synced) | `BoardDisplayMenu.cs`, `AppPreferences.cs` (`Board`, `UpdateBoard`), `OpenBoard.Shell/BoardDisplay.cs` | `BoardDisplayTests`; compact density in self-test `CheckLinksAsync` |
| Done lane: Expanded, Collapsed to a rail (click, Enter or Space opens it; drop a card on it to mark done) or Hidden; per project; Display menu and Ctrl+Shift+D (toggles Expanded and Collapsed). In List view a collapsed Done group is one header row. A Hidden lane has no drop target: use Ctrl+Enter or the card menu | no | Windows-native (the idea is upstream's Windows app; the code is ours) | `BoardPage.xaml.cs` (`CreateDoneRail`, `SetDoneLane`), `Design/BoardFocusItem.cs` (`IsRail`, expand/collapse UIA), `BoardDisplayMenu.cs` | `BoardDisplayTests`, self-test `CheckDoneLaneAsync`; drag onto the rail and Narrator Manual |
| Filters (remembered per project in `preferences.json`, per PC, not synced): separate Type, Priority, Labels and Module buttons (several values each: OR inside, AND across), Hide done and Due soon in the Filter menu; the four collapse into it at narrow widths | yes | Windows menus (buttons with a chevron opening toggle and radio items), not Mac popovers | `ProjectPage.xaml.cs` (`BuildTabActions`), `OpenBoard.Shell/BoardFilters.cs`, `BoardPage.xaml.cs` | `BoardFiltersTests`, `AppSessionTests`, self-test `CheckBoardFiltersAsync`, `win-keys.ps1` (wide and `-Narrow`) |
| A new item takes the active module, label, type and priority filters (lane Add row and New task dialog); if Hide done or Due soon would still hide it, the Add row clears the filters | yes | Same | `BoardFilters.NewItem`, `BoardPage.xaml.cs`, `NewTaskDialog.cs` | `BoardFiltersTests`; win-keys "An item added while filtered" |
| Lane add / rename / reorder / delete, "Counts as" To do / In progress / Done | yes | Same (lane `...` and right-click menu) | `BoardPage.xaml.cs` (`AttachLaneHeaderMenu`) | cargo test (core rules); UI Manual only |
| Multi-select cards | no | n/a | n/a | n/a |

## Task panel

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Right-hand inspector with Details and History tabs | yes | Same | `TaskPanelPage.xaml(.cs)` | win-smoke |
| Property pickers (lane, priority, type, due, labels, module) | yes | Same | `Design/PropertyPicker.cs`, `TaskPanelPage.xaml` | win-smoke (panel priority picker autosave); rest Manual |
| Task facts and agent hold: Created and Completed times; "Held: agent" chip on cards and rows; Release button in the task panel ("Updated" not shown: tasks have no such field) | yes | Same, minus Updated | `TaskPanelPage.xaml(.cs)` (`ShowFacts`, `OnReleaseClick`), `Design/TaskChrome.cs` (`CreateAgentChip`), `StoreClient.ReleaseTask` | `StoreReleaseTests` |
| Parent and subtasks: choose a parent in the task panel (Properties › Parent; type an ID to jump to it), a Subtasks list on the parent that opens a child, and a done/total chip on the parent's card and list row (also in the card's Narrator name). Counts unarchived direct subtasks. No "add subtask" box: create the item, then set its parent | no (upstream has it) | Windows-native (ComboBox and list in the task panel) | `TaskPanelPage.xaml(.cs)` (`ShowFamily`), `OpenBoard.Shell/Subtasks.cs`, `Design/TaskChrome.cs` (`CreateSubtasksChip`), `core/src/store/windows.rs` (saving keeps or changes the parent) | cargo test (`saving_the_task_panel_keeps_the_parent`); `SubtasksTests`, `BoardNavTests`; win-keys "Subtasks" steps (wide and `-Narrow`); Narrator Manual |
| Restore one History change: "Restore this value" on an entry (a new edit; not on "created") | yes | Same (task entries only; project/lane entries have no History view here) | `TaskPanelPage.xaml.cs` (`RestoreAsync`), `StoreClient.RestoreChange`, `core/src/ffi_windows.rs` (`openboard_restore_change`) | cargo test (`restore_change_brings_back_an_earlier_priority`); `StoreReleaseTests` |
| Outside links (items in GitHub etc. that a connector tied to the task): read-only "Outside" rows in the Links section, with Copy ID; web URLs open, other text is shown plain. Made and removed with the `openboard` command | yes | Same, read-only | `TaskPanelPage.Links.cs` (`BuildOutside`), `StoreClient.LoadOutsideLinks`, `core/src/ffi_windows.rs` (`openboard_outside_links_json`) | cargo test (`outside_links_lists_what_a_connector_tied_to_the_task`); `StoreLinksTests` |
| Connectors: Settings › Connectors (add with a permissions check, remove, reset, settings form with write-only secrets, schedule presets or cron, Validate, actions, log, Run now / Stop, Run all); per-project switch and settings in Project settings; connectors run while the app is open; a title-bar notice when one needs a look; a connector's question over the window with Decide later; palette "Show connectors" and "Run all connectors". Stopping a run (Stop, or closing the app) also ends what the connector's script started (`taskkill /T`, a Windows-only addition in `connector/runner.rs`). A warning shows for S3 Sync while our own sync is on | yes (Settings, Project Settings, bottom-bar attention button, ⌥⌘R) | Same, except attention is a title-bar button (see below) and Run all has no shortcut | `ConnectorsDialog.cs`, `ConnectorFields.cs`, `ProjectConnectorsPanel.cs`, `MainWindow.Connectors.cs`, `ConnectorClient.cs`, `ConnectorForm.cs`/`ConnectorText.cs` (Shell), `core/src/ffi_windows/connectors.rs` (over upstream's `ConnectorHub`) | cargo test (`the_hub_is_reachable_through_the_c_abi`); `ConnectorTextTests`, `ConnectorFormTests`; win-keys (4 "Connector" steps: empty dialog, add/run/switch/setting, per-project panel + palette, failure notice; secret, options menu, mapping, Validate and action; question and Decide later; closing the app leaves no connector process; Project settings fits at 800x600 with a connector section); cargo test (`stopping_a_run_ends_what_its_script_started`); the Add folder picker is Manual |
| Delete an archived task for good (Archived tasks dialog, always asks) | yes | Same | `ArchivedTasksDialog.cs`, `MainWindow.Dialogs.cs` (`ShowArchivedTasksForActiveProjectAsync`; the palette uses it too) | `StorePlanningTests`; win-keys "Archived tasks: Delete for good" |
| Archive and unarchive modules (Archived group on the Modules page, off the sidebar and pins; still in pickers, filters and search) | yes | Same | `ModulesPage.xaml(.cs)`, `StoreClient.SetModuleArchived`, `core/src/ffi_windows.rs` (`openboard_set_module_archived`) | cargo test; `StorePlanningTests`; win-keys "Modules: Archive moves a module" |
| History shows actor and outcome (`cli`, `synced`, `not applied: a newer edit won`, `refused`) | yes | Same wording | `SyncText.HistorySource`, `TaskPanelPage.xaml.cs` (`LoadHistoryAsync`) | `SyncTextTests`; win-keys "History shows who made a change" (outcomes need two synced stores: not run) |
| Release a held task from the card menu, Task menu, palette and Ctrl+Alt+L | yes (Release from Agent, Option+Cmd+L) | Same (Ctrl+Alt+L) | `MainWindow.Tasks.cs` (`ReleaseTaskAsync`), `ShellKeys`, `BoardPage.Menu.cs`, `PaletteCommands` | `ShellKeysTests`; win-keys "releases a held task" steps |
| Settings in the command palette (a pick opens Settings with that setting's title in the search box and its row highlighted and scrolled into view) | no | Windows-native | `CommandPaletteDialog.cs`, `AppSettingsDialog.cs` (`query`, `highlight`) | `SettingsCatalogTests`; win-keys "finds a setting"; self-test `CheckSettingsSearchAsync` (highlight border) |
| Copy MCP command / Copy MCP command for WSL (Settings; the `claude mcp add` line for this install, with the path converted for WSL) | yes | Same | `OpenBoard.Shell/McpCommand.cs`, `AppSettingsDialog.cs` | `McpCommandTests`; win-keys (copies and checks both commands) |
| Connectors attention button in the title bar: shows while any connector needs attention, including a pending question; opens Connectors; clears when the connector runs cleanly | yes (bottom-bar button) | Windows-native (title bar) | `MainWindow.Connectors.cs`, `MainWindow.xaml`, `ConnectorText.cs` (`AttentionLabel`) | `ConnectorTextTests`; win-keys (failure step); light/dark/High Contrast and a real click not checked |
| Project key suggested while typing a name, editable, with a "Tasks show as GS-1" hint | yes | Same | `MainWindow.xaml`, `MainWindow.Dialogs.cs` (`CreateProjectAsync`), `core/src/ffi_windows.rs` (`openboard_suggest_project_key`, `openboard_create_project_with_key`) | cargo test; `StorePlanningTests`; win-keys "New project suggests a key" |
| Git commit on a task: repository folder per project (Project settings, Browse…; this PC only, not synced), Commit… menu in the task panel (Link commit, Unlink, Copy full ID, Commit details with `git show --stat` and Open on GitHub). Needs Git installed; git runs without a console window | yes | Same; details open in an app dialog (the Mac's commit navigator is Mac-only) | `ProjectSettingsDialog.cs`, `TaskPanelPage.xaml.cs` (`OnLinkCommitClick`, `OnCommitDetailsClick`), `StoreClient` (`SetTaskCommit`, `LoadCommitDetails`), `core/src/ffi_windows.rs`, `core/src/git.rs` (`CREATE_NO_WINDOW`, marked) | cargo test (`repository_and_commit_link_through_the_c_interface`); `StoreGitTests` (skips without Git) |
| Swimlanes None/Module/Priority/Label (rows always shown; collapse is session-only; drop reassigns the module, priority or label atomically; list layout ignores them). **Off by default: Settings › Launch › Swimlanes turns them on**, then each project picks its grouping in Display › Swimlanes | yes (Display menu, per project, always on) | Same behaviour; ours adds the Settings switch, and has no per-cell composer (one Add per lane under the last row), no sticky lane header, and a collapsed Done lane is a drop-only strip per row | `BoardPage.Swimlanes.cs`, `OpenBoard.Shell/BoardSwimlanes.cs`, `BoardDisplayMenu.cs`, `AppSettingsDialog.cs`, `core/src/ffi_windows.rs` (`openboard_move_task_to_swimlane`); see `FOCUS.md` | cargo test (`move_task_to_swimlane_changes_the_row_value_and_the_lane`); `BoardSwimlanesTests`; self-test `CheckSwimlanesAsync` (smoke); self-test also checks Label and Module rows; win-keys "Swimlanes: arrow keys walk the cards" |
| History entries (folds repeated text edits) | yes | Same (list shown; fold rule is in core) | `TaskPanelPage.xaml.cs` (`LoadHistoryAsync`) | cargo test (core rules) |
| Autosave title/notes after a short pause (the panel refuses to switch tasks until it has run) | yes | Same | `TaskPanelPage.xaml.cs` | win-smoke (autosave and conflict self-test); win-keys (a ticked checklist box is saved); BackupCheck (stale saves) |
| Open editor button | yes | Same | `TaskPanelPage.xaml.cs` | Manual only |
| Mark done / Archive buttons | yes | Same | `TaskPanelPage.xaml` | Manual only |

## Notes

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Markdown editor with Live Preview (hides markup off the caret line) | yes | Windows-native: editor with toolbar plus rendered preview; in-place Live Preview is Skipped (a text box cannot style ranges; a rich editor costs too much with long notes). Toolbar toggle "Preview while editing" (off by default, per PC) keeps the rendered note on show while you type | `LiveMarkdownNotesControl.cs`, `MarkdownPreview.cs` | Manual only |
| Bold / italic shortcuts | Cmd+B / Cmd+I | Same (Ctrl+B / Ctrl+I) | `LiveMarkdownNotesControl.cs` | Manual only |
| Headings, quote, checklist, inline code buttons | no toolbar | Windows-native | `LiveMarkdownNotesControl.cs` | Manual only |
| Enter continues a list or quote (bullets; numbers that count up; a fresh unticked checkbox; `>`), splits an item with its marker, and ends the list on an empty item | not found in the Mac editor (`Markdown.swift`) | Windows-native (extra) | `ListContinuation.cs`, `LiveMarkdownNotesControl.cs` | PresetCheck (31 cases); win-keys (real Enter presses, saved note read back) |
| Markdown styled in place while typing, with markers hidden off the caret line | yes | Skipped: prototyped on a `RichEditBox` with Markdig and dropped. Worked: plain-text round trip, hidden markers, typing (3-4 ms a character on 2,000 lines), own undo. Blocked by the first styling of a 2,000-line note (20 s or more: about 1 ms per formatting call). Not shipped | n/a | n/a |
| Fenced code panel with language label, copy button and per-language syntax colors (16 grammars and their aliases; comments italic, keywords SemiBold; plain system colours in High Contrast) | yes | Same (in the preview), plus C# and PowerShell | `OpenBoard.Shell/CodeTokens.cs`, `MarkdownPreview.cs` (`BuildCodeFence`, `AppendCode`) | `CodeTokensTests` (incl. contrast of every colour); win-smoke (python fence, button name); win-keys (Copy code puts the fence on the clipboard; the button is named "Copy code" and announces "Code copied"); High Contrast by eye is Manual |
| Checklist boxes you can click (real check boxes in the preview; the click rewrites the note and autosaves). In the editor, Ctrl+Enter or Ctrl+click ticks the box on the caret's line or opens the http(s) link under it (one undoable edit; no Live Preview) | yes | Windows-native | `MarkdownPreview.cs`, `ChecklistText.cs`, `LiveMarkdownNotesControl.cs` | PresetCheck (line rewrite); win-keys (tick a box, note saved) |
| Links (http/https), strikethrough, horizontal rules | yes | Same | `MarkdownPreview.cs` | win-smoke (in-app self-test) |

## Search and palette

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Search across all projects (Ctrl/Cmd+K) | yes | Same | `CommandPaletteDialog.cs`, core `search.rs` | win-keys (Ctrl+K, Esc), cargo test |
| Results: projects, work items, modules | yes | Same | `CommandPaletteDialog.cs` | Manual only |
| Command bar commands | long list | Windows-native (about 35 commands, by page) | `PaletteCommands.ForContext` | win-keys (task commands listed) |
| Palette task commands (Mark done, Rename, Pin, Move to next/previous lane, Move to a named lane, Set priority, Archive, Delete); shown only while a task is selected | yes | Same | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs` (`TryRunShellPaletteCommandAsync`) | win-keys (Mark done, Rename, Archive; priority and named-lane moves) |
| Palette project and view commands (New module, Archive project, go to a tab, Kanban or list, hide or show sidebar) | yes | Same | same | win-keys (list/Kanban, new module, Ctrl+backtick sidebar); Archive project / go-to-tab Manual |
| Palette: switch to a project, set priority, move to a named lane, filters | yes (no filter commands upstream) | Windows-native (projects come up as search results; priority and named-lane commands are listed after the other task commands; filter commands: priority toggles, Hide done, Due soon, Clear all) | `CommandPaletteDialog.cs`, `MainWindow.Dialogs.cs`, `MainWindow.Tasks.cs` | win-keys (set priority, move to a named lane, toggle a priority filter) |
| Empty-query palette lists the projects first (Alt+n shown for the first nine), then New task and New project | yes | Windows-native | `CommandPaletteDialog.cs` | win-keys (palette) |

## Import, export, backups

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Export all data (JSON) | yes | Same | Ctrl+Shift+E, `DataTransferHelper.cs` | cargo test (core rules) |
| Export one project | yes | Same | File > Export project | cargo test (core rules) |
| Import JSON (Replace saves a backup first, and does not replace if that fails) | yes | Same | Ctrl+Shift+I, `ImportJsonDialog.cs`, `Backups.Import` | cargo test (core rules); BackupCheck (backup before Replace) |
| Load sample data | test only | Windows-native (palette, Home) | `CommandPaletteDialog.cs` | Manual only |
| Daily automatic backups (checked at startup, when shown from the tray, and every hour; a failed hourly check shows a notice), show backups | no | Windows-native (Windows only) | `Backups.cs`, `MainWindow.Store.cs`, `AppSettingsDialog.cs` | BackupCheck (not the hourly timer) |
| Unreadable data file at startup: blocking dialog (Try again, Show in Explorer, Quit) | n/a | Windows-native | `MainWindow.xaml.cs` (`LoadProjectsOrExplainAsync`) | BackupCheck (damaged file); `win-corrupt-store.ps1` (dialog text and Quit); Show in Explorer Manual |
| Stale saves are refused | yes | Same | `Backups.cs`, core | BackupCheck |
| Pick up writes from CLI/agents while open | polls data_version | Same (fixed: the core keeps one long-lived connection per store file to read `PRAGMA data_version`, because the per-call connections it used before could not see other processes' writes) | `core/src/ffi.rs` (`watched_data_version`), `MainWindow.xaml.cs` (`OnStorePollTick`) | cargo test (`board_version_changes_when_another_connection_writes_and_only_then`); win-keys (a task added with the command line appears in about 1 s) |

## Settings

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Settings window (Ctrl+,): six pages (General, Board, Appearance, Data, Connections, Shortcuts) in a left list; search covers every page | yes | Windows-native | `AppSettingsDialog.cs` | win-keys |
| Search in Settings (box at the top) | PR #17 | Windows-native; the Sync button round trip reopens Settings without the query | `AppSettingsDialog.cs`, `OpenBoard.Shell/SettingsCatalog.cs` | Shell tests, self-test, win-keys (VM, with narrow) |
| Mouse back/forward switch projects (sidebar) | issue #42 | Windows-native; XButton1/XButton2 over the sidebar, wraps like Ctrl+Alt+←/→ | `MainWindow.Accelerators.cs`, `OpenBoard.Shell/ShellKeys.cs` | Shell tests; manual check (win-keys can't press XButtons) |
| Page frame and inset | yes | Same | `AppSettingsDialog.cs` | Manual only |
| Confirm before deleting | yes | Same | `AppSettingsDialog.cs` | win-keys |
| App icon | Columns style, light look (default; 10 styles in Settings) | Same artwork as the Mac default, fixed (no style picker); embedded in the exe, window and tiles; regenerate with `tools/make-icon.ps1` | `Assets/`, `OpenBoard.Win.csproj` (`ApplicationIcon`) | Manual only |
| Accent color choice | per project | Skipped by design (system accent) | n/a | n/a |
| Appearance: light/dark/system | yes | Windows-native (one window appearance setting) | `WindowAppearance.cs`, `AppSettingsDialog.cs` | win-smoke (light and dark runs) |
| Sync between PCs (pair with a code, paired devices, unpair, turn off) | no (Windows only) | Windows-native | `SyncDialog.cs`, `AppSettingsDialog.cs` ("Sync"), `OpenBoard.Shell/SyncText.cs`, core `sync/` (feature `sync-net`) | cargo test, Shell tests, SyncCheck, win-keys (VM) |
| Shortcuts list in Settings | no | Windows-native | `AppSettingsDialog.cs` ("Shortcuts") | Manual only |
| Keyboard shortcuts dialog (Ctrl+/, Help menu, palette): every shortcut by group, from one table that also feeds the menus, palette and Settings | no | Windows-native | `OpenBoard.Shell/ShellShortcuts.cs`, `KeyboardShortcutsDialog.cs` | `ShellShortcutsTests`; win-keys (opens from Ctrl+/, the palette and the Help menu; Esc closes; fits 800x600) |
| About OpenBoard for Windows (Help menu, palette): name, icon, version, release date (the date `package.ps1` ran; a dev build says "Development build"), a link to this port's repository and a credit to Igor Syrbu's original | yes (system About panel) | Windows-native | `AboutDialog.cs`, `OpenBoard.Shell/AboutText.cs` | `AboutTextTests`; win-keys (Help menu, palette, links present; narrow fit with Tab to both links and Close); the links opening the browser, light, dark and High Contrast: Manual |
| Data file: show in Explorer | no | Windows-native | `AppSettingsDialog.cs`, `MainWindow.ShowStoreInExplorer` | Manual only |
| Error and confirmation notices | n/a (not compared) | Windows-native: a compact one-line notice floating in the title bar's empty middle, so nothing moves and no button is covered; errors stay until closed with the X, confirmations go after 6 s; the tooltip has the full text | `ShellNoticeBar.xaml(.cs)`, `MainWindow.xaml.cs` (`UpdateNoticePlacement`) | win-smoke (geometry + invokes notice close; dirty-inspector block); win-keys (Unsaved work item on Ctrl+0); look at export notice by eye once |

## Agents and CLI

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| `openboard` command (JSON output, same rules) | yes | Same (shared Rust core) | `windows/build.ps1` ships `openboard.exe` | win-smoke (CLI) |
| `openboard mcp` server | yes | Same (shared core) | same binary | win-smoke (CLI) |
| Put CLI on PATH | the Mac build.sh links ~/.local/bin | Windows-native (button in Settings) | `CliPath.cs`, `AppSettingsDialog.cs` | PresetCheck (PATH logic) |
| Default store location | `~/Library/Application Support` | Windows-native | `OpenBoard.Shell/`, `MainWindow.Store.cs` | win-smoke |

## Keyboard shortcuts

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Search | Cmd+K | Same (Ctrl+K) | `MainWindow.xaml.cs` | win-keys |
| Settings | Cmd+, | Same (Ctrl+,) | `MainWindow.xaml.cs` | win-keys |
| New work item | Cmd+N | Same (Ctrl+N) | `MainWindow.xaml.cs` | win-keys (Ctrl+N creates task); win-smoke (new-task dialog + Enter in title) |
| New project | Cmd+Shift+N | Windows-native (Ctrl+Alt+O; avoids common Ctrl+Shift+N/O global clashes) | `MainWindow.xaml.cs` | win-keys (palette); shortcut manual |
| Project tabs | Cmd+1..4 | Windows-native (Ctrl+1..4; Ctrl+0 Home; Alt+1..9 projects) | `MainWindow.xaml.cs` | win-keys (Alt+1) |
| Hide sidebar | Cmd+S | Windows-native (Ctrl+\) | `MainWindow.xaml.cs` (`ToggleSidebar`) | Manual only |
| Page frame toggle | Opt+Cmd+F | Same (Ctrl+Alt+F) | `MainWindow.xaml.cs` | Manual only |
| Manage projects | Opt+Cmd+P | Same (Ctrl+Alt+P) | `MainWindow.xaml.cs` | Manual only |
| Add link to task | no | Windows-native (Ctrl+Shift+L; ignored while typing or with a dialog open; acts on the focused card, else the selected one) | `MainWindow.xaml.cs`, `MainWindow.Tasks.cs` (`AddLinkKeyAsync`) | win-keys; win-smoke (`CheckLinksAsync` drives the command) |
| Delete / rename task | menu items | Windows-native (Delete, F2; on the focused card, else the selected one) | `MainWindow.xaml.cs` | win-keys |
| Full screen | Ctrl+Cmd+F | Windows-native (F11; View menu). Never saved as the window's size | `MainWindow.Layout.cs` (`ToggleFullScreen`) | win-keys (F11 round trip); win-smoke |
| Focus after commands (delete, archive, done, add, lane commands go to the next/previous card, new card or header, in the list too; never the menu bar) | no | Windows-native | `OpenBoard.Shell/BoardNav.cs` (`Plan`, `Resolve`), `BoardPage.Keyboard.cs` (`ExpectBoardFocus`), `ShellDialogs.cs`; see `windows/FOCUS.md` | BoardNav unit tests; win-smoke (`CheckBoardFocusAfterCommandsAsync`, `CheckBoardListFocusAfterCommandsAsync`, `CheckBoardFocusMechanismAsync`); win-keys (four Board focus steps, one List focus step) |
| Board keyboard navigation | no | Windows-native: Tab enters the board as one stop (a lane); Left/Right between lanes, Up/Down through cards, Enter/Space opens a card and moves focus to the panel, Tab goes to the card's `...` button then out of the board, Esc steps back. Focus is not selection. The list layout has the same model with rows and group headers as the stops: Up/Down in reading order across groups, Home/End, PageUp/PageDown between headers, Enter on a header goes to its first row, Esc on a row goes to its header, empty groups are not shown | `OpenBoard.Shell/BoardNav.cs`, `BoardPage.Keyboard.cs`, `Design/BoardFocusItem.cs` | BoardNav and RouteList unit tests; win-smoke (self-tests incl. `CheckBoardListKeyboardAsync`); win-keys (five Board keyboard steps, one List keyboard step); Narrator Manual |
| Hover and pressed states (one shared fill in both themes and High Contrast; cards and list rows change fill only; dialog fields and combo boxes keep a single focus indicator) | no | Windows-native | `Themes/ControlStyles.xaml` (`ObHoverFillBrush`), `Design/DialogChrome.cs`, `BoardPage.Drag.cs`; see `windows/FOCUS.md` | win-smoke (`CheckFocusVisualsAsync`) |
| Import / export | menu | Windows-native (Ctrl+Shift+I / E) | `MainWindow.xaml.cs` | win-smoke (import sample + export notice via self-test hook); picker UI Manual |
| Next/previous lane via Ctrl+[ and Ctrl+] | no | Windows-native (handled in the root preview key handler) | `MainWindow.Accelerators.cs` | win-keys (Ctrl+bracket lane nudge) |
| Shortcut shown on menu and context actions (menus, card `...` menu, palette, Settings); new keys Ctrl+Shift+A (archive task), Ctrl+Alt+A (archive project), Ctrl+Alt+E (export project), Ctrl+Alt+M (new module), Ctrl+Alt+, (project settings); Ctrl+Alt+O/F/P/I/R and Alt+1-9 route through `ShellKeys.Route` (ignored while typing, in dialogs and for AltGr). No shortcut, on purpose: Delete project, Archived work items, card-menu pickers, Pin, Copy ID, row menus in Modules, Labels and sidebar pins | yes | Windows-native | `ShellKeys.cs`, `ShellShortcuts.cs`, `MainWindow.Accelerators.cs`, `BoardPage.Menu.cs` | `ShellKeysTests`, `ShellShortcutsTests`; win-keys (new keys); Ctrl+Alt+E/F/P/I/R only mapped in unit tests; AltGr on a German layout not checked |
| Mac gestures (two-finger swipe, overscroll "+" page) | yes | Skipped by design | n/a | n/a |

## Distribution and releases

| Feature | Mac | Windows status | Where on Windows | How tested |
|---|---|---|---|---|
| Installer | DMG, drag into Applications | Windows-native: `OpenBoard-Setup.exe` (Inno Setup): per user, no administrator rights, Start menu shortcut and optional desktop one, uninstaller in Settings > Apps, upgrades in place, shows the MIT license, keeps projects on uninstall. The name has no version, so `releases/latest/download/OpenBoard-Setup.exe` always works | `installer/OpenBoard.iss`, `package.ps1 -Installer` | win-installers (install, shortcut, Apps entry, app starts, re-run upgrades, uninstall) |
| MSI for deployment tools | n/a | Windows-native: per-user `OpenBoard-<version>-win-x64.msi` (WiX 5 from NuGet), `msiexec /i <file> /qn`; a newer one upgrades an older, an older is refused; no wizard. Four WiX checks are suppressed (reasons in the project file) | `installer/msi`, `package.ps1 -Msi` | win-installers (install, newer upgrades with one entry, older refused, uninstall leaves nothing) |
| Portable zip | n/a | Windows-native: `OpenBoard-<version>-win-x64.zip` | `package.ps1` | Unzipped and launched by hand once |
| Release version | Cargo and tags (0.1.0) | `windows/VERSION` (0.17.4), read by `package.ps1` and stamped into the exe as its version (file Properties, About); `package.ps1` also stamps the release date | `VERSION`, `package.ps1` | win-installers (the MSI file name and the installed exe both match the version); `AboutTextTests` |
| winget | n/a | Template only: needs the real release URL and installer SHA256 | `dist/winget/OpenBoard.Wininstaller.yaml` | n/a |
| Code signing or notarization | not notarized (README) | Not signed: SmartScreen may warn on first run | n/a | n/a |
| Updates | "in a later release" | None: download the new installer; it upgrades in place | n/a | n/a |

## Gaps

Missing: none known. Unchecked in code: none known. Skipped on purpose: see the "Skipped by design" rows, and the
in-place Markdown styling prototype above.

Not parity, but still open:

- **Never tried by hand:** the card menu's Labels, Pin, Rename and Delete items; dragging a pinned item to reorder;
  running the palette's commands (only that they are listed is tested); the due-date presets on screen; clicking the
  notice's close button; the new notice and card buttons at 800 x 600 and 150 % scaling.
- **Releases:** the installers are unsigned; the winget manifest still has placeholders.
- **Not measured or built:** idle CPU and memory of the Windows app; the ARM64 build; an all-users install.
  Size of the 0.16.5 package folder: 127 MB in 298 files, mostly the bundled .NET 10 runtime and the Windows App
  SDK components the app uses; `openboard_core.dll` and `openboard.exe` are 26.6 MB of it (13.8 and 12.8 MB).
  The installer is 31.8 MB and the MSI 36.6 MB.
