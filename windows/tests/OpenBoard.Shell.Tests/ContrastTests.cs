using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ContrastTests
{
    [Fact]
    public void Black_on_white_is_21() =>
        Assert.Equal(21.0, Contrast.Ratio(0, 0, 0, 255, 255, 255), 2);

    [Fact]
    public void Default_light_accent_on_shell_is_5_23() =>
        Assert.Equal(5.23, Contrast.Ratio(0xFF0067C0, 0xFFF6F5FA), 0.01);

    [Fact]
    public void Identical_colours_are_1() =>
        Assert.Equal(1.0, Contrast.Ratio(0xFF123456, 0xFF123456), 6);

    [Fact]
    public void Ratio_is_symmetric() =>
        Assert.Equal(Contrast.Ratio(0xFF0067C0, 0xFFF6F5FA), Contrast.Ratio(0xFFF6F5FA, 0xFF0067C0), 9);

    [Fact]
    public void Alpha_is_ignored() =>
        Assert.Equal(Contrast.Ratio(0xFF0067C0, 0xFFFFFFFF), Contrast.Ratio(0x000067C0, 0xFFFFFFFF), 9);

    [Fact]
    public void PickFocusRing_takes_first_candidate_that_passes_every_surface()
    {
        uint yellow = 0xFFFFEB3B, lightBlue = 0xFF60CDFF, navy = 0xFF0B3D91;
        uint[] surfaces = [0xFFF6F5FA, 0xFFFFFFFF];
        Assert.Equal(navy, Contrast.PickFocusRing([yellow, lightBlue, navy], surfaces));
        Assert.Equal(yellow, Contrast.PickFocusRing([yellow, navy], [0xFF242329]));
    }

    [Fact]
    public void PickFocusRing_falls_back_to_best_when_none_pass()
    {
        uint[] surfaces = [0xFFFFFFFF];
        Assert.Equal(0xFF888888u, Contrast.PickFocusRing([0xFFEEEEEE, 0xFF888888, 0xFFCCCCCC], surfaces, 21));
    }
}
