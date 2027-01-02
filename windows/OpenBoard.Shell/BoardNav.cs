namespace OpenBoard.Shell;

public enum BoardNavAction { None, Move, Open }

/// <summary>Row 0 = lane header, 1..n = cards, n+1 = the lane's "Add work item" row.</summary>
public readonly record struct BoardPos(int Lane, int Row);

/// <summary>Keep: task stays on the board, focus follows it. Leave: task leaves its lane, focus goes to its old neighbour. Show: focus goes to a new or restored task or lane.</summary>
public enum BoardFocus { Keep, Leave, Show }

/// <summary>Where focus should go after a command; Pos is the focus position before it.</summary>
public readonly record struct BoardFocusRequest(BoardFocus Kind, string? LaneId, string? TaskId, BoardPos Pos);

/// <summary>Pure model for roving-focus keyboard navigation of the board (no WinUI types, so it is unit-testable).</summary>
public static class BoardNav
{
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Enter = 0x0D, Space = 0x20, Esc = 0x1B, Home = 0x24, End = 0x23, PageUp = 0x21, PageDown = 0x22;

    public static (BoardNavAction Action, BoardPos To) Route(IReadOnlyList<int> cardCounts, BoardPos at, bool onInner, int vk, bool ctrl, bool alt, bool shift)
    {
        int L = cardCounts.Count;
        var none = (BoardNavAction.None, at);
        if (ctrl || alt || shift || L == 0 || at.Lane < 0 || at.Lane >= L) return none;
        int n = cardCounts[at.Lane], lane = at.Lane, r = at.Row;
        if (r < 0 || r > n + 1) return none;

        bool arrow = vk is Left or Up or Right or Down;
        if (onInner)
        {
            if (vk == Esc) return (BoardNavAction.Move, at);
            if (!arrow) return none;
        }

        var move = (BoardNavAction.Move, at);
        BoardPos Go(int l, int row) => new(l, row);
        int t = Math.Clamp(lane + (vk == Left ? -1 : 1), 0, L - 1);
        int tn = cardCounts[t];

        if (r == 0)
            return vk switch
            {
                Left or Right => (BoardNavAction.Move, Go(t, 0)),
                Down or Enter or Space => (BoardNavAction.Move, Go(lane, 1)),
                Up => move,
                Home => (BoardNavAction.Move, Go(0, 0)),
                End => (BoardNavAction.Move, Go(L - 1, 0)),
                _ => none,
            };

        if (r <= n)
            return vk switch
            {
                Up => (BoardNavAction.Move, Go(lane, r - 1)),
                Down => (BoardNavAction.Move, Go(lane, r + 1)),
                Left or Right => t == lane ? move : (BoardNavAction.Move, Go(t, tn == 0 ? 0 : Math.Min(r, tn))),
                Enter or Space => (BoardNavAction.Open, at),
                Home => (BoardNavAction.Move, Go(lane, 1)),
                End => (BoardNavAction.Move, Go(lane, n)),
                Esc => (BoardNavAction.Move, Go(lane, 0)),
                _ => none,
            };

        return vk switch
        {
            Up => (BoardNavAction.Move, Go(lane, n)),
            Down => move,
            Left or Right => t == lane ? move : (BoardNavAction.Move, Go(t, tn + 1)),
            Home => (BoardNavAction.Move, Go(lane, 1)),
            End => (BoardNavAction.Move, Go(lane, Math.Max(n, 1))),
            Esc => (BoardNavAction.Move, Go(lane, 0)),
            _ => none,
        };
    }

