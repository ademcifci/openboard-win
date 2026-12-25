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

    // A command's wish for where focus goes after the next rebuild, honoured even when focus was off the board.
    private (BoardFocusRequest Req, FocusState State, long Until)? _pending;

    /// <summary>origin: where focus was at the start of the command (see FocusOrigin); the current focus is unreliable behind a dialog.</summary>
    internal void ExpectBoardFocus(BoardFocus kind, string? taskId = null, string? laneId = null, bool fromPanel = false, BoardFocusRequest? origin = null)
    {
        (string?, string?, BoardPos)? from = null;
        var state = FocusState.Programmatic;
        if (origin is { } given)
        {
            from = (given.LaneId, given.TaskId, given.Pos);
            state = _originState;
        }
        else if (TryFocusedPos(out var pos, out var onInner))
        {
            from = (NavIds(pos).LaneId, NavIds(pos).TaskId, pos);
            var own = (onInner ? _navItems[pos].Inner! : _navItems[pos].Item).FocusState;
            if (own != FocusState.Unfocused) state = own;
        }
        else if (fromPanel && taskId is not null && PosOf(taskId) is { } at)
        {
            from = (NavIds(at).LaneId, taskId, at);
        }

        if (BoardNav.Plan(kind, taskId, laneId, from) is not { } req) return;
        if (kind == BoardFocus.Show || fromPanel) state = FocusState.Keyboard;
        _pending = (req, state, Environment.TickCount64 + 2000);
    }

    internal void ExpireBoardFocusForTest()
    {
        if (_pending is { } p) _pending = (p.Req, p.State, 0);
    }

    // shortcut: one remembered state, so two overlapping commands share the latest; fine for one user.
    private FocusState _originState = FocusState.Programmatic;

    // Focus sits in the popup while a card or lane menu is open, so the menu remembers the item it opened from.
    // Kept for as long as the menu is open, then 2 s more for the chosen command to read it.
    private (BoardFocusRequest Origin, FocusState State, long Until)? _menuFrom;

    internal void TrackMenuOrigin(Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase menu)
    {
        menu.Opening += (_, _) => _menuFrom = FocusOrigin() is { } o ? (o, _originState, long.MaxValue) : null;
        menu.Closed += (_, _) =>
        {
            if (_menuFrom is { } m) _menuFrom = m with { Until = Environment.TickCount64 + 2000 };
        };
    }

    internal BoardFocusRequest? FocusOrigin()
    {
        if (!TryFocusedPos(out var pos, out var onInner))
        {
            if (_menuFrom is not { } m || Environment.TickCount64 > m.Until) return null;
            // The menu stands in for focus only while focus is in it or lost, not once the user is typing or in the task panel.
            var focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
            if (focused is TextBox or RichEditBox or ComboBox || (focused is not null && Shell?.IsInTaskPanel(focused) == true)) return null;
            _originState = m.State;
            return m.Origin;
        }

        var own = (onInner ? _navItems[pos].Inner! : _navItems[pos].Item).FocusState;
        _originState = own != FocusState.Unfocused ? own : FocusState.Programmatic;
        return new BoardFocusRequest(BoardFocus.Keep, NavIds(pos).LaneId, NavIds(pos).TaskId, pos);
    }

    internal void ReturnFocusIfLost(BoardFocusRequest origin)
    {
        if (FocusLost() && BoardNav.Resolve(_navLanes, origin) is { } to) FocusPos(to, FocusState.Programmatic);
    }

    /// <summary>Focus fell somewhere useless (nowhere, the menu bar, the window root), not to a place the user chose.</summary>
    private bool FocusLost()
    {
        if (XamlRoot?.Content is not DependencyObject root || ShellDialogs.IsDialogOpen) return false;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        if (focused is null or MenuBarItem) return true;
        if (focused is TextBox or RichEditBox or ComboBox || !MainWindow.IsInside(focused, root)) return false; // popups (flyouts) are outside root
        return !MainWindow.IsInside(focused, BoardPointerHost) && Shell?.IsInTaskPanel(focused) != true;
    }

    private BoardPos? PosOf(string taskId)
    {
        for (var lane = 0; lane < _navLanes.Count; lane++)
        {
            var row = _navLanes[lane].TaskIds.ToList().IndexOf(taskId);
            if (row >= 0) return new(lane, row + 1);
        }

        return null;
    }

    private void RestoreNavFocus(NavFocus saved)
    {
        var lanes = _navLanes.Select(l => (l.LaneId, l.TaskIds)).ToList();
        // A position this layout lacks (the Kanban Add row in the list) falls back to its lane's header.
        BoardPos Existing(BoardPos p) => _navItems.ContainsKey(p) ? p : p with { Row = 0 };
        if (_pending is { } pending)
        {
            _pending = null;
            if (Environment.TickCount64 <= pending.Until && BoardNav.Resolve(lanes, pending.Req) is { } resolved
                && Existing(resolved) is var to && _navItems.TryGetValue(to, out var item))
            {
                SetRoving(to);
                var want = pending.Req.Kind == BoardFocus.Keep && saved.OnInner && item.Inner is not null ? item.Inner : item.Item;
                if (!want.Focus(pending.State))
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => want.Focus(pending.State));
                want.StartBringIntoView();
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => RetakeFocus(want, pending.State));
                return;
            }
        }

        var pos = Existing(BoardNav.Restore(lanes, saved.LaneId, saved.TaskId, saved.Pos) ?? new BoardPos(0, 0));
        SetRoving(pos);
        if (!saved.OnBoard || !_navItems.TryGetValue(pos, out var target)) return;
        var control = saved.OnInner && target.Inner is not null ? target.Inner : target.Item;
        // The rebuild can land mid-layout; one deferred retry covers a Focus that is refused right away.
        if (!control.Focus(saved.State))
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => control.Focus(saved.State));
    }

    // A closing menu or dialog can move focus after a render, and a later redraw can replace the item: look again for a while.
    private async void RetakeFocus(Control want, FocusState state)
    {
        foreach (var wait in new[] { 0, 250, 750 })
        {
            await Task.Delay(wait);
            if (!FocusLost()) continue;
            if (want.IsLoaded) want.Focus(state);
            else if (_navItems.TryGetValue(_roving, out var at)) at.Item.Focus(state);
        }
    }

    private void SetRoving(BoardPos pos)
    {
        _roving = pos;
        // A collapsed Done rail is registered at two positions; the other one must not switch its tab stop off.
        var current = _navItems.TryGetValue(pos, out var at) ? at.Item : null;
        foreach (var (key, (item, inner)) in _navItems)
        {
            item.IsTabStop = key == pos || ReferenceEquals(item, current);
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

    internal void FocusLaneForTest(string laneId)
    {
        var lane = _navLanes.FindIndex(l => l.LaneId == laneId);
        if (lane >= 0) FocusPos(new(lane, 0), FocusState.Keyboard);
    }

    internal void FocusTaskForReturn(string taskId)
    {
        if (PosOf(taskId) is { } pos) FocusPos(pos, FocusState.Keyboard);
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
        if (Shell is not { } shell || shell.Session.DragActive || ShellDialogs.IsDialogOpen) return false;
        if (!TryFocusedPos(out var at, out var onInner)) return false;
        // A collapsed Done lane is a button: Enter or Space opens it, where on a header they would step into the lane.
        if (!ctrl && !alt && !shift && !onInner && key is VirtualKey.Enter or VirtualKey.Space
            && _navItems.TryGetValue(at, out var stop) && stop.Item is BoardFocusItem { IsRail: true } rail)
        {
            rail.InvokeAction?.Invoke();
            return true;
        }

        var counts = _navLanes.Select(l => l.TaskIds.Count).ToList();
        var (action, to) = _listView
            ? BoardNav.RouteList(counts, at, onInner, (int)key, ctrl, alt, shift)
            : BoardNav.Route(counts, at, onInner, (int)key, ctrl, alt, shift);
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
        if (_board is null) return;
        if (_listView) RenderList(_board);
        else RenderLanes(_board);
    }

    /// <summary>Types into a lane's composer and runs the Enter path.</summary>
    internal Task AddFromComposerForTestAsync(string laneId, string title)
    {
        var lane = _navLanes.FindIndex(l => l.LaneId == laneId);
        var add = _navItems[new(lane, _navLanes[lane].TaskIds.Count + 1)].Item;
        var box = (TextBox)((Panel)add.Parent).Children[1];
        add.Visibility = Visibility.Collapsed;
        box.Visibility = Visibility.Visible;
        box.UpdateLayout();
        box.Focus(FocusState.Keyboard);
        box.Text = title;
        return CreateTaskInLaneAsync(laneId, title, laneComposer: box);
    }

    private void OnLanesPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        e.Handled = HandleBoardKey(e.Key, Down(VirtualKey.Control), Down(VirtualKey.Menu), Down(VirtualKey.Shift));
    }
}
