using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellShortcutsTests
{
    [Fact]
    public void Ids_are_unique() =>
        Assert.Equal(ShellShortcuts.All.Count, ShellShortcuts.All.Select(s => s.Id).Distinct().Count());

    [Fact]
    public void Keys_are_unique() =>
        Assert.Equal(ShellShortcuts.All.Count, ShellShortcuts.All.Select(s => s.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count());

    [Fact]
    public void Every_row_is_filled_in() =>
        Assert.All(ShellShortcuts.All, s => Assert.False(string.IsNullOrWhiteSpace(s.Id + s.Group + s.Action + s.Keys)));

    // The ids the palette and menus look up; a rename here must be a rename there.
    [Theory]
    [InlineData("search", "Ctrl+K")]
    [InlineData("shortcuts", "Ctrl+/")]
    [InlineData("settings", "Ctrl+,")]
    [InlineData("rename-focused-project", "F2 on a project dot or row")]
    [InlineData("sidebar", "Ctrl+\\")]
    [InlineData("task-delete", "Del")]
    [InlineData("go-project", "Alt+1-9")]
    public void Keys_finds_the_keys_by_id(string id, string keys) => Assert.Equal(keys, ShellShortcuts.Keys(id));

    [Fact]
    public void An_unknown_id_has_no_keys() => Assert.Equal("", ShellShortcuts.Keys("nope"));
}
