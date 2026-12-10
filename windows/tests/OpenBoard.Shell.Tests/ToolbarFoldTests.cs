using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public class ToolbarFoldTests
{
    [Fact]
    public void Unknown_header_width_never_collapses() => Assert.False(ToolbarFold.ShouldCollapse(0, 200, 900));

    [Fact]
    public void Compact_header_compares_with_the_whole_width()
    {
        Assert.True(ToolbarFold.ShouldCollapse(560, 300, 600));
        Assert.False(ToolbarFold.ShouldCollapse(560, 300, 550));
    }

    [Fact]
    public void Wide_header_leaves_room_for_the_breadcrumb_and_gap()
    {
        Assert.False(ToolbarFold.ShouldCollapse(1000, 200, 784));
        Assert.True(ToolbarFold.ShouldCollapse(1000, 200, 785));
    }
}
