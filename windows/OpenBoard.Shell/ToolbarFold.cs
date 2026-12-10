namespace OpenBoard.Shell;

public static class ToolbarFold
{
    /// <summary>Below 620 px the header stacks the toolbar under the breadcrumb; otherwise they share a row (16 px gap).</summary>
    public const double CompactWidth = 620;

    /// <summary>True when the full toolbar does not fit, so the category buttons fold into the Filter menu.</summary>
    public static bool ShouldCollapse(double headerWidth, double breadcrumbWidth, double toolbarWidth) =>
        headerWidth > 0
        && toolbarWidth > (headerWidth < CompactWidth ? headerWidth : headerWidth - breadcrumbWidth - 16);
}
