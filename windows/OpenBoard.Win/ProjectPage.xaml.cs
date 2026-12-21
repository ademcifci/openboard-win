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
        _ = RefreshContextAsync();
    }

    /// <summary>Labels and modules for the filter menus; rebuilds the toolbar only when they changed.</summary>
    private async Task RefreshContextAsync()
    {
        var args = _args;
        if (args is null) return;
        try
        {
            var context = await Task.Run(() => StoreClient.LoadProjectContext(args.StorePath, args.Project.Id));
            if (_args != args) return;
            var changed = _context is null
                || !_context.Labels.Select(l => (l.Id, l.Name)).SequenceEqual(context.Labels.Select(l => (l.Id, l.Name)))
                || !_context.Modules.Select(m => (m.Id, m.Name)).SequenceEqual(context.Modules.Select(m => (m.Id, m.Name)));
            _context = context;
            if (changed) BuildTabActionsWhenBoard(args.Tab);
        }
        catch
        {
            // Best-effort: the menus just stay empty until the next write.
        }
    }

    private void OnBoardDisplayChanged() =>
        BuildTabActionsWhenBoard(_args?.Tab);

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _headerWidth = e.NewSize.Width;
        var compact = _headerWidth < ToolbarFold.CompactWidth;
        Grid.SetColumnSpan(ProjectBreadcrumb, compact ? 2 : 1);
        Grid.SetRow(HeaderActionsScroll, compact ? 1 : 0);
        Grid.SetColumn(HeaderActionsScroll, compact ? 0 : 1);
        Grid.SetColumnSpan(HeaderActionsScroll, compact ? 2 : 1);
        HeaderActionsScroll.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        if (_args?.Tab == ProjectPageTab.Board && _expandedWidth > 0 && NeedsCollapse() != _collapsed)
        {
            BuildTabActions(ProjectPageTab.Board);
        }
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
        layout.Tag = "layout";
        var layoutMenu = new MenuFlyout();
        layoutMenu.Items.Add(MenuItem("Kanban", "\ue235", () =>
        {
            _restoreFocusKey = "layout";
            (App.MainWindowInstance as MainWindow)?.SetProjectLayout(false);
            BuildTabActions(ProjectPageTab.Board);
        }));
        layoutMenu.Items.Add(MenuItem("List", "\ueb7a", () =>
        {
            _restoreFocusKey = "layout";
            (App.MainWindowInstance as MainWindow)?.SetProjectLayout(true);
            BuildTabActions(ProjectPageTab.Board);
        }));
        layout.Flyout = layoutMenu;

        var filters = session?.Filters ?? new BoardFilters();
        var categories = new[]
        {
            new FilterCategory("type", "Type", "\ue8fd", f => f.Kinds, Kinds.Select(k => (k, Title(k))).ToList()),
            new FilterCategory("priority", "Priority", "\ue7c1", f => f.Priorities, Priorities.Select(p => (p, Title(p))).ToList()),
            new FilterCategory("labels", "Labels", "\ue8ec", f => f.LabelIds,
                (_context?.Labels ?? []).OrderBy(l => l.Name).Select(l => (l.Id, l.Name)).ToList()),
        };
        var modules = (_context?.Modules ?? []).OrderBy(m => m.Name).Select(m => (m.Id, m.Name)).ToList();
        var moduleText = filters.ModuleId is null ? "Module"
            : $"Module: {modules.FirstOrDefault(m => m.Id == filters.ModuleId).Name ?? "1 selected"}";

        var accent = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush)
            ? accentBrush as Brush : null;
        var categoryButtons = new List<Button>();
        foreach (var category in categories)
        {
            var selected = category.Pick(filters);
            categoryButtons.Add(CategoryButton(category.Key, category.Glyph, CategoryText(category, filters), selected.Count > 0 ? accent : null));
        }

        categoryButtons.Add(CategoryButton("module", "\ue8f1", moduleText, filters.ModuleId is not null ? accent : null));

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
        if (_args is not null && AppPreferences.Board(_args.Project.Id).IsCustom
            && Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var displayAccent))
        {
            display.BorderBrush = displayAccent as Brush;
        }

        display.Click += (_, _) =>
        {
            if (_args is not null) BoardDisplayMenu.Create(_args.Project.Id).ShowAt(display);
        };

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

        // Measure the full row first: when it does not fit, the four buttons move into the Filter menu.
        var filter = CircleToolbarButton("\ue8a7", "Filter tasks");
        filter.Tag = "filter";
        TabActionsHost.Children.Add(layout);
        foreach (var button in categoryButtons) TabActionsHost.Children.Add(button);
        TabActionsHost.Children.Add(filter);
        TabActionsHost.Children.Add(display);
        TabActionsHost.Children.Add(add);
        TabActionsHost.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        _expandedWidth = TabActionsHost.DesiredSize.Width;
        _collapsed = NeedsCollapse();
        if (_collapsed)
        {
            foreach (var button in categoryButtons) TabActionsHost.Children.Remove(button);
        }
        else
        {
            // Menus are filled only now: their focus-return key depends on _collapsed.
            for (var i = 0; i < categories.Length; i++)
            {
                var menu = new MenuFlyout();
                FillCategoryItems(menu.Items, categories[i], session);
                categoryButtons[i].Flyout = menu;
            }

            var moduleMenu = new MenuFlyout();
            FillModuleItems(moduleMenu.Items, modules, filters, session);
            categoryButtons[^1].Flyout = moduleMenu;
        }

        var filterMenu = new MenuFlyout();
        if (_collapsed)
        {
            foreach (var category in categories)
            {
                var sub = new MenuFlyoutSubItem { Text = CategoryText(category, filters) };
                FillCategoryItems(sub.Items, category, session);
                filterMenu.Items.Add(sub);
            }

            var moduleSub = new MenuFlyoutSubItem { Text = moduleText };
            FillModuleItems(moduleSub.Items, modules, filters, session);
            filterMenu.Items.Add(moduleSub);
            filterMenu.Items.Add(new MenuFlyoutSeparator());
        }

        filterMenu.Items.Add(ToggleItem("Hide done", filters.HideDone, session, f => f.HideDone = !f.HideDone));
        filterMenu.Items.Add(ToggleItem("Due soon", filters.DueSoon, session, f => f.DueSoon = !f.DueSoon));
        filterMenu.Items.Add(new MenuFlyoutSeparator());
        var clearAll = new MenuFlyoutItem { Text = "Clear all filters", IsEnabled = filters.IsActive };
        clearAll.Click += (_, _) => Change(session, "filter", f => f.Clear());
        filterMenu.Items.Add(clearAll);
        filter.Flyout = filterMenu;

        // State in the name as well as the accent border; an icon-only button would say nothing about it.
        var active = (filters.HideDone ? 1 : 0) + (filters.DueSoon ? 1 : 0)
            + (_collapsed ? categories.Count(c => c.Pick(filters).Count > 0) + (filters.ModuleId is null ? 0 : 1) : 0);
        var filterName = active == 0 ? "Filter tasks" : $"Filter tasks ({active} active)";
        ToolTipService.SetToolTip(filter, filterName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(filter, filterName);
        if (active > 0) filter.BorderBrush = accent;

        if (_restoreFocusKey is { } key)
        {
            _restoreFocusKey = null;
            var target = TabActionsHost.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == key);
            // After the closing flyout has given focus back to the button it replaced.
            DispatcherQueue.TryEnqueue(() => target?.Focus(FocusState.Programmatic));
        }
    }

    private static readonly string[] Kinds = ["task", "bug", "feature", "improvement"];
    private static readonly string[] Priorities = ["none", "low", "medium", "high", "urgent"];

    private ProjectContext? _context;
    private string? _restoreFocusKey;
    private double _expandedWidth;
    private double _headerWidth;
    private bool _collapsed;

    private sealed record FilterCategory(
        string Key, string Name, string Glyph,
        Func<BoardFilters, HashSet<string>> Pick, List<(string Id, string Text)> Options);

    private static string Title(string value) => char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>"Type", "Type: Bug", "Type (2)".</summary>
    private static string CategoryText(FilterCategory category, BoardFilters filters)
    {
        var selected = category.Pick(filters);
        return selected.Count switch
        {
            0 => category.Name,
            1 => $"{category.Name}: {category.Options.FirstOrDefault(o => selected.Contains(o.Id)).Text ?? "1 selected"}",
            _ => $"{category.Name} ({selected.Count})",
        };
    }

    // Inputs are the width from SizeChanged, the breadcrumb's natural width and the measured toolbar: no stale ActualWidth.
    // Before the first SizeChanged _headerWidth is 0 and the first one rebuilds if needed.
    private bool NeedsCollapse()
    {
        ProjectBreadcrumb.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return ToolbarFold.ShouldCollapse(_headerWidth, ProjectBreadcrumb.DesiredSize.Width, _expandedWidth);
    }

    private void Change(AppSession? session, string focusKey, Action<BoardFilters> change)
    {
        _restoreFocusKey = focusKey;
        session?.ChangeFilters(change);
    }

    private ToggleMenuFlyoutItem ToggleItem(string text, bool isChecked, AppSession? session, Action<BoardFilters> change)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChecked };
        item.Click += (_, _) => Change(session, "filter", change);
        return item;
    }

    private void FillCategoryItems(IList<MenuFlyoutItemBase> items, FilterCategory category, AppSession? session)
    {
        var selected = category.Pick(session?.Filters ?? new BoardFilters());
        var key = _collapsed ? "filter" : category.Key;
        if (category.Options.Count == 0)
        {
            items.Add(new MenuFlyoutItem { Text = $"No {category.Name.ToLowerInvariant()} in this project", IsEnabled = false });
            return;
        }

        foreach (var (id, text) in category.Options)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = selected.Contains(id) };
            item.Click += (_, _) => Change(session, key, f => BoardFilters.Toggle(category.Pick(f), id));
            items.Add(item);
        }

        items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "Clear filter", IsEnabled = selected.Count > 0 };
        clear.Click += (_, _) => Change(session, key, f => category.Pick(f).Clear());
        items.Add(clear);
    }

    private void FillModuleItems(
        IList<MenuFlyoutItemBase> items, List<(string Id, string Name)> modules, BoardFilters filters, AppSession? session)
    {
        var key = _collapsed ? "filter" : "module";
        if (modules.Count == 0)
        {
            items.Add(new MenuFlyoutItem { Text = "No modules in this project", IsEnabled = false });
            return;
        }

        foreach (var (id, name) in modules)
        {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = "module", IsChecked = filters.ModuleId == id };
            item.Click += (_, _) => Change(session, key, f => f.ModuleId = id);
            items.Add(item);
        }

        items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "Clear filter", IsEnabled = filters.ModuleId is not null };
        clear.Click += (_, _) => Change(session, key, f => f.ModuleId = null);
        items.Add(clear);
    }

    private static Button CategoryButton(string key, string glyph, string text, Brush? accent)
    {
        var button = CreateToolbarButton(glyph, text);
        button.Tag = key;
        ((StackPanel)button.Content).Children.Add(
            new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue70d", FontSize = 10 });
        if (accent is not null) button.BorderBrush = accent;
        return button;
    }

    private static Button ToolbarMenuButton(string glyph, string title) =>
        CreateToolbarButton(glyph, title);

    // DropDownButton (not Button) so UI Automation reports ExpandCollapse state for the flyout; our template draws its own chevron.
    private static Button CreateToolbarButton(string glyph, string title)
    {
        var button = new DropDownButton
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
        var button = new DropDownButton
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
        if (_args?.Project.Id != args.Project.Id) _context = null;
        _args = args;
        _ = RefreshContextAsync();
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
