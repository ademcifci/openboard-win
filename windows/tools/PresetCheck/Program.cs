using OpenBoard_Win;

// Month and year ends are the cases that break date arithmetic.
var today = new DateOnly(2026, 12, 25);
var expected = new Dictionary<string, string?>
{
    ["Today"] = "2026-12-25",
    ["Tomorrow"] = "2026-12-26",
    ["In a week"] = "2027-01-01",
    ["In two weeks"] = "2027-01-08",
    ["No due date"] = null,
};
if (DuePresets.All.Count != expected.Count)
    throw new Exception("Preset list changed; update this check.");
foreach (var (label, days) in DuePresets.All)
{
    var got = DuePresets.Resolve(days, today);
    if (!expected.TryGetValue(label, out var want) || got != want)
        throw new Exception($"{label}: expected {want ?? "null"}, got {got ?? "null"}.");
}

// CliPath.WithFolder: add once, never duplicate, ignore case and trailing slash, keep %VARS% text.
void Expect(string? got, string? want, string what)
{
    if (got != want) throw new Exception($"{what}: expected {want ?? "null"}, got {got ?? "null"}.");
}
Expect(CliPath.WithFolder(null, @"C:\app"), @"C:\app", "empty PATH");
Expect(CliPath.WithFolder(@"C:\a;%USERPROFILE%\bin", @"C:\app"), @"C:\a;%USERPROFILE%\bin;C:\app", "append keeps %VARS%");
Expect(CliPath.WithFolder(@"C:\a;c:\APP\", @"C:\app"), null, "already present, case and slash");
Expect(CliPath.WithFolder(@"C:\a;;", @"C:\app"), @"C:\a;C:\app", "empty entries dropped");

// ChecklistText.Toggle: flips only the clicked box, keeps line endings, refuses non-checklist lines.
Expect(ChecklistText.Toggle("- [ ] a\n- [x] b", 0), "- [x] a\n- [x] b", "check a box");
Expect(ChecklistText.Toggle("- [ ] a\n- [x] b", 1), "- [ ] a\n- [ ] b", "uncheck a box");
Expect(ChecklistText.Toggle("- [ ] a\r\n- [ ] b", 1), "- [ ] a\r\n- [x] b", "CRLF kept");
Expect(ChecklistText.Toggle("- [ ] a\r- [ ] b", 1), "- [ ] a\r- [x] b", "CR kept (the editor uses CR)");
Expect(ChecklistText.Toggle("  * [X] nested\n1. [ ] numbered", 0), "  * [ ] nested\n1. [ ] numbered", "indented, capital X");
Expect(ChecklistText.Toggle("1. [ ] numbered", 0), "1. [x] numbered", "numbered item");
Expect(ChecklistText.Toggle("- plain\n- [ ] a", 0), null, "plain bullet is not a checklist item");
Expect(ChecklistText.Toggle("text [ ] not a list", 0), null, "bracket inside text");
Expect(ChecklistText.Toggle("- [ ] a", 5), null, "line out of range");
Expect(ChecklistText.Toggle("- [ ] a", -1), null, "negative line");

// ChecklistText.BoxIndexAt / LinkAt: what Ctrl+Enter and Ctrl+click act on in the notes editor.
Expect(ChecklistText.BoxIndexAt("- [ ] a\n- [x] b", 0)?.ToString(), "3", "box: caret at line start");
Expect(ChecklistText.BoxIndexAt("- [ ] a\n- [x] b", 5)?.ToString(), "3", "box: caret mid-line");
Expect(ChecklistText.BoxIndexAt("- [ ] a\n- [x] b", 7)?.ToString(), "3", "box: caret at line end");
Expect(ChecklistText.BoxIndexAt("- [ ] a\n- [x] b", 15)?.ToString(), "11", "box: caret at end of text");
Expect(ChecklistText.BoxIndexAt("- [ ] a\r- [ ] b", 9)?.ToString(), "11", "box: CR line endings");
Expect(ChecklistText.BoxIndexAt("- [ ] a\r\n- [ ] b", 12)?.ToString(), "12", "box: CRLF line endings");
Expect(ChecklistText.BoxIndexAt("1. [ ] n", 3)?.ToString(), "4", "box: numbered item");
Expect(ChecklistText.BoxIndexAt("plain\n- [ ] a", 2)?.ToString(), null, "box: plain line");
Expect(ChecklistText.BoxIndexAt("", 0)?.ToString(), null, "box: empty text");
const string links = "see [docs](https://a.io/x) and [b](http://b.io)";
Expect(ChecklistText.LinkAt(links, 4), "https://a.io/x", "link: on the bracket");
Expect(ChecklistText.LinkAt(links, 15), "https://a.io/x", "link: inside the address");
Expect(ChecklistText.LinkAt(links, 3), null, "link: just before");
Expect(ChecklistText.LinkAt(links, 26), null, "link: just after");
Expect(ChecklistText.LinkAt(links, 33), "http://b.io", "link: second link");
Expect(ChecklistText.LinkAt("[x](ftp://a.b) [y](mailto:a@b)", 3), null, "link: non-http ignored");
Expect(ChecklistText.LinkAt("[a](https://a.io)\n[b](https://b.io)", 20), "https://b.io", "link: only its own line");

// ListContinuation.OnEnter: what Enter does on list and quote lines. Applies the edit and returns text and caret.
(string Text, int Caret)? PressEnter(string text, int? caret = null)
{
    var at = caret ?? text.Length;
    if (ListContinuation.OnEnter(text, at) is not { } edit) return null;
    return (text[..edit.Start] + edit.Replacement + text[(edit.Start + edit.Length)..], edit.Start + edit.Replacement.Length);
}
void ExpectEnter(string text, int? caret, string? wantText, int? wantCaret = null)
{
    var got = PressEnter(text, caret);
    var label = $"Enter in '{text.Replace("\r", "\r")}' at {caret?.ToString() ?? "end"}";
    if (wantText is null) { if (got is not null) throw new Exception($"{label}: expected plain Enter, got '{got.Value.Text.Replace("\r", "\r")}'."); return; }
    if (got is null) throw new Exception($"{label}: expected a list edit, got plain Enter.");
    if (got.Value.Text != wantText) throw new Exception($"{label}: expected '{wantText.Replace("\r", "\r")}', got '{got.Value.Text.Replace("\r", "\r")}'.");
    if (wantCaret is { } c && got.Value.Caret != c) throw new Exception($"{label}: expected caret {c}, got {got.Value.Caret}.");
}
ExpectEnter("- a", null, "- a\r- ", 6);
ExpectEnter("* a", null, "* a\r* ");
ExpectEnter("+ a", null, "+ a\r+ ");
ExpectEnter("1. a", null, "1. a\r2. ", 8);
ExpectEnter("9. a", null, "9. a\r10. ");
ExpectEnter("3) a", null, "3) a\r4) ");
ExpectEnter("- [ ] a", null, "- [ ] a\r- [ ] ");
ExpectEnter("- [x] done", null, "- [x] done\r- [ ] ");
ExpectEnter("  - nested", null, "  - nested\r  - ");
ExpectEnter("> quote", null, "> quote\r> ");
ExpectEnter("> > deep", null, "> > deep\r> > ");
// An empty item ends the list; a marker left alone is removed, the rest of the note untouched.
ExpectEnter("- a\r- ", null, "- a\r", 4);
ExpectEnter("1. a\r2. ", null, "1. a\r");
ExpectEnter("- [ ] ", null, "");
ExpectEnter("> ", null, "");
ExpectEnter("- ", null, "");
// Caret in the middle of an item splits it and carries the marker over.
ExpectEnter("- ab", 3, "- a\r- b", 6);
ExpectEnter("1. ab", 4, "1. a\r2. b");
// Only the caret's line matters.
ExpectEnter("- a\rplain\r- b", 3, "- a\r- \rplain\r- b");
ExpectEnter("- a\rplain\r- b", 9, null);
// Not lists, or Enter inside the marker: plain Enter.
ExpectEnter("text", null, null);
ExpectEnter("", null, null);
ExpectEnter("**bold** text", null, null);
ExpectEnter("---", null, null);
ExpectEnter("-no space", null, null);
ExpectEnter("- a", 1, null);
ExpectEnter("- a", 0, null);
ExpectEnter("1. a", 2, null);
ExpectEnter("- a", 99, null);
// A note with CRLF and LF breaks works too (the inserted break is CR, the editor's own).
ExpectEnter("x\r\n- a", null, "x\r\n- a\r- ");
ExpectEnter("x\n- a", null, "x\n- a\r- ");

Console.WriteLine("PresetCheck passed.");
