using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow : Window
{
    private string _storePath = string.Empty;
    private ProjectSummary? _activeProject;
    private ProjectPageTab _activeTab = ProjectPageTab.Board;
    private List<ProjectSummary> _projects = [];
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
    public ProjectSummary? ActiveProject => _activeProject;

    /// <summary>Light/dark chrome for the page card and form dialogs (matches project theme).</summary>
    public ElementTheme CurrentPageChromeTheme =>
        ObTheme.PageChromeTheme(_activeProject, ObTheme.ResolveWindowTheme(RootGrid.ActualTheme));

    public ElementTheme WindowElementTheme => RootGrid.ActualTheme;

    internal void ApplyWindowAppearance(ElementTheme elementTheme)
    {
        RootGrid.RequestedTheme = elementTheme;
        ApplyProjectTheme(_activeProject);
        RefreshNavigationChrome();
    }

    private bool _refreshingNavigationChrome;

    internal void RefreshNavigationChrome()
    {
        if (_refreshingNavigationChrome)
        {
            return;
        }

        _refreshingNavigationChrome = true;
        try
        {
            RefreshNavigationChromeCore();
        }
        finally
        {
            _refreshingNavigationChrome = false;
        }
    }

    private void RefreshNavigationChromeCore()
    {
        var windowTheme = RootGrid.ActualTheme;
        RefreshTaskPanelTheme();
        if (RootFrame.Content is MainPage home)
        {
            home.SyncChromeFromShell(windowTheme);
        }
        else if (RootFrame.Content is ProjectPage project)
        {
            project.SyncChromeFromShell(windowTheme);
        }

        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.SyncChromeFromShell(windowTheme);
        }

        ShellDialogs.RefreshOpenDialog();
    }

    internal void RefreshTaskPanelTheme()
    {
        var theme = ObTheme.PageChromeTheme(_activeProject, RootGrid.ActualTheme);
        TaskPanelHost.RequestedTheme = theme;
        TaskPanelFrame.RequestedTheme = theme;
        ObChrome.ApplyTaskPanelChrome(TaskPanelCard, _activeProject, RootGrid.ActualTheme);
    }

    public MainWindow()
    {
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
            ApplyProjectTheme(_activeProject);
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

    private int _storeWrittenQueued;

    /// <summary>Any save, from any page or dialog, lands here (on the writer's thread); bursts collapse into one refresh.</summary>
    private void OnStoreWritten()
    {
        if (Interlocked.Exchange(ref _storeWrittenQueued, 1) == 1) return;
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(150); // let the writer's own follow-up reload finish first
            Interlocked.Exchange(ref _storeWrittenQueued, 0);
            await RefreshAfterWriteAsync();
        }))
        {
            Interlocked.Exchange(ref _storeWrittenQueued, 0);
        }
    }

    private async Task RefreshAfterWriteAsync()
    {
        if (string.IsNullOrEmpty(_storePath)) return;
        try
        {
            if (await ReloadProjectsAsync() && _activeProject is { } active
                && _projects.FirstOrDefault(project => project.Id == active.Id) is { } fresh
                && (fresh.Name != active.Name || fresh.Icon != active.Icon || fresh.Notes != active.Notes
                    || !fresh.ThemeColors.SequenceEqual(active.ThemeColors) || fresh.ThemeIntensity != active.ThemeIntensity
                    || fresh.ThemeGrain != active.ThemeGrain || fresh.ThemeMode != active.ThemeMode))
            {
                _activeProject = fresh;
                Title = $"{fresh.Name} — OpenBoard";
                ApplyProjectTheme(fresh);
            }

            if (_activeProject is not null)
            {
                await ReloadSidebarPinsAsync();
                OnStorePollTick(null, null!);
            }

            Session.NotifyStoreWritten();
        }
        catch
        {
            // Best-effort: the 1s poll still catches board changes.
        }
    }

    /// <summary>Close button: Closed never fires while the app lives in the tray, so save the placement now.</summary>
    internal void HideToTray()
    {
        if (!NavigationSelfTestEnabled && _normalWindowPlacement is { } placement)
            AppPreferences.SavedWindowPlacement = placement;
        AppWindow.Hide();
    }

    /// <summary>The app can stay in the tray for days, so the once-a-day backup also runs when the window comes back.</summary>
    internal void OnShownFromTray()
    {
        var path = _storePath;
        if (string.IsNullOrEmpty(path)) return;
        _ = Task.Run(() => { try { Backups.CreateIfDue(path); } catch { /* the startup path reports backup failures */ } });
    }

    /// <summary>The presenter takes physical pixels; 800x600 effective pixels is that times the DPI scale.</summary>
    private void ApplyMinimumSize()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        var minimum = WindowHandle.MinimumSize(this);
        if (presenter.PreferredMinimumWidth != minimum.Width) presenter.PreferredMinimumWidth = minimum.Width;
        if (presenter.PreferredMinimumHeight != minimum.Height) presenter.PreferredMinimumHeight = minimum.Height;
    }

    private void TrackWindowPlacement()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
        {
            if (_normalWindowPlacement is { } previous) _normalWindowPlacement = previous with { Maximized = true };
        }
        else if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            if (size.Width >= 480 && size.Height >= 360)
                _normalWindowPlacement = new(position.X, position.Y, size.Width, size.Height, false);
        }
    }

    private string? _inspectorReturnTaskId;

    private void OnSessionChanged()
    {
        UpdateMenuAvailability();
        var open = Session.SelectedTask is not null && Session.Project is not null;
        if (open)
        {
            _inspectorReturnTaskId = Session.SelectedTask?.Id;
        }

        TaskPanelHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TaskPanelHost.RequestedTheme = ObTheme.PageChromeTheme(_activeProject, RootGrid.ActualTheme);
        TaskPanelFrame.RequestedTheme = TaskPanelHost.RequestedTheme;
        if (open)
        {
            UpdateTaskPanelWidth();
        }
        else
        {
            TaskPanelColumn.Width = new GridLength(0);
            TaskPanelColumn.MinWidth = 0;
            InspectorScrim.Visibility = Visibility.Collapsed;
            RestoreDockedInspectorLayout();
            SetContentHostColumnSpan(dockedInspector: false);
            var returnId = _inspectorReturnTaskId;
            _inspectorReturnTaskId = null;
            if (!string.IsNullOrEmpty(returnId) && TryGetBoardPage(out var boardPage))
            {
                boardPage.BringTaskIntoView(returnId);
            }
        }

        ApplyTaskPanelChrome();
        if (!open)
        {
            return;
        }

        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.ReloadFromSession();
            return;
        }

        TaskPanelFrame.Navigate(typeof(TaskPanelPage));
    }

    private void UpdateMenuAvailability()
    {
        foreach (var item in ProjectMenuBarItem.Items.OfType<MenuFlyoutItem>())
            item.IsEnabled = ReferenceEquals(item, ManageProjectsMenuItem) || _activeProject is not null;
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
        if (_activeProject is null)
        {
            NewSpaceRevealButton.Visibility = Visibility.Visible;
        }

        SpacesComposerRow.Visibility = Visibility.Collapsed;
    }

    private void UpdateResponsiveSidebar()
    {
        if (RootGrid.ActualWidth <= 0) return;
        var compact = RootGrid.ActualWidth < 700;
        if (compact == _compactLayout) return;
        _compactLayout = compact;
        if (compact && _sidebarVisible)
        {
            ToggleSidebar(automatic: true);
            _sidebarAutoCollapsed = true;
        }
        else if (!compact && _sidebarAutoCollapsed)
        {
            if (!_sidebarVisible) ToggleSidebar(automatic: true);
            _sidebarAutoCollapsed = false;
        }
    }

    private void ToggleSidebar(bool automatic = false)
    {
        if (!automatic) _sidebarAutoCollapsed = false;
        _sidebarVisible = !_sidebarVisible;
        MenuToggleSidebarItem.Text = _sidebarVisible ? "Hide sidebar" : "Show sidebar";
        ShowSidebarButton.Visibility = _sidebarVisible ? Visibility.Collapsed : Visibility.Visible;
        if (_sidebarVisible)
        {
            SidebarColumn.Width = new GridLength(AppPreferences.SidebarWidth);
            SidebarColumn.MinWidth = 0;
            SidebarHost.Visibility = Visibility.Visible;
            SidebarEdge.Visibility = Visibility.Visible;
            SidebarResizeHandle.Visibility = Visibility.Visible;
        }
        else
        {
            SidebarColumn.Width = new GridLength(0);
            SidebarColumn.MinWidth = 0;
            SidebarHost.Visibility = Visibility.Collapsed;
            SidebarEdge.Visibility = Visibility.Collapsed;
            SidebarResizeHandle.Visibility = Visibility.Collapsed;
        }

        UpdateTaskPanelWidth();
    }

    private void OnSidebarResize(object sender, DragDeltaEventArgs e)
    {
        SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.Width.Value + e.HorizontalChange, 210, 320));
        UpdateTaskPanelWidth();
    }

    private void OnSidebarResizeCompleted(object sender, DragCompletedEventArgs e) =>
        AppPreferences.SidebarWidth = SidebarColumn.Width.Value;

    private void OnSidebarResizeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var change = e.Key == VirtualKey.Left ? -10 : e.Key == VirtualKey.Right ? 10 : 0;
        if (change == 0) return;
        SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.Width.Value + change, 210, 320));
        AppPreferences.SidebarWidth = SidebarColumn.Width.Value;
        UpdateTaskPanelWidth();
        e.Handled = true;
    }

    private void OnInspectorScrimTapped(object sender, TappedRoutedEventArgs e) =>
        Session.SelectTask(null);

    private void OnInspectorResizeStarted(object sender, DragStartedEventArgs e) =>
        _inspectorPreferredWidth = Math.Clamp(TaskPanelHost.ActualWidth, 280, 720);

    private void OnInspectorResize(object sender, DragDeltaEventArgs e)
    {
        _inspectorPreferredWidth = Math.Clamp(_inspectorPreferredWidth - e.HorizontalChange, 280, 720);
        UpdateTaskPanelWidth();
    }

    private void OnInspectorResizeCompleted(object sender, DragCompletedEventArgs e) =>
        AppPreferences.InspectorWidth = _inspectorPreferredWidth;

    private void OnInspectorResizeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var change = e.Key == VirtualKey.Left ? 10 : e.Key == VirtualKey.Right ? -10 : 0;
        if (change == 0) return;
        _inspectorPreferredWidth = Math.Clamp(TaskPanelHost.ActualWidth, 280, 720);
        _inspectorPreferredWidth = Math.Clamp(_inspectorPreferredWidth + change, 280, 720);
        AppPreferences.InspectorWidth = _inspectorPreferredWidth;
        UpdateTaskPanelWidth();
        e.Handled = true;
    }

    private void RestoreDockedInspectorLayout()
    {
        TaskPanelHost.ClearValue(FrameworkElement.WidthProperty);
        TaskPanelHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(TaskPanelHost, 2);
        Grid.SetColumnSpan(TaskPanelHost, 1);
        TaskPanelHost.Margin = new Thickness(0, 6, 12, 12);
    }

    private void UpdateTaskPanelWidth()
    {
        if (Session.SelectedTask is null || Session.Project is null)
        {
            return;
        }

        var total = RootGrid.ActualWidth;
        if (total < 100)
        {
            return;
        }

        var sidebar = _sidebarVisible ? SidebarColumn.ActualWidth : 0.0;
        var content = Math.Max(360, total - sidebar);
        var overlay = content < 720;
        var maximum = Math.Max(280, Math.Min(720, content - (overlay ? 24 : 420)));
        var panel = Math.Clamp(_inspectorPreferredWidth, 280, maximum);
        if (overlay)
        {
            TaskPanelColumn.Width = new GridLength(0);
            TaskPanelColumn.MinWidth = 0;
            SetContentHostColumnSpan(dockedInspector: false);
            InspectorScrim.Visibility = Visibility.Visible;
            TaskPanelHost.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
            TaskPanelHost.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
            Grid.SetColumn(TaskPanelHost, 1);
            Grid.SetColumnSpan(TaskPanelHost, 1);
            TaskPanelHost.HorizontalAlignment = HorizontalAlignment.Right;
            TaskPanelHost.Width = panel;
            TaskPanelHost.Margin = new Thickness(0, 6, 16, 12);
            TaskPanelCard.Margin = new Thickness(0, 0, 0, 0);
            return;
        }

        InspectorScrim.Visibility = Visibility.Collapsed;
        TaskPanelHost.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Disabled;
        TaskPanelHost.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local;
        RestoreDockedInspectorLayout();
        TaskPanelColumn.Width = new GridLength(panel);
        TaskPanelColumn.MinWidth = 260;
        SetContentHostColumnSpan(dockedInspector: true);
    }

    private void SetContentHostColumnSpan(bool dockedInspector) =>
        Grid.SetColumnSpan(ContentHost, dockedInspector ? 1 : 2);

    private async void OnStorePollTick(object? sender, object e)
    {
        if (!AppWindow.IsVisible) return; // idle in the tray: the first tick after showing catches up
        if (_activeProject is null || string.IsNullOrEmpty(_storePath) || _storePollBusy)
        {
            return;
        }

        if (Session.ShouldDeferExternalRefresh())
        {
            return;
        }

        _storePollBusy = true;
        try
        {
            var projectId = _activeProject.Id;
            var path = _storePath;
            var snapshot = await Task.Run(() => StoreClient.LoadBoard(path, projectId));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                if (_activeProject?.Id != projectId)
                {
                    return;
                }

                Session.TryApplyExternalBoard(snapshot);
            });
        }
        catch
        {
            // Transient poll errors are ignored.
        }
        finally
        {
            _storePollBusy = false;
        }
    }

    private void StartStorePoll() => _storePollTimer?.Start();

    private void StopStorePoll() => _storePollTimer?.Stop();

    private void CycleProject(int delta)
    {
        if (_projects.Count == 0)
        {
            return;
        }

        if (_activeProject is null)
        {
            OpenProject(_projects[0]);
            return;
        }

        var index = _projects.FindIndex(project => project.Id == _activeProject.Id);
        if (index < 0)
        {
            return;
        }

        var next = (index + delta + _projects.Count) % _projects.Count;
        OpenProject(_projects[next], tab: _activeTab);
    }

    private void SetSpacesChromeVisible(bool home)
    {
        SpacesHeaderRow.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SidebarProjects.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        if (home)
        {
            SpacesComposerRow.Visibility = _spaceComposerOpen ? Visibility.Visible : Visibility.Collapsed;
            NewSpaceRevealButton.Visibility = _spaceComposerOpen ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            SpacesComposerRow.Visibility = Visibility.Collapsed;
            NewSpaceRevealButton.Visibility = Visibility.Collapsed;
            _spaceComposerOpen = false;
        }
        ProjectNavHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        SpaceDotsHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;

        // On Home the project list below takes the spare height and the nav stays short. Inside a project that
        // list is hidden, so the nav takes the height (scrolling only if it truly overflows) instead of
        // clipping at 260 px above an empty area.
        SidebarNavRow.Height = home ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        SidebarProjectsRow.Height = home ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SidebarNavScroll.MaxHeight = home ? 260 : double.PositiveInfinity;
    }

    private void ApplyTaskPanelChrome() =>
        ObChrome.ApplyTaskPanelChrome(TaskPanelCard, _activeProject, RootGrid.ActualTheme);

    private async Task StartShellAsync()
    {
        if (_shellStarted)
        {
            return;
        }

        _shellStarted = true;
        App.SearchRequested += OnSearchRequested;
        App.NewTaskRequested += OnGlobalNewTaskRequested;
        try
        {
            _storePath = StoreClient.DefaultStorePath();
            ApplyProjectTheme(null);
            SyncPageFrameMenuLabel();
            SetSpacesChromeVisible(home: true);
            if (!await LoadProjectsOrExplainAsync())
            {
                App.Quitting = true;
                Close(); // not Application.Exit, so the tray icon is removed
                return;
            }

            try
            {
                await Task.Run(() => Backups.CreateIfDue(_storePath));
            }
            catch (Exception backupError)
            {
                ShowShellError("Automatic backup failed", backupError.Message);
            }
            RebuildGoToProjectMenu();
            RebuildSidebarNav();
            if (NavigationSelfTestEnabled)
            {
                await RunNavigationSelfTestAsync();
                return;
            }

            NavigateAfterProjectsLoaded();
        }
        catch (Exception error)
        {
            try
            {
                var log = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-win-crash.log");
                global::System.IO.File.AppendAllText(log, $"{DateTimeOffset.Now:u} StartShellAsync: {error}\n\n");
            }
            catch
            {
                // Best-effort only.
            }

            RootFrame.Navigate(typeof(MainPage));
            ShowShellError("OpenBoard could not load the store", error.Message);
        }
    }

    private void NavigateAfterProjectsLoaded()
    {
        if (AppPreferences.LaunchPage == AppPreferences.LaunchLastProject)
        {
            var lastId = AppPreferences.LastProjectId;
            var project = _projects.FirstOrDefault(project => project.Id == lastId);
            if (project is not null)
            {
                OpenProject(project);
                return;
            }
        }

        RootFrame.Navigate(typeof(MainPage));
    }

    private void OnSearchRequested() => _ = ShowPaletteAsync();

    private string _lastLoadError = string.Empty;

    /// <summary>False when the store could not be read; the reason is in <c>_lastLoadError</c>.</summary>
    public async Task<bool> ReloadProjectsAsync()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            try
            {
                _storePath = StoreClient.DefaultStorePath();
            }
            catch (Exception error)
            {
                _lastLoadError = error.Message;
                return false;
            }
        }

        try
        {
            var loaded = (await Task.Run(() => StoreClient.LoadProjects(_storePath))).ToList();
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                _projects = loaded;
                RefreshSidebarProjects();
                RebuildSpaceDots();
                HighlightActiveProject();
                RebuildGoToProjectMenu();
            });
            return true;
        }
        catch (Exception error)
        {
            _lastLoadError = error.Message;
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                SidebarProjects.ItemsSource = null;
                SpaceDotsHost.Children.Clear();
                RebuildGoToProjectMenu();
            });
            ShowShellError("Could not reload projects", "The store could not be read. Your current data was left unchanged.");
            return false;
        }
    }

    /// <summary>
    /// At startup an unreadable data file gets a blocking dialog, not an empty app that looks like lost data
    /// and invites creating a project in the wrong place. Returns false when the user chose to quit.
    /// </summary>
    private async Task<bool> LoadProjectsOrExplainAsync()
    {
        while (!await ReloadProjectsAsync())
        {
            AppWindow.Show(); // a tray start has the window hidden, and this dialog must be seen
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = "OpenBoard could not open its data file. Nothing has been changed or deleted. " +
                       "Another copy of OpenBoard may have it open, or the file may be damaged or on a drive that is not connected.",
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock { Text = _storePath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Opacity = 0.7 });
            body.Children.Add(new TextBlock { Text = _lastLoadError, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var dialog = new ContentDialog
            {
                Title = "Can't open your data",
                Content = body,
                PrimaryButtonText = "Try again",
                SecondaryButtonText = "Show in Explorer",
                CloseButtonText = "Quit OpenBoard",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
            };
            // Show in Explorer keeps the dialog open so the user can fix things and then press Try again.
            dialog.SecondaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                ShowStoreInExplorer(_storePath);
            };
            if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
            {
                return false;
            }
        }

        ShellNotice.IsOpen = false;
        return true;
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

    private void AddShellAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accel = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accel.Invoked += (_, _) =>
        {
            action();
            return;
        };
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    // Plain-key shortcuts must not fire while the user types in a field.
    private bool IsTyping() =>
        FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;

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
            var item = new MenuFlyoutItem { Text = copy.Name };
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
            foreach (var modifiers in new[] { VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, VirtualKeyModifiers.Menu })
            {
                var plainAlt = modifiers == VirtualKeyModifiers.Menu;
                var accel = new KeyboardAccelerator
                {
                    Key = (VirtualKey)((int)VirtualKey.Number1 + index),
                    Modifiers = modifiers,
                };
                accel.Invoked += (_, _) =>
                {
                    if (!plainAlt || !IsTyping())
                    {
                        OpenProject(copy, tab: ProjectPageTab.Board);
                    }

                    return;
                };
                RootGrid.KeyboardAccelerators.Add(accel);
                _projectJumpAccelerators.Add(accel);
            }

            index++;
        }
    }

    private void RefreshSidebarProjects() =>
        SidebarProjects.ItemsSource = _projects.Select(MakeSidebarRow).ToList();

    private bool DarkSidebar(ProjectSummary? project) =>
        ObChrome.ResolveDarkSidebar(project, RootGrid.ActualTheme);

    private SidebarProjectRow MakeSidebarRow(ProjectSummary project) =>
        new(
            project.Id,
            project.Key,
            project.Name,
            project.Icon,
            ProjectTheme.ProjectDotBrush(project),
            project.Id == _activeProject?.Id,
            DarkSidebar(_activeProject ?? project));

    public void OpenProjectById(string projectId, string? selectedTaskId = null)
    {
        var project = _projects.FirstOrDefault(project => project.Id == projectId);
        if (project is not null)
        {
            OpenProject(project, selectedTaskId);
        }
    }

    public void ShowHome()
    {
        if (!CanLeaveDirtyInspector()) return;
        _activeProject = null;
        _activeTab = ProjectPageTab.Board;
        Session.SetProject(null);
        TaskPanelColumn.Width = new GridLength(0);
        TaskPanelColumn.MinWidth = 0;
        TaskPanelHost.Visibility = Visibility.Collapsed;
        InspectorScrim.Visibility = Visibility.Collapsed;
        RestoreDockedInspectorLayout();
        SetContentHostColumnSpan(dockedInspector: false);
        StopStorePoll();
        HideSpaceComposer();
        Title = "OpenBoard";
        SetSpacesChromeVisible(home: true);
        ApplyProjectTheme(null);
        RefreshSidebarProjects();
        HighlightActiveProject();
        RebuildSidebarNav();
        RootFrame.Navigate(typeof(MainPage));
    }

    public void OpenProject(
        ProjectSummary project,
        string? selectedTaskId = null,
        ProjectPageTab tab = ProjectPageTab.Board)
    {
        if (_activeProject?.Id != project.Id && !CanLeaveDirtyInspector()) return;
        if (_activeProject?.Id == project.Id
            && _activeTab == tab
            && RootFrame.CurrentSourcePageType == typeof(ProjectPage))
        {
            if (!string.IsNullOrEmpty(selectedTaskId))
            {
                NavigateProjectTab(selectedTaskId);
            }

            return;
        }

        var newProject = _activeProject?.Id != project.Id;
        _activeProject = project;
        _activeTab = tab;
        AppPreferences.LastProjectId = project.Id;
        if (newProject)
        {
            Session.ClearBoardScope();
            Session.SetBoardDisplay(AppPreferences.DefaultBoardListView, "all");
        }

        Title = $"{project.Name} — OpenBoard";
        SetSpacesChromeVisible(home: false);
        StartStorePoll();
        ApplyProjectTheme(project);
        ApplyTaskPanelChrome();
        RebuildSidebarNav();
        RefreshSidebarProjects();
        HighlightActiveProject();
        SyncNavTabs();
        NavigateProjectTab(selectedTaskId);
    }

    private void NavigateProjectTab(string? selectedTaskId = null)
    {
        if (_activeProject is null)
        {
            return;
        }

        var args = new ProjectNavigationArgs
        {
            Project = _activeProject,
            StorePath = _storePath,
            SelectedTaskId = selectedTaskId,
            Tab = _activeTab,
        };

        if (RootFrame.Content is ProjectPage projectPage)
        {
            projectPage.NavigateTab(args);
            return;
        }

        RootFrame.Navigate(typeof(ProjectPage), args);
    }

    public void ApplyProjectTheme(ProjectSummary? project)
    {
        ObChrome.ApplyWindowShell(
            RootGrid.ActualTheme,
            project,
            SidebarHost,
            ContentHost,
            PageCard,
            SidebarGradient,
            SidebarGrain,
            RootGrid);
        ApplyPageFrame();
    }

    public void TogglePageFrame()
    {
        AppPreferences.ShowsPageFrame = !AppPreferences.ShowsPageFrame;
        ApplyPageFrame();
    }

    private void ApplyPageFrame()
    {
        var inset = AppPreferences.PageFrameInset;
        if (AppPreferences.ShowsPageFrame)
        {
            ContentHost.Padding = new Thickness(inset, inset * 0.8, inset * 1.1, inset * 1.1);
            PageCardShadow.Visibility = Visibility.Visible;
            PageCard.CornerRadius = (CornerRadius)Application.Current.Resources["PageCornerRadius"];
            PageCard.Translation = new System.Numerics.Vector3(0, 0, 4);
        }
        else
        {
            ContentHost.Padding = new Thickness(0);
            PageCardShadow.Visibility = Visibility.Collapsed;
            PageCard.CornerRadius = new CornerRadius(0);
            PageCard.Translation = new System.Numerics.Vector3(0, 0, 0);
        }
    }

    public void PreviewProjectTheme(ProjectSummary project) =>
        ObChrome.ApplyWindowShell(
            RootGrid.ActualTheme,
            project,
            SidebarHost,
            ContentHost,
            PageCard,
            SidebarGradient,
            SidebarGrain,
            RootGrid,
            refreshPageTextBrushes: false);

    public async Task OpenThemeEditorAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var dialog = new ThemeEditorDialog(_storePath, _activeProject) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        var refreshed = _projects.FirstOrDefault(project => project.Id == _activeProject.Id);
        if (refreshed is not null)
        {
            _activeProject = refreshed;
            ApplyProjectTheme(_activeProject);
            RefreshSidebarProjects();
            RebuildSpaceDots();
        }
    }

    private void HighlightActiveProject()
    {
        if (_activeProject is null)
        {
            SidebarProjects.SelectedItem = null;
            return;
        }

        var rows = SidebarProjects.ItemsSource as IEnumerable<SidebarProjectRow>;
        SidebarProjects.SelectedItem = rows?.FirstOrDefault(row => row.Id == _activeProject.Id);
    }

    private void RebuildSpaceDots()
    {
        SpaceDotsHost.Children.Clear();
        foreach (var project in _projects)
        {
            var active = _activeProject?.Id == project.Id;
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

    internal void NotifyProjectChanged(ProjectSummary? project, ProjectPageTab tab)
    {
        _activeProject = project;
        _activeTab = tab;
        if (project is null)
        {
            SetSpacesChromeVisible(home: true);
        }
        else
        {
            SetSpacesChromeVisible(home: false);
        }

        ApplyProjectTheme(project);
        ApplyTaskPanelChrome();
        RefreshSidebarProjects();
        HighlightActiveProject();
        RebuildSpaceDots();
        RebuildSidebarNav();
    }

    private void SyncNavTabs() => RebuildSidebarNav();

    private void RebuildSidebarNav()
    {
        var serial = Interlocked.Increment(ref _sidebarBuildSerial);
        SidebarNavList.Children.Clear();
        AddSidebarNavRow("Home", Symbol.Home, _activeProject is null, () => ShowHome());
        if (_activeProject is null)
        {
            return;
        }

        AddSidebarNavRow("Overview", Symbol.View, _activeTab == ProjectPageTab.Overview, () => SwitchTab(ProjectPageTab.Overview));
        AddSidebarNavRow("Board", Symbol.ViewAll, _activeTab == ProjectPageTab.Board, () => SwitchTab(ProjectPageTab.Board));
        AddSidebarNavRow("Modules", Symbol.Library, _activeTab == ProjectPageTab.Modules, () => SwitchTab(ProjectPageTab.Modules));
        AddSidebarNavRow("Labels", Symbol.Tag, _activeTab == ProjectPageTab.Labels, () => SwitchTab(ProjectPageTab.Labels));
        _ = FinishSidebarNavAsync(serial);
    }

    public async Task ReloadSidebarPinsAsync()
    {
        var serial = Interlocked.Increment(ref _sidebarBuildSerial);
        await FinishSidebarNavAsync(serial);
    }

    private async Task FinishSidebarNavAsync(int serial)
    {
        var project = _activeProject;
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

        if (serial != _sidebarBuildSerial || _activeProject?.Id != project?.Id)
        {
            return;
        }

        var baseCount = project is null ? 1 : 5;
        while (SidebarNavList.Children.Count > baseCount)
        {
            SidebarNavList.Children.RemoveAt(baseCount);
        }

        if (pins.Count > 0 && board is not null && context is not null)
        {
            AddSidebarPinsSection(pins, board, context);
        }

        if (context is not null && AppPreferences.ShowSidebarModulesAndLabels)
        {
            var modules = context.Modules.OrderBy(module => module.Name).Take(12).ToList();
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
        if (_activeProject is null)
        {
            return;
        }

        if (pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase))
        {
            FocusBoardWithModule(pin.ItemId);
            return;
        }

        OpenProject(_activeProject, pin.ItemId, _activeTab);
    }

    private void AddSidebarUtilityButton(string title, Func<Task> action)
    {
        var symbol = title.StartsWith("Theme", StringComparison.Ordinal)
            ? Symbol.Edit
            : Symbol.Setting;
        var button = new Button
        {
            Tag = title,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new SymbolIcon(symbol),
                    new TextBlock { Text = title.TrimEnd('…') },
                },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["SidebarNavRowStyle"],
            Margin = new Thickness(0, 2, 0, 0),
        };
        button.Click += async (_, _) => await action();
        SidebarNavList.Children.Add(button);
    }

    public async Task OpenProjectSettingsAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var dialog = new ProjectSettingsDialog(_storePath, _activeProject) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        if (dialog.SavedProject is not { } saved)
        {
            return;
        }

        _activeProject = saved;
        await ReloadProjectsAsync();
        ApplyProjectTheme(_activeProject);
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
            Glyph = expanded ? "\uE70D" : "\uE76C",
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
        var icon = new SymbolIcon(Symbol.Pin) { Margin = new Thickness(0, 0, 8, 0) };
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

    private async Task MovePinAsync(PinSummary pin, IReadOnlyList<PinSummary> allPins, int delta)
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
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
                StoreClient.MovePin(_storePath, _activeProject.Id, pin.Id, (uint)target));
            await ReloadSidebarPinsAsync();
        }
        catch
        {
            // Best-effort.
        }
    }

    private async Task UnpinFromSidebarAsync(PinSummary pin)
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
                StoreClient.UnpinItem(_storePath, _activeProject.Id, pin.Kind, pin.ItemId));
            await ReloadSidebarPinsAsync();
        }
        catch
        {
            // Best-effort.
        }
    }

    private void AddSidebarNavRow(string title, Symbol symbol, bool selected, Action action)
    {
        var icon = new FontIcon { Glyph = ((char)(int)symbol).ToString(), FontSize = 16, Margin = new Thickness(0, 0, 10, 0) };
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
        row.Click += (_, _) => action();
        SidebarNavList.Children.Add(row);
    }

    public void FocusBoardWithModule(string moduleId)
    {
        if (_activeProject is null)
        {
            return;
        }

        _activeTab = ProjectPageTab.Board;
        Session.SetBoardScope(moduleId, null);
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    public void FocusBoardWithLabel(string labelId)
    {
        if (_activeProject is null)
        {
            return;
        }

        _activeTab = ProjectPageTab.Board;
        Session.ToggleLabelScope(labelId);
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    private void AddTabAccelerator(VirtualKey key, ProjectPageTab tab)
    {
        var accel = new KeyboardAccelerator
        {
            Key = key,
            Modifiers = VirtualKeyModifiers.Control,
        };
        accel.Invoked += (_, _) =>
        {
            if (_activeProject is null)
            {
                return;
            }

            SwitchTab(tab);
        };
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    private void SwitchTab(ProjectPageTab tab)
    {
        if (_activeProject is null)
        {
            return;
        }

        _activeTab = tab;
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    private void OnSidebarProjectItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SidebarProjectRow row)
        {
            return;
        }

        OpenSidebarProject(row.Id);
    }

    private void OnSidebarProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ItemClick opens the space; selection is for highlight only.
    }

    private void OpenSidebarProject(string projectId)
    {
        var project = _projects.FirstOrDefault(project => project.Id == projectId);
        if (project is null)
        {
            return;
        }

        OpenProject(project, tab: ProjectPageTab.Board);
    }

    private static bool NavigationSelfTestEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST"),
            "1",
            StringComparison.Ordinal);

    private async Task RunNavigationSelfTestAsync()
    {
        var logPath = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_LOG")
            ?? global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-nav-selftest.log");
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter
            || presenter.PreferredMinimumWidth != WindowHandle.MinimumSize(this).Width
            || presenter.PreferredMinimumHeight != WindowHandle.MinimumSize(this).Height
            || AppWindow.Size.Width < WindowHandle.MinimumSize(this).Width || AppWindow.Size.Height < WindowHandle.MinimumSize(this).Height)
        {
            global::System.IO.File.WriteAllText(logPath, $"failed: window minimum is not round(800*scale) x round(600*scale) = {WindowHandle.MinimumSize(this).Width} x {WindowHandle.MinimumSize(this).Height}" + "\n");
            Environment.Exit(1);
            return;
        }
        if (_projects.Count == 0)
        {
            global::System.IO.File.WriteAllText(logPath, "failed: no projects\n");
            Environment.Exit(2);
            return;
        }

        await UiThread.InvokeAsync(DispatcherQueue, ShowHome);
        await Task.Delay(500);
        await CaptureSelfTestViewAsync("home");
        if (RootFrame.Content is not MainPage home
            || Descendants(home).OfType<FrameworkElement>().FirstOrDefault(item => item.Name == "HomeRoot") is not { } homeRoot
            || homeRoot.ActualWidth > 1121 || homeRoot.ActualWidth <= 0)
        {
            global::System.IO.File.WriteAllText(logPath, "failed: home content is not constrained\n");
            Environment.Exit(1);
            return;
        }
        await UiThread.InvokeAsync(DispatcherQueue, () => OpenProject(_projects[0], tab: ProjectPageTab.Board));

        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            var snapshot = string.Empty;
            var passed = false;
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                var root = RootFrame.Content?.GetType().Name ?? "null";
                var inner = RootFrame.Content is ProjectPage projectPage
                    ? projectPage.TryGetBoardPage(out var peek) && peek is not null
                        ? $"BoardPage loaded={peek.HasLoadedBoard}"
                        : "no BoardPage"
                    : "no ProjectPage";
                snapshot = $"attempt {attempt}: root={root}; {inner}";
                passed = RootFrame.Content is ProjectPage readyPage
                    && readyPage.TryGetBoardPage(out var board)
                    && board is not null
                    && board.HasLoadedBoard;
            });

            if (attempt % 8 == 0)
            {
                global::System.IO.File.WriteAllText(logPath, snapshot + "\n");
            }

            if (passed)
            {
                try
                {
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR")))
                        await Task.Delay(500); // Let the navigation transition finish before capturing.
                    var lanes = Descendants(RootFrame).OfType<StackPanel>().FirstOrDefault(item => item.Name == "LanesHost");
                    var boardScroll = Descendants(RootFrame).OfType<ScrollViewer>().FirstOrDefault(item => item.Name == "BoardScroll");
                    if (lanes is null || lanes.Children.Count == 0 || boardScroll?.Visibility != Visibility.Visible)
                        throw new InvalidOperationException("Empty board did not show its lanes.");
                    await CaptureSelfTestViewAsync("board");
                    var dialogResult = await CheckNewTaskDialogAsync();
                    var conflictResult = await CheckEditConflictAsync();
                    var panelResult = await CheckPanelAutosaveAsync();
                    var notesSwapResult = await CheckNotesSwapAsync();
                    // An earlier step may have left a notice open; its area is clickable by design, so close it first.
                    ShellNotice.IsOpen = false;
                    await Task.Delay(400);
                    var titleBarResult = CheckTitleBarRegions();
                    var markdownResult = CheckMarkdownPreview();
                    var moduleResult = await CheckNewModuleCommandAsync();
                    var settingsResult = await CheckSidebarPreferenceAsync();
                    var chromeResult = CheckShellReadability() + " " + await CheckShellNoticeAsync();
                    await CaptureSelfTestViewAsync("modules");
                    await CaptureDialogGalleryAsync();
                    var overviewResult = await CheckOverviewAsync();
                    if (Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") == "dark"
                        && Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "800")
                        await CheckSampleImportAsync();
                    global::System.IO.File.WriteAllText(logPath, snapshot + "\n" + dialogResult + "\n" + conflictResult + "\n" + panelResult + "\n" + notesSwapResult + "\n" + titleBarResult + "\n" + markdownResult + "\n" + moduleResult + "\n" + settingsResult + "\n" + chromeResult + "\n" + overviewResult + "\n");
                    Environment.Exit(0);
                }
                catch (Exception error)
                {
                    global::System.IO.File.WriteAllText(logPath, snapshot + "\nfailed: " + error + "\n");
                    Environment.Exit(1);
                }
                return;
            }
        }

        global::System.IO.File.WriteAllText(logPath, "failed: board never loaded\n");
        Environment.Exit(1);
    }

    private async Task CheckSampleImportAsync()
    {
        var json = await global::System.IO.File.ReadAllTextAsync(global::System.IO.Path.Combine(AppContext.BaseDirectory, "sample-data.json"));
        var importing = ImportPickedJsonAsync(json);
        Button? import = null;
        for (var attempt = 0; attempt < 40 && import is null; attempt++)
        {
            await Task.Delay(125);
            import = ShellDialogs.OpenDialog is { } dialog
                ? Descendants(dialog).OfType<Button>().FirstOrDefault(button => button.Content as string == "Import")
                : null;
        }
        var peer = import is null ? null : Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(import);
        (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Import dialog button cannot be invoked.")).Invoke();
        await importing;
        if (_activeProject is not null || RootFrame.Content is not MainPage
            || !ShellNotice.IsOpen || ShellNotice.Title != "Import complete"
            || !_projects.Any(project => project.Name == "OpenBoard App"))
            throw new InvalidOperationException("Sample import did not show the imported projects and confirmation.");
    }

    private async Task<string> CheckOverviewAsync()
    {
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var suffix = Guid.NewGuid().ToString("N");
        var labelName = "Overview label " + suffix;
        var moduleName = "Overview module " + suffix;
        var label = await Task.Run(() => StoreClient.CreateLabel(_storePath, project.Id, labelName));
        var module = await Task.Run(() => StoreClient.CreateModule(_storePath, project.Id, moduleName));
        var request = new SaveTaskRequest
        {
            Title = "Overview due task",
            DueDate = DateTime.Today.ToString("yyyy-MM-dd"),
            LabelIds = [label.Labels.Single(item => item.Name == labelName).Id],
            ModuleId = module.Modules.Single(item => item.Name == moduleName).Id,
        };
        await Task.Run(() => StoreClient.CreateTaskWithFields(_storePath, project.Id, board.Lanes[0].Id, request, false));
        var completed = await Task.Run(() => StoreClient.CreateTaskWithFields(_storePath, project.Id, board.Lanes[0].Id,
            new SaveTaskRequest { Title = "Overview completed task" }, false));
        await Task.Run(() => StoreClient.MoveTask(_storePath, completed.Id, board.Lanes.First(lane => lane.Status == "done").Id, 0));
        Session.SelectTask(null);
        ShellNotice.IsOpen = false;
        OpenProject(project, tab: ProjectPageTab.Overview);
        StackPanel? due = null;
        StackPanel? recent = null;
        StackPanel? labels = null;
        StackPanel? modules = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            var panels = Descendants(RootFrame).OfType<StackPanel>().ToList();
            due = panels.FirstOrDefault(item => item.Name == "DueSoonItems");
            recent = panels.FirstOrDefault(item => item.Name == "RecentlyDoneItems");
            labels = panels.FirstOrDefault(item => item.Name == "LabelItems");
            modules = panels.FirstOrDefault(item => item.Name == "ModuleItems");
            if (due?.Children.OfType<Button>().Any() == true) break;
        }
        static bool HasText(StackPanel? panel, string text) => panel is not null
            && Descendants(panel).OfType<TextBlock>().Any(item => item.Text.Contains(text));
        if (!HasText(due, "Overview due task") || !HasText(recent, "Overview completed task")
            || !HasText(labels, labelName) || !HasText(modules, moduleName))
            throw new InvalidOperationException("Project overview did not show due, completed, label, and module summaries.");
        await Task.Delay(500);
        CheckPageAlignment();
        await CaptureSelfTestViewAsync("overview");
        var labelButton = labels!.Children.OfType<Button>().First(button =>
            button.Content is TextBlock text && text.Text.Contains(labelName));
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(labelButton);
        (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Overview label cannot be invoked.")).Invoke();
        if (!Session.LabelFilterIds.Contains(request.LabelIds[0]))
            throw new InvalidOperationException("Overview label did not open its board scope.");
        foreach (var tab in new[] { ProjectPageTab.Modules, ProjectPageTab.Labels })
        {
            OpenProject(project, tab: tab);
            await Task.Delay(500);
            CheckPageAlignment();
            await CaptureSelfTestViewAsync(tab.ToString().ToLowerInvariant());
        }
        return "Overview: due, completed, label and module summaries and label navigation passed; empty board lanes visible.";
    }

    private void CheckPageAlignment()
    {
        var scroll = Descendants(RootFrame).OfType<ScrollViewer>().First(item => item.Name == "PageScroll");
        var content = scroll.Content as FrameworkElement ?? throw new InvalidOperationException("Page content is missing.");
        var position = content.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point(0, 0));
        if (Math.Abs(position.X - scroll.Padding.Left) > 2 || position.X + content.ActualWidth > scroll.ActualWidth - scroll.Padding.Right + 2)
            throw new InvalidOperationException($"Page content is misaligned: left={position.X}, width={content.ActualWidth}, viewport={scroll.ActualWidth}.");
    }

    private async Task CaptureDialogGalleryAsync()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR"))) return;
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var dialogs = new (string Name, Func<ContentDialog> Create)[]
        {
            ("settings", () => new AppSettingsDialog(_storePath)),
            ("project-settings", () => new ProjectSettingsDialog(_storePath, project)),
            ("theme", () => new ThemeEditorDialog(_storePath, project)),
            ("projects", () => new ManageProjectsDialog(_storePath)),
            ("project-picker", () => new ProjectPickerDialog(_projects)),
            ("archived", () => new ArchivedTasksDialog(_storePath, project.Id, project.Key)),
            ("palette", () => new CommandPaletteDialog(_storePath, false)),
            ("import", () => new ImportJsonDialog()),
            ("icon-picker", () => new IconPickerDialog()),
            ("confirm", () => DialogChrome.Confirm("Delete work item?", "This work item will be permanently deleted.", "Delete", destructive: true)),
        };
        foreach (var (name, create) in dialogs)
        {
            var dialog = create();
            dialog.XamlRoot = Content.XamlRoot;
            var opened = new TaskCompletionSource();
            dialog.Opened += (_, _) => opened.TrySetResult();
            var showing = ShellDialogs.ShowAsync(dialog);
            if (await Task.WhenAny(opened.Task, Task.Delay(5000)) != opened.Task)
                throw new InvalidOperationException($"{name} dialog did not open.");
            try
            {
                await Task.Delay(200);
                if (dialog.Content is not FrameworkElement host || host.ActualWidth <= 0
                    || (name != "palette" // untitled; closes with Esc and the footer button
                        && !Descendants(host).OfType<Button>().Any(button =>
                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Close dialog"
                        && InsideHorizontalBounds(button, host))))
                    throw new InvalidOperationException($"{name} dialog is missing its close button or content.");
                foreach (var field in Descendants(host).OfType<TextBox>().Where(field => field.ActualWidth > 0 && field.Visibility == Visibility.Visible))
                    if (!InsideHorizontalBounds(field, host))
                        throw new InvalidOperationException($"{name} dialog contains a clipped text field.");
                foreach (var button in Descendants(host).OfType<Button>().Where(button => button.IsEnabled
                    && button.Visibility == Visibility.Visible && button.Content is string && button.Background is SolidColorBrush))
                {
                    var fill = ((SolidColorBrush)button.Background).Color;
                    var label = Descendants(button).OfType<TextBlock>().FirstOrDefault(text => text.Foreground is SolidColorBrush);
                    if (fill.A == 255 && label?.Foreground is SolidColorBrush ink && Contrast(ink.Color, fill) < 4.5)
                        throw new InvalidOperationException($"{name} dialog button '{button.Content}' has insufficient text contrast.");
                }
                await CaptureSelfTestViewAsync("dialog-" + name, host);
            }
            finally { dialog.Hide(); await showing; }
        }
    }

    private async Task CaptureSelfTestViewAsync(string view, UIElement? element = null)
    {
        var directory = Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element ?? RootGrid);
        var pixels = await bitmap.GetPixelsAsync();
        var bytes = new byte[pixels.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels)) reader.ReadBytes(bytes);
        var theme = Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") ?? "default";
        var width = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") ?? "default";
        var path = global::System.IO.Path.Combine(directory, $"{theme}-{width}-{view}.png");
        global::System.IO.File.WriteAllBytes(path, []);
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }

    // A notice (errors stay until closed) floats in the title bar's empty middle: nothing moves when it appears,
    // and it must not sit over the page, the menu, or the window buttons, and its close button must be clickable.
    private async Task<string> CheckShellNoticeAsync()
    {
        Windows.Foundation.Rect Bounds(FrameworkElement element) => element.TransformToVisual(RootGrid)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));

        RootGrid.UpdateLayout();
        var pageBefore = Bounds(PageArea);
        ShowShellError("Layout check", "A notice must float in the title bar: nothing moves, nothing is covered.");
        try
        {
            await Task.Delay(400); // the title bar updates its clickable regions after layout
            RootGrid.UpdateLayout();
            var notice = Bounds(ShellNotice);
            var page = Bounds(PageArea);
            var menu = Bounds(ShellMenuBar);
            var scale = RootGrid.XamlRoot.RasterizationScale;
            var captionButtonsLeft = RootGrid.ActualWidth - AppWindow.TitleBar.RightInset / scale;
            if (notice.Height < 10)
                throw new InvalidOperationException("The notice did not show.");
            if (Math.Abs(page.Top - pageBefore.Top) > 0.5 || Math.Abs(page.Height - pageBefore.Height) > 0.5)
                throw new InvalidOperationException($"The page moved when the notice appeared (top {pageBefore.Top:0} to {page.Top:0}, height {pageBefore.Height:0} to {page.Height:0}).");
            if (notice.Bottom > page.Top + 0.5)
                throw new InvalidOperationException($"The notice reaches {notice.Bottom:0} px down but the page starts at {page.Top:0}: it covers the page.");
            if (notice.Left < menu.Right - 0.5)
                throw new InvalidOperationException("The notice overlaps the menu bar.");
            if (notice.Right > captionButtonsLeft + 0.5)
                throw new InvalidOperationException("The notice overlaps the window buttons.");
            var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            var passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
            var close = Bounds(ShellNotice.Close);
            var closeX = (close.X + close.Width / 2) * scale;
            var closeY = (close.Y + close.Height / 2) * scale;
            if (passthrough.Length > 0 && !passthrough.Any(rect =>
                    closeX >= rect.X && closeX < rect.X + rect.Width && closeY >= rect.Y && closeY < rect.Y + rect.Height))
                throw new InvalidOperationException("The notice's close button is in the title bar's drag area, so a click would drag the window. "
                    + $"Close button centre ({closeX:0}, {closeY:0}) px; clickable regions: "
                    + string.Join("; ", passthrough.Select(rect => $"{rect.X},{rect.Y} {rect.Width}x{rect.Height}")));
            await CaptureSelfTestViewAsync("notice-error");
            // Closing gives its area back to the window drag, and leaves the menu clickable.
            var noticeCentreX = (notice.X + notice.Width / 2) * scale;
            var noticeCentreY = (notice.Y + notice.Height / 2) * scale;
            ShellNotice.IsOpen = false;
            await Task.Delay(400);
            passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
            bool Clickable(double x, double y) => passthrough.Any(rect =>
                x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height);
            if (Clickable(noticeCentreX, noticeCentreY))
                throw new InvalidOperationException("After the notice closed its area still blocks dragging the window.");
            if (!Clickable((menu.X + 20) * scale, (menu.Y + menu.Height / 2) * scale))
                throw new InvalidOperationException("The menu bar stopped being clickable after a notice came and went.");
            return $"Notice: floats in the title bar ({notice.Width:0} x {notice.Height:0}), page did not move, no overlap, close button clickable, area released on close.";
        }
        finally
        {
            ShellNotice.IsOpen = false;
            RootGrid.UpdateLayout();
        }
    }

    private string CheckShellReadability()
    {
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            var background = ObTheme.ShellBase(theme);
            if (Contrast(ObTheme.PageText(theme), background) < 4.5
                || Contrast(ObTheme.MutedText(theme), background) < 4.5)
                throw new InvalidOperationException("Shell text has insufficient contrast.");
            var dark = theme == ElementTheme.Dark;
            var project = new ProjectSummary { ThemeMode = dark ? "dark" : "light", ThemeIntensity = 100,
                ThemeColors = [dark ? "#FFFFFF" : "#000000"] };
            var gradient = ObChrome.SidebarBackground(project, theme);
            foreach (var stop in gradient.GradientStops)
            {
                var color = stop.Color;
                var overlay = dark ? 255 : 0;
                var worst = Windows.UI.Color.FromArgb(255,
                    (byte)(color.R * 0.93 + overlay * 0.07), (byte)(color.G * 0.93 + overlay * 0.07),
                    (byte)(color.B * 0.93 + overlay * 0.07));
                if (Contrast(ObTheme.SidebarTextSecondary(dark), worst) < 4.5)
                    throw new InvalidOperationException("Sidebar text has insufficient contrast on an extreme theme.");
            }
        }
        if (SidebarNavList.Parent is not ScrollViewer)
            throw new InvalidOperationException("Sidebar navigation cannot scroll.");
        if (TaskMenuBarItem.Items.OfType<MenuFlyoutItem>().Any(item => item.IsEnabled != (Session.SelectedTask is not null && Session.Project is not null)))
            throw new InvalidOperationException("Task menu availability does not match selection.");
        // Inside a project the nav takes the free height; it may only scroll if it fills that height.
        if (_activeProject is not null && SidebarNavScroll.ScrollableHeight > 0 && SidebarNavScroll.ActualHeight <= 260)
            throw new InvalidOperationException($"The sidebar nav scrolls inside a {SidebarNavScroll.ActualHeight:0} px box in a project, clipping its rows.");
        if (TryGetBoardPage(out var statusBoard)) statusBoard.CheckStatusLayout();
        TrackWindowPlacement();
        if (_normalWindowPlacement is not { } placement || placement.Width != AppWindow.Size.Width || placement.Height != AppWindow.Size.Height)
            throw new InvalidOperationException("Window placement was not tracked.");
        var previous = AppPreferences.SavedWindowPlacement;
        try
        {
            AppPreferences.SavedWindowPlacement = placement;
            if (AppPreferences.SavedWindowPlacement != placement)
                throw new InvalidOperationException("Window placement did not persist.");
        }
        finally { AppPreferences.SavedWindowPlacement = previous; }
        return "Shell: navigation scrolls; menu state and core text contrast passed, including extreme sidebar colors.";
    }

    private async Task<string> CheckSidebarPreferenceAsync()
    {
        if (RootGrid.ActualWidth < 700 && _sidebarVisible)
            throw new InvalidOperationException("The sidebar did not collapse for a narrow window.");
        if (!_sidebarVisible) ToggleSidebar();
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var name = "Smoke " + Guid.NewGuid().ToString("N");
        await Task.Run(() => StoreClient.CreateModule(_storePath, project.Id, name));
        await Task.Run(() => StoreClient.CreateLabel(_storePath, project.Id, name));
        async Task SetPreferenceAsync(bool value)
        {
            var dialog = new AppSettingsDialog(_storePath) { XamlRoot = Content.XamlRoot };
            var opened = new TaskCompletionSource();
            dialog.Opened += (_, _) => opened.TrySetResult();
            var showing = ShellDialogs.ShowAsync(dialog);
            if (await Task.WhenAny(opened.Task, Task.Delay(5000)) != opened.Task)
                throw new InvalidOperationException("Settings dialog did not open.");
            try
            {
                await Task.Delay(300);
                var toggle = Descendants((DependencyObject)dialog.Content).OfType<ToggleSwitch>()
                    .First(control => control.Name == "SidebarPlanningToggle");
                toggle.IsOn = value;
            }
            finally { dialog.Hide(); await showing; }
            await ReloadSidebarPinsAsync();
            await Task.Delay(300);
        }
        bool HasSection(string name) => Descendants(SidebarNavList).OfType<TextBlock>().Any(text => text.Text == name && text.Parent is Grid); // nav rows of the same name sit in a StackPanel
        await SetPreferenceAsync(false);
        if (AppPreferences.ShowSidebarModulesAndLabels || HasSection("Modules") || HasSection("Labels"))
            throw new InvalidOperationException("Sidebar preference did not hide modules and labels.");
        await SetPreferenceAsync(true);
        if (!AppPreferences.ShowSidebarModulesAndLabels || !HasSection("Modules") || !HasSection("Labels"))
            throw new InvalidOperationException("Sidebar preference did not restore modules and labels.");
        return "Settings: sidebar modules and labels can be hidden and restored.";
    }

    private async Task<string> CheckNewModuleCommandAsync()
    {
        OnMenuNewModuleClick(this, new RoutedEventArgs());
        TextBox? field = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(125);
            field = RootFrame.Content is DependencyObject root
                ? Descendants(root).OfType<TextBox>().FirstOrDefault(box => box.Name == "NewModuleBox") : null;
            if (field?.IsLoaded == true) break;
        }
        if (field?.IsLoaded != true || _activeTab != ProjectPageTab.Modules)
            throw new InvalidOperationException("New module command did not open the module entry field.");
        field.Text = "Unfinished module";
        OnMenuNewModuleClick(this, new RoutedEventArgs());
        if (field.Text != "Unfinished module" || !field.IsLoaded)
            throw new InvalidOperationException("New module command discarded the existing module name.");
        return "New module: command opened the entry field and preserved an existing draft.";
    }

    private static string CheckMarkdownPreview()
    {
        var host = new StackPanel();
        MarkdownPreview.Populate(host, "1. First\n  + Nested\n* [x] Done\n```rust\nlet value = 42;\n```");
        if (host.Children.Count != 4 || host.Children[0] is not TextBlock ordered
            || ordered.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().First().Text != "1. First"
            || host.Children[1] is not TextBlock nested || nested.Margin.Left <= 0
            || host.Children[2] is not StackPanel { Children: [CheckBox { IsChecked: true }, TextBlock check] }
            || check.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().First().Text != "Done")
            throw new InvalidOperationException("Markdown lists or checkboxes were not rendered correctly.");
        var fence = (Border)host.Children[3];
        var layout = (StackPanel)fence.Child;
        var code = (TextBlock)((StackPanel)((ScrollViewer)layout.Children[1]).Content).Children[0];
        if (string.Concat(code.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(run => run.Text)) != "let value = 42;"
            || !code.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Foreground is not null))
            throw new InvalidOperationException("Markdown code highlighting lost text or did not apply color.");
        MarkdownPreview.Populate(host, "#### A **bold** heading\n_italic_ and __bold__\nnormal_identifier");
        if (host.Children.Count != 3 || host.Children[0] is not TextBlock heading
            || !heading.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Text == "bold"
                && run.FontWeight == Microsoft.UI.Text.FontWeights.SemiBold)
            || host.Children[1] is not TextBlock styled
            || !styled.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Text == "italic"
                && run.FontStyle == Windows.UI.Text.FontStyle.Italic)
            || host.Children[2] is not TextBlock identifier
            || string.Concat(identifier.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(run => run.Text)) != "normal_identifier")
            throw new InvalidOperationException("Markdown headings or underscore emphasis were not rendered correctly.");
        var editor = new LiveMarkdownNotesControl { Text = "Notes" };
        var modeChanges = 0;
        editor.PreviewModeChanged += (_, _) => modeChanges++;
        editor.PreviewOnly = true;
        editor.PreviewOnly = false;
        if (editor.Text != "Notes" || modeChanges != 2)
            throw new InvalidOperationException("Markdown preview mode did not preserve text and notify its host.");
        var checklist = new LiveMarkdownNotesControl { Text = "- [ ] a\n- [ ] b" };
        var tickedBox = Descendants(checklist).OfType<CheckBox>().FirstOrDefault(box => box.IsChecked == false)
            ?? throw new InvalidOperationException("Checklist preview has no check boxes.");
        tickedBox.IsChecked = true; // raises Checked, the same event assistive technology and a click both reach
        if (checklist.Text.Replace("\r", "\n") != "- [x] a\n- [ ] b") // the editor stores line breaks as CR
            throw new InvalidOperationException($"Ticking a checklist box did not update the note (text is now '{checklist.Text}').");
        return "Markdown: lists, headings, emphasis, code highlighting, checklists, and preview mode passed.";
    }

    private async Task<string> CheckPanelAutosaveAsync()
    {
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        var otherTitle = "Another smoke task " + Guid.NewGuid().ToString("N");
        board = await Task.Run(() => StoreClient.CreateTask(_storePath, task.LaneId, otherTitle));
        var other = board.Tasks.Single(item => item.Title == otherTitle);
        task = board.Tasks.Single(item => item.Id == task.Id);
        Session.SetBoard(board);
        Session.SelectTask(task);
        TaskPanelPage? panel = null;
        TextBox? title = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            panel = TaskPanelFrame.Content as TaskPanelPage;
            title = panel is null ? null : Descendants(panel).OfType<TextBox>().FirstOrDefault(box => box.Name == "InspectorTitleBox");
            if (title?.Text == task.Title && panel!.IsLoaded) break;
        }
        if (panel is null || title?.Text != task.Title)
            throw new InvalidOperationException("Task panel did not load the selected task.");
        await Task.Delay(500);
        var previousWidth = _inspectorPreferredWidth;
        _inspectorPreferredWidth = 420;
        UpdateTaskPanelWidth();
        var resizedWidth = InspectorScrim.Visibility == Visibility.Visible ? TaskPanelHost.Width : TaskPanelColumn.Width.Value;
        if (!InspectorResizeHandle.IsTabStop || resizedWidth < 280 || resizedWidth > 420)
            throw new InvalidOperationException("Task panel resize handle or width constraints are incorrect.");
        var savedWidth = AppPreferences.InspectorWidth;
        try
        {
            AppPreferences.InspectorWidth = _inspectorPreferredWidth;
            if (AppPreferences.InspectorWidth != 420)
                throw new InvalidOperationException("Task panel width did not persist.");
        }
        finally
        {
            AppPreferences.InspectorWidth = savedWidth;
            _inspectorPreferredWidth = previousWidth;
            UpdateTaskPanelWidth();
        }
        await CaptureSelfTestViewAsync("task-panel");
        title.Text = "Panel autosave";
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            if (!Session.InspectorHasUnsavedChanges && Session.SelectedTask?.Title == "Panel autosave") break;
        }
        if (Session.InspectorHasUnsavedChanges || Session.SelectedTask?.Title != "Panel autosave")
            throw new InvalidOperationException("Task panel autosave did not complete.");
        task = Session.SelectedTask;
        title.Text = "Panel unsaved draft";
        var external = new SaveTaskRequest
        {
            Title = task.Title, Notes = "Panel external edit", Priority = task.Priority, Kind = task.Kind,
            ModuleId = task.ModuleId, DueDate = task.DueDate, LabelIds = task.LabelIds.ToList(), Expected = task,
        };
        await Task.Run(() => StoreClient.SaveTask(_storePath, project.Id, task.Id, external));
        var status = Descendants(panel).OfType<TextBlock>().First(element => element.Name == "PanelStatus");
        for (var attempt = 0; attempt < 80 && !status.Text.Contains("changed elsewhere"); attempt++)
            await Task.Delay(125);
        var reload = Descendants(panel).OfType<Button>().First(element => element.Name == "ReloadTaskButton");
        if (!status.Text.Contains("changed elsewhere") || title.Text != "Panel unsaved draft"
            || !Session.InspectorHasUnsavedChanges || reload.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Task panel did not retain the draft and offer reload after a conflict.");
        var refreshed = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var saved = refreshed.Tasks.Single(item => item.Id == task.Id);
        if (saved.Title != "Panel autosave" || saved.Notes != "Panel external edit")
            throw new InvalidOperationException("Task panel conflict overwrote the external update.");

        if (!TryGetBoardPage(out var boardPage) || boardPage is null)
            throw new InvalidOperationException("Board page was not available for the selection check.");
        if (boardPage.KeyboardAccelerators.Any(key => key.Key == VirtualKey.K && key.Modifiers == VirtualKeyModifiers.Control)
            || boardPage.KeyboardAccelerators.Any(key => (key.Key == VirtualKey.Left || key.Key == VirtualKey.Right)
                && key.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu))
            || !boardPage.KeyboardAccelerators.Any(key => key.Key == VirtualKey.J
                && key.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift)))
            throw new InvalidOperationException("Board shortcuts conflict with shell navigation.");
        await NudgeSelectedTaskLaneAsync(1);
        await MarkSelectedTaskDoneAsync();
        await ArchiveSelectedTaskAsync();
        var afterActions = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var retained = afterActions.Tasks.Single(item => item.Id == task.Id);
        if (retained.LaneId != saved.LaneId || retained.Notes != saved.Notes)
            throw new InvalidOperationException("A task action modified a work item with an unsaved draft.");
        boardPage.SelectTask(other);
        await Task.Delay(300);
        if (Session.SelectedTask?.Id != task.Id || boardPage.SelectedTaskId != task.Id
            || title.Text != "Panel unsaved draft")
            throw new InvalidOperationException("Switching tasks did not preserve the draft and board selection.");
        Session.SelectTask(null);
        await Task.Delay(300);
        if (Session.SelectedTask?.Id != task.Id || title.Text != "Panel unsaved draft"
            || TaskPanelHost.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Closing the selection lost the conflicted task panel draft.");
        var close = Descendants(panel).OfType<Button>().First(element => element.Name == "CloseButton");
        var closePeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(close);
        (closePeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Task panel close button cannot be invoked.")).Invoke();
        await Task.Delay(500);
        if (Session.SelectedTask?.Id != task.Id || title.Text != "Panel unsaved draft"
            || !Session.InspectorHasUnsavedChanges)
            throw new InvalidOperationException("Closing the task panel lost its conflicted draft.");

        async Task RespondToReloadAsync(string response)
        {
            var reloadPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(reload);
            (reloadPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Reload button cannot be invoked.")).Invoke();
            Button? choice = null;
            for (var attempt = 0; attempt < 40 && choice is null; attempt++)
            {
                await Task.Delay(125);
                choice = ShellDialogs.OpenDialog is { } confirmation
                    ? Descendants(confirmation).OfType<Button>().FirstOrDefault(button => button.Content as string == response)
                    : null;
            }
            if (choice is null) throw new InvalidOperationException($"Reload confirmation button '{response}' was not found.");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(choice);
            (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Reload confirmation cannot be invoked.")).Invoke();
        }

        await RespondToReloadAsync("Cancel");
        await Task.Delay(300);
        if (title.Text != "Panel unsaved draft" || !Session.InspectorHasUnsavedChanges)
            throw new InvalidOperationException("Cancelling reload lost the task panel draft.");
        await RespondToReloadAsync("Discard and reload");
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            if (!Session.InspectorHasUnsavedChanges && title.Text == "Panel autosave"
                && Session.SelectedTask?.Notes == "Panel external edit") break;
        }
        if (Session.InspectorHasUnsavedChanges || title.Text != "Panel autosave"
            || Session.SelectedTask?.Notes != "Panel external edit" || reload.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException($"Reload did not restore the externally saved task: dirty={Session.InspectorHasUnsavedChanges}, title='{title.Text}', notes='{Session.SelectedTask?.Notes}', reload={reload.Visibility}.");
        return "Task panel: autosave and conflict protection passed; cancel retained the draft and confirmed reload restored the external update.";
    }

    private async Task<string> CheckEditConflictAsync()
    {
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        var context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, project.Id));
        var dialog = new NewTaskDialog(_storePath, project.Id, board, context, task) { XamlRoot = Content.XamlRoot };
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var showing = ShellDialogs.ShowAsync(dialog);
        if (await Task.WhenAny(opened.Task, Task.Delay(5000)) != opened.Task)
            throw new InvalidOperationException("Edit task dialog did not open.");
        try
        {
            await Task.Delay(300);
            var elements = Descendants((DependencyObject)dialog.Content).OfType<FrameworkElement>().ToList();
            var title = elements.OfType<TextBox>().First(box => box.PlaceholderText == "What needs doing?");
            title.Text = "Local unsaved edit";
            var external = new SaveTaskRequest
            {
                Title = task.Title, Notes = "External edit", Priority = task.Priority, Kind = task.Kind,
                ModuleId = task.ModuleId, DueDate = task.DueDate, LabelIds = task.LabelIds.ToList(), Expected = task,
            };
            await Task.Run(() => StoreClient.SaveTask(_storePath, project.Id, task.Id, external));
            var save = Descendants(dialog).OfType<Button>().First(button => button.Content as string == "Save");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(save);
            var invoke = peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Edit task Save button cannot be invoked.");
            invoke.Invoke();
            for (var attempt = 0; attempt < 40 && !elements.OfType<InfoBar>().Any(info => info.IsOpen); attempt++)
                await Task.Delay(125);
            if (showing.IsCompleted || title.Text != "Local unsaved edit"
                || !elements.OfType<InfoBar>().Any(info => info.IsOpen && info.Message.Contains("changed elsewhere")))
                throw new InvalidOperationException("The edit conflict did not preserve the draft and show an error.");
            var refreshed = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var saved = refreshed.Tasks.Single(item => item.Id == task.Id);
            if (saved.Title != task.Title || saved.Notes != "External edit")
                throw new InvalidOperationException("The edit conflict overwrote external changes.");
            return "Edit task: external-change conflict preserved both the saved update and the unsaved draft.";
        }
        finally
        {
            if (!showing.IsCompleted) dialog.Hide();
            await showing;
        }
    }

    private async Task<string> CheckNotesSwapAsync()
    {
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        Session.SetBoard(board);
        Session.SelectTask(task);
        TaskPanelPage? panel = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            panel = TaskPanelFrame.Content as TaskPanelPage;
            if (panel is not null && panel.IsLoaded && Descendants(panel).OfType<TextBox>().Any(box => box.Name == "InspectorTitleBox")) break;
        }
        var notes = panel is null ? null : Descendants(panel).OfType<LiveMarkdownNotesControl>().FirstOrDefault()
            ?? throw new InvalidOperationException("Task panel notes control not found.");
        var other = Descendants(panel!).OfType<TextBox>().First(box => box.Name == "InspectorTitleBox");
        notes!.Text = "Notes **preview** check";
        await Task.Delay(300);
        if (notes.EditorBox.Visibility != Visibility.Collapsed || notes.PreviewBox.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Unfocused notes did not show only the formatted preview.");
        notes.PreviewBox.Focus(FocusState.Keyboard); // Tab into the preview
        await Task.Delay(300);
        if (notes.EditorBox.Visibility != Visibility.Visible || notes.PreviewBox.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Tabbing into the preview did not open the editor.");
        other.Focus(FocusState.Programmatic);
        await Task.Delay(400);
        if (notes.EditorBox.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Leaving the editor did not return to the preview.");
        if (!notes.HandlePreviewKey(Windows.System.VirtualKey.Enter) || notes.EditorBox.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Enter on the preview did not open the editor.");
        other.Focus(FocusState.Programmatic);
        await Task.Delay(400);
        if (!notes.HandlePreviewKey(Windows.System.VirtualKey.Space) || notes.EditorBox.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Space on the preview did not open the editor.");
        var text = "Swapped notes " + Guid.NewGuid().ToString("N");
        notes.EditorBox.Text = text;
        string? saved = null;
        for (var attempt = 0; attempt < 60 && saved != text; attempt++)
        {
            await Task.Delay(150);
            var reloaded = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            saved = reloaded.Tasks.FirstOrDefault(item => item.Id == task.Id)?.Notes;
        }
        if (saved != text)
            throw new InvalidOperationException("Notes edited after the preview/editor swap were not autosaved.");
        return "Notes: preview when unfocused; Tab, Enter and Space open the editor; leaving returns to preview; autosave still works.";
    }

    private string CheckTitleBarRegions()
    {
        var scale = RootGrid.XamlRoot.RasterizationScale;
        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        var passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
        bool InPassthrough(double x, double y) => passthrough.Any(rect =>
            x * scale >= rect.X && x * scale < rect.X + rect.Width && y * scale >= rect.Y && y * scale < rect.Y + rect.Height);
        var menuBounds = ShellMenuBar.TransformToVisual(RootGrid).TransformBounds(
            new Windows.Foundation.Rect(0, 0, ShellMenuBar.ActualWidth, ShellMenuBar.ActualHeight));
        var detail = $"{passthrough.Length} passthrough rect(s)";
        if (passthrough.Length == 0)
            return "Title bar: WinUI reported no passthrough regions through InputNonClientPointerSource, so menu clickability and drag area could not be verified automatically.";
        if (!InPassthrough(menuBounds.X + 20, menuBounds.Y + menuBounds.Height / 2))
            throw new InvalidOperationException($"Menu bar is not a passthrough region ({detail}).");
        var emptyX = Math.Min(RootGrid.ActualWidth - 200, menuBounds.Right + 160);
        if (InPassthrough(emptyX, 10))
            throw new InvalidOperationException($"Empty title-bar space is not a drag region ({detail}).");
        return $"Title bar: menu bar is a passthrough region and empty title-bar space stays draggable ({detail}).";
    }

    private async Task<string> CheckNewTaskDialogAsync()
    {
        var project = _activeProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, project.Id));
        var dialog = new NewTaskDialog(_storePath, project.Id, board, context) { XamlRoot = Content.XamlRoot };
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var showing = ShellDialogs.ShowAsync(dialog);
        if (await Task.WhenAny(opened.Task, Task.Delay(5000)) != opened.Task)
            throw new InvalidOperationException("New task dialog did not open.");
        try
        {
            await Task.Delay(300);
            await CaptureSelfTestViewAsync("new-task", (UIElement)dialog.Content);
            if (dialog.Content is not FrameworkElement host || host.ActualWidth <= 0)
                throw new InvalidOperationException("New task dialog content has no width.");
            if (host.ActualWidth > dialog.XamlRoot.Size.Width)
                throw new InvalidOperationException("New task content is wider than the window.");
            var elements = Descendants(host).OfType<FrameworkElement>().ToList();
            var close = elements.OfType<Button>().FirstOrDefault(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Close dialog");
            if (close is null || !InsideHorizontalBounds(close, host))
                throw new InvalidOperationException("New task close button is missing or clipped.");
            var pickers = ((NewTaskDialog)dialog).PickerButtons.ToList();
            if (!ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), elements.OfType<TextBox>().FirstOrDefault(box => box.PlaceholderText == "What needs doing?")))
                throw new InvalidOperationException("New task title field does not have focus on open.");
            if (((NewTaskDialog)dialog).BodyScroll is { ScrollableHeight: > 1 } unfocusedBody)
                throw new InvalidOperationException($"New task dialog needs scrolling while unfocused at {dialog.XamlRoot.Size.Width:F0}x{dialog.XamlRoot.Size.Height:F0} (overflow {unfocusedBody.ScrollableHeight:F0}px).");
            if (((NewTaskDialog)dialog).Notes.EditorBox.ActualHeight < 70)
                throw new InvalidOperationException("New task notes box is shorter than about three lines.");
            if (((NewTaskDialog)dialog).Notes.ToolbarVisible)
                throw new InvalidOperationException("Markdown toolbar is visible before the notes have focus.");
            ((NewTaskDialog)dialog).Notes.EditorBox.Focus(FocusState.Programmatic);
            await Task.Delay(300);
            elements = Descendants(host).OfType<FrameworkElement>().ToList(); // toolbar buttons are only realized once shown
            if (!((NewTaskDialog)dialog).Notes.ToolbarVisible)
                throw new InvalidOperationException("Markdown toolbar did not appear when the notes got focus.");
            var toolbarScroll = elements.OfType<ScrollViewer>().First(item => item.Name == "MarkdownToolbarScroll");
            var toolbarMore = elements.OfType<Button>().First(item => item.Name == "MarkdownToolbarMore");
            if (!InsideHorizontalBounds(toolbarScroll, host)
                || (toolbarScroll.ScrollableWidth > 1 && !InsideHorizontalBounds(toolbarMore, host)))
                throw new InvalidOperationException($"Markdown toolbar is clipped: host={host.ActualWidth}, toolbar={toolbarScroll.ActualWidth}, extent={toolbarScroll.ExtentWidth}, viewport={toolbarScroll.ViewportWidth}, more={toolbarMore.Visibility}.");
            if (pickers.Count != 6)
                throw new InvalidOperationException($"Expected six task property dropdowns, found {pickers.Count}.");
            var titleField = elements.OfType<TextBox>().FirstOrDefault(box => box.PlaceholderText == "What needs doing?");
            var surface = ObTheme.DialogSurface(dialog.RequestedTheme);
            if (titleField?.Foreground is not SolidColorBrush textBrush || Contrast(textBrush.Color, surface) < 4.5)
                throw new InvalidOperationException("New task title field has insufficient contrast.");
            foreach (var picker in pickers)
            {
                if (picker.ActualWidth < 40 || !InsideHorizontalBounds(picker, host))
                    throw new InvalidOperationException("A task property dropdown is missing or clipped.");
            }
            var notes = elements.OfType<TextBox>().First(box => box.AcceptsReturn);
            var calendar = ((NewTaskDialog)dialog).DueCalendar;
            var primary = Descendants(dialog).OfType<Button>().FirstOrDefault(button => button.Content as string == "Create")
                ?? throw new InvalidOperationException("New task Create button was not found.");
            if (primary.Background is SolidColorBrush primaryFill && primaryFill.Color.A == 255
                && Descendants(primary).OfType<TextBlock>().FirstOrDefault(label => label.Foreground is SolidColorBrush)?.Foreground is SolidColorBrush primaryInk
                && Contrast(primaryInk.Color, primaryFill.Color) < 4.5)
                throw new InvalidOperationException("New task Create button has insufficient text contrast.");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(primary);
            var invoke = peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("New task Create button cannot be invoked.");
            var title = "UI smoke " + Guid.NewGuid().ToString("N");
            titleField.Text = title;
            notes.Text = "Smoke test notes";
            notes.Select(0, 5);
            var boldButton = elements.OfType<Button>().First(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Bold (Ctrl+B)");
            var boldPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(boldButton);
            (boldPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Markdown bold button cannot be invoked.")).Invoke();
            if (notes.Text != "**Smoke** test notes" || notes.SelectedText != "Smoke")
                throw new InvalidOperationException("Markdown toolbar did not format the selected text.");
            notes.Undo();
            if (notes.Text != "Smoke test notes")
                throw new InvalidOperationException("Markdown toolbar formatting could not be undone.");
            notes.Text = "First\nSecond";
            notes.Select(0, notes.Text.Length);
            var listButton = elements.OfType<Button>().First(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Numbered list");
            var listPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(listButton);
            (listPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Markdown numbered-list button cannot be invoked.")).Invoke();
            if (notes.Text.Replace("\r\n", "\n").Replace('\r', '\n') != "1. First\n2. Second")
                throw new InvalidOperationException($"Markdown toolbar did not format multiple selected lines: {notes.Text.Replace("\r", "<CR>").Replace("\n", "<LF>")}");
            notes.Undo();
            if (notes.Text.Replace("\r\n", "\n").Replace('\r', '\n') != "First\nSecond")
                throw new InvalidOperationException("Markdown list formatting could not be undone.");
            notes.Text = "Smoke test notes";
            titleField.Text = string.Empty;
            invoke.Invoke();
            await Task.Delay(200);
            if (showing.IsCompleted || string.IsNullOrEmpty(titleField.Description?.ToString()))
                throw new InvalidOperationException("An empty title was not rejected in the dialog.");
            titleField.Text = title;
            var afterInvalid = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            if (afterInvalid.Tasks.Count != board.Tasks.Count)
                throw new InvalidOperationException("Invalid task submission changed the store.");
            calendar.SelectedDates.Add(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero));
            ((NewTaskDialog)dialog).PriorityPicker.Select("high");
            ((NewTaskDialog)dialog).TypePicker.Select("bug");
            ((NewTaskDialog)dialog).SubmitFromTitle(); // what Enter in the title field runs
            if (await Task.WhenAny(showing, Task.Delay(5000)) != showing || await showing != ContentDialogResult.Primary)
                throw new InvalidOperationException("New task did not complete after a valid submission.");
            var savedBoard = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var saved = savedBoard.Tasks.SingleOrDefault(task => task.Id == dialog.SavedTask?.Id);
            if (saved is null || saved.Title != title || saved.Notes != "Smoke test notes"
                || saved.DueDate != "2026-12-05" || saved.Priority != "high" || saved.Kind != "bug")
                throw new InvalidOperationException("New task fields were not saved correctly.");
            return $"New task ({dialog.RequestedTheme}, window {dialog.XamlRoot.Size.Width:F0}px): close button and {pickers.Count} property dropdowns fit; title focus, text contrast, title validation, calendar due date, and Enter-in-title creation passed.";
        }
        finally
        {
            if (!showing.IsCompleted) dialog.Hide();
            await showing;
        }
    }

    private static double Contrast(Windows.UI.Color foreground, Windows.UI.Color background)
    {
        var alpha = foreground.A / 255.0;
        static double Linear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        static double Luminance(double r, double g, double b) => 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        var back = Luminance(background.R / 255.0, background.G / 255.0, background.B / 255.0);
        var front = Luminance((foreground.R * alpha + background.R * (1 - alpha)) / 255.0,
            (foreground.G * alpha + background.G * (1 - alpha)) / 255.0,
            (foreground.B * alpha + background.B * (1 - alpha)) / 255.0);
        return (Math.Max(front, back) + 0.05) / (Math.Min(front, back) + 0.05);
    }

    private static bool InsideHorizontalBounds(FrameworkElement element, FrameworkElement host)
    {
        if (element.ActualWidth <= 0 || element.Visibility != Visibility.Visible) return false;
        var point = element.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(0, 0));
        return point.X >= -1 && point.X + element.ActualWidth <= host.ActualWidth + 1;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private async void OnCreateProjectClick(object sender, RoutedEventArgs e) => await CreateProjectAsync();

    private async void OnNewProjectKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await CreateProjectAsync();
            e.Handled = true;
        }
    }

    private async void OnGlobalNewTaskRequested() => await ShowNewTaskDialogAsync();

    public async Task ShowTaskEditorAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath) || Session.SelectedTask is not { } task
            || !CanLeaveDirtyInspector())
        {
            return;
        }

        try
        {
            var board = Session.Board ?? await Task.Run(() =>
                StoreClient.LoadBoard(_storePath, _activeProject.Id));
            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_storePath, _activeProject.Id));
            var taskId = task.Id;
            Session.SelectTask(null);
            var dialog = new NewTaskDialog(_storePath, _activeProject.Id, board, context, task)
            {
                XamlRoot = Content.XamlRoot,
            };
            await ShellDialogs.ShowAsync(dialog);
            if (dialog.SavedTask is not { } saved)
            {
                var restore = board.Tasks.FirstOrDefault(t => t.Id == taskId);
                if (restore is not null)
                {
                    Session.SelectTask(restore);
                }

                return;
            }

            var snapshot = await Task.Run(() => StoreClient.LoadBoard(_storePath, _activeProject.Id));
            Session.SetBoard(snapshot);
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == saved.Id) ?? saved;
            Session.SelectTask(updated);
        }
        catch
        {
            // Best-effort.
        }
    }

    public async Task ShowNewTaskDialogAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        if (_activeTab != ProjectPageTab.Board)
        {
            SwitchTab(ProjectPageTab.Board);
        }

        try
        {
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, _activeProject.Id));
            if (board.Lanes.Count == 0)
            {
                return;
            }

            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_storePath, _activeProject.Id));
            NewTaskDialog dialog;
            do
            {
                dialog = new NewTaskDialog(_storePath, _activeProject.Id, board, context)
                {
                    XamlRoot = Content.XamlRoot,
                };
                await ShellDialogs.ShowAsync(dialog);
                if (dialog.SavedTask is null)
                {
                    return;
                }

                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, _activeProject.Id));
                Session.SetBoard(board);
            }
            while (dialog.CreateMore);

            Session.SelectTask(board.Tasks.FirstOrDefault(t => t.Id == dialog.SavedTask.Id) ?? dialog.SavedTask);
        }
        catch (Exception error)
        {
            try
            {
                var log = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-win-crash.log");
                global::System.IO.File.AppendAllText(log, $"{DateTimeOffset.Now:u} ShowNewTaskDialog: {error}\n\n");
            }
            catch
            {
                // Best-effort only.
            }
            ShowShellError("Could not create work item", error.Message);
        }
    }

    private async Task CreateProjectAsync()
    {
        var name = NewProjectBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }

        CreateProjectButton.IsEnabled = false;
        try
        {
            var createdList = (await Task.Run(() => StoreClient.CreateProject(_storePath, name))).ToList();
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                _projects = createdList;
                NewProjectBox.Text = string.Empty;
                HideSpaceComposer();
                var created = _projects.FirstOrDefault(project =>
                    project.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? _projects.LastOrDefault();
                if (created is not null)
                {
                    OpenProject(created);
                }
                else
                {
                    RefreshSidebarProjects();
                    RebuildSpaceDots();
                }
            });
        }
        finally
        {
            CreateProjectButton.IsEnabled = true;
        }
    }

    private async void OnPaletteShortcutClick(object sender, RoutedEventArgs e) =>
        await ShowPaletteAsync();

    private async void OnAllSpacesClick(object sender, RoutedEventArgs e) =>
        await ShowProjectPickerAsync();

    private async void OnManageSpacesClick(object sender, RoutedEventArgs e) =>
        await ShowManageProjectsAsync();

    public async Task ShowPaletteAsync()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            try
            {
                _storePath = StoreClient.DefaultStorePath();
            }
            catch
            {
                return;
            }
        }

        var onBoard = _activeProject is not null;
        var dialog = new CommandPaletteDialog(_storePath, onBoard, Session.SelectedTask is not null) { XamlRoot = Content.XamlRoot };
        var result = await ShellDialogs.ShowAsync(dialog);
        if (result != ContentDialogResult.Primary || dialog.Selection is null)
        {
            return;
        }

        await RoutePaletteSelectionAsync(dialog.Selection, onBoard);
    }

    private async Task RoutePaletteSelectionAsync(PaletteSelection selection, bool onBoard)
    {
        switch (selection)
        {
            case PaletteSelection.Command command:
                if (await TryRunShellPaletteCommandAsync(command.Id))
                {
                }
                else if (command.Id is "project-picker")
                {
                    await ShowProjectPickerAsync();
                }
                else if (command.Id is "settings")
                {
                    await ShowSettingsAsync();
                }
                else if (command.Id is "manage-projects")
                {
                    await ShowManageProjectsAsync();
                }
                else if (command.Id is "frame")
                {
                    TogglePageFrame();
                    SyncPageFrameMenuLabel();
                }
                else if (onBoard)
                {
                    if (command.Id is "new-task")
                    {
                        await ShowNewTaskDialogAsync();
                    }
                    else if (command.Id is "theme")
                    {
                        await OpenThemeEditorAsync();
                    }
                    else if (command.Id is "project-settings")
                    {
                        await OpenProjectSettingsAsync();
                    }
                    else if (command.Id is "change-icon")
                    {
                        await OpenChangeIconAsync();
                    }
                    else if (command.Id is "rename-project")
                    {
                        await BeginRenameProjectAsync();
                    }
                    else if (command.Id is "export-project")
                    {
                        await ExportActiveProjectAsync();
                    }
                    else
                    {
                        if (_activeTab != ProjectPageTab.Board)
                        {
                            SwitchTab(ProjectPageTab.Board);
                        }

                        if (TryGetBoardPage(out var boardPage))
                        {
                            await boardPage.RunPaletteCommandAsync(command.Id);
                        }
                    }
                }
                else
                {
                    await RunHomePaletteCommandAsync(command.Id);
                }

                break;
            case PaletteSelection.Search search:
                var projects = await Task.Run(() => StoreClient.LoadProjects(_storePath));
                var project = projects.FirstOrDefault(project => project.Id == search.ProjectId);
                if (project is null)
                {
                    return;
                }

                OpenProject(project, search.TaskId);
                break;
            case PaletteSelection.Module module:
                var moduleProjects = await Task.Run(() => StoreClient.LoadProjects(_storePath));
                var moduleProject = moduleProjects.FirstOrDefault(item => item.Id == module.ProjectId);
                if (moduleProject is not null)
                {
                    OpenProject(moduleProject);
                    FocusBoardWithModule(module.ModuleId);
                }
                break;
        }
    }

    /// <summary>Palette commands that call the same actions as the menus; false when the id is not one of them.</summary>
    private async Task<bool> TryRunShellPaletteCommandAsync(string id)
    {
        switch (id)
        {
            case "sidebar": ToggleSidebar(); break;
            case "new-module": OnMenuNewModuleClick(this, new RoutedEventArgs()); break;
            case "archive-project": OnMenuArchiveProjectClick(this, new RoutedEventArgs()); break;
            case "tab-overview": SwitchTab(ProjectPageTab.Overview); break;
            case "tab-board": SwitchTab(ProjectPageTab.Board); break;
            case "tab-modules": SwitchTab(ProjectPageTab.Modules); break;
            case "tab-labels": SwitchTab(ProjectPageTab.Labels); break;
            case "layout-kanban":
            case "layout-list":
                SwitchTab(ProjectPageTab.Board);
                Session.SetBoardDisplay(id == "layout-list", Session.BoardFilter);
                break;
            case "task-done": await MarkSelectedTaskDoneAsync(); break;
            case "task-rename":
                // The dialog is closing; focus the title once the panel has settled.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusSelectedTaskTitle);
                break;
            case "task-pin":
                if (Session.SelectedTask is { } task && TryGetBoardPage(out var board))
                {
                    await board.TogglePinAsync(task);
                }

                break;
            case "task-next-lane": await NudgeSelectedTaskLaneAsync(1); break;
            case "task-prev-lane": await NudgeSelectedTaskLaneAsync(-1); break;
            case "task-archive": await ArchiveSelectedTaskAsync(); break;
            case "task-delete": await DeleteSelectedTaskAsync(); break;
            default: return false;
        }

        return true;
    }

    private async Task RunHomePaletteCommandAsync(string id)
    {
        if (id == "project-picker")
        {
            await ShowProjectPickerAsync();
            return;
        }

        if (RootFrame.Content is MainPage home)
        {
            await home.RunPaletteCommandAsync(id);
        }
    }

    public async Task ShowProjectPickerAsync()
    {
        await ReloadProjectsAsync();
        if (_projects.Count == 0)
        {
            return;
        }

        var dialog = new ProjectPickerDialog(_projects) { XamlRoot = Content.XamlRoot };
        var result = await ShellDialogs.ShowAsync(dialog);
        if (result == ContentDialogResult.Primary && dialog.PickedProject is { } project)
        {
            OpenProject(project);
        }
    }

    public async Task ShowManageProjectsAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }

        var dialog = new ManageProjectsDialog(_storePath) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        var activeId = _activeProject?.Id;
        await ReloadProjectsAsync();
        if (activeId is not null && _projects.All(project => project.Id != activeId))
        {
            ShowHome();
        }
    }

    public async Task ShowSettingsAsync()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            try
            {
                _storePath = StoreClient.DefaultStorePath();
            }
            catch
            {
                return;
            }
        }

        var dialog = new AppSettingsDialog(_storePath) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
    }

    private bool TryGetBoardPage(out BoardPage page)
    {
        page = null!;
        if (RootFrame.Content is not ProjectPage projectPage)
        {
            return false;
        }

        if (!projectPage.TryGetBoardPage(out var boardPage) || boardPage is null)
        {
            return false;
        }

        page = boardPage;
        return true;
    }

    private void EnsureStorePath()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }
    }

    public async Task ExportAllDataAsync()
    {
        EnsureStorePath();
        var json = await Task.Run(() => StoreClient.ExportJson(_storePath));
        var path = await DataTransferHelper.ExportJsonAsync(this, json);
        if (path is not null)
        {
            ShowShellNotice("Export saved", path);
        }
    }

    public async Task ImportDataAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        EnsureStorePath();
        var json = await DataTransferHelper.PickImportJsonAsync(this);
        if (json is null)
        {
            return;
        }

        await ImportPickedJsonAsync(json);
    }

    private async Task ImportPickedJsonAsync(string json)
    {
        var modeDialog = new ImportJsonDialog { XamlRoot = Content.XamlRoot };
        if (await ShellDialogs.ShowAsync(modeDialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var mode = modeDialog.Mode;
        if (mode == "replace")
        {
            var confirm = DialogChrome.Confirm(
                "Replace all data?",
                "Every project and task in this store will be deleted before import. This cannot be undone.",
                "Replace everything",
                destructive: true);
            confirm.XamlRoot = Content.XamlRoot;
            if (await ShellDialogs.ShowAsync(confirm) != ContentDialogResult.Primary)
            {
                return;
            }
        }

        if (!CanLeaveDirtyInspector()) return;
        var summary = await Task.Run(() => StoreClient.ImportJson(_storePath, json, mode));
        await ReloadProjectsAsync();
        ShowHome();
        ShowShellNotice("Import complete", $"Imported {summary.Projects} project(s), {summary.Tasks} work item(s).");
    }

    public async Task ExportActiveProjectAsync()
    {
        if (_activeProject is null)
        {
            return;
        }

        EnsureStorePath();
        var json = await Task.Run(() => StoreClient.ExportProjectJson(_storePath, _activeProject.Id));
        var path = await DataTransferHelper.ExportJsonAsync(this, json);
        if (path is not null)
        {
            ShowShellNotice("Project export saved", path);
        }
    }

    public async Task ArchiveActiveProjectAsync()
    {
        if (_activeProject is null || !CanLeaveDirtyInspector())
        {
            return;
        }

        EnsureStorePath();
        var id = _activeProject.Id;
        await Task.Run(() => StoreClient.SetProjectArchived(_storePath, id, true));
        await ReloadProjectsAsync();
        ShowHome();
    }

    public async Task DeleteActiveProjectAsync()
    {
        if (_activeProject is null || !CanLeaveDirtyInspector())
        {
            return;
        }

        var dialog = DialogChrome.Confirm(
            "Delete project",
            $"Delete “{_activeProject.Name}” and all of its work items? This cannot be undone.",
            "Delete",
            destructive: true);
        dialog.XamlRoot = Content.XamlRoot;
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        EnsureStorePath();
        await Task.Run(() => StoreClient.DeleteProject(_storePath, _activeProject.Id));
        await ReloadProjectsAsync();
        ShowHome();
    }

    public async Task ShowArchivedTasksForActiveProjectAsync()
    {
        if (_activeProject is null)
        {
            return;
        }

        EnsureStorePath();
        var projectId = _activeProject.Id;
        var dialog = new ArchivedTasksDialog(_storePath, projectId, _activeProject.Key)
        {
            XamlRoot = Content.XamlRoot,
        };
        if (await ShellDialogs.ShowAsync(dialog) == ContentDialogResult.Primary && dialog.RestoredTaskId is { } taskId)
        {
            try
            {
                var snapshot = await Task.Run(() => StoreClient.RestoreTask(_storePath, projectId, taskId));
                if (_activeProject?.Id == projectId) Session.SetBoard(snapshot);
            }
            catch (Exception error)
            {
                ShowShellError("Could not restore work item", error.Message);
            }
        }
    }

    private void OnMenuNewTaskClick(object sender, RoutedEventArgs e) => App.RequestNewTask();

    private void OnMenuNewProjectClick(object sender, RoutedEventArgs e) => FocusNewProjectComposer();

    private async void OnMenuImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ImportDataAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportAllDataAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuSettingsClick(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async void OnMenuChangeIconClick(object sender, RoutedEventArgs e) => await OpenChangeIconAsync();

    private async void OnMenuRenameProjectClick(object sender, RoutedEventArgs e) => await BeginRenameProjectAsync();

    private async void OnMenuProjectSettingsClick(object sender, RoutedEventArgs e) => await OpenProjectSettingsAsync();

    public async Task OpenChangeIconAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var picker = new IconPickerDialog { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(picker);
        if (picker.PickedIcon is not { } icon)
        {
            return;
        }

        var request = ProjectUpdateRequest(_activeProject, icon: icon);
        var projects = await Task.Run(() => StoreClient.UpdateProject(_storePath, request));
        _activeProject = projects.FirstOrDefault(project => project.Id == request.ProjectId) ?? _activeProject;
        await ReloadProjectsAsync();
        ApplyProjectTheme(_activeProject);
        RebuildSidebarNav();
    }

    public async Task BeginRenameProjectAsync()
    {
        if (_activeProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var box = new TextBox
        {
            Text = _activeProject.Name,
            Header = "Project name",
        };
        DialogChrome.StyleField(box);
        var dialog = new ContentDialog
        {
            Title = "Rename project",
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = Content.XamlRoot,
            Content = DialogChrome.Panel(DialogChrome.EnsureLabeled(box)),
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var name = box.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        var request = ProjectUpdateRequest(_activeProject, name: name);
        var projects = await Task.Run(() => StoreClient.UpdateProject(_storePath, request));
        _activeProject = projects.FirstOrDefault(project => project.Id == request.ProjectId) ?? _activeProject;
        Title = $"{_activeProject.Name} — OpenBoard";
        await ReloadProjectsAsync();
        RebuildSidebarNav();
    }

    private static UpdateProjectThemeRequest ProjectUpdateRequest(
        ProjectSummary project,
        string? name = null,
        string? icon = null) =>
        new()
        {
            ProjectId = project.Id,
            Name = name ?? project.Name,
            Key = project.Key,
            Icon = icon ?? project.Icon,
            Notes = project.Notes,
            ThemeColors = project.ThemeColors,
            ThemeIntensity = project.ThemeIntensity,
            ThemeGrain = project.ThemeGrain,
            ThemeMode = project.ThemeMode,
        };

    private async void OnMenuEditThemeClick(object sender, RoutedEventArgs e) => await OpenThemeEditorAsync();

    private void OnMenuNewModuleClick(object sender, RoutedEventArgs e)
    {
        if (_activeProject is null) return;
        if (_activeTab != ProjectPageTab.Modules) SwitchTab(ProjectPageTab.Modules);
        if (RootFrame.Content is ProjectPage projectPage) projectPage.FocusNewModule();
    }

    private async void OnMenuExportProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuArchivedTasksClick(object sender, RoutedEventArgs e) =>
        await ShowArchivedTasksForActiveProjectAsync();

    private async void OnMenuManageProjectsClick(object sender, RoutedEventArgs e) => await ShowManageProjectsAsync();

    private async void OnMenuArchiveProjectClick(object sender, RoutedEventArgs e)
    {
        if (_activeProject is null)
        {
            return;
        }

        var dialog = DialogChrome.Confirm(
            "Archive project",
            $"Archive “{_activeProject.Name}”? You can restore it from Manage projects.",
            "Archive");
        dialog.XamlRoot = Content.XamlRoot;
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            await ArchiveActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuDeleteProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await DeleteActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuSearchClick(object sender, RoutedEventArgs e) => await ShowPaletteAsync();

    private void OnMenuHomeClick(object sender, RoutedEventArgs e) => ShowHome();

    private void OnMenuOverviewClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Overview);

    private void OnMenuBoardClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Board);

    private void OnMenuModulesClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Modules);

    private void OnMenuLabelsClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Labels);

    private void OnMenuNextProjectClick(object sender, RoutedEventArgs e) => CycleProject(1);

    private void OnMenuPrevProjectClick(object sender, RoutedEventArgs e) => CycleProject(-1);

    private void OnMenuToggleSidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void OnMenuTogglePageFrameClick(object sender, RoutedEventArgs e)
    {
        TogglePageFrame();
        SyncPageFrameMenuLabel();
    }

    public void SyncPageFrameMenuLabel()
    {
        if (MenuTogglePageFrameItem is not null)
        {
            MenuTogglePageFrameItem.Text = AppPreferences.ShowsPageFrame
                ? "Hide page frame"
                : "Show page frame";
        }
    }

    private void OnMenuTaskOpenClick(object sender, RoutedEventArgs e) => _ = ShowTaskEditorAsync();

    private void OnMenuTaskRenameClick(object sender, RoutedEventArgs e) => FocusSelectedTaskTitle();

    internal void FocusSelectedTaskTitle()
    {
        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.FocusTitleField();
        }
    }

    private void OnMenuTaskNextLaneClick(object sender, RoutedEventArgs e) => _ = NudgeSelectedTaskLaneAsync(1);

    private void OnMenuTaskPrevLaneClick(object sender, RoutedEventArgs e) => _ = NudgeSelectedTaskLaneAsync(-1);

    private void OnMenuTaskDoneClick(object sender, RoutedEventArgs e) => _ = MarkSelectedTaskDoneAsync();

    private void OnMenuTaskArchiveClick(object sender, RoutedEventArgs e) => _ = ArchiveSelectedTaskAsync();

    private async void OnMenuTaskDeleteClick(object sender, RoutedEventArgs e) => await DeleteSelectedTaskAsync();

    private async Task NudgeSelectedTaskLaneAsync(int delta)
    {
        if (!CanLeaveDirtyInspector()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task || Session.Board is not { } board)
        {
            return;
        }

        var lanes = board.Lanes.OrderBy(lane => lane.SortOrder).ToList();
        var index = lanes.FindIndex(lane => lane.Id == task.LaneId);
        if (index < 0)
        {
            return;
        }

        var target = index + delta;
        if (target < 0 || target >= lanes.Count)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.MoveTask(project.StorePath, task.Id, lanes[target].Id, 0));
            Session.SetBoard(snapshot);
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == task.Id);
            if (updated is not null)
            {
                Session.SelectTask(updated);
            }
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task MarkSelectedTaskDoneAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.MarkDone(project.StorePath, project.Project.Id, task.Id));
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task ArchiveSelectedTaskAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.ArchiveTask(project.StorePath, project.Project.Id, task.Id));
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    internal async Task DeleteSelectedTaskAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task)
        {
            return;
        }

        if (AppPreferences.ConfirmDeletes)
        {
            var dialog = DialogChrome.Confirm(
                "Delete task",
                $"Delete “{task.Title}” permanently? This cannot be undone.",
                "Delete",
                destructive: true);
            dialog.XamlRoot = Content.XamlRoot;
            if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
            {
                return;
            }
        }

        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.DeleteTask(project.StorePath, project.Project.Id, task.Id));
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task ShowMenuErrorAsync(string message)
    {
        var dialog = DialogChrome.Alert("OpenBoard", message);
        dialog.XamlRoot = Content.XamlRoot;
        await ShellDialogs.ShowAsync(dialog);
    }

    private Microsoft.UI.Xaml.DispatcherTimer? _noticeTimer;

    private void ShowShellNotice(string title, string message)
    {
        ShellNotice.Title = title;
        ShellNotice.Message = message;
        ShellNotice.Severity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;
        ShellNotice.IsOpen = true;
        _noticeTimer?.Stop();
        _noticeTimer = new Microsoft.UI.Xaml.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(6),
        };
        _noticeTimer.Tick += (_, _) =>
        {
            ShellNotice.IsOpen = false;
            _noticeTimer?.Stop();
        };
        _noticeTimer.Start();
    }

    private void ShowShellError(string title, string message)
    {
        ShellNotice.Title = title;
        ShellNotice.Message = message;
        ShellNotice.Severity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error;
        ShellNotice.IsOpen = true;
        _noticeTimer?.Stop();
    }

    private readonly List<Windows.Graphics.RectInt32> _noticeRegions = [];

    /// <summary>
    /// Keeps the notice in the title bar's free middle (clear of the menu and the window buttons) and, while it
    /// is open, marks its area clickable; the rest of the title bar keeps dragging the window. The area is removed
    /// again when it closes.
    /// </summary>
    private void UpdateNoticePlacement()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        var scale = RootGrid.XamlRoot.RasterizationScale;
        var menuRight = ShellMenuBar.TransformToVisual(RootGrid)
            .TransformPoint(new Windows.Foundation.Point(ShellMenuBar.ActualWidth, 0)).X;
        var windowButtons = AppWindow.TitleBar.RightInset / scale;
        ShellNotice.Margin = new Thickness(menuRight + 12, 0, windowButtons + 12, 0);

        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        // What the title bar published (the menu), without our own earlier area.
        var regions = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough)
            .Where(rect => !_noticeRegions.Contains(rect)).ToList();
        _noticeRegions.Clear();
        if (ShellNotice.IsOpen && ShellNotice.ActualWidth > 0)
        {
            var bounds = ShellNotice.TransformToVisual(RootGrid).TransformBounds(
                new Windows.Foundation.Rect(0, 0, ShellNotice.ActualWidth, ShellNotice.ActualHeight));
            var region = new Windows.Graphics.RectInt32(
                (int)Math.Floor(bounds.X * scale), (int)Math.Floor(bounds.Y * scale),
                (int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale));
            _noticeRegions.Add(region);
            regions.Add(region);
        }

        source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, regions.ToArray());
    }

    private bool CanLeaveDirtyInspector()
    {
        if (!Session.InspectorHasUnsavedChanges) return true;
        ShowShellError("Unsaved work item", "Save or correct the work item before leaving this project.");
        return false;
    }
}
