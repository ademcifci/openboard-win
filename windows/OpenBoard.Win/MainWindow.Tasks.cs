using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    internal void NudgeSelectedTaskLaneFromKeyboard(int delta) => _ = NudgeSelectedTaskLaneAsync(delta, CommandTarget());

    internal async Task DeleteKeyAsync()
    {
        // Asks first when "Confirm before deleting tasks" is on; see DeleteSelectedTaskAsync.
        if (!IsTyping() && !ShellDialogs.IsDialogOpen && CommandTarget() is { } t && TryGetBoardPage(out _))
            await DeleteSelectedTaskAsync(t);
    }

    internal async Task MarkDoneKeyAsync()
    {
        if (!IsTyping() && !ShellDialogs.IsDialogOpen && CommandTarget() is { } t && TryGetBoardPage(out var page))
            await page.MarkTaskDoneAsync(t);
    }

    internal async Task RenameKeyAsync()
    {
        if (IsTyping() || ShellDialogs.IsDialogOpen) return;
        // On a sidebar project row or dot, F2 renames that project (the dialog; there is no inline editor).
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        var projectId = focused switch
        {
            ListViewItem { Content: SidebarProjectRow row } => row.Id,
            Button { Tag: ProjectSummary dotProject } dot when dot.Parent == SpaceDotsHost => dotProject.Id,
            _ => null,
        };
        if (projectId is not null)
        {
            if (_projects.FirstOrDefault(p => p.Id == projectId) is { } project)
            {
                await BeginRenameProjectAsync(project);
                // ShellDialogs only restores focus for the board: put it back on the same row or dot.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusProjectRowOrDot(projectId, focused is Button));
            }
            return;
        }

        if (CommandTarget() is not { } t) return;
        if (t.Id == Session.SelectedTask?.Id)
        {
            if (TaskPanelFrame.Content is TaskPanelPage panel) panel.FocusTitleField();
            return;
        }

        if (!await SelectFocusedTargetAsync(t)) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusSelectedTaskTitle());
    }

    internal async Task AddLinkKeyAsync()
    {
        if (!IsTyping() && !ShellDialogs.IsDialogOpen && CommandTarget() is not null && TryGetBoardPage(out _))
            await AddLinkAsync();
    }

    /// <summary>Opens Add link for <paramref name="target"/> (default: the command target); focus stays where it was.</summary>
    internal async Task AddLinkAsync(TaskSummary? target = null)
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || (target ?? CommandTarget()) is not { } picked) return;
        // The flush can rebuild the board; use the current copy of the task.
        var task = Session.Board?.Tasks.FirstOrDefault(t => t.Id == picked.Id) ?? picked;
        var dialog = new AddLinkDialog(project.StorePath, project.Project.Id, task, project.Project.Key) { XamlRoot = Content.XamlRoot };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary || dialog.Board is not { } board) return;
        ExpectFocus(BoardFocus.Keep, task.Id, focus);
        Session.SetBoard(board);
        if (TaskPanelFrame.Content is TaskPanelPage panel) await panel.RefreshLinksAsync(focusNew: focus.InPanel, status: "Link added");
    }

    internal async Task OpenEditorKeyAsync()
    {
        if (CommandTarget() is { } t && t.Id != Session.SelectedTask?.Id && !await SelectFocusedTargetAsync(t)) return;
        await ShowTaskEditorAsync();
    }

    // Makes the keyboard-focused card the selected task (saving the open task first); false if the switch was refused.
    private async Task<bool> SelectFocusedTargetAsync(TaskSummary t)
    {
        if (!TryGetBoardPage(out var page) || !await FlushInspectorAsync()) return false;
        page.SelectTask(t);
        return Session.SelectedTask?.Id == t.Id;
    }

    // Focus at the start of a command: after a flush or dialog it has usually moved (to the title bar, say).
    internal bool FocusInTaskPanel => FocusManager.GetFocusedElement(Content.XamlRoot) is DependencyObject f && IsInTaskPanel(f);

    private (BoardFocusRequest? Origin, bool InPanel) CaptureFocus() => (ActiveBoardPage?.FocusOrigin(), FocusInTaskPanel);

    private void ExpectFocus(BoardFocus kind, string taskId, (BoardFocusRequest? Origin, bool InPanel) c) =>
        ActiveBoardPage?.ExpectBoardFocus(kind, taskId, fromPanel: c.InPanel && taskId == Session.SelectedTask?.Id, origin: c.Origin);

    private Task NudgeSelectedTaskLaneAsync(int delta, TaskSummary? target = null) =>
        ChangeSelectedTaskAsync((path, project, board, task) => ShellTaskCommands.NudgeLane(path, project, board, task, delta), target);

    private Task MoveSelectedTaskToLaneAsync(string laneId) =>
        ChangeSelectedTaskAsync((path, _, board, task) => task.LaneId == laneId ? null : StoreClient.MoveTask(path, task.Id, laneId, 0));

    private Task SetSelectedTaskPriorityAsync(string priority) =>
        ChangeSelectedTaskAsync((path, project, board, task) => task.Priority == priority ? null : StoreClient.UpdateTaskFields(path, project, task.Id, priority: priority));

    /// <summary>Flush the panel, run <paramref name="change"/> on the selected (or given) task, show the new board; a null result means nothing to change.</summary>
    private async Task ChangeSelectedTaskAsync(Func<string, string, BoardSnapshot, TaskSummary, BoardSnapshot?> change, TaskSummary? target = null)
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || (target ?? Session.SelectedTask) is not { } picked || Session.Board is not { } board)
        {
            return;
        }

        // The flush can rebuild the board; use the current copy of the task.
        var task = board.Tasks.FirstOrDefault(t => t.Id == picked.Id);
        if (task is null) return;

        try
        {
            var snapshot = await Task.Run(() => change(project.StorePath, project.Project.Id, board, task));
            if (snapshot is null) return;
            ExpectFocus(BoardFocus.Keep, task.Id, focus);
            Session.SetBoard(snapshot);
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == task.Id);
            if (updated is not null && Session.SelectedTask?.Id == task.Id)
            {
                Session.SelectTask(updated);
            }
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task MarkSelectedTaskDoneAsync()
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                ShellTaskCommands.MarkDone(project.StorePath, project.Project.Id, task.Id));
            ResetInspectorDirty();
            ExpectFocus(BoardFocus.Leave, task.Id, focus);
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    /// <summary>Hands a held task back to the board; the one path for the card menu, Task menu, palette, Ctrl+Alt+L and the panel.</summary>
    internal async Task ReleaseTaskAsync(TaskSummary task)
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project) return;
        try
        {
            var released = await Task.Run(() => StoreClient.ReleaseTask(project.StorePath, task.Id));
            var snapshot = await Task.Run(() => StoreClient.LoadBoard(project.StorePath, project.Project.Id));
            ExpectFocus(BoardFocus.Show, task.Id, focus);
            Session.SetBoard(snapshot);
            ShowShellNotice("Released", $"Released {task.Label(project.Project.Key)} from {task.Agent}.");
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    internal async Task ArchiveSelectedTaskAsync(TaskSummary? target = null)
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || (target ?? Session.SelectedTask) is not { } task)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                ShellTaskCommands.Archive(project.StorePath, project.Project.Id, task.Id));
            ResetInspectorDirty();
            ExpectFocus(BoardFocus.Leave, task.Id, focus);
            Session.SetBoard(snapshot);
            if (Session.SelectedTask?.Id == task.Id) Session.SelectTask(null);
            ShowShellNotice("Archived", $"Archived {task.Label(project.Project.Key)}.");
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    internal async Task DeleteSelectedTaskAsync(TaskSummary? target = null)
    {
        var focus = CaptureFocus();
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || (target ?? Session.SelectedTask) is not { } task)
        {
            return;
        }

        if (AppPreferences.ConfirmDeletes)
        {
            var dialog = DialogChrome.Confirm(
                "Delete task",
                $"Delete “{task.Title}” permanently? This cannot be undone.",
                "Delete",
                destructive: true);
            dialog.XamlRoot = Content.XamlRoot;
            if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
            {
                return;
            }
        }

        try
        {
            var snapshot = await Task.Run(() =>
                ShellTaskCommands.Delete(project.StorePath, project.Project.Id, task.Id));
            ResetInspectorDirty();
            ExpectFocus(BoardFocus.Leave, task.Id, focus);
            Session.SetBoard(snapshot);
            if (Session.SelectedTask?.Id == task.Id) Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    /// <summary>Mark done, archive or delete a task from a Home row; true when it ran.</summary>
    internal async Task<bool> RunHomeTaskCommandAsync(HomeTaskRow row, string verb)
    {
        if (verb == "delete" && AppPreferences.ConfirmDeletes)
        {
            var dialog = DialogChrome.Confirm(
                "Delete task",
                $"Delete “{row.Title}” permanently? This cannot be undone.",
                "Delete",
                destructive: true);
            dialog.XamlRoot = Content.XamlRoot;
            if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return false;
        }

        try
        {
            var path = _storePath;
            var snapshot = await Task.Run(() => verb switch
            {
                "done" => ShellTaskCommands.MarkDone(path, row.ProjectId, row.TaskId),
                "archive" => ShellTaskCommands.Archive(path, row.ProjectId, row.TaskId),
                _ => ShellTaskCommands.Delete(path, row.ProjectId, row.TaskId),
            });
            if (Session.Project?.Project.Id == row.ProjectId) Session.SetBoard(snapshot);
            ShowShellNotice(verb switch { "done" => "Marked done", "archive" => "Archived", _ => "Deleted" }, row.Label);
            return true;
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
            return false;
        }
    }

    private async Task ShowMenuErrorAsync(string message)
    {
        var dialog = DialogChrome.Alert("OpenBoard", message);
        dialog.XamlRoot = Content.XamlRoot;
        await ShellDialogs.ShowAsync(dialog);
    }
}
