using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;

namespace OpenBoard_Win;

public sealed class CommandPaletteDialog : ContentDialog
{
    private readonly string _storePath;
    private readonly bool _onBoard;
    private readonly TaskSummary? _task;
    private readonly IReadOnlyList<LaneSummary> _lanes;
    private readonly IReadOnlyList<ProjectSummary> _projects;
    private readonly TextBox _queryBox;
    private readonly ListView _results;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _debounce;

    public PaletteSelection? Selection { get; private set; }

    public CommandPaletteDialog(string storePath, bool onBoard, TaskSummary? task = null, IReadOnlyList<LaneSummary>? lanes = null, IReadOnlyList<ProjectSummary>? projects = null)
    {
        _storePath = storePath;
        _onBoard = onBoard;
        _task = task;
        _lanes = lanes ?? [];
        _projects = projects ?? [];
        Title = string.Empty;
        PrimaryButtonText = "Run";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        _queryBox = new TextBox
        {
            PlaceholderText = "Search tasks, projects, or type a command…",
            FontSize = 14,
        };
        DialogChrome.StyleField(_queryBox);
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await RefreshAsync();
        };

        _queryBox.TextChanged += (_, _) =>
        {
            _debounce.Stop();
            _debounce.Start();
        };
        Ime.OnKeyDown(_queryBox, OnQueryKeyDown);

