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
| Manual shell pass | Checklist below |

Shortcut: `.\tools\test-windows.ps1` (add `-Ui` for smoke + win-keys after build).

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
| `OpenBoard.Shell.Tests` | 19 tests (AppSession, navigation, projects, tasks, poll policy) |
| `win-smoke.ps1` | Passed (all themes/widths) |

## What stayed in WinUI

`MainWindow.*.cs` partials: frames, sidebar chrome, dialogs, inspector layout, title-bar notice regions, keyboard wiring, nav self-test harness.

## Manual shell pass (10–15 min)

- Light + dark: project board/list, task panel, inspector resize, scrim, card scroll-back
- Sidebar hide/show (Ctrl+`), resize
- Dirty inspector blocks navigation (notice: Unsaved work item)
- Alt+1–9, Ctrl+1–4, space dots
- Palette + export notice in title bar; close notice
- Narrator: task panel title, sidebar project row