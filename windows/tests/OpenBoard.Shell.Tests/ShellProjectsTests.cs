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
    public void Reload_failure_sets_error_and_keeps_the_last_list()
    {
        var fail = false;
        var one = new ProjectSummary { Id = "p1", Name = "One" };
        var shell = new ShellProjects(_ => fail ? throw new InvalidOperationException("nope") : [one]);
        shell.SetStorePath("C:\\missing\\store.sqlite");
        Assert.True(shell.Reload());

        fail = true;
        Assert.False(shell.Reload());
        Assert.Equal("nope", shell.LastLoadError);
        Assert.Equal(["p1"], shell.Projects.Select(p => p.Id));

        fail = false;
        Assert.True(shell.Reload());
        Assert.Empty(shell.LastLoadError);
    }
}