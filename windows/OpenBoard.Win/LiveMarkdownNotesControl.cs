using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace OpenBoard_Win;

/// <summary>Split notes editor with live Markdown preview (WinUI-native, no AppKit port).</summary>
public sealed class LiveMarkdownNotesControl : UserControl
{
    private readonly TextBox _editor;
    private readonly StackPanel _previewHost;
    private readonly Border _previewChrome;
    private readonly Grid _toolbarHost;
    private bool _suppressEvents;
    private bool _toolbarOnFocus;
    private bool _focusWithin;
    private readonly ToggleButton _previewToggle;
    private readonly ToggleMenuFlyoutItem _previewMenuItem;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _previewTimer;

    public LiveMarkdownNotesControl()
    {
        _editor = new TextBox
        {
            AcceptsReturn = true,
            MinHeight = 120,
            MaxHeight = 240,
            PlaceholderText = "Markdown notes (Ctrl+B bold, Ctrl+I italic)…",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["OpenBoardFieldStyle"],
        };
        AutomationProperties.SetName(_editor, "Task notes");
        _previewHost = new StackPanel { Spacing = 4 };
        _previewChrome = new Border
        {
            Padding = new Thickness(10),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardComposerBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OpenBoardDividerBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = _previewHost,
            Visibility = Visibility.Collapsed,
        };

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var h1 = new Button
        {
            Content = new TextBlock { Text = "H1", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold },
            Width = 32, Height = 28, MinWidth = 0, Padding = new Thickness(0),
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        AutomationProperties.SetName(h1, "Heading 1");
        ToolTipService.SetToolTip(h1, "Heading 1");
        h1.Click += (_, _) => PrefixLines("# ");
        tools.Children.Add(h1);

        var h2 = new Button
        {
            Content = new TextBlock { Text = "H2", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            Width = 32, Height = 28, MinWidth = 0, Padding = new Thickness(0),
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        AutomationProperties.SetName(h2, "Heading 2");
        ToolTipService.SetToolTip(h2, "Heading 2");
        h2.Click += (_, _) => PrefixLines("## ");
        tools.Children.Add(h2);
        AddTool(tools, "", "Bold (Ctrl+B)", () => WrapSelection("**", "**"));
        AddTool(tools, "", "Italic (Ctrl+I)", () => WrapSelection("*", "*"));
        AddTool(tools, "", "Bulleted list", () => PrefixLines("- "));
        AddTool(tools, "", "Numbered list", () => PrefixLines("1. ", numbered: true));
        AddTool(tools, "", "Checklist", () => PrefixLines("- [ ] "));
        AddTool(tools, "", "Quote", () => PrefixLines("> "));
        AddTool(tools, "", "Code", () => WrapSelection("`", "`"));
        AddTool(tools, "", "Link", InsertLink);
        _previewToggle = new ToggleButton
        {
            Content = new FontIcon { Glyph = "\uE7B3", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(IconFont), FontSize = 13 },
            Width = 32, Height = 28, MinWidth = 0, Padding = new Thickness(0),
            IsChecked = AppPreferences.NotesPreviewWhileEditing,
        };
        AutomationProperties.SetName(_previewToggle, "Preview while editing");
        ToolTipService.SetToolTip(_previewToggle, "Preview while editing");
        _previewToggle.Click += (_, _) => SetPreviewWhileEditing(_previewToggle.IsChecked == true);
        tools.Children.Add(_previewToggle);
        // Roving tabindex: toolbar is one Tab stop, arrows move between buttons
        foreach (var child in tools.Children.OfType<ButtonBase>())
            child.IsTabStop = false;
        if (tools.Children.OfType<ButtonBase>().FirstOrDefault() is { } first)
            first.IsTabStop = true;
        tools.PreviewKeyDown += OnToolbarKeyDown;
        AutomationProperties.SetName(tools, "Notes formatting");
        var overflow = new Button
        {
            Content = new FontIcon
            {
                Glyph = "",
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(IconFont),
                FontSize = 13,
            },
            Width = 28,
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(0),
            IsTabStop = false,
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        AutomationProperties.SetName(overflow, "More formatting");
        ToolTipService.SetToolTip(overflow, "More formatting");
        var overflowMenu = new MenuFlyout();
        overflowMenu.Items.Add(MakeFlyoutItem("Heading 1", () => PrefixLines("# ")));
        overflowMenu.Items.Add(MakeFlyoutItem("Heading 2", () => PrefixLines("## ")));
        overflowMenu.Items.Add(new MenuFlyoutSeparator());
        overflowMenu.Items.Add(MakeFlyoutItem("Bold", () => WrapSelection("**", "**")));
        overflowMenu.Items.Add(MakeFlyoutItem("Italic", () => WrapSelection("*", "*")));
        overflowMenu.Items.Add(new MenuFlyoutSeparator());
        overflowMenu.Items.Add(MakeFlyoutItem("Bulleted list", () => PrefixLines("- ")));
        overflowMenu.Items.Add(MakeFlyoutItem("Numbered list", () => PrefixLines("1. ", numbered: true)));
        overflowMenu.Items.Add(MakeFlyoutItem("Checklist", () => PrefixLines("- [ ] ")));
        overflowMenu.Items.Add(MakeFlyoutItem("Quote", () => PrefixLines("> ")));
        overflowMenu.Items.Add(new MenuFlyoutSeparator());
        overflowMenu.Items.Add(MakeFlyoutItem("Code", () => WrapSelection("`", "`")));
        overflowMenu.Items.Add(MakeFlyoutItem("Link", InsertLink));
        overflowMenu.Items.Add(new MenuFlyoutSeparator());
        _previewMenuItem = new ToggleMenuFlyoutItem { Text = "Preview while editing", IsChecked = AppPreferences.NotesPreviewWhileEditing };
        _previewMenuItem.Click += (_, _) => SetPreviewWhileEditing(_previewMenuItem.IsChecked);
        overflowMenu.Items.Add(_previewMenuItem);
        overflow.Flyout = overflowMenu;
        tools.Children.Add(overflow);
        _toolbarHost = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        _toolbarHost.Children.Add(tools);
        _editor.SizeChanged += (_, _) =>
        {
            if (_editor.ActualWidth > 0) _toolbarHost.Width = _editor.ActualWidth;
            LayoutTools();
        };
        _previewChrome.Margin = new Thickness(0, 8, 0, 0);
        _previewChrome.MinHeight = 56;
        Content = new StackPanel { Children = { _toolbarHost, _editor, _previewChrome } };

        _editor.TextChanged += (_, _) =>
        {
            if (_suppressEvents)
            {
                return;
            }

            SchedulePreview();
            TextChanged?.Invoke(this, EventArgs.Empty);
        };
        var bold = new KeyboardAccelerator { Key = VirtualKey.B, Modifiers = VirtualKeyModifiers.Control };
        bold.Invoked += (_, args) => { WrapSelection("**", "**"); args.Handled = true; };
        var italic = new KeyboardAccelerator { Key = VirtualKey.I, Modifiers = VirtualKeyModifiers.Control };
        italic.Invoked += (_, args) => { WrapSelection("*", "*"); args.Handled = true; };
        _editor.KeyboardAccelerators.Add(bold);
        _editor.KeyboardAccelerators.Add(italic);
        _composing = Ime.Track(_editor);
        _editor.PreviewKeyDown += OnEditorPreviewKeyDown;
        _editor.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnEditorPointerReleased), true);
        AutomationProperties.SetHelpText(_editor, "Ctrl+Enter ticks a checklist item or opens the link at the cursor");
        GotFocus += (_, _) => SetFocusWithin(true);
        LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (XamlRoot is null || !IsInside(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
            {
                SetFocusWithin(false);
            }
        });
        _previewTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _previewTimer.Interval = TimeSpan.FromMilliseconds(250);
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += (_, _) => RefreshPreview();
        _editor.GotFocus += (_, _) =>
        {
            if (!AppPreferences.NotesPreviewWhileEditing) _previewChrome.Visibility = Visibility.Collapsed;
            else RefreshPreview();
        };
        _editor.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (XamlRoot is null || !IsInside(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
                _previewChrome.Visibility = string.IsNullOrWhiteSpace(_editor.Text) ? Visibility.Collapsed : Visibility.Visible;
        });
        RefreshPreview();
    }

    public event EventHandler? TextChanged;
    public event EventHandler? FocusWithinChanged;

    public bool HasFocusWithin => _focusWithin;

    public bool ToolbarVisible => _toolbarHost.Visibility == Visibility.Visible;

    /// <summary>Show the formatting toolbar only while focus is in the notes (editor or toolbar).</summary>
    public bool ToolbarOnFocus
    {
        get => _toolbarOnFocus;
        set
        {
            _toolbarOnFocus = value;
            UpdateToolbar();
        }
    }

    private void UpdateToolbar()
    {
        _toolbarHost.Visibility = _toolbarOnFocus && !_focusWithin ? Visibility.Collapsed : Visibility.Visible;
        LayoutTools();
    }

    /// <summary>Toolbar buttons in order; the last one is the overflow ("More formatting") button.</summary>
    internal IReadOnlyList<ButtonBase> ToolButtons =>
        _toolbarHost.Children[0] is StackPanel panel
            ? panel.Children.OfType<ButtonBase>().ToList()
            : [];

    // Fixed sizes: tool buttons 32 wide, overflow 28 wide, spacing 4. Last child is the overflow button.
    private void LayoutTools()
    {
        var width = _editor.ActualWidth;
        if (width <= 0 || _toolbarHost.Children[0] is not StackPanel panel) return;
        var buttons = panel.Children.OfType<ButtonBase>().ToList();
        var overflow = buttons[^1];
        var tools = buttons.Take(buttons.Count - 1).ToList();
        var fitsAll = tools.Count * 36 - 4 <= width;
        // Without overflow all fit; else reserve 28 + 4 spacing for it.
        var visible = fitsAll ? tools.Count : Math.Clamp((int)((width - 32 + 4) / 36), 0, tools.Count);
        overflow.Visibility = fitsAll ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < tools.Count; i++)
            tools[i].Visibility = i < visible ? Visibility.Visible : Visibility.Collapsed;

        // Keep exactly one tab stop, on a visible button.
        var shown = buttons.Where(b => b.Visibility == Visibility.Visible).ToList();
        if (shown.Count > 0 && !shown.Any(b => b.IsTabStop))
        {
            foreach (var b in buttons) b.IsTabStop = false;
            shown[0].IsTabStop = true;
        }
        else
        {
            foreach (var b in buttons.Where(b => b.Visibility != Visibility.Visible)) b.IsTabStop = false;
        }
    }

    private void SetFocusWithin(bool value)
    {
        if (_focusWithin == value) return;
        _focusWithin = value;
        UpdateToolbar();
        FocusWithinChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Text
    {
        get => _editor.Text;
        set
        {
            if (_editor.Text == value)
            {
                return;
            }

            _suppressEvents = true;
            _editor.Text = value;
            _suppressEvents = false;
            RefreshPreview();
        }
    }

    private bool IsInside(DependencyObject? element)
    {
        for (; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, this))
            {
                return true;
            }
        }

        return false;
    }

