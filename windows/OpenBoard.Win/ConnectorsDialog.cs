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
/// is doing, an on/off switch, Run now or Stop, and under "Settings and options" its schedule, settings, Validate,
/// actions, log, permissions, Reset and Remove. Add connector shows what a connector asks for before adding it. Polls
/// the core's change counter once a second while open and redraws only when it moves.
/// </summary>
public sealed class ConnectorsDialog : ContentDialog
{
    private readonly string _store;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly StackPanel _list = new() { Spacing = 20 };
    private readonly StackPanel _proposalPanel = new() { Spacing = 8 };
    private readonly TextBlock _message = DialogChrome.LiveHint();
    private readonly Button _runAll = new() { Content = "Run all" };
    private readonly Button _add = new() { Content = "Add connector…" };
    private readonly TextBlock _elsewhere = DialogChrome.Hint(
        "Another program is running connectors for this store (openboard connector serve), so they do not run here.");

    // What the screen remembers between redraws (a redraw rebuilds every control).
    private readonly HashSet<string> _showingLog = [];
    private readonly HashSet<string> _showingPermissions = [];
    private readonly HashSet<string> _expanded = [];
    private readonly HashSet<string> _customEvery = [];
    private readonly HashSet<string> _replacing = []; // "id\nkey" of secrets being replaced
    private readonly HashSet<string> _loadingOptions = [];
    private readonly Dictionary<string, string> _refused = []; // "id\nkey" (or "id\n:every") -> the core's reason
    private readonly Dictionary<string, ConnectorAnswer> _answers = [];
    private readonly Dictionary<string, string> _working = []; // id -> "check", an action id, "remove" or "reset"
    private readonly Dictionary<string, IReadOnlyList<ConnectorOption>> _options = []; // "id\nname"
    private readonly Dictionary<string, string> _optionsError = [];
    private (string Id, string Kind)? _confirming;
    private ConnectorProposal? _proposal;
    private string _proposalFolder = string.Empty;

    private IReadOnlyList<ConnectorInfo> _connectors = [];
    private IReadOnlyList<ProjectSummary> _projects = [];
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private bool _syncOn;
    private bool _runsHere = true;
    private bool _busy;
    private bool _drawn;
    private ulong _generation;

