using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StorePollPolicyTests
{
    [Theory]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(true, false, true, false, false, false)]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(true, true, true, false, true, false)]
    public void ShouldPoll_matrix(
        bool visible,
        bool hasProject,
        bool storePath,
        bool defer,
        bool busy,
        bool expected) =>
        Assert.Equal(
            expected,
            StorePollPolicy.ShouldPoll(visible, hasProject, storePath, defer, busy));
}