using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class HarnessSmokeTests
{
    [Fact]
    public void Shell_assembly_loads() =>
        Assert.Equal("OpenBoard.Shell", typeof(AssemblyMarker).Assembly.GetName().Name);

}