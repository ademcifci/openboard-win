<p align="center">
  <img src="windows/OpenBoard.Win/Assets/Square150x150Logo.scale-200.png" alt="" width="96" height="96">
</p>

<h1 align="center">OpenBoard for Windows</h1>

<p align="center"><b>Plan. Organize. Execute.</b><br>
A small, native project manager for one person, on your Windows PC, with room for your AI agents.</p>

<p align="center">
  <a href="https://github.com/ademcifci/openboard-win/releases/latest/download/OpenBoard-Setup.exe">Download for Windows</a> ·
  <a href="https://github.com/ademcifci/openboard-win/releases">All downloads</a> ·
  <a href="#build-from-source">Build from source</a> ·
  <a href="https://github.com/igorsyrbu/openboard">The original Mac app</a>
</p>

> **This is an unofficial Windows port, not the official Windows version of OpenBoard.**
>
> **OpenBoard was created by [Igor Syrbu](https://github.com/igorsyrbu)**
> ([igorsyrbu/openboard](https://github.com/igorsyrbu/openboard)): the design, the Mac app, and the
> Rust core that everything here is built on. Igor's repository has its own Windows version. This fork
> is separate from it and is not made or endorsed by Igor.
>
> It is a native WinUI 3 app on the same core and the same data file, but its features, design and
> release schedule can differ from the Mac app and from the official Windows version. Some features
> exist only here and some only there. For example, sync in this port is its own and does not work with
> sync in the Mac app. Please report problems with this port here, not in Igor's repository.
>
> The Mac app and its downloads live in Igor's repository. A copy of its code is kept in
> [mac-reference/](mac-reference/README.md) to read, and is not built or maintained here.

<p align="center">
  <img src="windows/shots/light-board-task.png" alt="The OpenBoard Kanban board with a work item open in the task panel (light theme)">
</p>

No accounts, no cloud, no seats. Your data stays in one file on your computer, and you can export it
as JSON whenever you like.

The installer is about 32 MB (37 MB for the MSI) and installs about 130 MB, because it bundles its runtime, so
there is nothing else to install. The
app's idle CPU and memory haven't been measured yet.

## Features

- **Kanban or List**, remembered per project. Backlog as the first column, your own lanes after it (rename, reorder, delete,
  and choose whether a lane counts as To Do, In Progress, or Done). Drag a card and the lane makes
  room; Ctrl+] and Ctrl+[ move it a lane, Ctrl+Enter marks it done.
- **Work items** with ids like `WEB-12`, four types, five priorities, colored labels, due dates (with
  quick Today, Tomorrow, and next-week choices), modules, and Markdown notes. F2 renames, and Delete
  asks before deleting.
- **A menu on every card** (the **…** button): status, priority, type, labels, pin, copy the id,
  archive, delete.
- **Task panel** beside the board with Details and **History**: every change to a work item, one
  entry per change, what it was and what it became, with the time. **Restore this value** on an
  entry brings an earlier value back as a new edit. Each entry also says who made the change (for
  example `cli`) and, for a change that arrived by sync, whether it was applied or refused. The panel
  also shows when the item was created and completed.
- **Agents on a work item**: a "Held: name" chip on cards and rows while an agent has it, and a
  **Release** hands it back: from the panel, the card menu, the Task menu, Ctrl+K or Ctrl+Alt+L.
- **Git commits**: link a work item to a commit of the project's repository (set the folder in Project
  settings, kept on this PC only), see its details and open it on GitHub. Needs Git installed.
- **Links to other tools**: items a connector tied to a work item (for example a GitHub issue) show
  under Outside in the Links section, read-only, with Copy ID.
- **Connectors**: Settings › Connectors lists the connectors you have, with an on/off switch, how often each runs,
  Run now, its settings and saved secrets, Validate, actions and its log. Adding one shows what it asks for
  first. Project settings has a Connectors section for connectors that work per project. They run while
  OpenBoard is open, and a notice tells you when one needs a look.
- **Swimlanes** (off by default): turn them on in Settings › Launch, then choose Display › Swimlanes
  for a project to split the board into rows by module, priority, or label. Dropping a card in another
  row changes that value.
- **Projects.** The sidebar shows Home and the project's Overview, Board, Modules, and Labels, then
  pins, modules, and labels. Switch projects from the list, the row of project dots, Alt+1–9,
  Ctrl+Alt+←/→, or View → Previous / Next project. Drag a project (in Manage projects or on Home) or use Alt+Shift+the arrow keys on a project dot or row to reorder them. The board works from the keyboard and with a screen
  reader: Tab in, arrows to move, Enter to open a card. F11 is full screen.
- **A theme per project**: sidebar colors, light or dark, with an emoji or symbol as its icon
  (Ctrl+Shift+T).
- **Home** (Ctrl+0): what's overdue, due this week, and in progress across every project. A right-click
  or Shift+F10 on a task opens a menu (Open, Mark done, Copy ID, Archive, Delete).
- **Ctrl+K** searches every project (titles, ids, notes, labels, modules; words in any order, any
  language) and runs commands: new work item, mark done, rename, pin, archive, move to a lane, go to
  a tab, switch the layout, and more. Type the name of a setting to jump straight to it in Settings.
- **Notes** are Markdown with a toolbar and a Preview (a toggle keeps it on show while you type). Enter
  continues a list, checklist boxes can be clicked in the preview, and fenced code has a copy button and
  colours for 16 languages.
- **Window**: Ctrl+\ hides the sidebar, the page sits in a frame (Ctrl+Alt+F), and the app follows
  light, dark, or system and your Windows accent color.
- **Archive** work items: off the board and out of search, history kept, back in a click.
- **Your data**: one SQLite file, export everything or one project as JSON (Ctrl+Shift+E), import
  merged or replacing (Ctrl+Shift+I), and a daily backup (the newest 14 are kept).
- **Agents**: the `openboard` command and its MCP server let Claude, Codex, or any agent list, add,
  edit, move, and archive work items. The app shows each change within a few seconds. See
  [AGENTS.md](AGENTS.md).
- **Keyboard first**: every action has a menu item, and most have a shortcut, shown on the menu. Ctrl+/ lists them all. Help › About shows the version and release date.

Try it with test data: File › Import… and pick `samples/sample-data.json`.

## Screenshots

Taken from the app with `samples/sample-data.json`; light on the left, dark on the right
(`windows/tools/make-screenshots.ps1` retakes them).

| Light | Dark |
| --- | --- |
| ![Board](windows/shots/light-board.png) | ![Board](windows/shots/dark-board.png) |
| ![List layout](windows/shots/light-list.png) | ![Task panel](windows/shots/dark-board-task.png) |
| ![Home](windows/shots/light-home.png) | ![Home](windows/shots/dark-home.png) |
| ![Modules](windows/shots/light-modules.png) | ![Modules](windows/shots/dark-modules.png) |
| ![Labels](windows/shots/light-labels.png) | ![Labels](windows/shots/dark-labels.png) |
| ![Command bar](windows/shots/light-command-bar.png) | ![Command bar](windows/shots/dark-command-bar.png) |

## Install

**Download** [OpenBoard-Setup.exe](https://github.com/ademcifci/openboard-win/releases/latest/download/OpenBoard-Setup.exe)
and run it. It installs for your user (no administrator needed), adds a Start menu shortcut, and
appears in Settings › Apps, where you can uninstall it; uninstalling never deletes your projects. The
installer isn't code-signed, so Windows SmartScreen may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

Also on [Releases](https://github.com/ademcifci/openboard-win/releases): a portable zip,
`OpenBoard-<version>-win-x64.zip`, and an MSI for deployment tools, `OpenBoard-<version>-win-x64.msi`
(`msiexec /i <file> /qn`; also per user). Use the installer or the MSI, not both.

It needs Windows 10 version 1809 or later on a 64-bit Intel or AMD PC (ARM isn't built or tested yet).
Newer versions install over older ones; download the new installer and run it.

## Build from source

Requirements: Windows 10 1809 or later, [Rust](https://rustup.rs/) (stable), and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The installer also needs
[Inno Setup](https://jrsoftware.org/isinfo.php) 6 or later.

```powershell
git clone https://github.com/ademcifci/openboard-win
cd openboard-win\windows
.\build.ps1 -Run
```

This builds the Rust core, then the app, and starts it. `.\package.ps1 -Installer -Msi` builds the
zip, the installer, and the MSI. The checks, the tests, and how releases work are in
[windows/README.md](windows/README.md).

## Agents

```powershell
openboard help                                  # the guide, for people and agents
openboard add WEB "Fix the footer links" --label Bug
claude mcp add openboard -- openboard mcp       # or any MCP client
```

`openboard.exe` is installed next to the app. In Settings, under Command line, choose **Add openboard
to PATH** and open a new terminal. Agents use the same names and rules as the app, and archive instead
of delete. In Settings, **Copy MCP command** (or **Copy MCP command for WSL**) puts the `claude mcp add` line
for your install on the clipboard. The full guide is [AGENTS.md](AGENTS.md).

## How it's built

```text
WinUI 3 app (windows/OpenBoard.Win)
   |  a small C interface (core/src/ffi.rs)
Rust core (core/): models, rules, SQLite, export and import, the agent command
```

Data lives in `%LOCALAPPDATA%\OpenBoard\OpenBoard.sqlite`. The Mac app by igorsyrbu used the same
core and file format; its code is in [mac-reference/](mac-reference/README.md), and
[windows/PARITY.md](windows/PARITY.md) compares the two feature by feature. The second half of
[AGENTS.md](AGENTS.md) is the map of the code and its rules, for people and agents changing it.

## Contributing

Issues and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE). The original app is copyright igorsyrbu; this Windows version is released under the
same license.
