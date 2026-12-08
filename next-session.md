# Next session

OpenBoard for Windows (release version in `windows/VERSION`, now 0.4.1, published) covers the Mac app's features: `windows/PARITY.md` lists every one, where it lives on Windows, and how it is tested. Keep the app native to Windows: do not reproduce macOS-only gestures or window styling (`CLAUDE.md`: Opus plans, Sonnet implements). The user does not want a web-based editor or further icon work (the app icon is the Mac's Columns style, done). Keep Windows CI manual-only; do not add automatic CI triggers. The READMEs credit Igor Syrbu (`igorsyrbu/openboard`), who created OpenBoard; keep that.

## Done since the last handoff

- Cards: a **...** button (top right) opens the task menu (Open editor, Rename, Mark done, Status, Priority, Type, Labels, Pin, Copy ID, Archive, Delete); right-click does nothing. Click the selected card's title to rename; drag pinned items to reorder.
- Command palette runs task commands (shown only while a task is selected) and project and view commands. New shortcuts: Alt+1-9, Ctrl+, F2, Delete. Due-date presets, lane "Counts as", Copy ID in the panel.
- Notes: checklist boxes in the preview are real check boxes that save; **Enter continues lists and quotes** (and ends a list on an empty item).
- Shell notices (errors, "Export saved") float in the title bar (`ShellNoticeBar`), so nothing moves and no button is covered.
- Startup shows a "Can't open your data" dialog instead of an empty app. Settings: Show in Explorer, Add openboard to PATH.
- **Core fix:** the app now notices changes made by the `openboard` command or agents reliably (`core/src/ffi.rs`, `watched_data_version`).
- **Releases:** `windows/VERSION`; `package.ps1 [-Installer] [-Msi]` builds the zip, `OpenBoard-Setup.exe` (Inno Setup) and a per-user MSI. All installers are per user, no administrator rights, and keep projects on uninstall.
- Warnings are errors; an ARM64 build is wired up (`build.ps1 -Arch arm64`) but never built.
- **Repository is Windows-only.** The Mac app (SwiftUI sources, `build.sh`, `Package.swift`, the Mac tools, the website `site/`, and the Mac release and website workflows) was archived with `git mv` into `mac-reference/`, reference only (see its README); its code map moved to `mac-reference/AGENTS.md`. `core/`, `samples/`, `LICENSE` and the root `AGENTS.md` stay: the core is shared, and `core/src/agent.rs` embeds `AGENTS.md`. Nothing in `windows/` or `core/` depends on the archive.
- Docs: the README is now Windows-first (credit to Igor Syrbu kept at the top), plus `windows/PARITY.md`, `CONTRIBUTING.md`, `CLAUDE.md` (rule 3: never edit or build `mac-reference/`) and this file.
- Shell refactor, merged to main via PR #1 (https://github.com/ademcifci/openboard-win/pull/1):
  - MainWindow refactor done: new `OpenBoard.Shell` project (`AppSession`, `ShellNav`, `ShellProjects`, `ShellTaskCommands`, `StorePollPolicy`); `MainWindow.xaml.cs` is about 375 lines, the rest is in `MainWindow.*.cs` partials. Log and checks in `windows/REFACTOR-SHELL.md`.
  - `windows/tests/OpenBoard.Shell.Tests` (xunit, 22 tests) runs over the real Rust core via `StoreClient`; `tools/test-windows.ps1` runs the whole gate.
  - Card menu and task actions are reliable under UI automation: `Get-TaskActionsButtonForCard` picked the first card because WinUI panels have no automation peers (the UIA parent was the whole lane), so it now picks the nearest "Task actions" button by position. Task operations flush the inspector (`FlushInspectorAsync`) instead of refusing, mark done/archive/delete reset its dirty state (`ResetInspectorDirty`), menu actions use the card's own task, and `TaskPanelPage.ReloadCoreAsync` clears dirty flags set by deferred CalendarView/ComboBox events.
  - `win-keys.ps1 -SeedTwo` passes in full. The Alt+2 failure was the test: the previous step left focus in the title TextBox, and plain Alt+N is deliberately ignored while typing (`IsTyping()`); the step now calls `Focus-BoardSurface` first.
  - Review fixes: card menu "Delete task…" deleted the task with unsaved edits instead of its own card (the panel snaps the selection back), and card Mark done/Archive (and Ctrl+Enter) discarded unsaved edits. All now save pending edits first (`FlushInspectorAsync`) and act on the card's own task. Guarded by the in-app self-test `CheckCardMenuWithDirtyInspectorAsync` (fails without the fix). (Ctrl+Tab and Ctrl+Alt+←/→ were removed in that PR; the latter is back, see below.)
