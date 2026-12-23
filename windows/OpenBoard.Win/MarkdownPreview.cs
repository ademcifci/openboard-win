using Microsoft.UI.Xaml;
using OpenBoard.Shell;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using System.Text.RegularExpressions;
using Windows.UI;

namespace OpenBoard_Win;

internal static class MarkdownPreview
{
    /// <param name="onToggleLine">Called with the source line number when a check box is clicked; without it the boxes are read-only.</param>
    public static void Populate(StackPanel host, string? markdown, Action<int>? onToggleLine = null)
    {
        host.Children.Clear();
        markdown ??= string.Empty;
        if (string.IsNullOrWhiteSpace(markdown))
        {
            host.Children.Add(new TextBlock
            {
                Text = "No notes.",
                Foreground = BrushOrDefault("OpenBoardMutedBrush"),
            });
            return;
        }

        var inCode = false;
        string? fenceLang = null;
        var codeLines = new List<string>();
        var sourceLines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < sourceLines.Length; lineIndex++)
        {
            var line = sourceLines[lineIndex];
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    host.Children.Add(BuildCodeFence(fenceLang, codeLines));
                    codeLines.Clear();
                    fenceLang = null;
                    inCode = false;
                }
                else
                {
                    fenceLang = line.Length > 3 ? line[3..].Trim() : null;
                    inCode = true;
                }

