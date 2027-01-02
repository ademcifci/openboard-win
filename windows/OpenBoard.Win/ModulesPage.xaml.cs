using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class ModulesPage : Page
{
    private ProjectNavigationArgs? _args;
    private BoardSnapshot? _board;
    private ProjectContext? _context;

    public ModulesPage()
    {
        InitializeComponent();
        Ime.OnKeyDown(NewModuleBox, OnNewModuleKeyDown);
        PageScroll.SizeChanged += PageLayout.FitContent;
        Loaded += OnLoaded;
        Unloaded += (_, _) => { if (App.MainWindowInstance is MainWindow shell) shell.Session.StoreWritten -= OnStoreWritten; };
    }

    private async void OnStoreWritten() => await ReloadOnNavigateAsync();

    private bool _pageLoaded;

    internal void FocusNewModule()
    {
        if (IsLoaded)
        {
            NewModuleBox.Focus(FocusState.Programmatic);
            return;
        }

        RoutedEventHandler? focusWhenLoaded = null;
        focusWhenLoaded = (_, _) =>
        {
            Loaded -= focusWhenLoaded;
            NewModuleBox.Focus(FocusState.Programmatic);
        };
        Loaded += focusWhenLoaded;
    }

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
        try
        {
            await ReloadAsync();
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_args is null)
        {
            return;
        }

        _pageLoaded = true;
        if (App.MainWindowInstance is MainWindow shell)
        {
            shell.Session.StoreWritten -= OnStoreWritten;
            shell.Session.StoreWritten += OnStoreWritten;
        }

        try
        {
            await ReloadAsync();
        }
        catch (Exception error)
        {
            ModuleList.ItemsSource = null;
            ModulesStatus.Text = error.Message;
        }
    }

    private async void OnCreateModuleClick(object sender, RoutedEventArgs e)
    {
        if (_args is null)
        {
            return;
        }

        var name = NewModuleBox.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        try
        {
            var context = await Task.Run(() =>
                StoreClient.CreateModule(_args.StorePath, _args.Project.Id, name));
            NewModuleBox.Text = string.Empty;
            ModulesStatus.Text = string.Empty;
            await ReloadAsync(context);
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private void OnNewModuleKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        OnCreateModuleClick(sender, e);
    }

    private async Task ReloadAsync(ProjectContext? context = null)
    {
        if (_args is null)
        {
            return;
        }

        context ??= await Task.Run(() =>
            StoreClient.LoadProjectContext(_args.StorePath, _args.Project.Id));
        _context = context;
        _board = await Task.Run(() =>
            StoreClient.LoadBoard(_args.StorePath, _args.Project.Id));
        var pins = await Task.Run(() => StoreClient.LoadPins(_args.StorePath, _args.Project.Id));
        var pinnedModules = pins
            .Where(pin => pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase))
            .Select(pin => pin.ItemId)
            .ToHashSet();
        var rows = context.Modules
            .OrderBy(module => module.Name)
            .Select(module =>
            {
                var tasks = _board!.Tasks.Where(task => task.ModuleId == module.Id).ToList();
                var doneCount = tasks.Count(task => _board.Lanes.Any(lane =>
                    lane.Id == task.LaneId && lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase)));
                return new ModuleListRow(
                    module.Id,
                    module.Name,
                    tasks.Count == 0 ? "No tasks yet" : $"{doneCount} of {tasks.Count} done",
                    module.Description,
                    pinnedModules.Contains(module.Id),
                    tasks.Count == 0 ? 0 : (double)doneCount / tasks.Count,
                    module.Archived);
            })
            .ToList();
        await UiThread.InvokeAsync(DispatcherQueue, () =>
        {
            ModuleList.ItemsSource = rows.Where(row => !row.Archived).ToList();
            var archived = rows.Where(row => row.Archived).ToList();
            ArchivedList.ItemsSource = archived;
            ArchivedExpander.Header = $"Archived ({archived.Count})";
            ArchivedExpander.Visibility = archived.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    private async void OnModulePinClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        try
        {
            var pins = await Task.Run(() => StoreClient.LoadPins(_args.StorePath, _args.Project.Id));
            var pinned = pins.Any(pin =>
                pin.Kind.Equals("module", StringComparison.OrdinalIgnoreCase) && pin.ItemId == id);
            await Task.Run(() =>
            {
                if (pinned)
                {
                    StoreClient.UnpinItem(_args.StorePath, _args.Project.Id, "module", id);
                }
                else
                {
                    StoreClient.PinItem(_args.StorePath, _args.Project.Id, "module", id);
                }
            });
            if (App.MainWindowInstance is MainWindow shell)
            {
                await shell.ReloadSidebarPinsAsync();
            }

            ModulesStatus.Text = string.Empty;
            await ReloadAsync();
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private async void OnModuleArchiveClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var module = _context?.Modules.FirstOrDefault(m => m.Id == id);
        if (module is null)
        {
            return;
        }

        var archive = !module.Archived;
        try
        {
            var context = await Task.Run(() =>
                StoreClient.SetModuleArchived(_args.StorePath, _args.Project.Id, id, archive));
            if (App.MainWindowInstance is MainWindow shell)
            {
                await shell.ReloadSidebarPinsAsync();
            }

            await ReloadAsync(context);
            ModulesStatus.Text = archive ? $"Archived {module.Name}." : $"Restored {module.Name}.";
            if (archive)
            {
                ArchivedExpander.Focus(FocusState.Programmatic);
            }
            else
            {
                ModuleList.UpdateLayout();
                FocusModuleRow(id);
            }
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private void FocusModuleRow(string id)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(ModuleList);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is Button { Tag: string tag } button && tag == id)
            {
                button.Focus(FocusState.Programmatic);
                return;
            }

            for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                queue.Enqueue(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    private async void OnEditModuleClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: ModuleListRow row })
        {
            return;
        }

        var nameBox = new TextBox
        {
            Text = row.Name,
            Header = "Name",
        };
        DialogChrome.StyleField(nameBox);
        var descriptionBox = new TextBox
        {
            Text = row.Description,
            Header = "Description",
            AcceptsReturn = true,
            MinHeight = 72,
            TextWrapping = TextWrapping.Wrap,
        };
        DialogChrome.StyleField(descriptionBox);
        var dialog = new ContentDialog
        {
            Title = "Edit module",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    DialogChrome.EnsureLabeled(nameBox),
                    DialogChrome.EnsureLabeled(descriptionBox),
                },
            },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = XamlRoot,
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var name = nameBox.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        try
        {
            var context = await Task.Run(() =>
                StoreClient.UpdateModule(
                    _args.StorePath,
                    _args.Project.Id,
                    row.Id,
                    name,
                    descriptionBox.Text.Trim()));
            ModulesStatus.Text = string.Empty;
            await ReloadAsync(context);
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private async void OnDeleteModuleClick(object sender, RoutedEventArgs e)
    {
        if (_args is null || sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete module",
            Content = "Remove this module? Its tasks stay in the project without a module.",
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
                StoreClient.DeleteModule(_args.StorePath, _args.Project.Id, id));
            if (App.MainWindowInstance is MainWindow shell)
            {
                await shell.ReloadSidebarPinsAsync();
            }

            ModulesStatus.Text = string.Empty;
            await ReloadAsync(context);
        }
        catch (Exception error)
        {
            ModulesStatus.Text = error.Message;
        }
    }

    private void OnModuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }
            && App.MainWindowInstance is MainWindow shell)
        {
            shell.FocusBoardWithModule(id);
        }
    }
}
