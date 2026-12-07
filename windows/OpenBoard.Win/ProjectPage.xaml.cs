using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class ProjectPage : Page, IContentPage
{
    private ProjectNavigationArgs? _args;
    private ProjectNavigationArgs? _pendingTabArgs;

    public ProjectPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            HookBoardDisplay();
            TryFlushPendingTab();
        };
        Unloaded += (_, _) => UnhookBoardDisplay();
    }

    private void HookBoardDisplay()
    {
        UnhookBoardDisplay();
        if (App.MainWindowInstance is MainWindow shell)
        {
            shell.Session.BoardDisplayChanged += OnBoardDisplayChanged;
            shell.Session.StoreWritten += OnStoreWritten;
        }

        AppPreferences.BoardDisplayChanged += OnBoardDisplayChanged;
    }

    private void UnhookBoardDisplay()
    {
        if (App.MainWindowInstance is MainWindow shell)
        {
            shell.Session.BoardDisplayChanged -= OnBoardDisplayChanged;
            shell.Session.StoreWritten -= OnStoreWritten;
        }

        AppPreferences.BoardDisplayChanged -= OnBoardDisplayChanged;
    }

    private void OnStoreWritten()
    {
        if (_args is null || App.MainWindowInstance is not MainWindow shell) return;
        var fresh = shell.ActiveProject;
        if (fresh is null || fresh.Id != _args.Project.Id) return;
        ProjectIconHost.Content = ProjectGlyph.Icon(fresh.Icon, 16);
        if (ProjectIconHost.Content is FontIcon fi)
            fi.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardPageTextBrush"];
        ProjectNameText.Text = fresh.Name;
    }

    private void OnBoardDisplayChanged() =>
        BuildTabActionsWhenBoard(_args?.Tab);

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 620;
        Grid.SetColumnSpan(ProjectBreadcrumb, compact ? 2 : 1);
        Grid.SetRow(HeaderActionsScroll, compact ? 1 : 0);
        Grid.SetColumn(HeaderActionsScroll, compact ? 0 : 1);
        Grid.SetColumnSpan(HeaderActionsScroll, compact ? 2 : 1);
        HeaderActionsScroll.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(0);
    }

    private void BuildTabActionsWhenBoard(ProjectPageTab? tab)
    {
        if (tab == ProjectPageTab.Board)
        {
            BuildTabActions(ProjectPageTab.Board);
        }
    }

    public void SyncChromeFromShell(ElementTheme windowTheme)
    {
        if (_args is null)
        {
            return;
        }

        var pageTheme = ObTheme.PageChromeTheme(_args.Project, windowTheme);
        RequestedTheme = pageTheme;
        ObChrome.ApplyPageResources(pageTheme);
        if (ProjectContent.Content is IContentPage contentPage)
        {
            contentPage.SyncChromeFromShell(windowTheme);
        }
        else if (ProjectContent.Content is Page page)
        {
            page.RequestedTheme = pageTheme;
        }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _args = e.Parameter as ProjectNavigationArgs;
        if (_args is null)
        {
            return;
        }

        if (App.MainWindowInstance is MainWindow shell)
        {
            if (shell.Session.Project?.Project.Id != _args.Project.Id)
            {
                shell.Session.SetProject(_args);
            }
            else
            {
                shell.Session.SyncProjectContext(_args);
            }
        }

        var windowTheme = (App.MainWindowInstance as MainWindow)?.WindowElementTheme ?? ActualTheme;
        RequestedTheme = ObTheme.PageChromeTheme(_args.Project, windowTheme);
        ObChrome.ApplyPageResources(RequestedTheme);
        _pendingTabArgs = _args;
        TryFlushPendingTab();
    }

    private void TryFlushPendingTab()
    {
        if (_pendingTabArgs is null || !IsLoaded)
        {
            return;
        }

        var args = _pendingTabArgs;
        _pendingTabArgs = null;
        NavigateTab(args);
    }

    private void BuildTabActions(ProjectPageTab tab)
    {
        TabActionsHost.Children.Clear();
        if (tab != ProjectPageTab.Board)
        {
            return;
        }

        var session = (App.MainWindowInstance as MainWindow)?.Session;
        var layout = ToolbarMenuButton(
            session?.BoardListView == true ? "\ueb7a" : "\ue235",
            session?.BoardListView == true ? "List" : "Kanban");
        var layoutMenu = new MenuFlyout();
        layoutMenu.Items.Add(MenuItem("Kanban", "\ue235", () =>
        {
            session?.SetBoardDisplay(false, session.BoardFilter);
            BuildTabActions(ProjectPageTab.Board);
        }));
        layoutMenu.Items.Add(MenuItem("List", "\ueb7a", () =>
        {
            session?.SetBoardDisplay(true, session.BoardFilter);
            BuildTabActions(ProjectPageTab.Board);
        }));
        layout.Flyout = layoutMenu;

        var filter = CircleToolbarButton("\ue8a7", "Filter tasks");
        if (session is not null && session.BoardFilter != "all"
            && Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent))
        {
            filter.BorderBrush = accent as Brush;
        }
        var filterMenu = new MenuFlyout();
        foreach (var (title, value) in new[]
        {
            ("All work items", "all"),
            ("Hide done", "hide-done"),
            ("Due soon", "due"),
            ("Priority: none", "priority:none"),
            ("Priority: low", "priority:low"),
            ("Priority: medium", "priority:medium"),
            ("Priority: high", "priority:high"),
            ("Priority: urgent", "priority:urgent"),
            ("Type: task", "kind:task"),
            ("Type: bug", "kind:bug"),
            ("Type: feature", "kind:feature"),
            ("Type: improvement", "kind:improvement"),
        })
        {
            var filterValue = value;
            var item = MenuItem(
                title,
                session?.BoardFilter == value ? "\ue460" : null,
                () => session?.SetBoardDisplay(session.BoardListView, filterValue));
            filterMenu.Items.Add(item);
        }
        filter.Flyout = filterMenu;

        var display = new Button
        {
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            Content = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\uecfa", FontSize = 14 },
            Style = (Style)Application.Current.Resources["BoardCircleButtonStyle"],
        };
        ToolTipService.SetToolTip(display, "Display options");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(display, "Display options");
        if (AppPreferences.BoardDisplayIsCustom()
            && Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var displayAccent))
        {
            display.BorderBrush = displayAccent as Brush;
        }

        display.Click += (_, _) => BoardDisplayMenu.Create().ShowAt(display);

        var add = new Button
        {
            Style = (Style)Application.Current.Resources["ObAccentButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue00d", FontSize = 12 },
                    new TextBlock { Text = "Add work item" },
                },
            },
        };
        ToolTipService.SetToolTip(add, "Add work item");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "Add work item");
        add.Click += (_, _) => App.RequestNewTask();

        TabActionsHost.Children.Add(layout);
        TabActionsHost.Children.Add(display);
        TabActionsHost.Children.Insert(1, filter);
        TabActionsHost.Children.Add(add);
    }

    private static Button ToolbarMenuButton(string glyph, string title) =>
        CreateToolbarButton(glyph, title);

    private static Button CreateToolbarButton(string glyph, string title)
        {
        var button = new Button
        {
            Height = 36,
            Padding = new Thickness(13, 0, 13, 0),
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = glyph, FontSize = 13 },
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 13,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        ToolTipService.SetToolTip(button, title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private static Button CircleToolbarButton(string glyph, string tooltip)
    {
        var button = new Button
        {
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            Content = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = glyph, FontSize = 14 },
            Style = (Style)Application.Current.Resources["BoardCircleButtonStyle"],
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        return button;
    }

    private static MenuFlyoutItem MenuItem(string title, string? glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = title };
        if (!string.IsNullOrEmpty(glyph))
        {
            item.Icon = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = glyph };
        }
        item.Click += (_, _) => action();
        return item;
    }

    internal bool TryGetBoardPage(out BoardPage? page)
    {
        page = ProjectContent.Content as BoardPage;
        return page is not null;
    }

    internal void FocusNewModule()
    {
        if (ProjectContent.Content is ModulesPage page) page.FocusNewModule();
    }

    internal void NavigateTab(ProjectNavigationArgs args)
    {
        _args = args;
        TabNameText.Text = TabTitle(args.Tab);
        ProjectIconHost.Content = ProjectGlyph.Icon(args.Project.Icon, 16);
        if (ProjectIconHost.Content is FontIcon fi)
            fi.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardPageTextBrush"];
        ProjectNameText.Text = args.Project.Name;
        BuildTabActions(args.Tab);
        if (App.MainWindowInstance is MainWindow shell)
        {
            // A project switch without a new ProjectPage must retarget the session, or the task panel saves into the old project.
            if (shell.Session.Project?.Project.Id != args.Project.Id) shell.Session.SetProject(args);
            shell.NotifyProjectChanged(args.Project, args.Tab);
        }

        var page = args.Tab switch
        {
            ProjectPageTab.Overview => typeof(OverviewPage),
            ProjectPageTab.Modules => typeof(ModulesPage),
            ProjectPageTab.Labels => typeof(LabelsPage),
            _ => typeof(BoardPage),
        };
        ProjectContent.Navigate(page, args);
    }

    private static string TabTitle(ProjectPageTab tab) => tab switch
    {
        ProjectPageTab.Overview => "Overview",
        ProjectPageTab.Board => "Board",
        ProjectPageTab.Modules => "Modules",
        ProjectPageTab.Labels => "Labels",
        _ => "Board",
    };
}
