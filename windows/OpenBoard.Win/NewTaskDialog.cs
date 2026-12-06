using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class NewTaskDialog : ContentDialog
{
    private readonly string _storePath;
    private readonly string _projectId;
    private readonly TaskSummary? _editing;
    private readonly TextBox _titleBox;
    private readonly LiveMarkdownNotesControl _notesBox;
    private readonly CalendarView _dueCalendar;
    private readonly PropertyPicker _duePicker;
    private readonly PropertyPicker _lanePicker;
    private readonly PropertyPicker _priorityPicker;
    private readonly PropertyPicker _typePicker;
    private readonly PropertyPicker _modulePicker;
    private readonly PropertyPicker _labelsPicker;
    private readonly CheckBox _createMore;
    private readonly LabelChecklist _labels;

    public TaskSummary? SavedTask { get; private set; }

    public bool CreateMore => _createMore.IsChecked == true;

    internal CalendarView DueCalendar => _dueCalendar;

    internal PropertyPicker PriorityPicker => _priorityPicker;

    internal PropertyPicker TypePicker => _typePicker;

    internal IEnumerable<DropDownButton> PickerButtons =>
        new[] { _lanePicker, _typePicker, _priorityPicker, _labelsPicker, _duePicker, _modulePicker }.Select(p => p.Button);

    private string? DueText => _dueCalendar.SelectedDates.Count == 0
        ? null
        : DateOnly.FromDateTime(_dueCalendar.SelectedDates[0].DateTime).ToString("yyyy-MM-dd");

    private void UpdateDueText() => _duePicker.SetText(DueText ?? "No due date");

    private void UpdateLabelsText()
    {
        var count = SelectedLabelIds().Count;
        _labelsPicker.SetText(count == 0 ? "No labels" : count == 1 ? "1 label" : $"{count} labels");
    }

    public NewTaskDialog(
        string storePath,
        string projectId,
        BoardSnapshot board,
        ProjectContext context,
        TaskSummary? editing = null)
    {
        _storePath = storePath;
        _projectId = projectId;
        _editing = editing;
        Title = editing is null ? "New task" : "Edit task";
        Tag = ShellDialogs.WideDialogTag;
        PrimaryButtonText = editing is null ? "Create" : "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        _titleBox = new TextBox
        {
            PlaceholderText = "What needs doing?",
            Text = editing?.Title ?? string.Empty,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Tag = DialogChrome.BorderlessTag,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_titleBox, "Title");
        _titleBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                SubmitFromTitle();
            }
        };
        DialogChrome.StyleField(_titleBox);
        _notesBox = new LiveMarkdownNotesControl { Text = editing?.Notes ?? string.Empty };
        var notesMode = new ToggleButton { Content = "Preview", Style = (Style)Application.Current.Resources["InspectorTabStyle"] };
        notesMode.Click += (_, _) => _notesBox.PreviewOnly = notesMode.IsChecked == true;
        _notesBox.PreviewModeChanged += (_, _) =>
        {
            notesMode.IsChecked = _notesBox.PreviewOnly;
            notesMode.Content = _notesBox.PreviewOnly ? "Edit" : "Preview";
        };
        var notesHeader = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        notesHeader.Children.Add(DialogChrome.Section("Notes"));
        Grid.SetColumn(notesMode, 1);
        notesHeader.Children.Add(notesMode);
        // Create dialog: toolbar and Preview stay hidden until the notes are focused, so the box keeps its height.
        _notesBox.ToolbarOnFocus = true;
        notesMode.Visibility = Visibility.Collapsed;
        _notesBox.FocusWithinChanged += (_, _) =>
            notesMode.Visibility = _notesBox.HasFocusWithin ? Visibility.Visible : Visibility.Collapsed;
        var notesGroup = new StackPanel { Spacing = 0, Children = { notesHeader, _notesBox } };
        _dueCalendar = new CalendarView { SelectionMode = CalendarViewSelectionMode.Single };
        var presets = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (label, days) in DuePresets.All)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                _dueCalendar.SelectedDates.Clear();
                if (DuePresets.Resolve(days, DateOnly.FromDateTime(DateTime.Today)) is { } day
                    && DateTimeOffset.TryParse(day, out var date))
                {
                    _dueCalendar.SelectedDates.Add(date);
                    _dueCalendar.SetDisplayDate(date);
                }
            };
            presets.Children.Add(button);
        }

        _duePicker = PropertyPicker.Custom(
            "Due",
            new FontIcon { Glyph = "\uE787", FontSize = 14 },
            new Flyout { Content = new StackPanel { Children = { _dueCalendar, presets } } });
        _dueCalendar.SelectedDatesChanged += (_, _) => UpdateDueText();
        if (DateTimeOffset.TryParse(editing?.DueDate, out var existingDue))
        {
            _dueCalendar.SelectedDates.Add(existingDue);
            _dueCalendar.SetDisplayDate(existingDue);
        }

        UpdateDueText();

        var lanes = board.Lanes.OrderBy(lane => lane.SortOrder).ToList();
        _lanePicker = PropertyPicker.Choice(
            "Lane",
            lanes.Select(lane => (lane.Name, lane.Id, (Func<FrameworkElement?>)(() => TaskChrome.StatusIcon(lane.Status, 16)))),
            editing?.LaneId ?? lanes.FirstOrDefault()?.Id);
        _priorityPicker = PropertyPicker.Choice(
            "Priority",
            new[] { "none", "low", "medium", "high", "urgent" }.Select(value => (
                value == "none" ? "No priority" : char.ToUpperInvariant(value[0]) + value[1..],
                value,
                (Func<FrameworkElement?>)(() => new FontIcon { Glyph = "\uE7C1", FontSize = 14 }))),
            editing?.Priority ?? "none");
        _typePicker = PropertyPicker.Choice(
            "Type",
            new[] { "task", "bug", "feature", "improvement" }.Select(value => (
                char.ToUpperInvariant(value[0]) + value[1..],
                value,
                (Func<FrameworkElement?>)(() => TaskChrome.KindIcon(value)))),
            editing?.Kind ?? "task");
        var modules = context.Modules.OrderBy(module => module.Name).ToList();
        _modulePicker = PropertyPicker.Choice(
            "Module",
            new[] { ("No module", string.Empty, (Func<FrameworkElement?>)(() => new FontIcon { Glyph = "\uE8F1", FontSize = 14 })) }
                .Concat(modules.Select(module => (module.Name, module.Id, (Func<FrameworkElement?>)(() => new FontIcon { Glyph = "\uE8F1", FontSize = 14 })))),
            editing?.ModuleId ?? string.Empty);

        _labels = new LabelChecklist(storePath, projectId, context.Labels, editing?.LabelIds ?? []);
        _labels.Changed += _ => UpdateLabelsText();
        _labelsPicker = PropertyPicker.Custom(
            "Labels",
            new FontIcon { Glyph = "\uE8EC", FontSize = 14 },
            _labels.CreateFlyout());
        UpdateLabelsText();

        var pickers = new WrapFlowPanel { Gap = 8 };
        foreach (var picker in new[] { _lanePicker, _typePicker, _priorityPicker, _labelsPicker, _duePicker, _modulePicker })
        {
            pickers.Children.Add(picker.Button);
        }

        _createMore = new CheckBox { Content = "Create more", Visibility = editing is null ? Visibility.Visible : Visibility.Collapsed };

        var saveError = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = true };
        var scroll = DialogChrome.Scroll(
            new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children = { saveError, _titleBox, notesGroup, pickers, _createMore },
            },
            maxHeight: 640);
        Content = scroll;
        BodyScroll = scroll;
        Opened += (_, _) =>
        {
            // Small windows: give the notes box what is left after everything else, never below 56px.
            var height = XamlRoot?.Size.Height ?? 840;
            _notesBox.EditorMinHeight = Math.Clamp(height - 400, 72, 140);
            scroll.MaxHeight = Math.Max(240, height - 130);
            _titleBox.Focus(FocusState.Programmatic);
        };

        PrimaryButtonClick += async (_, args) =>
        {
            var title = _titleBox.Text.Trim();
            var laneId = _lanePicker.Value;
            if (title.Length == 0 || string.IsNullOrEmpty(laneId))
            {
                args.Cancel = true;
                _titleBox.Description = "Enter a title before saving.";
                return;
            }

            _titleBox.Description = string.Empty;
            var deferral = args.GetDeferral();
            IsPrimaryButtonEnabled = false;
            try
            {
                if (_editing is null)
                {
                    var request = BuildRequest(new TaskSummary { LaneId = laneId }, title, laneId);
                    var atTop = AppPreferences.NewTasksAtTop;
                    SavedTask = await Task.Run(() =>
                        StoreClient.CreateTaskWithFields(_storePath, _projectId, laneId, request, atTop));
                }
                else
                {
                    var request = BuildRequest(_editing, title, laneId);
                    var snapshot = await Task.Run(() =>
                        StoreClient.SaveTask(_storePath, _projectId, _editing.Id, request));
                    SavedTask = snapshot.Tasks.FirstOrDefault(task => task.Id == _editing.Id) ?? _editing;
                }
            }
            catch (Exception error)
            {
                args.Cancel = true;
                saveError.Title = "Could not save work item";
                saveError.Message = error.Message;
                saveError.IsOpen = true;
            }
            finally
            {
                IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
    }

    /// <summary>Enter in the title field presses the primary button (Create or Save).</summary>
    internal void SubmitFromTitle()
    {
        var primary = Find<Button>(this, button => button.Content as string == PrimaryButtonText);
        if (primary is not null && IsPrimaryButtonEnabled
            && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(primary)
                ?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke)
        {
            invoke.Invoke();
        }
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T hit && match(hit))
            {
                return hit;
            }

            if (Find(child, match) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    internal LiveMarkdownNotesControl Notes => _notesBox;

    internal ScrollViewer? BodyScroll { get; private set; }

    internal TextBox TitleField => _titleBox;

    private SaveTaskRequest BuildRequest(TaskSummary task, string title, string laneId)
    {
        var moduleTag = _modulePicker.Value;
        var due = DueText;
        return new SaveTaskRequest
        {
            Title = title,
            Notes = _notesBox.Text,
            Priority = _priorityPicker.Value ?? task.Priority,
            Kind = _typePicker.Value ?? task.Kind,
            ModuleId = string.IsNullOrEmpty(moduleTag) ? null : moduleTag,
            DueDate = due,
            LabelIds = SelectedLabelIds(),
            MoveToLaneId = laneId != task.LaneId ? laneId : null,
            Expected = _editing,
        };
    }

    private List<string> SelectedLabelIds() => [.. _labels.SelectedIds];
}
