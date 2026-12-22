namespace OpenBoard.Shell;

public enum ShellKeyAction { None, NextProject, PreviousProject, NextLane, PreviousLane, ReleaseTask,
    ArchiveTask, ArchiveProject, ExportProject, NewModule, ProjectSettings, NewProject, TogglePageFrame, ManageProjects, ChangeIcon, RenameProject }

/// <summary>Maps Ctrl-chorded keys the shell handles itself (no WinUI types, so it is unit-testable).</summary>
public static class ShellKeys
{
    public static ShellKeyAction Route(int vk, bool ctrl, bool alt, bool shift, bool rightAlt, bool typing, bool dialogOpen, bool taskOnBoard)
    {
        // rightAlt is AltGr, which arrives as Ctrl+RightAlt and must not trigger shortcuts.
        if (dialogOpen || typing || rightAlt || !ctrl) return ShellKeyAction.None;
        if (shift) return !alt && vk == 0x41 && taskOnBoard ? ShellKeyAction.ArchiveTask : ShellKeyAction.None;
        if (alt)
            return vk switch
            {
                0x27 => ShellKeyAction.NextProject,
                0x25 => ShellKeyAction.PreviousProject,
                0x4C when taskOnBoard => ShellKeyAction.ReleaseTask,
                0x4F => ShellKeyAction.NewProject,
                0x46 => ShellKeyAction.TogglePageFrame,
                0x50 => ShellKeyAction.ManageProjects,
                0x49 => ShellKeyAction.ChangeIcon,
                0x52 => ShellKeyAction.RenameProject,
                0x41 => ShellKeyAction.ArchiveProject,
                0x45 => ShellKeyAction.ExportProject,
                0x4D => ShellKeyAction.NewModule,
                0xBC => ShellKeyAction.ProjectSettings,
                _ => ShellKeyAction.None,
            };
        if (!taskOnBoard) return ShellKeyAction.None;
        return vk switch { 0xDD => ShellKeyAction.NextLane, 0xDB => ShellKeyAction.PreviousLane, _ => ShellKeyAction.None };
    }

    /// <summary>Alt+Shift+arrow on a focused project dot or row: -1 moves it earlier, +1 later, 0 is not this chord (Ctrl and AltGr never count).</summary>
    public static int ProjectMove(int vk, bool ctrl, bool alt, bool shift, bool rightAlt)
    {
        if (!alt || !shift || ctrl || rightAlt) return 0;
        return vk switch { 0x25 or 0x26 => -1, 0x27 or 0x28 => 1, _ => 0 };
    }

    /// <summary>Mouse back (XButton1) and forward (XButton2) switch projects; ignored while a dialog is open.</summary>
    public static ShellKeyAction RouteXButton(bool xButton1, bool xButton2, bool dialogOpen) =>
        dialogOpen ? ShellKeyAction.None
        : xButton1 ? ShellKeyAction.PreviousProject
        : xButton2 ? ShellKeyAction.NextProject
        : ShellKeyAction.None;
}
