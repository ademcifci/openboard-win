using System.Text.RegularExpressions;

namespace OpenBoard_Win;

/// <summary>Flips a Markdown checklist box in the note text when its check box is clicked in the preview.</summary>
public static class ChecklistText
{
    private static readonly Regex Box = new(@"^(\s*(?:[-*+]|\d+[.)])\s+\[)([ xX])(\].*)$", RegexOptions.CultureInvariant);

    private static readonly Regex Link = new(@"\[[^\]\r\n]*\]\((https?://[^)\s]+)\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // The line holding the caret (CRLF, CR and LF each end a line), and where it starts.
    private static (string Line, int Start) LineAt(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var start = caret == 0 ? 0 : text.LastIndexOfAny(['\r', '\n'], caret - 1) + 1;
        var end = text.IndexOfAny(['\r', '\n'], caret);
        return (text[start..(end < 0 ? text.Length : end)], start);
    }

    /// <summary>Index of the box character (space or x) when the caret is on a checklist line, else null.</summary>
    public static int? BoxIndexAt(string text, int caret)
    {
        var (line, start) = LineAt(text, caret);
        var match = Box.Match(line);
        return match.Success ? start + match.Groups[1].Length : null;
    }

    /// <summary>The http or https address of the Markdown link the caret is inside, else null.</summary>
    public static string? LinkAt(string text, int caret)
    {
        var (line, start) = LineAt(text, caret);
        var inLine = Math.Clamp(caret, 0, text.Length) - start;
        foreach (Match match in Link.Matches(line))
        {
            if (inLine >= match.Index && inLine < match.Index + match.Length)
            {
                return match.Groups[1].Value;
            }
        }

        return null;
    }

    /// <summary>
    /// The note with the box on line <paramref name="lineIndex"/> flipped, or null if that line is not a checklist item.
    /// Lines are counted the way the preview counts them (CRLF, CR and LF each end a line).
    /// </summary>
    public static string? Toggle(string markdown, int lineIndex)
    {
        var separator = markdown.Contains("\r\n") ? "\r\n" : markdown.Contains('\r') ? "\r" : "\n";
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lineIndex < 0 || lineIndex >= lines.Length)
        {
            return null;
        }

        var match = Box.Match(lines[lineIndex]);
        if (!match.Success)
        {
            return null;
        }

        lines[lineIndex] = match.Groups[1].Value + (match.Groups[2].Value == " " ? "x" : " ") + match.Groups[3].Value;
        return string.Join(separator, lines);
    }
}
