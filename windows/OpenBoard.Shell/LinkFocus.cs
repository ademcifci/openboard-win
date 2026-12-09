namespace OpenBoard.Shell;

/// <summary>Where focus goes in the task panel's Links section after a link is removed (see FOCUS.md).</summary>
public static class LinkFocus
{
    /// <summary>
    /// <paramref name="index"/> is the removed row and <paramref name="count"/> the rows before the removal.
    /// Returns the index to focus among the rows that remain: the next row (which takes the removed row's place),
    /// else the previous row, else -1 for the "Add link…" button.
    /// </summary>
    public static int After(int index, int count) => count <= 1 ? -1 : index < count - 1 ? index : index - 1;
}
