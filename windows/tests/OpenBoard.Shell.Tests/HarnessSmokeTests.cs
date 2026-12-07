using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class HarnessSmokeTests
{
    [Fact]
    public void Shell_assembly_loads() =>
        Assert.NotNull(new AppSession());
}