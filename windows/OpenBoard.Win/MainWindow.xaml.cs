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

public sealed partial class MainWindow : Window
{
    private string _storePath = string.Empty;
    private List<ProjectSummary> _projects = [];
    internal readonly ShellProjects ShellProjects = new();
    internal readonly ShellNavigation ShellNav;
    private readonly List<KeyboardAccelerator> _projectJumpAccelerators = [];
    private bool _shellStarted;
    private bool _sidebarVisible = true;
    private double _inspectorPreferredWidth;
    private bool _compactLayout;
    private bool _sidebarAutoCollapsed;
    private bool _spaceComposerOpen;
    private string? _newProjectIcon;
    private int _sidebarBuildSerial;
    private Microsoft.UI.Xaml.DispatcherTimer? _storePollTimer;
    private bool _storePollBusy;
    private AppPreferences.WindowPlacement? _normalWindowPlacement;

    public AppSession Session { get; } = new();

    public string StorePath => _storePath;
    public ProjectSummary? ActiveProject => ShellNav.ActiveProject;

    /// <summary>Light/dark chrome for the page card and form dialogs (matches project theme).</summary>
    public ElementTheme CurrentPageChromeTheme =>
        ObTheme.PageChromeTheme(ShellNav.ActiveProject, ObTheme.ResolveWindowTheme(RootGrid.ActualTheme));

    public ElementTheme WindowElementTheme => RootGrid.ActualTheme;


