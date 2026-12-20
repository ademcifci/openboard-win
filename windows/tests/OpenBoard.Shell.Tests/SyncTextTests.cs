using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class SyncTextTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Theory]
    [InlineData(false, 0, "Off")]
    [InlineData(false, 3, "Off")]
    [InlineData(true, 0, "On · No paired devices")]
    [InlineData(true, 1, "On · 1 paired device")]
    [InlineData(true, 2, "On · 2 paired devices")]
    public void Summary_says_off_or_how_many_devices(bool enabled, int peers, string expected) =>
        Assert.Equal(expected, SyncText.Summary(enabled, peers));

    [Fact]
    public void Presence_is_online_or_offline()
    {
        Assert.Equal("Online", SyncText.Presence(true));
        Assert.Equal("Offline", SyncText.Presence(false));
    }

    [Theory]
    [InlineData(null, "Not synced yet")]
    [InlineData(0, "Last synced just now")]
    [InlineData(59, "Last synced just now")]
    [InlineData(60, "Last synced 1 minute ago")]
    [InlineData(300, "Last synced 5 minutes ago")]
    [InlineData(3599, "Last synced 59 minutes ago")]
    [InlineData(3600, "Last synced 1 hour ago")]
    [InlineData(7300, "Last synced 2 hours ago")]
    [InlineData(86400, "Last synced 1 day ago")]
    [InlineData(86400 * 3, "Last synced 3 days ago")]
    [InlineData(-30, "Last synced just now")] // a clock a little behind the peer's must not print a negative age
    public void LastSynced_counts_back_from_now(int? secondsAgo, string expected) =>
        Assert.Equal(expected, SyncText.LastSynced(secondsAgo is { } s ? Now.ToUnixTimeSeconds() - s : null, Now));

    [Theory]
    [InlineData(-1, "Code expired. Choose Show sign-in code for a fresh code.")]
    [InlineData(0, "Code expired. Choose Show sign-in code for a fresh code.")]
    [InlineData(1, "Code expires in 1 second.")]
    [InlineData(1001, "Code expires in 2 seconds.")]
    public void ServerCodeExpiry_counts_up_to_the_expiry(int milliseconds, string expected) =>
        Assert.Equal(expected, SyncText.ServerCodeExpiry(Now.AddMilliseconds(milliseconds), Now));

    [Fact]
    public void PairedWith_names_the_device() => Assert.Equal("Paired with Office PC", SyncText.PairedWith("Office PC"));

    [Theory]
    [InlineData(null, "HOME-PC", "HOME-PC")]
    [InlineData("   ", "HOME-PC", "HOME-PC")]
    [InlineData("  Studio  ", "HOME-PC", "Studio")]
    public void DeviceName_trims_and_falls_back(string? typed, string fallback, string expected) =>
        Assert.Equal(expected, SyncText.DeviceName(typed, fallback));

    [Theory]
    [InlineData("Could not reach the other PC (timed out). Is OpenBoard running there?")]
    [InlineData("Could not reach the other device: refused")]
    public void ReachError_adds_firewall_guidance_when_local_only(string message)
    {
        var text = SyncText.ReachError(message, true);
        Assert.StartsWith(message, text);
        Assert.Contains("Allow an app through firewall", text);
    }

    [Theory]
    [InlineData("Could not reach the other PC (timed out).", false)]
    [InlineData("That is not an OpenBoard pairing code.", true)]
    public void ReachError_is_unchanged_otherwise(string message, bool localOnly) =>
        Assert.Equal(message, SyncText.ReachError(message, localOnly));

    [Fact]
    public void ReplaceAlsoOnPeers_is_empty_without_peers() =>
        Assert.Equal(string.Empty, SyncText.ReplaceAlsoOnPeers(["", "  "]));

    [Theory]
    [InlineData(new[] { "Office PC" }, "Office PC")]
    [InlineData(new[] { "Office PC", "Laptop" }, "Office PC and Laptop")]
    [InlineData(new[] { "Office PC", "Laptop", " Studio ", "Laptop" }, "Office PC, Laptop and Studio")]
    public void ReplaceAlsoOnPeers_names_every_paired_pc_once(string[] names, string who) =>
        Assert.Equal(
            $"Sync also replaces it on {who}: anything this PC has that the file does not is deleted there as well.",
            SyncText.ReplaceAlsoOnPeers(names));

    [Theory]
    [InlineData("", "", null)]
    [InlineData("cli", "", "cli")]
    [InlineData("", "applied", "synced")]
    [InlineData("cli", "applied", "cli · synced")]
    [InlineData("", "older", "not applied: a newer edit won")]
    [InlineData("agent", "refused", "agent · refused")]
    [InlineData("", "renumbered", "renumbered")]
    [InlineData("cli", "mystery", "cli")]
    [InlineData("", "mystery", null)]
    public void HistorySource_joins_actor_and_outcome(string actor, string outcome, string? expected) =>
        Assert.Equal(expected, SyncText.HistorySource(actor, outcome));
}