        _results = new ListView
        {
            MinHeight = 220,
            Padding = new Thickness(4), // room for the -4 focus ring inside the ScrollViewer clip
            SelectionMode = ListViewSelectionMode.Single,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["OpenBoardDividerBrush"],
            ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>"
                + "<Grid ColumnDefinitions='24,*,Auto' ColumnSpacing='10' MinHeight='32'>"
                + "<FontIcon FontSize='14' VerticalAlignment='Center' />"
                + "<TextBlock Grid.Column='1' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' />"
                + "<TextBlock Grid.Column='2' FontSize='12' VerticalAlignment='Center' />"
                + "</Grid></DataTemplate>"),
        };
        _results.ContainerContentChanging += OnResultContainerChanging;
        var lastIndex = -1;
        _results.SelectionChanged += (_, _) =>
        {
            // Group headers are not choices: step over them in the direction of travel.
            var index = _results.SelectedIndex;
            if (index >= 0 && _results.SelectedItem is PaletteRow { IsHeader: true } && _results.ItemsSource is List<PaletteRow> list)
            {
                var step = index >= lastIndex ? 1 : -1;
                var next = index + step;
                if (next < 0 || next >= list.Count)
                {
                    next = lastIndex >= 0 && !list[lastIndex].IsHeader ? lastIndex : FirstSelectable();
                }

                _results.SelectedIndex = next;
                return;
            }

            lastIndex = index;
        };
        _results.DoubleTapped += async (_, _) => await ConfirmAsync();
        // handledEventsToo: ListView marks Enter handled before a plain KeyDown handler would run.
        _results.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnResultsKeyDown), handledEventsToo: true);
        _status = DialogChrome.Hint(string.Empty);
        _status.Visibility = Visibility.Collapsed;

        var body = DialogChrome.Scroll(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _queryBox,
                _status,
                _results,
            },
        }, 520);
        Content = body;

        PrimaryButtonClick += async (_, args) =>
        {
            if (!await TryConfirmAsync())
            {
                args.Cancel = true;
            }
        };

        Opened += async (_, _) =>
        {
            var theme = ShellDialogs.DialogTheme;
            if (Content is DependencyObject contentRoot)
            {
                DialogChrome.ApplyThemeToTree(contentRoot, theme);
            }
            // Short windows: the list gets the room that is left instead of the dialog overflowing.
            var height = XamlRoot?.Size.Height ?? 840;
            body.MaxHeight = Math.Clamp(height - 130, 200, 520);
            _results.MinHeight = Math.Min(220, body.MaxHeight - 70);
            _queryBox.Focus(FocusState.Programmatic);
            await RefreshAsync();
        };
    }

    private void OnResultContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            return;
        }

        if (args.Phase == 0)
        {
            args.RegisterUpdateCallback(OnResultContainerChanging);
            return;
        }

        if (args.ItemContainer is not ListViewItem item || args.Item is not PaletteRow row)
        {
            return;
        }

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, row.Title);
        var foreground = ObTheme.Brush(ObTheme.PageText(ShellDialogs.DialogTheme));
        var muted = ObTheme.Brush(ObTheme.MutedText(ShellDialogs.DialogTheme));
        item.Foreground = foreground;
        item.IsTabStop = !row.IsHeader;
        item.FocusVisualMargin = new Thickness(-4); // ITEM tier: single ring, offset 2px gap
        item.FocusVisualSecondaryThickness = new Thickness(0);
        item.Margin = new Thickness(0, 2, 0, 2); // 4px between rows so the ring stays in its own gap
        if (item.ContentTemplateRoot is Grid { Children: [FontIcon icon, TextBlock title, TextBlock shortcut] })
        {
            icon.Glyph = row.Icon;
            icon.FontFamily = ProjectGlyph.FontFamilyResource;
            icon.Foreground = row.IsHeader ? muted : foreground;
            icon.Visibility = row.IsHeader ? Visibility.Collapsed : Visibility.Visible;
            title.Text = row.Title;
            title.FontSize = row.IsHeader ? 12 : 14;
            title.FontWeight = row.IsHeader ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            title.Foreground = row.IsHeader ? muted : foreground;
            Grid.SetColumnSpan(title, row.IsHeader ? 3 : 1);
            shortcut.Text = row.Shortcut;
            shortcut.Foreground = muted;
        }
    }

    private async void OnQueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down && _results.Items.Count > 0)
        {
            if (_results.SelectedItem is not PaletteRow { IsHeader: false })
            {
                _results.SelectedIndex = FirstSelectable();
            }

            _results.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            await ConfirmAsync();
            e.Handled = true;
        }
    }

    private async void OnResultsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true; // before the await, so the dialog's default button can't also confirm
            await ConfirmAsync();
            return;
        }

        // Not when the ListView already moved the selection (we now also see handled events).
        if (!e.Handled && e.Key == VirtualKey.Up && _results.SelectedIndex <= FirstSelectable())
        {
            _queryBox.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private int FirstSelectable() =>
        _results.ItemsSource is List<PaletteRow> list ? Math.Max(0, list.FindIndex(row => !row.IsHeader)) : 0;

    private async Task ConfirmAsync()
    {
        if (await TryConfirmAsync())
        {
            Hide();
        }
    }

    private async Task<bool> TryConfirmAsync()
    {
        if (_results.SelectedItem is not PaletteRow { IsHeader: false } && _results.Items.Count > 0)
        {
            _results.SelectedIndex = FirstSelectable();
        }

        if (_results.SelectedItem is not PaletteRow row)
        {
            await RefreshAsync();
            if (_results.SelectedItem is not PaletteRow retry)
            {
                return false;
            }

            row = retry;
        }

        Selection = row.Selection;
        return true;
    }

    private async Task RefreshAsync()
    {
        var query = _queryBox.Text.Trim();
        var actions = new List<PaletteRow>();
        var projectRows = new List<PaletteRow>();
        var taskRows = new List<PaletteRow>();
        var moduleRows = new List<PaletteRow>();
        var settingRows = new List<PaletteRow>();
        foreach (var command in PaletteCommands.ForContext(_onBoard, _task, _lanes))
        {
            // Empty query: the projects (below) plus the two ways to make something; everything else is a typed word away.
            if (query.Length == 0 ? command.Id is "new-task" or "new-project" : PaletteCommands.Matches(query, command))
            {
                actions.Add(new PaletteRow(command.Label, command.Hint, new PaletteSelection.Command(command.Id), command.Glyph, ShellShortcuts.Keys(command.Id)));
            }
        }

        if (query.Length == 0)
        {
            var number = 0;
            foreach (var project in _projects)
            {
                number++;
                projectRows.Add(new PaletteRow(
                    $"{project.Key} — {project.Name}",
                    "Project",
                    new PaletteSelection.Search(project.Id, null),
                    ProjectGlyph.TryGlyph(project.Icon) ?? "\ue8eb",
                    number <= 9 ? $"Alt+{number}" : string.Empty));
            }
        }
        else
        {
            foreach (var key in SettingsCatalog.Search(query).Take(5))
            {
                var entry = SettingsCatalog.Entries.First(item => item.Key == key);
                settingRows.Add(new PaletteRow(entry.Title, "Setting", new PaletteSelection.Setting(key), "\uf00f"));
            }

            (SearchSnapshot Snapshot, IReadOnlyList<ProjectSummary> Projects) result;
            try
            {
                result = await Task.Run(() => (
                    StoreClient.Search(_storePath, query),
                    StoreClient.LoadProjects(_storePath)));
            }
            catch (Exception error)
            {
                if (_queryBox.Text.Trim() == query)
                {
                    _results.ItemsSource = null;
                    _status.Text = $"Search failed: {error.Message}";
                    _status.Visibility = Visibility.Visible;
                }
                return;
            }
            var snapshot = result.Snapshot;
            var keys = result.Projects.ToDictionary(project => project.Id, project => project.Key);
            foreach (var project in snapshot.Projects)
            {
                projectRows.Add(new PaletteRow(
                    $"{project.Key} — {project.Name}",
                    "Project",
                    new PaletteSelection.Search(project.Id, null),
                    ProjectGlyph.TryGlyph(project.Icon) ?? "\ue8eb"));
            }

            foreach (var task in snapshot.Tasks)
            {
                var key = keys.GetValueOrDefault(task.ProjectId, "???");
                taskRows.Add(new PaletteRow(
                    $"{key}-{task.Number}  {task.Title}",
                    "Task",
                    new PaletteSelection.Search(task.ProjectId, task.Id),
                    "\uf2b0"));
            }
            foreach (var module in snapshot.Modules)
            {
                var key = keys.GetValueOrDefault(module.ProjectId, "???");
                moduleRows.Add(new PaletteRow($"{module.Name}  ·  {key}", module.Archived ? "Archived module" : "Module", new PaletteSelection.Module(module.ProjectId, module.Id), "\ueadb"));
            }
        }

        var rows = new List<PaletteRow>();
        foreach (var (name, group) in new[] { ("Projects", projectRows), ("Work items", taskRows), ("Modules", moduleRows), ("Actions", actions), ("Settings", settingRows) })
        {
            if (group.Count > 0)
            {
                rows.Add(PaletteRow.Header(name));
                rows.AddRange(group);
            }
        }

        await UiThread.InvokeAsync(_queryBox.DispatcherQueue, () =>
        {
            if (_queryBox.Text.Trim() != query) return;
            _status.Text = string.Empty;
            _status.Visibility = Visibility.Collapsed;
            var prior = _results.SelectedItem as PaletteRow;
            _results.ItemsSource = rows;
            if (rows.Count == 0)
            {
                return;
            }

            var index = Math.Max(0, rows.FindIndex(row => !row.IsHeader));
            if (prior is not null)
            {
                index = rows.FindIndex(row => row.Matches(prior));
                if (index < 0)
                {
                    index = Math.Min(Math.Max(_results.SelectedIndex, 0), rows.Count - 1);
                }
                if (rows[index].IsHeader)
                {
                    index = Math.Max(0, rows.FindIndex(row => !row.IsHeader));
                }
            }

            _results.SelectedIndex = Math.Clamp(index, 0, rows.Count - 1);
        });
    }
}

