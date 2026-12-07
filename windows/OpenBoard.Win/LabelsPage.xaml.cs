using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class LabelsPage : Page
{
    private static readonly string[] LabelColors = ["gray", "pink", "indigo", "blue", "green", "orange", "red"];

    private ProjectNavigationArgs? _args;
    private bool _pageLoaded;

    public LabelsPage()
    {
        InitializeComponent();
        PageScroll.SizeChanged += PageLayout.FitContent;
        Loaded += OnLoaded;
        Unloaded += (_, _) => { if (App.MainWindowInstance is MainWindow shell) shell.Session.StoreWritten -= OnStoreWritten; };
    }

    private async void OnStoreWritten() => await ReloadOnNavigateAsync();

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _args = e.Parameter as ProjectNavigationArgs;
        if (_pageLoaded && _args is not null)
        {
            _ = ReloadOnNavigateAsync();
        }
    }

    private async Task ReloadOnNavigateAsync()
    {
        if (_args is null) return;
        try
        {
            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_args!.StorePath, _args.Project.Id));
            BindLabels(context);
        }
        catch (Exception error)
        {
            LabelsStatus.Text = error.Message;
        }
    }

    private string _newLabelColor = "pink";

    private static FontIcon Swatch(string color, double size) => new()
    {
        Glyph = "●",
        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI"),
        FontSize = size,
        Foreground = ObTheme.Brush(ProjectTheme.TokenColor(color)),
    };

    private void SelectColor(string color)
    {
        _newLabelColor = color;
        NewLabelColorButton.Content = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 16, Height = 16, Fill = ObTheme.Brush(ProjectTheme.TokenColor(color)) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NewLabelColorButton, $"Label colour: {color}");
        ToolTipService.SetToolTip(NewLabelColorButton, $"Label colour: {color}");
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_args is null)
        {
            return;
        }

        if (NewLabelColorButton.Flyout is null)
        {
            var menu = new MenuFlyout();
            foreach (var color in LabelColors)
            {
                var item = new MenuFlyoutItem { Text = color, Icon = Swatch(color, 14) };
                item.Click += (_, _) => SelectColor(color);
                menu.Items.Add(item);
            }

            NewLabelColorButton.Flyout = menu;
            SelectColor("pink");
        }

        _pageLoaded = true;
        if (App.MainWindowInstance is MainWindow shell)
        {
            shell.Session.StoreWritten -= OnStoreWritten;
            shell.Session.StoreWritten += OnStoreWritten;
        }

        try
        {
            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_args.StorePath, _args.Project.Id));
            BindLabels(context);
        }
        catch (Exception error)
        {
            LabelList.ItemsSource = null;
            LabelsStatus.Text = error.Message;
        }
    }

    private async void OnCreateLabelClick(object sender, RoutedEventArgs e)
    {
        if (_args is null)
        {
            return;
        }

        var name = NewLabelBox.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        var color = _newLabelColor;
        try
        {
            var context = await Task.Run(() =>
                StoreClient.CreateLabel(_args.StorePath, _args.Project.Id, name, color));
            NewLabelBox.Text = string.Empty;
            BindLabels(context);
            LabelsStatus.Text = string.Empty;
        }
        catch (Exception error)
        {
            LabelsStatus.Text = error.Message;
        }
    }

    private async void OnRenameLabelClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: LabelListRow row })
        {
            return;
        }

        var box = new TextBox { Text = row.Name, Header = "Label name" };
        DialogChrome.StyleField(box);
        var dialog = new ContentDialog
        {
            Title = "Rename label",
            Content = DialogChrome.EnsureLabeled(box),
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot,
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var name = box.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        try
        {
            var context = await Task.Run(() =>
                StoreClient.UpdateLabel(_args.StorePath, _args.Project.Id, row.Id, name, row.Color));
            BindLabels(context);
        }
        catch (Exception error)
        {
            LabelsStatus.Text = error.Message;
        }
    }

    private async void OnDeleteLabelClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete label",
            Content = "Remove this label from the project? Tasks keep their other labels.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            var context = await Task.Run(() =>
                StoreClient.DeleteLabel(_args.StorePath, _args.Project.Id, id));
            BindLabels(context);
        }
        catch (Exception error)
        {
            LabelsStatus.Text = error.Message;
        }
    }

    private void BindLabels(ProjectContext context)
    {
        LabelList.ItemsSource = context.Labels
            .OrderBy(label => label.Name)
            .Select(label => new LabelListRow(
                label.Id,
                label.Name,
                label.Color,
                ObTheme.Brush(ProjectTheme.TokenColor(label.Color))))
            .ToList();
    }

    private void OnLabelClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }
            && App.MainWindowInstance is MainWindow shell)
        {
            shell.FocusBoardWithLabel(id);
        }
    }
}
