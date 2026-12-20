using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class ArchivedTasksDialog : ContentDialog
{
    private readonly string _storePath;
    private readonly string _projectId;
    private readonly string _projectKey;
    private readonly ListView _list;
    private readonly string? _initialStatus;
    private readonly TextBlock _status = DialogChrome.Hint(string.Empty);

    private readonly string? _selectId;

    public string? RestoredTaskId { get; private set; }
    public string? DeleteTaskId { get; private set; }

    public ArchivedTasksDialog(string storePath, string projectId, string projectKey, string? selectId = null, string? status = null)
    {
        _selectId = selectId;
        _initialStatus = status;
        _storePath = storePath;
        _projectId = projectId;
        _projectKey = projectKey;
        Title = "Archived tasks";
        PrimaryButtonText = "Restore";
        CloseButtonText = "Close";
        DefaultButton = ContentDialogButton.Primary;
        SecondaryButtonText = "Delete for good...";
        IsPrimaryButtonEnabled = false;
        IsSecondaryButtonEnabled = false;

        _list = new ListView
        {
            MinHeight = 180,
            SelectionMode = ListViewSelectionMode.Single,
            DisplayMemberPath = nameof(ArchivedRow.Label),
        };
        _list.SelectionChanged += (_, _) => IsPrimaryButtonEnabled = IsSecondaryButtonEnabled = _list.SelectedItem is ArchivedRow;

        Content = DialogChrome.Scroll(DialogChrome.Panel(new StackPanel { Spacing = 8, Children = { _status, _list } }));

        PrimaryButtonClick += (_, args) =>
        {
            if (_list.SelectedItem is not ArchivedRow)
            {
                args.Cancel = true;
                return;
            }

            RestoredTaskId = (_list.SelectedItem as ArchivedRow)!.Task.Id;
        };

        SecondaryButtonClick += (_, args) =>
        {
            if (_list.SelectedItem is ArchivedRow row)
            {
                DeleteTaskId = row.Task.Id;
            }
            else
            {
                args.Cancel = true;
            }
        };

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var tasks = await Task.Run(() => StoreClient.LoadArchivedTasks(_storePath, _projectId));
            var rows = tasks
                .OrderByDescending(task => task.Number)
                .Select(task => new ArchivedRow(_projectKey, task))
                .ToList();
            _list.ItemsSource = rows;
            _status.Text = _initialStatus ?? (rows.Count == 0 ? "No archived work items." : "Select a work item to restore.");
            if (rows.FirstOrDefault(row => row.Task.Id == _selectId) is { } keep)
            {
                _list.SelectedItem = keep;
            }
            _list.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }
        catch (Exception error)
        {
            _list.ItemsSource = null;
            _status.Text = $"Could not load archived work items: {error.Message}";
        }
    }

    private sealed record ArchivedRow(string ProjectKey, TaskSummary Task)
    {
        public string Label => $"{ProjectKey}-{Task.Number}  {Task.Title}";
    }
}