    public ConnectorsDialog(string storePath)
    {
        _store = storePath;
        Title = "Connectors";
        CloseButtonText = "Close";

        _runAll.Click += async (_, _) => await RunAsync(() =>
        {
            foreach (var connector in _connectors.Where(ConnectorText.CanRunAll)) StoreClient.ConnectorRunNow(_store, connector.Id);
        });
        _add.Click += async (_, _) => await ChooseAsync();
        _elsewhere.Visibility = Visibility.Collapsed;

        Content = DialogChrome.Scroll(new StackPanel
        {
            Spacing = 16,
            Children =
            {
                _proposalPanel,
                _list,
                _elsewhere,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _add, _runAll } },
                _message,
                DialogChrome.Hint(
                    "A connector is a program in a folder, with a connector.json that says what it asks for. It runs as you, " +
                    "with only the permissions you agreed to."),
            },
        }, maxHeight: 520);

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
        // Redrawing would replace the box someone is typing in.
        if (!force && IsEditing()) return;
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
                var projects = StoreClient.LoadAllProjects(_store);
                return new { generation, runsHere, connectors, syncOn, projects };
            });
            if (load is null) return;
            _generation = load.generation;
            _runsHere = load.runsHere;
            _connectors = load.connectors;
            _syncOn = load.syncOn;
            _projects = load.projects;
            _names = load.projects.ToDictionary(project => project.Id, project => project.Name);
            Draw();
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

    private bool IsEditing() =>
        FocusManager.GetFocusedElement(XamlRoot) is FrameworkElement { Tag: string tag } and (TextBox or PasswordBox)
        && (tag.Contains(":f:") || tag.EndsWith(":every", StringComparison.Ordinal));

    private void Draw()
    {
        // A redraw replaces every control, so remember which one had focus (and what was typed in it) and give both back.
        var focusedElement = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
        var focused = focusedElement?.Tag as string;
        var typed = (focusedElement as TextBox)?.Text;
        var caret = (focusedElement as TextBox)?.SelectionStart ?? 0;

        _list.Children.Clear();
        DrawProposal();
        if (_connectors.Count == 0 && _proposal is null)
        {
            _list.Children.Add(DialogChrome.Hint(
                "No connectors. Connectors keep OpenBoard in step with the services you use. Add one from its folder."));
        }

        foreach (var connector in _connectors) _list.Children.Add(Section(connector));
        _runAll.Visibility = _connectors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _runAll.IsEnabled = _runsHere && _connectors.Any(ConnectorText.CanRunAll);
        _elsewhere.Visibility = _runsHere ? Visibility.Collapsed : Visibility.Visible;
        if (focused is not null && Find(_list, focused) is { } again)
        {
            if (typed is not null && again is TextBox box && box.Text != typed) { box.Text = typed; box.SelectionStart = caret; }
            again.Focus(FocusState.Programmatic);
        }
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

    // ---- Add: what a connector asks for, before it is added --------------------------------------------------------

    private async Task ChooseAsync()
    {
        _message.Text = string.Empty;
        string? folder;
        try { folder = await ConnectorFields.Pick(folder: true); }
        catch (Exception error) { _message.Text = $"Could not open the folder picker: {error.Message}"; return; }
        if (folder is null) return;
        try
        {
            _proposal = await Task.Run(() => StoreClient.ConnectorInspect(_store, folder));
            _proposalFolder = folder;
        }
        catch (Exception error)
        {
            _proposal = null;
            _message.Text = error.Message;
        }

        Draw();
        if (_proposal is not null) Find(_proposalPanel, "proposal:cancel")?.Focus(FocusState.Programmatic);
    }

    private void DrawProposal()
    {
        _proposalPanel.Children.Clear();
        if (_proposal is not { } p) return;
        var update = p.InstalledVersion is not null;
        _proposalPanel.Children.Add(DialogChrome.Section(update ? $"Update {p.Name}?" : $"Add {p.Name}?"));
        var version = update ? $"Version {p.InstalledVersion} → {p.Version}" : $"Version {p.Version}";
        _proposalPanel.Children.Add(DialogChrome.Hint(p.Author.Length > 0 ? $"{version} by {p.Author}" : version));
        _proposalPanel.Children.Add(new TextBlock { Text = update ? "It keeps its settings. It will be able to:" : "It will be able to:" });
        foreach (var permission in p.Permissions)
            _proposalPanel.Children.Add(new TextBlock
            {
                Text = (permission.IsNew && update ? "New: " : "• ") + permission.Means,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 0, 0, 0),
            });
        _proposalPanel.Children.Add(DialogChrome.Hint("It runs as a program on this PC, as you. Add connectors only from people you trust."));
        var confirm = new Button { Content = update ? "Update" : "Add connector", Tag = "proposal:add" };
        var cancel = new Button { Content = "Cancel", Tag = "proposal:cancel" };
        confirm.Click += async (_, _) =>
        {
            var folder = _proposalFolder;
            _proposal = null;
            try
            {
                var added = await Task.Run(() => StoreClient.ConnectorAdd(_store, folder));
                _expanded.Add(added.Id);
            }
            catch (Exception error) { _message.Text = error.Message; }

            await RefreshAsync(force: true);
        };
        cancel.Click += (_, _) => { _proposal = null; Draw(); _add.Focus(FocusState.Programmatic); };
        _proposalPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirm, cancel } });
    }

    // ---- One connector ----------------------------------------------------------------------------------------------

    private StackPanel Section(ConnectorInfo connector)
    {
        var id = connector.Id;
        var working = _working.GetValueOrDefault(id);
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(DialogChrome.Section($"{connector.Name} {connector.Version}"));

        var summary = DialogChrome.Hint(ConnectorText.Summary(connector, DateTimeOffset.UtcNow));
        if (connector.Attention.Length > 0) summary.Text = $"Needs a look: {summary.Text}";
        section.Children.Add(summary);
        if (connector.Running)
            section.Children.Add(new ProgressBar { IsIndeterminate = connector.Progress is null, Value = (connector.Progress ?? 0) * 100, Maximum = 100 });
        if (ConnectorText.SyncWarning(connector, _syncOn) is { } warning)
            section.Children.Add(DialogChrome.Hint($"Warning: {warning}"));
        if (connector.Question is { } question && !connector.Running) section.Children.Add(Question(connector, question, working));

        var on = new ToggleSwitch { IsOn = connector.Enabled, Header = "Turn on", Tag = $"{id}:on" };
        AutomationProperties.SetName(on, $"Turn {connector.Name} on");
        on.Toggled += async (_, _) =>
        {
            if (on.IsOn == connector.Enabled) return;
            var enabled = on.IsOn; // WinUI controls are read on the UI thread only, never inside Task.Run
            await RunAsync(() => StoreClient.ConnectorSetEnabled(_store, id, enabled));
        };
        section.Children.Add(on);
        section.Children.Add(DialogChrome.Hint(ConnectorText.ModeTitle(connector)));

        if (connector.Running)
        {
            var stop = new Button { Content = "Stop", Tag = $"{id}:stop" };
            AutomationProperties.SetName(stop, $"Stop {connector.Name}");
            stop.Click += async (_, _) => await RunAsync(() => StoreClient.ConnectorStopRun(_store, id));
            section.Children.Add(stop);
        }
        else
        {
            var run = new Button { Content = "Run now", Tag = $"{id}:run", IsEnabled = connector.Missing.Count == 0 && _runsHere };
            AutomationProperties.SetName(run, $"Run {connector.Name} now");
            run.Click += async (_, _) => await RunAsync(() => StoreClient.ConnectorRunNow(_store, id));
            section.Children.Add(run);
        }

        var details = new StackPanel { Spacing = 12, Padding = new Thickness(0, 8, 0, 0) };
        var expander = new Expander
        {
            Header = "Settings and options",
            Content = details,
            IsExpanded = _expanded.Contains(id) || connector.Attention.Length > 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Tag = $"{id}:expander",
        };
        AutomationProperties.SetName(expander, $"Settings and options of {connector.Name}");
        expander.Expanding += (_, _) => _expanded.Add(id);
        expander.Collapsed += (_, _) => _expanded.Remove(id);
        section.Children.Add(expander);

        foreach (var field in connector.Settings)
            details.Children.Add(ConnectorFields.Build(FieldContext(connector, field)));
        if (connector.Mode == "schedule") details.Children.Add(EveryPicker(connector));
        if (connector.Missing.Count > 0)
            details.Children.Add(DialogChrome.Hint($"Needs {string.Join(", ", connector.Missing)} before it can run."));
        var projects = connector.Projects.Select(p => _names.GetValueOrDefault(p, p)).ToList();
        if (projects.Count > 0) details.Children.Add(DialogChrome.Hint($"On for: {string.Join(", ", projects)}"));

        if (_answers.GetValueOrDefault(id) is { } answer)
            details.Children.Add(DialogChrome.Hint(answer.Ok ? $"Done: {answer.Message}" : $"Problem: {answer.Message}"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (connector.Check)
        {
            var validate = new Button { Content = working == "check" ? "Validating…" : "Validate", Tag = $"{id}:check", IsEnabled = working is null };
            AutomationProperties.SetName(validate, $"Validate {connector.Name}");
            validate.Click += async (_, _) => await AnswerAsync(id, "check", () => StoreClient.ConnectorCheck(_store, id));
            buttons.Children.Add(validate);
        }

        foreach (var action in connector.Actions)
        {
            var button = new Button
            {
                Content = working == action.Id ? action.Label.Replace("…", "") + "…" : action.Label,
                Tag = $"{id}:action:{action.Id}",
                IsEnabled = working is null && !connector.Running,
            };
            AutomationProperties.SetName(button, $"{action.Label.Replace("…", "")} for {connector.Name}");
            button.Click += async (_, _) =>
            {
                string? input = null;
                if (action.Input.Length > 0)
                {
                    input = await ConnectorFields.Pick(folder: action.Input == "folder");
                    if (input is null) return;
                }

                await AnswerAsync(id, action.Id, () => StoreClient.ConnectorRunAction(_store, id, action.Id, input));
            };
            buttons.Children.Add(button);
        }

        if (buttons.Children.Count > 0) details.Children.Add(buttons);

        var more = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        more.Children.Add(Toggler(connector, _showingLog, "log", "Show log", "Hide log"));
        more.Children.Add(Toggler(connector, _showingPermissions, "perm", "Show permissions", "Hide permissions"));
        var folder = new Button { Content = "Show folder", Tag = $"{id}:folder" };
        AutomationProperties.SetName(folder, $"Show the folder of {connector.Name}");
        folder.Click += async (_, _) => await OpenFolderAsync(connector.Folder);
        more.Children.Add(folder);
        details.Children.Add(more);

        if (_showingPermissions.Contains(id))
            details.Children.Add(DialogChrome.Hint(connector.Permissions.Count == 0
                ? "It asks for no permissions."
                : string.Join('\n', connector.Permissions.Select(p => p.Means))));
        if (_showingLog.Contains(id)) details.Children.Add(LogBox(connector));

        if (connector.Homepage.Length > 0 && Uri.TryCreate(connector.Homepage, UriKind.Absolute, out var home) && home.Scheme == Uri.UriSchemeHttps)
            details.Children.Add(new HyperlinkButton { Content = "Homepage", NavigateUri = home, Tag = $"{id}:home" });

        details.Children.Add(DangerRow(connector, working));
        return section;
    }

    private ConnectorFieldContext FieldContext(ConnectorInfo connector, ConnectorField field)
    {
        var id = connector.Id;
        var key = $"{id}\n{field.Key}";
        var optionsKey = $"{id}\n{field.OptionsFrom}";
        string? error = _refused.GetValueOrDefault(key);
        if (error is null && _answers.GetValueOrDefault(id) is { Ok: false } answer && answer.Setting == field.Key) error = answer.Message;
        if (error is null && connector.LastRun is { Error.Length: > 0 } run && run.Setting == field.Key) error = run.Error;
        return new ConnectorFieldContext(
            connector, field, connector.ValueOf(field.Key), null, error, _projects,
            _options.GetValueOrDefault(optionsKey), _loadingOptions.Contains(optionsKey), _optionsError.GetValueOrDefault(optionsKey),
            _replacing.Contains(key),
            Save: async json =>
            {
                _refused.Remove(key);
                try { await Task.Run(() => StoreClient.ConnectorSetValue(_store, id, field.Key, json)); }
                catch (Exception e) { _refused[key] = e.Message; }

                await RefreshAsync(force: true);
            },
            LoadOptions: async () =>
            {
                _loadingOptions.Add(optionsKey);
                _optionsError.Remove(optionsKey);
                Draw();
                try { _options[optionsKey] = await Task.Run(() => StoreClient.ConnectorOptions(_store, id, field.OptionsFrom)); }
                catch (Exception e) { _optionsError[optionsKey] = e.Message; }

                _loadingOptions.Remove(optionsKey);
                Draw();
            },
            SetReplacing: on =>
            {
                if (on) _replacing.Add(key); else _replacing.Remove(key);
                Draw();
            });
    }

    /// <summary>How often or when a scheduled connector runs: its own pace, a slower one, or a cron line (Custom…).</summary>
    private UIElement EveryPicker(ConnectorInfo connector)
    {
        const string Custom = "custom";
        var id = connector.Id;
        var panel = new StackPanel { Spacing = 6 };
        var showsCustom = _customEvery.Contains(id) || ConnectorForm.IsCustom(connector);
        var combo = new ComboBox { Header = "How often", Tag = $"{id}:pace", MinWidth = 240 };
        foreach (var (value, label) in ConnectorForm.Choices(connector)) combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        combo.Items.Add(new ComboBoxItem { Content = "Custom…", Tag = Custom });
        combo.SelectedIndex = showsCustom
            ? combo.Items.Count - 1
            : combo.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == connector.Every);
        DialogChrome.StyleCombo(combo);
        var shown = combo.SelectedIndex;
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedIndex == shown || combo.SelectedItem is not ComboBoxItem { Tag: string pace }) return;
            shown = combo.SelectedIndex;
            _refused.Remove($"{id}\n:every");
            if (pace == Custom) { _customEvery.Add(id); Draw(); return; }
            _customEvery.Remove(id);
            await SetEveryAsync(connector, pace);
        };
        panel.Children.Add(DialogChrome.EnsureLabeled(combo));

        if (showsCustom)
        {
            var box = new TextBox { Header = "Schedule", Text = connector.Every, PlaceholderText = "0 9 * * 1-5 or 2h", Tag = $"{id}:every" };
            DialogChrome.StyleField(box);
            box.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono");
            var saved = box.Text;
            async Task Commit()
            {
                if (box.Text == saved) return;
                saved = box.Text;
                await SetEveryAsync(connector, box.Text);
            }

            Ime.OnKeyDown(box, async (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Commit(); }
            });
            box.LostFocus += async (_, _) => await Commit();
            panel.Children.Add(DialogChrome.EnsureLabeled(box));
            panel.Children.Add(DialogChrome.Hint(
                "A duration (30m, 2h) or a cron line in local time: minute, hour, day, month, weekday, like 0 9 * * 1-5 for weekdays at 9, or @daily."));
        }

        if (_refused.GetValueOrDefault($"{id}\n:every") is { } refused) panel.Children.Add(DialogChrome.Hint($"Problem: {refused}"));
        if (connector.NextRun is { } next) panel.Children.Add(DialogChrome.Hint($"Next run {ConnectorForm.NextRun(next, DateTimeOffset.UtcNow)}"));
        return panel;
    }

    private async Task SetEveryAsync(ConnectorInfo connector, string text)
    {
        try { await Task.Run(() => StoreClient.ConnectorSetEvery(_store, connector.Id, ConnectorForm.EveryToSave(connector, text))); }
        catch (Exception e) { _refused[$"{connector.Id}\n:every"] = e.Message; }

        await RefreshAsync(force: true);
    }

    /// <summary>A connector's question after a run: its message and one button per choice.</summary>
    private UIElement Question(ConnectorInfo connector, ConnectorQuestion question, string? working)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = question.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (question.Message.Length > 0) panel.Children.Add(DialogChrome.Hint(question.Message));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var choice in question.Choices)
        {
            var button = new Button
            {
                Content = working == choice.Action ? $"{choice.Label}…" : choice.Label,
                Tag = $"{connector.Id}:choice:{choice.Action}",
                IsEnabled = working is null,
            };
            AutomationProperties.SetName(button, $"{choice.Label}: {question.Title}");
            button.Click += async (_, _) =>
            {
                _answers.Remove(connector.Id);
                await AnswerAsync(connector.Id, choice.Action, () => StoreClient.ConnectorRunAction(_store, connector.Id, choice.Action, null), shownOnlyWhenFailed: true);
            };
            row.Children.Add(button);
        }

        panel.Children.Add(row);
        return panel;
    }

    /// <summary>Runs a question to the program (Validate, an action, a choice) off the UI thread and shows its answer.</summary>
    private async Task AnswerAsync(string id, string what, Func<ConnectorAnswer> call, bool shownOnlyWhenFailed = false)
    {
        _working[id] = what;
        _answers.Remove(id);
        Draw();
        try
        {
            var answer = await Task.Run(call);
            if (!shownOnlyWhenFailed || !answer.Ok) _answers[id] = answer;
        }
        catch (Exception error)
        {
            _answers[id] = new ConnectorAnswer { Ok = false, Message = error.Message };
        }

        _working.Remove(id);
        await RefreshAsync(force: true);
    }

    private Button Toggler(ConnectorInfo connector, HashSet<string> set, string tag, string show, string hide)
    {
        var button = new Button { Content = set.Contains(connector.Id) ? hide : show, Tag = $"{connector.Id}:{tag}" };
        AutomationProperties.SetName(button, $"{button.Content} for {connector.Name}");
        button.Click += (_, _) =>
        {
            if (!set.Remove(connector.Id)) set.Add(connector.Id);
            Draw();
        };
        return button;
    }

    private TextBox LogBox(ConnectorInfo connector)
    {
        var log = new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 160, Text = "Loading…" };
        AutomationProperties.SetName(log, $"{connector.Name} log");
        DialogChrome.StyleField(log);
        ScrollViewer.SetVerticalScrollBarVisibility(log, ScrollBarVisibility.Auto);
        log.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono");
        _ = Task.Run(() => StoreClient.ConnectorLog(_store, connector.Id)).ContinueWith(
            task => DispatcherQueue.TryEnqueue(() => log.Text = task.IsCompletedSuccessfully
                ? (task.Result.Length == 0 ? "Nothing logged yet." : task.Result)
                : $"Could not read the log: {task.Exception?.GetBaseException().Message}"));
        return log;
    }

    /// <summary>Reset and Remove, each behind a question next to the button, as Sync does for turning off.</summary>
    private UIElement DangerRow(ConnectorInfo connector, string? working)
    {
        var id = connector.Id;
        var panel = new StackPanel { Spacing = 8 };
        if (_confirming is { } c && c.Id == id)
        {
            var remove = c.Kind == "remove";
            var tidy = connector.OnRemove && connector.Missing.Count == 0 ? " It tidies up outside OpenBoard first, which can take a few seconds." : "";
            panel.Children.Add(DialogChrome.Hint(remove
                ? $"Remove {connector.Name}? Its settings and saved secrets on this PC are deleted. Work items it made stay.{tidy}"
                : $"Reset {connector.Name}? Its settings, saved secrets, and what it keeps on this PC (such as how far it has synced) are deleted, and it's turned off, as when it was just added. Work items stay.{tidy}"));
            var yes = new Button { Content = remove ? "Yes, remove" : "Yes, reset", Tag = $"{id}:confirm" };
            var no = new Button { Content = "Cancel", Tag = $"{id}:cancel" };
            yes.Click += async (_, _) =>
            {
                _confirming = null;
                _working[id] = c.Kind;
                Draw();
                string untidy;
                try
                {
                    untidy = await Task.Run(() => remove ? StoreClient.ConnectorRemove(_store, id) : StoreClient.ConnectorReset(_store, id));
                }
                catch (Exception error) { untidy = string.Empty; _message.Text = error.Message; }

                if (untidy.Length > 0)
                    _message.Text = $"{connector.Name} was {(remove ? "removed" : "reset")}, but it couldn't tidy up outside OpenBoard: {untidy}";
                _working.Remove(id);
                _answers.Remove(id);
                await RefreshAsync(force: true);
            };
            no.Click += (_, _) => { _confirming = null; Draw(); };
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { yes, no } });
            _ = DispatcherQueue.TryEnqueue(() => no.Focus(FocusState.Programmatic)); // the safe answer is the default
            return panel;
        }

        var reset = new Button { Content = working == "reset" ? "Resetting…" : "Reset…", Tag = $"{id}:reset", IsEnabled = working is null };
        var removeButton = new Button { Content = working == "remove" ? "Removing…" : "Remove…", Tag = $"{id}:remove", IsEnabled = working is null };
        AutomationProperties.SetName(reset, $"Reset {connector.Name}");
        AutomationProperties.SetName(removeButton, $"Remove {connector.Name}");
        reset.Click += (_, _) => { _confirming = (id, "reset"); Draw(); };
        removeButton.Click += (_, _) => { _confirming = (id, "remove"); Draw(); };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { reset, removeButton } });
        return panel;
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
