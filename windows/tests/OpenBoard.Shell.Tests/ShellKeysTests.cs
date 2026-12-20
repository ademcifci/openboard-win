using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellKeysTests
{
    private const int Left = 0x25, Right = 0x27, OpenBracket = 0xDB, CloseBracket = 0xDD;

    private static ShellKeyAction Route(int vk, bool ctrl = true, bool alt = false, bool shift = false,
        bool rightAlt = false, bool typing = false, bool dialogOpen = false, bool taskOnBoard = true) =>
        ShellKeys.Route(vk, ctrl, alt, shift, rightAlt, typing, dialogOpen, taskOnBoard);

    [Theory]
    [InlineData(Right, true, ShellKeyAction.NextProject)]
    [InlineData(Left, true, ShellKeyAction.PreviousProject)]
    [InlineData(CloseBracket, false, ShellKeyAction.NextLane)]
    [InlineData(OpenBracket, false, ShellKeyAction.PreviousLane)]
    public void Maps_each_chord(int vk, bool alt, ShellKeyAction expected) =>
        Assert.Equal(expected, Route(vk, alt: alt));

    private const int L = 0x4C;

    [Fact]
    public void CtrlAltL_releases_the_task() => Assert.Equal(ShellKeyAction.ReleaseTask, Route(L, alt: true));

    [Fact]
    public void Release_needs_a_task_and_no_typing_dialog_or_AltGr()
    {
        Assert.Equal(ShellKeyAction.None, Route(L, alt: true, taskOnBoard: false));
        Assert.Equal(ShellKeyAction.None, Route(L, alt: true, typing: true));
        Assert.Equal(ShellKeyAction.None, Route(L, alt: true, dialogOpen: true));
        Assert.Equal(ShellKeyAction.None, Route(L, alt: true, rightAlt: true));
    }

    [Fact]
    public void AltGr_is_ignored() => Assert.Equal(ShellKeyAction.None, Route(Right, alt: true, rightAlt: true));

    [Fact]
    public void Typing_is_ignored() => Assert.Equal(ShellKeyAction.None, Route(Right, alt: true, typing: true));

    [Fact]
    public void Shift_is_ignored() => Assert.Equal(ShellKeyAction.None, Route(Right, alt: true, shift: true));

    [Fact]
    public void Open_dialog_is_ignored() => Assert.Equal(ShellKeyAction.None, Route(Right, alt: true, dialogOpen: true));

    [Fact]
    public void Brackets_with_alt_do_not_nudge() => Assert.Equal(ShellKeyAction.None, Route(CloseBracket, alt: true));

    [Fact]
    public void Brackets_need_a_task_on_the_board() => Assert.Equal(ShellKeyAction.None, Route(CloseBracket, taskOnBoard: false));

    [Fact]
    public void Project_arrows_do_not_need_a_task() =>
        Assert.Equal(ShellKeyAction.NextProject, Route(Right, alt: true, taskOnBoard: false));

    [Theory]
    [InlineData(true, false, false, ShellKeyAction.PreviousProject)]
    [InlineData(false, true, false, ShellKeyAction.NextProject)]
    [InlineData(false, false, false, ShellKeyAction.None)]
    [InlineData(true, false, true, ShellKeyAction.None)]
    [InlineData(false, true, true, ShellKeyAction.None)]
    public void XButtons_switch_projects(bool x1, bool x2, bool dialogOpen, ShellKeyAction expected) =>
        Assert.Equal(expected, ShellKeys.RouteXButton(x1, x2, dialogOpen));
}
