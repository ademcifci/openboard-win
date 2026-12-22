using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public class SettingsCatalogTests
{
    [Fact]
    public void Dark_mode_finds_appearance() => Assert.Equal(["appearance"], SettingsCatalog.Search("dark mode"));

    [Fact]
    public void A_prefix_finds_both_backup_rows() => Assert.Equal(["auto-backup", "backups"], SettingsCatalog.Search("back"));

    [Fact]
    public void Accents_are_ignored() => Assert.Equal(["appearance", "theme-tint"], SettingsCatalog.Search("thème"));

    [Fact]
    public void Shortcut_keys_are_searchable() => Assert.Equal(["shortcuts"], SettingsCatalog.Search("ctrl+k"));

    [Fact]
    public void Every_table_key_finds_the_shortcuts_row()
    {
        foreach (var shortcut in ShellShortcuts.All)
            Assert.Contains("shortcuts", SettingsCatalog.Search(shortcut.Keys));
    }

    [Fact]
    public void Startup_keyword_finds_launch_rows() =>
        Assert.Equal(["start-with-windows", "launch-page"], SettingsCatalog.Search("start"));

    [Fact]
    public void No_match_is_empty() => Assert.Empty(SettingsCatalog.Search("zzz"));

    [Fact]
    public void Empty_query_returns_every_key()
    {
        Assert.Equal(SettingsCatalog.Entries.Select(entry => entry.Key), SettingsCatalog.Search(""));
        Assert.Equal(SettingsCatalog.Entries.Count, SettingsCatalog.Search("  ").Count);
    }

    [Fact]
    public void Every_title_finds_its_own_entry()
    {
        foreach (var entry in SettingsCatalog.Entries)
            Assert.Contains(entry.Key, SettingsCatalog.Search(entry.Title));
    }

    [Fact]
    public void Every_entry_is_on_a_page_and_every_page_has_an_entry()
    {
        Assert.All(SettingsCatalog.Entries, entry => Assert.Contains(entry.Section, SettingsCatalog.Pages));
        Assert.All(SettingsCatalog.Pages, page => Assert.Contains(SettingsCatalog.Entries, entry => entry.Section == page));
    }

    [Fact]
    public void Keys_are_unique() =>
        Assert.Equal(SettingsCatalog.Entries.Count, SettingsCatalog.Entries.Select(entry => entry.Key).Distinct().Count());
}
