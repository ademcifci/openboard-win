using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellProjectsTests
{
    [Fact]
    public void Reload_success_updates_project_count()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "test.sqlite");
        try
        {
            StoreClient.CreateProject(store, "One");
            StoreClient.CreateProject(store, "Two");
            var shell = new ShellProjects(StoreClient.LoadProjects);
            shell.SetStorePath(store);

            Assert.True(shell.Reload());
            Assert.Equal(2, shell.Projects.Count);
            Assert.Empty(shell.LastLoadError);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Reload_failure_clears_projects_and_sets_error()
    {
        var shell = new ShellProjects(_ => throw new InvalidOperationException("nope"));
        shell.SetStorePath("C:\\missing\\store.sqlite");

        Assert.False(shell.Reload());
        Assert.Equal("nope", shell.LastLoadError);
        Assert.Empty(shell.Projects);
    }
}