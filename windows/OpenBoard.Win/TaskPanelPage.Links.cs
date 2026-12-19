using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;

namespace OpenBoard_Win;

/// <summary>The Links section of the Details tab: Blocked by, Blocks, Related and Evidence, then "Add link…".</summary>
public sealed partial class TaskPanelPage
{
    private readonly List<(LinkSummary Link, Button? Open, Button Remove)> _linkRows = [];
    private Button? _addLinkButton;
    private string? _linksKey; // what the rows show; null forces a rebuild (a different task's rows are bound to it)
    private int _linksGeneration;
    private HashSet<string> _addedIds = [];
    private bool _focusNewPending;
    private string? _statusPending;

    /// <summary>Reloads the rows for the selected task. <paramref name="focusNew"/> focuses the row that was not there before.</summary>
    internal async Task RefreshLinksAsync(bool focusNew = false, string? status = null)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        // The session's own reload may start a refresh just before or after this one; whichever finishes last acts on both requests.
        _focusNewPending |= focusNew;
        _statusPending = status ?? _statusPending;
        var generation = ++_linksGeneration;
        try
        {
            var links = await Task.Run(() => StoreClient.LoadLinks(project.StorePath, task.Id));
            var outside = await Task.Run(() => StoreClient.LoadOutsideLinks(project.StorePath, task.Id));
            if (session.SelectedTask?.Id != task.Id || generation != _linksGeneration)
            {
                return; // the selection moved on, or a newer refresh supersedes this one
            }

            (focusNew, status, _focusNewPending, _statusPending) = (_focusNewPending, _statusPending, false, null);

            BuildOutside(outside);

            // The board reloaded (poll, agent, edit elsewhere): leave the rows, and focus, alone unless a link changed.
            var key = string.Join('\n', links.Select(link =>
                $"{link.Id}|{link.Kind}|{link.Direction}|{link.TargetRef}|{link.DisplayId}|{link.Title}|{link.Done}|{link.Archived}"));
            if (key != _linksKey)
            {
                _linksKey = key;
                var known = _linkRows.Select(row => row.Link.Id).ToHashSet();
                var focused = _linkRows.FindIndex(row => row.Open?.FocusState is not (null or FocusState.Unfocused) || row.Remove.FocusState != FocusState.Unfocused);
                var focusedRemove = focused >= 0 && _linkRows[focused].Remove.FocusState != FocusState.Unfocused;
                var addFocused = _addLinkButton?.FocusState is not null and not FocusState.Unfocused; // the button is reused, but Clear() drops its focus
                var (focusedId, count) = (focused >= 0 ? _linkRows[focused].Link.Id : null, _linkRows.Count);
                BuildLinks(project, task, links);
                _addedIds = _linkRows.Select(row => row.Link.Id).Where(id => !known.Contains(id)).ToHashSet();
                if (focusNew && _linkRows.FirstOrDefault(row => _addedIds.Contains(row.Link.Id)) is { } added)
                {
                    (added.Open ?? added.Remove).Focus(FocusState.Programmatic);
                }
                else if (focusedId is not null)
                {
                    var at = _linkRows.FindIndex(row => row.Link.Id == focusedId);
                    if (at < 0)
                    {
                        at = LinkFocus.After(focused, count);
                        focusedRemove = false;
                    }

                    var target = at < 0 || at >= _linkRows.Count ? _addLinkButton : focusedRemove ? _linkRows[at].Remove : _linkRows[at].Open ?? _linkRows[at].Remove;
                    target?.Focus(FocusState.Programmatic);
                }
                else if (addFocused)
                {
                    _addLinkButton!.Focus(FocusState.Programmatic);
                }
            }
            else if (focusNew && _linkRows.FirstOrDefault(row => _addedIds.Contains(row.Link.Id)) is { } shown)
            {
                (shown.Open ?? shown.Remove).Focus(FocusState.Programmatic); // the board reload already built the new row
            }

            if (status is not null)
            {
                SetSaveStatus(status); // PanelStatus is a polite live region
            }
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    private string? _outsideKey;

    /// <summary>The "Outside" rows: read-only. Make and remove these with the openboard command.</summary>
    private void BuildOutside(IReadOnlyList<OutsideLink> outside)
    {
        var key = string.Join('\n', outside.Select(link => $"{link.Id}|{link.Text}|{link.Url}"));
        if (key == _outsideKey)
        {
            return;
        }

        _outsideKey = key;
        OutsideHost.Children.Clear();
        OutsideHost.Visibility = outside.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (outside.Count == 0)
        {
            return;
        }

        OutsideHost.Children.Add(new TextBlock
        {
            Text = "Outside",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["OpenBoardMutedBrush"],
            Margin = new Thickness(0, 4, 0, 0),
        });
        foreach (var link in outside)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // A connector writes the URL: only web addresses become links, anything else is shown as text.
            UIElement main = LinkTargets.IsWeb(link.Url)
                ? new HyperlinkButton { Content = link.Text, NavigateUri = new Uri(link.Url), Padding = new Thickness(0) }
                : new TextBlock { Text = link.Text, FontSize = 13, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
            var copy = new Button { Content = "Copy ID", Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"] };
            AutomationProperties.SetName(copy, $"Copy ID {link.OutsideId}");
            copy.Click += (_, _) =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(link.OutsideId);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                SetSaveStatus($"Copied {link.OutsideId}");
            };
            Grid.SetColumn(copy, 1);
            row.Children.Add(main);
            row.Children.Add(copy);
            OutsideHost.Children.Add(row);
        }
    }

    private void BuildLinks(ProjectNavigationArgs project, TaskSummary task, IReadOnlyList<LinkSummary> links)
    {
        var groups = new (string Title, Func<LinkSummary, bool> Match)[]
        {
            ("Blocked by", link => link.Kind == "blocks" && link.Direction == "in"),
            ("Blocks", link => link.Kind == "blocks" && link.Direction == "out"),
            ("Related", link => link.Kind == "relates"),
            ("Evidence", link => link.Kind == "evidence"),
        };
        var muted = (Brush)Application.Current.Resources["OpenBoardMutedBrush"];
        var ordered = groups.SelectMany(group => links.Where(group.Match)).ToList();
        LinksHost.Children.Clear();
        _linkRows.Clear();
        if (ordered.Count == 0)
        {
            LinksHost.Children.Add(new TextBlock { Text = "No links yet.", FontSize = 13, Foreground = muted });
        }

        foreach (var (title, match) in groups)
        {
            var group = links.Where(match).ToList();
            if (group.Count == 0)
            {
                continue;
            }

            LinksHost.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = muted,
                Margin = new Thickness(0, 4, 0, 0),
            });
            foreach (var link in group)
            {
                LinksHost.Children.Add(BuildLinkRow(project, task, link, ordered));
            }
        }

