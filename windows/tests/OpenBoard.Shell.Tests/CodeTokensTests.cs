using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class CodeTokensTests
{
    private static string[] Kinds(string line, string lang) =>
        CodeTokens.Tokens(line, lang).Select(t => $"{t.Kind}:{line.Substring(t.Start, t.Length)}").ToArray();

    [Fact] public void Decrement_in_js_is_not_a_comment() => Assert.DoesNotContain(CodeTokens.Tokens("i--;", "js"), t => t.Kind == CodeKind.Comment);
    [Fact] public void Slashes_inside_a_string_stay_a_string() => Assert.Equal(["String:\"// x\""], Kinds("\"// x\"", "js"));
    [Fact] public void Include_in_c_is_not_a_comment() => Assert.DoesNotContain(CodeTokens.Tokens("#include <stdio.h>", "c"), t => t.Kind == CodeKind.Comment);
    [Fact] public void Sql_select_is_a_keyword_in_any_case() => Assert.Contains("Keyword:select", Kinds("select * from t", "sql"));
    [Fact] public void Yaml_key_is_a_key() => Assert.Contains("Key:name", Kinds("name: web", "yaml"));
    [Fact] public void Html_has_tags_and_attributes() { var k = Kinds("<a href=\"x\">", "html"); Assert.Contains("Tag:<a", k); Assert.Contains("Attribute:href", k); }
    [Fact] public void Csharp_await_is_a_keyword() => Assert.Contains("Keyword:await", Kinds("await Run();", "cs"));
    [Fact] public void Powershell_hash_is_a_comment_and_variable_is_a_key() { Assert.Contains("Comment:# c", Kinds("# c", "ps1")); Assert.Contains("Key:$x", Kinds("$x = 1", "powershell")); }
    [Fact] public void Python_comment_runs_to_the_end() => Assert.Equal("Comment:# hi", Kinds("x = 1 # hi", "python").Last());
    [Fact] public void Css_hash_colour_is_not_a_comment() => Assert.DoesNotContain(CodeTokens.Tokens("a { color: #fff; }", "css"), t => t.Kind == CodeKind.Comment);
    [Fact] public void Unknown_language_only_marks_comments() => Assert.Equal(["Comment:// x"], Kinds("if // x", "klingon"));
    [Fact] public void No_language_is_plain() => Assert.Empty(CodeTokens.Tokens("def x", null));

    [Theory]
    [InlineData("def f(x): return \"a\" # c", "py")]
    [InlineData("const a = 'x' + 12; /* c */ // d", "ts")]
    [InlineData("<div class=\"a\"><!-- c --></div>", "html")]
    public void Spans_are_in_order_and_inside_the_line(string line, string lang)
    {
        var end = 0;
        foreach (var (s, l, _) in CodeTokens.Tokens(line, lang)) { Assert.True(s >= end && l > 0 && s + l <= line.Length); end = s + l; }
    }

    [Theory, InlineData(false, 0xFFFFFFu), InlineData(true, 0x2C2B32u)]
    public void Colours_are_readable_on_the_fence(bool dark, uint fill)
    {
        foreach (var kind in Enum.GetValues<CodeKind>())
            Assert.True(Contrast.Ratio(CodeTokens.Color(kind, dark), fill) >= 4.5, $"{kind} dark={dark}");
    }
}
