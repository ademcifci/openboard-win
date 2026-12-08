using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;

namespace OpenBoard_Win;

/// <summary>Roving-tab-stop keyboard navigation of the lane board (see BoardNav for the key model).</summary>
public sealed partial class BoardPage
{
    private readonly Dictionary<BoardPos, (Control Item, Control? Inner)> _navItems = [];
    private readonly List<(string LaneId, IReadOnlyList<string> TaskIds)> _navLanes = [];
    private BoardPos _roving;

    private sealed record NavFocus(string? LaneId, string? TaskId, BoardPos Pos, bool OnBoard, bool OnInner, FocusState State);

    private (string? LaneId, string? TaskId) NavIds(BoardPos pos)
    {
        if (pos.Lane < 0 || pos.Lane >= _navLanes.Count) return (null, null);
        var (laneId, ids) = _navLanes[pos.Lane];
        return (laneId, pos.Row >= 1 && pos.Row <= ids.Count ? ids[pos.Row - 1] : null);
    }

    private bool TryFocusedPos(out BoardPos pos, out bool onInner)
    {
        pos = default;
        onInner = false;
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not { } focused) return false;
        foreach (var (key, (item, inner)) in _navItems)
        {
            if (!ReferenceEquals(item, focused) && !ReferenceEquals(inner, focused)) continue;
            pos = key;
            onInner = ReferenceEquals(inner, focused);
            return true;
        }

        return false;
    }

    private NavFocus CaptureNavFocus()
    {
        var onBoard = TryFocusedPos(out var pos, out var onInner);
        if (!onBoard) pos = _roving;
        var (laneId, taskId) = NavIds(pos);
        var state = onBoard ? (onInner ? _navItems[pos].Inner ?? _navItems[pos].Item : _navItems[pos].Item).FocusState : FocusState.Unfocused;
        return new NavFocus(laneId, taskId, pos, onBoard, onInner, state);
    }

    private void RestoreNavFocus(NavFocus saved)
    {
        var lanes = _navLanes.Select(l => (l.LaneId, l.TaskIds)).ToList();
        var pos = BoardNav.Restore(lanes, saved.LaneId, saved.TaskId, saved.Pos) ?? new BoardPos(0, 0);
        SetRoving(pos);
        if (!saved.OnBoard || !_navItems.TryGetValue(pos, out var target)) return;
        var control = saved.OnInner && target.Inner is not null ? target.Inner : target.Item;
        // The rebuild can land mid-layout; one deferred retry covers a Focus that is refused right away.
        if (!control.Focus(saved.State))
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => control.Focus(saved.State));
    }

    private void SetRoving(BoardPos pos)
    {
        _roving = pos;
        foreach (var (key, (item, inner)) in _navItems)
        {
            item.IsTabStop = key == pos;
            if (inner is not null) inner.IsTabStop = key == pos;
        }
    }

    private void FocusPos(BoardPos pos, FocusState state)
    {
        if (!_navItems.TryGetValue(pos, out var target)) return;
        SetRoving(pos);
        target.Item.Focus(state);
        target.Item.StartBringIntoView();
    }

    internal void FocusTaskForReturn(string taskId)
    {
        for (var lane = 0; lane < _navLanes.Count; lane++)
        {
            var row = _navLanes[lane].TaskIds.ToList().IndexOf(taskId);
            if (row >= 0)
            {
                FocusPos(new(lane, row + 1), FocusState.Keyboard);
                return;
            }
        }
    }

    internal TaskSummary? KeyboardFocusedTask =>
        TryFocusedPos(out var pos, out var onInner)
        && (onInner ? _navItems[pos].Inner! : _navItems[pos].Item).FocusState == FocusState.Keyboard
        && NavIds(pos).TaskId is { } id
            ? _board?.Tasks.FirstOrDefault(t => t.Id == id)
            : null;

    internal async Task OpenTaskFromKeyboardAsync(string taskId)
    {
        if (Shell is not { } shell || _board?.Tasks.FirstOrDefault(t => t.Id == taskId) is not { } task) return;
        if (!await shell.FlushInspectorAsync()) return;
        SelectTask(task);
        if (shell.Session.SelectedTask?.Id != task.Id) return;
        if (AppPreferences.OpenTaskInDialog) await shell.ShowTaskEditorAsync();
        else DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => shell.FocusSelectedTaskTitle(selectAll: false));
    }

    internal bool HandleBoardKey(VirtualKey key, bool ctrl, bool alt, bool shift)
    {
        if (_listView || Shell is not { } shell || shell.Session.DragActive || ShellDialogs.IsDialogOpen) return false;
        if (!TryFocusedPos(out var at, out var onInner)) return false;
        var counts = _navLanes.Select(l => l.TaskIds.Count).ToList();
        var (action, to) = BoardNav.Route(counts, at, onInner, (int)key, ctrl, alt, shift);
        switch (action)
        {
            case BoardNavAction.Move:
                FocusPos(to, FocusState.Keyboard);
                return true;
            case BoardNavAction.Open:
                if (NavIds(to).TaskId is { } id) _ = OpenTaskFromKeyboardAsync(id);
                return true;
            default:
                return false;
        }
    }

    internal void RerenderForTest()
    {
        if (_board is not null) RenderLanes(_board);
    }

    private void OnLanesPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        e.Handled = HandleBoardKey(e.Key, Down(VirtualKey.Control), Down(VirtualKey.Menu), Down(VirtualKey.Shift));
    }
}
