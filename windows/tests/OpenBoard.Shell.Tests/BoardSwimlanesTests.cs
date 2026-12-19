using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class BoardSwimlanesTests
{
    private static readonly LabelSummary[] Labels = [new() { Id = "l1", Name = "Bug" }, new() { Id = "l2", Name = "UI" }];
    private static readonly ModuleSummary[] Modules = [new() { Id = "m1", Name = "Core" }];

    [Fact]
    public void Rows_follow_upstream_order_and_always_end_with_the_empty_row()
    {
        Assert.Equal(["priority:urgent", "priority:high", "priority:medium", "priority:low", "priority:none"],
            BoardSwimlanes.Rows(BoardSwimlanes.Priority, Labels, Modules).Select(r => r.Key));
        Assert.Equal(["label:l1", "label:l2", "label:none"], BoardSwimlanes.Rows(BoardSwimlanes.Label, Labels, Modules).Select(r => r.Key));
        Assert.Equal(["module:m1", "module:none"], BoardSwimlanes.Rows(BoardSwimlanes.Module, Labels, Modules).Select(r => r.Key));
        Assert.Empty(BoardSwimlanes.Rows(BoardSwimlanes.None, Labels, Modules));
    }

    [Fact]
    public void Matches_puts_a_task_in_each_of_its_labels_and_in_no_label_only_when_it_has_none()
    {
        var rows = BoardSwimlanes.Rows(BoardSwimlanes.Label, Labels, Modules);
        var both = new TaskSummary { LabelIds = ["l1", "l2"] };
        var none = new TaskSummary();
        Assert.Equal(["label:l1", "label:l2"], rows.Where(r => BoardSwimlanes.Matches(both, r)).Select(r => r.Key));
        Assert.Equal(["label:none"], rows.Where(r => BoardSwimlanes.Matches(none, r)).Select(r => r.Key));
        var modules = BoardSwimlanes.Rows(BoardSwimlanes.Module, Labels, Modules);
        Assert.Equal(["module:none"], modules.Where(r => BoardSwimlanes.Matches(new TaskSummary { ModuleId = "" }, r)).Select(r => r.Key));
        Assert.Equal(["module:m1"], modules.Where(r => BoardSwimlanes.Matches(new TaskSummary { ModuleId = "m1" }, r)).Select(r => r.Key));
        var priorities = BoardSwimlanes.Rows(BoardSwimlanes.Priority, Labels, Modules);
        Assert.Equal(["priority:high"], priorities.Where(r => BoardSwimlanes.Matches(new TaskSummary { Priority = "high" }, r)).Select(r => r.Key));
    }

    [Fact]
    public void Change_names_what_a_drop_into_another_row_sets()
    {
        var labels = BoardSwimlanes.Rows(BoardSwimlanes.Label, Labels, Modules);
        Assert.Null(BoardSwimlanes.Change(labels[0], labels[0]));
        Assert.Equal(new SwimlaneChange("label", "l1", "l2"), BoardSwimlanes.Change(labels[0], labels[1]));
        Assert.Equal(new SwimlaneChange("label", "l2", null), BoardSwimlanes.Change(labels[1], labels[2]));
        var priorities = BoardSwimlanes.Rows(BoardSwimlanes.Priority, Labels, Modules);
        Assert.Equal(new SwimlaneChange("priority", null, "low"), BoardSwimlanes.Change(priorities[0], priorities[3]));
        var modules = BoardSwimlanes.Rows(BoardSwimlanes.Module, Labels, Modules);
        Assert.Equal(new SwimlaneChange("module", null, null), BoardSwimlanes.Change(modules[0], modules[1]));
        Assert.Null(BoardSwimlanes.Change(modules[0], null));
    }

    [Fact]
    public void LaneIndex_turns_a_cell_slot_into_a_lane_position()
    {
        string[] lane = ["a", "b", "c", "d"];
        Assert.Equal(1u, BoardSwimlanes.LaneIndex(lane, ["b", "d"], 0));
        Assert.Equal(3u, BoardSwimlanes.LaneIndex(lane, ["b", "d"], 1));
        Assert.Equal(4u, BoardSwimlanes.LaneIndex(lane, ["b", "d"], 2)); // after the cell's last card
        Assert.Equal(4u, BoardSwimlanes.LaneIndex(lane, [], 0)); // an empty cell: the end of the lane
    }

    [Fact]
    public void Display_swimlanes_default_to_none()
    {
        Assert.Equal("none", new BoardDisplay().Swimlanes);
        Assert.False(new BoardDisplay().IsCustom);
        Assert.True(new BoardDisplay { Swimlanes = "label" }.IsCustom);
        Assert.False(BoardSwimlanes.IsGrouped("none"));
    }
}
