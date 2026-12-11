using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
namespace OpenBoard_Win.Design;

internal static class DialogChrome
{
    internal const string SurfaceTag = "ob-dialog-surface";
    internal const string PanelTag = "ob-dialog-panel";

    // Dialogs are constructed before ShowAsync sets DialogTheme. Resolve from the
    // live shell first so fields, labels, and affordances are born in the right theme.
    private static ElementTheme Theme =>
        App.MainWindowInstance is MainWindow shell
            ? shell.CurrentPageChromeTheme
            : ShellDialogs.DialogTheme;

    internal const string BorderlessTag = "ob-borderless";

    internal static void StyleField(TextBox box) => StyleField(box, Theme);

    internal static void StyleField(TextBox box, ElementTheme theme)
    {
        ApplyControlTheme(box, theme);
        if (Application.Current.Resources.TryGetValue("OpenBoardFieldStyle", out var style)
            && !ReferenceEquals(box.Style, style)) // re-assigning a style re-templates the box and drops focus (ShellDialogs re-applies in Opened)
        {
            box.Style = (Style)style;
        }

        box.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
        box.PlaceholderForeground = ObTheme.Brush(ObTheme.MutedText(theme));
        box.Background = ObTheme.Brush(ObTheme.DialogFieldFill(theme));
        box.BorderBrush = ObTheme.Brush(ObTheme.FieldBorder(theme)); // >= 3:1 at rest (WCAG 1.4.11); the fill alone is not enough
        box.Resources["TextControlBackground"] = box.Background;
        box.Resources["TextControlBackgroundPointerOver"] = box.Background; // fields keep their fill on hover
        box.Resources["TextControlBackgroundFocused"] = box.Background;
        box.Resources["TextControlBorderBrush"] = box.BorderBrush;
        box.Resources["TextControlBorderBrushPointerOver"] = box.BorderBrush;
        box.Resources["TextControlBorderBrushFocused"] = RingBrush(theme); // the one focus indicator: accent ring token, 2px all round
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(2);
        box.Resources["TextControlForeground"] = box.Foreground;
        box.Resources["TextControlPlaceholderForeground"] = box.PlaceholderForeground;
        if (box.Tag as string == BorderlessTag)
        {
            var none = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            box.Background = none;
            box.BorderBrush = none;
            box.BorderThickness = new Thickness(0);
            foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver" })
            {
                box.Resources[key] = none;
            }
        }
    }

    /// <summary>The focus ring brush the theme resolves to (ObFocusRingBrush), so fields focus like every other control.</summary>
    private static Brush RingBrush(ElementTheme theme) =>
        FocusRing.RingBrush(theme) ?? ObTheme.Brush(ObTheme.PageText(theme));

    internal static void StyleCombo(ComboBox box) => StyleCombo(box, Theme);

