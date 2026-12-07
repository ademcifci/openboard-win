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
        SidebarColumn.Width = new GridLength(AppPreferences.SidebarWidth);
        _inspectorPreferredWidth = AppPreferences.InspectorWidth;
        App.MainWindowInstance = this;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // Placement and clickable region follow the notice opening, closing and resizing, and the window resizing
        // (the title bar re-publishes its own regions then). Queued low so they run after the title bar has.
        void QueueNoticePlacement() =>
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateNoticePlacement);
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
        if (NavigationSelfTestEnabled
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
            _ = ShowTaskEditorAsync();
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

        var nextSpace = new KeyboardAccelerator { Key = VirtualKey.Tab, Modifiers = VirtualKeyModifiers.Control };
        nextSpace.Invoked += (_, _) =>
        {
            CycleProject(1);
            return;
        };
        RootGrid.KeyboardAccelerators.Add(nextSpace);

        var prevSpace = new KeyboardAccelerator
        {
            Key = VirtualKey.Tab,
            Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
        };
        prevSpace.Invoked += (_, _) =>
        {
            CycleProject(-1);
            return;
        };
        RootGrid.KeyboardAccelerators.Add(prevSpace);

        var newProject = new KeyboardAccelerator
        {
            Key = VirtualKey.N,
            Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
        };
        newProject.Invoked += (_, _) =>
        {
            FocusNewProjectComposer();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(newProject);

        var homeKey = new KeyboardAccelerator { Key = VirtualKey.Number0, Modifiers = VirtualKeyModifiers.Control };
        homeKey.Invoked += (_, _) =>
        {
            ShowHome();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(homeKey);

        AddShellAccelerator(VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = ImportDataAsync());
        AddShellAccelerator(VirtualKey.E, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = ExportAllDataAsync());
        AddShellAccelerator(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () =>
        {
            TogglePageFrame();
            SyncPageFrameMenuLabel();
        });
        AddShellAccelerator(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => _ = ShowManageProjectsAsync());
        AddShellAccelerator(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = OpenThemeEditorAsync());
        AddShellAccelerator(VirtualKey.Left, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => CycleProject(-1));
        AddShellAccelerator(VirtualKey.Right, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => CycleProject(1));
        AddShellAccelerator(VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => _ = OpenChangeIconAsync());
        AddShellAccelerator(VirtualKey.R, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, () => _ = BeginRenameProjectAsync());
        AddShellAccelerator((VirtualKey)0xBC /* VK_OEM_COMMA */, VirtualKeyModifiers.Control, () =>
        {
            if (!ShellDialogs.IsDialogOpen)
            {
                _ = ShowSettingsAsync();
            }
        });
        AddShellAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, () =>
        {
            // Asks first when "Confirm before deleting tasks" is on; see DeleteSelectedTaskAsync.
            if (!IsTyping() && !ShellDialogs.IsDialogOpen && Session.SelectedTask is not null && TryGetBoardPage(out _))
            {
                _ = DeleteSelectedTaskAsync();
            }
        });
        AddShellAccelerator(VirtualKey.F2, VirtualKeyModifiers.None, () =>
        {
            if (!IsTyping() && !ShellDialogs.IsDialogOpen && Session.SelectedTask is not null
                && TaskPanelFrame.Content is TaskPanelPage panel)
            {
                panel.FocusTitleField();
            }
        });
        AddShellAccelerator((VirtualKey)0xDD, VirtualKeyModifiers.Control, () =>
        {
            if (Session.SelectedTask is not null)
            {
                _ = NudgeSelectedTaskLaneAsync(1);
            }
        });
        AddShellAccelerator((VirtualKey)0xDB, VirtualKeyModifiers.Control, () =>
        {
            if (Session.SelectedTask is not null)
            {
                _ = NudgeSelectedTaskLaneAsync(-1);
            }
        });

        Session.Changed += OnSessionChanged;
        UpdateMenuAvailability();
        RootGrid.ActualThemeChanged += (_, _) =>
        {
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
        RootGrid.Loaded += async (_, _) => await StartShellAsync();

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
        };
    }

    private void UpdateMenuAvailability()
    {
        foreach (var item in ProjectMenuBarItem.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = ReferenceEquals(item, ManageProjectsMenuItem) || ShellNav.ActiveProject is not null;
        foreach (var item in TaskMenuBarItem.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = Session.Project is not null && Session.SelectedTask is not null;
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
        SpaceDotsHost.Children.Clear();
        foreach (var project in _projects)
        {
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
            dot.Click += (_, _) => OpenProject(project);
            SpaceDotsHost.Children.Add(dot);
        }
    }






}
