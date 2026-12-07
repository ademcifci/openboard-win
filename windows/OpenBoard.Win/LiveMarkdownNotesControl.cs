using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Windows.System;

namespace OpenBoard_Win;

/// <summary>Split notes editor with live Markdown preview (WinUI-native, no AppKit port).</summary>
public sealed class LiveMarkdownNotesControl : UserControl
{
    private readonly TextBox _editor;
    private readonly StackPanel _previewHost;
    private readonly Border _previewChrome;
    private readonly ScrollViewer _toolbar;
    private readonly Grid _toolbarHost;
    private bool _suppressEvents;
    private bool _toolbarOnFocus;
    private bool _focusWithin;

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
        AddTool(tools, "H1", "Heading 1", () => PrefixLines("# "));
        AddTool(tools, "H2", "Heading 2", () => PrefixLines("## "));
        AddTool(tools, "B", "Bold (Ctrl+B)", () => WrapSelection("**", "**"));
        AddTool(tools, "I", "Italic (Ctrl+I)", () => WrapSelection("*", "*"));
        AddTool(tools, "• List", "Bulleted list", () => PrefixLines("- "));
        AddTool(tools, "1. List", "Numbered list", () => PrefixLines("1. ", numbered: true));
        AddTool(tools, "☐ List", "Checklist", () => PrefixLines("- [ ] "));
        AddTool(tools, "Quote", "Quote", () => PrefixLines("> "));
        AddTool(tools, "Code", "Inline code", () => WrapSelection("`", "`"));
        AddTool(tools, "Link", "Link", InsertLink);
        // Roving tabindex: toolbar is one Tab stop, arrows move between buttons
        foreach (var child in tools.Children.OfType<Button>())
            child.IsTabStop = false;
        if (tools.Children.OfType<Button>().FirstOrDefault() is { } first)
            first.IsTabStop = true;
        tools.PreviewKeyDown += OnToolbarKeyDown;
        AutomationProperties.SetName(tools, "Notes formatting");
        _toolbar = new ScrollViewer
        {
            Name = "MarkdownToolbarScroll",
            Content = tools,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        var more = new Button
        {
            Name = "MarkdownToolbarMore",
            Content = "More ›",
            Padding = new Thickness(9, 0, 9, 0),
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(4, 0, 0, 0),
            IsTabStop = false,
        };
        AutomationProperties.SetName(more, "More formatting options");
        ToolTipService.SetToolTip(more, "More formatting options");
        void UpdateMore()
        {
            var visibility = _toolbar.ScrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (more.Visibility != visibility) more.Visibility = visibility;
            var label = _toolbar.HorizontalOffset >= _toolbar.ScrollableWidth - 1 ? "‹ Start" : "More ›";
            if (!Equals(more.Content, label)) more.Content = label;
        }
        more.Click += (_, _) => _toolbar.ChangeView(
            _toolbar.HorizontalOffset >= _toolbar.ScrollableWidth - 1 ? 0 : _toolbar.ScrollableWidth, null, null);
        _toolbar.SizeChanged += (_, _) => UpdateMore();
        _toolbar.ViewChanged += (_, _) => UpdateMore();
        _toolbar.LayoutUpdated += (_, _) => UpdateMore();
        _toolbarHost = new Grid { Margin = new Thickness(0, 0, 0, 6), ColumnDefinitions =
            { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        _toolbarHost.Children.Add(_toolbar);
        Grid.SetColumn(more, 1);
        _toolbarHost.Children.Add(more);
        _editor.SizeChanged += (_, _) =>
        {
            if (_editor.ActualWidth > 0) _toolbarHost.Width = _editor.ActualWidth;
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

            RefreshPreview();
            TextChanged?.Invoke(this, EventArgs.Empty);
        };
        var bold = new KeyboardAccelerator { Key = VirtualKey.B, Modifiers = VirtualKeyModifiers.Control };
        bold.Invoked += (_, args) => { WrapSelection("**", "**"); args.Handled = true; };
        var italic = new KeyboardAccelerator { Key = VirtualKey.I, Modifiers = VirtualKeyModifiers.Control };
        italic.Invoked += (_, args) => { WrapSelection("*", "*"); args.Handled = true; };
        _editor.KeyboardAccelerators.Add(bold);
        _editor.KeyboardAccelerators.Add(italic);
        _editor.PreviewKeyDown += OnEditorPreviewKeyDown;
        GotFocus += (_, _) => SetFocusWithin(true);
        LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (XamlRoot is null || !IsInside(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
            {
                SetFocusWithin(false);
            }
        });
        _editor.GotFocus += (_, _) => _previewChrome.Visibility = Visibility.Collapsed;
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

    private void UpdateToolbar() =>
        _toolbarHost.Visibility = _toolbarOnFocus && !_focusWithin ? Visibility.Collapsed : Visibility.Visible;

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
        var buttons = panel.Children.OfType<Button>().ToList();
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
        e.Handled = true;
    }

    private static void AddTool(StackPanel toolbar, string label, string description, Action action)
    {
        var button = new Button
        {
            Content = label,
            MinWidth = 36,
            Padding = new Thickness(9, 0, 9, 0),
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

    // Enter on a list or quote line continues it (or ends it when the item is empty), as in other Markdown
    // editors. Enter with Ctrl, Shift or Alt, a selection, or on any other line is left alone.
    private void OnEditorPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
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

    private void RefreshPreview()
    {
        if (string.IsNullOrWhiteSpace(_editor.Text))
        {
            _previewHost.Children.Clear();
            _previewChrome.Visibility = Visibility.Collapsed;
        }
        else
        {
            MarkdownPreview.Populate(_previewHost, _editor.Text, ToggleChecklistLine);
            // Show preview only when editor is unfocused
            if (_editor.FocusState == FocusState.Unfocused)
                _previewChrome.Visibility = Visibility.Visible;
        }
    }
}
