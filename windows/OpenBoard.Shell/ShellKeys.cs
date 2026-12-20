namespace OpenBoard.Shell;

public enum ShellKeyAction { None, NextProject, PreviousProject, NextLane, PreviousLane, ReleaseTask }

/// <summary>Maps Ctrl-chorded keys the shell handles itself (no WinUI types, so it is unit-testable).</summary>
public static class ShellKeys
{
    public static ShellKeyAction Route(int vk, bool ctrl, bool alt, bool shift, bool rightAlt, bool typing, bool dialogOpen, bool taskOnBoard)
    {
        // rightAlt is AltGr, which arrives as Ctrl+RightAlt and must not trigger shortcuts.
        if (dialogOpen || typing || rightAlt || shift || !ctrl) return ShellKeyAction.None;
        if (alt)
            return vk switch
            {
                0x27 => ShellKeyAction.NextProject,
                0x25 => ShellKeyAction.PreviousProject,
                0x4C when taskOnBoard => ShellKeyAction.ReleaseTask,
                _ => ShellKeyAction.None,
            };
        if (!taskOnBoard) return ShellKeyAction.None;
        return vk switch { 0xDD => ShellKeyAction.NextLane, 0xDB => ShellKeyAction.PreviousLane, _ => ShellKeyAction.None };
    }

    /// <summary>Mouse back (XButton1) and forward (XButton2) switch projects; ignored while a dialog is open.</summary>
    public static ShellKeyAction RouteXButton(bool xButton1, bool xButton2, bool dialogOpen) =>
        dialogOpen ? ShellKeyAction.None
        : xButton1 ? ShellKeyAction.PreviousProject
        : xButton2 ? ShellKeyAction.NextProject
        : ShellKeyAction.None;
}