    /// <summary>List view: one column, so Left/Right are not handled and groups are reached with PageUp/PageDown. Row 0 = group header, 1..n = tasks; there is no Add row.</summary>
    public static (BoardNavAction Action, BoardPos To) RouteList(IReadOnlyList<int> cardCounts, BoardPos at, bool onInner, int vk, bool ctrl, bool alt, bool shift)
    {
        int L = cardCounts.Count;
        var none = (BoardNavAction.None, at);
        if (ctrl || alt || shift || L == 0 || at.Lane < 0 || at.Lane >= L) return none;
        int n = cardCounts[at.Lane], lane = at.Lane, r = at.Row;
        if (r < 0 || r > n) return none;

        var move = (BoardNavAction.Move, at);
        if (onInner)
        {
            if (vk == Esc) return move;
            if (vk is not (Up or Down or PageUp or PageDown or Home or End)) return none;
        }

        (BoardNavAction, BoardPos) Go(int l, int row) => (BoardNavAction.Move, new BoardPos(l, row));
        return vk switch
        {
            Up => r > 0 ? Go(lane, r - 1) : lane > 0 ? Go(lane - 1, cardCounts[lane - 1]) : move,
            Down => r < n ? Go(lane, r + 1) : lane < L - 1 ? Go(lane + 1, 0) : move,
            Home => Go(0, 0),
            End => Go(L - 1, cardCounts[L - 1]),
            PageDown => lane < L - 1 ? Go(lane + 1, 0) : move,
            PageUp => r > 0 ? Go(lane, 0) : lane > 0 ? Go(lane - 1, 0) : move,
            Enter or Space => r > 0 ? (BoardNavAction.Open, at) : n > 0 ? Go(lane, 1) : move,
            Esc => r > 0 ? Go(lane, 0) : none,
            _ => none,
        };
    }

    /// <summary>follow:false treats the task as gone, so focus lands beside it in its old lane even if the id now lives elsewhere (mark done).</summary>
    public static BoardPos? Restore(IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)> lanes, string? laneId, string? taskId, BoardPos previous, bool follow = true)
    {
        if (lanes.Count == 0) return null;
        if (taskId != null && follow)
            for (int i = 0; i < lanes.Count; i++)
            {
                int k = lanes[i].TaskIds.ToList().IndexOf(taskId);
                if (k >= 0) return new(i, k + 1);
            }
        if (laneId != null)
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i].LaneId != laneId) continue;
                int c = lanes[i].TaskIds.Count;
                if (previous.Row == 0) return new(i, 0);
                if (taskId == null) return new(i, c + 1); // Add row: its index is ambiguous after a rebuild
                return new(i, c == 0 ? 0 : Math.Min(previous.Row, c)); // task deleted
            }
        return new(Math.Min(previous.Lane, lanes.Count - 1), 0);
    }

    /// <summary>Resolves a focus request against the rebuilt board; null when there is nothing to focus.</summary>
    public static BoardPos? Resolve(IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)> lanes, BoardFocusRequest req)
    {
        if (lanes.Count == 0) return null;
        if (req.Kind != BoardFocus.Show) return Restore(lanes, req.LaneId, req.TaskId, req.Pos, req.Kind == BoardFocus.Keep);
        if (req.TaskId != null)
            for (int i = 0; i < lanes.Count; i++)
            {
                int k = lanes[i].TaskIds.ToList().IndexOf(req.TaskId);
                if (k >= 0) return new(i, k + 1);
            }
        if (req.LaneId != null)
            for (int i = 0; i < lanes.Count; i++)
                if (lanes[i].LaneId == req.LaneId) return new(i, 0);
        return null;
    }

    /// <summary>Decides how focus should be handled after a command, so every command shares one rule.</summary>
    public static BoardFocusRequest? Plan(BoardFocus kind, string? targetTaskId, string? targetLaneId, (string? LaneId, string? TaskId, BoardPos Pos)? origin)
    {
        if (kind == BoardFocus.Show) return new(BoardFocus.Show, targetLaneId, targetTaskId, default);
        if (origin is not { } o) return null;
        // Acting on a card other than the focused one must not move focus.
        var k = kind == BoardFocus.Leave && o.TaskId == targetTaskId ? BoardFocus.Leave : BoardFocus.Keep;
        return new(k, o.LaneId, o.TaskId, o.Pos);
    }

    public static string CardName(string id, string title, string priority, string? due, IReadOnlyList<string> labels, int blockedBy = 0, (int Done, int Total) subtasks = default)
    {
        var parts = new List<string> { id, title };
        if (!string.IsNullOrEmpty(priority) && !priority.Equals("none", StringComparison.OrdinalIgnoreCase))
            parts.Add(char.ToUpperInvariant(priority[0]) + priority[1..]);
        if (!string.IsNullOrEmpty(due)) parts.Add($"due {due}");
        parts.AddRange(labels);
        if (blockedBy > 0) parts.Add($"blocked by {blockedBy}");
        if (subtasks.Total > 0) parts.Add(Subtasks.ProgressText(subtasks));
        return string.Join(", ", parts);
    }

    public static string LaneName(string name, int count) => $"{name}, {count} work item{(count == 1 ? "" : "s")}";
}
