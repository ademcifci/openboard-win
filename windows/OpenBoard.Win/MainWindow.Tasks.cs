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
    internal void NudgeSelectedTaskLaneFromKeyboard(int delta) => _ = NudgeSelectedTaskLaneAsync(delta);

    private async Task NudgeSelectedTaskLaneAsync(int delta)
    {
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task || Session.Board is not { } board)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                ShellTaskCommands.NudgeLane(project.StorePath, project.Project.Id, board, task, delta));
            Session.SetBoard(snapshot);
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == task.Id);
            if (updated is not null)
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
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task ArchiveSelectedTaskAsync()
    {
        if (!await FlushInspectorAsync()) return;
        if (Session.Project is not { } project || Session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() =>
                ShellTaskCommands.Archive(project.StorePath, project.Project.Id, task.Id));
            ResetInspectorDirty();
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    internal async Task DeleteSelectedTaskAsync(TaskSummary? target = null)
    {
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
            Session.SetBoard(snapshot);
            Session.SelectTask(null);
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async Task ShowMenuErrorAsync(string message)
    {
        var dialog = DialogChrome.Alert("OpenBoard", message);
        dialog.XamlRoot = Content.XamlRoot;
        await ShellDialogs.ShowAsync(dialog);
    }
}