public sealed record PaletteRow(
    string Title, string Kind, PaletteSelection? Selection, string Icon = "", string Shortcut = "", bool IsHeader = false)
{
    public static PaletteRow Header(string title) => new(title, string.Empty, null, IsHeader: true);

    public string Display => $"{Title}  —  {Kind}";

    public bool Matches(PaletteRow other) =>
        Equals(Selection, other.Selection) && IsHeader == other.IsHeader && Title == other.Title;
}

public abstract record PaletteSelection
{
    public sealed record Command(string Id) : PaletteSelection;
    public sealed record Search(string ProjectId, string? TaskId) : PaletteSelection;
    public sealed record Module(string ProjectId, string ModuleId) : PaletteSelection;
    public sealed record Setting(string Key) : PaletteSelection;
}

public sealed record SearchHit(string Label, string Kind, string ProjectId, string? TaskId);

internal static class PaletteCommands
{
    internal sealed record Entry(string Id, string Label, string Hint, bool BoardOnly = false, bool HomeOnly = false)
    {
        public string Glyph => Id switch
        {
            "projects" => "\uea32",
            "project-picker" => "\ueb7a",
            "manage-projects" => "\ue909",
            "settings" => "\uf00f",
            "connectors" or "run-connectors" => "\ue895",
            "frame" => "\ue951",
            "theme" => "\ued12",
            "project-settings" => "\uf00f",
            "change-icon" => "\ue849",
            "rename-project" => "\uef5d",
            "export-project" => "\ue0ef",
            "import" => "\ue111",
            "export" => "\ue0ef",
            "new-project" => "\ue8ed",
            "new-task" => "\ue00d",
            "sample" => "\ue64d",
            "archived" => "\ue085",
            "refresh-board" => "\ue171",
            "sidebar" => "\uec9a",
            "new-module" => "\ueadb",
            "archive-project" => "\ue085",
            "layout-kanban" => "\ue235",
            "layout-list" => "\ueb7a",
            "task-done" => "\ue460",
            "task-release" => "\ue72b",
            "task-rename" => "\uef5d",
            "task-pin" => "\uee75",
            "task-add-link" => "\ueb68",
            "task-archive" => "\ue085",
            "task-delete" => "\ue66d",
            "shortcuts" => "\ue765",
            "task-next-lane" => "\ue141",
            "task-prev-lane" => "\ue115",
            _ when Id.StartsWith("task-lane-", StringComparison.Ordinal) => "\ue141",
            _ when Id.StartsWith("task-priority-", StringComparison.Ordinal) => "\ue7c1",
            _ when Id.StartsWith("filter-", StringComparison.Ordinal) => "\ue8a7",
            _ when Id.StartsWith("tab-", StringComparison.Ordinal) => "\uea32",
            _ => string.Empty,
        };
    }

