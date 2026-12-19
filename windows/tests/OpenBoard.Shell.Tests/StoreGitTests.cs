using System.Diagnostics;
using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StoreGitTests
{
    private static string? Git(string dir, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "-C", dir, "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // Git is not installed
    }

    [Fact]
    public void Repository_commit_link_unlink_and_details_over_the_real_core()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-git-" + Guid.NewGuid().ToString("N"));
        var repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(repo);
        try
        {
            if (Git(repo, "init", "--quiet") is null || Git(repo, "commit", "--quiet", "--allow-empty", "-m", "Fixture") is null)
            {
                return; // no Git on this PC: nothing to check
            }

            var full = Git(repo, "rev-parse", "HEAD")!;
            var store = Path.Combine(dir, "t.sqlite");
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Ship", false).Tasks.Single();

            Assert.Null(StoreClient.LoadProjectRepository(store, project.Id));
            var noRepo = Assert.Throws<InvalidOperationException>(() => StoreClient.SetTaskCommit(store, task.Id, full[..7]));
            Assert.Contains("Project Settings", noRepo.Message);
            Assert.Throws<InvalidOperationException>(() => StoreClient.SetProjectRepository(store, project.Id, Path.Combine(dir, "missing")));

            Assert.NotNull(StoreClient.SetProjectRepository(store, project.Id, repo));
            Assert.NotNull(StoreClient.LoadProjectRepository(store, project.Id));
            var linked = StoreClient.SetTaskCommit(store, task.Id, full[..7]);
            Assert.Equal(full, linked.CommitId);
            Assert.False(string.IsNullOrEmpty(linked.CommitDate));
            Assert.Contains("Fixture", StoreClient.LoadCommitDetails(store, project.Id, full).Text);

            // A normal save from the task panel keeps the commit.
            StoreClient.UpdateTaskFields(store, project.Id, task.Id, priority: "high");
            Assert.Equal(full, StoreClient.LoadBoard(store, project.Id).Tasks.Single().CommitId);

            var unlinked = StoreClient.SetTaskCommit(store, task.Id, null);
            Assert.Null(unlinked.CommitId);
            Assert.Null(StoreClient.SetProjectRepository(store, project.Id, null));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) { try { File.SetAttributes(file, FileAttributes.Normal); } catch { } }
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
