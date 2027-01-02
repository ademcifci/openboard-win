using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class BoardFiltersTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly HashSet<string> Done = ["done-lane"];

    private static TaskSummary Task(string kind = "task", string priority = "none", string lane = "todo",
        string? due = null, string? module = null, params string[] labels) =>
        new() { Kind = kind, Priority = priority, LaneId = lane, DueDate = due, ModuleId = module, LabelIds = [.. labels] };

    private static bool Match(BoardFilters f, TaskSummary t) => f.Matches(t, Done, Today);

    [Fact]
    public void Empty_filters_match_everything_and_are_inactive()
    {
        var f = new BoardFilters();
        Assert.False(f.IsActive);
        Assert.True(Match(f, Task()));
    }

    [Fact]
    public void New_item_takes_the_filters_so_it_stays_in_view()
    {
        var f = new BoardFilters();
        var plain = f.NewItem();
        Assert.Equal(("task", "none", null), (plain.Kind, plain.Priority, plain.ModuleId));
        Assert.Empty(plain.LabelIds);

        f.Kinds.Add("improvement");
        f.Kinds.Add("Bug");
        f.Priorities.Add("low");
        f.Priorities.Add("urgent");
        f.ModuleId = "m1";
        f.LabelIds.Add("l1");
        var filtered = f.NewItem();
        Assert.Equal(("bug", "urgent", "m1"), (filtered.Kind, filtered.Priority, filtered.ModuleId));
        Assert.Equal(["l1"], filtered.LabelIds);
        Assert.True(Match(f, Task(filtered.Kind, filtered.Priority, module: filtered.ModuleId, labels: [.. filtered.LabelIds])));

        f.Kinds.Add("task");
        f.Priorities.Add("none");
        Assert.Equal(("task", "none"), (f.NewItem().Kind, f.NewItem().Priority));
    }

    [Fact]
    public void Or_within_a_category()
    {
        var f = new BoardFilters();
        f.Kinds.Add("bug");
        f.Kinds.Add("feature");
        Assert.True(Match(f, Task(kind: "bug")));
        Assert.True(Match(f, Task(kind: "Feature")));
        Assert.False(Match(f, Task(kind: "task")));
    }

    [Fact]
    public void And_across_categories()
    {
        var f = new BoardFilters();
        f.Kinds.Add("bug");
        f.Priorities.Add("high");
        f.LabelIds.Add("l1");
        Assert.True(Match(f, Task("bug", "high", labels: "l1")));
        Assert.False(Match(f, Task("bug", "low", labels: "l1")));
        Assert.False(Match(f, Task("task", "high", labels: "l1")));
        Assert.False(Match(f, Task("bug", "high", labels: "l2")));
    }

    [Fact]
    public void Module_matches_only_that_module()
    {
        var f = new BoardFilters { ModuleId = "m1" };
        Assert.True(Match(f, Task(module: "m1")));
        Assert.False(Match(f, Task(module: "m2")));
        Assert.False(Match(f, Task()));
    }

    [Fact]
    public void Hide_done_uses_the_done_lanes()
    {
        var f = new BoardFilters { HideDone = true };
        Assert.False(Match(f, Task(lane: "done-lane")));
        Assert.True(Match(f, Task(lane: "todo")));
    }

    [Theory]
    [InlineData("2026-12-11", true)]
    [InlineData("2026-12-18", true)]
    [InlineData("2026-12-19", false)]
    [InlineData("2026-12-10", false)]
    [InlineData(null, false)]
    [InlineData("soon", false)]
    public void Due_soon_is_today_through_seven_days(string? due, bool expected)
    {
        var f = new BoardFilters { DueSoon = true };
        Assert.Equal(expected, Match(f, Task(due: due)));
    }

    [Fact]
    public void Clear_empties_every_category_and_ClearScope_only_module_and_labels()
    {
        var f = new BoardFilters { ModuleId = "m", HideDone = true, DueSoon = true };
        f.Kinds.Add("bug");
        f.Priorities.Add("high");
        f.LabelIds.Add("l");

        f.ClearScope();
        Assert.False(f.ScopeIsActive);
        Assert.True(f.IsActive);

        f.Clear();
        Assert.False(f.IsActive);
    }

    [Fact]
    public void Prune_removes_stale_label_and_module()
    {
        var f = new BoardFilters { ModuleId = "gone" };
        f.LabelIds.UnionWith(["keep", "gone"]);
        Assert.True(f.Prune(new HashSet<string> { "keep" }, new HashSet<string> { "m1" }));
        Assert.Equal(["keep"], f.LabelIds);
        Assert.Null(f.ModuleId);
    }

    [Fact]
    public void Prune_keeps_existing_and_returns_false()
    {
        var f = new BoardFilters { ModuleId = "m1" };
        f.LabelIds.Add("l1");
        Assert.False(f.Prune(new HashSet<string> { "l1" }, new HashSet<string> { "m1" }));
        Assert.Equal("m1", f.ModuleId);
        Assert.Contains("l1", f.LabelIds);
    }

    [Fact]
    public void Save_and_Load_round_trip_and_inactive_saves_null()
    {
        var f = new BoardFilters();
        Assert.Null(f.Save());
        f.Kinds.Add("bug");
        f.Priorities.Add("high");
        f.LabelIds.Add("l1");
        f.ModuleId = "m1";
        f.HideDone = true;
        var g = new BoardFilters();
        g.Load(f.Save());
        Assert.Equal(f.Save()!.Kinds, g.Save()!.Kinds);
        Assert.Contains("high", g.Priorities);
        Assert.Contains("l1", g.LabelIds);
        Assert.Equal("m1", g.ModuleId);
        Assert.True(g.HideDone);
        Assert.False(g.DueSoon);
        g.Load(null);
        Assert.False(g.IsActive);
    }
}
