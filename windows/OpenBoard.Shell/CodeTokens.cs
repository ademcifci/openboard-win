using System.Text.RegularExpressions;

namespace OpenBoard.Shell;

public enum CodeKind { Keyword = 1, Type, String, Number, Comment, Key, Tag, Attribute }

/// <summary>Colours code in a fenced block, one line at a time. Pure: the Win layer maps a kind to a brush.</summary>
public static class CodeTokens
{
    private sealed record Grammar(string[] Words, bool Types = false, string[]? Comments = null, bool CaseInsensitive = false,
        string? Keys = null, bool Html = false, bool BlockComments = false, bool Preprocessor = false, string Quotes = "\"'");

    private static string[] W(string words) => words.Split(' ');

    private static readonly Grammar Unknown = new([], Comments: ["//", "#"]);

    private static readonly Dictionary<string, Grammar> ByLanguage = Build();

    private static Dictionary<string, Grammar> Build()
    {
        var map = new Dictionary<string, Grammar>(StringComparer.OrdinalIgnoreCase);
        void Add(string aliases, Grammar g) { foreach (var a in aliases.Split(' ')) map[a] = g; }
        const string common = "true false null nil if else for while return break continue switch case default try catch throw finally new this self in is as";
        Add("swift", new(W(common + " func let var class struct enum protocol extension import guard defer init where some any async await actor static private public internal override typealias"), true, ["//"], BlockComments: true));
        Add("js javascript ts typescript jsx tsx", new(W(common + " function const let var class extends import export from async await typeof instanceof void delete of yield interface type enum implements readonly undefined static public private protected"), true, ["//"], BlockComments: true, Quotes: "\"'`"));
        Add("python py", new(W("True False None and or not if elif else for while return break continue def class import from as with try except finally raise lambda pass yield in is global nonlocal async await del assert"), false, ["#"]));
        Add("go golang", new(W("true false nil if else for range return break continue switch case default func var const type struct interface map chan go defer select package import fallthrough goto"), true, ["//"], BlockComments: true, Quotes: "\"'`"));
        Add("rust rs", new(W("true false if else for while loop return break continue match fn let mut const static struct enum impl trait pub use mod crate self Self super as in where ref move async await dyn unsafe type"), true, ["//"], BlockComments: true));
        Add("java kotlin kt scala", new(W(common + " class interface enum extends implements import package public private protected static final abstract void fun val var object override when data sealed def trait lazy"), true, ["//"], BlockComments: true));
        Add("c cpp c++ h objc", new(W(common + " int char long short float double void unsigned signed struct union enum typedef static const extern sizeof class namespace template typename using public private protected virtual nullptr auto bool do goto"), false, ["//"], BlockComments: true, Preprocessor: true));
        Add("ruby rb", new(W("true false nil if elsif else unless while until for in do end return break next def class module begin rescue ensure raise yield self require include case when then and or not lambda proc"), false, ["#"]));
        Add("sh bash zsh shell console", new(W("if then elif else fi for while until do done case esac in function return exit export local readonly echo cd set unset source"), false, ["#"]));
        Add("sql", new(W("select from where and or not insert into values update set delete create table drop alter add index join left right inner outer full on group by order having limit offset as distinct union all null is in like between exists case when then else end primary key foreign references default"), false, ["--"], CaseInsensitive: true, BlockComments: true, Quotes: "'\""));
        Add("yaml yml", new(W("true false null yes no on off"), false, ["#"], Keys: "yaml"));
        Add("json", new(W("true false null"), false, [], Keys: "json"));
        Add("css scss", new([], false, ["//"], Keys: "css", BlockComments: true));
        Add("html xml svg vue", new([], false, [], Html: true));
        Add("cs csharp", new(W(common + " using namespace class struct interface enum record public private protected internal static readonly const void var async await override virtual abstract sealed partial get set init out ref int string bool double float long object decimal char byte yield lock foreach is not and or when"), true, ["//"], BlockComments: true));
        Add("powershell ps1 pwsh", new(W("if elseif else foreach for while do until switch function param return break continue try catch finally throw begin process end in exit"), false, ["#"], CaseInsensitive: true, Keys: "ps"));
        return map;
    }

    private static string WordsPattern(Grammar g) => g.Words.Length == 0 ? "" : @"\b(?:" + string.Join('|', g.Words.Select(Regex.Escape)) + @")\b";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Grammar, Regex> KeywordRegex = new();

