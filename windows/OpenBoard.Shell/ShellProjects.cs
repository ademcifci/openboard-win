using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>Project list and store path for the shell (no WinUI).</summary>
public sealed class ShellProjects
{
    public delegate IReadOnlyList<ProjectSummary> LoadProjectsDelegate(string storePath);

    private readonly LoadProjectsDelegate _loadProjects;

    public ShellProjects(LoadProjectsDelegate? loadProjects = null)
    {
        _loadProjects = loadProjects ?? StoreClient.LoadProjects;
    }

    public string StorePath { get; private set; } = string.Empty;

    public IReadOnlyList<ProjectSummary> Projects { get; private set; } = [];

    public string LastLoadError { get; private set; } = string.Empty;

    public event Action? ProjectsChanged;

    public event Action<string>? LoadFailed;

    public void SetStorePath(string storePath) => StorePath = storePath;

    /// <summary>
    /// False when the store could not be read; reason in <see cref="LastLoadError"/>. A failure keeps the last list
    /// read, so the window and project navigation go on agreeing about which projects there are.
    /// </summary>
    public bool Reload()
    {
        if (string.IsNullOrEmpty(StorePath))
        {
            try
            {
                StorePath = StoreClient.DefaultStorePath();
            }
            catch (Exception error)
            {
                LastLoadError = error.Message;
                return false;
            }
        }

        try
        {
            Projects = _loadProjects(StorePath).ToList();
            LastLoadError = string.Empty;
            ProjectsChanged?.Invoke();
            return true;
        }
        catch (Exception error)
        {
            LastLoadError = error.Message;
            LoadFailed?.Invoke(LastLoadError);
            return false;
        }
    }
}