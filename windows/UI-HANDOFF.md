# OpenBoard Windows UI completion plan

## Purpose

Finish the WinUI 3 port as a polished Windows 11 application. The macOS app is the product and interaction reference, not a pixel template. Windows should preserve the same information hierarchy, speed, and quality while using Fluent controls, Windows input conventions, system accessibility, and native window behavior.

Do not add or change CI until the UI work and local verification described here are complete.

## Current state

The Windows app is functional and uses the same Rust core and SQLite schema as macOS:

```text
OpenBoard.Win (WinUI 3)
    → OpenBoard.Core (C# P/Invoke adapter)
        → openboard_core.dll
            → ProjectStore / SQLite
```

The main workflow exists: Home, project navigation, board/list layouts, task CRUD, lanes, inspector, Markdown, modules, labels, pins, themes, import/export, search, settings, and CLI synchronization.

Recent UI work introduced:

- Responsive board lanes and inspector width.
- Central session refresh and external-store polling.
- Fluent-style board toolbar menus.
- Contextual add-task and add-lane controls.
- Improved task cards, type icons, lane headers, counts, and overflow actions.
- Light/dark project chrome with mutable theme brushes.
- Persisted board display and launch preferences.
- A one-dialog-at-a-time coordinator.
- Improved text contrast and 36-pixel control sizing.

This is not yet a completed visual system. Some screens still mix default WinUI controls with custom templates, some dense states have not been tested, and inspector/dialog polish remains incomplete.

### Progress log (Dec 2025 handoff execution)

