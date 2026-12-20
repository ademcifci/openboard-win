namespace OpenBoard.Shell;

/// <summary>The command that adds OpenBoard's MCP server to Claude Code. Ported from upstream's McpCommand
/// (windows/src/OpenBoard.Core/Basics.cs, MIT).</summary>
public static class McpCommand
{
    public static string Windows(string executablePath) =>
        $"claude mcp add openboard -- \"{executablePath}\" mcp";

    public static string WslPath(string windowsPath)
    {
        var normalized = windowsPath.Replace('\\', '/');
        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        {
            var drive = char.ToLowerInvariant(normalized[0]);
            var rest = normalized.Length > 2 ? normalized[2..].TrimStart('/') : "";
            return rest.Length == 0 ? $"/mnt/{drive}" : $"/mnt/{drive}/{rest}";
        }
        return normalized;
    }

    public static string Wsl(string executablePath)
    {
        var path = WslPath(executablePath);
        var formatted = path.Contains(' ') ? $"\"{path}\"" : path;
        return $"claude mcp add openboard -- {formatted} mcp";
    }
}