    public MainWindow()
    {
        ShellNav = new ShellNavigation(Session, ShellProjects);
        InitializeComponent();
        Ime.OnKeyDown(NewProjectBox, OnNewProjectKeyDown);
        Ime.OnKeyDown(NewProjectKeyBox, OnNewProjectKeyDown);
        FillNewProjectColors();
        SidebarColumn.Width = new GridLength(AppPreferences.SidebarWidth);
        _inspectorPreferredWidth = AppPreferences.InspectorWidth;
        App.MainWindowInstance = this;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // Placement and clickable region follow the notice opening, closing and resizing, and the window resizing
        // (the title bar re-publishes its own regions then). Queued low so they run after the title bar has.
        ShellNotice.OpenChanged += (_, _) => QueueNoticePlacement();
        ShellNotice.SizeChanged += (_, _) => QueueNoticePlacement();
        RootGrid.SizeChanged += (_, _) => QueueNoticePlacement();

        AppWindow.SetIcon("Assets/AppIcon.ico");
        ApplyMinimumSize();
        var startScale = WindowHandle.Scale(this);
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(1320 * startScale), (int)Math.Round(840 * startScale)));
        if (!NavigationSelfTestEnabled && AppPreferences.SavedWindowPlacement is { } saved
            && saved.Width > 0 && saved.Height > 0)
        {
            var desired = new Windows.Graphics.RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
            var display = Microsoft.UI.Windowing.DisplayArea.GetFromRect(desired, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            if (display is not null)
            {
                var area = display.WorkArea;
                var minimum = WindowHandle.MinimumSize(this);
                var width = Math.Min(Math.Max(saved.Width, minimum.Width), area.Width);
                var height = Math.Min(Math.Max(saved.Height, minimum.Height), area.Height);
                var x = Math.Clamp(saved.X, area.X, area.X + area.Width - width);
                var y = Math.Clamp(saved.Y, area.Y, area.Y + area.Height - height);
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));
                _normalWindowPlacement = new(x, y, width, height, saved.Maximized);
                if (saved.Maximized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                    presenter.Maximize();
            }
        }
        var keysHarness = string.Equals(
            Environment.GetEnvironmentVariable("OPENBOARD_WIN_KEYS"),
            "1",
            StringComparison.Ordinal);
        if ((NavigationSelfTestEnabled || keysHarness)
            && int.TryParse(Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH"), out var testWidth))
        {
            {
                var testScale = WindowHandle.Scale(this);
                AppWindow.Resize(new Windows.Graphics.SizeInt32(
                    (int)Math.Round(Math.Clamp(testWidth, 800, 3000) * testScale),
                    (int)Math.Round((testWidth <= 800 ? 600 : 840) * testScale)));
            }
        }
        AppWindow.Changed += (_, _) =>
        {
            ApplyMinimumSize(); // the DPI scale changes when the window moves to another monitor
            TrackWindowPlacement();
        };
        TrackWindowPlacement();

        var search = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        search.Invoked += (_, _) => { _ = ShowPaletteAsync(); return; };
        RootGrid.KeyboardAccelerators.Add(search);

        var newTask = new KeyboardAccelerator { Key = VirtualKey.N, Modifiers = VirtualKeyModifiers.Control };
        newTask.Invoked += (_, _) => { App.RequestNewTask(); return; };
        RootGrid.KeyboardAccelerators.Add(newTask);

        var projectList = new KeyboardAccelerator { Key = VirtualKey.P, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift };
        projectList.Invoked += (_, _) => { _ = ShowProjectPickerAsync(); return; };
        RootGrid.KeyboardAccelerators.Add(projectList);

        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, _) =>
        {
            if (ShellDialogs.IsDialogOpen)
            {
                return;
            }

            if (_spaceComposerOpen)
            {
                HideSpaceComposer();
                return;
            }

            if (Session.SelectedTask is not null)
            {
                Session.SelectTask(null);
            }

            return;
        };
        RootGrid.KeyboardAccelerators.Add(escape);

        var openTask = new KeyboardAccelerator { Key = VirtualKey.O, Modifiers = VirtualKeyModifiers.Control };
        openTask.Invoked += (_, _) =>
        {
            _ = OpenEditorKeyAsync();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(openTask);

        AddTabAccelerator(VirtualKey.Number1, ProjectPageTab.Overview);
        AddTabAccelerator(VirtualKey.Number2, ProjectPageTab.Board);
        AddTabAccelerator(VirtualKey.Number3, ProjectPageTab.Modules);
        AddTabAccelerator(VirtualKey.Number4, ProjectPageTab.Labels);

        var saveTask = new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control };
        saveTask.Invoked += (_, _) =>
        {
            if (!ShellDialogs.IsDialogOpen && TaskPanelFrame.Content is TaskPanelPage panel)
                _ = panel.SavePendingAsync();
        };
        RootGrid.KeyboardAccelerators.Add(saveTask);

        var hideSidebar = new KeyboardAccelerator { Key = (VirtualKey)0xDC, Modifiers = VirtualKeyModifiers.Control };
        hideSidebar.Invoked += (_, _) =>
        {
            ToggleSidebar();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(hideSidebar);

        var homeKey = new KeyboardAccelerator { Key = VirtualKey.Number0, Modifiers = VirtualKeyModifiers.Control };
        homeKey.Invoked += (_, _) =>
        {
            ShowHome();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(homeKey);

        AddShellAccelerator(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        AddShellAccelerator(VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = ImportDataAsync());
        AddShellAccelerator(VirtualKey.E, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = ExportAllDataAsync());
        // Ctrl+Alt chords (new project, frame, manage, icon, rename and the project actions) live in ShellKeys.Route so AltGr and typing never fire them.
        AddShellAccelerator(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = OpenThemeEditorAsync());
        AddShellAccelerator((VirtualKey)0xBC /* VK_OEM_COMMA */, VirtualKeyModifiers.Control, () =>
        {
            if (!ShellDialogs.IsDialogOpen)
            {
                _ = ShowSettingsAsync();
            }
        });
        AddShellAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, () => _ = DeleteKeyAsync());
        AddShellAccelerator(VirtualKey.F2, VirtualKeyModifiers.None, () => _ = RenameKeyAsync());
        AddShellAccelerator(VirtualKey.Enter, VirtualKeyModifiers.Control, () => _ = MarkDoneKeyAsync());
        AddShellAccelerator(VirtualKey.L, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = AddLinkKeyAsync());
        AddShellAccelerator(VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (!IsTyping() && !ShellDialogs.IsDialogOpen && TryGetBoardPage(out var page)) page.ToggleDoneLane();
        });
        // shortcut: Ctrl+/ is VK_OEM_2 (the "#" key on a German layout); the View menu and palette reach the dialog too.
        AddShellAccelerator((VirtualKey)0xBF, VirtualKeyModifiers.Control, () =>
        {
            if (!ShellDialogs.IsDialogOpen) _ = ShowShortcutsAsync();
        });
        ApplyMenuShortcutText();
        RootGrid.PreviewKeyDown += OnRootPreviewKeyDown;
        // handledEventsToo: the project list may mark the press handled.
        SidebarHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnSidebarPointerPressed), true);

        Session.LoadFilters = AppPreferences.Filters;
        Session.SaveFilters = AppPreferences.SaveFilters;
        Session.Changed += OnSessionChanged;
        UpdateMenuAvailability();
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ApplyCaptionButtonColors();
            ApplyProjectTheme(ShellNav.ActiveProject);
            RebuildSidebarNav();
            RefreshSidebarProjects();
            RefreshNavigationChrome();
        };
        RootGrid.SizeChanged += (_, _) =>
        {
            UpdateResponsiveSidebar();
            UpdateTaskPanelWidth();
        };
        RootGrid.Loaded += async (_, _) =>
        {
            ApplyCaptionButtonColors();
            await StartShellAsync();
        };

        _storePollTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _storePollTimer.Tick += OnStorePollTick;
        StoreClient.Written += OnStoreWritten;
        Closed += (_, _) =>
        {
            if (!NavigationSelfTestEnabled && _normalWindowPlacement is { } placement)
                AppPreferences.SavedWindowPlacement = placement;
            App.SearchRequested -= OnSearchRequested;
            App.NewTaskRequested -= OnGlobalNewTaskRequested;
            StoreClient.Written -= OnStoreWritten;
            // The store path never changes while the app runs (it is always the default one), so this is the only stop.
            // Bounded: the core takes about 2 s; closing must never hang on it.
            var path = _storePath;
            if (!string.IsNullOrEmpty(path))
                try { Task.Run(() => StoreClient.SyncStop(path)).Wait(TimeSpan.FromSeconds(4)); } catch { /* exiting anyway */ }
            if (!string.IsNullOrEmpty(path)) // stops running connectors so none outlives the app
                try { Task.Run(() => StoreClient.ConnectorsStop(path)).Wait(TimeSpan.FromSeconds(4)); } catch { /* exiting anyway */ }
        };
    }

    private void UpdateMenuAvailability()
    {
        foreach (var item in ProjectMenuBarItem.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = ReferenceEquals(item, ManageProjectsMenuItem) || ShellNav.ActiveProject is not null;
        foreach (var item in TaskMenuBarItem.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = Session.Project is not null && Session.SelectedTask is not null
                && (!ReferenceEquals(item, TaskReleaseMenuItem) || CommandTarget()?.HeldByAgent == true);
    }

    public void FocusNewProjectComposer()
    {
        if (!_sidebarVisible)
        {
            ToggleSidebar();
        }

        ShowSpaceComposer();
        NewProjectBox.Focus(FocusState.Programmatic);
    }

    private void OnNewSpaceRevealClick(object sender, RoutedEventArgs e) => ShowSpaceComposer();

    private void ShowSpaceComposer()
    {
        _spaceComposerOpen = true;
        NewSpaceRevealButton.Visibility = Visibility.Collapsed;
        SpacesComposerRow.Visibility = Visibility.Visible;
    }

    private void HideSpaceComposer()
    {
        _spaceComposerOpen = false;
        NewProjectBox.Text = string.Empty;
        NewProjectKeyBox.Text = string.Empty;
        _newProjectIcon = null;
        NewProjectIconButton.Content = "Icon...";
        NewProjectColorsBox.SelectedIndex = 0;
        if (ShellNav.ActiveProject is null)
        {
            NewSpaceRevealButton.Visibility = Visibility.Visible;
        }

        SpacesComposerRow.Visibility = Visibility.Collapsed;
    }



    internal static void ShowStoreInExplorer(string path)
    {
        try
        {
            var folder = global::System.IO.Path.GetDirectoryName(path);
            var argument = global::System.IO.File.Exists(path)
                ? $"/select,\"{path}\""
                : $"\"{folder}\"";
            global::System.Diagnostics.Process.Start("explorer.exe", argument);
        }
        catch
        {
            // Explorer is a convenience; the path is also shown in the dialog.
        }
    }




    private void HighlightActiveProject()
    {
        if (ShellNav.ActiveProject is null)
        {
            SidebarProjects.SelectedItem = null;
            return;
        }

        var rows = SidebarProjects.ItemsSource as IEnumerable<SidebarProjectRow>;
        SidebarProjects.SelectedItem = rows?.FirstOrDefault(row => row.Id == ShellNav.ActiveProject.Id);
    }

    private void RebuildSpaceDots()
    {
        // Every move reloads the projects and rebuilds the dots: keep keyboard focus on the same project's dot.
        var focusedId = SpaceDotsHost.Children.OfType<Button>()
            .FirstOrDefault(b => b.FocusState != FocusState.Unfocused)?.Tag is ProjectSummary focused ? focused.Id : null;
        SpaceDotsHost.Children.Clear();
        for (var index = 0; index < _projects.Count; index++)
        {
            var project = _projects[index];
            var position = index;
            var active = ShellNav.ActiveProject?.Id == project.Id;
            var dotSize = active ? 12.0 : 9.0;
            var dot = new Button
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                CornerRadius = new CornerRadius(99),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Tag = project,
                Content = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = dotSize,
                    Height = dotSize,
                    Fill = ProjectTheme.ProjectDotBrush(project),
                    Stroke = active ? new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)) : null,
                    StrokeThickness = active ? 2 : 0,
                    Opacity = active ? 1 : 0.72,
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dot, $"{project.Key} · {project.Name}");
            ToolTipService.SetToolTip(dot, $"{project.Key} · {project.Name}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetPositionInSet(dot, index + 1);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetSizeOfSet(dot, _projects.Count);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(dot, "Drag, or Alt+Shift+Left or Right, to move this project. F2 renames it");
            dot.Click += (_, _) => OpenProject(project);
            dot.ContextRequested += (_, e) => ShowProjectMenu(dot, project, e);
            // Drag a dot onto another to take its place; Alt+Shift+Left or Right is the keyboard way.
            dot.CanDrag = true;
            dot.AllowDrop = true;
            dot.DragStarting += (_, args) =>
            {
                _draggedProjectId = project.Id;
                args.Data.SetText(project.Id);
            };
            dot.DragOver += (_, args) =>
                args.AcceptedOperation = _draggedProjectId is not null && _draggedProjectId != project.Id
                    ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move
                    : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
            dot.Drop += async (_, _) =>
            {
                var dragged = _draggedProjectId;
                _draggedProjectId = null;
                if (dragged is not null && dragged != project.Id)
                {
                    await MoveProjectAsync(dragged, position);
                }
            };
            dot.DropCompleted += (_, _) => _draggedProjectId = null;
            dot.KeyDown += (_, e) =>
            {
                var delta = ShellKeys.ProjectMove((int)e.Key, KeyIsDown(VirtualKey.Control), KeyIsDown(VirtualKey.Menu),
                    KeyIsDown(VirtualKey.Shift), KeyIsDown(VirtualKey.RightMenu));
                if (delta != 0)
                {
                    e.Handled = true;
                    _ = MoveProjectAsync(project.Id, position + delta);
                }
            };
            SpaceDotsHost.Children.Add(dot);
        }

        if (focusedId is not null && SpaceDotsHost.Children.OfType<Button>().FirstOrDefault(b => (b.Tag as ProjectSummary)?.Id == focusedId) is { } again)
        {
            // Focus now, not on Loaded: a second rebuild before Loaded would find no focused dot and lose it.
            SpaceDotsHost.UpdateLayout();
            if (!again.Focus(FocusState.Keyboard)) again.Loaded += (_, _) => again.Focus(FocusState.Keyboard);
        }
    }






}