- Added shared chips (`TaskChrome`), list-row layout (`BoardPage.List.cs`), grouped inspector panels, semantic tokens (`ObAccentButtonStyle`, `ObPanelStyle`, error brush).
- Collapsed home “New space” composer behind a reveal action; toolbar filter shows active state.
- Save button in inspector appears only when dirty or on error.
- Migrated accent buttons to `ObAccentButtonStyle`; command palette and new-task dialog use panel/field tokens.
- Collapsible PINS sidebar section (persisted); done lane “older hidden” footer; module chip on cards (Display menu); board drag edge auto-scroll; project toolbar listens for display changes.
- List layout uses `CreateListRow`; Ctrl+J/K task selection; tab/Enter on list rows.
- Sidebar MODULES/LABELS foldable scope lists; History tab uses panel cards; Home header commands + wider dashboard grid.
- Command palette rows show title + kind column; display toolbar button shows accent when display prefs differ from defaults.
- Narrow-window inspector overlay with scrim dismiss; focus returns to board card on close.
- Shared `DialogChrome` helper; settings, project settings, theme, manage spaces, and archived tasks dialogs restyled.
- Command palette keeps selection across async refresh; Up/Down between field and results.
- Import JSON + replace confirm; destructive/archive/delete confirms via `DialogChrome`; picker/icon dialogs restyled.
- Inspector priority/type stack below 300px width; `capture-ui.ps1` supports `-Width/-Height/-Label`; `tools/capture-matrix.ps1` for wide/narrow shots.
- Escape dismisses space composer before clearing task selection; open dialogs keep focus.
- Export shows saved path ack; task cards have context menu (open, done, archive); toolbar scrolls on narrow widths.
- Capture prep env (`OPENBOARD_CAPTURE_PREP`) seeds list + inspector for matrix shots; drag cancel restores card visibility.
- Shell **InfoBar** for export success (auto-dismiss); overview dashboard actions + responsive stat grid; markdown preview contrast fixes.
- `OPENBOARD_APP_THEME=light|dark` for launch; `capture-matrix.ps1` captures light and dark passes.
- **Contrast pass:** `ShellDialogs` aligns `ContentDialog.RequestedTheme` with page chrome; Home no longer forces light brushes on a dark card; `DialogChrome.EnsureLabeled` replaces unreadable control headers; board scope filter hides lane chrome when empty and updates status counts.
- **Theme preview fix:** live theme editor preview no longer swaps global page text brushes (dialogs use `DialogChrome` colors per `DialogTheme`); Home dark window gets a dark sidebar wash and light sidebar text on Auto; board no longer shows stale total task count after load when scoped empty.
- **App dark:** `PageChromeTheme` always returns dark page chrome when the window is dark (project light/dark/auto no longer forces a light card). Sidebar labels stay light on dark app. All `ContentDialog`s use `ObDialogMinWidth` (520) via `ShellDialogs`.
- **Unified chrome:** App/window light or dark drives page, sidebar text, and dialogs together; project theme only tints the sidebar gradient. Per-project `ThemeMode` no longer splits Windows UI (still stored for Mac/export).
- **Single-tone shell:** `ShellBase` is one color per mode for window, frame, page card, and dialogs; sidebar is the only tinted surface (project colors). Windows theme editor is sidebar colors only; light/dark via Settings/Theme → Window appearance (`preferences.json`), system, or `OPENBOARD_APP_THEME`.
- **Theme propagation:** `MainWindow.RefreshNavigationChrome` re-themes board, inspector, and open dialog when appearance changes (fixes dark cards on light shell).
- **Dialogs:** One host (`DialogChrome.WrapDialogBody`), `DefaultContentDialogStyle`, theme the content tree only; shell via `Background` + `ContentDialogTopOverlay` (no visual-tree walk — that blanked modals).
- **UX review (6 rounds):** Mac screenshots used for hierarchy only. Board lanes are filled columns with the header inside and dashed empty-lane drops; cards are filled a step lighter (dark mode fixed). Shared state-shape icons (`TaskChrome.StatusIcon`), sentence-case headers, "project" wording instead of "space", compact project header, menu bar moved into the title bar with the sidebar toggle at the left, task panel properties as icon rows with label chips, modules/labels rows as cards with a "···" menu and a progress track, compact Home and Overview rows. New task dialog: borderless title, wrapping row of property dropdowns (`PropertyPicker`, `WrapFlowPanel`), toolbar shown only while notes have focus, "Create more", Enter in the title creates. Command palette: no heading, grouped, per-command icons and shortcuts. Task panel notes show the preview until focused (Tab, Enter, Space or click edits). Label colour is a swatch dropdown.
- **Minimum window size is 800 x 600 effective pixels** (presenter minimum = round(800 x DPI scale) x round(600 x DPI scale), re-applied when the scale changes; restore is clamped to it). Do not design below it; narrow-layout code stays. The smoke captures run at that size.
- Added smoke checks: notes preview/edit swap with autosave, title-bar passthrough region, new task dialog fits unscrolled, window minimum equals the scaled size.
- Not verified by hand: Alt access keys, double-click maximise, a real Enter keystroke in the new task title, minimum size at 150 % and across monitors, the open label-colour flyout, Narrator and contrast themes.
- Remaining high-priority work (as of Dec 2025): per-project theme screenshots, list-drag QA across lanes, acceptance walkthrough sign-off. The current list is in `next-session.md`.

### Progress log (Dec 2026: parity review, installers)

Driven by a review of another Windows port (a feature checklist and test script, no code copied) and by hands-on feedback. Details and test coverage per feature are in `PARITY.md`; open items are in `next-session.md`.

