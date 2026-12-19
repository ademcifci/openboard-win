using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ConnectorFormTests
{
    private static ConnectorField Field(string kind = "text", string? def = null) => new() { Key = "k", Kind = kind, DefaultJson = def };
    private static ConnectorValue Value(string? json) => new() { Key = "k", ValueJson = json };

    [Fact]
    public void Text_comes_from_the_saved_value_then_the_default()
    {
        Assert.Equal("saved", ForText(Field(def: "\"dflt\""), Value("\"saved\"")));
        Assert.Equal("dflt", ForText(Field(def: "\"dflt\""), null));
        Assert.Equal("", ForText(Field(), null));
        Assert.Equal("30", ForText(Field("number"), Value("30")));
        Assert.Equal("2.5", ForText(Field("number"), Value("2.5")));
        Assert.Equal("", ForText(Field(), Value("[1]")));
    }

    private static string ForText(ConnectorField f, ConnectorValue? v) => ConnectorForm.TextOf(f, v);

    [Fact]
    public void Text_saves_trimmed_and_empty_clears()
    {
        Assert.Equal("\"a b\"", ConnectorForm.JsonText("  a b "));
        Assert.Null(ConnectorForm.JsonText("   "));
        Assert.Equal("\"C:\\\\Inbox\\\\x.txt\"", ConnectorForm.JsonText(@"C:\Inbox\x.txt"));
    }

    [Fact]
    public void A_number_is_saved_bare_and_anything_else_as_text_for_the_core_to_refuse()
    {
        Assert.Equal("30", ConnectorForm.JsonNumber(" 30 "));
        Assert.Equal("2.5", ConnectorForm.JsonNumber("2.5"));
        Assert.Equal("\"abc\"", ConnectorForm.JsonNumber("abc"));
        Assert.Null(ConnectorForm.JsonNumber(""));
    }

    [Fact]
    public void A_list_is_one_item_per_line_without_blanks()
    {
        Assert.Equal("[\"a\",\"b\"]", ConnectorForm.JsonList("a\r\n\n  b \n"));
        Assert.Null(ConnectorForm.JsonList(" \n "));
        Assert.Equal("a\nb", ConnectorForm.ListOf(Field("list"), Value("[\"a\",\"b\"]")));
    }

    [Fact]
    public void A_mapping_round_trips_sorted()
    {
        var map = ConnectorForm.MappingOf(Field("mapping"), Value("{\"b\":\"Done\",\"a\":\"Todo\"}"));
        Assert.Equal(["a", "b"], map.Keys);
        Assert.Equal("{\"a\":\"Todo\",\"b\":\"Done\"}", ConnectorForm.JsonMapping(map));
        Assert.Null(ConnectorForm.JsonMapping(new Dictionary<string, string>()));
    }

    [Fact]
    public void A_toggle_reads_and_writes_bare_booleans()
    {
        Assert.True(ConnectorForm.BoolOf(Field("toggle"), Value("true")));
        Assert.False(ConnectorForm.BoolOf(Field("toggle"), null));
        Assert.True(ConnectorForm.BoolOf(Field("toggle", "true"), null));
        Assert.Equal("false", ConnectorForm.JsonBool(false));
    }

    [Fact]
    public void Paces_start_at_the_connectors_fastest()
    {
        var inbox = new ConnectorInfo { Fastest = "1m", FastestSeconds = 60, Every = "1m" };
        Assert.Equal("1m", ConnectorForm.Choices(inbox)[0].Value);
        Assert.False(ConnectorForm.IsCustom(inbox));
        var slow = new ConnectorInfo { Fastest = "10m", FastestSeconds = 600, Every = "10m" };
        Assert.Equal(["10m", "15m", "30m", "1h", "6h", "1d"], ConnectorForm.Choices(slow).Select(c => c.Value));
        Assert.Equal("As often as it allows (10m)", ConnectorForm.Choices(slow)[0].Label);
    }

    [Fact]
    public void A_cron_line_is_custom_and_the_connectors_own_pace_saves_as_nothing()
    {
        var c = new ConnectorInfo { Fastest = "1m", FastestSeconds = 60, Every = "0 9 * * 1-5" };
        Assert.True(ConnectorForm.IsCustom(c));
        Assert.Null(ConnectorForm.EveryToSave(c, "1m"));
        Assert.Null(ConnectorForm.EveryToSave(c, " "));
        Assert.Equal("2h", ConnectorForm.EveryToSave(c, " 2h "));
    }

    [Fact]
    public void Next_run_says_now_when_it_is_due()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        Assert.Equal("now", ConnectorForm.NextRun(now.AddSeconds(20).ToUnixTimeMilliseconds(), now));
        Assert.StartsWith("in 5 minutes, ", ConnectorForm.NextRun(now.AddMinutes(5).ToUnixTimeMilliseconds(), now));
    }
}
