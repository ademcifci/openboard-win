using OpenBoard.Core;

namespace OpenBoard.Shell;

public enum ProjectPageTab
{
    Overview,
    Board,
    Modules,
    Labels,
}

public sealed class ProjectNavigationArgs
{
    public required ProjectSummary Project { get; init; }
    public required string StorePath { get; init; }
    public string? SelectedTaskId { get; init; }
    public ProjectPageTab Tab { get; init; } = ProjectPageTab.Board;
}