    internal static void StyleCombo(ComboBox box, ElementTheme theme)
    {
        ApplyControlTheme(box, theme);
        if (Application.Current.Resources.TryGetValue("OpenBoardFieldComboStyle", out var style))
        {
            if (!ReferenceEquals(box.Style, style)) box.Style = (Style)style; // re-templating drops focus (see StyleField)
            box.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        box.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
        box.Background = ObTheme.Brush(ObTheme.DialogFieldFill(theme));
        box.BorderBrush = ObTheme.Brush(ObTheme.FieldBorder(theme));
        // Hover/pressed use the shared fill over the field; the border never changes and WinUI's accent underline is
        // switched off in every state, so the system focus ring (FocusVisualMargin -4) is the only focus indicator.
        box.Resources["ComboBoxBackground"] = box.Background;
        box.Resources["ComboBoxBackgroundPointerOver"] = ObTheme.Brush(ObTheme.FieldFillHover(theme));
        box.Resources["ComboBoxBackgroundPressed"] = ObTheme.Brush(ObTheme.FieldFillPressed(theme));
        box.Resources["ComboBoxBackgroundFocused"] = box.Background;
        box.Resources["ComboBoxBackgroundFocusedPressed"] = ObTheme.Brush(ObTheme.FieldFillPressed(theme));
        foreach (var key in new[] { "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "ComboBoxBorderBrushFocused", "ComboBoxBorderBrushFocusedPressed" })
        {
            box.Resources[key] = box.BorderBrush;
        }
        box.Resources["ComboBoxForeground"] = box.Foreground;
        var glyph = ObTheme.Brush(ObTheme.PageText(theme));
        box.Resources["ComboBoxDropDownGlyphForeground"] = glyph;
        box.Resources["ComboBoxDropDownGlyphForegroundPointerOver"] = glyph;
        box.Resources["ComboBoxDropDownGlyphForegroundPressed"] = glyph;
        box.Resources["ComboBoxDropDownGlyphForegroundDisabled"] = glyph;
    }

    private static void ApplyControlTheme(Control control, ElementTheme theme)
    {
        if (control.RequestedTheme != theme) control.RequestedTheme = theme; // same-value re-set can re-template and drop focus
    }

    /// <summary>Replaces WinUI Header (poor contrast on mixed themes) with an explicit label.</summary>
    internal static UIElement EnsureLabeled(UIElement element) => EnsureLabeled(element, Theme);

    internal static UIElement EnsureLabeled(UIElement element, ElementTheme theme)
    {
        if (element is TextBox textBox && textBox.Header is not null)
        {
            var label = textBox.Header.ToString() ?? string.Empty;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(textBox, label); // the visible label moves out of the control
            textBox.Header = null;
            StyleField(textBox, theme);
            return new StackPanel { Spacing = 4, Children = { Section(label, theme), textBox } };
        }

        if (element is ComboBox comboBox && comboBox.Header is not null)
        {
            var label = comboBox.Header.ToString() ?? string.Empty;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(comboBox, label); // the visible label moves out of the control
            comboBox.Header = null;
            StyleCombo(comboBox, theme);
            return new StackPanel { Spacing = 4, Children = { Section(label, theme), comboBox } };
        }

        if (element is Slider slider && slider.Header is not null)
        {
            var label = slider.Header.ToString() ?? string.Empty;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label); // the visible label moves out of the control
            slider.Header = null;
            return new StackPanel { Spacing = 4, Children = { Section(label, theme), slider } };
        }

        if (element is ToggleSwitch toggle && toggle.Header is not null)
        {
            var label = toggle.Header.ToString() ?? string.Empty;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, label); // the visible label moves out of the control
            toggle.Header = null;
            return new StackPanel { Spacing = 4, Children = { Section(label, theme), toggle } };
        }

        return element;
    }

    internal static void ApplyThemeToTree(DependencyObject? root, ElementTheme theme)
    {
        if (root is null)
        {
            return;
        }

        if (root is TextBlock textBlock)
        {
            if (FindAncestor<ButtonBase>(textBlock) is not null) return;
            if (textBlock.FontWeight == Microsoft.UI.Text.FontWeights.SemiBold && textBlock.FontSize >= 13)
            {
                textBlock.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
            }
            else if (textBlock.FontFamily?.Source.Contains("Cascadia", StringComparison.OrdinalIgnoreCase) == true)
            {
                textBlock.Foreground = ObTheme.Brush(ObTheme.MutedText(theme));
            }
            else if (textBlock.FontSize <= 14)
            {
                textBlock.Foreground = ObTheme.Brush(ObTheme.MutedText(theme));
            }
        }
        else if (root is TextBox textBox)
        {
            StyleField(textBox, theme);
        }
        else if (root is ComboBox comboBox)
        {
            StyleCombo(comboBox, theme);
            var itemForeground = ObTheme.Brush(ObTheme.PageText(theme));
            foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
            {
                ApplyControlTheme(item, theme);
                item.Foreground = itemForeground;
            }
        }
        else if (root is Border border)
        {
            ApplyBorderTheme(border, theme);
        }
        else if (root is ScrollViewer scrollViewer)
        {
            scrollViewer.Background = Transparent;
            scrollViewer.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        else if (root is StackPanel stack)
        {
            stack.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        else if (root is CheckBox checkBox)
        {
            ApplyControlTheme(checkBox, theme);
            checkBox.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
        }
        else if (root is ComboBoxItem comboBoxItem)
        {
            ApplyControlTheme(comboBoxItem, theme);
            comboBoxItem.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
        }
        else if (root is ListView listView)
        {
            ApplyControlTheme(listView, theme);
            listView.BorderBrush = ObTheme.Brush(ObTheme.Divider(theme));
            listView.Background = ObTheme.Brush(ObTheme.DialogFieldFill(theme));
            listView.Foreground = ObTheme.Brush(ObTheme.PageText(theme));
        }
        else if (root is Control control)
        {
            ApplyControlTheme(control, theme);
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            ApplyThemeToTree(VisualTreeHelper.GetChild(root, i), theme);
        }
    }

    private static void ApplyBorderTheme(Border border, ElementTheme theme)
    {
        if (border.Tag as string == SurfaceTag)
        {
            border.Background = ObTheme.Brush(ObTheme.DialogSurface(theme));
            border.BorderThickness = new Thickness(0);
            return;
        }

        if (border.Tag as string == PanelTag)
        {
            border.Background = ObTheme.Brush(ObTheme.DialogSurface(theme));
            border.BorderBrush = ObTheme.Brush(ObTheme.Divider(theme));
        }
    }

    internal static TextBlock Section(string text) => Section(text, Theme);

    internal static TextBlock Section(string text, ElementTheme theme) =>
        new()
        {
            Text = text,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = ObTheme.Brush(ObTheme.PageText(theme)),
        };

    internal static TextBlock Hint(string text) => Hint(text, Theme);

    /// <summary>An empty polite status line. WinUI announces nothing unless the peer raises LiveRegionChanged after the text changes.</summary>
    internal static TextBlock LiveHint()
    {
        var t = Hint(string.Empty);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(t, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        t.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            if (t.Text.Length == 0) return;
            (Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(t)
                ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(t))
                .RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
        });
        return t;
    }

    internal static TextBlock Hint(string text, ElementTheme theme) =>
        new()
        {
            Text = text,
            TextWrapping = TextWrapping.WrapWholeWords,
            FontSize = 14,
            Foreground = ObTheme.Brush(ObTheme.MutedText(theme)),
        };

    internal static TextBlock Mono(string text) => Mono(text, Theme);

    internal static TextBlock Mono(string text, ElementTheme theme) =>
        new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono"),
            FontSize = 13,
            Foreground = ObTheme.Brush(ObTheme.MutedText(theme)),
        };

    internal static Border Panel(UIElement child) => Panel(child, Theme);

    internal static Border Panel(UIElement child, ElementTheme theme)
    {
        var border = new Border
        {
            Tag = PanelTag,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = child,
        };
        ApplyBorderTheme(border, theme);
        return border;
    }

    private static readonly SolidColorBrush Transparent = new(Microsoft.UI.Colors.Transparent);

    /// <summary>Standard dialog body: scrollable content on the shell surface (set in <see cref="WrapDialogBody"/>).</summary>
    internal static ScrollViewer Scroll(UIElement content, double maxHeight = 480) =>
        new()
        {
            MaxHeight = maxHeight,
            Padding = new Thickness(4, 4, 12, 4), // 4px so the control focus ring (-4) is not clipped by the viewport
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };

    internal static Border WrapDialogBody(UIElement body, ElementTheme theme, string title, ContentDialog dialog)
    {
        var header = new Grid
        {
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 48, 0),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ObTheme.Brush(ObTheme.PageText(theme)),
        };
        Grid.SetColumn(titleText, 0);
        header.Children.Add(titleText);

        var close = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Content = new FontIcon
            {
                Glyph = "\ue6d3",
                FontFamily = ProjectGlyph.FontFamilyResource,
                FontSize = 12,
                Foreground = ObTheme.Brush(ObTheme.PageText(theme)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Style = (Style)Application.Current.Resources["ObButtonChrome"],
            Foreground = ObTheme.Brush(ObTheme.PageText(theme)),
            Background = ObTheme.Brush(ObTheme.DialogSurface(theme)),
            BorderBrush = ObTheme.Brush(ObTheme.Divider(theme)),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(close, "Close");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close dialog");
        close.Click += (_, _) => dialog.Hide();
        if (string.IsNullOrEmpty(title))
        {
            // Untitled dialogs (the palette) start at their content; Esc and the footer button close them.
            header.Visibility = Visibility.Collapsed;
            close.Visibility = Visibility.Collapsed;
        }

        var content = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetRow(header, 0);
        if (body is FrameworkElement bodyElement)
        {
            Grid.SetRow(bodyElement, 1);
        }
        content.Children.Add(header);
        Grid.SetRow(close, 0);
        close.Margin = new Thickness(0, 0, 8, 8);
        Canvas.SetZIndex(close, 10);
        content.Children.Add(close);
        content.Children.Add(body);

        var drag = new TranslateTransform();
        dialog.RenderTransform = drag;
        var dragging = false;
        var pointerId = 0u;
        Point start = default;
        double originX = 0;
        double originY = 0;
        UIElement? dragRoot = null;
        header.PointerPressed += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source
                && FindAncestor<Button>(source) is not null)
            {
                return;
            }

            dragRoot = dialog.XamlRoot?.Content as UIElement;
            var point = args.GetCurrentPoint(dragRoot ?? header);
            pointerId = point.PointerId;
            start = point.Position;
            originX = drag.X;
            originY = drag.Y;
            dragging = header.CapturePointer(args.Pointer);
            args.Handled = dragging;
        };
        header.PointerMoved += (_, args) =>
        {
            if (!dragging || args.Pointer.PointerId != pointerId)
            {
                return;
            }

            var point = args.GetCurrentPoint(dragRoot ?? header).Position;
            var x = originX + point.X - start.X;
            var y = originY + point.Y - start.Y;
            if (dragRoot is FrameworkElement root && root.ActualWidth > 0 && root.ActualHeight > 0)
            {
                var current = header.TransformToVisual(root).TransformPoint(new Point(0, 0));
                var baseX = current.X - drag.X;
                var baseY = current.Y - drag.Y;
                x = Math.Clamp(x, 48 - header.ActualWidth - baseX, root.ActualWidth - 48 - baseX);
                y = Math.Clamp(y, -baseY, Math.Max(-baseY, root.ActualHeight - 32 - baseY));
            }
            drag.X = x;
            drag.Y = y;
        };
        header.PointerReleased += (_, args) =>
        {
            if (dragging && args.Pointer.PointerId == pointerId)
            {
                dragging = false;
                header.ReleasePointerCapture(args.Pointer);
            }
        };
        header.PointerCanceled += (_, args) =>
        {
            if (dragging && args.Pointer.PointerId == pointerId)
            {
                dragging = false;
                header.ReleasePointerCapture(args.Pointer);
            }
        };

        var border = new Border
        {
            Tag = SurfaceTag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = ObTheme.Brush(ObTheme.DialogSurface(theme)),
            Padding = new Thickness(4, 0, 4, 0),
            Child = content,
        };
        ApplyBorderTheme(border, theme);
        return border;
    }

    private static T? FindAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match)
            {
                return match;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    internal static ContentDialog Confirm(
        string title,
        string message,
        string primaryButton,
        bool destructive = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            PrimaryButtonText = primaryButton,
            CloseButtonText = "Cancel",
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            Content = Hint(message),
        };
        return dialog;
    }

    internal static ContentDialog Alert(string title, string message) =>
        new()
        {
            Title = title,
            Content = Hint(message),
            CloseButtonText = "OK",
        };

    /// <summary>Template chrome only — never walk the content tree (that blanked modals).</summary>
    internal static void PaintContentDialogShell(ContentDialog dialog, ElementTheme theme)
    {
        var surface = ObTheme.Brush(ObTheme.DialogSurface(theme));
        dialog.Background = surface;
        SetButtonFocusMargin(dialog);
    }

    // Dialog footer buttons come from the ContentDialog template, so the implicit Button style never reaches them: CONTROLS tier ring (-4).
    private static void SetButtonFocusMargin(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is Button { Name: "PrimaryButton" or "SecondaryButton" or "CloseButton" } button) button.FocusVisualMargin = new Thickness(-4);
            else SetButtonFocusMargin(child);
        }
    }
}
