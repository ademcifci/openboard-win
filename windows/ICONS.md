# Icon reference

Every icon the Windows app draws, what it means, and where it is used.

Keep this file current: if you add, remove or repurpose an icon, update the table in the
same change. A stale icon table is worse than none, because the next person trusts it.

## How icons work

Icons are glyphs from **Fluent UI System Icons** (`microsoft/fluentui-system-icons`, MIT),
the open-source set catalogued at <https://fluenticons.co>, drawn with WinUI's `FontIcon`.

| Concern | Where |
|---|---|
| Font file | `OpenBoard.Win/Assets/FluentSystemIcons-Resizable.ttf` |
| Licence (must ship) | `OpenBoard.Win/Assets/FluentSystemIcons-LICENSE.txt` |
| Font family constant | `ProjectGlyph.FontFamily` / `ProjectGlyph.FontFamilyResource` |
| XAML style | `ObIconStyle` in `Themes/AppTheme.xaml` |
| Project icon name → glyph map | `ProjectGlyph.GlyphMap` |
| Project icon picker presets | `IconPickerDialog.cs` |

We bundle the **Resizable** font: one file holding both Regular and Filled on a single
20px design grid, rather than the per-size Regular/Filled pair. One font, both styles.

Naming trap: *Fluent UI System Icons* (open source, bundled by us) is **not** the same as
*Segoe Fluent Icons* (the proprietary font built into Windows). This app used the latter
until 0.3.3, then Font Awesome, and now the former.

### Three rules that are easy to get wrong

1. **A `FontIcon` defaults to the Windows system icon font, not ours.** Setting only the
   glyph gives you the wrong picture or a tofu box. XAML must use
   `Style="{StaticResource ObIconStyle}"`; C# must set
   `FontFamily = ProjectGlyph.FontFamilyResource`.
2. **Never make the icon style implicit** (a `<Style TargetType="FontIcon">` with no
   `x:Key`). It would also retarget `FontIcon`s inside built-in control templates —
   ComboBox chevrons, CalendarView arrows, ScrollBar glyphs — which legitimately use the
   system font, and they would all render as tofu.
3. **Default to Regular.** Use Filled only for a selected or active state, and never as the
   *only* signal of that state — the tooltip and `AutomationProperties.Name` must change
   too (WCAG 2.2 AA, 1.4.1 Use of Colour). Today only the pin uses Filled.

Codepoints below are the literal values in the source. The Fluent resource key is
`ic_fluent_<name>_20_regular` (or `_20_filled`).

---

## UI chrome

