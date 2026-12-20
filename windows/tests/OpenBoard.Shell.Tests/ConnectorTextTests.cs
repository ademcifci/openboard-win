using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ConnectorTextTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static ConnectorRun Ended(TimeSpan ago, string status = "") =>
        new() { EndedAt = (Now - ago).ToUnixTimeMilliseconds(), Status = status };

    [Fact]
    public void Running_shows_its_status_or_a_default() =>
        Assert.Equal(["Running…", "Fetching"], [
            ConnectorText.Summary(new() { Running = true }, Now),
            ConnectorText.Summary(new() { Running = true, LiveStatus = "Fetching" }, Now)]);

    [Fact]
    public void Attention_wins_over_the_last_run() =>
        Assert.Equal("Needs Token.", ConnectorText.Summary(new() { Attention = "Needs Token.", LastRun = Ended(TimeSpan.Zero) }, Now));

    [Fact]
    public void Never_run_is_off_or_not_run_yet() =>
        Assert.Equal(["Off", "Not run yet", "Not run yet"], [
            ConnectorText.Summary(new(), Now),
            ConnectorText.Summary(new() { Enabled = true }, Now),
            ConnectorText.Summary(new() { Projects = ["p1"] }, Now)]);

    [Fact]
    public void The_last_run_says_when_with_or_without_a_status() =>
        Assert.Equal(["Ran 5 minutes ago", "3 added · 1 hour ago", "Ran just now"], [
            ConnectorText.Summary(new() { LastRun = Ended(TimeSpan.FromMinutes(5)) }, Now),
            ConnectorText.Summary(new() { LastRun = Ended(TimeSpan.FromHours(1), "3 added") }, Now),
            ConnectorText.Summary(new() { LastRun = Ended(TimeSpan.FromSeconds(10)) }, Now)]);

    [Fact]
    public void Attention_label_names_one_or_counts_many()
    {
        Assert.Null(ConnectorText.AttentionLabel([]));
        Assert.Equal("Broken needs a look: Needs Token.", ConnectorText.AttentionLabel([new() { Name = "Broken", Attention = "Needs Token." }]));
        Assert.Equal("2 connectors need a look", ConnectorText.AttentionLabel([new() { Name = "A", Attention = "x" }, new() { Name = "B", Attention = "y" }]));
    }

    [Theory]
    [InlineData("schedule", "", "On a schedule")]
    [InlineData("schedule", "5m", "Every 5m")]
    [InlineData("schedule", "*/5 * * * *", "At */5 * * * *")]
    [InlineData("schedule", "@hourly", "At @hourly")]
    [InlineData("always", "", "Always running")]
    [InlineData("on-change", "", "When the board changes")]
    [InlineData("manual", "", "When you run it")]
    public void Mode_title_reads_like_the_mac_app(string mode, string every, string expected) =>
        Assert.Equal(expected, ConnectorText.ModeTitle(new() { Mode = mode, Every = every }));

    [Fact]
    public void Run_all_skips_off_missing_and_running_connectors()
    {
        Assert.True(ConnectorText.CanRunAll(new() { Enabled = true }));
        Assert.True(ConnectorText.CanRunAll(new() { Projects = ["p"] }));
        Assert.False(ConnectorText.CanRunAll(new()));
        Assert.False(ConnectorText.CanRunAll(new() { Enabled = true, Missing = ["Token"] }));
        Assert.False(ConnectorText.CanRunAll(new() { Enabled = true, Running = true }));
    }

    [Fact]
    public void Only_s3_with_our_sync_on_warns()
    {
        Assert.NotNull(ConnectorText.SyncWarning(new() { Id = "s3" }, true));
        Assert.Null(ConnectorText.SyncWarning(new() { Id = "s3" }, false));
        Assert.Null(ConnectorText.SyncWarning(new() { Id = "inbox" }, true));
    }
}
