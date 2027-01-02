using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;

namespace OpenBoard_Win;

/// <summary>
/// Flyout body for choosing a task's labels. It reloads the project's labels every time the flyout opens
/// (so labels made on the Labels page show up without a restart) and can create a label inline.
/// </summary>
internal sealed class LabelChecklist : StackPanel
{
    private readonly string _storePath;
    private readonly string _projectId;
    private readonly List<string> _selected;
    private readonly StackPanel _items = new() { Spacing = 4 };
    private readonly TextBox _newName = new() { PlaceholderText = "New label" };
    private readonly TextBlock _status = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.WrapWholeWords,
        Visibility = Visibility.Collapsed,
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardErrorBrush"],
    };

    public IReadOnlyList<LabelSummary> Labels { get; private set; } = [];

    public IReadOnlyList<string> SelectedIds => _selected;

    /// <summary>Raised after the label list or the selection changes; the argument is true when the user changed the selection.</summary>
    public event Action<bool>? Changed;

    public LabelChecklist(string storePath, string projectId, IReadOnlyList<LabelSummary> labels, IEnumerable<string> selected)
    {
        _storePath = storePath;
        _projectId = projectId;
        _selected = [.. selected];
        Spacing = 8;
        MinWidth = 220;

        var add = new Button { Content = "Add" };
        add.Click += async (_, _) => await CreateAsync();
        Ime.OnKeyDown(_newName, async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await CreateAsync();
            }
        });
        var create = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
        Grid.SetColumn(add, 1);
        create.Children.Add(_newName);
        create.Children.Add(add);

        Children.Add(_items);
        Children.Add(create);
        Children.Add(_status);
        Apply(labels);
    }

    public Flyout CreateFlyout()
    {
        var flyout = new Flyout { Content = new ScrollViewer { MaxHeight = 320, Content = this } };
        flyout.Opening += async (_, _) => await RefreshAsync();
        return flyout;
    }

    private async Task RefreshAsync()
    {
        try
        {
            var context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, _projectId));
            Apply(context.Labels);
            Changed?.Invoke(false);
        }
        catch
        {
            // Keep the labels already shown; the next open tries again.
        }
    }

    private async Task CreateAsync()
    {
        var name = _newName.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        try
        {
            var context = await Task.Run(() => StoreClient.CreateLabel(_storePath, _projectId, name));
            var known = Labels.Select(label => label.Id).ToHashSet();
            if (context.Labels.FirstOrDefault(label => label.Name == name && !known.Contains(label.Id)) is { } created)
            {
                _selected.Add(created.Id);
            }

            _newName.Text = string.Empty;
            _status.Visibility = Visibility.Collapsed;
            Apply(context.Labels);
            Changed?.Invoke(true);
        }
        catch (Exception error)
        {
            _status.Text = error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }

    private void Apply(IReadOnlyList<LabelSummary> labels)
    {
        Labels = labels.OrderBy(label => label.Name).ToList();
        _selected.RemoveAll(id => !Labels.Any(label => label.Id == id));
        _items.Children.Clear();
        if (Labels.Count == 0)
        {
            _items.Children.Add(new TextBlock { Text = "No labels in this project.", FontSize = 14 });
        }

        foreach (var label in Labels)
        {
            var id = label.Id;
            var box = new CheckBox { Content = label.Name, IsChecked = _selected.Contains(id) };
            void Toggle()
            {
                if (box.IsChecked == true)
                {
                    if (!_selected.Contains(id)) _selected.Add(id);
                }
                else
                {
                    _selected.Remove(id);
                }

                Changed?.Invoke(true);
            }

            box.Checked += (_, _) => Toggle();
            box.Unchecked += (_, _) => Toggle();
            _items.Children.Add(box);
        }
    }
}
