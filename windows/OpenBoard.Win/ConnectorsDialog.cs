using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>
/// Settings › Connectors, laid out like the Mac app's (ConnectorsSettings.swift): every installed connector with how it
/// is doing, an on/off switch, how it runs, Run now or Stop, and its log and permissions. Polls the core's change
/// counter once a second while open and redraws only when it moves.
/// </summary>
public sealed class ConnectorsDialog : ContentDialog
{
    private readonly string _store;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly StackPanel _list = new() { Spacing = 20 };
    private readonly TextBlock _message = DialogChrome.LiveHint();
    private readonly Button _runAll = new() { Content = "Run all" };
    private readonly TextBlock _elsewhere = DialogChrome.Hint(
        "Another program is running connectors for this store (openboard connector serve), so they do not run here.");
    private readonly HashSet<string> _showingLog = [];
    private readonly HashSet<string> _showingPermissions = [];
    private IReadOnlyList<ConnectorInfo> _connectors = [];
    private bool _runsHere = true;
    private bool _busy;
    private bool _drawn;
    private ulong _generation;
    private bool _syncOn;
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();

    public ConnectorsDialog(string storePath)
    {
        _store = storePath;
        Title = "Connectors";
        CloseButtonText = "Close";

        _runAll.Click += async (_, _) => await RunAsync(() =>
        {
            foreach (var connector in _connectors.Where(ConnectorText.CanRunAll)) StoreClient.ConnectorRunNow(_store, connector.Id);
        });
        _elsewhere.Visibility = Visibility.Collapsed;

        Content = DialogChrome.Scroll(new StackPanel
        {
            Spacing = 16,
            Children =
            {
                _list,
                _elsewhere,
                _runAll,
                _message,
                DialogChrome.Hint(
                    "A connector is a program in a folder, with a connector.json that says what it asks for. It runs as you, " +
                    "with only the permissions you agreed to. Add, remove and set up connectors with the openboard command for now."),
            },
        });

        Opened += async (_, _) =>
        {
            await RefreshAsync(force: true);
            _poll.Start();
        };
        Closed += (_, _) => _poll.Stop();
        _poll.Tick += async (_, _) => await RefreshAsync(force: false);
    }

