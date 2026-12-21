using System.Text.Json;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public class BoardDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Defaults_are_not_custom() => Assert.False(new BoardDisplay().IsCustom);

    [Theory]
    [InlineData(nameof(BoardDisplay.ShowBacklog), false)]
    [InlineData(nameof(BoardDisplay.ShowTaskId), false)]
    [InlineData(nameof(BoardDisplay.ShowPriority), false)]
    [InlineData(nameof(BoardDisplay.ShowDueDate), false)]
    [InlineData(nameof(BoardDisplay.ShowLabels), false)]
    [InlineData(nameof(BoardDisplay.ShowModule), true)]
    [InlineData(nameof(BoardDisplay.Compact), true)]
    public void Changing_any_option_is_custom(string property, bool value)
    {
        var display = new BoardDisplay();
        var changed = property switch
        {
            nameof(BoardDisplay.ShowBacklog) => display with { ShowBacklog = value },
            nameof(BoardDisplay.ShowTaskId) => display with { ShowTaskId = value },
            nameof(BoardDisplay.ShowPriority) => display with { ShowPriority = value },
            nameof(BoardDisplay.ShowDueDate) => display with { ShowDueDate = value },
            nameof(BoardDisplay.ShowLabels) => display with { ShowLabels = value },
            nameof(BoardDisplay.ShowModule) => display with { ShowModule = value },
            _ => display with { Compact = value },
        };
        Assert.True(changed.IsCustom);
    }

    [Fact]
    public void The_done_lane_is_open_by_default_and_a_change_is_custom()
    {
        Assert.Equal(DoneLaneState.Expanded, new BoardDisplay().DoneLane);
        Assert.True((new BoardDisplay() with { DoneLane = DoneLaneState.Collapsed }).IsCustom);
        Assert.True((new BoardDisplay() with { DoneLane = DoneLaneState.Hidden }).IsCustom);
    }

    [Theory]
    [InlineData(DoneLaneState.Expanded, DoneLaneState.Collapsed)]
    [InlineData(DoneLaneState.Collapsed, DoneLaneState.Expanded)]
    [InlineData(DoneLaneState.Hidden, DoneLaneState.Collapsed)]
    public void The_shortcut_toggles_between_open_and_collapsed(DoneLaneState from, DoneLaneState to) =>
        Assert.Equal(to, BoardDisplay.Toggled(from));

    [Fact]
    public void A_done_window_other_than_the_default_is_custom()
    {
        Assert.True((new BoardDisplay() with { DoneWindow = BoardDisplay.DoneWeek }).IsCustom);
        Assert.True((new BoardDisplay() with { DoneWindow = BoardDisplay.DoneAll }).IsCustom);
    }

    [Fact]
    public void Done_cutoff_follows_the_window()
    {
        Assert.Equal(Now.AddDays(-7).ToUnixTimeMilliseconds(), (new BoardDisplay() with { DoneWindow = BoardDisplay.DoneWeek }).DoneCutoffUtcMillis(Now));
        Assert.Equal(Now.AddDays(-30).ToUnixTimeMilliseconds(), new BoardDisplay().DoneCutoffUtcMillis(Now));
        Assert.Null((new BoardDisplay() with { DoneWindow = BoardDisplay.DoneAll }).DoneCutoffUtcMillis(Now));
        Assert.Equal(Now.AddDays(-30).ToUnixTimeMilliseconds(), (new BoardDisplay() with { DoneWindow = "nonsense" }).DoneCutoffUtcMillis(Now));
    }

    [Fact]
    public void It_survives_a_round_trip_through_the_preferences_file()
    {
        var display = new BoardDisplay { ShowModule = true, Compact = true, DoneWindow = BoardDisplay.DoneAll, DoneLane = DoneLaneState.Hidden };
        var back = JsonSerializer.Deserialize<BoardDisplay>(JsonSerializer.Serialize(display));
        Assert.Equal(display, back);
        Assert.Contains("\"Hidden\"", JsonSerializer.Serialize(display));
        Assert.Equal(new BoardDisplay(), JsonSerializer.Deserialize<BoardDisplay>("{}"));
    }

    [Fact]
    public void List_layout_is_not_custom() => Assert.False((new BoardDisplay() with { ListLayout = true }).IsCustom);

    [Fact]
    public void List_layout_round_trips_and_a_missing_field_is_null()
    {
        var back = JsonSerializer.Deserialize<BoardDisplay>(JsonSerializer.Serialize(new BoardDisplay { ListLayout = true }));
        Assert.True(back!.ListLayout);
        Assert.Null(JsonSerializer.Deserialize<BoardDisplay>("{}")!.ListLayout);
    }
}