                continue;
            }

            if (inCode)
            {
                codeLines.Add(line);
                continue;
            }

            AddProseLine(host, line, lineIndex, onToggleLine);
        }

        if (inCode && codeLines.Count > 0)
        {
            host.Children.Add(BuildCodeFence(fenceLang, codeLines));
        }
    }

    private static void AddProseLine(StackPanel host, string line, int lineIndex, Action<int>? onToggleLine)
    {
        var heading = Regex.Match(line, @"^(#{1,6})\s+(.+)$");
        if (heading.Success)
        {
            var level = heading.Groups[1].Length;
            host.Children.Add(Heading(heading.Groups[2].Value.Trim(), level switch { 1 => 20, 2 => 17, _ => 15 },
                level == 1 ? 8 : level == 2 ? 6 : 4, level == 1 ? 4 : 2));
            return;
        }

        if (line.Trim() is "---" or "***")
        {
            host.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 6, 0, 6),
                Background = BrushOrDefault("OpenBoardDividerBrush"),
            });
            return;
        }

        var list = Regex.Match(line, @"^(\s*)([-*+]|\d+[.)])\s+(.*)$");
        if (list.Success)
        {
            var indent = Math.Min(list.Groups[1].Length * 8, 64);
            var marker = list.Groups[2].Value;
            var content = list.Groups[3].Value;
            var checkbox = Regex.Match(content, @"^\[([ xX])\](?:\s+|$)(.*)$");
            var prefix = char.IsDigit(marker[0]) ? marker + " " : "• ";
            var block = new TextBlock
            {
                Margin = new Thickness(checkbox.Success ? 0 : indent, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushOrDefault("OpenBoardPageTextBrush"),
            };
            if (!checkbox.Success)
            {
                AppendInline(block, prefix + content);
                host.Children.Add(block);
                return;
            }

            // A real check box (focusable, read by screen readers); clicking it rewrites that line of the note.
            AppendInline(block, checkbox.Groups[2].Value);
            var box = new CheckBox
            {
                IsChecked = checkbox.Groups[1].Value != " ",
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = onToggleLine is not null,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, checkbox.Groups[2].Value);
            // Checked/Unchecked, not Click: toggling through assistive technology changes the box without a click.
            box.Checked += (_, _) => onToggleLine?.Invoke(lineIndex);
            box.Unchecked += (_, _) => onToggleLine?.Invoke(lineIndex);
            // The preview opens the editor on a tap; a tap on the box must only toggle it.
            box.Tapped += (_, e) => e.Handled = true;
            host.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Margin = new Thickness(indent, 0, 0, 0),
                Children = { box, block },
            });
            return;
        }

        if (line.StartsWith("> ", StringComparison.Ordinal))
        {
            var quoteText = new TextBlock
            {
                FontStyle = FontStyle.Italic,
                TextWrapping = TextWrapping.Wrap,
                Foreground = BrushOrDefault("OpenBoardPageTextBrush"),
            };
            AppendInline(quoteText, line[2..].Trim());
            host.Children.Add(new Border
            {
                Margin = new Thickness(0, 2, 0, 2),
                Padding = new Thickness(10, 6, 8, 6),
                BorderThickness = new Thickness(3, 0, 0, 0),
                BorderBrush = BrushOrDefault("OpenBoardDividerBrush"),
                Child = quoteText,
            });
            return;
        }

        if (string.IsNullOrWhiteSpace(line))
        {
            host.Children.Add(new TextBlock { Height = 8 });
            return;
        }

        var paragraph = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 2),
            Foreground = BrushOrDefault("OpenBoardPageTextBrush"),
        };
        AppendInline(paragraph, line);
        host.Children.Add(paragraph);
    }

    private static TextBlock Heading(string text, double size, double top, double bottom)
    {
        var heading = new TextBlock
        {
            FontSize = size,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = BrushOrDefault("OpenBoardPageTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, top, 0, bottom),
        };
        AppendInline(heading, text);
        return heading;
    }

    private static UIElement BuildCodeFence(string? language, IReadOnlyList<string> lines)
    {
        var label = string.IsNullOrWhiteSpace(language) ? "code" : language;
        var body = new StackPanel { Spacing = 2 };
        foreach (var line in lines)
        {
            var code = new TextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                Foreground = BrushOrDefault("OpenBoardPageTextBrush"),
            };
            AppendCode(code, line, language);
            body.Children.Add(code);
        }

        var header = new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontFamily = new FontFamily("Cascadia Mono"),
            Foreground = BrushOrDefault("OpenBoardMutedBrush"),
        };
        // Snapshot now: the caller clears <lines> and reuses it for the next fence.
        var codeText = string.Join('\n', lines);
        var copy = new Button
        {
            Content = "Copy",
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        // The content flips between Copy and Copied; the name stays fixed.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy, "Copy code");
        ToolTipService.SetToolTip(copy, "Copy code");
        copy.Click += async (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(codeText);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            copy.Content = "Copied";
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(copy)?.RaiseNotificationEvent(
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
                "Code copied", "code-copy");
            await Task.Delay(1200);
            copy.Content = "Copy";
        };

        var chrome = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
        chrome.Children.Add(header);
        Grid.SetColumn(copy, 1);
        chrome.Children.Add(copy);

        return new Border
        {
            Margin = new Thickness(0, 6, 0, 6),
            Padding = new Thickness(10, 8, 10, 10),
            CornerRadius = new CornerRadius(8),
            Background = BrushOrDefault("OpenBoardComposerBrush"),
            BorderBrush = BrushOrDefault("OpenBoardDividerBrush"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 6, Children = { chrome, new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = body,
            } } },
        };
    }

    private static void AppendCode(TextBlock block, string line, string? language)
    {
        var tokens = CodeTokens.Tokens(line, language);
        if (tokens.Count == 0)
        {
            block.Inlines.Add(new Run { Text = line });
            return;
        }
        var dark = (App.MainWindowInstance as MainWindow)?.CurrentPageChromeTheme == ElementTheme.Dark;
        // High Contrast: the system colours apply, so only the italic and SemiBold cues are kept.
        var plain = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var index = 0;
        foreach (var (start, length, kind) in tokens)
        {
            if (start > index) block.Inlines.Add(new Run { Text = line[index..start] });
            var run = new Run { Text = line.Substring(start, length) };
            if (!plain) run.Foreground = new SolidColorBrush(ParseColor("#" + CodeTokens.Color(kind, dark).ToString("X6")));
            if (kind == CodeKind.Comment) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            else if (kind == CodeKind.Keyword) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            block.Inlines.Add(run);
            index = start + length;
        }
        if (index < line.Length) block.Inlines.Add(new Run { Text = line[index..] });
    }

    private static Color ParseColor(string hex) => Color.FromArgb(255,
        Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16),
        Convert.ToByte(hex.Substring(5, 2), 16));

    private static void AppendInline(TextBlock block, string line) => AppendInlineSegment(block, line);

    private static void AppendInlineSegment(TextBlock block, string segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return;
        }

        var index = 0;
        while (index < segment.Length)
        {
            var next = NextMarker(segment, index, out var kind, out var openerLen);
            if (next < 0)
            {
                block.Inlines.Add(new Run { Text = segment[index..] });
                return;
            }

            if (next > index)
            {
                block.Inlines.Add(new Run { Text = segment[index..next] });
            }

            if (kind == "link")
            {
                var end = segment.IndexOf(')', next);
                if (end < 0)
                {
                    block.Inlines.Add(new Run { Text = segment[next..] });
                    return;
                }

                var inner = segment[(next + 1)..end];
                var paren = inner.IndexOf("](", StringComparison.Ordinal);
                if (paren >= 0)
                {
                    var linkText = inner[..paren];
                    var url = inner[(paren + 2)..];
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        block.Inlines.Add(new Hyperlink
                        {
                            NavigateUri = uri,
                            Inlines = { new Run { Text = linkText } },
                        });
                    }
                    else
                    {
                        block.Inlines.Add(new Run { Text = segment[next..(end + 1)] });
                    }
                    index = end + 1;
                    continue;
                }

                index = next + 1;
                continue;
            }

            if (string.IsNullOrEmpty(kind))
            {
                block.Inlines.Add(new Run { Text = segment[index..] });
                return;
            }

            var close = segment.IndexOf(kind, next + openerLen, StringComparison.Ordinal);
            if (close < 0)
            {
                block.Inlines.Add(new Run { Text = segment[next..] });
                return;
            }

            var innerText = segment[(next + openerLen)..close];
            switch (kind)
            {
                case "**":
                case "__":
                    block.Inlines.Add(new Run { Text = innerText, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    break;
                case "*":
                case "_":
                    block.Inlines.Add(new Run { Text = innerText, FontStyle = FontStyle.Italic });
                    break;
                case "~~":
                    block.Inlines.Add(new Run { Text = innerText, TextDecorations = TextDecorations.Strikethrough });
                    break;
                case "`":
                    block.Inlines.Add(new Run
                    {
                        Text = innerText,
                        FontFamily = new FontFamily("Cascadia Mono"),
                        FontSize = 12,
                    });
                    break;
            }

            index = close + openerLen;
        }
    }

    private static int NextMarker(string line, int index, out string kind, out int openerLen)
    {
        kind = string.Empty;
        openerLen = 0;
        var linkAt = line.IndexOf('[', index);
        var candidates = new List<(int At, string Kind, int Len)>
        {
            (line.IndexOf("**", index, StringComparison.Ordinal), "**", 2),
            (line.IndexOf("__", index, StringComparison.Ordinal), "__", 2),
            (line.IndexOf("~~", index, StringComparison.Ordinal), "~~", 2),
            (line.IndexOf('`', index), "`", 1),
        };
        if (linkAt >= 0)
        {
            var closeBracket = line.IndexOf(']', linkAt + 1);
            if (closeBracket > linkAt + 1 && closeBracket + 1 < line.Length && line[closeBracket + 1] == '(')
                candidates.Add((linkAt, "link", 1));
        }
        var italic = -1;
        for (var i = index; i < line.Length; i++)
        {
            if (line[i] == '*' && (i + 1 >= line.Length || line[i + 1] != '*'))
            {
                italic = i;
                break;
            }
        }

        if (italic >= 0)
        {
            candidates.Add((italic, "*", 1));
        }

        for (var i = index; i < line.Length; i++)
        {
            if (line[i] == '_' && (i == 0 || !char.IsLetterOrDigit(line[i - 1]))
                && i + 1 < line.Length && line[i + 1] != '_' && !char.IsWhiteSpace(line[i + 1]))
            {
                candidates.Add((i, "_", 1));
                break;
            }
        }

        var matches = candidates
            .Where(candidate => candidate.At >= 0)
            .OrderBy(candidate => candidate.At)
            .ToList();
        if (matches.Count == 0)
        {
            return -1;
        }
        var best = matches[0];
        kind = best.Kind;
        openerLen = best.Len;
        return best.At;
    }

    private static Brush BrushOrDefault(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Gray);
}