- **Cards:** actions moved from a right-click menu to a **...** button at the top right (`BoardPage.Menu.cs`: Open editor, Rename, Mark done, Status, Priority, Type, Labels, Pin, Copy ID, Archive, Delete). Right-click and middle-click do nothing (`OnTaskCardPressed` reacts to the primary button only). Click the selected card's title to rename; drag pinned items to reorder; Copy ID in the task panel. The add-label "+" and the card "..." are explicit 28 px (the button styles force a 36 px minimum that otherwise wins).
- **Commands and shortcuts:** the palette lists task commands only while a task is selected, plus project and view commands (`PaletteCommands`, `TryRunShellPaletteCommandAsync`). Alt+1-9, Ctrl+, F2, Delete (guarded by `IsTyping()` so Delete in a text box never deletes the task). Due-date presets (`DuePresets.cs`), lane "Counts as".
- **Notes:** the preview's checklist boxes are real check boxes (`MarkdownPreview`, `ChecklistText.cs`); Enter continues lists and quotes (`ListContinuation.cs`, hooked in `LiveMarkdownNotesControl`).
- **Shell:** the sidebar's nav list takes the free height inside a project (it was capped at 260 px and clipped); board status messages float at the bottom of the board instead of overlapping the filter banner; shell notices (`ShellNoticeBar`) float in the title bar's empty middle with their own clickable region (`UpdateNoticePlacement`), so nothing moves and nothing is covered. Startup shows a blocking "Can't open your data" dialog when the store cannot be read.
- **Settings:** Show in Explorer for the data file; Add openboard to PATH (`CliPath.cs`).
- **Core:** the Windows FFI's change token now comes from one long-lived connection per store (`core/src/ffi.rs`), so the app reliably picks up writes from the command line and agents.
- **Build and release:** warnings are errors; ARM64 wired up but never built; the app icon is the Mac's Columns icon (`tools/make-icon.ps1`, embedded in the exe); `windows/VERSION`; `package.ps1 [-Installer] [-Msi]` builds the zip, an Inno Setup installer and a per-user MSI.
- **Tests added:** `tools/win-keys.ps1` (real keys and clicks through UI Automation), `tools/win-installers.ps1` (real installs), `tools/PresetCheck` (pure logic), `tools/test-app.ps1` (closes test copies of the app), more in-app self-test checks, and Rust tests for the change token.
- **Tried and dropped:** styling Markdown in place on a `RichEditBox` (see `next-session.md` for the measurements).

## Non-negotiable direction

1. **Windows-native, not a Mac clone.**
   - Use Fluent geometry, command surfaces, focus visuals, system accent, Mica, native menus, and Windows keyboard behavior.
   - Use the macOS code to determine what information and actions matter, not to reproduce Liquid Glass or macOS chrome.

2. **One coherent component system.**
   - A control must not change radius, height, typography, or hover behavior merely because it appears on another screen.
   - Do not add screen-local hard-coded colors when a semantic token can be used.

3. **Readable before decorative.**
   - Body text, labels, placeholders, selected values, disabled states, and metadata must remain legible in light/dark mode and under every project theme.
   - Never use opacity alone when it causes text to fall below useful contrast.

4. **Progressive disclosure.**
   - Secondary forms such as lane creation and inline task creation stay collapsed until requested.
   - Destructive and infrequent actions belong in menus, not persistent button rows.

5. **Thin views, stable state.**
   - Keep store operations in `StoreClient`, session/navigation in `OpenBoard.Shell`, and WinUI in thin `MainWindow` partials.
   - Avoid adding more unrelated responsibilities to `MainWindow.xaml.cs`.

## Reference implementation map

### Windows

- Shell and sidebar: `OpenBoard.Win/MainWindow.xaml`, `MainWindow.xaml.cs`
- Project header/toolbar: `OpenBoard.Win/ProjectPage.xaml`, `ProjectPage.xaml.cs`
- Board rendering: `OpenBoard.Win/BoardPage.xaml`, `BoardPage.xaml.cs`
- Board drag: `OpenBoard.Win/BoardPage.Drag.cs`
- Task inspector: `OpenBoard.Win/TaskPanelPage.xaml`, `TaskPanelPage.xaml.cs`
- Markdown: `OpenBoard.Win/LiveMarkdownNotesControl.cs`, `MarkdownPreview.cs`, `ChecklistText.cs`, `ListContinuation.cs`
- Card menu: `OpenBoard.Win/BoardPage.Menu.cs`; shell notice: `ShellNoticeBar.xaml(.cs)`; due presets and PATH: `DuePresets.cs`, `CliPath.cs`
- Installers: `installer/OpenBoard.iss` (Inno Setup), `installer/msi/` (WiX), `package.ps1`, `VERSION`; tests in `tools/`
- Home: `OpenBoard.Win/MainPage.xaml`, `MainPage.xaml.cs`
- Shared styles: `OpenBoard.Win/Themes/AppTheme.xaml`, `ControlStyles.xaml`
- Design helpers: `OpenBoard.Win/Design/`
- Preferences: `OpenBoard.Win/AppPreferences.cs`
- Shell session/navigation: `OpenBoard.Shell/` (`AppSession`, `ShellNavigation`, `ShellProjects`)
- WinUI shell: `OpenBoard.Win/MainWindow*.cs`