    internal static readonly string[] Priorities = ["none", "low", "medium", "high", "urgent"];

    internal static string Title(string value) => char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>Commands for the current page; task commands show only while a task is selected.</summary>
    internal static IReadOnlyList<Entry> ForContext(bool onBoard, TaskSummary? task = null, IReadOnlyList<LaneSummary>? lanes = null)
    {
        var list = new List<Entry>
        {
            new("projects", "Go to home", "Navigation"),
            new("project-picker", "All projects…", "Navigation"),
            new("manage-projects", "Manage projects…", "Navigation", HomeOnly: true),
            new("settings", "Settings…", "App"),
            new("shortcuts", "Keyboard shortcuts…", "App"),
            new("about", "About OpenBoard for Windows", "App"),
            new("connectors", "Show connectors…", "App"),
            new("run-connectors", "Run all connectors", "App"),
            new("frame", "Toggle page frame", "Appearance"),
            new("sidebar", "Hide or show sidebar", "View"),
            new("theme", "Edit theme…", "Appearance", BoardOnly: true),
            new("project-settings", "Project settings…", "Project", BoardOnly: true),
            new("change-icon", "Change project icon…", "Project", BoardOnly: true),
            new("rename-project", "Rename project…", "Project", BoardOnly: true),
            new("export-project", "Export project…", "Project", BoardOnly: true),
            new("sample", "Load sample data", "Import", HomeOnly: true),
            new("import", "Import JSON…", "Data", HomeOnly: true),
            new("export", "Export JSON…", "Data", HomeOnly: true),
            new("new-project", "New project", "Home"),
        };
        if (onBoard)
        {
            list.Add(new("new-task", "New task", "Board", BoardOnly: true));
            list.Add(new("archived", "Archived tasks…", "Board", BoardOnly: true));
            list.Add(new("refresh-board", "Refresh board", "Board", BoardOnly: true));
            list.Add(new("new-module", "New module…", "Project", BoardOnly: true));
            list.Add(new("archive-project", "Archive project", "Project", BoardOnly: true));
            list.Add(new("layout-kanban", "Show work items as Kanban", "View", BoardOnly: true));
            list.Add(new("layout-list", "Show work items as list", "View", BoardOnly: true));
            foreach (var tab in new[] { "Overview", "Board", "Modules", "Labels" })
            {
                list.Add(new($"tab-{tab.ToLowerInvariant()}", $"Go to {tab}", "Navigation", BoardOnly: true));
            }
        }

        if (onBoard && task is not null)
        {
            list.Add(new("task-done", "Mark task done", "Task", BoardOnly: true));
            if (task.HeldByAgent) list.Add(new("task-release", "Release task from agent", "Task", BoardOnly: true));
            list.Add(new("task-rename", "Rename task", "Task", BoardOnly: true));
            list.Add(new("task-pin", "Pin or unpin task", "Task", BoardOnly: true));
            list.Add(new("task-add-link", "Add link…", "Task", BoardOnly: true));
            list.Add(new("task-next-lane", "Move task to next lane", "Task", BoardOnly: true));
            list.Add(new("task-prev-lane", "Move task to previous lane", "Task", BoardOnly: true));
            list.Add(new("task-archive", "Archive task", "Task", BoardOnly: true));
            list.Add(new("task-delete", "Delete task…", "Task", BoardOnly: true));
        }

        // Appended last so Enter on a short query still picks the long-standing commands first.
        if (onBoard)
        {
            if (task is not null)
            {
                foreach (var lane in (lanes ?? []).OrderBy(lane => lane.SortOrder).Where(lane => lane.Id != task.LaneId))
                {
                    list.Add(new($"task-lane-{lane.Id}", $"Move task to {lane.Name}", "Task", BoardOnly: true));
                }

                foreach (var p in Priorities.Where(p => p != task.Priority))
                {
                    list.Add(new($"task-priority-{p}", $"Set task priority to {Title(p)}", "Task", BoardOnly: true));
                }
            }

            foreach (var p in Priorities)
            {
                list.Add(new($"filter-priority-{p}", $"Filter by {Title(p)} priority", "Filter", BoardOnly: true));
            }

            list.Add(new("filter-hide-done", "Filter: hide done", "Filter", BoardOnly: true));
            list.Add(new("filter-due-soon", "Filter: due soon", "Filter", BoardOnly: true));
            list.Add(new("filter-clear", "Clear all filters", "Filter", BoardOnly: true));
        }

        return list.Where(entry => onBoard ? !entry.HomeOnly : !entry.BoardOnly).ToList();
    }

    internal static bool Matches(string query, Entry command)
    {
        var q = query.ToLowerInvariant();
        return command.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
            || command.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
            || command.Hint.Contains(q, StringComparison.OrdinalIgnoreCase);
    }
}
