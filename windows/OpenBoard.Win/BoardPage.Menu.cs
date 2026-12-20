using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;

namespace OpenBoard_Win;

public sealed partial class BoardPage
{
    /// <summary>The "…" button that opens the task menu; there is no right-click menu on cards.</summary>
    private Button CreateTaskMenuButton(TaskSummary task)
    {
        var button = new Button
        {
            Width = 28,
            Height = 28,
            MinWidth = 28,
            MinHeight = 28, // the style's own minimum is 36 and would win
            Padding = new Thickness(0),
            Content = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "", FontSize = 12 },
            Style = (Style)Application.Current.Resources["ObButtonChrome"],
            CornerRadius = new CornerRadius(14),
            Foreground = TryBrush("OpenBoardMutedBrush"),
        };
        var flyout = BuildTaskMenu(task);
        flyout.Opening += (_, _) => RememberMenuOrigin();
        button.Flyout = flyout;
        ToolTipService.SetToolTip(button, "Task actions");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Task actions");
        // Opened from the keyboard, the menu must not select the card (that opens the panel and steals focus),
        // and Esc puts focus back on this button. The menu's actions use the card's own task.
        var byKeyboard = false;
        var acted = false;
        void Hook(IEnumerable<MenuFlyoutItemBase> items)
        {
            foreach (var i in items)
            {
                if (i is MenuFlyoutSubItem sub) Hook(sub.Items);
                else if (i is MenuFlyoutItem mi) mi.Click += (_, _) => acted = true;
            }
        }
        Hook(flyout.Items);
        button.Click += (_, _) =>
        {
            byKeyboard = button.FocusState == FocusState.Keyboard;
            acted = false;
            if (!byKeyboard) SelectTask(task);
        };
        flyout.Closed += (_, _) =>
        {
            if (byKeyboard && !acted) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => button.Focus(FocusState.Keyboard));
        };
        return button;
    }

    private MenuFlyout BuildTaskMenu(TaskSummary task)
    {
        var flyout = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open editor" };
        open.Click += async (_, _) =>
        {
            SelectTask(task);
            if (App.MainWindowInstance is MainWindow shell)
            {
                await shell.ShowTaskEditorAsync();
            }
        };
        var done = new MenuFlyoutItem { Text = "Mark done" };
        done.Click += async (_, _) => await MarkTaskDoneAsync(task);
        var release = new MenuFlyoutItem { Text = "Release from agent" };
        release.Click += async (_, _) =>
        {
            if (Shell is { } shell) await shell.ReleaseTaskAsync(task);
        };
        var archive = new MenuFlyoutItem { Text = "Archive" };
        archive.Click += async (_, _) => await ArchiveTaskAsync(task);
        var copyId = new MenuFlyoutItem { Text = "Copy ID" };
        copyId.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(task.Label(_args?.Project.Key ?? string.Empty));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        };
        var rename = new MenuFlyoutItem { Text = "Rename" };
        rename.Click += (_, _) =>
        {
            SelectTask(task);
            // The task panel loads the selection first; focus its title field once it has.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Shell?.FocusSelectedTaskTitle());
        };
        var delete = new MenuFlyoutItem { Text = "Delete task…" };
        delete.Click += async (_, _) =>
        {
            SelectTask(task);
            if (Shell is { } shell)
            {
                await shell.DeleteSelectedTaskAsync(task);
            }
        };
        var addLink = new MenuFlyoutItem { Text = "Add link…" };
        addLink.Click += async (_, _) =>
        {
            if (Shell is { } shell)
            {
                await shell.AddLinkAsync(task);
            }
        };
        var pin = new MenuFlyoutItem { Text = "Pin to sidebar" };
        pin.Click += async (_, _) => await TogglePinAsync(task);
        // Pin state lives in the store, so read it when the menu opens.
        flyout.Opening += (_, _) => pin.Text = IsPinned(task) ? "Unpin from sidebar" : "Pin to sidebar";
        flyout.Items.Add(open);
        flyout.Items.Add(rename);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(done);
        if (task.HeldByAgent) flyout.Items.Add(release);
        flyout.Items.Add(PickerSubItem("Status", task, () => (_board?.Lanes ?? [])
            .Select(lane => (lane.Name, lane.Id == task.LaneId, (Func<string, Task<BoardSnapshot>>)(_ =>
                Task.FromResult(StoreClient.MoveTask(_args!.StorePath, task.Id, lane.Id, 0))))).ToList()));
        flyout.Items.Add(PickerSubItem("Priority", task, () => new[] { "none", "low", "medium", "high", "urgent" }
            .Select(value => (value, value == task.Priority, (Func<string, Task<BoardSnapshot>>)(_ =>
                Task.FromResult(StoreClient.UpdateTaskFields(_args!.StorePath, _args.Project.Id, task.Id, priority: value))))).ToList()));
        flyout.Items.Add(PickerSubItem("Type", task, () => new[] { "task", "bug", "feature", "improvement" }
            .Select(value => (value, value == task.Kind, (Func<string, Task<BoardSnapshot>>)(_ =>
                Task.FromResult(StoreClient.UpdateTaskFields(_args!.StorePath, _args.Project.Id, task.Id, kind: value))))).ToList()));
        if (_projectContext?.Labels is { Count: > 0 } labels)
        {
            flyout.Items.Add(PickerSubItem("Labels", task, () => labels.OrderBy(label => label.Name)
                .Select(label => (label.Name, task.LabelIds.Contains(label.Id), (Func<string, Task<BoardSnapshot>>)(_ =>
                    Task.FromResult(StoreClient.SetTaskLabels(_args!.StorePath, _args.Project.Id, task.Id,
                        task.LabelIds.Contains(label.Id)
                            ? task.LabelIds.Where(id => id != label.Id).ToList()
                            : [.. task.LabelIds, label.Id]))))).ToList()));
        }

        flyout.Items.Add(addLink);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(pin);
        flyout.Items.Add(copyId);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(archive);
        flyout.Items.Add(delete);
        return flyout;
    }

    private bool IsPinned(TaskSummary task) =>
        _args is not null
        && StoreClient.LoadPins(_args.StorePath, _args.Project.Id).Any(pin => pin.Kind == "task" && pin.ItemId == task.Id);

    internal async Task TogglePinAsync(TaskSummary task)
    {
        if (_args is null)
        {
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                if (IsPinned(task))
                {
                    StoreClient.UnpinItem(_args.StorePath, _args.Project.Id, "task", task.Id);
                }
                else
                {
                    StoreClient.PinItem(_args.StorePath, _args.Project.Id, "task", task.Id);
                }
            });
            await (Shell?.ReloadSidebarPinsAsync() ?? Task.CompletedTask);
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
    }

    // Each choice runs its store call off the UI thread, then redraws the board with the task still selected.
    private MenuFlyoutSubItem PickerSubItem(
        string title,
        TaskSummary task,
        Func<List<(string Text, bool Checked, Func<string, Task<BoardSnapshot>> Apply)>> choices)
    {
        var sub = new MenuFlyoutSubItem { Text = title };
        foreach (var (text, isChecked, apply) in choices())
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChecked };
            item.Click += async (_, _) =>
            {
                if (_args is null)
                {
                    return;
                }

                var origin = FocusOrigin();
                try
                {
                    BeginStoreMutation();
                    SelectTask(task);
                    var snapshot = await Task.Run(() => apply(text).GetAwaiter().GetResult());
                    await UiThread.InvokeAsync(DispatcherQueue, () =>
                    {
                        ExpectBoardFocus(BoardFocus.Keep, task.Id, origin: origin);
                        ApplyBoard(snapshot, reselect: true);
                    });
                }
                catch (Exception error)
                {
                    ShowBoardStatus(error.Message, error: true);
                }
                finally
                {
                    EndStoreMutation();
                }
            };
            sub.Items.Add(item);
        }

        return sub;
    }

    private async Task ArchiveTaskAsync(TaskSummary task)
    {
        if (_args is null) return;
        var origin = FocusOrigin();
        var inPanel = Shell?.FocusInTaskPanel == true && task.Id == SelectedTaskId;
        if (Shell is { } shell && !await shell.FlushInspectorAsync()) return;

        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.ArchiveTask(_args.StorePath, _args.Project.Id, task.Id));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                ExpectBoardFocus(BoardFocus.Leave, task.Id, fromPanel: inPanel, origin: origin);
                Shell?.ResetInspectorDirty();
                ClearTaskSelection();
                ApplyBoard(snapshot, reselect: false);
                ShowBoardStatus($"{task.Label(_args.Project.Key)} archived.", error: false);
            });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }
}