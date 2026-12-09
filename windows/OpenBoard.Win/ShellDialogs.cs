using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard_Win.Design;
using Windows.UI;

namespace OpenBoard_Win;

/// <summary>One modal at a time, like macOS <c>AppModel.opened</c>.</summary>
internal static class ShellDialogs
{
    private static ContentDialog? _open;
    private static object? _savedTopOverlay;
    private static object? _savedSeparator;
    private static bool _chromeResourcesSaved;

    /// <summary>Typography inside modals follows this, not the live board preview.</summary>
    internal static ElementTheme DialogTheme { get; private set; } = ElementTheme.Light;

    public static bool IsDialogOpen => _open is not null;
    internal static ContentDialog? OpenDialog => _open;

    internal static void SetDialogTheme(ElementTheme theme) => DialogTheme = theme;

    internal static void RefreshOpenDialog()
    {
        if (_open is null || App.MainWindowInstance is not MainWindow shell)
        {
            return;
        }

        ApplyDialogChrome(_open, shell.CurrentPageChromeTheme, rethemeContent: true);
    }

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (_open is not null && !ReferenceEquals(_open, dialog))
        {
            try
            {
                _open.Hide();
            }
            catch
            {
                // Prior dialog may already be closing.
            }
        }

        EnsureDialogStyle(dialog);
        EnsureDialogContentHost(dialog);
        ApplyDialogChrome(dialog, ResolveTheme(dialog), rethemeContent: true);

        dialog.Opened += OnDialogOpened;
        _open = dialog;
        dialog.Closed += (_, _) =>
        {
            dialog.Opened -= OnDialogOpened;
            if (ReferenceEquals(_open, dialog))
            {
                _open = null;
            }

            if (App.MainWindowInstance is MainWindow shell)
            {
                SetDialogTheme(shell.CurrentPageChromeTheme);
            }

            if (_open is null)
            {
                RestoreDialogChromeResources();
            }
        };

        var board = (App.MainWindowInstance as MainWindow)?.ActiveBoardPage;
        var origin = board?.FocusOrigin();
        var result = await dialog.ShowAsync();
        // Low priority so the dialog's own focus return has run; it fails if the board was rebuilt meanwhile.
        if (board is not null && origin is { } o)
            board.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!IsDialogOpen) board.ReturnFocusIfLost(o);
            });
        return result;
    }

    internal const string WideDialogTag = "ob-dialog-wide";

    private static void OnDialogOpened(object sender, object e)
    {
        if (sender is not ContentDialog dialog || App.MainWindowInstance is not MainWindow shell)
        {
            return;
        }

        // Re-assert the common wrapper after WinUI has materialized the dialog template.
        // This keeps dialogs created with plain text content on the same Windows chrome path.
        EnsureDialogContentHost(dialog);
        ApplyDialogChrome(dialog, shell.CurrentPageChromeTheme, rethemeContent: true);
        DialogChrome.PaintContentDialogShell(dialog, shell.CurrentPageChromeTheme);
    }

    private static ElementTheme ResolveTheme(ContentDialog dialog)
    {
        if (App.MainWindowInstance is MainWindow shell)
        {
            return shell.CurrentPageChromeTheme;
        }

        return dialog.RequestedTheme is ElementTheme.Dark or ElementTheme.Light
            ? dialog.RequestedTheme
            : ElementTheme.Light;
    }

    private static void EnsureDialogStyle(ContentDialog dialog)
    {
        if (dialog.Style is not null)
        {
            return;
        }

        if (Application.Current.Resources.TryGetValue("DefaultContentDialogStyle", out var style)
            && style is Style defaultStyle)
        {
            dialog.Style = defaultStyle;
        }
    }

    /// <summary>Wrap raw content once so WinUI's template always has a real child to measure.</summary>
    private static void EnsureDialogContentHost(ContentDialog dialog)
    {
        if (dialog.Content is Border { Tag: DialogChrome.SurfaceTag })
        {
            return;
        }

        UIElement body;
        if (dialog.Content is UIElement content)
        {
            body = content;
        }
        else
        {
            body = DialogChrome.Hint(dialog.Content?.ToString() ?? string.Empty);
        }

        var theme = ResolveTheme(dialog);
        var title = dialog.Title?.ToString() ?? string.Empty;
        dialog.Title = null;
        dialog.Content = DialogChrome.WrapDialogBody(body, theme, title, dialog);
    }

    private static void ApplyDialogChrome(ContentDialog dialog, ElementTheme theme, bool rethemeContent)
    {
        var desiredWidth = dialog.Tag as string == WideDialogTag ? WideDialogMinWidth() : DialogMinWidth();
        var availableWidth = dialog.XamlRoot?.Size.Width ?? double.PositiveInfinity;
        var width = Math.Min(desiredWidth, Math.Max(320, availableWidth - 32));
        dialog.MinWidth = width;
        dialog.MaxWidth = width;
        dialog.RequestedTheme = theme;
        SetDialogTheme(theme);

        var surface = ObTheme.Brush(ObTheme.DialogSurface(theme));
        dialog.Background = surface;
        PatchDialogChromeResources(surface);

        if (dialog.Content is Border { Tag: DialogChrome.SurfaceTag } host)
        {
            host.Background = surface;
            host.Width = Math.Max(0, width - 96);
        }

        if (rethemeContent && dialog.Content is DependencyObject root)
        {
            DialogChrome.ApplyThemeToTree(root, theme);
        }
    }

    private static void PatchDialogChromeResources(Brush surface)
    {
        var resources = Application.Current.Resources;
        if (!_chromeResourcesSaved)
        {
            _savedTopOverlay = resources.TryGetValue("ContentDialogTopOverlay", out var top) ? top : null;
            _savedSeparator = resources.TryGetValue("ContentDialogSeparatorBorderBrush", out var sep) ? sep : null;
            _chromeResourcesSaved = true;
        }

        resources["ContentDialogTopOverlay"] = surface;
        resources["ContentDialogSeparatorBorderBrush"] = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    }

    private static void RestoreDialogChromeResources()
    {
        if (!_chromeResourcesSaved)
        {
            return;
        }

        var resources = Application.Current.Resources;
        if (_savedTopOverlay is not null)
        {
            resources["ContentDialogTopOverlay"] = _savedTopOverlay;
        }

        if (_savedSeparator is not null)
        {
            resources["ContentDialogSeparatorBorderBrush"] = _savedSeparator;
        }

        _chromeResourcesSaved = false;
        _savedTopOverlay = null;
        _savedSeparator = null;
    }

    internal static double WideDialogMinWidth()
    {
        if (Application.Current.Resources.TryGetValue("ObDialogWideMinWidth", out var value) && value is double w)
        {
            return w;
        }

        return 600;
    }

    internal static double DialogMinWidth()
    {
        if (Application.Current.Resources.TryGetValue("ObDialogMinWidth", out var value) && value is double width)
        {
            return width;
        }

        return 520;
    }
}