    private static readonly Regex NumberRx = new(@"\b(?:0x[0-9a-fA-F]+|[0-9]+(?:\.[0-9]+)?)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TypeRx = new(@"\b[A-Z][A-Za-z0-9_]*[a-z][A-Za-z0-9_]*\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TagRx = new(@"</?[A-Za-z][\w:-]*|/?>", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex AttrRx = new(@"(?<=\s)[\w:@.-]+(?==)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PreprocRx = new(@"^\s*#\s*\w+", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex YamlKeyRx = new(@"^(?:\s*-\s+)?(?<k>[\w./ -]+?)(?=\s*:(?:\s|$))", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex JsonKeyRx = new("\"(?:\\\\.|[^\"\\\\])*\"(?=\\s*:)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex CssKeyRx = new(@"(?<![\w#.-])-{0,2}[a-zA-Z][\w-]*(?=\s*:(?!:))", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PsVarRx = new(@"\$\{?[\w:]+\}?", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>The coloured spans of one line, in order and not overlapping. Empty for no language, a long line or a regex timeout.</summary>
    public static IReadOnlyList<(int Start, int Length, CodeKind Kind)> Tokens(string line, string? language)
    {
        if (string.IsNullOrWhiteSpace(language) || line.Length > 10000) return [];
        var g = ByLanguage.TryGetValue(language.Trim(), out var known) ? known : Unknown;
        var kinds = new byte[line.Length];
        try
        {
            Paint(kinds, NumberRx, line, CodeKind.Number);
            if (g.Types) Paint(kinds, TypeRx, line, CodeKind.Type);
            if (g.Words.Length > 0)
            {
                Paint(kinds, KeywordRegex.GetOrAdd(g, x => new Regex(WordsPattern(x),
                    RegexOptions.CultureInvariant | (x.CaseInsensitive ? RegexOptions.IgnoreCase : 0), TimeSpan.FromMilliseconds(100))), line, CodeKind.Keyword);
            }
            if (g.Preprocessor) Paint(kinds, PreprocRx, line, CodeKind.Keyword);
            if (g.Html)
            {
                Paint(kinds, TagRx, line, CodeKind.Tag);
                Paint(kinds, AttrRx, line, CodeKind.Attribute);
            }
            var strings = StringSpans(line, g.Quotes);
            foreach (var (s, l) in strings) Fill(kinds, s, l, CodeKind.String);
            switch (g.Keys)
            {
                case "yaml": Paint(kinds, YamlKeyRx, line, CodeKind.Key, "k"); break;
                case "json": Paint(kinds, JsonKeyRx, line, CodeKind.Key); break;
                case "css": Paint(kinds, CssKeyRx, line, CodeKind.Key); break;
                case "ps": Paint(kinds, PsVarRx, line, CodeKind.Key); break;
            }
            Comments(kinds, line, g, strings);
        }
        catch (RegexMatchTimeoutException)
        {
            return [];
        }

        var spans = new List<(int, int, CodeKind)>();
        for (var i = 0; i < kinds.Length;)
        {
            if (kinds[i] == 0) { i++; continue; }
            var start = i;
            while (i < kinds.Length && kinds[i] == kinds[start]) i++;
            spans.Add((start, i - start, (CodeKind)kinds[start]));
        }
        return spans;
    }

    private static void Paint(byte[] kinds, Regex rx, string line, CodeKind kind, string? group = null)
    {
        foreach (Match m in rx.Matches(line))
        {
            var part = group is null ? m : m.Groups[group];
            if (part.Success && part.Length > 0) Fill(kinds, part.Index, part.Length, kind);
        }
    }

    private static void Fill(byte[] kinds, int start, int length, CodeKind kind) => Array.Fill(kinds, (byte)kind, start, length);

    // A string runs to its closing quote, or to the end of the line when it is not closed.
    private static List<(int Start, int Length)> StringSpans(string line, string quotes)
    {
        var spans = new List<(int, int)>();
        for (var i = 0; i < line.Length; i++)
        {
            var q = line[i];
            if (quotes.IndexOf(q) < 0) continue;
            var j = i + 1;
            while (j < line.Length && line[j] != q) j += line[j] == '\\' ? 2 : 1;
            var end = Math.Min(j + 1, line.Length);
            spans.Add((i, end - i));
            i = end - 1;
        }
        return spans;
    }

    // Comments win over everything but never start inside a string, so "// x" and "a--b" in a string stay strings.
    private static void Comments(byte[] kinds, string line, Grammar g, List<(int Start, int Length)> strings)
    {
        bool InString(int at) => strings.Any(s => at >= s.Start && at < s.Start + s.Length);
        if (g.Html)
        {
            for (var at = line.IndexOf("<!--", StringComparison.Ordinal); at >= 0; at = line.IndexOf("<!--", at + 4, StringComparison.Ordinal))
            {
                var close = line.IndexOf("-->", at + 4, StringComparison.Ordinal);
                Fill(kinds, at, close < 0 ? line.Length - at : close + 3 - at, CodeKind.Comment);
            }
            return;
        }
        for (var at = 0; at < line.Length; at++)
        {
            if (InString(at)) continue;
            if (g.BlockComments && string.CompareOrdinal(line, at, "/*", 0, 2) == 0)
            {
                var close = line.IndexOf("*/", at + 2, StringComparison.Ordinal);
                var len = close < 0 ? line.Length - at : close + 2 - at;
                Fill(kinds, at, len, CodeKind.Comment);
                at += len - 1;
                continue;
            }
            foreach (var marker in g.Comments ?? [])
            {
                if (string.CompareOrdinal(line, at, marker, 0, marker.Length) != 0) continue;
                if (marker == "#" && at > 0 && !char.IsWhiteSpace(line[at - 1])) continue;
                Fill(kinds, at, line.Length - at, CodeKind.Comment);
                return;
            }
        }
    }

    /// <summary>One colour per kind, 0xRRGGBB, each at least 4.5:1 on the code fence fill (white light, #2C2B32 dark).</summary>
    public static uint Color(CodeKind kind, bool dark) => kind switch
    {
        CodeKind.Keyword or CodeKind.Tag => dark ? 0x92C6F2u : 0x005A9Eu,
        CodeKind.String => dark ? 0xE6BA8Du : 0x8D3C20u,
        CodeKind.Number => dark ? 0xC4A8EDu : 0x7240A2u,
        CodeKind.Comment => dark ? 0xA3B6A0u : 0x416E3Cu,
        CodeKind.Type or CodeKind.Attribute => dark ? 0x7FD6C8u : 0x006B5Fu,
        _ => dark ? 0xF0C674u : 0x7A4B00u, // Key
    };
}
