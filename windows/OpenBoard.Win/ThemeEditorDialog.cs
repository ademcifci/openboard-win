using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using OpenBoard_Win.Design;
using Windows.UI;

namespace OpenBoard_Win;

public sealed class ThemeEditorDialog : ContentDialog
{
    internal static readonly (string Name, string[] Colors)[] Presets =
    [
        ("Indigo, purple and pink", ["#3E63DD", "#8E4EC6", "#D6409F"]),
        ("Blue, teal and green", ["#0090FF", "#12A594", "#46A758"]),
        ("Pale blue, lavender and lilac", ["#BBD8F2", "#C9C8F2", "#DCC6EE"]),
        ("Mist, lilac and rose", ["#E7E3EE", "#D9D2F1", "#ECDCEF"]),
    ];

    private readonly string _storePath;
    private readonly ProjectSummary _project;
    private readonly Slider _intensitySlider;
    private readonly Slider _grainSlider;
    private readonly TextBox _color1;
    private readonly TextBox _color2;
    private readonly TextBox _color3;
    private readonly StackPanel _presetRow;
    private readonly ComboBox _sidebarMode;

    public ThemeEditorDialog(string storePath, ProjectSummary project)
    {
        _storePath = storePath;
        _project = project;
        Title = "Theme colors";
        PrimaryButtonText = "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        _intensitySlider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1 };
        _intensitySlider.Value = project.ThemeIntensity;
        _grainSlider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1 };
        _grainSlider.Value = project.ThemeGrain;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_intensitySlider, "Intensity");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_grainSlider, "Grain");

        _sidebarMode = new ComboBox { Header = "Sidebar appearance" };
        DialogChrome.StyleCombo(_sidebarMode);
        _sidebarMode.Items.Add(new ComboBoxItem { Content = "Match window", Tag = "auto" });
        _sidebarMode.Items.Add(new ComboBoxItem { Content = "Light", Tag = "light" });
        _sidebarMode.Items.Add(new ComboBoxItem { Content = "Dark", Tag = "dark" });
        _sidebarMode.SelectedIndex = project.ThemeMode switch { "light" => 1, "dark" => 2, _ => 0 };

        var colors = project.ThemeColors;
        _color1 = new TextBox { PlaceholderText = "#RRGGBB", Header = "Color 1 (also the project dot)" };
        _color2 = new TextBox { PlaceholderText = "#RRGGBB (optional)", Header = "Color 2" };
        _color3 = new TextBox { PlaceholderText = "#RRGGBB (optional)", Header = "Color 3" };
        DialogChrome.StyleField(_color1);
        DialogChrome.StyleField(_color2);
        DialogChrome.StyleField(_color3);
        if (colors.Count > 0)
        {
            _color1.Text = colors[0];
        }

        if (colors.Count > 1)
        {
            _color2.Text = colors[1];
        }

        if (colors.Count > 2)
        {
            _color3.Text = colors[2];
        }

        _presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var preset in Presets)
        {
            var button = new Button
            {
                Content = PresetSwatch(preset.Colors),
                Tag = preset.Colors,
                Width = 48,
                Height = 40,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
            };
            ToolTipService.SetToolTip(button, $"Apply {preset.Name}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Apply {preset.Name}");
            button.Click += (_, _) => ApplyPreset((string[])button.Tag!);
            _presetRow.Children.Add(button);
        }

        var appearanceBox = WindowAppearance.BuildAppearanceCombo();
        appearanceBox.SelectionChanged += (_, _) =>
        {
            var choice = WindowAppearance.SelectedAppearance(appearanceBox);
            if (choice is null || WindowAppearance.EnvironmentOverrides)
            {
                return;
            }

            AppPreferences.AppAppearance = choice;
            WindowAppearance.ApplyFromPreferences();
            Preview();
        };

        void Preview()
        {
            var draft = BuildDraft();
            var shell = App.MainWindowInstance as MainWindow;
            shell?.PreviewProjectTheme(draft);
            if (shell is null)
            {
                return;
            }

            var pageTheme = ObTheme.PageChromeTheme(draft, shell.WindowElementTheme);
            RequestedTheme = pageTheme;
            ShellDialogs.SetDialogTheme(pageTheme);
            ShellDialogs.RefreshOpenDialog();
            if (Content is DependencyObject contentRoot)
            {
                DialogChrome.ApplyThemeToTree(contentRoot, pageTheme);
            }
        }

        _intensitySlider.ValueChanged += (_, _) => Preview();
        _sidebarMode.SelectionChanged += (_, _) => Preview();
        _grainSlider.ValueChanged += (_, _) => Preview();
        _color1.TextChanged += (_, _) => Preview();
        _color2.TextChanged += (_, _) => Preview();
        _color3.TextChanged += (_, _) => Preview();

        var saveError = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = true };
        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                saveError,
                DialogChrome.Section("Window"),
                DialogChrome.EnsureLabeled(appearanceBox),
                DialogChrome.Section("Sidebar"),
                DialogChrome.EnsureLabeled(_sidebarMode),
                DialogChrome.Hint(AppPreferences.ThemeTint == "off" ? "Theme colors are off in Settings." : "Tint the sidebar from these colors."),
                DialogChrome.Section("Presets"),
                _presetRow,
                DialogChrome.EnsureLabeled(_color1),
                DialogChrome.EnsureLabeled(_color2),
                DialogChrome.EnsureLabeled(_color3),
                LabeledSlider("Intensity", _intensitySlider),
                LabeledSlider("Grain", _grainSlider),
            },
        };
        Content = DialogChrome.Scroll(body, 520);

        PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                await SaveAsync();
            }
            catch (Exception error)
            {
                args.Cancel = true;
                saveError.Title = "Could not save theme";
                saveError.Message = error.Message;
                saveError.IsOpen = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        Closed += (_, _) => (App.MainWindowInstance as MainWindow)?.ApplyProjectTheme(_project);
        Opened += (_, _) => Preview();
    }

    private static UIElement LabeledSlider(string label, Slider slider) =>
        new StackPanel
        {
            Spacing = 4,
            Children =
            {
                DialogChrome.Section(label),
                slider,
            },
        };

    internal static UIElement PresetSwatch(string[] colors) =>
        new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children =
            {
                SwatchDot(colors[0]),
                SwatchDot(colors[1]),
                SwatchDot(colors[2]),
            },
        };

    private static Ellipse SwatchDot(string hex) =>
        new()
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(ProjectTheme.ParseHex(hex)),
        };

    private void ApplyPreset(string[] colors)
    {
        _color1.Text = colors[0];
        _color2.Text = colors.Length > 1 ? colors[1] : string.Empty;
        _color3.Text = colors.Length > 2 ? colors[2] : string.Empty;
    }

    private ProjectSummary BuildDraft()
    {
        return new ProjectSummary
        {
            Id = _project.Id,
            Key = _project.Key,
            Name = _project.Name,
            Icon = _project.Icon,
            Color = _project.Color,
            ThemeIntensity = (long)_intensitySlider.Value,
            ThemeGrain = (long)_grainSlider.Value,
            ThemeMode = (_sidebarMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto",
            ThemeColors = GatherColors(),
        };
    }

    private List<string> GatherColors()
    {
        var list = new List<string>();
        foreach (var box in new[] { _color1, _color2, _color3 })
        {
            var text = box.Text.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                list.Add(text.StartsWith('#') ? text : $"#{text}");
            }
        }

        return list;
    }

    private async Task SaveAsync()
    {
        var request = new UpdateProjectThemeRequest
        {
            ProjectId = _project.Id,
            ThemeColors = GatherColors(),
            ThemeIntensity = (long)_intensitySlider.Value,
            ThemeGrain = (long)_grainSlider.Value,
            ThemeMode = (_sidebarMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto",
        };
        var projects = await Task.Run(() => StoreClient.UpdateProjectTheme(_storePath, request));
        var saved = projects.FirstOrDefault(project => project.Id == _project.Id) ?? _project;
        CopyTheme(saved, _project);
        (App.MainWindowInstance as MainWindow)?.ApplyProjectTheme(saved);
        await (App.MainWindowInstance as MainWindow)!.ReloadProjectsAsync();
    }

    private static void CopyTheme(ProjectSummary from, ProjectSummary to)
    {
        to.ThemeColors = from.ThemeColors;
        to.ThemeIntensity = from.ThemeIntensity;
        to.ThemeGrain = from.ThemeGrain;
        to.ThemeMode = from.ThemeMode;
    }
}