    private async Task RefreshAsync(bool force)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var load = await Task.Run(() =>
            {
                var generation = StoreClient.ConnectorsGeneration(_store);
                if (!force && _drawn && generation == _generation) return null;
                var runsHere = StoreClient.ConnectorsStart(_store); // already running: true again
                var connectors = StoreClient.Connectors(_store);
                var syncOn = false;
                try { syncOn = StoreClient.SyncStatus(_store).Enabled; } catch { /* no sync in this DLL: nothing to warn about */ }
                var names = StoreClient.LoadAllProjects(_store).ToDictionary(project => project.Id, project => project.Name);
                return new { generation, runsHere, connectors, syncOn, names };
            });
            if (load is null) return;
            _generation = load.generation;
            _runsHere = load.runsHere;
            _connectors = load.connectors;
            _syncOn = load.syncOn;
            _names = load.names;
            Draw(_syncOn, _names);
            _drawn = true;
        }
        catch (Exception error)
        {
            _message.Text = $"Could not read connectors: {error.Message}";
        }
        finally
        {
            _busy = false;
        }
    }

    private void Draw(bool syncOn, IReadOnlyDictionary<string, string> projectNames)
    {
        // A redraw replaces every control, so remember which one had focus and give it back.
        var focused = (FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement)?.Tag as string;
        _list.Children.Clear();
        if (_connectors.Count == 0)
        {
            _list.Children.Add(DialogChrome.Hint(
                "No connectors. Connectors keep OpenBoard in step with the services you use. " +
                "Add one from its folder with: openboard connector add FOLDER"));
        }

        foreach (var connector in _connectors) _list.Children.Add(Section(connector, syncOn, projectNames));
        _runAll.Visibility = _connectors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _runAll.IsEnabled = _runsHere && _connectors.Any(ConnectorText.CanRunAll);
        _elsewhere.Visibility = _runsHere ? Visibility.Collapsed : Visibility.Visible;
        if (focused is not null) Find(_list, focused)?.Focus(FocusState.Programmatic);
    }

    private static Control? Find(DependencyObject root, string tag)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Control { Tag: string t } control && t == tag && control.IsEnabled) return control;
            if (Find(child, tag) is { } found) return found;
        }

        return null;
    }

    private StackPanel Section(ConnectorInfo connector, bool syncOn, IReadOnlyDictionary<string, string> projectNames)
    {
        var id = connector.Id;
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(DialogChrome.Section($"{connector.Name} {connector.Version}"));

        var summary = DialogChrome.Hint(ConnectorText.Summary(connector, DateTimeOffset.UtcNow));
        if (connector.Attention.Length > 0) summary.Text = $"Needs a look: {summary.Text}";
        section.Children.Add(summary);
        if (connector.Running)
            section.Children.Add(new ProgressBar { IsIndeterminate = connector.Progress is null, Value = (connector.Progress ?? 0) * 100, Maximum = 100 });
        if (connector.Question is { } question)
            section.Children.Add(DialogChrome.Hint($"{question.Title} {question.Message}".Trim()));
        if (ConnectorText.SyncWarning(connector, syncOn) is { } warning)
            section.Children.Add(DialogChrome.Hint($"Warning: {warning}"));

        var on = new ToggleSwitch { IsOn = connector.Enabled, Header = "Turn on", Tag = $"{id}:on" };
        AutomationProperties.SetName(on, $"Turn {connector.Name} on");
        on.Toggled += async (_, _) =>
        {
            if (on.IsOn == connector.Enabled) return;
            await RunAsync(() => StoreClient.ConnectorSetEnabled(_store, id, on.IsOn));
        };
        section.Children.Add(on);
        section.Children.Add(DialogChrome.Hint(ConnectorText.ModeTitle(connector)));

        if (connector.Mode == "schedule")
        {
            var every = new TextBox
            {
                Header = $"Run every (fastest {connector.Fastest}; empty for the connector's own)",
                Text = connector.Every == connector.Fastest ? string.Empty : connector.Every,
                PlaceholderText = "5m, or a cron line",
                Tag = $"{id}:every",
            };
            var set = new Button { Content = "Set schedule", Tag = $"{id}:set" };
            async Task Apply() => await RunAsync(() => StoreClient.ConnectorSetEvery(_store, id, every.Text.Trim()));
            set.Click += async (_, _) => await Apply();
            every.KeyDown += async (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Apply(); }
            };
            DialogChrome.StyleField(every);
            section.Children.Add(DialogChrome.EnsureLabeled(every));
            section.Children.Add(set);
        }

        if (connector.Missing.Count > 0)
            section.Children.Add(DialogChrome.Hint($"Needs {string.Join(", ", connector.Missing)} before it can run."));
        var projects = connector.Projects.Select(p => projectNames.GetValueOrDefault(p, p)).ToList();
        if (projects.Count > 0) section.Children.Add(DialogChrome.Hint($"On for: {string.Join(", ", projects)}"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (connector.Running)
        {
            var stop = new Button { Content = "Stop", Tag = $"{id}:stop" };
            AutomationProperties.SetName(stop, $"Stop {connector.Name}");
            stop.Click += async (_, _) => await RunAsync(() => StoreClient.ConnectorStopRun(_store, id));
            buttons.Children.Add(stop);
        }
        else
        {
            var run = new Button { Content = "Run now", Tag = $"{id}:run", IsEnabled = connector.Missing.Count == 0 && _runsHere };
            AutomationProperties.SetName(run, $"Run {connector.Name} now");
            run.Click += async (_, _) => await RunAsync(() => StoreClient.ConnectorRunNow(_store, id));
            buttons.Children.Add(run);
        }

        var showLog = new Button { Content = _showingLog.Contains(id) ? "Hide log" : "Show log", Tag = $"{id}:log" };
        AutomationProperties.SetName(showLog, $"{showLog.Content} for {connector.Name}");
        showLog.Click += (_, _) => { Toggle(_showingLog, id); Draw(_syncOn, _names); };
        var showPermissions = new Button { Content = _showingPermissions.Contains(id) ? "Hide permissions" : "Show permissions", Tag = $"{id}:perm" };
        AutomationProperties.SetName(showPermissions, $"{showPermissions.Content} for {connector.Name}");
        showPermissions.Click += (_, _) => { Toggle(_showingPermissions, id); Draw(_syncOn, _names); };
        var folder = new Button { Content = "Show folder", Tag = $"{id}:folder" };
        AutomationProperties.SetName(folder, $"Show the folder of {connector.Name}");
        folder.Click += async (_, _) => await OpenFolderAsync(connector.Folder);
        buttons.Children.Add(showLog);
        buttons.Children.Add(showPermissions);
        buttons.Children.Add(folder);
        section.Children.Add(buttons);

        if (_showingPermissions.Contains(id))
            section.Children.Add(DialogChrome.Hint(connector.Permissions.Count == 0
                ? "It asks for no permissions."
                : string.Join('\n', connector.Permissions.Select(p => p.Means))));
        if (_showingLog.Contains(id))
        {
            var log = new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 160, Text = "Loading…" };
            AutomationProperties.SetName(log, $"{connector.Name} log");
            DialogChrome.StyleField(log);
            ScrollViewer.SetVerticalScrollBarVisibility(log, ScrollBarVisibility.Auto);
            log.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono");
            section.Children.Add(log);
            _ = Task.Run(() => StoreClient.ConnectorLog(_store, id)).ContinueWith(
                task => DispatcherQueue.TryEnqueue(() => log.Text = task.IsCompletedSuccessfully
                    ? (task.Result.Length == 0 ? "Nothing logged yet." : task.Result)
                    : $"Could not read the log: {task.Exception?.GetBaseException().Message}"));
        }

        if (connector.Homepage.Length > 0 && Uri.TryCreate(connector.Homepage, UriKind.Absolute, out var home) && home.Scheme == Uri.UriSchemeHttps)
            section.Children.Add(new HyperlinkButton { Content = "Homepage", NavigateUri = home, Tag = $"{id}:home" });
        return section;
    }

    private static void Toggle(HashSet<string> set, string id)
    {
        if (!set.Remove(id)) set.Add(id);
    }

    /// <summary>Runs a core call off the UI thread, shows a refusal as the message, and redraws.</summary>
    private async Task RunAsync(Action call)
    {
        try
        {
            _message.Text = string.Empty;
            await Task.Run(call);
        }
        catch (Exception error)
        {
            _message.Text = error.Message;
        }

        await RefreshAsync(force: true);
    }

    private async Task OpenFolderAsync(string folder)
    {
        try
        {
            var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
            if (!await Windows.System.Launcher.LaunchFolderAsync(storageFolder)) _message.Text = "Could not open the folder.";
        }
        catch (Exception error)
        {
            _message.Text = $"Could not open the folder: {error.Message}";
        }
    }
}