        _addLinkButton ??= CreateAddLinkButton();
        LinksHost.Children.Add(_addLinkButton);
    }

    private Button CreateAddLinkButton()
    {
        var add = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "", FontSize = 12 },
                    new TextBlock { Text = "Add link…" },
                },
            },
        };
        AutomationProperties.SetName(add, "Add link…");
        add.Click += async (_, _) =>
        {
            if (Shell is { } shell)
            {
                await shell.AddLinkAsync(shell.Session.SelectedTask);
            }
        };
        return add;
    }

    private Grid BuildLinkRow(ProjectNavigationArgs project, TaskSummary task, LinkSummary link, List<LinkSummary> ordered)
    {
        var evidence = link.Kind == "evidence";
        var text = evidence
            ? link.TargetRef
            : $"{link.DisplayId} {link.Title}{(link.Archived ? " (archived)" : link.Done ? " (done)" : string.Empty)}";
        var relation = link.Kind switch
        {
            "blocks" => link.Direction == "in" ? "blocked by" : "blocks",
            "relates" => "related to",
            _ => "evidence",
        };
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Button? open = null;
        FrameworkElement main = label;
        if (!evidence || LinkTargets.Opens(link.TargetRef))
        {
            open = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
                Content = label,
            };
            var name = !evidence ? text : LinkTargets.IsWeb(link.TargetRef) ? $"Open {text}" : $"Show in Explorer: {text}";
            AutomationProperties.SetName(open, name);
            ToolTipService.SetToolTip(open, name);
            open.Click += (_, _) => OpenLink(link);
            main = open;
        }

        var remove = new Button
        {
            Width = 28,
            Height = 28,
            MinWidth = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            Content = new FontIcon { Style = (Style)Application.Current.Resources["ObIconStyle"], Glyph = "", FontSize = 12 },
            Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
        };
        AutomationProperties.SetName(remove, $"Remove link: {relation} {text}");
        ToolTipService.SetToolTip(remove, "Remove link");
        var index = ordered.IndexOf(link);
        remove.Click += async (_, _) => await RemoveLinkAsync(project, task, link, index, ordered.Count);
        _linkRows.Add((link, open, remove));

        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, ColumnSpacing = 4 };
        Grid.SetColumn(remove, 1);
        row.Children.Add(main);
        row.Children.Add(remove);
        return row;
    }

    private void OpenLink(LinkSummary link)
    {
        if (link.Kind != "evidence")
        {
            Shell?.OpenProjectById(link.ProjectId, link.TaskId);
        }
        else if (LinkTargets.IsWeb(link.TargetRef))
        {
            _ = Windows.System.Launcher.LaunchUriAsync(new Uri(link.TargetRef));
        }
        else
        {
            MainWindow.ShowStoreInExplorer(link.TargetRef); // a path is only shown, never executed: agents can write references
        }
    }

    private async Task RemoveLinkAsync(ProjectNavigationArgs project, TaskSummary task, LinkSummary link, int index, int count)
    {
        var kind = link.Kind switch { "blocks" => LinkKind.Blocks, "relates" => LinkKind.Relates, _ => LinkKind.Evidence };
        var other = link.Kind == "evidence" ? link.TargetRef : link.TaskId;
        var (source, target) = link.Direction == "in" ? (other, task.Id) : (task.Id, other);
        try
        {
            var board = await Task.Run(() => StoreClient.RemoveLink(project.StorePath, project.Project.Id, source, kind, target));
            Shell?.Session.SetBoard(board);
            await RefreshLinksAsync(status: "Link removed");
            var next = LinkFocus.After(index, count);
            var focus = next < 0 || next >= _linkRows.Count ? _addLinkButton : _linkRows[next].Open ?? _linkRows[next].Remove;
            focus?.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }
}

internal static class LinkTargets
{
    internal static bool IsWeb(string reference) =>
        Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    // Anything else must be a full drive path; a bare word or a custom scheme is shown as text, not run.
    // UNC paths are refused too: Explorer would contact the (agent-written) host and send the user's credentials.
    internal static bool Opens(string reference) =>
        IsWeb(reference) || (!reference.Contains('"') && !reference.StartsWith(@"\\") && !reference.StartsWith("//")
            && Path.IsPathFullyQualified(reference));
}
