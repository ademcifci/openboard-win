using System.Globalization;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class AboutTextTests
{
    [Theory]
    [InlineData("0.17.3+abc123", "Version 0.17.3")]
    [InlineData("0.17.3", "Version 0.17.3")]
    [InlineData("0.17.3-local", "Version 0.17.3-local")]
    [InlineData("", "Version unknown")]
    [InlineData(null, "Version unknown")]
    [InlineData("+abc", "Version unknown")]
    public void Version_drops_the_commit_and_never_throws(string? informational, string expected) =>
        Assert.Equal(expected, AboutText.Version(informational));

    [Fact]
    public void Released_uses_the_long_date_of_the_culture()
    {
        var gb = CultureInfo.GetCultureInfo("en-GB");
        var text = AboutText.Released("2026-12-22", gb);
        Assert.Equal("Released " + new DateOnly(2026, 12, 22).ToString("D", gb), text);
        Assert.Contains("22 December 2026", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("22/12/2026")]
    [InlineData("2026-13-40")]
    public void A_missing_or_bad_date_is_a_development_build(string? iso) =>
        Assert.Equal("Development build", AboutText.Released(iso, CultureInfo.InvariantCulture));
}