    internal TextBox EditorBox => _editor;

    internal Border PreviewBox => _previewChrome;

    public double EditorMinHeight
    {
        set
        {
            _editor.MinHeight = value;
            _editor.MaxHeight = Math.Max(240, value);
        }
    }

    public void FocusEditor() => _editor.Focus(FocusState.Programmatic);

    public void WrapSelection(string before, string after)
    {
        var text = _editor.Text;
        var start = Math.Min(_editor.SelectionStart, text.Length);
        var length = Math.Min(_editor.SelectionLength, text.Length - start);
        var selected = text.Substring(start, length);
        var replacement = before + selected + after;
        _editor.SelectedText = replacement;
        _editor.SelectionStart = start + before.Length;
        _editor.SelectionLength = selected.Length;
        _editor.Focus(FocusState.Programmatic);
    }

    private void OnToolbarKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not StackPanel panel) return;
        var buttons = panel.Children.OfType<ButtonBase>().Where(b => b.Visibility == Visibility.Visible).ToList();
        var focused = buttons.FindIndex(b => b.FocusState != FocusState.Unfocused);
        if (focused < 0) return;

        int next;
        switch (e.Key)
        {
            case VirtualKey.Right:
                next = (focused + 1) % buttons.Count;
                break;
            case VirtualKey.Left:
                next = (focused - 1 + buttons.Count) % buttons.Count;
                break;
            case VirtualKey.Home:
                next = 0;
                break;
            case VirtualKey.End:
                next = buttons.Count - 1;
                break;
            default:
                return;
        }

        buttons[focused].IsTabStop = false;
        buttons[next].IsTabStop = true;
        buttons[next].Focus(FocusState.Programmatic);
        buttons[next].StartBringIntoView();
        e.Handled = true;
    }

    private const string IconFont = ProjectGlyph.FontFamily;

    private static MenuFlyoutItem MakeFlyoutItem(string text, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static void AddTool(StackPanel toolbar, string glyph, string description, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                Glyph = glyph,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(IconFont),
                FontSize = 13,
            },
            Width = 32,
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(0),
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        AutomationProperties.SetName(button, description);
        ToolTipService.SetToolTip(button, description);
        button.Click += (_, _) => action();
        toolbar.Children.Add(button);
    }

    private void PrefixLines(string prefix, bool numbered = false)
    {
        var text = _editor.Text;
        var start = Math.Min(_editor.SelectionStart, text.Length);
        var end = Math.Min(start + _editor.SelectionLength, text.Length);
        var separators = new[] { '\r', '\n' };
        var first = start == 0 ? 0 : text.LastIndexOfAny(separators, start - 1) + 1;
        var lastSearch = end > start && (text[end - 1] == '\n' || text[end - 1] == '\r') ? end - 1 : end;
        if (lastSearch < text.Length && lastSearch > start && text[lastSearch] == '\n' && text[lastSearch - 1] == '\r') lastSearch--;
        var next = text.IndexOfAny(separators, lastSearch);
        var last = next < 0 ? text.Length : next;
        var lines = System.Text.RegularExpressions.Regex.Split(text[first..last], "(\\r\\n|\\r|\\n)");
        var replacement = string.Concat(lines.Select((line, index) => index % 2 == 1 ? line
            : (numbered ? $"{index / 2 + 1}. " : prefix) + line));
        _editor.Select(first, last - first);
        _editor.SelectedText = replacement;
        _editor.Select(first, replacement.Length);
        _editor.Focus(FocusState.Programmatic);
    }

    private void InsertLink()
    {
        var start = _editor.SelectionStart;
        var selected = _editor.SelectedText;
        var label = string.IsNullOrEmpty(selected) ? "link text" : selected;
        _editor.SelectedText = $"[{label}](https://)";
        _editor.Select(start + label.Length + 3, 8);
        _editor.Focus(FocusState.Programmatic);
    }

    private static bool KeyIsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private readonly Func<bool> _composing;

    // Enter on a list or quote line continues it (or ends it when the item is empty), as in other Markdown
    // editors. Enter with Ctrl, Shift or Alt, a selection, or on any other line is left alone.
    private void OnEditorPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_composing()) return;

        if (e.Key == VirtualKey.Enter && _editor.SelectionLength == 0
            && KeyIsDown(VirtualKey.Control) && !KeyIsDown(VirtualKey.Shift) && !KeyIsDown(VirtualKey.Menu))
        {
            // Handled only when something was ticked or opened, so Ctrl+Enter on a plain line still marks the task done.
            if (ActAtCaret())
            {
                e.Handled = true;
            }

            return;
        }

        if (e.Key != VirtualKey.Enter || _editor.SelectionLength != 0
            || KeyIsDown(VirtualKey.Control) || KeyIsDown(VirtualKey.Shift) || KeyIsDown(VirtualKey.Menu))
        {
            return;
        }

        if (ListContinuation.OnEnter(_editor.Text, _editor.SelectionStart) is not { } edit)
        {
            return;
        }

        e.Handled = true;
        // Through the selection, so the TextBox keeps it as one undoable edit and raises TextChanged as usual.
        _editor.Select(edit.Start, edit.Length);
        _editor.SelectedText = edit.Replacement;
        _editor.Select(edit.Start + edit.Replacement.Length, 0);
    }

    // Opens the link under the caret, else flips the checklist box on its line. False when neither applies.
    private bool ActAtCaret()
    {
        var text = _editor.Text;
        var caret = _editor.SelectionStart;
        if (ChecklistText.LinkAt(text, caret) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _ = Launcher.LaunchUriAsync(uri);
            return true;
        }

        if (ChecklistText.BoxIndexAt(text, caret) is not { } box)
        {
            return false;
        }

        var ticked = text[box] == ' ';
        // Through the selection: one undoable edit that raises TextChanged (autosave).
        _editor.Select(box, 1);
        _editor.SelectedText = ticked ? "x" : " ";
        _editor.Select(caret, 0);
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(_editor)?.RaiseNotificationEvent(
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent,
            ticked ? "Checked" : "Unchecked", "notes-checklist");
        return true;
    }

    private void OnEditorPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(_editor).Properties.PointerUpdateKind != Microsoft.UI.Input.PointerUpdateKind.LeftButtonReleased
            || !KeyIsDown(VirtualKey.Control))
        {
            return;
        }

        // The TextBox has moved the caret by now; act once it has settled.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_editor.SelectionLength == 0)
            {
                ActAtCaret();
            }
        });
    }

    // Redraw and tell the host (which autosaves) here instead of waiting for TextChanged.
    private void ToggleChecklistLine(int line)
    {
        if (ChecklistText.Toggle(_editor.Text, line) is not { } updated)
        {
            return;
        }

        _suppressEvents = true;
        _editor.Text = updated;
        _suppressEvents = false;
        RefreshPreview();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    // Typing rebuilds the preview at most every 250 ms; focus-out and toggles refresh at once.
    private void SchedulePreview()
    {
        if (AppPreferences.NotesPreviewWhileEditing && _editor.FocusState != FocusState.Unfocused)
        {
            _previewTimer.Stop();
            _previewTimer.Start();
        }
        else RefreshPreview();
    }

    private void SetPreviewWhileEditing(bool on)
    {
        AppPreferences.NotesPreviewWhileEditing = on;
        _previewToggle.IsChecked = on;
        _previewMenuItem.IsChecked = on;
        if (!on && _editor.FocusState != FocusState.Unfocused) _previewChrome.Visibility = Visibility.Collapsed;
        else RefreshPreview();
    }

    internal void SetPreviewWhileEditingForTest(bool on) => SetPreviewWhileEditing(on);

    private void RefreshPreview()
    {
        _previewTimer?.Stop();
        if (string.IsNullOrWhiteSpace(_editor.Text))
        {
            _previewHost.Children.Clear();
            _previewChrome.Visibility = Visibility.Collapsed;
        }
        else
        {
            MarkdownPreview.Populate(_previewHost, _editor.Text, ToggleChecklistLine);
            // While the editor has focus the preview shows only when "Preview while editing" is on
            if (_editor.FocusState == FocusState.Unfocused || AppPreferences.NotesPreviewWhileEditing)
                _previewChrome.Visibility = Visibility.Visible;
        }
    }
}
