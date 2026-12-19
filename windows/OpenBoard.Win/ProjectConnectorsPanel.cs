using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>
/// Project Settings › Connectors, like the Mac app's ProjectConnectorsSection: each installed connector that works per
/// project, with a switch for this project and its project settings. These save at once, not with the dialog's Save.
/// Shows nothing when no installed connector has project settings.
/// </summary>
internal sealed class ProjectConnectorsPanel : StackPanel
{
    private readonly string _store;
    private readonly ProjectSummary _project;
    private readonly Dictionary<string, string> _refused = []; // "id\nkey"
    private readonly HashSet<string> _loadingOptions = [];
    private readonly Dictionary<string, IReadOnlyList<ConnectorOption>> _options = [];
    private readonly Dictionary<string, string> _optionsError = [];
    private readonly HashSet<string> _replacing = [];
    private readonly TextBlock _message = DialogChrome.LiveHint();

    private sealed record Group(ConnectorInfo Connector, ConnectorProjectInfo Chosen);

    private IReadOnlyList<Group> _groups = [];
    private IReadOnlyList<ProjectSummary> _projects = [];
    private Dictionary<string, IReadOnlyList<string>> _names = [];

    public ProjectConnectorsPanel(string storePath, ProjectSummary project)
    {
        _store = storePath;
        _project = project;
        Spacing = 10;
        Visibility = Visibility.Collapsed;
        Loaded += async (_, _) => await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        try
        {
            var load = await Task.Run(() =>
            {
                var connectors = StoreClient.Connectors(_store).Where(c => c.ProjectSettings.Count > 0).ToList();
                var groups = connectors.Select(c => new Group(c, StoreClient.ConnectorProject(_store, c.Id, _project.Id))).ToList();
                var kinds = connectors.SelectMany(c => c.ProjectSettings).Select(f => f.Kind).ToHashSet();
                var names = new Dictionary<string, IReadOnlyList<string>>();
                if (kinds.Contains("lane")) names["lane"] = StoreClient.LoadBoard(_store, _project.Id).Lanes.Select(l => l.Name).ToList();
                if (kinds.Contains("label") || kinds.Contains("module"))
                {
                    var context = StoreClient.LoadProjectContext(_store, _project.Id);
                    names["label"] = context.Labels.Select(l => l.Name).ToList();
                    names["module"] = context.Modules.Select(m => m.Name).ToList();
                }

                return (groups, names, projects: StoreClient.LoadAllProjects(_store));
            });
            _groups = load.groups;
            _names = load.names;
            _projects = load.projects;
            Draw();
        }
        catch (Exception error)
        {
            Children.Clear();
            Children.Add(DialogChrome.Hint($"Could not read connectors: {error.Message}"));
            Visibility = Visibility.Visible;
        }
    }

    private void Draw()
    {
        var focusedElement = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
        var focused = focusedElement?.Tag as string;
        var typed = (focusedElement as TextBox)?.Text;
        Children.Clear();
        Visibility = _groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_groups.Count == 0) return;

        Children.Add(DialogChrome.Section("Connectors"));
        Children.Add(DialogChrome.Hint("These save at once, not with Save."));
        foreach (var group in _groups) Children.Add(Section(group));
        Children.Add(_message);
        if (focused is not null && Find(this, focused) is { } again)
        {
            if (typed is not null && again is TextBox box && box.Text != typed) box.Text = typed;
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

    private UIElement Section(Group group)
    {
        var (connector, chosen) = group;
        var id = connector.Id;
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock { Text = $"Connector: {connector.Name}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var on = new ToggleSwitch { Header = connector.Name, IsOn = chosen.Enabled, Tag = $"{id}:project-on" };
        AutomationProperties.SetName(on, $"Turn {connector.Name} on for this project");
        on.Toggled += async (_, _) =>
        {
            if (on.IsOn == chosen.Enabled) return;
            try
            {
                _message.Text = string.Empty;
                var enabled = on.IsOn; // read on the UI thread, not inside Task.Run
                await Task.Run(() => StoreClient.ConnectorSetEnabled(_store, id, enabled, _project.Id));
            }
            catch (Exception error) { _message.Text = error.Message; }

            await ReloadAsync();
        };
        section.Children.Add(on);
        section.Children.Add(DialogChrome.Hint(chosen.Enabled ? ConnectorText.Summary(connector, DateTimeOffset.UtcNow) : "Off for this project"));
        if (chosen.Enabled)
        {
            foreach (var field in connector.ProjectSettings) section.Children.Add(ConnectorFields.Build(FieldContext(connector, chosen, field)));
            if (!connector.Enabled)
                section.Children.Add(DialogChrome.Hint($"{connector.Name} itself is off: turn it on in Settings › Connectors."));
        }

        return section;
    }

    private ConnectorFieldContext FieldContext(ConnectorInfo connector, ConnectorProjectInfo chosen, ConnectorField field)
    {
        var id = connector.Id;
        var key = $"{id}\n{field.Key}";
        var optionsKey = $"{id}\n{field.OptionsFrom}";
        var error = _refused.GetValueOrDefault(key);
        if (error is null && connector.LastRun is { Error.Length: > 0 } run && run.Setting == field.Key) error = run.Error;
        return new ConnectorFieldContext(
            connector, field, chosen.Values.FirstOrDefault(v => v.Key == field.Key),
            field.Kind is "lane" or "label" or "module" ? _names.GetValueOrDefault(field.Kind) : null,
            error, _projects,
            _options.GetValueOrDefault(optionsKey), _loadingOptions.Contains(optionsKey), _optionsError.GetValueOrDefault(optionsKey),
            _replacing.Contains(key),
            Save: async json =>
            {
                _refused.Remove(key);
                try { await Task.Run(() => StoreClient.ConnectorSetValue(_store, id, field.Key, json, _project.Id)); }
                catch (Exception e) { _refused[key] = e.Message; }

                await ReloadAsync();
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
}
