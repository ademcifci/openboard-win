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
| UI automation | `.\tools\win-keys.ps1 -Debug` |
| Manual shell pass | See checklist below |

Shortcut: `.\tools\test-windows.ps1` (add `-Ui` for smoke + win-keys after build).

## Phase log

| Phase | Status | Notes |
|-------|--------|-------|
| 0 Harness | in progress | Branch, test-windows.ps1, Shell.Tests |
| 1 OpenBoard.Shell move | | AppSession, ProjectNavigationArgs |
| 2 MainWindow partials | | |
| 3 ShellProjects | | |
| 4 ShellNavigation | | |
| 5 ShellTaskCommands | | |
| 6 StorePollPolicy | | |
| 7 Docs + nav self-test | | |
| 8 Final gate | | |

## Target file map

- `OpenBoard.Shell/` — session, navigation, project list, task commands, poll policy
- `OpenBoard.Win/MainWindow*.cs` — thin WinUI partials
- `tests/OpenBoard.Shell.Tests/` — xUnit over shell behavior

## Manual shell pass (10–15 min)

- Light + dark: project board/list, task panel, inspector resize, scrim, card scroll-back
- Sidebar hide/show (Ctrl+`), resize
- Dirty inspector blocks navigation (notice: Unsaved work item)
- Alt+1–9, Ctrl+1–4, space dots
- Palette + export notice in title bar; close notice
- Narrator: task panel title, sidebar project row