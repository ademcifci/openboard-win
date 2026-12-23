# OpenBoard for Windows

Native WinUI 3 app sharing the **Rust core** and **SQLite** format with the macOS OpenBoard.

OpenBoard was created by [Igor Syrbu](https://github.com/igorsyrbu) ([igorsyrbu/openboard](https://github.com/igorsyrbu/openboard));
this is its Windows version. The [main README](../README.md) says what the app does and how the
Windows version differs from the Mac one, and [PARITY.md](PARITY.md) lists every feature on both.

## Prerequisites

- [Rust](https://rustup.rs/) (stable)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Windows 10 1809+** or Windows 11
- **Windows App SDK** workloads (installed automatically via NuGet when you build)

Optional: **Visual Studio 2022** with “WinUI application development” for debugging in the designer, and
[Inno Setup](https://jrsoftware.org/isinfo.php) 6 or later to build the installer (the MSI needs nothing extra).

## Build

From this folder:

```powershell
.\build.ps1
```

Debug build and launch:

```powershell
.\build.ps1 -Debug -Run
.\tools\win-smoke.ps1
.\tools\capture-ui.ps1   # PNG under %TEMP%\OpenBoard-shots (app must be running)
```

Close OpenBoard before rebuilding if the DLL is locked.

This compiles `core` as `openboard_core.dll`, copies it to `runtimes/win-x64/native/`, and builds an **unpackaged** `OpenBoard.Win` exe (Windows App SDK bundled via `WindowsAppSDKSelfContained`). `-Run` starts it in a new window.

## Tests

All of these use temporary stores and preferences, never your real data.

| Command | What it checks |
| --- | --- |
| `.\tools\test-vm.ps1 [-Tests smoke,keys,narrow,seedtwo,corrupt,mcp,installers] [-Only "step\|step"] [-NoRestore]` | **The way to run every test that opens a window or sends keystrokes.** Restores the Hyper-V VM's `clean` checkpoint (signed in, .NET SDK installed), copies the Release build in and runs the suites there, so your desktop stays free. Build first with `.\build.ps1`. It prints each step as it finishes with its time, and a summary table at the end. Results go to `%TEMP%\openboard-vm-<stamp>` (`live.log`, `<suite>.json`, `host-health.csv`, `host-events.txt`, and `fail-N.png/.txt` next to a failed step) and one line per suite run is appended to `%LOCALAPPDATA%\OpenBoard-dev\vm-history.jsonl`. Put several suites in one call (setup is paid once); `-Only` takes plain substrings separated by `\|` and works with `keys`, `narrow` and `seedtwo`. |
| `.\tools\vm-flakes.ps1 [-Last 20]` | Reads `vm-history.jsonl` and lists the steps that failed or needed a retry in the last N runs, with the last failure message. `-Check` runs its own self-test. |
| `cd ..\core; cargo test` | The shared Rust core: rules, store, export and import, the change token the app polls. |
| `.\tools\win-smoke.ps1` (run by `test-vm.ps1 -Tests smoke`) | Builds, runs the CLI, then the in-app self-test (navigation, dialogs, notes, the shell layout and title bar) at several sizes in light and dark. |
| `.\tools\win-keys.ps1` (run by `test-vm.ps1 -Tests keys`, `narrow` and `seedtwo`, never on your desktop) | Real keystrokes/clicks: tabs (Ctrl+1–4), projects (Alt+1–9; Alt+2 and Ctrl+Alt+←/→ with `-SeedTwo`), focus after delete/add (`FOCUS.md`), F11 full screen, board and list keyboard navigation (Tab in, arrows, Enter, Tab out, Delete on the focused card), new project (Ctrl+Alt+O / palette), mark done, archive, rename, pin and new-module palette commands, list/Kanban (remembered per project), List drag onto another lane, project reorder (Manage projects drag, Home rows, Alt+Shift+arrows on a dot), F2 on a project row or dot renames it, Copy code on fenced code in the notes preview, About from the Help menu, Settings pages, Shift+F10 on a Home task row, the notes Preview-while-editing toggle, Ctrl+N, lane nudge, Copy ID, due presets, sidebar, dirty inspector, Delete (with and without confirmation), F2, checklist, Enter lists, CLI poll. `-Narrow` / `-SeedTwo` as documented. The VM needs the host idle while it runs. |
| `.\tools\win-mcp-smoke.ps1` | `openboard mcp` on a temp store: `initialize` and `list_projects`. |
| `.\tools\win-corrupt-store.ps1` | Startup dialog when the SQLite file is unreadable (isolated temp data only). |
| `.\tools\test-windows.ps1` | Core (with and without `--features sync-net`), Shell tests, PresetCheck, BackupCheck, SyncCheck; `-Ui` (includes `win-keys`, `win-keys -SeedTwo`, MCP smoke, optional `-Narrow`), `-CorruptStore`, `-Mcp`, `-Installers` (needs `package.ps1 -Installer -Msi` first). |
| `dotnet run --project tools\PresetCheck` | Pure logic: due-date presets, adding to PATH, checklist and list-continuation rules. |
| `dotnet run --project tools\BackupCheck` | Backups, stale saves, and a damaged data file. |
| `dotnet run --project tools\SyncCheck` | Two temp stores pair over loopback, sync both ways, unpair and turn sync off (needs `.\build.ps1` first for the DLL with sync; leaves no Credential Manager entries). |
| `.\tools\win-installers.ps1` | Really installs, upgrades and uninstalls `OpenBoard-Setup.exe` and the MSI from `dist\` (run `package.ps1 -Installer -Msi` first). Refuses to run if OpenBoard is installed. |

`tools\test-app.ps1` makes the scripts close the test copy of the app they start, even if they are cut short.
`.\tools\capture-ui.ps1` and `capture-matrix.ps1` take screenshots of a running app.

## Distribution

The release version is in the [VERSION](VERSION) file: edit it to bump the release. `package.ps1` uses it
unless you pass `-Version`.

Release build, portable zip, installer, and MSI:

```powershell
.\package.ps1                      # dist\OpenBoard-<version>-win-x64.zip
.\package.ps1 -Installer           # also dist\OpenBoard-Setup.exe
.\package.ps1 -Installer -Msi      # also dist\OpenBoard-<version>-win-x64.msi
.\tools\win-installers.ps1         # installs, upgrades and uninstalls them for real, and checks the result
```

The installer needs [Inno Setup](https://jrsoftware.org/isinfo.php) 6 or later
(`winget install JRSoftware.InnoSetup`); its script is `installer/OpenBoard.iss`. It installs for the
current user without administrator rights (to `%LOCALAPPDATA%\Programs\OpenBoard`, or all users if you
choose that), adds a Start menu shortcut and an optional desktop one, registers an uninstaller in
Settings › Apps, and upgrades an existing install in place. Uninstalling removes the program only; the
projects in `%LOCALAPPDATA%\OpenBoard` stay. Silent install: `OpenBoard-Setup.exe /VERYSILENT /CURRENTUSER`.

`OpenBoard-Setup.exe` has no version in its name, so `releases/latest/download/OpenBoard-Setup.exe`
always points at the newest release. The installer and the app are not code-signed, so SmartScreen
may warn on first run. A winget manifest template for the installer lives in `dist/winget/`; the
script prints the installer's SHA256 for it.

**MSI.** For deployment tools there is also a Windows Installer package, `OpenBoard-<version>-win-x64.msi`
(WiX 5, restored from NuGet, so nothing to install; the project is `installer/msi`). Like the `.exe` it is
per user: no administrator rights, installs to `%LOCALAPPDATA%\Programs\OpenBoard`, adds a Start menu
shortcut, appears in Settings › Apps, and keeps your projects when uninstalled. Silent install:
`msiexec /i OpenBoard-<version>-win-x64.msi /qn`. A newer MSI upgrades an older one, and an older one is
refused. It has no wizard, only a progress bar. Install the `.exe` or the MSI on an account, not both: they
use the same folder.

The MSI build turns off four WiX checks (ICE03, ICE38, ICE64, ICE91; reasons are in
`installer/msi/OpenBoard.Msi.wixproj`), so `tools/win-installers.ps1` is what proves it installs,
upgrades and uninstalls cleanly. Run it before releasing. It refuses to run if OpenBoard is already
installed, and never touches your projects.

## Data location

| Platform | Default store |
| --- | --- |
| Windows | `%LOCALAPPDATA%\OpenBoard\OpenBoard.sqlite` |
| macOS | `~/Library/Application Support/OpenBoard/OpenBoard.sqlite` |

The same file opens on either OS if you copy it (use one writer at a time).

## Agents (CLI / MCP)

`.\build.ps1` also builds `openboard.exe` and copies it next to `OpenBoard.Win.exe`; the installers ship it too.

Put it on your PATH (optional): in the app, Settings › Command line › **Add openboard to PATH**, then open a
new terminal. From a source build you can instead run:

```powershell
.\install-cli.ps1
```

The app notices changes the command or an agent makes while it is open, within a few seconds.

To add the MCP server to Claude Code, use Settings › **Copy MCP command** (or **Copy MCP command for WSL**) and paste the line into a terminal.

The CLI uses the Windows default store above and **creates the database** on first use (no Mac app required).

```powershell
openboard projects
openboard add WEB "First project"
```

Override the file with `--store` or `OPENBOARD_STORE`.

## Sync between PCs

Settings › Sync keeps your projects the same on your own PCs, with no account and no server of ours. **Turn on sync** on
each PC, then pair them once: on one PC choose **Show a code** (valid for 10 minutes, used once), on the other choose
**Enter a code** and paste it. Windows may ask whether to allow OpenBoard on the network; allowing it lets the PCs
connect directly. After that a change on one PC shows up on the other by itself while both are running. The Sync dialog
lists the paired devices (online, last synced) and can unpair them or turn sync off; turning it off keeps your
projects. OpenBoard saves a backup before it first syncs with a new device.

Your data goes straight between your PCs, encrypted. To find each other the PCs use relay and DNS servers (n0's by
default); those see network addresses and how much is sent, never your projects or tasks. To use a relay of your own,
set `OPENBOARD_SYNC_RELAY` to its URL before starting OpenBoard. This PC's sync key is kept in Windows Credential
Manager ("OpenBoard sync"). `openboard sync` (see `openboard sync help`) does the same from the command line; do not
run its `serve` or `run` for a store while the app is running, because the app already runs the sync for it. Sync
needs the core built with the `sync-net` feature, which `build.ps1` does; a plain `cargo build` leaves it out.

## Architecture

Keyboard focus rules for board commands are in [FOCUS.md](FOCUS.md).

```text
OpenBoard.Win (WinUI 3, C#)
    → OpenBoard.Core (P/Invoke)
        → openboard_core.dll (Rust, UniFFI + small C ABI in core/src/ffi.rs)
            → OpenBoard.sqlite
```

Long term, replace the thin C ABI with full UniFFI C# bindings when we add them.

## What works today

Everything the Mac app does, except what is skipped on purpose (the Arc-style pages and swiping, glass and
per-project accent, the app-icon picker): see [PARITY.md](PARITY.md) for each feature, where it lives, and how
it is tested.

- **Shell:** a Help menu with Keyboard shortcuts and About (name, icon, version, release date, this repository and a credit to the original OpenBoard), projects reorder by drag in Manage projects and on Home and by Alt+Shift+arrow keys on a dot or row, Settings in six pages (General, Board, Appearance, Data, Connections, Shortcuts) with search across all of them, a right-click or Shift+F10 menu on Home task rows, sidebar with the project list and project dots, Mica, inset page card (toggle and inset in Settings), menu bar in the title bar, Home dashboard, a floating notice for errors and confirmations, a clear screen when the data file cannot be opened.
- **Board:** Kanban and list (each project remembers its own; Settings sets the default), drag-move in both (in the list, a group header or the collapsed Done row is a drop target), lanes with "Counts as", filters (remembered per project on this PC), a **...** menu on every card, a coloured priority dot before the priority text (grey on done cards), and a task panel with History (with Restore this value), Created and Completed times, and Release for work items an agent holds (panel, card menu, Task menu, palette, Ctrl+Alt+L). History says who made each change and whether sync applied it. Archived tasks can be restored or deleted for good (it always asks first). Optional **swimlanes** (Settings › Launch turns them on; Display › Swimlanes picks module, priority or label per project) for the Kanban layout.
- **Git and other tools:** a project can point at a local Git repository (Project settings; per PC, not synced), and a work item can link to a commit with a details dialog and Open on GitHub (needs Git). Links that connectors make to items in other tools show read-only under Outside in the task panel.
- **Connectors:** Settings › Connectors (also in the palette) lists installed connectors with an on/off switch, schedule (presets or a cron line), Run now or Stop, settings and write-only secrets, Validate, actions, log and permissions; adding one shows what it asks for first, and Reset and Remove ask first. Project settings has a Connectors section (per-project switch and settings). Connectors run while the app is open; Stop, or closing the app, also ends the processes a script started (a button in the title bar shows while one needs a look, including a pending question, and opens Connectors; it clears when the connector runs cleanly); `openboard connector serve` runs them without the app. Runs on the shared Rust `ConnectorHub`, so the rules are upstream's.
- **Notes:** Markdown with a toolbar and preview, clickable checklist boxes, Enter continues lists, fenced code with copy and per-language colours, links, and a Preview while editing toggle that keeps the rendered note on show while you type. In the editor, Ctrl+Enter or Ctrl+click ticks the checklist item or opens the link at the cursor.
- **Links:** link a work item to another one (blocks, blocked by, relates to) or to evidence (a URL or file path); a "Blocked" chip shows on cards and rows while an open item blocks them. Ctrl+Shift+L, the Task menu, the card menu or the palette adds a link; the task panel lists and removes them. The CLI and MCP have `link` and `unlink`. Not in the Mac app.
- **Commands:** the Ctrl+K palette searches and runs task and project commands, and jumps to a setting; shortcuts use Ctrl and Alt, are shown on the menus, and Ctrl+/ opens a Keyboard shortcuts dialog listing them all. With nothing typed the palette lists your projects first, then New task and New project. Settings has Copy MCP command and Copy MCP command for WSL.
- **Projects and data:** modules (archive and unarchive; archived ones sit under Archived on the Modules page and leave the sidebar), labels, pins, themes (pick an icon and colours when you create a project; Settings has a Theme colors choice: window and sidebar, sidebar only or off; one project menu on sidebar rows, dots and Home tiles via right-click, Shift+F10 or the Menu key), import (merge or replace), per-project export, archive, daily backups (checked at startup and every hour while the app runs; a failed check shows a notice), the CLI and MCP.
- **Releases:** an installer, an MSI and a zip, all per user.

After changes, build Release with `.\build.ps1` and run `.\tools\test-vm.ps1`; it needs a Release build (Debug is too slow for the VM UI tests).