- **Shortcuts, full screen, names, board keyboard** (branches `feat/shortcuts-fullscreen-uia-names` and `feat/board-keyboard-nav`): Ctrl+Alt+←/→ switch projects (`ShellKeys`, in `OnRootPreviewKeyDown`; Ctrl+Tab dropped for good, it means "next tab" on Windows); F11 full screen (never persisted); accessible names for cards, lanes, dialogs and the sidebar (`CheckAutomationNames`); **board keyboard navigation** built like the Markdown toolbar's roving tab stop (`OpenBoard.Shell/BoardNav.cs`, `BoardPage.Keyboard.cs`, `Design/BoardFocusItem.cs`). Focus is not selection; Delete, F2, Ctrl+Enter, Ctrl+[ ] and Ctrl+O act on the keyboard-focused card, else the selected one (`CommandTarget()`). The board is rebuilt on every render, so focus is saved and restored by task id.
- **List keyboard navigation** (branch `feat/list-keyboard-nav`): rows and group headers are roving-stop focus items like the board (`BoardNav.RouteList`, unit tested; Up/Down across groups, Home/End, PageUp/PageDown between headers, Enter, Esc, Tab to `...`). Focus survives layout switches and commands. Self-tests `CheckBoardListKeyboardAsync`, `CheckBoardListFocusAfterCommandsAsync`; two `win-keys` steps (`List keyboard`, `List focus`) written but not run yet.

## Pick up next