### macOS behavior references

The Mac app's code is archived in `mac-reference/` (reference only). These files are in `mac-reference/Sources/OpenBoard/`:

- Shell: `ContentView.swift`
- Sidebar/navigation: `SidebarView.swift`, `Pins.swift`, `SpaceBar.swift`
- Board/list: `ProjectView.swift`, `BoardView.swift`, `BoardDrag.swift`
- Cards/chips: `TaskParts.swift`, `Theme.swift`
- Inspector/editor: `TaskDetailView.swift`, `NewTaskSheet.swift`, `Markdown.swift`
- Search/commands: `SearchPalette.swift`, `PaletteCommands.swift`, `AppCommands.swift`
- Settings: `Settings.swift`, `SettingsView.swift`

## Phase 1 — finish the design system

### 1.1 Semantic tokens

Consolidate the dynamic resources currently split between `AppTheme.xaml`, `ControlStyles.xaml`, and `ObTheme.cs`.

Required tokens:

- Page, frame, sidebar, lane, card, elevated card, field, hover, pressed, selected, divider, and focus surfaces.
- Primary, secondary, tertiary, disabled, on-accent, error, warning, and success text/icons.
- Standard spacing: 4, 8, 12, 16, 20, 24, 32.
- Standard radii:
  - 4: compact chips/badges.
  - 6–8: fields, command buttons, cards.
  - 10–12: grouped panels/page surfaces.
  - Full circles only for status dots, avatars, and true icon-only circular controls.
- Standard heights:
  - 28–32: compact icon/overflow controls.
  - 36: toolbar buttons, fields, normal actions.
  - 40: prominent form actions only when needed.
- Typography:
  - Page title: 24–28 semibold.
  - Section title: 14–16 semibold.
  - Body/control: 13–14.
  - Metadata: 11–12, but with sufficient contrast.

`ObChrome.SetBrush` must continue mutating existing brush objects so `StaticResource` references update when project themes change.

### 1.2 Shared controls/styles

Create or finish reusable styles for:

- Standard text button.
- Accent text button.
- Icon button.
- Toolbar menu button.
- Sidebar row (normal/hover/selected).
- Field and combo box.
- Tab row.
- Property chip.
- Card surface.
- Inline disclosure/add row.
- Destructive menu/action styling.

Remove misleading names such as `GlassCapsuleAccentStyle` once call sites have migrated. The Windows visual system should not contain Mac-specific “glass” or “capsule” terminology.

### 1.3 Contrast verification

Check every semantic text token against its actual background:

- Light and dark Windows appearance.
- Project theme modes: Auto, Light, Dark.
- Low- and high-intensity project themes.
- Selected, hover, disabled, and validation states.

Acceptance:

- No blank selected values in `ComboBox`.
- No white-on-white or dark-on-dark template content.
- Sidebar secondary text is readable without hovering.
- Metadata remains visually secondary but can be read at 100% scaling.

## Phase 2 — shell, title bar, and sidebar

### 2.1 Window chrome

- Verify Mica and custom title-bar colors in light/dark mode.
- Align the menu/title area with Windows 11 caption-button spacing.
- Ensure page frame, sidebar, inspector, and title bar read as one application rather than separate rectangles.
- Confirm maximized, restored, narrow, and fullscreen behavior.