| Purpose | Glyph | Code | Used in |
|---|---|---|---|
| Add / new item | `add` | E00D | `BoardPage.xaml`, `BoardPage.xaml.cs`, `CommandPaletteDialog.cs`, `Design/LaneChrome.cs`, `ProjectPage.xaml.cs`, `TaskPanelPage.xaml.cs` |
| Close / dismiss | `dismiss` | E6D3 | `Design/DialogChrome.cs`, `ShellNoticeBar.xaml`, `TaskPanelPage.xaml` |
| Confirm / done / selected | `checkmark` | E460 | `BoardDisplayMenu.cs`, `CommandPaletteDialog.cs`, `Design/TaskChrome.cs`, `ProjectPage.xaml.cs`, `TaskPanelPage.xaml` |
| Completed (notice bar) | `checkmark_circle` | E462 | `ShellNoticeBar.xaml.cs` |
| Overflow / more | `more_horizontal` | EC72 | `BoardPage.Menu.cs`, `BoardPage.xaml.cs`, `LabelsPage.xaml`, `LiveMarkdownNotesControl.cs`, `ModulesPage.xaml` |
| Sidebar toggle | `navigation` | EC9A | `CommandPaletteDialog.cs`, `MainWindow.xaml` |
| Search | `search` | EFD7 | `MainPage.xaml` |
| Settings / project settings | `settings` | F00F | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs` |
| Home | `home` | EA32 | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs` |
| Overview | `eye` | E883 | `MainWindow.xaml.cs` |
| Board / Kanban layout | `board` | E235 | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs`, `ProjectPage.xaml.cs` |
| List layout / all projects | `list` | EB7A | `CommandPaletteDialog.cs`, `ProjectPage.xaml.cs` |
| Manage projects | `folder_multiple` | E909 | `CommandPaletteDialog.cs` |
| Project / folder | `folder` | E8EB | `CommandPaletteDialog.cs`, `MainPage.xaml` |
| New project | `folder_add` | E8ED | `CommandPaletteDialog.cs` |
| Modules | `layer` | EADB | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs`, `NewTaskDialog.cs`, `TaskPanelPage.xaml` |
| Labels | `tag` | F283 | `MainWindow.xaml.cs`, `NewTaskDialog.cs`, `TaskPanelPage.xaml` |
| Lane | `column_triple` | E57B | `TaskPanelPage.xaml` |
| Priority | `flag` | E8B7 | `NewTaskDialog.cs`, `TaskPanelPage.xaml` |
| Due date | `calendar_ltr` | E35E | `Design/TaskChrome.cs`, `MainPage.xaml`, `NewTaskDialog.cs`, `TaskPanelPage.xaml` |
| Theme | `paint_brush` | ED12 | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs` |
| Display options | `options` | ECFA | `ProjectPage.xaml.cs` |
| Filter | `filter` | E8A7 | `ProjectPage.xaml.cs` |
| Refresh board | `arrow_sync` | E171 | `CommandPaletteDialog.cs` |
| Pin — not pinned | `pin` | EE75 | `CommandPaletteDialog.cs`, `MainWindow.xaml.cs`, `TaskPanelPage.xaml` |
| Pin — pinned | `pin` **filled** | EE74 | `TaskPanelPage.xaml.cs` |
| Rename | `rename` | EF5D | `CommandPaletteDialog.cs` |
| Save | `save` | EF99 | `TaskPanelPage.xaml` |
| Copy | `copy` | E5D7 | `TaskPanelPage.xaml` |
| Delete | `delete` | E66D | `CommandPaletteDialog.cs`, `TaskPanelPage.xaml` |
| Archive | `archive` | E085 | `CommandPaletteDialog.cs` |
| Export | `arrow_export` | E0EF | `CommandPaletteDialog.cs` |
| Import | `arrow_import` | E111 | `CommandPaletteDialog.cs` |
| Load sample data | `database` | E64D | `CommandPaletteDialog.cs` |
| Change project icon | `emoji` | E849 | `CommandPaletteDialog.cs` |
| Full screen / page frame | `full_screen_maximize` | E951 | `CommandPaletteDialog.cs`, `TaskPanelPage.xaml` |
| Warning / overdue / error | `warning` | F561 | `MainPage.xaml`, `OverviewPage.xaml.cs`, `ShellNoticeBar.xaml.cs` |
| In progress | `hourglass` | EA48 | `MainPage.xaml` |
| Task row (palette); subtasks chip; Parent field | `task_list_ltr` | F2B0 | `CommandPaletteDialog.cs`, `Design/TaskChrome.cs`, `TaskPanelPage.xaml` |
| Next lane | `arrow_right` | E141 | `CommandPaletteDialog.cs` |
| Previous lane | `arrow_left` | E115 | `CommandPaletteDialog.cs` |
| Expanded group | `chevron_down` | E488 | `MainWindow.xaml.cs` |
| Collapsed group | `chevron_right` | E48E | `MainWindow.xaml.cs` |

## Work item type badges

Drawn by `TaskChrome.KindSymbol` in `Design/TaskChrome.cs`.

| Type | Glyph | Code |
|---|---|---|
| Task | `document` | E6E9 |
| Bug | `bug` | E2F0 |
| Feature | `star` | F15D |
| Improvement | `arrow_up` | E1A7 |

## Notes formatting toolbar

All in `LiveMarkdownNotesControl.cs`. H1 and H2 are text, not icons.

| Tool | Glyph | Code |
|---|---|---|
| Bold | `text_bold` | F308 |
| Italic | `text_italic` | F3E1 |
| Bulleted list | `text_bullet_list` | F30C |
| Numbered list | `text_number_list_ltr` | F3F1 |
| Checklist | `task_list_ltr` | F2B0 |
| Quote | `text_quote` | F421 |
| Code | `code` | E54E |
| Link | `link` | EB68 |
| More formatting | `more_horizontal` | EC72 |

## Project icons

User-pickable icons for a project avatar, in `ProjectGlyph.GlyphMap` and offered by
`IconPickerDialog.cs`. The map is keyed by the stored value, which may be an SF Symbol name
inherited from the Mac app, a preset name, or a raw emoji; unmapped emoji fall back to a
`TextBlock`. Changing these changes how existing projects look, because the stored value is
a *name*, not a glyph.

| Icon | Glyph | Code | | Icon | Glyph | Code |
|---|---|---|---|---|---|---|
| Folder | `folder` | E8EB | | Fire | `fire` | E8B1 |
| Star | `star` | F15D | | Tag | `tag` | F283 |
| Heart | `heart` | EA0F | | Key | `key` | EAA7 |
| Bookmark | `bookmark` | E272 | | Lock | `lock_closed` | EBAC |
| Flag | `flag` | E8B7 | | Target | `target` | F2A2 |
| Bolt | `flash` | E8C3 | | Rocket | `rocket` | EF83 |
| Bell | `alert` | E02B | | Globe | `globe` | E99B |
| Lightbulb | `lightbulb` | EB3A | | Wrench | `wrench` | F5FD |
| Calendar | `calendar_ltr` | E35E | | Mobile | `phone` | EE2F |
| Envelope | `mail` | EBBC | | Flask | `beaker` | E211 |
| Document | `document` | E6E9 | | Pencil | `pen` | ED67 |
| Book | `book` | E23D | | Palette | `color` | E566 |
| House | `home` | EA32 | | Box | `box` | E2A6 |
| Briefcase | `briefcase` | E2DC | | Compass | `compass_northwest` | E5AF |
| Camera | `camera` | E3C2 | | Pin | `pin` | EE75 |
| Gamepad | `games` | E967 | | Chart | `data_bar_vertical` | E621 |

---

## Totals

78 distinct glyphs. `LabelsPage.xaml.cs` also draws a colour swatch with a literal `●` in
Segoe UI — that is text, not an icon glyph, and deliberately not part of this set.

## Checking the set

The bundled font is the source of truth. To confirm a codepoint exists before using it
(`pip install fonttools`):

```
python -c "from fontTools.ttLib import TTFont; \
  print(TTFont(r'OpenBoard.Win/Assets/FluentSystemIcons-Resizable.ttf') \
  .getBestCmap().get(0xe00d))"
```

To find every glyph in the codebase, these three searches together catch all the spellings
(XAML entity, C# escape, and a literal character pasted into the source):

- XAML: `&#x[0-9A-Fa-f]{4};`
- C#: `\\u[0-9A-Fa-f]{4}`
- Either: a literal character in the private use area `U+E000`–`U+F8FF`

The third is the one people forget. Several glyphs are stored in the source as literal
characters, so a search for only the escape forms will under-report and a bulk rename will
silently miss them.

### If you ever bulk-replace codepoints

Do it in a single pass. A sequential chain of replacements can convert a glyph twice when
one icon's *old* codepoint equals another icon's *new* one. Exactly that happened in the
Font Awesome → Fluent migration: Font Awesome's `F5FD` (layer-group) collides with Fluent's
`F5FD` (wrench), so wrench was rewritten to layer and quietly lost until the final audit.
