using System.Globalization;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>Name, icon, version, release date, this port's repository and a credit to the original app.</summary>
public sealed class AboutDialog : ContentDialog
{
    public const string RepoUrl = "https://github.com/ademcifci/openboard-win";
    public const string UpstreamUrl = "https://github.com/igorsyrbu/openboard";

    public AboutDialog()
    {
        Title = "About OpenBoard for Windows";
        CloseButtonText = "Close";
        DefaultButton = ContentDialogButton.Close;

        var assembly = typeof(AboutDialog).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var released = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "ReleaseDate")?.Value;

        var icon = new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/Square150x150Logo.scale-200.png")),
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);

        var versionText = new TextBlock { Text = AboutText.Version(version), IsTextSelectionEnabled = true, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                icon,
                versionText,
                DialogChrome.Hint(AboutText.Released(released, CultureInfo.CurrentCulture)),
                Link(RepoUrl),
                DialogChrome.Hint("OpenBoard was created by Igor Syrbu. This is an unofficial Windows port, not made or endorsed by him."),
                Link(UpstreamUrl),
            },
        };

        Content = DialogChrome.Scroll(body, 410);
    }

    // The visible address is the link's name, so a screen reader says where it goes.
    private static HyperlinkButton Link(string url) => new()
    {
        Content = url.Replace("https://", ""),
        NavigateUri = new Uri(url),
        Padding = new Thickness(0),
    };
}
