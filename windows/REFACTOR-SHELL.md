# MainWindow shell refactor log

Branch: `refactor/shell-layer`

## Definition of done (every phase)

| Step | Command |
|------|---------|
| Core | `cd core && cargo test` |
| Shell unit tests | `dotnet test windows/tests/OpenBoard.Shell.Tests` |
| Logic tools | `dotnet run --project windows/tools/PresetCheck` and `BackupCheck` |
| Build | `cd windows && .\build.ps1` |
| In-app self-test | `.\tools\win-smoke.ps1` |
| UI automation | `.\tools\win-keys.ps1` (leave machine idle; drives foreground window) |
| Narrow UI automation | `.\tools\win-keys.ps1 -Narrow` at 800 px (`OPENBOARD_WIN_KEYS=1`) |
| Corrupt store dialog | `.\tools\win-corrupt-store.ps1` |
| Manual shell pass | Checklist below (deferred items only) |

Shortcut: `.\tools\test-windows.ps1` (`-Ui`, `-Ui -Narrow`, `-CorruptStore`).

## Phase log

| Phase | Status | Notes |
|-------|--------|-------|
| 0 Harness | done | `test-windows.ps1`, xUnit project, solution |
| 1 OpenBoard.Shell | done | `AppSession`, `ProjectNavigationArgs` |
| 2 MainWindow partials | done | `extract_mainwindow_partials.py`; coordinator ~398 lines |
| 3 ShellProjects | done | `ReloadProjectsAsync` |
| 4 ShellNavigation | done | `ShellNav`, `SyncProjectContext`, win-keys nav steps |
| 5 ShellTaskCommands | done | Task menu store ops |
| 6 StorePollPolicy | done | `OnStorePollTick` |
| 7 Docs + nav self-test | done | PARITY, UI-HANDOFF, other-windows-port; `shell-nav` log line |
| 8 Final gate | done | See metrics below |

## Metrics (phase 8)

| Item | Result |
|------|--------|
| `MainWindow.xaml.cs` | ~398 lines (ctor + accelerators in main file) |
| Largest partial | `MainWindow.SelfTest.cs` ~893 lines |
| `OpenBoard.Shell.Tests` | 22 tests (AppSession sync, dirty navigation block, projects, tasks, poll policy) |
| `win-smoke.ps1` | Panel pickers, list/Kanban toggle, export notice (self-test export path), import sample |
| `win-keys.ps1` | Tabs, projects, due presets, pin/new-module/new-project (Ctrl+Alt+O + palette), delete on/off, lane nudge, CLI poll; `-SeedTwo` for Alt+2 |
| `win-mcp-smoke.ps1` | `openboard mcp` initialize + `list_projects` on a temp store |
| `test-windows.ps1 -Installers` | Real install/uninstall when `dist\` has exe and msi |
| `win-corrupt-store.ps1` | Startup “Can’t open your data” dialog |

## What stayed in WinUI

`MainWindow.*.cs` partials: frames, sidebar chrome, dialogs, inspector layout, title-bar notice regions, keyboard wiring, nav self-test harness.

## Manual shell pass (10–15 min; automation defers these)

Already covered in CI / keys / self-test: phase-1 keys/smoke items plus archive (palette/menu), palette rename, list/Kanban palette, Ctrl+N, Ctrl+bracket lane nudge, panel priority picker, export notice, corrupt-store dialog (`-CorruptStore`).

Still manual:

- Pin and board **drag** reorder between lanes
- **150%** scaling polish; label colour flyout; theme editor / manage projects full flows
- **Narrator** names and focus; title-bar **Alt access keys**; double-click maximise
- Sidebar **resize**; space dots; list layout; export notice **appearance**
- **Installers**, ARM, SmartScreen (`win-installers.ps1` on a clean account)