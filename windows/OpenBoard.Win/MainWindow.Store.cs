using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    private int _storeWrittenQueued;

    /// <summary>Any save, from any page or dialog, lands here (on the writer's thread); bursts collapse into one refresh.</summary>
    private void OnStoreWritten()
    {
        if (Interlocked.Exchange(ref _storeWrittenQueued, 1) == 1) return;
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(150); // let the writer's own follow-up reload finish first
            Interlocked.Exchange(ref _storeWrittenQueued, 0);
            await RefreshAfterWriteAsync();
        }))
        {
            Interlocked.Exchange(ref _storeWrittenQueued, 0);
        }
    }

    private async Task RefreshAfterWriteAsync()
    {
        if (string.IsNullOrEmpty(_storePath)) return;
        try
        {
            if (await ReloadProjectsAsync() && ShellNav.ActiveProject is { } active
                && _projects.FirstOrDefault(project => project.Id == active.Id) is { } fresh
                && (fresh.Name != active.Name || fresh.Icon != active.Icon || fresh.Notes != active.Notes
                    || !fresh.ThemeColors.SequenceEqual(active.ThemeColors) || fresh.ThemeIntensity != active.ThemeIntensity
                    || fresh.ThemeGrain != active.ThemeGrain || fresh.ThemeMode != active.ThemeMode))
            {
                ShellNav.ReplaceActiveProject(fresh);
                Title = $"{fresh.Name} — OpenBoard";
                ApplyProjectTheme(fresh);
            }

            if (ShellNav.ActiveProject is not null)
            {
                await ReloadSidebarPinsAsync();
                OnStorePollTick(null, null!);
            }

            Session.NotifyStoreWritten();
        }
        catch
        {
            // Best-effort: the 1s poll still catches board changes.
        }
    }

    private async void OnStorePollTick(object? sender, object e)
    {
        if (!StorePollPolicy.ShouldPoll(
                AppWindow.IsVisible,
                ShellNav.ActiveProject is not null,
                !string.IsNullOrEmpty(_storePath),
                Session.ShouldDeferExternalRefresh(),
                _storePollBusy))
        {
            return;
        }

        _storePollBusy = true;
        try
        {
            var projectId = ShellNav.ActiveProject!.Id;
            var path = _storePath;
            var snapshot = await Task.Run(() => StoreClient.LoadBoard(path, projectId));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                if (ShellNav.ActiveProject?.Id != projectId)
                {
                    return;
                }

                Session.TryApplyExternalBoard(snapshot);
            });
        }
        catch
        {
            // Transient poll errors are ignored.
        }
        finally
        {
            _storePollBusy = false;
        }
    }

    private void StartStorePoll() => _storePollTimer?.Start();

    private void StopStorePoll() => _storePollTimer?.Stop();

    private async Task StartShellAsync()
    {
        if (_shellStarted)
        {
            return;
        }

        _shellStarted = true;
        App.SearchRequested += OnSearchRequested;
        App.NewTaskRequested += OnGlobalNewTaskRequested;
        try
        {
            _storePath = StoreClient.DefaultStorePath();
            ShellProjects.SetStorePath(_storePath);
            ApplyProjectTheme(null);
            SyncPageFrameMenuLabel();
            SetSpacesChromeVisible(home: true);
            if (!await LoadProjectsOrExplainAsync())
            {
                App.Quitting = true;
                Close(); // not Application.Exit, so the tray icon is removed
                return;
            }

            try
            {
                await Task.Run(() => Backups.CreateIfDue(_storePath));
            }
            catch (Exception backupError)
            {
                ShowShellError("Automatic backup failed", backupError.Message);
            }
            // Hourly re-check so a long-running (tray) session still gets its daily backup; at most one notice per tick.
            var backupTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            backupTimer.Tick += async (_, _) =>
            {
                try
                {
                    await Task.Run(() => Backups.CreateIfDue(_storePath));
                }
                catch (Exception backupError)
                {
                    ShowShellError("Automatic backup failed", backupError.Message);
                }
            };
            backupTimer.Start();
            StartSync();
            StartConnectors();
            RebuildGoToProjectMenu();
            RebuildSidebarNav();
            if (NavigationSelfTestEnabled)
            {
                await RunNavigationSelfTestAsync();
                return;
            }

            NavigateAfterProjectsLoaded();
        }
        catch (Exception error)
        {
            try
            {
                var log = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-win-crash.log");
                global::System.IO.File.AppendAllText(log, $"{DateTimeOffset.Now:u} StartShellAsync: {error}\n\n");
            }
            catch
            {
                // Best-effort only.
            }

            RootFrame.Navigate(typeof(MainPage));
            ShowShellError("OpenBoard could not load the store", error.Message);
        }
    }

    /// <summary>Starts the sync service when the store has sync on (a no-op otherwise); only a failure to start shows.</summary>
    private async void StartSync()
    {
        var path = _storePath;
        try
        {
            await Task.Run(() => StoreClient.SyncStart(path));
        }
        catch (Exception error)
        {
            ShowShellError("Sync could not start", error.Message);
        }
    }

    /// <summary>Starts running connectors by their mode while the app is open, as the Mac app does. Quiet when another process runs them.</summary>
    private async void StartConnectors()
    {
        var path = _storePath;
        try
        {
            await Task.Run(() => StoreClient.ConnectorsStart(path));
            StartConnectorWatch();
        }
        catch (Exception error)
        {
            ShowShellError("Connectors could not start", error.Message);
        }
    }

    private void NavigateAfterProjectsLoaded()
    {
        if (AppPreferences.LaunchPage == AppPreferences.LaunchLastProject)
        {
            var lastId = AppPreferences.LastProjectId;
            var project = _projects.FirstOrDefault(project => project.Id == lastId);
            if (project is not null)
            {
                OpenProject(project);
                return;
            }
        }

        RootFrame.Navigate(typeof(MainPage));
    }

    private void OnSearchRequested() => _ = ShowPaletteAsync();

    private string _lastLoadError = string.Empty;

    /// <summary>False when the store could not be read; the reason is in <c>_lastLoadError</c>.</summary>
    public async Task<bool> ReloadProjectsAsync()
    {
        if (!string.IsNullOrEmpty(_storePath))
        {
            ShellProjects.SetStorePath(_storePath);
        }

        var ok = await Task.Run(() => ShellProjects.Reload());
        _lastLoadError = ShellProjects.LastLoadError;
        _storePath = ShellProjects.StorePath;
        if (ok)
        {
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                _projects = ShellProjects.Projects.ToList();
                RefreshSidebarProjects();
                RebuildSpaceDots();
                HighlightActiveProject();
                RebuildGoToProjectMenu();
            });
            return true;
        }

        // The sidebar and menus keep the last list read (as ShellProjects does): an empty sidebar looks like lost data.
        ShowShellError("Could not reload projects", "The store could not be read. Your current data was left unchanged.");
        return false;
    }

    /// <summary>
    /// At startup an unreadable data file gets a blocking dialog, not an empty app that looks like lost data
    /// and invites creating a project in the wrong place. Returns false when the user chose to quit.
    /// </summary>
    private async Task<bool> LoadProjectsOrExplainAsync()
    {
        while (!await ReloadProjectsAsync())
        {
            AppWindow.Show(); // a tray start has the window hidden, and this dialog must be seen
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = "OpenBoard could not open its data file. Nothing has been changed or deleted. " +
                       "Another copy of OpenBoard may have it open, or the file may be damaged or on a drive that is not connected.",
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock { Text = _storePath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Opacity = 0.7 });
            body.Children.Add(new TextBlock { Text = _lastLoadError, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var dialog = new ContentDialog
            {
                Title = "Can't open your data",
                Content = body,
                PrimaryButtonText = "Try again",
                SecondaryButtonText = "Show in Explorer",
                CloseButtonText = "Quit OpenBoard",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
            };
            // Show in Explorer keeps the dialog open so the user can fix things and then press Try again.
            dialog.SecondaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                ShowStoreInExplorer(_storePath);
            };
            if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
            {
                return false;
            }
        }

        ShellNotice.IsOpen = false;
        return true;
    }

}