### 2.2 Sidebar

- Make Home/project navigation, pins, modules, labels, Theme, and Settings use the same row component.
- Add persisted fold states for Pins, Modules, and Labels.
- Use clear selected-row fill and visible keyboard focus.
- Keep icons and labels aligned to one baseline.
- Ensure long names ellipsize without hiding icons.
- Move project creation into a deliberate disclosure or dedicated page/dialog; do not leave a permanently disabled-looking form at the bottom.
- At narrow window widths, support sidebar collapse without leaving inaccessible navigation.

### 2.3 Sidebar data states

Test:

- No project.
- One project.
- More projects than fit vertically.
- Multiple pins with long names.
- Modules/labels present and absent.
- Theme changes while sidebar rows are populated.

Acceptance:

- No duplicate utility rows during asynchronous reload.
- No layout jump when pins refresh.
- All rows have at least a 36-pixel click target.
- Keyboard navigation and context menus work.

## Phase 3 — board and list completion

### 3.1 Project command surface

The project toolbar should behave like a Windows command surface:

- Layout menu displays the current layout.
- Filter button visibly indicates an active filter.
- Display button visibly indicates non-default display settings.
- Add work item is the only persistent primary action.
- Secondary commands use icons with tooltips and accessible names.
- Toolbar wraps or collapses gracefully instead of clipping at narrow widths.

At narrow widths, move secondary actions into an overflow menu before shrinking labels below readability.

### 3.2 Lane headers

- Use one status indicator, lane name, task count, and overflow action.
- Add hover/focus treatment to the overflow button.
- Show rename/move/status/delete through the same menu.
- Keep Backlog restrictions clear by disabling or omitting invalid actions.
- Make the entire header layout stable as counts change.

### 3.3 Lane surfaces

- Tune lane contrast independently from page contrast.
- Avoid giant visually empty slabs: empty lanes should still have structure without dominating the screen.
- Keep horizontal scrolling predictable.
- Ensure lane width adapts before scrolling, using the existing min/max metrics.
- The collapsed “Add work item” row should be visible but secondary.
- Expanding an inline composer must focus the field, support Enter/Escape, and restore the disclosure after completion/cancel.

### 3.4 Task cards

Cards must support realistic dense data:

- Type icon and ID.
- Up to three title lines.
- Priority.
- Due date, including overdue treatment.
- Labels.
- Module.
- Selected, hover, pressed, dragging, and done states.

Implement a shared chip component rather than one-off borders/text blocks. Chips use compact rounded rectangles, not full pills.

Test cards with:

- Long title.
- Four labels.
- Module plus due date.
- Urgent priority.
- Completed task.
- No metadata.
- Narrow lane.
- Light and dark cards.

### 3.5 Drag behavior

- Preserve the source slot while dragging.
- Show a stable insertion location.
- Auto-scroll near horizontal edges.
- Make cancellation restore the original card.
- Prevent external-store refresh during a drag.
- Verify list-layout drag separately.

Acceptance:

- No jump on release.
- No duplicate card.
- No stale inspector selection after move.
- Focus remains usable after pointer drag.

### 3.6 List layout

Do not treat List as vertically stacked board cards.

Create a Windows-native row layout with:

- Status/type indicator.
- ID and title.
- Priority/due/module/labels in aligned columns or trailing metadata.
- Selected and hover states.
- Keyboard activation and context menu.
- Responsive column reduction on narrow widths.

## Phase 4 — task inspector and editor

### 4.1 Inspector structure

Group the inspector into clear sections:

1. Header: Details/History, Pin, Open, Close.
2. Identity: ID and title.
3. Notes.
4. Properties.
5. Labels.
6. Actions/status.

Use spacing and subtle dividers/cards rather than a long undifferentiated form.

### 4.2 Inspector controls