- **Item links (upstream #28), planned, not started:** full plan in `windows/LINKS-PLAN.md` (core table + rules, CLI/MCP, FFI, task panel Links section, card "Blocked" chip, Ctrl+L). Two PRs: core/CLI/MCP first (upstreamable), then app. Open decisions: Ctrl+L, archived blockers don't block, cross-project links allowed, comment on #28 before merging to claim schema 9.
- **Sync between machines (no login), planned in conversation only:** recommended an encrypted change log in a user-chosen folder (OneDrive/Dropbox/Syncthing), 128-bit key typed on each PC, key in Credential Manager, last-writer-wins per field with the losing text kept in History, deletes win. Start with a 1-2 day spike (OneDrive with many small files, `keyring` unpackaged, shadow table size), then M1. Do it after links so `item_link` is covered.

0. **Check and fix the review follow-ups from PR #1** (found by an automated review after the full test run; none confirmed yet, so reproduce each first):
   - Ctrl+[ / Ctrl+] at the first or last lane may show a "No adjacent lane." alert; before the refactor it did nothing (`ShellTaskCommands.NudgeLane` throws, `MainWindow.Tasks.cs` shows it).
   - ~~Ctrl+Enter registered twice~~ fixed: the page-level accelerator was removed.
   - `TaskPanelPage.ReloadCoreAsync` clears changes made during the `Task.Yield` right after a load; a very fast real edit could be dropped. Keeping `_suppressAutosave` on across the yield would fix it.
   - ~~AltGr/Shift/typing in `OnRootPreviewKeyDown`~~ closed by the `ShellKeys.Route` rewrite (unit tested).
   - `ShellProjects.Reload` empties its list on failure while `MainWindow._projects` keeps the old one, so View > Next/Previous project does nothing until a reload succeeds. A failed `DefaultStorePath` now shows an error and clears the sidebar where it used to return quietly.
   - Minor: the self-test export hook (`OPENBOARD_SELFTEST_EXPORT_PATH`) skips the Save dialog in the shipping app; `HideToTray`'s doc comment sits above `OnStorePollTick`; `win-corrupt-store.ps1` leaves its temp folder behind.
1. **0.4.1 is the latest published release** (https://github.com/ademcifci/openboard-win/releases/tag/v0.4.1; MSI installed by hand and works; `win-installers.ps1` not run). For the next release: bump `windows/VERSION`, `package.ps1 -Installer -Msi`, run `win-installers.ps1` on a clean account (it refuses when OpenBoard is installed on the account), update `dist/SHA256SUMS.txt`, `gh release create vX.Y.Z --target <full sha>`. Fill the placeholders in `windows/dist/winget/OpenBoard.Wininstaller.yaml` if you want winget. Installers are unsigned.
2. **Hands-on pass** over what only automation could not judge (list below), at 100, 125 and 150 % scaling, light and dark.
3. **Measure** the Windows app's idle CPU and memory and its installed size; the README says they are not measured yet.
4. **Accessibility pass** with Narrator, Windows contrast themes and enlarged system text. Automated checks cover selected contrast pairs and common dialogs only.
5. Practical workflow pass for board and list dragging across lanes, import merge and replace, backup restore. Do not use the real store for destructive tests.

**Dropped, do not resume unless the user asks:** styling Markdown in place while typing (Obsidian-style) on a `RichEditBox` with Markdig. It worked for the round trip, hidden markers, undo (own stack; the control's records every formatting pass) and typing (3-4 ms a character), but the first styling of a 2,000-line note took 20 s or more because each formatting call costs about 1 ms. If revisited: skip styling above about 300 lines, use fewer calls (one pre-built format per run), and look at it on screen first.

- **Focus after commands** (`windows/FOCUS.md`): delete/archive/done send focus to the next card in the lane, else the previous, else the header; add/restore/new lane focus the new item; keyboard-opened `...` menu no longer opens the panel and Esc returns to the button. Policy in `BoardNav.Plan/Resolve` (unit tested); `CheckBoardFocusAfterCommandsAsync` self-test; four real-key `Board focus` steps in `win-keys` not yet run. The list layout is covered too (`CheckBoardListFocusAfterCommandsAsync`; `List focus` win-keys step not yet run). Not covered: archived-restore and delete-lane dialogs, Counts-as submenu.

## Decisions and open items from the comparison with the other Windows ports

- Skipped on purpose: the `winapp ui` CLI (click, drag and send-keys use real input on WinUI); Ctrl+Tab; `%APPDATA%` for data (we keep `%LOCALAPPDATA%`).
- **ARM64** is deferred, never built. Needs `rustup target add aarch64-pc-windows-msvc` and the Visual Studio "MSVC Build Tools for ARM64/ARM64EC" component, then `build.ps1 -Arch arm64`.
- **Capture mode:** `win-smoke` with `OPENBOARD_UI_CAPTURE_DIR` fails at light-2560 ("New task title field does not have focus on open"); not bisected.
- List layout keyboard navigation is done (see Focus after commands below). Still open: dragging in the list needs a hand check; empty groups are not drawn, so focus falls to the next group's header; the two list `win-keys` steps have not been run yet (next idle window).
- A `Control` with `IsTabStop=false` cannot take focus: set the roving stop on the item you focus first. `FocusManager.FindNextElement` needs `FindNextElementOptions { SearchRoot = XamlRoot.Content }`.
- Narrator check (about 10 minutes) still to do: lane and card names read once, Tab/Shift+Tab, Esc, Delete naming the focused card, contrast themes. One drag of a card between lanes by hand.

## Still unverified by hand

Automation now covers phase-1 and phase-2 items plus the extended slice: Ctrl+3/4 tabs, Alt+2, new project (Ctrl+Alt+O), more due presets, pin and new-module palette, delete with confirmation off, `win-mcp-smoke.ps1`, `test-windows.ps1 -Mcp` / `-Installers`, stabilized panel priority picker self-test. See `windows/REFACTOR-SHELL.md`.

Still manual: card menu Labels/Pin/Rename/Delete actions, pin and board drag, 150 % layout polish, Narrator, title-bar Alt keys, label-colour flyout, export notice look, installers (ARM, SmartScreen, all-users).

## Gotchas learned

- **`win-mcp-smoke.ps1` and the console code page:** Windows PowerShell 5.1 gives a child process's stdin `[Console]::InputEncoding`; on code page 65001 that is UTF-8 with a BOM, and `openboard mcp` rejects the first line ("Parse error: expected value at line 1 column 1"). The script switches to BOM-less UTF-8 just around `Process.Start`. Any new script that pipes JSON into `openboard` needs the same.
- **UIA flake:** `FindAll` can throw an empty COM exception while the tree changes; one `win-keys` step failed that way once and passed on rerun. Rerun before chasing it.
- **Plain Alt shortcuts are ignored while a text box has focus** (Alt+N and the other plain-Alt ones). UI tests must call `Focus-BoardSurface` after any step that types, or the shortcut silently does nothing. `-Only "<fragment>"` runs a step alone and can hide focus left over from earlier steps; confirm with a full run. Rebuild with `-p:Platform=x64` before UI runs (the test uses `bin\x64\Release`; a stale build gave a misleading result).
- **UI tests use the real mouse and keyboard.** Leave the machine alone while `win-keys.ps1` runs; steps fail if something else takes focus (it refuses to type then). `tools/test-app.ps1` records the test copy's process and closes it on cleanup or at the next run, and never closes an app you started. The task panel refuses to switch tasks until autosave (about 2 s) has run, so tests wait. The notes-autosave self-test failed once under load and passed on rerun.
- **Change detection:** SQLite's `PRAGMA data_version` only means something on a connection that stays open. The Windows FFI opens a new connection per call, so one long-lived connection per store is kept just for that pragma. Do not "simplify" it away; `board_version_changes_when_another_connection_writes_and_only_then` guards it.
- **MSI:** WiX's up-to-date check ignores a changed version, so `package.ps1` clears `installer/msi/bin` and `obj` first. A per-user package must spell out `%LOCALAPPDATA%\Programs` (the Program Files folders were not redirected and the install failed). ICE03, ICE38, ICE64 and ICE91 are suppressed, with reasons in the project file; `win-installers.ps1` is what proves it installs.
- **Title bar:** the `TitleBar` control measures its clickable regions once, so the notice is a separate element with its own clickable region added only while open (`UpdateNoticePlacement`). Putting it in `TitleBar.Content` leaves its close button unclickable and, once closed, stops the window dragging.
- README screenshots live in `windows/shots/`; retake them with `.\tools\make-screenshots.ps1` (build first; uses real mouse and keys, so leave the machine alone). The sample data's due dates are fixed, so they show as overdue.
- Shell windows and layouts are checked at 800 x 600 effective pixels (the minimum); do not design below it.

## Local checks

- From `windows/`: `.\build.ps1 -Run` builds and launches; `.\tools\win-smoke.ps1` builds and runs the isolated CLI and in-app self-tests (set `OPENBOARD_UI_CAPTURE_DIR` to an existing empty directory to capture screenshots in light and dark); `.\tools\win-keys.ps1 -Debug` drives the built app with real keys and clicks (build first); `dotnet run --project tools\PresetCheck` and `tools\BackupCheck` run the pure-logic and backup checks.
- Releases: `.\package.ps1 -Installer -Msi` (Inno Setup 6+ for the `.exe`), then `.\tools\win-installers.ps1`, which really installs, upgrades and uninstalls both installers and refuses to run if OpenBoard is already installed.
- From `core/`: `cargo test`, `cargo fmt --check`, `cargo clippy --all-targets -- -D warnings`.

The tests use temporary stores and preferences and never touch your real data. Generated output under `windows/artifacts/`, `bin/`, `obj/`, `runtimes/` and `windows/dist/*.zip|exe|msi` is not source and is ignored.
