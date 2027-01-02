using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class BoardNavTests
{
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Enter = 0x0D, Space = 0x20, Esc = 0x1B, Home = 0x24, End = 0x23;
    private static readonly int[] Counts = { 3, 0, 2 }; // lane 1 is empty

    private static (BoardNavAction, BoardPos) Route(int lane, int row, int vk, bool onInner = false, int[]? counts = null,
        bool ctrl = false, bool alt = false, bool shift = false) =>
        BoardNav.Route(counts ?? Counts, new BoardPos(lane, row), onInner, vk, ctrl, alt, shift);

    private static void Moves(int lane, int row, int vk, int toLane, int toRow, int[]? counts = null) =>
        Assert.Equal((BoardNavAction.Move, new BoardPos(toLane, toRow)), Route(lane, row, vk, counts: counts));

    private static void NoneAt(int lane, int row, int vk, bool onInner = false) =>
        Assert.Equal((BoardNavAction.None, new BoardPos(lane, row)), Route(lane, row, vk, onInner));

    // Header
    [Theory]
    [InlineData(0, Right, 1, 0)]
    [InlineData(2, Left, 1, 0)]
    [InlineData(0, Left, 0, 0)]
    [InlineData(2, Right, 2, 0)]
    [InlineData(0, Down, 0, 1)]
    [InlineData(0, Enter, 0, 1)]
    [InlineData(0, Space, 0, 1)]
    [InlineData(1, Enter, 1, 1)] // empty lane: row 1 is the Add row
    [InlineData(0, Up, 0, 0)]
    [InlineData(1, Home, 0, 0)]
    [InlineData(1, End, 2, 0)]
    public void Header(int lane, int vk, int toLane, int toRow) => Moves(lane, 0, vk, toLane, toRow);

    [Fact] public void Header_escape_is_none() => NoneAt(0, 0, Esc);

    // Card
    [Theory]
    [InlineData(0, 2, Up, 0, 1)]
    [InlineData(0, 1, Up, 0, 0)]
    [InlineData(0, 2, Down, 0, 3)]
    [InlineData(0, 3, Down, 0, 4)] // last card -> Add row
    [InlineData(0, 3, Home, 0, 1)]
    [InlineData(0, 1, End, 0, 3)]
    [InlineData(0, 2, Esc, 0, 0)]
    [InlineData(0, 3, Right, 1, 0)] // empty lane -> header
    [InlineData(2, 1, Left, 1, 0)]
    [InlineData(0, 1, Right, 1, 0)]
    public void Card(int lane, int row, int vk, int toLane, int toRow) => Moves(lane, row, vk, toLane, toRow);

    [Fact] public void Card_into_shorter_lane_clamps() => Moves(0, 3, Right, 1, 2, new[] { 3, 2 });
    [Fact] public void Card_keeps_row_in_longer_lane() => Moves(0, 2, Right, 1, 2, new[] { 3, 5 });
    [Fact] public void Card_no_wrap_at_first_lane() => Moves(0, 2, Left, 0, 2);
    [Fact] public void Card_no_wrap_at_last_lane() => Moves(2, 2, Right, 2, 2);

    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    public void Card_open(int vk) => Assert.Equal((BoardNavAction.Open, new BoardPos(0, 2)), Route(0, 2, vk));

    // Add row
    [Theory]
    [InlineData(0, 4, Up, 0, 3)]
    [InlineData(1, 1, Up, 1, 0)] // empty lane: Up goes to header
    [InlineData(0, 4, Down, 0, 4)]
    [InlineData(0, 4, Left, 0, 4)]
    [InlineData(2, 3, Right, 2, 3)]
    [InlineData(0, 4, Right, 1, 1)]
    [InlineData(2, 3, Left, 1, 1)]
    [InlineData(1, 1, Right, 2, 3)]
    [InlineData(0, 4, Home, 0, 1)]
    [InlineData(0, 4, End, 0, 3)]
    [InlineData(1, 1, End, 1, 1)]
    [InlineData(0, 4, Esc, 0, 0)]
    public void AddRow(int lane, int row, int vk, int toLane, int toRow) => Moves(lane, row, vk, toLane, toRow);

    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    public void AddRow_enter_space_are_none(int vk) => NoneAt(0, 4, vk);

    [Fact] public void Single_lane_left_right_stay() { Moves(0, 0, Left, 0, 0, new[] { 2 }); Moves(0, 1, Right, 0, 1, new[] { 2 }); }

    // Guards
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Modifiers_are_none(bool ctrl, bool alt, bool shift) =>
        Assert.Equal((BoardNavAction.None, new BoardPos(0, 1)), Route(0, 1, Down, ctrl: ctrl, alt: alt, shift: shift));

    [Fact] public void No_lanes_is_none() => Assert.Equal((BoardNavAction.None, new BoardPos(0, 0)), Route(0, 0, Down, counts: Array.Empty<int>()));
    [Fact] public void Lane_out_of_range_is_none() => NoneAt(3, 0, Down);
    [Fact] public void Row_out_of_range_is_none() => NoneAt(0, 5, Down);
    [Fact] public void Unlisted_key_is_none() => NoneAt(0, 1, 0x41);

    // Inner button
    [Fact] public void Inner_escape_returns_to_item() => Assert.Equal((BoardNavAction.Move, new BoardPos(0, 2)), Route(0, 2, Esc, onInner: true));
    [Fact] public void Inner_arrows_act_as_from_item() => Moves2(0, 2, Down, 0, 3);
    [Fact] public void Inner_right_moves_lane() => Moves2(0, 2, Right, 1, 0);
    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    [InlineData(Home)]
    [InlineData(End)]
    public void Inner_other_keys_are_none(int vk) => NoneAt(0, 2, vk, onInner: true);

    private static void Moves2(int lane, int row, int vk, int toLane, int toRow) =>
        Assert.Equal((BoardNavAction.Move, new BoardPos(toLane, toRow)), Route(lane, row, vk, onInner: true));

    // Restore
    private static IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)> Lanes(params (string, string[])[] l) =>
        l.Select(x => (x.Item1, (IReadOnlyList<string>)x.Item2)).ToList();

    private static readonly IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)> Board =
        Lanes(("a", new[] { "t1", "t2", "t3" }), ("b", new[] { "t4" }));

    [Fact] public void Restore_card_moved_lanes() => Assert.Equal(new BoardPos(1, 1), BoardNav.Restore(Board, "a", "t4", new BoardPos(0, 2)));
    [Fact] public void Restore_card_kept() => Assert.Equal(new BoardPos(0, 3), BoardNav.Restore(Board, "a", "t3", new BoardPos(0, 3)));
    [Fact] public void Restore_deleted_middle_card() => Assert.Equal(new BoardPos(0, 2), BoardNav.Restore(Lanes(("a", new[] { "t1", "t3" })), "a", "t2", new BoardPos(0, 2)));
    [Fact] public void Restore_deleted_last_card() => Assert.Equal(new BoardPos(0, 2), BoardNav.Restore(Lanes(("a", new[] { "t1", "t2" })), "a", "t3", new BoardPos(0, 3)));
    [Fact] public void Restore_deleted_only_card() => Assert.Equal(new BoardPos(0, 0), BoardNav.Restore(Lanes(("a", Array.Empty<string>())), "a", "t1", new BoardPos(0, 1)));
    [Fact] public void Restore_lane_deleted() => Assert.Equal(new BoardPos(1, 0), BoardNav.Restore(Board, "gone", null, new BoardPos(1, 0)));
    [Fact] public void Restore_last_lane_deleted() => Assert.Equal(new BoardPos(1, 0), BoardNav.Restore(Board, "c", "x", new BoardPos(2, 1)));
    [Fact] public void Restore_hidden_lane() => Assert.Equal(new BoardPos(0, 0), BoardNav.Restore(Board, "hidden", null, new BoardPos(0, 2)));
    [Fact] public void Restore_add_row_kept() => Assert.Equal(new BoardPos(0, 4), BoardNav.Restore(Board, "a", null, new BoardPos(0, 2)));
    [Fact] public void Restore_header_kept() => Assert.Equal(new BoardPos(1, 0), BoardNav.Restore(Board, "b", null, new BoardPos(1, 0)));
    [Fact] public void Restore_no_lanes_is_null() => Assert.Null(BoardNav.Restore(Lanes(), "a", null, new BoardPos(0, 0)));

    // Resolve / Plan
    private static BoardPos? Resolve(BoardFocus kind, string? laneId, string? taskId, BoardPos prev, IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)>? lanes = null) =>
        BoardNav.Resolve(lanes ?? Board, new BoardFocusRequest(kind, laneId, taskId, prev));

    [Theory]
    [InlineData("t2", 0, 2, 0, 2)] // middle -> next card slides up
    [InlineData("t1", 0, 1, 0, 1)] // first -> new first
    public void Leave_picks_successor(string gone, int pl, int pr, int el, int er)
    {
        var after = Lanes(("a", new[] { "t1", "t2", "t3" }.Where(x => x != gone).ToArray()), ("b", new[] { "t4" }));
        Assert.Equal(new BoardPos(el, er), Resolve(BoardFocus.Leave, "a", gone, new BoardPos(pl, pr), after));
    }

    [Fact] public void Leave_last_card_goes_to_previous() => Assert.Equal(new BoardPos(0, 2), Resolve(BoardFocus.Leave, "a", "t3", new BoardPos(0, 3), Lanes(("a", new[] { "t1", "t2" }))));
    [Fact] public void Leave_only_card_goes_to_header() => Assert.Equal(new BoardPos(0, 0), Resolve(BoardFocus.Leave, "a", "t1", new BoardPos(0, 1), Lanes(("a", Array.Empty<string>()), ("b", new[] { "t4" }))));
    [Fact] public void Leave_to_other_lane_stays_in_old_lane() =>
        Assert.Equal(new BoardPos(0, 2), Resolve(BoardFocus.Leave, "a", "t2", new BoardPos(0, 2), Lanes(("a", new[] { "t1", "t3" }), ("done", new[] { "t2" }))));
    [Fact] public void Leave_lane_gone_goes_to_neighbour_header() => Assert.Equal(new BoardPos(1, 0), Resolve(BoardFocus.Leave, "c", "x", new BoardPos(2, 1)));
    [Fact] public void Keep_follows_moved_card() => Assert.Equal(new BoardPos(1, 1), Resolve(BoardFocus.Keep, "a", "t4", new BoardPos(0, 2)));
    [Fact] public void Keep_stale_task_falls_back_to_lane() => Assert.Equal(new BoardPos(1, 1), Resolve(BoardFocus.Keep, "b", "zz", new BoardPos(1, 1)));
    [Fact] public void Keep_stale_ids_fall_back_to_header() => Assert.Equal(new BoardPos(1, 0), Resolve(BoardFocus.Keep, "zz", "yy", new BoardPos(5, 1)));
    [Fact] public void Show_new_task_goes_to_it() => Assert.Equal(new BoardPos(0, 3), Resolve(BoardFocus.Show, "a", "t3", default));
    [Fact] public void Show_lane_only_goes_to_header() => Assert.Equal(new BoardPos(1, 0), Resolve(BoardFocus.Show, "b", null, default));
    [Fact] public void Show_unknown_is_null() => Assert.Null(Resolve(BoardFocus.Show, "zz", "yy", default));
    [Theory]
    [InlineData(BoardFocus.Keep)]
    [InlineData(BoardFocus.Leave)]
    [InlineData(BoardFocus.Show)]
    public void Resolve_empty_board_is_null(BoardFocus kind) => Assert.Null(Resolve(kind, "a", "t1", new BoardPos(0, 1), Lanes()));

    private static readonly (string?, string?, BoardPos) Origin = ("a", "t2", new BoardPos(0, 2));

    [Theory]
    [InlineData(BoardFocus.Keep)]
    [InlineData(BoardFocus.Leave)]
    public void Plan_no_origin_is_null(BoardFocus kind) => Assert.Null(BoardNav.Plan(kind, "t2", "a", null));

    [Fact] public void Plan_show_without_origin() => Assert.Equal(new BoardFocusRequest(BoardFocus.Show, "a", "t9", default), BoardNav.Plan(BoardFocus.Show, "t9", "a", null));
    [Fact] public void Plan_leave_of_focused_card_leaves() => Assert.Equal(new BoardFocusRequest(BoardFocus.Leave, "a", "t2", new BoardPos(0, 2)), BoardNav.Plan(BoardFocus.Leave, "t2", "a", Origin));
    [Fact] public void Plan_leave_of_other_card_keeps_origin() => Assert.Equal(new BoardFocusRequest(BoardFocus.Keep, "a", "t2", new BoardPos(0, 2)), BoardNav.Plan(BoardFocus.Leave, "t3", "a", Origin));
    [Fact] public void Plan_keep_carries_origin() => Assert.Equal(new BoardFocusRequest(BoardFocus.Keep, "a", "t2", new BoardPos(0, 2)), BoardNav.Plan(BoardFocus.Keep, "t4", "b", Origin));

    // List view
    private const int PgUp = 0x21, PgDn = 0x22;
    private static readonly int[] ListCounts = { 2, 0, 3, 0 }; // groups 1 and 3 are empty, last group empty

    private static (BoardNavAction, BoardPos) RL(int lane, int row, int vk, bool onInner = false, int[]? counts = null,
        bool ctrl = false, bool alt = false, bool shift = false) =>
        BoardNav.RouteList(counts ?? ListCounts, new BoardPos(lane, row), onInner, vk, ctrl, alt, shift);

    [Theory]
    [InlineData(0, 0, Down, 0, 1)]
    [InlineData(0, 2, Down, 1, 0)]  // last row -> next header
    [InlineData(1, 0, Down, 2, 0)]  // empty group -> next header
    [InlineData(3, 0, Down, 3, 0)]  // very end stays
    [InlineData(2, 3, Down, 3, 0)]
    [InlineData(0, 2, Up, 0, 1)]
    [InlineData(0, 1, Up, 0, 0)]
    [InlineData(2, 0, Up, 1, 0)]    // previous group empty -> its header
    [InlineData(1, 0, Up, 0, 2)]    // previous group's last row
    [InlineData(0, 0, Up, 0, 0)]    // start stays
    [InlineData(2, 2, Home, 0, 0)]
    [InlineData(0, 0, Home, 0, 0)]
    [InlineData(0, 1, End, 3, 0)]   // empty last group -> its header
    [InlineData(3, 0, End, 3, 0)]
    [InlineData(0, 0, PgDn, 1, 0)]
    [InlineData(0, 2, PgDn, 1, 0)]
    [InlineData(2, 2, PgDn, 3, 0)]
    [InlineData(3, 0, PgDn, 3, 0)]  // last group stays
    [InlineData(2, 2, PgUp, 2, 0)]  // row -> own header
    [InlineData(2, 0, PgUp, 1, 0)]  // header -> previous header
    [InlineData(0, 0, PgUp, 0, 0)]  // first group stays
    [InlineData(0, 0, Enter, 0, 1)]
    [InlineData(0, 0, Space, 0, 1)]
    [InlineData(1, 0, Enter, 1, 0)] // empty group
    [InlineData(1, 0, Space, 1, 0)]
    [InlineData(0, 2, Esc, 0, 0)]
    public void List_moves(int lane, int row, int vk, int toLane, int toRow) =>
        Assert.Equal((BoardNavAction.Move, new BoardPos(toLane, toRow)), RL(lane, row, vk));

    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    public void List_row_enter_space_open(int vk) => Assert.Equal((BoardNavAction.Open, new BoardPos(2, 2)), RL(2, 2, vk));

    [Theory]
    [InlineData(0, 0, Esc)]
    [InlineData(1, 0, Esc)]
    [InlineData(0, 1, Left)]
    [InlineData(0, 0, Right)]
    [InlineData(2, 2, Left)]
    [InlineData(2, 0, Right)]
    [InlineData(0, 1, 0x41)]
    public void List_none(int lane, int row, int vk) => Assert.Equal((BoardNavAction.None, new BoardPos(lane, row)), RL(lane, row, vk));

    [Fact] public void List_inner_escape_returns_to_row() => Assert.Equal((BoardNavAction.Move, new BoardPos(2, 2)), RL(2, 2, Esc, onInner: true));
    [Theory]
    [InlineData(Down, 2, 3)]
    [InlineData(Up, 2, 1)]
    [InlineData(PgUp, 2, 0)]
    [InlineData(PgDn, 3, 0)]
    [InlineData(Home, 0, 0)]
    [InlineData(End, 3, 0)]
    public void List_inner_arrows_act_as_from_row(int vk, int toLane, int toRow) =>
        Assert.Equal((BoardNavAction.Move, new BoardPos(toLane, toRow)), RL(2, 2, vk, onInner: true));
    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    [InlineData(Left)]
    [InlineData(Right)]
    public void List_inner_other_keys_none(int vk) => Assert.Equal((BoardNavAction.None, new BoardPos(2, 2)), RL(2, 2, vk, onInner: true));

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void List_modifiers_none(bool ctrl, bool alt, bool shift) =>
        Assert.Equal((BoardNavAction.None, new BoardPos(0, 1)), RL(0, 1, Down, ctrl: ctrl, alt: alt, shift: shift));

    [Fact] public void List_empty_is_none() => Assert.Equal((BoardNavAction.None, new BoardPos(0, 0)), RL(0, 0, Down, counts: Array.Empty<int>()));
    [Theory]
    [InlineData(4, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 3)]  // n+1 is never valid
    [InlineData(1, 1)]
    [InlineData(0, -1)]
    public void List_bad_position_is_none(int lane, int row) => Assert.Equal((BoardNavAction.None, new BoardPos(lane, row)), RL(lane, row, Down));

    [Fact]
    public void List_every_position_and_key_stays_valid()
    {
        int[] keys = { Left, Up, Right, Down, Enter, Space, Esc, Home, End, PgUp, PgDn, 0x41 };
        for (int l = 0; l < ListCounts.Length; l++)
            for (int r = 0; r <= ListCounts[l]; r++)
                foreach (var vk in keys)
                    foreach (var inner in new[] { false, true })
                    {
                        var (a, to) = RL(l, r, vk, inner);
                        Assert.InRange(to.Lane, 0, ListCounts.Length - 1);
                        Assert.InRange(to.Row, 0, ListCounts[to.Lane]);
                        if (a == BoardNavAction.None || a == BoardNavAction.Open) Assert.Equal(new BoardPos(l, r), to);
                    }
    }

    private static readonly IReadOnlyList<(string LaneId, IReadOnlyList<string> TaskIds)> ListBoard =
        Lanes(("g1", new[] { "t1" }), ("g2", new[] { "t2", "t3" }), ("g3", new[] { "t4" }));

    [Fact] public void List_leave_only_task_group_gone_goes_to_header_at_same_index() =>
        Assert.Equal(new BoardPos(1, 0), Resolve(BoardFocus.Leave, "gx", "x", new BoardPos(1, 1), ListBoard));
    [Fact] public void List_leave_only_task_last_group_gone_goes_to_last_group() =>
        Assert.Equal(new BoardPos(2, 0), Resolve(BoardFocus.Leave, "gx", "x", new BoardPos(3, 1), ListBoard));
    [Fact] public void List_show_new_task_finds_row_in_group() => Assert.Equal(new BoardPos(1, 2), Resolve(BoardFocus.Show, "g2", "t3", default, ListBoard));
    [Fact] public void List_keep_follows_task_moved_to_other_group() => Assert.Equal(new BoardPos(2, 1), Resolve(BoardFocus.Keep, "g1", "t4", new BoardPos(0, 1), ListBoard));

    // Names
    [Fact] public void CardName_full() => Assert.Equal("WEB-12, Fix login, High, due 2026-12-10, bug", BoardNav.CardName("WEB-12", "Fix login", "high", "2026-12-10", new[] { "bug" }));
    [Fact] public void CardName_priority_none() => Assert.Equal("W-1, T, due 2026-01-01", BoardNav.CardName("W-1", "T", "None", "2026-01-01", Array.Empty<string>()));
    [Fact] public void CardName_no_due_two_labels() => Assert.Equal("W-1, T, Low, a, b", BoardNav.CardName("W-1", "T", "low", null, new[] { "a", "b" }));
    [Fact] public void CardName_bare() => Assert.Equal("W-1, T", BoardNav.CardName("W-1", "T", "", "", Array.Empty<string>()));

    [Theory]
    [InlineData(0, "Todo, 0 work items")]
    [InlineData(1, "Todo, 1 work item")]
    [InlineData(5, "Todo, 5 work items")]
    public void LaneName_pluralises(int count, string expected) => Assert.Equal(expected, BoardNav.LaneName("Todo", count));

    [Fact] public void CardName_blocked() => Assert.Equal("W-1, T, Low, due 2026-01-01, a, blocked by 2", BoardNav.CardName("W-1", "T", "low", "2026-01-01", new[] { "a" }, 2));
    [Fact] public void CardName_subtasks() => Assert.Equal("W-1, T, 1 of 2 subtasks done", BoardNav.CardName("W-1", "T", "", "", Array.Empty<string>(), 0, (1, 2)));
    [Fact] public void CardName_not_blocked_is_unchanged() => Assert.Equal("W-1, T", BoardNav.CardName("W-1", "T", "", "", Array.Empty<string>(), 0));

    // Removing a link: next row, else previous, else the Add link button (-1).
    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(1, 3, 1)]
    [InlineData(2, 3, 1)]
    [InlineData(0, 2, 0)]
    [InlineData(1, 2, 0)]
    [InlineData(0, 1, -1)]
    [InlineData(0, 0, -1)]
    public void LinkFocus_after_remove(int index, int count, int expected) => Assert.Equal(expected, LinkFocus.After(index, count));
}