- Resolve selected-value rendering for Priority, Type, Module, and Lane in both themes.
- Use full-width fields where the value needs text; use two columns only when both remain readable.
- Replace ambiguous blank values with “None” or the current lane.
- Give each icon-only action a tooltip and accessible name.
- Keep Archive/destructive actions visually secondary.
- Do not show a permanent Save button when autosave is clean; show save state and an explicit retry/check action only while dirty or failed.

### 4.3 Autosave

- Dirty: display “Unsaved changes.”
- Saving: display progress without blocking input.
- Saved: show a short confirmation, then fade.
- Error: retain dirty state and provide a clear retry.
- Flush on task switch, inspector close, full editor open, Done, Archive, and window close.
- Avoid overlapping reload/save tasks.

### 4.4 Markdown

For the first completed Windows version:

- Editor and Preview modes must both render text correctly in light/dark mode.
- Preview supports headings, lists, checklists, quotes, inline formatting, links, rules, and fenced code.
- Ctrl+B / Ctrl+I work.
- Preview does not leave an empty panel while editing.
- Fenced code copy uses a compact Windows command button.

Full Obsidian-style single-surface live preview can remain a later enhancement if editor/preview mode is polished and reliable.

### 4.5 Responsive inspector

- Wide: right-side inspector.
- Medium: narrower inspector with single-column fields.
- Narrow: overlay, flyout, or full editor rather than crushing the board.
- Closing returns focus to the selected card.

## Phase 5 — Home dashboard

- Use the full available content width.
- Keep greeting/date as a restrained header, not the only centered content.
- Present Overdue, Due this week, In progress, and Projects as balanced Windows dashboard sections.
- Empty sections should be compact and intentional, not isolated lines in large blank areas.
- Project tiles need clear hover/focus states and consistent size.
- Provide Refresh and Search through the page command surface or existing global commands.
- Verify 0, 1, 5, and 20 projects.

Acceptance:

- The page does not collapse into a narrow center column.
- Empty content does not make the application look unfinished.
- Task/project tiles are keyboard-activatable and have visible focus.

## Phase 6 — dialogs and secondary pages

Apply the same control system to:

- `NewTaskDialog`
- `ProjectSettingsDialog`
- `AppSettingsDialog`
- `ThemeEditorDialog`
- `IconPickerDialog`
- `ManageProjectsDialog`
- `ArchivedTasksDialog`
- `CommandPaletteDialog`
- Import/export dialogs
- Modules and Labels pages

For each:

- Correct width and max height.
- Scroll only the content region, not dialog commands.
- Logical tab order.
- One primary action.
- Clear validation adjacent to the field.
- Native destructive treatment.
- No stacked dialogs (`ShellDialogs`).
- No tiny unlabeled icon buttons.

### Command palette

- Make the search field visually dominant.
- Distinguish work items, projects, modules, and commands.
- Show keyboard hints only where useful.
- Preserve selection while asynchronous results update.
- Support Up/Down, Enter, and Escape.

## Phase 7 — themes and appearance

### Required matrix

Verify:

- Windows light + project Auto.
- Windows dark + project Auto.
- Project forced Light.
- Project forced Dark.
- One-, two-, and three-color themes.
- Intensity 0/50/100.
- Grain 0/50/100.

Check shell, sidebar, Home, board, list, inspector, dialogs, menus, fields, tooltips, cards, and empty states.

### Theme editor

- Provide live preview without leaving stale resources after cancel.
- Use Windows color controls/pickers where practical.
- Make swatches and mode/intensity/grain controls readable and keyboard accessible.
- Restore the saved theme if the dialog is cancelled.

## Phase 8 — accessibility and input

### Keyboard

- Every action available by pointer must be reachable by keyboard or menu command.
- Tab order follows visual order.
- Arrow keys work in lists/menus where expected.
- Escape closes the current transient surface before clearing task selection.
- Focus is restored after dialogs and inspector close.

### Accessibility

