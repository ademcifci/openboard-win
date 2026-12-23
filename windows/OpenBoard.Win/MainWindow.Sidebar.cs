using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    private void RebuildGoToProjectMenu()
    {
        if (GoToProjectSubItem is null)
        {
            return;
        }

        GoToProjectSubItem.Items.Clear();
        var index = 0;
        foreach (var project in _projects.Take(9))
        {
            var copy = project;
            // shortcut: Alt+n jumps are registered by hand further down; this only shows the text.
            var item = new MenuFlyoutItem { Text = copy.Name, KeyboardAcceleratorTextOverride = $"Alt+{index + 1}" };
            if (ProjectGlyph.TryGlyph(copy.Icon) is { } glyph)
            {
                item.Icon = new FontIcon { Glyph = glyph, FontSize = 14, FontFamily = ProjectGlyph.FontFamilyResource };
            }
            item.Click += (_, _) => OpenProject(copy, tab: ProjectPageTab.Board);
            GoToProjectSubItem.Items.Add(item);
            index++;
        }

        if (GoToProjectSubItem.Items.Count == 0)
        {
            GoToProjectSubItem.Items.Add(new MenuFlyoutItem { Text = "(No projects)", IsEnabled = false });
        }

        foreach (var accel in _projectJumpAccelerators)
        {
            RootGrid.KeyboardAccelerators.Remove(accel);
        }

        _projectJumpAccelerators.Clear();
        index = 0;
        foreach (var project in _projects.Take(9))
        {
            var copy = project;
            var accel = new KeyboardAccelerator { Key = (VirtualKey)((int)VirtualKey.Number1 + index), Modifiers = VirtualKeyModifiers.Menu };
            accel.Invoked += (_, _) =>
            {
                if (!IsTyping()) OpenProject(copy, tab: ProjectPageTab.Board);
            };
            RootGrid.KeyboardAccelerators.Add(accel);
            _projectJumpAccelerators.Add(accel);

            index++;
        }
    }

    private void FocusProjectRowOrDot(string id, bool dot)
    {
        if (dot)
        {
            SpaceDotsHost.Children.OfType<Button>().FirstOrDefault(b => (b.Tag as ProjectSummary)?.Id == id)?.Focus(FocusState.Keyboard);
        }
        else if (SidebarProjects.ItemsSource is IEnumerable<SidebarProjectRow> rows && rows.FirstOrDefault(r => r.Id == id) is { } row)
        {
            (SidebarProjects.ContainerFromItem(row) as ListViewItem)?.Focus(FocusState.Keyboard);
        }
    }

    private void RefreshSidebarProjects()
    {
        // Every move reloads the projects and replaces the rows: keep keyboard focus on the same project's row.
        var focusedId = FocusManager.GetFocusedElement(Content.XamlRoot) is ListViewItem { Content: SidebarProjectRow focused }
            ? focused.Id : null;
        var rows = new System.Collections.ObjectModel.ObservableCollection<SidebarProjectRow>(_projects.Select(MakeSidebarRow));
        SidebarProjects.ItemsSource = rows;
        if (focusedId is not null && rows.FirstOrDefault(row => row.Id == focusedId) is { } again)
        {
            // The new rows need a layout pass before they have containers to focus.
            SidebarProjects.UpdateLayout();
            if (SidebarProjects.ContainerFromItem(again) is not ListViewItem item || !item.Focus(FocusState.Keyboard))
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => (SidebarProjects.ContainerFromItem(again) as ListViewItem)?.Focus(FocusState.Keyboard));
            }
        }
    }

    // The list moves the row on screen; the store decides the real order. Compare orders instead of trusting the drop result.
    private async void OnSidebarProjectsDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (e.Items.FirstOrDefault() is SidebarProjectRow row && SidebarProjects.ItemsSource is IList<SidebarProjectRow> shown)
        {
            await MoveProjectAsync(row.Id, shown.IndexOf(row));
        }
    }

    private void OnSidebarProjectsPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is not ListViewItem { Content: SidebarProjectRow row })
        {
            return;
        }

        var delta = ShellKeys.ProjectMove((int)e.Key, KeyIsDown(VirtualKey.Control), KeyIsDown(VirtualKey.Menu),
            KeyIsDown(VirtualKey.Shift), KeyIsDown(VirtualKey.RightMenu));
        if (delta != 0)
        {
            e.Handled = true;
            _ = MoveProjectAsync(row.Id, _projects.FindIndex(project => project.Id == row.Id) + delta);
        }
    }

    private bool DarkSidebar(ProjectSummary? project) =>
        ObChrome.ResolveDarkSidebar(project, RootGrid.ActualTheme);

    private SidebarProjectRow MakeSidebarRow(ProjectSummary project) =>
        new(
            project.Id,
            project.Key,
            project.Name,
            project.Icon,
            ProjectTheme.ProjectDotBrush(project),
            project.Id == ShellNav.ActiveProject?.Id,
            DarkSidebar(ShellNav.ActiveProject ?? project));


    private void SyncNavTabs() => RebuildSidebarNav();

    private void RebuildSidebarNav()
    {
        var serial = Interlocked.Increment(ref _sidebarBuildSerial);
        SidebarNavList.Children.Clear();
        AddSidebarNavRow("Home", "\uea32", ShellNav.ActiveProject is null, () => ShowHome());
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        AddSidebarNavRow("Overview", "\ue883", ShellNav.ActiveTab == ProjectPageTab.Overview, () => SwitchTab(ProjectPageTab.Overview));
        AddSidebarNavRow("Board", "\ue235", ShellNav.ActiveTab == ProjectPageTab.Board, () => SwitchTab(ProjectPageTab.Board));
        AddSidebarNavRow("Modules", "\ueadb", ShellNav.ActiveTab == ProjectPageTab.Modules, () => SwitchTab(ProjectPageTab.Modules));
        AddSidebarNavRow("Labels", "\uf283", ShellNav.ActiveTab == ProjectPageTab.Labels, () => SwitchTab(ProjectPageTab.Labels));
        _ = FinishSidebarNavAsync(serial);
    }

    public async Task ReloadSidebarPinsAsync()
    {
        var serial = Interlocked.Increment(ref _sidebarBuildSerial);
        await FinishSidebarNavAsync(serial);
    }

    private async Task FinishSidebarNavAsync(int serial)
    {
        var project = ShellNav.ActiveProject;
        var pins = new List<PinSummary>();
        BoardSnapshot? board = null;
        ProjectContext? context = null;

        if (project is not null && !string.IsNullOrEmpty(_storePath))
        {
            try
            {
                var projectId = project.Id;
                pins = (await Task.Run(() => StoreClient.LoadPins(_storePath, projectId)))
                    .OrderBy(pin => pin.SortOrder)
                    .ToList();
                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, projectId));
                context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, projectId));
            }
            catch
            {
                // Best-effort pins.
            }
        }

        if (serial != _sidebarBuildSerial || ShellNav.ActiveProject?.Id != project?.Id)
        {
            return;
        }

        var baseCount = project is null ? 1 : 5;
        while (SidebarNavList.Children.Count > baseCount)
        {
            SidebarNavList.Children.RemoveAt(baseCount);
        }

        if (context is not null)
        {
            // Pins to archived modules stay in the store but leave the sidebar.
            pins = pins.Where(pin => !pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase)
                || context.Modules.All(m => m.Id != pin.ItemId || !m.Archived)).ToList();
        }

        if (pins.Count > 0 && board is not null && context is not null)
        {
            AddSidebarPinsSection(pins, board, context);
        }

        if (context is not null && AppPreferences.ShowSidebarModulesAndLabels)
        {
            var modules = context.Modules.Where(m => !m.Archived).OrderBy(module => module.Name).Take(12).ToList();
            if (modules.Count > 0)
            {
                AddSidebarFoldableScopeSection(
                    "Modules",
                    modules.Count,
                    AppPreferences.SidebarModulesExpanded,
                    () =>
                    {
                        AppPreferences.SidebarModulesExpanded = !AppPreferences.SidebarModulesExpanded;
                        RebuildSidebarNav();
                    },
                    modules.Select(module => (module.Name, module.Id)),
                    id => FocusBoardWithModule(id),
                    Session.ModuleFilterId);
            }

            var labels = context.Labels.OrderBy(label => label.Name).Take(12).ToList();
            if (labels.Count > 0)
            {
                AddSidebarFoldableScopeSection(
                    "Labels",
                    labels.Count,
                    AppPreferences.SidebarLabelsExpanded,
                    () =>
                    {
                        AppPreferences.SidebarLabelsExpanded = !AppPreferences.SidebarLabelsExpanded;
                        RebuildSidebarNav();
                    },
                    labels.Select(label => (label.Name, label.Id)),
                    id => FocusBoardWithLabel(id),
                    Session.LabelFilterId,
                    Session.LabelFilterIds);
            }
        }

        AddSidebarUtilityButton("Theme…", async () => await OpenThemeEditorAsync());
        if (project is not null)
        {
            AddSidebarUtilityButton("Settings…", async () => await OpenProjectSettingsAsync());
        }
    }

    internal void RefreshSidebarSettings() => RebuildSidebarNav();

    private void OpenPinnedItem(PinSummary pin)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        if (pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase))
        {
            FocusBoardWithModule(pin.ItemId);
            return;
        }

        OpenProject(ShellNav.ActiveProject, pin.ItemId, ShellNav.ActiveTab);
    }

    private void AddSidebarUtilityButton(string title, Func<Task> action)
    {
        var glyph = title.StartsWith("Theme", StringComparison.Ordinal)
            ? "\ued12"
            : "\uf00f";
        var button = new Button
        {
            Tag = title,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontFamily = ProjectGlyph.FontFamilyResource, FontSize = 16 },
                    new TextBlock { Text = title.TrimEnd('…') },
                },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["SidebarNavRowStyle"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title.TrimEnd('…'));
        button.Click += async (_, _) => await action();
        SidebarNavList.Children.Add(button);
    }

    public async Task OpenProjectSettingsAsync()
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var dialog = new ProjectSettingsDialog(_storePath, ShellNav.ActiveProject) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        if (dialog.SavedProject is not { } saved)
        {
            return;
        }

        ShellNav.ReplaceActiveProject(saved);
        await ReloadProjectsAsync();
        ApplyProjectTheme(ShellNav.ActiveProject);
        RebuildSidebarNav();
    }

    private void AddSidebarFoldableScopeSection(
        string title,
        int count,
        bool expanded,
        Action toggle,
        IEnumerable<(string Label, string Id)> items,
        Action<string> activate,
        string? activeId,
        IReadOnlySet<string>? activeIds = null)
    {
        SidebarNavList.Children.Add(BuildSidebarFoldHeader(title, count, expanded, toggle));
        if (!expanded)
        {
            return;
        }

        foreach (var (label, id) in items)
        {
            var display = label.Length > 26 ? label[..26] + "…" : label;
            var selected = activeIds?.Contains(id) == true
                || (!string.IsNullOrEmpty(activeId) && activeId == id);
            var row = new Button
            {
                Tag = id,
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)Application.Current.Resources["SidebarNavRowStyle"],
                Foreground = (Brush)Application.Current.Resources[
                    selected ? "SidebarPrimaryBrush" : "SidebarSecondaryBrush"],
                FontWeight = selected
                    ? Microsoft.UI.Text.FontWeights.SemiBold
                    : Microsoft.UI.Text.FontWeights.Normal,
                Background = selected
                    ? (Brush)Application.Current.Resources["SidebarSelectionBrush"]
                    : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock
                {
                    Text = display,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            var itemId = id;
            row.Click += (_, _) => activate(itemId);
            SidebarNavList.Children.Add(row);
        }
    }

    private Button BuildSidebarFoldHeader(string title, int count, bool expanded, Action toggle)
    {
        var chevron = new FontIcon
        {
            Glyph = expanded ? "\ue488" : "\ue48e",
            FontFamily = ProjectGlyph.FontFamilyResource,
            FontSize = 10,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = (Brush)Application.Current.Resources["SidebarSecondaryBrush"],
        };
        var sectionTitle = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["SidebarSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var sectionCount = new TextBlock
        {
            Text = count.ToString(),
            FontFamily = new FontFamily("Cascadia Mono"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["SidebarSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var headerGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        headerGrid.Children.Add(chevron);
        headerGrid.Children.Add(sectionTitle);
        headerGrid.Children.Add(sectionCount);
        Grid.SetColumn(chevron, 0);
        Grid.SetColumn(sectionTitle, 1);
        Grid.SetColumn(sectionCount, 2);
        var header = new Button
        {
            Margin = new Thickness(0, 10, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 6, 4),
            Content = headerGrid,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title);
        header.Click += (_, _) => toggle();
        return header;
    }

    private void AddSidebarPinsSection(
        IReadOnlyList<PinSummary> pins,
        BoardSnapshot board,
        ProjectContext context)
    {
        var expanded = AppPreferences.SidebarPinsExpanded;
        SidebarNavList.Children.Add(BuildSidebarFoldHeader(
            "Pins",
            pins.Count,
            expanded,
            () =>
            {
                AppPreferences.SidebarPinsExpanded = !AppPreferences.SidebarPinsExpanded;
                RebuildSidebarNav();
            }));

        if (!expanded)
        {
            return;
        }

        foreach (var pin in pins)
        {
            var title = pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase)
                ? context.Modules.FirstOrDefault(module => module.Id == pin.ItemId)?.Name ?? "Module"
                : board.Tasks.FirstOrDefault(task => task.Id == pin.ItemId)?.Title ?? "Task";
            var pinTitle = title.Length > 22 ? title[..22] + "…" : title;
            AddSidebarPinRow(pinTitle, pin, pins);
        }
    }

    private void AddSidebarPinRow(string title, PinSummary pin, IReadOnlyList<PinSummary> allPins)
    {
        var icon = new FontIcon { Glyph = "\uee75", FontFamily = ProjectGlyph.FontFamilyResource, FontSize = 16, Margin = new Thickness(0, 0, 8, 0) };
        var row = new Button
        {
            Tag = pin,
            Style = (Style)Application.Current.Resources["SidebarNavRowStyle"],
            Foreground = (Brush)Application.Current.Resources["SidebarSecondaryBrush"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { icon, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        row.Click += (_, _) => OpenPinnedItem(pin);
        var flyout = new MenuFlyout();
        var up = new MenuFlyoutItem { Text = "Move up" };
        up.Click += async (_, _) => await MovePinAsync(pin, allPins, -1);
        var down = new MenuFlyoutItem { Text = "Move down" };
        down.Click += async (_, _) => await MovePinAsync(pin, allPins, 1);
        var unpin = new MenuFlyoutItem { Text = "Unpin" };
        unpin.Click += async (_, _) => await UnpinFromSidebarAsync(pin);
        flyout.Items.Add(up);
        flyout.Items.Add(down);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(unpin);
        row.ContextFlyout = flyout;
        // Drag a pin onto another to take its place; Move up and Move down stay for the keyboard.
        row.CanDrag = true;
        row.AllowDrop = true;
        row.DragStarting += (_, args) =>
        {
            _draggedPinId = pin.Id;
            args.Data.SetText(pin.Id);
        };
        row.DragOver += (_, args) =>
            args.AcceptedOperation = _draggedPinId is not null && _draggedPinId != pin.Id
                ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move
                : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        row.Drop += async (_, _) =>
        {
            var dragged = _draggedPinId;
            _draggedPinId = null;
            if (dragged is null || dragged == pin.Id)
            {
                return;
            }

            var ordered = allPins.OrderBy(item => item.SortOrder).ToList();
            var from = ordered.FindIndex(item => item.Id == dragged);
            var to = ordered.FindIndex(item => item.Id == pin.Id);
            if (from >= 0 && to >= 0 && ordered[from] is { } moved)
            {
                await MovePinAsync(moved, allPins, to - from);
            }
        };
        row.DropCompleted += (_, _) => _draggedPinId = null;
        SidebarNavList.Children.Add(row);
    }

    private string? _draggedPinId;
    private string? _draggedProjectId;

    // Moves a project to a place in the active list (drag, or Alt+Shift+arrow on a dot or row). The store write reloads the
    // sidebar and the dots, which keep keyboard focus on the same project.
    internal async Task MoveProjectAsync(string id, int index)
    {
        var from = _projects.FindIndex(project => project.Id == id);
        if (ShellDialogs.IsDialogOpen || string.IsNullOrEmpty(_storePath) || from < 0 || index < 0 || index >= _projects.Count || index == from)
        {
            return;
        }

        try
        {
            await Task.Run(() => StoreClient.MoveProject(_storePath, id, (uint)index));
        }
        catch (Exception ex)
        {
            ShowShellError("Could not move project", ex.Message);
        }

        await ReloadProjectsAsync();
    }

    private async Task MovePinAsync(PinSummary pin, IReadOnlyList<PinSummary> allPins, int delta)
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var ordered = allPins.OrderBy(item => item.SortOrder).ToList();
        var index = ordered.FindIndex(item => item.Id == pin.Id);
        if (index < 0)
        {
            return;
        }

        var target = index + delta;
        if (target < 0 || target >= ordered.Count)
        {
            return;
        }

        try
        {
            await Task.Run(() =>
                StoreClient.MovePin(_storePath, ShellNav.ActiveProject.Id, pin.Id, (uint)target));
            await ReloadSidebarPinsAsync();
        }
        catch
        {
            // Best-effort.
        }
    }

    private async Task UnpinFromSidebarAsync(PinSummary pin)
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
                StoreClient.UnpinItem(_storePath, ShellNav.ActiveProject.Id, pin.Kind, pin.ItemId));
            await ReloadSidebarPinsAsync();
        }
        catch
        {
            // Best-effort.
        }
    }

    private void AddSidebarNavRow(string title, string glyph, bool selected, Action action)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = ProjectGlyph.FontFamilyResource, FontSize = 16, Margin = new Thickness(0, 0, 10, 0) };
        var row = new Button
        {
            Tag = title,
            Style = (Style)Application.Current.Resources["SidebarNavRowStyle"],
            Foreground = (Brush)Application.Current.Resources[
                selected ? "SidebarPrimaryBrush" : "SidebarSecondaryBrush"],
            FontWeight = selected
                ? Microsoft.UI.Text.FontWeights.SemiBold
                : Microsoft.UI.Text.FontWeights.Normal,
            Background = selected
                ? (Brush)Application.Current.Resources["SidebarSelectionBrush"]
                : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { icon, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        row.Click += (_, _) => action();
        SidebarNavList.Children.Add(row);
    }
}
