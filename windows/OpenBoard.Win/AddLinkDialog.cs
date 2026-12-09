using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>Adds a link from one work item: blocks, blocked by, relates to, or evidence (a URL or file path).</summary>
public sealed class AddLinkDialog : ContentDialog
{
    private sealed record Pick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly string _storePath;
    private readonly TaskSummary _task;
    private readonly ComboBox _kind;
    private readonly AutoSuggestBox _itemBox;
    private readonly TextBox _refBox;
    private readonly StackPanel _itemGroup;
    private readonly StackPanel _refGroup;
    private readonly InfoBar _error;
    private Pick? _picked;

    /// <summary>The board returned by the core once the link is saved; null until then.</summary>
    public BoardSnapshot? Board { get; private set; }

    internal ComboBox KindBox => _kind;

    internal TextBox ReferenceBox => _refBox;

    public AddLinkDialog(string storePath, string projectId, TaskSummary task, string projectKey)
    {
        _storePath = storePath;
        _task = task;
        Title = "Add link";
        PrimaryButtonText = "Add link";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        _error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = true };
        _kind = new ComboBox { Header = "Link type" };
        foreach (var name in new[] { "Blocks", "Blocked by", "Relates to", "Evidence" })
        {
            _kind.Items.Add(name);
        }

        _kind.SelectedIndex = 0;
        var kindGroup = DialogChrome.EnsureLabeled(_kind);

        _itemBox = new AutoSuggestBox { PlaceholderText = "Search work items…" };
        AutomationProperties.SetName(_itemBox, "Work item");
        _itemBox.TextChanged += async (sender, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _picked = null;
            await SearchAsync(sender.Text.Trim());
        };
        _itemBox.SuggestionChosen += (_, args) => _picked = args.SelectedItem as Pick;
        _itemBox.QuerySubmitted += (_, args) => _picked = args.ChosenSuggestion as Pick ?? _picked;
        _itemGroup = new StackPanel { Spacing = 4, Children = { DialogChrome.Section("Work item"), _itemBox } };

        _refBox = new TextBox { Header = "URL or file path", PlaceholderText = "https://… or C:\\…" };
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            if (App.MainWindowInstance is { } window && await DataTransferHelper.PickFilePathAsync(window) is { } path)
            {
                _refBox.Text = path;
            }
        };
        _refGroup = new StackPanel
        {
            Spacing = 8,
            Visibility = Visibility.Collapsed,
            Children = { DialogChrome.EnsureLabeled(_refBox), browse },
        };

        _kind.SelectionChanged += (_, _) =>
        {
            var evidence = _kind.SelectedIndex == 3;
            _itemGroup.Visibility = evidence ? Visibility.Collapsed : Visibility.Visible;
            _refGroup.Visibility = evidence ? Visibility.Visible : Visibility.Collapsed;
            _error.IsOpen = false;
        };

        Content = DialogChrome.Scroll(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                DialogChrome.Hint($"{_task.Label(projectKey)}  {_task.Title}"),
                _error,
                kindGroup,
                _itemGroup,
                _refGroup,
            },
        });
        Opened += (_, _) => _kind.Focus(FocusState.Programmatic);

        PrimaryButtonClick += async (_, args) =>
        {
            _error.IsOpen = false;
            var index = _kind.SelectedIndex;
            var kind = index switch { 2 => LinkKind.Relates, 3 => LinkKind.Evidence, _ => LinkKind.Blocks };
            var other = index == 3 ? _refBox.Text.Trim() : _picked?.Id ?? string.Empty;
            if (other.Length == 0)
            {
                args.Cancel = true;
                Fail(index == 3 ? "Enter a URL or file path." : "Choose a work item from the list.");
                return;
            }

            // "Blocked by" is the blocks link read from the other end.
            var (source, target) = index == 1 ? (other, _task.Id) : (_task.Id, other);
            var deferral = args.GetDeferral();
            IsPrimaryButtonEnabled = false;
            try
            {
                Board = await Task.Run(() => StoreClient.AddLink(_storePath, projectId, source, kind, target));
            }
            catch (Exception error)
            {
                args.Cancel = true;
                Fail(error.Message);
            }
            finally
            {
                IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
    }

    private void Fail(string message)
    {
        _error.Title = "Could not add link";
        _error.Message = message;
        _error.IsOpen = true;
    }

    private async Task SearchAsync(string query)
    {
        if (query.Length == 0)
        {
            _itemBox.ItemsSource = null;
            return;
        }

        try
        {
            var (found, projects) = await Task.Run(() => (
                StoreClient.Search(_storePath, query),
                StoreClient.LoadProjects(_storePath)));
            if (_itemBox.Text.Trim() != query) return; // a newer query is already running
            var keys = projects.ToDictionary(project => project.Id, project => project.Key);
            _itemBox.ItemsSource = found.Tasks
                .Where(task => task.Id != _task.Id)
                .Select(task => new Pick(task.Id, $"{keys.GetValueOrDefault(task.ProjectId, "???")}-{task.Number}  {task.Title}"))
                .ToList();
        }
        catch (Exception error)
        {
            Fail($"Search failed: {error.Message}");
        }
    }
}
