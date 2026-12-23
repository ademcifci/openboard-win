# Keyboard focus after board commands

The board is rebuilt from scratch on every render, so the element that had keyboard focus is destroyed whenever a
command changes the board. Without help, focus falls to the window (the menu bar or title bar) and a keyboard or
screen-reader user loses their place. This page is the rule for keeping it.

## The rule

**A command that deletes, moves or adds a card (or lane) must say where focus goes, right before it applies the new
board.** Do it with `BoardPage.ExpectBoardFocus`; the next render honours the request once.

```csharp
// 1. At the very start of the command, before any flush, dialog or await:
var focus = CaptureFocus();                      // MainWindow.Tasks.cs (or page.FocusOrigin() on the board page)

// 2. After the awaits, immediately before Session.SetBoard / ApplyBoard:
ExpectFocus(BoardFocus.Leave, task.Id, focus);   // or page.ExpectBoardFocus(...)
Session.SetBoard(updated);
```

Why capture at the start: a confirm dialog or a flyout holds focus while the command runs, and after a ContentDialog
closes focus sits on the title bar until `ShellDialogs` puts it back (low priority, possibly after the render).

## Which kind to use

| Kind | Meaning | Focus goes to |
|---|---|---|
| `Keep` | The card stays on the board: lane nudge, Status/Priority/Type/Labels, rename, lane move, lane rename, lane status | The same card (or lane header) wherever it is now |
| `Leave` | The card leaves its lane: delete, archive, mark done | Next card in the old lane; else the previous card; else that lane's header |
| `Show` | Something new appeared: add card (composer, New task dialog, Ctrl+N), restore from archive, add lane | The new card (or the new lane's header) |

Deleting a lane falls back to the neighbouring lane's header.

## When focus is deliberately left alone

- Focus was not on the board when the command started (palette, task panel, a text box): the request is a no-op.
  The exception is a command run from the task panel for the selected task (`fromPanel`), which still has a place.
- The user moved focus themselves (into the task panel, a text box, a flyout or a dialog) before the render.
- The request is older than 2 seconds (it never got a render, so it must not fire later).
- A command acting on a card other than the focused one leaves focus where it is (`BoardNav.Plan`).

## How it is built

| Piece | Where | Tested by |
|---|---|---|
| Pure policy: `BoardFocus`, `BoardNav.Plan`, `Resolve`, `Restore(follow)` | `OpenBoard.Shell/BoardNav.cs` | `BoardNavTests` (xunit) |
| Pending request, `ExpectBoardFocus`, `FocusOrigin`, `ReturnFocusIfLost`, `RememberMenuOrigin` | `OpenBoard.Win/BoardPage.Keyboard.cs` | self-test |
| Dialog return hook | `OpenBoard.Win/ShellDialogs.cs` | self-test (`CheckBoardFocusMechanismAsync`) |
| Call sites | `MainWindow.Tasks.cs`, `BoardPage.xaml.cs`, `BoardPage.Menu.cs`, `MainWindow.Dialogs.cs` | `CheckBoardFocusAfterCommandsAsync` |

Flyouts: a command started from a card or lane menu would find focus inside the popup, so the board item that opened
the menu is remembered when the flyout opens (`RememberMenuOrigin`, valid for 2 s and only while focus is in the menu or lost, not in the task panel or a text box).

## Checklist for a new command

1. Pick `Keep`, `Leave` or `Show` from the table.
2. Capture the focus origin first thing; arm `ExpectBoardFocus` after the awaits, right before the board is applied.
3. Add a case to `CheckBoardFocusAfterCommandsAsync` (`MainWindow.SelfTest.cs`) that asserts the exact card or header
   and that focus is not on the menu bar. Add policy cases to `BoardNavTests` if the rule is new.
4. Add a `win-keys` step only if the real-key path differs from what the self-test drives.

## List layout

The list uses the same requests: rows and group headers are the focus items (header row 0, tasks 1..n, no Add row).
An emptied group is not drawn, so deleting its only row lands on the next group's header, or the last group's.
Switching layout keeps focus on the same task (captured before the hosts' Visibility changes); a position the new layout
lacks (the Kanban Add row) falls back to that lane's header; with focus off the board only the roving stop follows.
`CheckBoardListFocusAfterCommandsAsync` drives it.

## Links

Adding and removing links follows the same rules, but the panel's Links section has its own order:

| Command | Focus goes to |
|---|---|
| Add link from the board, a card menu, the Task menu or the palette (`Keep`) | The same card; the "Blocked" chip appears on the target card |
| Add link from the task panel | The new row's link button |
| Remove link in the panel | The next row; else the previous row; else the "Add link…" button (`LinkFocus.After`, `OpenBoard.Shell/LinkFocus.cs`) |

A row with nothing to open (evidence that is neither a web address nor a full path) has no link button, so focus goes to its Remove button.
"Link added" / "Link removed" are written to the panel's status text, a polite live region. Driven by `CheckLinksAsync`; unit tested by `LinkFocus_after_remove`.

## Selection vs focus

Selected and focused are different things, and neither is shown by colour alone:

| State | Shows |
|-------|-------|
| Selected only | 2px accent outline plus a 3px accent bar inside the left edge |
| Focused only | the offset focus ring (2px ring, 2px gap) |
| Selected and focused | the ring plus the bar; the outline is hidden so there is one ring |

The bar (cards and list rows, `CreateSelectionBar`) matches the sidebar's selected-project pill (3px wide, radius 1.5, 4px inset)
and is at least 3:1 against the card fill. Screen readers get `SelectionItem.IsSelected` on cards (not lane headers).
`CheckFocusVisualsAsync` drives all three states in both layouts.

## Swimlanes (Settings turns them on; Board, Kanban layout only)

A swimlane board keeps the roving model: each lane is still one column. Row 0 is the lane header, rows 1..n are that lane's cards
read row by row (swimlane row 1's cards, then row 2's, ...), and the last stop is the lane's "Add work item" in the footer under
the last row. Up and Down therefore walk the lane's cards in visual order; Left and Right keep the row index, as on the plain board.
The swimlane row headers are ordinary Tab stops (buttons named "High, 2 work items, expanded"), outside the roving model: Enter or Space
collapses or expands the row, and focus is put back on that header after the board is rebuilt. Cards of a collapsed row are not nav
stops. In label mode a task with several labels shows in each label's row, so it is a stop in each. `CheckSwimlanesAsync` drives the setting, the rows, a drop and collapse.

## Not covered

Everything above, including the archived-restore and delete-lane dialogs and the "Counts as" submenu, is driven by
`CheckBoardFocusAfterCommandsAsync` and `CheckBoardListFocusAfterCommandsAsync`.

## Hover

One fill for every hover: `ObHoverFillBrush` / `ObPressedFillBrush` (`Themes/ControlStyles.xaml`, Light, Dark and HighContrast
dictionaries; Light/Dark equal `ObTheme.ControlHover` / `ControlPressed`). Buttons overlay it in their templates; cards and list rows
swap their fill to `ObTheme.CardFillHover` (the same token over the card, opaque). There is no opacity change, lift or shadow movement.

- Hover changes the fill only, so it never hides the selected stroke, the left bar or the focus ring (they are separate from the fill).
- The `...` button is always visible at full opacity (it is a tab stop for keyboard users), so hover has nothing to reveal.
- Dialog text fields keep their fill on hover. At rest they have a 1px border (`ObTheme.FieldBorder`, at least 3:1 on the dialog surface); focused,
  the border becomes the `ObFocusRingBrush` colour at 2px (`DialogChrome.StyleField`), the only focus indicator.
- Dialog combo boxes: hover and pressed use the shared fill over the field, the border never changes, and WinUI's accent underline is off in every state,
  so the system focus ring is the single indicator. Done per instance (resources on the control); implicit ComboBox, DropDownButton and ListViewItem styles crash in WinUI 2.7.
- HighContrast: the fills are transparent (a Highlight fill would hide text, which keeps its own colour) and hover/pressed draw a 2px Hotlight outline instead (`ObHoverOutlineBrush`, transparent in Light and Dark). Check it by eye.
- Sidebar project rows (a `ListView`) still use WinUI's own hover; sidebar nav buttons use the shared token and 4px spacing so rings do not overlap neighbours.

`CheckFocusVisualsAsync` checks the tokens, hover/rest difference, 4.5:1 text on the hover fill, the dialog field focus and rest contrast in both themes.

## Settings pages

Settings has a left list of six pages (General, Board, Appearance, Data, Connections, Shortcuts). Tab order: search box, the pages list (one stop; the arrow keys move and the selection follows focus), the page's controls, then Close. Esc clears the search first, then closes the dialog. A search shows matches from every page; with an empty search only the selected page's rows show. The `win-keys` step "Settings pages" checks the arrows and the Tab hand-off.

## Moving projects

Alt+Shift+Left/Right on a focused project dot, or Alt+Shift+Up/Down on a focused row on Home, moves that project one place (no wrap; Ctrl, AltGr and typing never count). Every move reloads the store and rebuilds the dots and rows, so each rebuild puts keyboard focus back on the same project's dot or row (`RebuildSpaceDots`, `RefreshSidebarProjects`): a focus fix that only ran inside the move command would be lost at the reload. Each dot says its place ("2 of 5") and its row and dot say how to move them. Manage projects keeps Move up and Move down next to the drag. F2 on a focused row or dot opens Rename for that project; the dialog closes with focus on the title bar (`ShellDialogs` restores focus only for the board), so `RenameKeyAsync` puts it back on the same row or dot by project id (`FocusProjectRowOrDot`). The `win-keys` seedtwo steps check the keys and that focus stays.
