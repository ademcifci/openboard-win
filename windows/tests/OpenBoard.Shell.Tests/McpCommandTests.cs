using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class McpCommandTests
{
    [Fact]
    public void Windows_quotes_the_path() =>
        Assert.Equal("claude mcp add openboard -- \"C:\\Program Files\\OpenBoard\\openboard.exe\" mcp",
            McpCommand.Windows(@"C:\Program Files\OpenBoard\openboard.exe"));

    [Fact]
    public void Wsl_maps_the_drive_and_quotes_only_a_path_with_a_space() =>
        Assert.Equal(["claude mcp add openboard -- /mnt/c/OpenBoard/openboard.exe mcp",
                      "claude mcp add openboard -- \"/mnt/d/My Apps/openboard.exe\" mcp"],
            [McpCommand.Wsl(@"C:\OpenBoard\openboard.exe"), McpCommand.Wsl(@"D:\My Apps\openboard.exe")]);

    [Fact]
    public void A_drive_root_and_a_non_drive_path_convert_sensibly() =>
        Assert.Equal(["/mnt/c", "/usr/bin/x"], [McpCommand.WslPath(@"C:\"), McpCommand.WslPath("/usr/bin/x")]);
}
