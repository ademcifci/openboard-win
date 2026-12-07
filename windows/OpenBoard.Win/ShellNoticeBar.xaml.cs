using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace OpenBoard_Win;

/// <summary>
/// The shell's notice (an error, or a confirmation like "Export saved"), shown in the title bar's empty middle.
/// It has the members of an InfoBar that the shell uses, so callers just set them.
/// </summary>
public sealed partial class ShellNoticeBar : UserControl
{
    private string _title = string.Empty;
    private string _message = string.Empty;
    private InfoBarSeverity _severity = InfoBarSeverity.Success;

    public ShellNoticeBar()
    {
        InitializeComponent();
        Refresh();
    }

    public string Title
    {
        get => _title;
        set { _title = value; Refresh(); }
    }

    public string Message
    {
        get => _message;
        set { _message = value; Refresh(); }
    }

    public InfoBarSeverity Severity
    {
        get => _severity;
        set { _severity = value; Refresh(); }
    }

    public bool IsClosable
    {
        get => CloseButton.Visibility == Visibility.Visible;
        set => CloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsOpen
    {
        get => Root.Visibility == Visibility.Visible;
        set
        {
            if (IsOpen == value)
            {
                return;
            }

            Root.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after the notice opens or closes (the title bar re-measures its clickable regions).</summary>
    public event EventHandler? OpenChanged;

    /// <summary>The close button, so the self-test can check it is clickable and not part of the drag area.</summary>
    internal Button Close => CloseButton;

    private void Refresh()
    {
        var error = _severity == InfoBarSeverity.Error;
        Root.Background = (Brush)Resources[error ? "ErrorBackground" : "SuccessBackground"];
        Icon.Foreground = (Brush)Resources[error ? "ErrorIcon" : "SuccessIcon"];
        Icon.Glyph = error ? "" : ""; // error badge, completed check
        Line.Inlines.Clear();
        Line.Inlines.Add(new Run { Text = _title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (_message.Length > 0)
        {
            Line.Inlines.Add(new Run { Text = "  " + _message });
        }

        // One line is all the title bar has room for; the tooltip carries the whole text.
        ToolTipService.SetToolTip(Root, _message.Length > 0 ? $"{_title}\n{_message}" : _title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, $"{_title}. {_message}");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => IsOpen = false;
}
