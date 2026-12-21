using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class MainPage : Page
{
    private string _storePath = string.Empty;

    public MainPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) => { if (Shell is not null) Shell.Session.StoreWritten -= OnStoreWritten; };
        ActualThemeChanged += (_, _) => SyncPageTheme();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SyncPageTheme();
        if (!string.IsNullOrEmpty(_storePath))
        {
            _ = RefreshSpacesHintAsync();
        }
    }

    private MainWindow? Shell => App.MainWindowInstance as MainWindow;

    private async void OnStoreWritten()
    {
        if (!string.IsNullOrEmpty(_storePath)) await RefreshSpacesHintAsync();
    }

    private void OnHomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var width = Math.Max(0, Math.Min(1120, e.NewSize.Width - 64));
        HomeRoot.Width = width;
        var compact = width < 650;
        Grid.SetColumnSpan(OverdueCard, compact ? 2 : 1);
        Grid.SetColumnSpan(DueWeekCard, compact ? 2 : 1);
        Grid.SetColumn(DueWeekCard, compact ? 0 : 1);
        Grid.SetRow(DueWeekCard, compact ? 1 : 0);
        Grid.SetColumn(HomeActions, compact ? 0 : 1);
        Grid.SetRow(HomeActions, compact ? 1 : 0);
        HomeActions.Margin = compact ? new Thickness(0, 12, 0, 0) : new Thickness(0);

        // Stats row: 2×2 when narrow, 1×4 when wide
        StatsRow.ColumnDefinitions.Clear();
        StatsRow.RowDefinitions.Clear();
        if (compact)
        {
            StatsRow.ColumnDefinitions.Add(new ColumnDefinition());
            StatsRow.ColumnDefinitions.Add(new ColumnDefinition());
            StatsRow.RowDefinitions.Add(new RowDefinition());
            StatsRow.RowDefinitions.Add(new RowDefinition());
            StatsRow.RowSpacing = 12;
            for (var i = 0; i < StatsRow.Children.Count; i++)
            {
                if (StatsRow.Children[i] is not FrameworkElement child) continue;
                Grid.SetColumn(child, i % 2);
                Grid.SetRow(child, i / 2);
            }
        }
        else
        {
            for (var i = 0; i < 4; i++)
                StatsRow.ColumnDefinitions.Add(new ColumnDefinition());
            StatsRow.RowSpacing = 0;
            for (var i = 0; i < StatsRow.Children.Count; i++)
            {
                if (StatsRow.Children[i] is not FrameworkElement child) continue;
                Grid.SetColumn(child, i);
                Grid.SetRow(child, 0);
            }
        }
    }

    internal void SyncChromeFromShell(ElementTheme windowTheme)
    {
        var pageTheme = ObTheme.PageChromeTheme(Shell?.ActiveProject, windowTheme);
        RequestedTheme = pageTheme;
        ObChrome.ApplyPageResources(pageTheme);
    }

    private void SyncPageTheme()
    {
        var windowTheme = Shell?.WindowElementTheme ?? ActualTheme;
        var pageTheme = ObTheme.PageChromeTheme(Shell?.ActiveProject, windowTheme);
        RequestedTheme = pageTheme;
        ObChrome.ApplyPageResources(pageTheme);
    }

    private async void OnLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        SyncPageTheme();
        if (Shell is not null)
        {
            Shell.Session.StoreWritten -= OnStoreWritten;
            Shell.Session.StoreWritten += OnStoreWritten;
        }

        GreetingText.Text = GreetingForHour(DateTime.Now.Hour);
        DateText.Text = DateTime.Now.ToString("D");
        try
        {
            _storePath = Shell?.StorePath ?? StoreClient.DefaultStorePath();
        }
        catch (Exception error)
        {
            ShowError(error.Message);
            return;
        }

        if (Shell is not null)
        {
            await Shell.ReloadProjectsAsync();
        }

        await RefreshSpacesHintAsync();
    }

    private async Task RefreshSpacesHintAsync()
    {
        try
        {
            var projects = (await Task.Run(() => StoreClient.LoadProjects(_storePath))).ToList();
            var tiles = new List<HomeProjectTile>();
            var overdue = new List<HomeTaskRow>();
            var dueWeek = new List<HomeTaskRow>();
            var inProgress = new List<HomeTaskRow>();
            int totalOpen = 0, totalDoing = 0, totalOverdue = 0, totalDone = 0;
            foreach (var project in projects)
            {
                try
                {
                    var board = await Task.Run(() =>
                        StoreClient.LoadBoard(_storePath, project.Id));
                    var laneStatus = board.Lanes.ToDictionary(lane => lane.Id, lane => lane.Status);
                    bool IsDone(TaskSummary task) =>
                        laneStatus.TryGetValue(task.LaneId, out var status)
                        && status.Equals("done", StringComparison.OrdinalIgnoreCase);
                    bool IsDoing(TaskSummary task) =>
                        laneStatus.TryGetValue(task.LaneId, out var status)
                        && status.Equals("doing", StringComparison.OrdinalIgnoreCase);
                    var open = board.Tasks.Where(task => !IsDone(task)).ToList();
                    var doneCount = board.Tasks.Count - open.Count;
                    var percent = board.Tasks.Count == 0 ? 0 : (int)Math.Round(100.0 * doneCount / board.Tasks.Count);
                    var overdueCount = open.Count(task =>
                        task.DueDate is not null && IsOverdue(task.DueDate));
                    var doingCount = open.Count(IsDoing);
                    totalOpen += open.Count;
                    totalDoing += doingCount;
                    totalOverdue += overdueCount;
                    totalDone += doneCount;

                    tiles.Add(new HomeProjectTile(
                        project.Id,
                        project.Key,
                        project.Name,
                        $"{open.Count} open · {percent}% done",
                        percent,
                        project.Icon));

                    foreach (var task in open
                        .Where(task => task.DueDate is not null && IsOverdue(task.DueDate))
                        .OrderBy(task => task.DueDate))
                    {
                        overdue.Add(new HomeTaskRow(
                            project.Id,
                            project.Key,
                            task.Id,
                            task.Label(project.Key),
                            task.Title,
                            "Overdue",
                            task.DueDate ?? string.Empty));
                    }

                    foreach (var task in open
                        .Where(task => task.DueDate is not null && IsDueThisWeek(task.DueDate))
                        .OrderBy(task => task.DueDate))
                    {
                        dueWeek.Add(new HomeTaskRow(
                            project.Id,
                            project.Key,
                            task.Id,
                            task.Label(project.Key),
                            task.Title,
                            "Due this week",
                            task.DueDate ?? string.Empty));
                    }

                    foreach (var task in open.Where(IsDoing))
                    {
                        inProgress.Add(new HomeTaskRow(
                            project.Id,
                            project.Key,
                            task.Id,
                            task.Label(project.Key),
                            task.Title,
                            "In progress",
                            task.DueDate ?? string.Empty));
                    }
                }
                catch
                {
                    tiles.Add(new HomeProjectTile(
                        project.Id,
                        project.Key,
                        project.Name,
                        "Open board",
                        0,
                        project.Icon));
                }
            }

            var overdueRows = overdue.Take(8).ToList();
            var dueRows = dueWeek.Take(8).ToList();
            var doingRows = inProgress.Take(10).ToList();
            OverdueTasks.ItemsSource = overdueRows;
            DueWeekTasks.ItemsSource = dueRows;
            InProgressTasks.ItemsSource = doingRows;
            ProjectTiles.ItemsSource = tiles;
            OverdueEmpty.Visibility = overdueRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DueWeekEmpty.Visibility = dueRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            InProgressEmpty.Visibility = doingRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            OverdueCount.Text = overdue.Count > 0 ? $"({overdue.Count})" : string.Empty;
            DueWeekCount.Text = dueWeek.Count > 0 ? $"({dueWeek.Count})" : string.Empty;
            InProgressCount.Text = inProgress.Count > 0 ? $"({inProgress.Count})" : string.Empty;
            StatOpenCount.Text = totalOpen.ToString();
            StatDoingCount.Text = totalDoing.ToString();
            StatOverdueCount.Text = totalOverdue.ToString();
            StatOverdueCount.Foreground = totalOverdue > 0
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardErrorBrush"]
                : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardPageTextBrush"];
            StatDoneCount.Text = totalDone.ToString();
            var hasProjects = projects.Count > 0;
            EmptyState.Visibility = hasProjects ? Visibility.Collapsed : Visibility.Visible;
            HomeBody.Visibility = hasProjects ? Visibility.Visible : Visibility.Collapsed;
            StatusBar.IsOpen = false;
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private void OnEmptyCreateClick(object sender, RoutedEventArgs e) =>
        Shell?.FocusNewProjectComposer();

    private void OnHomeTaskClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HomeTaskRow row } || Shell is null)
        {
            return;
        }

        Shell.OpenProjectById(row.ProjectId, row.TaskId);
    }

    private async void OnHomeTaskContextRequested(Microsoft.UI.Xaml.UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (sender is not Button { Tag: HomeTaskRow row } button || Shell is not { } shell) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open" };
        open.Click += (_, _) => shell.OpenProjectById(row.ProjectId, row.TaskId);
        var copy = new MenuFlyoutItem { Text = "Copy ID" };
        copy.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(row.Label);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        };
        menu.Items.Add(open);
        menu.Items.Add(HomeRowCommand("Mark done", row, "done"));
        menu.Items.Add(copy);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(HomeRowCommand("Archive", row, "archive"));
        menu.Items.Add(HomeRowCommand("Delete…", row, "delete"));
        if (e.TryGetPosition(button, out var point)) menu.ShowAt(button, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(button);
    }

    private MenuFlyoutItem HomeRowCommand(string text, HomeTaskRow row, string verb)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += async (_, _) =>
        {
            if (Shell is not { } shell) return;
            var list = HomeListOf(row);
            var index = list?.ItemsSource is IList<HomeTaskRow> rows ? rows.IndexOf(row) : -1;
            if (!await shell.RunHomeTaskCommandAsync(row, verb)) return;
            await RefreshSpacesHintAsync();
            FocusHomeRowNear(list, index);
        };
        return item;
    }

    private ItemsControl? HomeListOf(HomeTaskRow row) => row.Section switch
    {
        "Overdue" => OverdueTasks,
        "Due this week" => DueWeekTasks,
        _ => InProgressTasks,
    };

    // The row now at the same index, else the one before it, else the search button.
    private void FocusHomeRowNear(ItemsControl? list, int index)
    {
        var count = (list?.ItemsSource as IList<HomeTaskRow>)?.Count ?? 0;
        foreach (var i in new[] { index, index - 1 })
        {
            if (list is not null && i >= 0 && i < count
                && list.ContainerFromIndex(i) is DependencyObject container
                && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(container) > 0
                && FindButton(container) is { } button
                && button.Focus(FocusState.Programmatic)) return;
        }
        SearchButton?.Focus(FocusState.Programmatic);
    }

    private static Button? FindButton(DependencyObject root)
    {
        if (root is Button b) return b;
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindButton(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i)) is { } hit) return hit;
        return null;
    }

    private static bool IsOverdue(string due) =>
        DateOnly.TryParse(due, out var date) && date < DateOnly.FromDateTime(DateTime.Today);

    private static bool IsDueThisWeek(string due)
    {
        if (!DateOnly.TryParse(due, out var date))
        {
            return false;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        return date >= today && date <= today.AddDays(7);
    }

    private void OnProjectTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && Shell is not null)
        {
            Shell.OpenProjectById(id);
        }
    }

    private void OnProjectTileContextRequested(Microsoft.UI.Xaml.UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (sender is Button { Tag: string id } button) Shell?.ShowProjectMenuById(button, id, e);
    }

    private static string GreetingForHour(int hour) => hour switch
    {
        >= 5 and < 12 => "Good morning",
        >= 12 and < 18 => "Good afternoon",
        _ => "Good evening",
    };

    private async void OnSearchClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (Shell is not null)
        {
            await Shell.ShowPaletteAsync();
        }
    }

    public async Task RunPaletteCommandAsync(string id)
    {
        switch (id)
        {
            case "sample":
                OnImportSampleClick(this, new Microsoft.UI.Xaml.RoutedEventArgs());
                break;
            case "import":
                if (Shell is not null)
                {
                    await Shell.ImportDataAsync();
                }
                else
                {
                    await ImportFromPickerAsync();
                }

                break;
            case "export":
                OnExportClick(this, new Microsoft.UI.Xaml.RoutedEventArgs());
                break;
            case "manage-projects":
                if (Shell is not null)
                {
                    await Shell.ShowManageProjectsAsync();
                }

                break;
            case "settings":
                if (Shell is not null)
                {
                    await Shell.ShowSettingsAsync();
                }

                break;
            case "connectors":
                if (Shell is not null)
                {
                    await Shell.ShowConnectorsAsync();
                }

                break;
            case "run-connectors":
                if (Shell is not null)
                {
                    await Shell.RunAllConnectorsAsync();
                }

                break;
        }
    }

    private async void OnExportClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_storePath) || App.MainWindowInstance is not { } window)
        {
            ShowError("No main window.");
            return;
        }

        try
        {
            var json = await Task.Run(() => StoreClient.ExportJson(_storePath));
            await DataTransferHelper.ExportJsonAsync(window, json);
            ShowStatus("Export complete.", secondary: false);
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private async void OnImportClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        await ImportFromPickerAsync();

    private async void OnImportSampleClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        var path = global::System.IO.Path.Combine(AppContext.BaseDirectory, "sample-data.json");
        if (!global::System.IO.File.Exists(path))
        {
            ShowError("Bundled sample-data.json was not found next to the app.");
            return;
        }

        var json = await global::System.IO.File.ReadAllTextAsync(path);
        await ImportJsonAsync(json, "merge");
    }

    private async Task ImportFromPickerAsync()
    {
        if (App.MainWindowInstance is null)
        {
            return;
        }

        try
        {
            var json = await DataTransferHelper.PickImportJsonAsync(App.MainWindowInstance);
            if (json is null)
            {
                return;
            }

            await ImportJsonAsync(json, "merge");
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private async Task ImportJsonAsync(string json, string mode)
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }

        try
        {
            var summary = await Task.Run(() => StoreClient.ImportJson(_storePath, json, mode));
            if (Shell is not null)
            {
                await Shell.ReloadProjectsAsync();
            }

            await RefreshSpacesHintAsync();
            ShowStatus($"Imported {summary.Projects} project(s), {summary.Tasks} task(s).", secondary: false);
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private void ShowStatus(string message, bool secondary)
    {
        StatusBar.Message = message;
        StatusBar.Severity = secondary
            ? InfoBarSeverity.Informational
            : InfoBarSeverity.Success;
        StatusBar.IsOpen = true;
    }

    private void ShowError(string message)
    {
        StatusBar.Message = message;
        StatusBar.Severity = InfoBarSeverity.Error;
        StatusBar.IsOpen = true;
    }

}