- Accessible names for every icon-only button.
- Roles/states for selected sidebar row, tabs, toggles, and drag state.
- Do not encode priority/status using color alone.
- Support Windows text scaling and 100/125/150/200% display scaling.
- Minimum practical target: 36×36 controls; use 44×44 where touch is likely.
- Respect reduced motion where WinUI exposes it.

### Contrast

Manually inspect:

- Normal and muted text.
- Placeholder text.
- Disabled controls.
- Focus rectangles.
- Accent text/background combinations.
- Label/status colors against both lane and card surfaces.

## Phase 9 — visual regression and local verification

Do not add CI yet. Complete and run these locally:

```powershell
cd windows
.\build.ps1
.\tools\win-smoke.ps1
.\build.ps1 -Run
.\tools\capture-ui.ps1
```

Also run:

```powershell
cd core
cargo test
cargo fmt --check
cargo clippy --all-targets -- -D warnings
```

Close `OpenBoard.Win.exe` before rebuilding because it locks `OpenBoard.Core.dll`.

### Screenshot set

Capture at minimum:

- Home: light/dark, wide/narrow.
- Board: empty, normal, dense; light/dark; wide/narrow.
- List: normal/dense; light/dark.
- Inspector: Details/History; clean/dirty/error; wide/narrow.
- New task dialog.
- Search palette with results.
- Settings.
- Theme editor.
- Modules and Labels.
- Empty project and no-project states.

Review screenshots at actual size, not only scaled thumbnails.

### Interaction script

Using a disposable/test store:

1. Launch to Home.
2. Create/open a project.
3. Switch Overview/Board/Modules/Labels.
4. Switch Board/List.
5. Apply and clear filters.
6. Create a task in a lane.
7. Edit title/notes/properties.
8. Drag between lanes and reorder.
9. Mark done.
10. Open History.
11. Pin/unpin.
12. Archive/restore.
13. Trigger a CLI write and verify safe refresh.
14. Change project theme.
15. Hide/show sidebar and page frame.
16. Repeat core flow by keyboard.

## Completion criteria

The Windows UI is complete only when all are true:

- No unreadable, missing, or blank control text in any supported theme.
- Text buttons use Fluent rounded rectangles; pills/circles are limited to semantically appropriate controls.
- Board, list, Home, inspector, dialogs, and secondary pages use the same tokens and component styles.
- No screen contains permanently expanded secondary forms.
- Dense realistic data remains scannable.
- Narrow windows remain usable without clipped primary actions.
- All icon-only controls have tooltips and accessible names.
- Keyboard navigation and focus restoration are reliable.
- External CLI writes refresh without destroying edits or drag state.
- Build has zero warnings.
- Rust tests, formatting, and clippy pass.
- Windows smoke test passes.
- The full screenshot matrix has been reviewed in light and dark mode.
- Only after this point should CI integration be planned.

## Recommended implementation order

1. Finish semantic tokens and shared controls.
2. Complete board toolbar, lane, card, and list components.
3. Complete inspector and Markdown modes.
4. Complete sidebar and narrow-window behavior.
5. Complete Home.
6. Restyle dialogs and secondary pages.
7. Accessibility/input pass.
8. Theme matrix and visual regression pass.
9. Performance/memory check.
10. Declare UI complete, then separately plan CI/release work.

## Handoff notes

- Do not rewrite the Rust core for visual work.
- Add a core/FFI change only when the UI genuinely lacks a required operation or field; add a Rust test first.
- Keep `AppSession` as the shared selection/layout/filter/refresh owner.
- Avoid adding more asynchronous UI assembly races to `MainWindow`; use generation IDs or cancellation when rebuilding from background data.
- Prefer XAML styles/templates or small reusable controls over repeated programmatic styling.
- Do not edit generated `mac-reference/Sources/OpenBoardCore/` files (or anything else in `mac-reference/`).
- Do not touch the real user store for automated tests or seeded screenshots.
- Do not add CI until the user explicitly confirms the UI is complete.
