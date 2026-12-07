using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class OverviewPage : Page
{
    private ProjectNavigationArgs? _args;

    public OverviewPage()
    {
        InitializeComponent();
        PageScroll.SizeChanged += PageLayout.FitContent;
        Loaded += OnLoaded;
        Unloaded += (_, _) => { if (App.MainWindowInstance is MainWindow shell) shell.Session.StoreWritten -= OnStoreWritten; };
        SizeChanged += (_, _) => UpdateStatsLayout();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _args = e.Parameter as ProjectNavigationArgs;
    }

    private async void OnStoreWritten() => await LoadAsync();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance is MainWindow shell)
        {
            shell.Session.StoreWritten -= OnStoreWritten;
            shell.Session.StoreWritten += OnStoreWritten;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_args is null)
        {
            return;
        }

        var project = (App.MainWindowInstance as MainWindow)?.ActiveProject is { } active && active.Id == _args.Project.Id
            ? active
            : _args.Project;
        TitleText.Text = project.Name;
        SubtitleText.Text = $"{project.Key} · project overview";
        NotesText.Text = project.Notes;
        NotesText.Visibility = string.IsNullOrWhiteSpace(project.Notes) ? Visibility.Collapsed : Visibility.Visible;

        try
        {
            var args = _args;
            var (board, context) = await Task.Run(() =>
                (StoreClient.LoadBoard(args.StorePath, args.Project.Id),
                 StoreClient.LoadProjectContext(args.StorePath, args.Project.Id)));
            if (_args != args) return;
            var laneStatus = board.Lanes.ToDictionary(lane => lane.Id, lane => lane.Status);
            bool IsDone(TaskSummary task) =>
                laneStatus.TryGetValue(task.LaneId, out var status)
                && status.Equals("done", StringComparison.OrdinalIgnoreCase);
            bool IsDoing(TaskSummary task) =>
                laneStatus.TryGetValue(task.LaneId, out var status)
                && status.Equals("doing", StringComparison.OrdinalIgnoreCase);

            var open = board.Tasks.Where(task => !IsDone(task)).ToList();
            var done = board.Tasks.Count - open.Count;
            var overdue = open.Count(task =>
                task.DueDate is not null && IsOverdue(task.DueDate));
            var doing = open.Count(IsDoing);
            var percent = board.Tasks.Count == 0 ? 0 : (int)Math.Round(100.0 * done / board.Tasks.Count);

            OpenCountText.Text = open.Count.ToString();
            DoingCountText.Text = doing.ToString();
            OverdueCountText.Text = overdue.ToString();
            DoneCountText.Text = done.ToString();
            DoneProgress.Value = percent;
            ProgressCaption.Text = $"{percent}% complete · {board.Tasks.Count} total";

            var horizon = DateOnly.FromDateTime(DateTime.Today).AddDays(7);
            ShowTasks(DueSoonItems, open.Where(task => DateOnly.TryParse(task.DueDate, out var date) && date <= horizon)
                .OrderBy(task => task.DueDate).Take(8), "Nothing due in the next 7 days.", showDueDate: true);
            ShowTasks(RecentlyDoneItems, board.Tasks.Where(IsDone)
                .OrderByDescending(task => task.CompletedAt ?? 0).Take(8), "Nothing finished yet.");
            ShowGroups(LabelItems, context.Labels.OrderBy(label => label.Name)
                .Select(label => (label.Name, label.Id, board.Tasks.Where(task => task.LabelIds.Contains(label.Id)).ToList())),
                IsDone, "No labels yet.", label: true);
            ShowGroups(ModuleItems, context.Modules.OrderBy(module => module.Name)
                .Select(module => (module.Name, module.Id, board.Tasks.Where(task => task.ModuleId == module.Id).ToList())),
                IsDone, "No modules yet.", label: false);
        }
        catch
        {
            OpenCountText.Text = "—";
            DoingCountText.Text = "—";
            OverdueCountText.Text = "—";
            DoneCountText.Text = "—";
            ProgressCaption.Text = "Could not load board.";
            ShowEmpty(DueSoonItems, "Could not load overview.");
            RecentlyDoneItems.Children.Clear();
            LabelItems.Children.Clear();
            ModuleItems.Children.Clear();
        }

        UpdateStatsLayout();
    }

    private void UpdateStatsLayout()
    {
        var narrow = ActualWidth < 720;
        SummaryGrid.RowDefinitions.Clear();
        for (var i = 0; i < (narrow ? 4 : 2); i++)
            SummaryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < SummaryGrid.Children.Count; i++)
        {
            if (SummaryGrid.Children[i] is not FrameworkElement child) continue;
            Grid.SetColumn(child, narrow ? 0 : i % 2);
            Grid.SetRow(child, narrow ? i : i / 2);
            Grid.SetColumnSpan(child, narrow ? 2 : 1);
        }
        StatsGrid.ColumnDefinitions.Clear();
        StatsGrid.RowDefinitions.Clear();
        if (narrow)
        {
            StatsGrid.RowDefinitions.Add(new RowDefinition());
            StatsGrid.RowDefinitions.Add(new RowDefinition());
            StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
            StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < StatsGrid.Children.Count; i++)
            {
                var child = StatsGrid.Children[i] as FrameworkElement;
                if (child is null)
                {
                    continue;
                }

                Grid.SetColumn(child, i % 2);
                Grid.SetRow(child, i / 2);
                child.Margin = i < StatsGrid.Children.Count - 2 ? new Thickness(0, 0, 0, 10) : new Thickness(0);
            }

            return;
        }

        StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        StatsGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < StatsGrid.Children.Count; i++)
        {
            if (StatsGrid.Children[i] is FrameworkElement child)
            {
                Grid.SetColumn(child, i);
                Grid.SetRow(child, 0);
                child.Margin = new Thickness(0);
            }
        }
    }

    private static void ShowEmpty(StackPanel host, string text)
    {
        host.Children.Clear();
        host.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["OpenBoardStatLabelStyle"],
        });
    }

    private void ShowTasks(StackPanel host, IEnumerable<TaskSummary> tasks, string empty, bool showDueDate = false)
    {
        host.Children.Clear();
        foreach (var task in tasks)
        {
            var due = showDueDate ? $"  ·  {task.DueDate}" : string.Empty;
            var button = SummaryButton($"{task.Label(_args!.Project.Key)}  {task.Title}{due}");
            button.Click += (_, _) => (App.MainWindowInstance as MainWindow)?.OpenProject(_args.Project, task.Id);
            host.Children.Add(button);
        }
        if (host.Children.Count == 0) ShowEmpty(host, empty);
    }

    private void ShowGroups(StackPanel host, IEnumerable<(string Name, string Id, List<TaskSummary> Tasks)> groups,
        Func<TaskSummary, bool> isDone, string empty, bool label)
    {
        host.Children.Clear();
        foreach (var (name, id, tasks) in groups)
        {
            var done = tasks.Count(isDone);
            var button = SummaryButton($"{name}  ·  {done}/{tasks.Count} done");
            button.Click += (_, _) =>
            {
                if (App.MainWindowInstance is not MainWindow shell) return;
                if (label)
                {
                    shell.Session.SetBoardScope(null, null);
                    shell.FocusBoardWithLabel(id);
                }
                else shell.FocusBoardWithModule(id);
            };
            host.Children.Add(button);
        }
        if (host.Children.Count == 0) ShowEmpty(host, empty);
    }

    private static Button SummaryButton(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14 },
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardPageTextBrush"],
        FontSize = 14,
    };

    private void OnStatLabelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not StackPanel { Tag: string status } row || row.Children.Count > 1)
        {
            return;
        }

        row.Children.Insert(0, status == "overdue"
            ? new FontIcon
            {
                FontFamily = ProjectGlyph.FontFamilyResource,
                Glyph = "",
                FontSize = 13,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardErrorBrush"],
            }
            : TaskChrome.StatusIcon(status, 14));
    }

    private static bool IsOverdue(string due) =>
        DateOnly.TryParse(due, out var date) && date < DateOnly.FromDateTime(DateTime.Today);
}
