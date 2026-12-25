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
    private static bool NavigationSelfTestEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST"),
            "1",
            StringComparison.Ordinal);

    private async Task RunNavigationSelfTestAsync()
    {
        var logPath = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_LOG")
            ?? global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-nav-selftest.log");
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter
            || presenter.PreferredMinimumWidth != WindowHandle.MinimumSize(this).Width
            || presenter.PreferredMinimumHeight != WindowHandle.MinimumSize(this).Height
            || AppWindow.Size.Width < WindowHandle.MinimumSize(this).Width || AppWindow.Size.Height < WindowHandle.MinimumSize(this).Height)
        {
            global::System.IO.File.WriteAllText(logPath, $"failed: window minimum is not round(800*scale) x round(600*scale) = {WindowHandle.MinimumSize(this).Width} x {WindowHandle.MinimumSize(this).Height}" + "\n");
            Environment.Exit(1);
            return;
        }
        if (_projects.Count == 0)
        {
            global::System.IO.File.WriteAllText(logPath, "failed: no projects\n");
            Environment.Exit(2);
            return;
        }

        await UiThread.InvokeAsync(DispatcherQueue, ShowHome);
        await UntilAsync(() => RootFrame.Content is MainPage mp && Descendants(mp).OfType<FrameworkElement>().Any(i => i.Name == "HomeRoot" && i.ActualWidth > 0), 500);
        await CaptureSelfTestViewAsync("home");
        if (RootFrame.Content is not MainPage home
            || Descendants(home).OfType<FrameworkElement>().FirstOrDefault(item => item.Name == "HomeRoot") is not { } homeRoot
            || homeRoot.ActualWidth > 1121 || homeRoot.ActualWidth <= 0)
        {
            global::System.IO.File.WriteAllText(logPath, "failed: home content is not constrained\n");
            Environment.Exit(1);
            return;
        }
        var homeNames = string.Empty;
        try { homeNames = CheckAutomationNames(RootGrid, "home"); }
        catch (Exception error)
        {
            global::System.IO.File.WriteAllText(logPath, "failed: " + error + "\n");
            Environment.Exit(1);
            return;
        }
        await UiThread.InvokeAsync(DispatcherQueue, () => OpenProject(_projects[0], tab: ProjectPageTab.Board));

        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            var snapshot = string.Empty;
            var passed = false;
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                var root = RootFrame.Content?.GetType().Name ?? "null";
                var inner = RootFrame.Content is ProjectPage projectPage
                    ? projectPage.TryGetBoardPage(out var peek) && peek is not null
                        ? $"BoardPage loaded={peek.HasLoadedBoard}"
                        : "no BoardPage"
                    : "no ProjectPage";
                snapshot = $"attempt {attempt}: root={root}; {inner}";
                passed = RootFrame.Content is ProjectPage readyPage
                    && readyPage.TryGetBoardPage(out var board)
                    && board is not null
                    && board.HasLoadedBoard;
            });

            if (attempt % 8 == 0)
            {
                global::System.IO.File.WriteAllText(logPath, snapshot + "\n");
            }

            if (passed)
            {
                try
                {
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR")))
                        await Task.Delay(500); // Let the navigation transition finish before capturing.
                        await UntilAsync(() => Descendants(RootFrame).OfType<StackPanel>().Any(i => i.Name == "LanesHost" && i.Children.Count > 0)
                        && Descendants(RootFrame).OfType<ScrollViewer>().Any(i => i.Name == "BoardScroll" && i.Visibility == Visibility.Visible));
                    var lanes = Descendants(RootFrame).OfType<StackPanel>().FirstOrDefault(item => item.Name == "LanesHost");
                    var boardScroll = Descendants(RootFrame).OfType<ScrollViewer>().FirstOrDefault(item => item.Name == "BoardScroll");
                    if (lanes is null || lanes.Children.Count == 0 || boardScroll?.Visibility != Visibility.Visible)
                        throw new InvalidOperationException("Empty board did not show its lanes.");
                    await CaptureSelfTestViewAsync("board");
                    var dialogResult = await CheckNewTaskDialogAsync();
                    var conflictResult = await CheckEditConflictAsync();
                    var panelResult = await CheckPanelAutosaveAsync();
                    var panelPickersResult = await CheckPanelPickersAsync();
                    var layoutResult = await CheckBoardLayoutAsync();
                    var exportResult = await CheckExportNoticeAsync();
                    var notesSwapResult = await CheckNotesSwapAsync();
                    // An earlier step may have left a notice open; its area is clickable by design, so close it first.
                    ShellNotice.IsOpen = false;
                    await Task.Delay(400);
                    var fullScreenResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        ? await CheckFullScreenAsync() : "Full screen: skipped.";
                    var boardKeyResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        ? await CheckBoardKeyboardAsync() : "Board keyboard: skipped.";
                    var boardListKeyResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        ? await CheckBoardListKeyboardAsync() : "Board list keyboard: skipped.";
                    var boardListFocusResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        && Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") != "dark"
                        ? await CheckBoardListFocusAfterCommandsAsync() : "Board list focus after commands: skipped.";
                    var boardFocusResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        && Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") != "dark"
                        ? await CheckBoardFocusMechanismAsync() : "Board focus mechanism: skipped.";
                    var boardCommandFocusResult = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "1320"
                        && Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") != "dark"
                        ? await CheckBoardFocusAfterCommandsAsync() : "Board focus after commands: skipped.";
                    var linksResult = await CheckLinksAsync();
                    var doneLaneResult = await CheckDoneLaneAsync();
                    var swimlanesResult = await CheckSwimlanesAsync();
                    var listDropResult = await CheckListDropTargetsAsync();
                    var titleBarResult = CheckTitleBarRegions();
                    var markdownResult = CheckMarkdownPreview();
                    var moduleResult = await CheckNewModuleCommandAsync() + "\n" + CheckProjectMenu() + "\n" + await CheckProjectDotsReorderAsync();
                    var settingsResult = await CheckSidebarPreferenceAsync() + " " + await CheckSettingsSearchAsync();
                    var chromeResult = CheckShellReadability() + " " + await CheckShellNoticeAsync();
                    var focusVisualResult = await CheckFocusVisualsAsync();
                    var dirtyNavResult = await CheckDirtyInspectorNavAsync();
                    var cardMenuResult = await CheckCardMenuWithDirtyInspectorAsync();
                    await CaptureSelfTestViewAsync("modules");
                    await CaptureDialogGalleryAsync();
                    var overviewResult = await CheckOverviewAsync();
                    if (Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") == "dark"
                        && Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") == "800")
                        await CheckSampleImportAsync();
                    var navState = $"shell-nav: home={ShellNav.IsHome}; project={ShellNav.ActiveProject?.Id ?? "none"}; tab={ShellNav.ActiveTab}";
                    global::System.IO.File.WriteAllText(logPath, snapshot + "\n" + navState + "\n" + dialogResult + "\n" + conflictResult + "\n" + panelResult + "\n" + panelPickersResult + "\n" + layoutResult + "\n" + exportResult + "\n" + notesSwapResult + "\n" + fullScreenResult + "\n" + boardKeyResult + "\n" + boardListKeyResult + "\n" + boardListFocusResult + "\n" + boardFocusResult + "\n" + boardCommandFocusResult + "\n" + linksResult + "\n" + doneLaneResult + "\n" + swimlanesResult + "\n" + listDropResult + "\n" + titleBarResult + "\n" + markdownResult + "\n" + moduleResult + "\n" + settingsResult + "\n" + chromeResult + "\n" + focusVisualResult + "\n" + dirtyNavResult + "\n" + overviewResult + "\n" + homeNames + "\n" + _panelNames + "\n" + _dialogNames);
                    Environment.Exit(0);
                }
                catch (Exception error)
                {
                    global::System.IO.File.WriteAllText(logPath, snapshot + "\nfailed: " + error + "\n");
                    Environment.Exit(1);
                }
                return;
            }
        }

        global::System.IO.File.WriteAllText(logPath, "failed: board never loaded\n");
        Environment.Exit(1);
    }

    private string _panelNames = string.Empty, _dialogNames = string.Empty;

    private async Task CheckSampleImportAsync()
    {
        var json = await global::System.IO.File.ReadAllTextAsync(global::System.IO.Path.Combine(AppContext.BaseDirectory, "sample-data.json"));
        var importing = ImportPickedJsonAsync(json);
        Button? import = null;
        for (var attempt = 0; attempt < 200 && import is null; attempt++)
        {
            await Task.Delay(125);
            import = ShellDialogs.OpenDialog is { } dialog
                ? Descendants(dialog).OfType<Button>().FirstOrDefault(button => button.Content as string == "Import")
                : null;
        }
        var peer = import is null ? null : Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(import);
        (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Import dialog button cannot be invoked.")).Invoke();
        await importing;
        if (ShellNav.ActiveProject is not null || RootFrame.Content is not MainPage
            || !ShellNotice.IsOpen || ShellNotice.Title != "Import complete"
            || !_projects.Any(project => project.Name == "OpenBoard App"))
            throw new InvalidOperationException("Sample import did not show the imported projects and confirmation.");
    }

    private async Task<string> CheckOverviewAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var suffix = Guid.NewGuid().ToString("N");
        var labelName = "Overview label " + suffix;
        var moduleName = "Overview module " + suffix;
        var label = await Task.Run(() => StoreClient.CreateLabel(_storePath, project.Id, labelName));
        var module = await Task.Run(() => StoreClient.CreateModule(_storePath, project.Id, moduleName));
        var request = new SaveTaskRequest
        {
            Title = "Overview due task",
            DueDate = DateTime.Today.ToString("yyyy-MM-dd"),
            LabelIds = [label.Labels.Single(item => item.Name == labelName).Id],
            ModuleId = module.Modules.Single(item => item.Name == moduleName).Id,
        };
        await Task.Run(() => StoreClient.CreateTaskWithFields(_storePath, project.Id, board.Lanes[0].Id, request, false));
        var completed = await Task.Run(() => StoreClient.CreateTaskWithFields(_storePath, project.Id, board.Lanes[0].Id,
            new SaveTaskRequest { Title = "Overview completed task" }, false));
        await Task.Run(() => StoreClient.MoveTask(_storePath, completed.Id, board.Lanes.First(lane => lane.Status == "done").Id, 0));
        Session.SelectTask(null);
        ShellNotice.IsOpen = false;
        OpenProject(project, tab: ProjectPageTab.Overview);
        StackPanel? due = null;
        StackPanel? recent = null;
        StackPanel? labels = null;
        StackPanel? modules = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            var panels = Descendants(RootFrame).OfType<StackPanel>().ToList();
            due = panels.FirstOrDefault(item => item.Name == "DueSoonItems");
            recent = panels.FirstOrDefault(item => item.Name == "RecentlyDoneItems");
            labels = panels.FirstOrDefault(item => item.Name == "LabelItems");
            modules = panels.FirstOrDefault(item => item.Name == "ModuleItems");
            // Wait for every summary, not just the first: they populate independently.
            if (HasText(due, "Overview due task") && HasText(recent, "Overview completed task")
                && HasText(labels, labelName) && HasText(modules, moduleName)) break;
        }
        static bool HasText(StackPanel? panel, string text) => panel is not null
            && Descendants(panel).OfType<TextBlock>().Any(item => item.Text.Contains(text));
        if (!HasText(due, "Overview due task") || !HasText(recent, "Overview completed task")
            || !HasText(labels, labelName) || !HasText(modules, moduleName))
            throw new InvalidOperationException("Project overview did not show due, completed, label, and module summaries.");
        await UntilAsync(() => { CheckPageAlignment(); return true; }, 500);
        CheckPageAlignment();
        await CaptureSelfTestViewAsync("overview");
        var labelButton = labels!.Children.OfType<Button>().First(button =>
            button.Content is TextBlock text && text.Text.Contains(labelName));
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(labelButton);
        (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Overview label cannot be invoked.")).Invoke();
        if (!Session.LabelFilterIds.Contains(request.LabelIds[0]))
            throw new InvalidOperationException("Overview label did not open its board scope.");
        foreach (var tab in new[] { ProjectPageTab.Modules, ProjectPageTab.Labels })
        {
            OpenProject(project, tab: tab);
            await UntilAsync(() => { CheckPageAlignment(); return true; }, 500);
            CheckPageAlignment();
            await CaptureSelfTestViewAsync(tab.ToString().ToLowerInvariant());
        }
        return "Overview: due, completed, label and module summaries and label navigation passed; empty board lanes visible.";
    }

    private void CheckPageAlignment()
    {
        var scroll = Descendants(RootFrame).OfType<ScrollViewer>().First(item => item.Name == "PageScroll");
        var content = scroll.Content as FrameworkElement ?? throw new InvalidOperationException("Page content is missing.");
        var position = content.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point(0, 0));
        if (Math.Abs(position.X - scroll.Padding.Left) > 2 || position.X + content.ActualWidth > scroll.ActualWidth - scroll.Padding.Right + 2)
            throw new InvalidOperationException($"Page content is misaligned: left={position.X}, width={content.ActualWidth}, viewport={scroll.ActualWidth}.");
    }

    private async Task CaptureDialogGalleryAsync()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR"))) return;
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var dialogs = new (string Name, Func<ContentDialog> Create)[]
        {
            ("settings", () => new AppSettingsDialog(_storePath)),
            ("project-settings", () => new ProjectSettingsDialog(_storePath, project)),
            ("theme", () => new ThemeEditorDialog(_storePath, project)),
            ("projects", () => new ManageProjectsDialog(_storePath)),
            ("project-picker", () => new ProjectPickerDialog(_projects)),
            ("archived", () => new ArchivedTasksDialog(_storePath, project.Id, project.Key)),
            ("palette", () => new CommandPaletteDialog(_storePath, false)),
            ("shortcuts", () => new KeyboardShortcutsDialog()),
            ("about", () => new AboutDialog()),
            ("import", () => new ImportJsonDialog()),
            ("icon-picker", () => new IconPickerDialog()),
            ("confirm", () => DialogChrome.Confirm("Delete work item?", "This work item will be permanently deleted.", "Delete", destructive: true)),
        };
        foreach (var (name, create) in dialogs)
        {
            var dialog = create();
            dialog.XamlRoot = Content.XamlRoot;
            var showing = await OpenDialogAsync(dialog, $"{name} dialog");
            try
            {
                await Task.Delay(200);
                if (dialog.Content is not FrameworkElement host || host.ActualWidth <= 0
                    || (name != "palette" // untitled; closes with Esc and the footer button
                        && !Descendants(host).OfType<Button>().Any(button =>
                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Close dialog"
                        && InsideHorizontalBounds(button, host))))
                    throw new InvalidOperationException($"{name} dialog is missing its close button or content.");
                foreach (var field in Descendants(host).OfType<TextBox>().Where(field => field.ActualWidth > 0 && field.Visibility == Visibility.Visible))
                    if (!InsideHorizontalBounds(field, host))
                        throw new InvalidOperationException($"{name} dialog contains a clipped text field.");
                foreach (var button in Descendants(host).OfType<Button>().Where(button => button.IsEnabled
                    && button.Visibility == Visibility.Visible && button.Content is string && button.Background is SolidColorBrush))
                {
                    var fill = ((SolidColorBrush)button.Background).Color;
                    var label = Descendants(button).OfType<TextBlock>().FirstOrDefault(text => text.Foreground is SolidColorBrush);
                    if (fill.A == 255 && label?.Foreground is SolidColorBrush ink && Contrast(ink.Color, fill) < 4.5)
                        throw new InvalidOperationException($"{name} dialog button '{button.Content}' has insufficient text contrast.");
                }
                _dialogNames += CheckAutomationNames(host, "dialog " + name) + " ";
                await CaptureSelfTestViewAsync("dialog-" + name, host);
            }
            finally { dialog.Hide(); await showing; }
        }
    }

    private async Task CaptureSelfTestViewAsync(string view, UIElement? element = null)
    {
        var directory = Environment.GetEnvironmentVariable("OPENBOARD_UI_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element ?? RootGrid);
        var pixels = await bitmap.GetPixelsAsync();
        var bytes = new byte[pixels.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels)) reader.ReadBytes(bytes);
        var theme = Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") ?? "default";
        var width = Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") ?? "default";
        var path = global::System.IO.Path.Combine(directory, $"{theme}-{width}-{view}.png");
        global::System.IO.File.WriteAllBytes(path, []);
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }

    // A notice (errors stay until closed) floats in the title bar's empty middle: nothing moves when it appears,
    // and it must not sit over the page, the menu, or the window buttons, and its close button must be clickable.
    private async Task<string> CheckPanelPickersAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var boardPage) || boardPage is null)
            throw new InvalidOperationException("Board page was not available for panel picker check.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.FirstOrDefault(item => item.Priority != "high")
            ?? throw new InvalidOperationException("No task available to change priority.");
        boardPage.SelectTask(task);
        TaskPanelPage? panel = null;
        for (var open = 0; open < 200; open++)
        {
            await Task.Delay(125);
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                if (TaskPanelFrame.Content is TaskPanelPage ready)
                {
                    panel = ready;
                }
            });
            if (panel is not null)
            {
                break;
            }
        }

        if (panel is null)
        {
            throw new InvalidOperationException("Task panel was not open for the picker check.");
        }

        ComboBox? priorityBox = null;
        ComboBoxItem? high = null;
        var panelRef = panel;
        for (var ready = 0; ready < 200; ready++)
        {
            await Task.Delay(125);
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                var box = Descendants(panelRef).OfType<ComboBox>().FirstOrDefault(item =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item) == "Priority");
                if (box?.Items.Count > 0)
                {
                    priorityBox = box;
                    high = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == "high");
                }
            });
            if (priorityBox is not null && high is not null)
            {
                break;
            }
        }

        if (priorityBox is null)
        {
            throw new InvalidOperationException("Priority picker was not found.");
        }

        if (high is null)
        {
            throw new InvalidOperationException("High priority choice was not found.");
        }

        var pickedHigh = high;
        await UiThread.InvokeAsync(DispatcherQueue, () => priorityBox!.SelectedItem = pickedHigh);
        await Task.Delay(400);
        TaskSummary? saved = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(250);
            var reloaded = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            saved = reloaded.Tasks.SingleOrDefault(item => item.Id == task.Id);
            if (saved?.Priority == "high") break;
        }
        if (saved?.Priority != "high")
            throw new InvalidOperationException($"Priority picker did not autosave (got '{saved?.Priority}').");
        return "Task panel: priority picker autosaved.";
    }

    private async Task<string> CheckBoardLayoutAsync()
    {
        if (!TryGetBoardPage(out var boardPage) || boardPage is null)
            throw new InvalidOperationException("Board page was not available for the layout check.");
        Session.SetBoardListView(true);
        await Task.Delay(400);
        if (!boardPage.UsesListLayout)
            throw new InvalidOperationException("List layout did not activate.");
        Session.SetBoardListView(false);
        await Task.Delay(400);
        if (boardPage.UsesListLayout)
            throw new InvalidOperationException("Kanban layout did not restore.");
        return "Board layout: list and Kanban toggle passed.\n" + await CheckBoardFiltersAsync(boardPage);
    }

    /// <summary>Two filter categories at once narrow the board and the list; clearing one keeps the other.</summary>
    private async Task<string> CheckBoardFiltersAsync(BoardPage boardPage)
    {
        var tasks = Session.Board?.Tasks ?? [];
        var doneLanes = (Session.Board?.Lanes ?? []).Where(l => l.Status == "done").Select(l => l.Id).ToHashSet();
        var today = DateOnly.FromDateTime(DateTime.Today);
        int Expected() => tasks.Count(t => Session.Filters.Matches(t, doneLanes, today));
        try
        {
            foreach (var list in new[] { false, true })
            {
                Session.SetBoardListView(list);
                Session.ChangeFilters(f => { f.Kinds.Add("task"); f.Priorities.Add("none"); });
                await Task.Delay(300);
                var both = boardPage.VisibleTaskCount;
                if (both != Expected())
                    throw new InvalidOperationException($"Type and priority together showed {both}, expected {Expected()} (list={list}).");
                Session.ChangeFilters(f => f.Kinds.Clear());
                await Task.Delay(300);
                if (!Session.Filters.Priorities.Contains("none") || boardPage.VisibleTaskCount != Expected())
                    throw new InvalidOperationException($"Clearing type did not leave priority filtering (list={list}).");
                Session.ClearFilters();
                await Task.Delay(300);
            }

            var id = Session.Project!.Project.Id;
            Session.ChangeFilters(f => f.Priorities.Add("high"));
            if (AppPreferences.Filters(id)?.Priorities.Contains("high") != true)
                throw new InvalidOperationException("A filter was not remembered in preferences.");
            Session.ClearFilters();
            if (AppPreferences.Filters(id) is not null)
                throw new InvalidOperationException("Clearing filters left the remembered entry.");
        }
        finally
        {
            Session.ClearFilters();
            Session.SetBoardListView(false);
        }

        return "Board filters: type and priority combine, clear keeps the other.";
    }

    private async Task<string> CheckExportNoticeAsync()
    {
        var path = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(),
            "openboard-selftest-export-" + Guid.NewGuid().ToString("N") + ".json");
        DataTransferHelper.SelfTestExportPath = path;
        try
        {
            await ExportAllDataAsync();
            await UntilAsync(() => ShellNotice.IsOpen && ShellNotice.Title == "Export saved", 400);
            if (!ShellNotice.IsOpen || ShellNotice.Title != "Export saved")
                throw new InvalidOperationException("Export did not show the Export saved notice.");
            if (!global::System.IO.File.Exists(path) || global::System.IO.File.ReadAllText(path).Length < 2)
                throw new InvalidOperationException("Export did not write JSON to the self-test path.");
            var closeInvokePeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(ShellNotice.Close);
            (closeInvokePeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Export notice close button cannot be invoked.")).Invoke();
            await UntilAsync(() => !ShellNotice.IsOpen, 300);
            if (ShellNotice.IsOpen)
                throw new InvalidOperationException("Export notice did not close.");
            return "Export: notice shown, file written, close button dismissed it.";
        }
        finally
        {
            DataTransferHelper.SelfTestExportPath = null;
            try { global::System.IO.File.Delete(path); } catch { }
        }
    }

    private async Task<string> CheckDirtyInspectorNavAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (ShellNav.ActiveTab != ProjectPageTab.Board)
        {
            OpenProject(project, tab: ProjectPageTab.Board);
            await Task.Delay(500);
        }

        BoardPage? boardPage = null;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (TryGetBoardPage(out boardPage) && boardPage is not null)
            {
                break;
            }

            await Task.Delay(125);
        }

        if (boardPage is null)
            throw new InvalidOperationException("Board page was not available for the dirty navigation check.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).FirstOrDefault()
            ?? throw new InvalidOperationException("No tasks on the board for the dirty navigation check.");
        boardPage.SelectTask(task);
        await UntilAsync(() => TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 400);
        if (TaskPanelFrame.Content is not TaskPanelPage panel)
            throw new InvalidOperationException("Task panel was not open for the dirty navigation check.");
        var title = panel.FindName("InspectorTitleBox") as TextBox
            ?? throw new InvalidOperationException("Inspector title box was not found.");
        title.Text = task.Title + " dirty";
        Session.SetInspectorDirty(true);
        ShowHome();
        await UntilAsync(() => ShellNotice.IsOpen && ShellNotice.Title == "Unsaved work item", 400);
        if (!ShellNotice.IsOpen || ShellNotice.Title != "Unsaved work item")
            throw new InvalidOperationException("Dirty inspector navigation did not show the unsaved-work notice.");
        if (ShellNav.IsHome)
            throw new InvalidOperationException("Dirty inspector navigation left the project while unsaved.");
        ShellNotice.IsOpen = false;
        title.Text = task.Title;
        Session.SetInspectorDirty(false);
        return "Dirty inspector: navigation blocked with an unsaved-work notice.";
    }

    private async Task<string> CheckCardMenuWithDirtyInspectorAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var boardPage) || boardPage is null)
            throw new InvalidOperationException("Board page was not available for the card menu check.");
        var id = Guid.NewGuid().ToString("N");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var laneId = board.Lanes[0].Id;
        foreach (var name in new[] { "A", "B", "C" })
            board = await Task.Run(() => StoreClient.CreateTask(_storePath, laneId, $"Card menu {name} {id}"));
        TaskSummary Find(string name) => board.Tasks.Single(item => item.Title.StartsWith($"Card menu {name} {id}") || item.Title == $"Edited {name} {id}");
        var (a, b, c) = (Find("A"), Find("B"), Find("C"));
        var previousConfirm = AppPreferences.ConfirmDeletes;
        AppPreferences.ConfirmDeletes = false;
        try
        {
            async Task DirtyAAsync(string newTitle)
            {
                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
                Session.SetBoard(board);
                var current = board.Tasks.Single(item => item.Id == a.Id);
                ResetInspectorDirty(); // an earlier check can leave the panel's own dirty flag set, which blocks switching tasks
                boardPage.SelectTask(current);
                TextBox? box = null;
                for (var attempt = 0; attempt < 80 && box is null; attempt++)
                {
                    await Task.Delay(125);
                    box = TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                        ? Descendants(panel).OfType<TextBox>().FirstOrDefault(item => item.Name == "InspectorTitleBox" && item.Text == current.Title)
                        : null;
                }
                if (box is null) throw new InvalidOperationException("Task panel did not load task A.");
                await UntilAsync(() => TaskPanelFrame.Content is TaskPanelPage { IsReady: true });
                await Task.Delay(300); // the panel's post-load Task.Yield clears dirty if an edit lands during it
                box.Text = newTitle;
                // TextChanged is raised asynchronously; the autosave timer starts at MarkDirty, so ~500 ms max stays well under its ~2 s.
                for (var attempt = 0; attempt < 60 && !Session.InspectorHasUnsavedChanges; attempt++)
                    await Task.Delay(25);
                if (!Session.InspectorHasUnsavedChanges)
                    throw new InvalidOperationException("Editing the title did not make the task panel dirty.");
            }

            await DirtyAAsync($"Edited A {id}");
            await boardPage.MarkTaskDoneAsync(b); // no delay: autosave has not run yet
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            if (board.Tasks.Single(item => item.Id == a.Id).Title != $"Edited A {id}")
                throw new InvalidOperationException("Mark done from the card menu discarded the open task's unsaved edit.");
            if (board.Tasks.Single(item => item.Id == b.Id).CompletedAt is null)
                throw new InvalidOperationException("Mark done from the card menu did not complete the task.");

            await DirtyAAsync($"Edited again A {id}");
            await DeleteSelectedTaskAsync(c);
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            if (board.Tasks.Any(item => item.Id == c.Id))
                throw new InvalidOperationException($"Delete from the card menu did not delete the card's task. Panel: '{(TaskPanelFrame.Content as TaskPanelPage)?.StatusText}'");
            if (board.Tasks.SingleOrDefault(item => item.Id == a.Id)?.Title != $"Edited again A {id}")
                throw new InvalidOperationException("Delete from the card menu lost the open task or its unsaved edit.");
            return "Card menu: Mark done and Delete acted on the card and kept the open task's unsaved edit.";
        }
        finally
        {
            AppPreferences.ConfirmDeletes = previousConfirm;
            ResetInspectorDirty();
            Session.SelectTask(null);
            foreach (var task in new[] { a, b })
                await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, task.Id));
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
        }
    }

    private async Task<string> CheckShellNoticeAsync()
    {
        Windows.Foundation.Rect Bounds(FrameworkElement element) => element.TransformToVisual(RootGrid)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));

        RootGrid.UpdateLayout();
        var pageBefore = Bounds(PageArea);
        ShowShellError("Layout check", "A notice must float in the title bar: nothing moves, nothing is covered.");
        try
        {
            // The title bar updates its clickable regions after layout.
            await UntilAsync(() =>
            {
                RootGrid.UpdateLayout();
                if (Bounds(ShellNotice).Height < 10) return false;
                var scaleNow = RootGrid.XamlRoot.RasterizationScale;
                var button = Bounds(ShellNotice.Close);
                var x = (button.X + button.Width / 2) * scaleNow;
                var y = (button.Y + button.Height / 2) * scaleNow;
                var rects = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id).GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
                return rects.Length == 0 || rects.Any(r => x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height);
            }, 400);
            RootGrid.UpdateLayout();
            var notice = Bounds(ShellNotice);
            var page = Bounds(PageArea);
            var menu = Bounds(ShellMenuBar);
            var scale = RootGrid.XamlRoot.RasterizationScale;
            var captionButtonsLeft = RootGrid.ActualWidth - AppWindow.TitleBar.RightInset / scale;
            if (notice.Height < 10)
                throw new InvalidOperationException("The notice did not show.");
            if (Math.Abs(page.Top - pageBefore.Top) > 0.5 || Math.Abs(page.Height - pageBefore.Height) > 0.5)
                throw new InvalidOperationException($"The page moved when the notice appeared (top {pageBefore.Top:0} to {page.Top:0}, height {pageBefore.Height:0} to {page.Height:0}).");
            if (notice.Bottom > page.Top + 0.5)
                throw new InvalidOperationException($"The notice reaches {notice.Bottom:0} px down but the page starts at {page.Top:0}: it covers the page.");
            if (notice.Left < menu.Right - 0.5)
                throw new InvalidOperationException("The notice overlaps the menu bar.");
            if (notice.Right > captionButtonsLeft + 0.5)
                throw new InvalidOperationException("The notice overlaps the window buttons.");
            var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            var passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
            var close = Bounds(ShellNotice.Close);
            var closeX = (close.X + close.Width / 2) * scale;
            var closeY = (close.Y + close.Height / 2) * scale;
            if (passthrough.Length > 0 && !passthrough.Any(rect =>
                    closeX >= rect.X && closeX < rect.X + rect.Width && closeY >= rect.Y && closeY < rect.Y + rect.Height))
                throw new InvalidOperationException("The notice's close button is in the title bar's drag area, so a click would drag the window. "
                    + $"Close button centre ({closeX:0}, {closeY:0}) px; clickable regions: "
                    + string.Join("; ", passthrough.Select(rect => $"{rect.X},{rect.Y} {rect.Width}x{rect.Height}")));
            await CaptureSelfTestViewAsync("notice-error");
            // Closing gives its area back to the window drag, and leaves the menu clickable.
            var noticeCentreX = (notice.X + notice.Width / 2) * scale;
            var noticeCentreY = (notice.Y + notice.Height / 2) * scale;
            var closeInvokePeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(ShellNotice.Close);
            (closeInvokePeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Notice close button cannot be invoked.")).Invoke();
            await UntilAsync(() =>
            {
                var rects = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
                bool Hit(double x, double y) => rects.Any(r => x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height);
                return !ShellNotice.IsOpen && !Hit(noticeCentreX, noticeCentreY) && Hit((menu.X + 20) * scale, (menu.Y + menu.Height / 2) * scale);
            }, 400);
            if (ShellNotice.IsOpen)
                throw new InvalidOperationException("Invoking the notice close button did not dismiss it.");
            passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
            bool Clickable(double x, double y) => passthrough.Any(rect =>
                x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height);
            if (Clickable(noticeCentreX, noticeCentreY))
                throw new InvalidOperationException("After the notice closed its area still blocks dragging the window.");
            if (!Clickable((menu.X + 20) * scale, (menu.Y + menu.Height / 2) * scale))
                throw new InvalidOperationException("The menu bar stopped being clickable after a notice came and went.");
            return $"Notice: floats in the title bar ({notice.Width:0} x {notice.Height:0}), page did not move, no overlap, close button clickable, area released on close.";
        }
        finally
        {
            ShellNotice.IsOpen = false;
            RootGrid.UpdateLayout();
        }
    }

    private string CheckShellReadability()
    {
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            var background = ObTheme.ShellBase(theme);
            if (Contrast(ObTheme.PageText(theme), background) < 4.5
                || Contrast(ObTheme.MutedText(theme), background) < 4.5)
                throw new InvalidOperationException("Shell text has insufficient contrast.");
            var dark = theme == ElementTheme.Dark;
            var project = new ProjectSummary { ThemeMode = dark ? "dark" : "light", ThemeIntensity = 100,
                ThemeColors = [dark ? "#FFFFFF" : "#000000"] };
            var gradient = ObChrome.SidebarBackground(project, theme);
            foreach (var stop in gradient.GradientStops)
            {
                var color = stop.Color;
                var overlay = dark ? 255 : 0;
                var worst = Windows.UI.Color.FromArgb(255,
                    (byte)(color.R * 0.93 + overlay * 0.07), (byte)(color.G * 0.93 + overlay * 0.07),
                    (byte)(color.B * 0.93 + overlay * 0.07));
                if (Contrast(ObTheme.SidebarTextSecondary(dark), worst) < 4.5)
                    throw new InvalidOperationException("Sidebar text has insufficient contrast on an extreme theme.");
            }
        }
        var savedTint = AppPreferences.ThemeTint;
        try
        {
            var tintProject = new ProjectSummary { ThemeMode = "auto", ThemeIntensity = 100, ThemeColors = ["#FF0000"] };
            var shellColor = ObTheme.ShellBase(ObTheme.PageChromeTheme(tintProject, RootGrid.ActualTheme));
            AppPreferences.ThemeTint = "window";
            ApplyProjectTheme(tintProject);
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
                && RootGrid.Background is SolidColorBrush w && w.Color == shellColor)
                throw new InvalidOperationException("Theme colors 'window' did not tint the window.");
            AppPreferences.ThemeTint = "off";
            ApplyProjectTheme(tintProject);
            if (RootGrid.Background is not SolidColorBrush plain || plain.Color != shellColor
                || SidebarGradient.Fill is not LinearGradientBrush off || off.GradientStops.Count != 3)
                throw new InvalidOperationException("Theme colors 'off' did not leave the window and sidebar untinted.");
        }
        finally
        {
            AppPreferences.ThemeTint = savedTint;
            ApplyProjectTheme(ShellNav.ActiveProject);
        }
        if (SidebarNavList.Parent is not ScrollViewer)
            throw new InvalidOperationException("Sidebar navigation cannot scroll.");
        if (TaskMenuBarItem.Items.OfType<MenuFlyoutItem>().Any(item => item.IsEnabled != (Session.SelectedTask is not null && Session.Project is not null)))
            throw new InvalidOperationException("Task menu availability does not match selection.");
        // Inside a project the nav takes the free height; it may only scroll if it fills that height.
        if (ShellNav.ActiveProject is not null && SidebarNavScroll.ScrollableHeight > 0 && SidebarNavScroll.ActualHeight <= 260)
            throw new InvalidOperationException($"The sidebar nav scrolls inside a {SidebarNavScroll.ActualHeight:0} px box in a project, clipping its rows.");
        if (TryGetBoardPage(out var statusBoard)) statusBoard.CheckStatusLayout();
        TrackWindowPlacement();
        if (_normalWindowPlacement is not { } placement || placement.Width != AppWindow.Size.Width || placement.Height != AppWindow.Size.Height)
            throw new InvalidOperationException("Window placement was not tracked.");
        var previous = AppPreferences.SavedWindowPlacement;
        try
        {
            AppPreferences.SavedWindowPlacement = placement;
            if (AppPreferences.SavedWindowPlacement != placement)
                throw new InvalidOperationException("Window placement did not persist.");
        }
        finally { AppPreferences.SavedWindowPlacement = previous; }
        return "Shell: navigation scrolls; menu state and core text contrast passed, including extreme sidebar colors.";
    }

    private async Task<string> CheckSidebarPreferenceAsync()
    {
        if (RootGrid.ActualWidth < 700 && _sidebarVisible)
            throw new InvalidOperationException("The sidebar did not collapse for a narrow window.");
        if (!_sidebarVisible) ToggleSidebar();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var name = "Smoke " + Guid.NewGuid().ToString("N");
        await Task.Run(() => StoreClient.CreateModule(_storePath, project.Id, name));
        await Task.Run(() => StoreClient.CreateLabel(_storePath, project.Id, name));
        async Task SetPreferenceAsync(bool value)
        {
            var dialog = new AppSettingsDialog(_storePath) { XamlRoot = Content.XamlRoot };
            var showing = await OpenDialogAsync(dialog, "Settings dialog");
            try
            {
                await UntilAsync(() => Descendants((DependencyObject)dialog.Content).OfType<ToggleSwitch>().Any(c => c.Name == "SidebarPlanningToggle"), 300);
                var toggle = Descendants((DependencyObject)dialog.Content).OfType<ToggleSwitch>()
                    .First(control => control.Name == "SidebarPlanningToggle");
                toggle.IsOn = value;
            }
            finally { dialog.Hide(); await showing; }
            await ReloadSidebarPinsAsync();
            await UntilAsync(() => HasSection("Modules") == value && HasSection("Labels") == value, 300);
        }
        bool HasSection(string name) => Descendants(SidebarNavList).OfType<TextBlock>().Any(text => text.Text == name && text.Parent is Grid); // nav rows of the same name sit in a StackPanel
        await SetPreferenceAsync(false);
        if (AppPreferences.ShowSidebarModulesAndLabels || HasSection("Modules") || HasSection("Labels"))
            throw new InvalidOperationException("Sidebar preference did not hide modules and labels.");
        await SetPreferenceAsync(true);
        if (!AppPreferences.ShowSidebarModulesAndLabels || !HasSection("Modules") || !HasSection("Labels"))
            throw new InvalidOperationException("Sidebar preference did not restore modules and labels.");
        return "Settings: sidebar modules and labels can be hidden and restored.";
    }

    private async Task<string> CheckSettingsSearchAsync()
    {
        var dialog = new AppSettingsDialog(_storePath) { XamlRoot = Content.XamlRoot };
        var showing = await OpenDialogAsync(dialog, "Settings dialog");
        try
        {
            await Task.Delay(300);
            var catalog = OpenBoard.Shell.SettingsCatalog.Entries.Select(entry => entry.Key).Order().ToList();
            if (!dialog.Rows.Keys.Order().SequenceEqual(catalog))
                throw new InvalidOperationException($"Settings rows [{string.Join(",", dialog.Rows.Keys)}] do not match the search catalog [{string.Join(",", catalog)}].");
            // Each page shows exactly its own rows.
            foreach (var pageName in OpenBoard.Shell.SettingsCatalog.Pages)
            {
                dialog.Pages.SelectedItem = pageName;
                List<string> OnPage() => dialog.Rows.Where(row => row.Value.Visibility == Visibility.Visible).Select(row => row.Key).Order().ToList();
                var wanted = OpenBoard.Shell.SettingsCatalog.Entries.Where(entry => entry.Section == pageName).Select(entry => entry.Key).Order().ToList();
                await UntilAsync(() => OnPage().SequenceEqual(wanted), 100);
                var onPage = OnPage();
                if (!onPage.SequenceEqual(wanted))
                    throw new InvalidOperationException($"Settings page {pageName} showed [{string.Join(",", onPage)}], expected [{string.Join(",", wanted)}].");
            }

            dialog.SearchBox.Text = "dark";
            // TextChanged is raised asynchronously: wait for the real search path to apply.
            await UntilAsync(() => dialog.SearchStatus.Text.Length != 0);
            var visible = dialog.Rows.Where(row => row.Value.Visibility == Visibility.Visible).Select(row => row.Key).ToList();
            if (!visible.SequenceEqual(["appearance"]))
                throw new InvalidOperationException($"Settings search 'dark' showed [{string.Join(",", visible)}], expected [appearance].");
            if (dialog.SearchStatus.Text != "1 setting found"
                || dialog.Headings["Data"].Visibility != Visibility.Collapsed
                || dialog.Headings["Appearance"].Visibility != Visibility.Visible)
                throw new InvalidOperationException($"Settings search left the wrong headings or status ('{dialog.SearchStatus.Text}').");
            var cleared = dialog.ClearSearch();
            await UntilAsync(() => dialog.SearchStatus.Text.Length == 0);
            if (!cleared || dialog.SearchBox.Text.Length != 0 || dialog.ClearSearch()
                || dialog.Rows.Values.Count(row => row.Visibility == Visibility.Visible) != OpenBoard.Shell.SettingsCatalog.Entries.Count(entry => entry.Section == dialog.SelectedPage)
                || dialog.SearchStatus.Text.Length != 0)
                throw new InvalidOperationException("Clearing the Settings search did not restore the selected page.");
        }
        finally { dialog.Hide(); await showing; }
        var picked = new AppSettingsDialog(_storePath, "dark", "appearance") { XamlRoot = Content.XamlRoot };
        var pickedShowing = await OpenDialogAsync(picked, "Settings dialog (palette pick)");
        try
        {
            await UntilAsync(() => picked.Rows["appearance"].BorderThickness.Left == 2, 300);
            if (picked.Rows["appearance"].BorderThickness.Left != 2)
                throw new InvalidOperationException("The Settings row picked from the palette is not highlighted.");
            if (picked.SelectedPage != "Appearance")
                throw new InvalidOperationException($"A palette pick opened the {picked.SelectedPage} page, not Appearance.");
        }
        finally { picked.Hide(); await pickedShowing; }
        return "Settings search: rows match the catalog, 'dark' narrows to Appearance, clearing restores, a palette pick is highlighted.";
    }

    // Waits at least `settle` ms, then for the state (slow VMs); the caller's own assertion still reports the failure.
    private static async Task UntilAsync(Func<bool> done, int settle = 0)
    {
        await Task.Delay(settle);
        bool Ready() { try { return done(); } catch (InvalidOperationException) { return false; } } // lookups throw while the board redraws
        for (var clock = global::System.Diagnostics.Stopwatch.StartNew(); !Ready() && clock.ElapsedMilliseconds < 20000;) await Task.Delay(100);
    }

    // The app drops a focus request for a card that is not drawn yet, so ask again until it takes.
    private static Task FocusOnAsync(BoardPage page, string id, int settle, Func<bool>? also = null)
    {
        page.FocusTaskForReturn(id);
        return UntilAsync(() =>
        {
            if (page.KeyboardFocusedTask?.Id == id) return also?.Invoke() ?? true;
            page.FocusTaskForReturn(id);
            return false;
        }, settle);
    }

    /// <summary>Shows the dialog and waits until it is open; the returned task ends when it closes.</summary>
    private static async Task<Task<ContentDialogResult>> OpenDialogAsync(ContentDialog dialog, string what)
    {
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var showing = ShellDialogs.ShowAsync(dialog);
        if (await Task.WhenAny(opened.Task, showing, Task.Delay(30000)) == showing) await showing; // surfaces a ShowAsync error
        if (!opened.Task.IsCompleted) throw new InvalidOperationException($"{what} did not open.");
        return showing;
    }

    private async Task<string> CheckNewModuleCommandAsync()
    {
        OnMenuNewModuleClick(this, new RoutedEventArgs());
        TextBox? field = null;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await Task.Delay(125);
            field = RootFrame.Content is DependencyObject root
                ? Descendants(root).OfType<TextBox>().FirstOrDefault(box => box.Name == "NewModuleBox") : null;
            if (field?.IsLoaded == true) break;
        }
        if (field?.IsLoaded != true || ShellNav.ActiveTab != ProjectPageTab.Modules)
            throw new InvalidOperationException("New module command did not open the module entry field.");
        field.Text = "Unfinished module";
        OnMenuNewModuleClick(this, new RoutedEventArgs());
        if (field.Text != "Unfinished module" || !field.IsLoaded)
            throw new InvalidOperationException("New module command discarded the existing module name.");
        return "New module: command opened the entry field and preserved an existing draft.";
    }

    private static string CheckMarkdownPreview()
    {
        var host = new StackPanel();
        MarkdownPreview.Populate(host, "1. First\n  + Nested\n* [x] Done\n```rust\nlet value = 42;\n```");
        if (host.Children.Count != 4 || host.Children[0] is not TextBlock ordered
            || ordered.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().First().Text != "1. First"
            || host.Children[1] is not TextBlock nested || nested.Margin.Left <= 0
            || host.Children[2] is not StackPanel { Children: [CheckBox { IsChecked: true }, TextBlock check] }
            || check.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().First().Text != "Done")
            throw new InvalidOperationException("Markdown lists or checkboxes were not rendered correctly.");
        var fence = (Border)host.Children[3];
        var layout = (StackPanel)fence.Child;
        var code = (TextBlock)((StackPanel)((ScrollViewer)layout.Children[1]).Content).Children[0];
        if (string.Concat(code.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(run => run.Text)) != "let value = 42;"
            || !code.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Foreground is not null))
            throw new InvalidOperationException("Markdown code highlighting lost text or did not apply color.");
        var copyButton = ((Grid)layout.Children[0]).Children.OfType<Button>().FirstOrDefault();
        if (copyButton is null || Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(copyButton) != "Copy code")
            throw new InvalidOperationException("The code fence has no Copy button named 'Copy code'.");
        MarkdownPreview.Populate(host, "```python\ndef f(): # note\n```");
        var pyCode = (TextBlock)((StackPanel)((ScrollViewer)((StackPanel)((Border)host.Children[0]).Child).Children[1]).Content).Children[0];
        var pyRuns = pyCode.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().ToList();
        if (string.Concat(pyRuns.Select(run => run.Text)) != "def f(): # note"
            || !pyRuns.Any(run => run.Text == "# note" && run.FontStyle == Windows.UI.Text.FontStyle.Italic)
            || !pyRuns.Any(run => run.Text == "def" && run.FontWeight == Microsoft.UI.Text.FontWeights.SemiBold))
            throw new InvalidOperationException("Python code fence lost text or its comment and keyword cues.");
        MarkdownPreview.Populate(host, "#### A **bold** heading\n_italic_ and __bold__\nnormal_identifier");
        if (host.Children.Count != 3 || host.Children[0] is not TextBlock heading
            || !heading.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Text == "bold"
                && run.FontWeight == Microsoft.UI.Text.FontWeights.SemiBold)
            || host.Children[1] is not TextBlock styled
            || !styled.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(run => run.Text == "italic"
                && run.FontStyle == Windows.UI.Text.FontStyle.Italic)
            || host.Children[2] is not TextBlock identifier
            || string.Concat(identifier.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Select(run => run.Text)) != "normal_identifier")
            throw new InvalidOperationException("Markdown headings or underscore emphasis were not rendered correctly.");
        var checklist = new LiveMarkdownNotesControl { Text = "- [ ] a\n- [ ] b" };
        var tickedBox = Descendants(checklist).OfType<CheckBox>().FirstOrDefault(box => box.IsChecked == false)
            ?? throw new InvalidOperationException("Checklist preview has no check boxes.");
        tickedBox.IsChecked = true; // raises Checked, the same event assistive technology and a click both reach
        if (checklist.Text.Replace("\r", "\n") != "- [x] a\n- [ ] b") // the editor stores line breaks as CR
            throw new InvalidOperationException($"Ticking a checklist box did not update the note (text is now '{checklist.Text}').");
        return "Markdown: lists, headings, emphasis, code highlighting, and checklists passed.";
    }

    private async Task<string> CheckPanelAutosaveAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        var otherTitle = "Another smoke task " + Guid.NewGuid().ToString("N");
        board = await Task.Run(() => StoreClient.CreateTask(_storePath, task.LaneId, otherTitle));
        var other = board.Tasks.Single(item => item.Title == otherTitle);
        task = board.Tasks.Single(item => item.Id == task.Id);
        Session.SetBoard(board);
        Session.SelectTask(task);
        TaskPanelPage? panel = null;
        TextBox? title = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            panel = TaskPanelFrame.Content as TaskPanelPage;
            title = panel is null ? null : Descendants(panel).OfType<TextBox>().FirstOrDefault(box => box.Name == "InspectorTitleBox");
            if (title?.Text == task.Title && panel!.IsLoaded) break;
        }
        if (panel is null || title?.Text != task.Title)
            throw new InvalidOperationException("Task panel did not load the selected task.");
        await UntilAsync(() => panel.IsReady, 500);
        var previousWidth = _inspectorPreferredWidth;
        _inspectorPreferredWidth = 420;
        UpdateTaskPanelWidth();
        var resizedWidth = InspectorScrim.Visibility == Visibility.Visible ? TaskPanelHost.Width : TaskPanelColumn.Width.Value;
        if (!InspectorResizeHandle.IsTabStop || resizedWidth < 280 || resizedWidth > 420)
            throw new InvalidOperationException("Task panel resize handle or width constraints are incorrect.");
        var savedWidth = AppPreferences.InspectorWidth;
        try
        {
            AppPreferences.InspectorWidth = _inspectorPreferredWidth;
            if (AppPreferences.InspectorWidth != 420)
                throw new InvalidOperationException("Task panel width did not persist.");
        }
        finally
        {
            AppPreferences.InspectorWidth = savedWidth;
            _inspectorPreferredWidth = previousWidth;
            UpdateTaskPanelWidth();
        }
        await CaptureSelfTestViewAsync("task-panel");
        _panelNames = CheckAutomationNames(RootGrid, "board with task panel");
        title.Text = "Panel autosave";
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            if (!Session.InspectorHasUnsavedChanges && Session.SelectedTask?.Title == "Panel autosave") break;
        }
        if (Session.InspectorHasUnsavedChanges || Session.SelectedTask?.Title != "Panel autosave")
            throw new InvalidOperationException("Task panel autosave did not complete.");
        task = Session.SelectedTask;
        title.Text = "Panel unsaved draft";
        var external = new SaveTaskRequest
        {
            Title = task.Title, Notes = "Panel external edit", Priority = task.Priority, Kind = task.Kind,
            ModuleId = task.ModuleId, DueDate = task.DueDate, LabelIds = task.LabelIds.ToList(), Expected = task,
        };
        await Task.Run(() => StoreClient.SaveTask(_storePath, project.Id, task.Id, external));
        var status = Descendants(panel).OfType<TextBlock>().First(element => element.Name == "PanelStatus");
        for (var attempt = 0; attempt < 80 && !status.Text.Contains("changed elsewhere"); attempt++)
            await Task.Delay(125);
        var reload = Descendants(panel).OfType<Button>().First(element => element.Name == "ReloadTaskButton");
        if (!status.Text.Contains("changed elsewhere") || title.Text != "Panel unsaved draft"
            || !Session.InspectorHasUnsavedChanges || reload.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Task panel did not retain the draft and offer reload after a conflict.");
        var refreshed = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var saved = refreshed.Tasks.Single(item => item.Id == task.Id);
        if (saved.Title != "Panel autosave" || saved.Notes != "Panel external edit")
            throw new InvalidOperationException("Task panel conflict overwrote the external update.");

        if (!TryGetBoardPage(out var boardPage) || boardPage is null)
            throw new InvalidOperationException("Board page was not available for the selection check.");
        if (boardPage.KeyboardAccelerators.Any(key => key.Key == VirtualKey.K && key.Modifiers == VirtualKeyModifiers.Control)
            || boardPage.KeyboardAccelerators.Any(key => (key.Key == VirtualKey.Left || key.Key == VirtualKey.Right)
                && key.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu))
            || !boardPage.KeyboardAccelerators.Any(key => key.Key == VirtualKey.J
                && key.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift)))
            throw new InvalidOperationException("Board shortcuts conflict with shell navigation.");
        await NudgeSelectedTaskLaneAsync(1);
        await MarkSelectedTaskDoneAsync();
        await ArchiveSelectedTaskAsync();
        var afterActions = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var retained = afterActions.Tasks.Single(item => item.Id == task.Id);
        if (retained.LaneId != saved.LaneId || retained.Notes != saved.Notes)
            throw new InvalidOperationException("A task action modified a work item with an unsaved draft.");
        boardPage.SelectTask(other);
        await Task.Delay(300);
        if (Session.SelectedTask?.Id != task.Id || boardPage.SelectedTaskId != task.Id
            || title.Text != "Panel unsaved draft")
            throw new InvalidOperationException("Switching tasks did not preserve the draft and board selection.");
        Session.SelectTask(null);
        await Task.Delay(300);
        if (Session.SelectedTask?.Id != task.Id || title.Text != "Panel unsaved draft"
            || TaskPanelHost.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Closing the selection lost the conflicted task panel draft.");
        // Tab order is document order; the columns put these left to right as Pin, Open editor, Close.
        if (string.Join(",", Descendants(panel).OfType<Button>().Select(element => element.Name)
                .Where(name => name is "PinButton" or "OpenButton" or "CloseButton")) != "PinButton,OpenButton,CloseButton")
            throw new InvalidOperationException("Task panel header buttons are not in left-to-right tab order.");
        var close = Descendants(panel).OfType<Button>().First(element => element.Name == "CloseButton");
        var closePeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(close);
        (closePeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
            as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
            ?? throw new InvalidOperationException("Task panel close button cannot be invoked.")).Invoke();
        await Task.Delay(500);
        if (Session.SelectedTask?.Id != task.Id || title.Text != "Panel unsaved draft"
            || !Session.InspectorHasUnsavedChanges)
            throw new InvalidOperationException("Closing the task panel lost its conflicted draft.");

        async Task RespondToReloadAsync(string response)
        {
            // A dialog that is still closing has the same buttons and ignores the click.
            await UntilAsync(() => !ShellDialogs.IsDialogOpen);
            var reloadPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(reload);
            (reloadPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Reload button cannot be invoked.")).Invoke();
            Button? choice = null;
            for (var attempt = 0; attempt < 160 && choice is null; attempt++)
            {
                await Task.Delay(125);
                choice = ShellDialogs.OpenDialog is { } confirmation
                    ? Descendants(confirmation).OfType<Button>().FirstOrDefault(button => button.Content as string == response)
                    : null;
            }
            if (choice is null) throw new InvalidOperationException($"Reload confirmation button '{response}' was not found.");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(choice);
            (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Reload confirmation cannot be invoked.")).Invoke();
        }

        await RespondToReloadAsync("Cancel");
        await Task.Delay(300);
        if (title.Text != "Panel unsaved draft" || !Session.InspectorHasUnsavedChanges)
            throw new InvalidOperationException("Cancelling reload lost the task panel draft.");
        await RespondToReloadAsync("Discard and reload");
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            if (!Session.InspectorHasUnsavedChanges && title.Text == "Panel autosave"
                && Session.SelectedTask?.Notes == "Panel external edit") break;
        }
        if (Session.InspectorHasUnsavedChanges || title.Text != "Panel autosave"
            || Session.SelectedTask?.Notes != "Panel external edit" || reload.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException($"Reload did not restore the externally saved task: dirty={Session.InspectorHasUnsavedChanges}, title='{title.Text}', notes='{Session.SelectedTask?.Notes}', reload={reload.Visibility}.");
        await CaptureSelfTestViewAsync("task-panel");
        return "Task panel: autosave and conflict protection passed; cancel retained the draft and confirmed reload restored the external update.";
    }

    private async Task<string> CheckEditConflictAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        var context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, project.Id));
        var dialog = new NewTaskDialog(_storePath, project.Id, board, context, task) { XamlRoot = Content.XamlRoot };
        var showing = await OpenDialogAsync(dialog, "Edit task dialog");
        try
        {
            await UntilAsync(() => Descendants((DependencyObject)dialog.Content).OfType<TextBox>().Any(b => b.PlaceholderText == "What needs doing?"), 300);
            var elements = Descendants((DependencyObject)dialog.Content).OfType<FrameworkElement>().ToList();
            var title = elements.OfType<TextBox>().First(box => box.PlaceholderText == "What needs doing?");
            title.Text = "Local unsaved edit";
            var external = new SaveTaskRequest
            {
                Title = task.Title, Notes = "External edit", Priority = task.Priority, Kind = task.Kind,
                ModuleId = task.ModuleId, DueDate = task.DueDate, LabelIds = task.LabelIds.ToList(), Expected = task,
            };
            await Task.Run(() => StoreClient.SaveTask(_storePath, project.Id, task.Id, external));
            var save = Descendants(dialog).OfType<Button>().First(button => button.Content as string == "Save");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(save);
            var invoke = peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Edit task Save button cannot be invoked.");
            invoke.Invoke();
            for (var attempt = 0; attempt < 200 && !elements.OfType<InfoBar>().Any(info => info.IsOpen); attempt++)
                await Task.Delay(125);
            if (showing.IsCompleted || title.Text != "Local unsaved edit"
                || !elements.OfType<InfoBar>().Any(info => info.IsOpen && info.Message.Contains("changed elsewhere")))
                throw new InvalidOperationException("The edit conflict did not preserve the draft and show an error.");
            var refreshed = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var saved = refreshed.Tasks.Single(item => item.Id == task.Id);
            if (saved.Title != task.Title || saved.Notes != "External edit")
                throw new InvalidOperationException("The edit conflict overwrote external changes.");
            return "Edit task: external-change conflict preserved both the saved update and the unsaved draft.";
        }
        finally
        {
            if (!showing.IsCompleted) dialog.Hide();
            await showing;
        }
    }

    private async Task<string> CheckNotesSwapAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var task = board.Tasks.OrderByDescending(item => item.Number).First();
        Session.SetBoard(board);
        Session.SelectTask(task);
        TaskPanelPage? panel = null;
        for (var attempt = 0; attempt < 80; attempt++)
        {
            await Task.Delay(125);
            panel = TaskPanelFrame.Content as TaskPanelPage;
            if (panel is not null && panel.IsLoaded && Descendants(panel).OfType<TextBox>().Any(box => box.Name == "InspectorTitleBox")) break;
        }
        var notes = panel is null ? null : Descendants(panel).OfType<LiveMarkdownNotesControl>().FirstOrDefault()
            ?? throw new InvalidOperationException("Task panel notes control not found.");
        var other = Descendants(panel!).OfType<TextBox>().First(box => box.Name == "InspectorTitleBox");
        await UntilAsync(() => panel!.IsReady); // the panel load must not overwrite the notes
        notes!.Text = "Notes **preview** check";
        await UntilAsync(() => notes.EditorBox.Visibility == Visibility.Visible && notes.PreviewBox.Visibility == Visibility.Visible, 300);
        if (notes.EditorBox.Visibility != Visibility.Visible || notes.PreviewBox.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Unfocused notes did not show the editor and the formatted preview.");
        notes.EditorBox.Focus(FocusState.Keyboard);
        await UntilAsync(() => notes.PreviewBox.Visibility == Visibility.Collapsed);
        if (notes.EditorBox.Visibility != Visibility.Visible || notes.PreviewBox.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Focusing the editor did not hide the preview.");
        other.Focus(FocusState.Programmatic);
        await UntilAsync(() => notes.EditorBox.Visibility == Visibility.Visible && notes.PreviewBox.Visibility == Visibility.Visible, 400);
        if (notes.EditorBox.Visibility != Visibility.Visible || notes.PreviewBox.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Leaving the editor did not return to the preview.");
        var text = "Swapped notes " + Guid.NewGuid().ToString("N");
        notes.EditorBox.Text = text;
        string? saved = null;
        for (var attempt = 0; attempt < 200 && saved != text; attempt++)
        {
            await Task.Delay(150);
            var reloaded = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            saved = reloaded.Tasks.FirstOrDefault(item => item.Id == task.Id)?.Notes;
        }
        if (saved != text)
            throw new InvalidOperationException("Notes edited after the preview/editor swap were not autosaved.");
        return "Notes: editor always visible; preview shows when unfocused; autosave still works.";
    }

    private async Task<string> CheckFullScreenAsync()
    {
        var kind = () => AppWindow.Presenter.Kind;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        ToggleFullScreen();
        await UntilAsync(() => kind() == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen && ShellMenuBar.ActualHeight > 0, 500);
        if (kind() != Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen || ShellMenuBar.ActualHeight <= 0)
            throw new InvalidOperationException($"Full screen: presenter {kind()}, menu bar height {ShellMenuBar.ActualHeight}.");
        ToggleFullScreen();
        await UntilAsync(() => kind() == Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped && Math.Abs(AppWindow.Position.X - position.X) <= 2 && Math.Abs(AppWindow.Position.Y - position.Y) <= 2
            && Math.Abs(AppWindow.Size.Width - size.Width) <= 2 && Math.Abs(AppWindow.Size.Height - size.Height) <= 2, 500);
        var after = (AppWindow.Position, AppWindow.Size);
        if (kind() != Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped
            || Math.Abs(after.Position.X - position.X) > 2 || Math.Abs(after.Position.Y - position.Y) > 2
            || Math.Abs(after.Size.Width - size.Width) > 2 || Math.Abs(after.Size.Height - size.Height) > 2
            || !AppWindow.TitleBar.ExtendsContentIntoTitleBar)
            throw new InvalidOperationException(
                $"Full screen exit: presenter {kind()}, was {position.X},{position.Y} {size.Width}x{size.Height}, now {after.Position.X},{after.Position.Y} {after.Size.Width}x{after.Size.Height}, extends={AppWindow.TitleBar.ExtendsContentIntoTitleBar}.");
        var overlapped = (Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter;
        overlapped.Maximize();
        await UntilAsync(() => AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized }, 500);
        ToggleFullScreen();
        await UntilAsync(() => kind() == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen, 500);
        ToggleFullScreen();
        await UntilAsync(() => AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized }, 500);
        var state = (AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter)?.State;
        if (state != Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
            throw new InvalidOperationException($"Full screen from maximized came back as {state}.");
        ((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).Restore();
        await UntilAsync(() => AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Restored }, 300);
        return "Full screen: F11 toggle keeps the menu bar, restores size and position, and returns to maximized.";
    }

    private string CheckTitleBarRegions()
    {
        var scale = RootGrid.XamlRoot.RasterizationScale;
        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        var passthrough = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
        bool InPassthrough(double x, double y) => passthrough.Any(rect =>
            x * scale >= rect.X && x * scale < rect.X + rect.Width && y * scale >= rect.Y && y * scale < rect.Y + rect.Height);
        var menuBounds = ShellMenuBar.TransformToVisual(RootGrid).TransformBounds(
            new Windows.Foundation.Rect(0, 0, ShellMenuBar.ActualWidth, ShellMenuBar.ActualHeight));
        var detail = $"{passthrough.Length} passthrough rect(s)";
        if (passthrough.Length == 0)
            return "Title bar: WinUI reported no passthrough regions through InputNonClientPointerSource, so menu clickability and drag area could not be verified automatically.";
        if (!InPassthrough(menuBounds.X + 20, menuBounds.Y + menuBounds.Height / 2))
            throw new InvalidOperationException($"Menu bar is not a passthrough region ({detail}).");
        var emptyX = Math.Min(RootGrid.ActualWidth - 200, menuBounds.Right + 160);
        if (InPassthrough(emptyX, 10))
            throw new InvalidOperationException($"Empty title-bar space is not a drag region ({detail}).");
        return $"Title bar: menu bar is a passthrough region and empty title-bar space stays draggable ({detail}).";
    }

    private async Task<string> CheckNewTaskDialogAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var context = await Task.Run(() => StoreClient.LoadProjectContext(_storePath, project.Id));
        var dialog = new NewTaskDialog(_storePath, project.Id, board, context) { XamlRoot = Content.XamlRoot };
        var showing = await OpenDialogAsync(dialog, "New task dialog");
        try
        {
            await UntilAsync(() => ((NewTaskDialog)dialog).Notes.EditorBox.ActualHeight >= 70, 300);
            await UntilAsync(() => FocusManager.GetFocusedElement(dialog.XamlRoot) is TextBox { PlaceholderText: "What needs doing?" });
            await CaptureSelfTestViewAsync("new-task", (UIElement)dialog.Content);
            if (dialog.Content is not FrameworkElement host || host.ActualWidth <= 0)
                throw new InvalidOperationException("New task dialog content has no width.");
            if (host.ActualWidth > dialog.XamlRoot.Size.Width)
                throw new InvalidOperationException("New task content is wider than the window.");
            var elements = Descendants(host).OfType<FrameworkElement>().ToList();
            var close = elements.OfType<Button>().FirstOrDefault(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Close dialog");
            if (close is null || !InsideHorizontalBounds(close, host))
                throw new InvalidOperationException("New task close button is missing or clipped.");
            var pickers = ((NewTaskDialog)dialog).PickerButtons.ToList();
            if (!ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), elements.OfType<TextBox>().FirstOrDefault(box => box.PlaceholderText == "What needs doing?")))
                throw new InvalidOperationException("New task title field does not have focus on open.");
            if (((NewTaskDialog)dialog).BodyScroll is { ScrollableHeight: > 1 } unfocusedBody)
                throw new InvalidOperationException($"New task dialog needs scrolling while unfocused at {dialog.XamlRoot.Size.Width:F0}x{dialog.XamlRoot.Size.Height:F0} (overflow {unfocusedBody.ScrollableHeight:F0}px).");
            if (((NewTaskDialog)dialog).Notes.EditorBox.ActualHeight < 70)
                throw new InvalidOperationException("New task notes box is shorter than about three lines.");
            ((NewTaskDialog)dialog).Notes.EditorBox.Focus(FocusState.Programmatic);
            await UntilAsync(() => ((NewTaskDialog)dialog).Notes.ToolbarVisible);
            await UntilAsync(() => ((NewTaskDialog)dialog).Notes.ToolButtons.Where(b => b.Visibility == Visibility.Visible).All(b => InsideHorizontalBounds(b, host)), 300); // then let the toolbar lay out
            elements = Descendants(host).OfType<FrameworkElement>().ToList(); // toolbar buttons are only realized once shown
            if (!((NewTaskDialog)dialog).Notes.ToolbarVisible)
                throw new InvalidOperationException("Markdown toolbar did not appear when the notes got focus.");
            // The overflow button appears only when tools genuinely do not fit, so assert that
            // contract rather than its presence, and that nothing on show is clipped.
            var toolbar = ((NewTaskDialog)dialog).Notes.ToolButtons;
            var toolbarMore = toolbar[^1];
            var hiddenTools = toolbar.Take(toolbar.Count - 1).Count(item => item.Visibility != Visibility.Visible);
            if (toolbarMore.Visibility == Visibility.Visible && hiddenTools == 0)
                throw new InvalidOperationException($"Markdown toolbar shows the overflow button with nothing to overflow: host={host.ActualWidth}.");
            if (toolbarMore.Visibility != Visibility.Visible && hiddenTools > 0)
                throw new InvalidOperationException($"Markdown toolbar hid {hiddenTools} tool(s) without showing the overflow button: host={host.ActualWidth}.");
            foreach (var item in toolbar.Where(item => item.Visibility == Visibility.Visible))
            {
                if (!InsideHorizontalBounds(item, host))
                    throw new InvalidOperationException($"Markdown toolbar button '{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item)}' is clipped: host={host.ActualWidth}.");
            }
            var previewNotes = ((NewTaskDialog)dialog).Notes;
            var wasPreviewing = AppPreferences.NotesPreviewWhileEditing;
            try
            {
                previewNotes.Text = "preview **check**";
                previewNotes.SetPreviewWhileEditingForTest(true);
                previewNotes.EditorBox.Focus(FocusState.Programmatic);
                await UntilAsync(() => previewNotes.PreviewBox.Visibility == Visibility.Visible);
                if (previewNotes.PreviewBox.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Preview while editing is on but the preview is hidden while the editor has focus.");
                previewNotes.SetPreviewWhileEditingForTest(false);
                await UntilAsync(() => previewNotes.PreviewBox.Visibility == Visibility.Collapsed);
                if (previewNotes.PreviewBox.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Preview while editing is off but the preview shows while the editor has focus.");
            }
            finally
            {
                previewNotes.SetPreviewWhileEditingForTest(wasPreviewing);
                previewNotes.Text = "";
            }
            if (pickers.Count != 6)
                throw new InvalidOperationException($"Expected six task property dropdowns, found {pickers.Count}.");
            var titleField = elements.OfType<TextBox>().FirstOrDefault(box => box.PlaceholderText == "What needs doing?");
            var surface = ObTheme.DialogSurface(dialog.RequestedTheme);
            if (titleField?.Foreground is not SolidColorBrush textBrush || Contrast(textBrush.Color, surface) < 4.5)
                throw new InvalidOperationException("New task title field has insufficient contrast.");
            foreach (var picker in pickers)
            {
                if (picker.ActualWidth < 40 || !InsideHorizontalBounds(picker, host))
                    throw new InvalidOperationException("A task property dropdown is missing or clipped.");
            }
            var notes = elements.OfType<TextBox>().First(box => box.AcceptsReturn);
            var calendar = ((NewTaskDialog)dialog).DueCalendar;
            var primary = Descendants(dialog).OfType<Button>().FirstOrDefault(button => button.Content as string == "Create")
                ?? throw new InvalidOperationException("New task Create button was not found.");
            if (primary.Background is SolidColorBrush primaryFill && primaryFill.Color.A == 255
                && Descendants(primary).OfType<TextBlock>().FirstOrDefault(label => label.Foreground is SolidColorBrush)?.Foreground is SolidColorBrush primaryInk
                && Contrast(primaryInk.Color, primaryFill.Color) < 4.5)
                throw new InvalidOperationException("New task Create button has insufficient text contrast.");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(primary);
            var invoke = peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("New task Create button cannot be invoked.");
            var title = "UI smoke " + Guid.NewGuid().ToString("N");
            titleField.Text = title;
            notes.Text = "Smoke test notes";
            notes.Select(0, 5);
            var boldButton = elements.OfType<Button>().First(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Bold (Ctrl+B)");
            var boldPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(boldButton);
            (boldPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Markdown bold button cannot be invoked.")).Invoke();
            if (notes.Text != "**Smoke** test notes" || notes.SelectedText != "Smoke")
                throw new InvalidOperationException("Markdown toolbar did not format the selected text.");
            notes.Undo();
            if (notes.Text != "Smoke test notes")
                throw new InvalidOperationException("Markdown toolbar formatting could not be undone.");
            notes.Text = "First\nSecond";
            notes.Select(0, notes.Text.Length);
            var listButton = elements.OfType<Button>().First(button =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Numbered list");
            var listPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(listButton);
            (listPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Markdown numbered-list button cannot be invoked.")).Invoke();
            if (notes.Text.Replace("\r\n", "\n").Replace('\r', '\n') != "1. First\n2. Second")
                throw new InvalidOperationException($"Markdown toolbar did not format multiple selected lines: {notes.Text.Replace("\r", "<CR>").Replace("\n", "<LF>")}");
            notes.Undo();
            if (notes.Text.Replace("\r\n", "\n").Replace('\r', '\n') != "First\nSecond")
                throw new InvalidOperationException("Markdown list formatting could not be undone.");
            notes.Text = "Smoke test notes";
            titleField.Text = string.Empty;
            invoke.Invoke();
            await UntilAsync(() => showing.IsCompleted || !string.IsNullOrEmpty(titleField.Description?.ToString()));
            if (showing.IsCompleted || string.IsNullOrEmpty(titleField.Description?.ToString()))
                throw new InvalidOperationException("An empty title was not rejected in the dialog.");
            titleField.Text = title;
            var afterInvalid = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            if (afterInvalid.Tasks.Count != board.Tasks.Count)
                throw new InvalidOperationException("Invalid task submission changed the store.");
            calendar.SelectedDates.Add(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero));
            ((NewTaskDialog)dialog).PriorityPicker.Select("high");
            ((NewTaskDialog)dialog).TypePicker.Select("bug");
            ((NewTaskDialog)dialog).SubmitFromTitle(); // what Enter in the title field runs
            if (await Task.WhenAny(showing, Task.Delay(30000)) != showing || await showing != ContentDialogResult.Primary)
                throw new InvalidOperationException("New task did not complete after a valid submission.");
            var savedBoard = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var saved = savedBoard.Tasks.SingleOrDefault(task => task.Id == dialog.SavedTask?.Id);
            if (saved is null || saved.Title != title || saved.Notes != "Smoke test notes"
                || saved.DueDate != "2026-12-05" || saved.Priority != "high" || saved.Kind != "bug")
                throw new InvalidOperationException("New task fields were not saved correctly.");
            return $"New task ({dialog.RequestedTheme}, window {dialog.XamlRoot.Size.Width:F0}px): close button and {pickers.Count} property dropdowns fit; title focus, text contrast, title validation, calendar due date, and Enter-in-title creation passed.";
        }
        finally
        {
            if (!showing.IsCompleted) dialog.Hide();
            await showing;
        }
    }

    // Composites a translucent foreground over the background, then defers to the shared WCAG helper.
    private static double Contrast(Windows.UI.Color foreground, Windows.UI.Color background)
    {
        var flat = FocusRing.Over(foreground, background);
        return OpenBoard.Shell.Contrast.Ratio(flat.R, flat.G, flat.B, background.R, background.G, background.B);
    }

    /// <summary>Focus ring tokens as the controls resolve them at runtime: accent ring, no black/white, 3:1 on its surface, tier margin.</summary>
    private async Task<string> CheckFocusVisualsAsync()
    {
        var project = _projects[0];
        await UiThread.InvokeAsync(DispatcherQueue, () => OpenProject(project, tab: ProjectPageTab.Board));
        BoardPage? page = null;
        for (var attempt = 0; attempt < 200 && page is null; attempt++)
        {
            await Task.Delay(150);
            if (TryGetBoardPage(out var found) && found is { HasLoadedBoard: true }) page = found;
        }
        if (page is null) throw new InvalidOperationException("No board page for the focus visuals check.");
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var title = "FV " + Guid.NewGuid().ToString("N")[..6];
        board = await Task.Run(() => StoreClient.CreateTask(_storePath, board.Lanes[0].Id, title));
        var createdId = board.Tasks.Single(task => task.Title == title).Id;
        Session.SetBoard(board);
        Session.SetBoardListView(false);
        await UntilAsync(() => Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => i.IsCard && i.IsLoaded && i.TaskId == createdId), 500);
        var theme = RootGrid.ActualTheme;
        var shell = ObTheme.ShellBase(theme);
        var ring = FocusRing.RingBrush(theme) ?? throw new InvalidOperationException("ObFocusRingBrush is missing.");
        var host = new Grid { Background = ObTheme.Brush(shell), RequestedTheme = theme, IsHitTestVisible = false };
        Grid.SetRowSpan(host, 10);
        Grid.SetColumnSpan(host, 10);
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(20) };
        host.Children.Add(stack);
        var picker = PropertyPicker.Choice("Probe", [("A", "a", () => null)], "a");
        var tab = new ToggleButton { Content = "Tab", Style = (Style)Application.Current.Resources["InspectorTabStyle"] };
        Control[] added =
        [
            new Button { Content = "Subtle", Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"] },
            new Button { Content = "Toolbar", Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"] },
            new Button { Content = "Accent", Style = (Style)Application.Current.Resources["ObAccentButtonStyle"] },
            tab, new ComboBox { Items = { "One" }, SelectedIndex = 0, Style = (Style)Application.Current.Resources["OpenBoardFieldComboStyle"] }, picker.Button,
        ];
        foreach (var control in added) stack.Children.Add(control);
        RootGrid.Children.Add(host);
        var palette = new CommandPaletteDialog(_storePath, true) { XamlRoot = Content.XamlRoot };
        Task? paletteShowing = null;
        try
        {
            host.UpdateLayout();
            await Task.Delay(100);
            var laneSurface = FocusRing.Over(ObTheme.LaneColor(theme), shell);
            var cardSurface = ObTheme.CardFill(theme);
            var sidebarProject = ShellNav.ActiveProject ?? _projects[0];
            var sidebarStops = ObChrome.SidebarBackground(sidebarProject, theme).GradientStops.Select(stop => stop.Color).ToList();
            // (name, control, item tier, surface colours it sits on)
            var cases = new List<(string Name, Control Control, bool Item, Windows.UI.Color[] Surfaces)>
            {
                ("subtle", added[0], false, [shell]), ("toolbar", added[1], false, [shell]), ("accent", added[2], false, [shell]),
                ("inspector tab", tab, false, [shell]),
                ("combo box", added[4], false, [shell]), ("drop-down button", picker.Button, false, [shell]),
            };
            // Selection vs focus: a selected card always shows the left bar and exposes UIA SelectionItem; bar, outline and ring stay distinguishable.
            async Task CheckSelectionAsync(string what)
            {
                BoardFocusItem Find(string id)
                {
                    var host = Descendants(RootFrame).OfType<FrameworkElement>().First(h => h.Name == (what == "list row" ? "ListHost" : "LanesHost")); // the other layout keeps hidden items
                    return Descendants(host).OfType<BoardFocusItem>().FirstOrDefault(i => i.TaskId == id && i.IsLoaded && i.ActualHeight > 0)
                        ?? throw new InvalidOperationException($"{what}: card not found (host items {Descendants(host).OfType<BoardFocusItem>().Count()}, with id {Descendants(host).OfType<BoardFocusItem>().Count(i => i.TaskId == id)}, loaded {Descendants(host).OfType<BoardFocusItem>().Count(i => i.TaskId == id && i.IsLoaded)}, host visible {host.Visibility}).");
                }
                Border Bar(BoardFocusItem i) => Descendants((Border)i.Content).OfType<Border>().First(b => b.Tag as string == "SelectionBar");
                var task = (TaskSummary)((Border)FindCard().Content).Tag;
                var peerOf = (BoardFocusItem i) => (Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider?)Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(i)
                    .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.SelectionItem);
                ResetInspectorDirty(); Session.SelectTask(null); ActiveBoardPage?.ClearTaskSelection(); // a spurious panel autosave would re-select; the page highlight can outlive a session already at null
                await UntilAsync(() => Bar(Find(task.Id)).Visibility == Visibility.Collapsed, 300); // the selection reaches the page asynchronously
                var item = Find(task.Id);
                if (Bar(item).Visibility != Visibility.Collapsed) throw new InvalidOperationException($"{what}: selection bar visible while not selected.");
                if (peerOf(item) is not { IsSelected: false }) throw new InvalidOperationException($"{what}: SelectionItem missing or IsSelected true while not selected.");
                Session.SelectTask(task);
                await UntilAsync(() => Find(task.Id) is var it && Bar(it).Visibility == Visibility.Visible && peerOf(it) is { IsSelected: true } && ((Border)it.Content).BorderThickness.Left == 2, 500);
                item = Find(task.Id);
                var bar = Bar(item);
                var outline = (Border)item.Content;
                if (bar.Visibility != Visibility.Visible || peerOf(item) is not { IsSelected: true }) throw new InvalidOperationException($"{what}: selected but bar/IsSelected not set (bar={bar.Visibility}, peer={peerOf(item)?.IsSelected}, stroke={outline.BorderThickness.Left}, item={item.IsSelectedItem}, matches={Descendants(RootFrame).OfType<BoardFocusItem>().Count(i => i.TaskId == task.Id)}, sel={Session.SelectedTask?.Id == task.Id}).");
                if (outline.BorderThickness.Left != 2) throw new InvalidOperationException($"{what}: selected outline missing.");
                item.Inner!.Focus(FocusState.Programmatic);
                await Task.Delay(150);
                await FocusOnAsync(page, task.Id, 200, () => Find(task.Id) is var it && Bar(it).Visibility == Visibility.Visible && ((Border)it.Content).BorderThickness.Left == 1);
                item = Find(task.Id);
                if (page.KeyboardFocusedTask?.Id != task.Id) throw new InvalidOperationException($"{what}: did not take keyboard focus.");
                if (Bar(item).Visibility != Visibility.Visible) throw new InvalidOperationException($"{what}: bar hidden while selected and focused.");
                if (((Border)item.Content).BorderThickness.Left != 1) throw new InvalidOperationException($"{what}: outline shown with the focus ring (two rings).");
                if (item.FocusVisualMargin.Left != -4) throw new InvalidOperationException($"{what}: ring margin {item.FocusVisualMargin.Left}, expected -4.");
                var barColor = ((SolidColorBrush)Bar(item).Background).Color;
                var ratio = OpenBoard.Shell.Contrast.Ratio(barColor.R, barColor.G, barColor.B, ObTheme.CardFill(theme).R, ObTheme.CardFill(theme).G, ObTheme.CardFill(theme).B);
                if (ratio < 3.0) throw new InvalidOperationException($"{what}: selection bar contrast {ratio:0.00} < 3:1 ({theme}).");
                // One indicator for programmatic focus too (dialog close, focus restore): stroke hidden, bar kept; pointer keeps the stroke.
                var away = Descendants(SidebarNavList).OfType<Button>().First();
                for (var attempt = 0; attempt < 3 && item.FocusState is not (FocusState.Programmatic or FocusState.Keyboard); attempt++)
                {
                    away.Focus(FocusState.Programmatic); // focus must leave the item for a new focus state to register
                    await Task.Delay(150);
                    item.Focus(FocusState.Programmatic);
                    await Task.Delay(150);
                }
                if (item.FocusState is FocusState.Programmatic or FocusState.Keyboard) // WinUI sometimes reports Pointer for Focus(Programmatic); then there is no ring to test
                {
                await UntilAsync(() => ((Border)item.Content).BorderThickness.Left == 1);
                    if (((Border)item.Content).BorderThickness.Left != 1) throw new InvalidOperationException($"{what}: {item.FocusState} focus still draws the selected stroke (double border).");
                    if (Bar(item).Visibility != Visibility.Visible) throw new InvalidOperationException($"{what}: bar hidden under {item.FocusState} focus.");
                    if (item.FocusVisualMargin.Left != -4) throw new InvalidOperationException($"{what}: ring margin {item.FocusVisualMargin.Left}, expected -4.");
                    away.Focus(FocusState.Programmatic);
                    await UntilAsync(() => ((Border)item.Content).BorderThickness.Left == 2, 150);
                    if (((Border)item.Content).BorderThickness.Left != 2) throw new InvalidOperationException($"{what}: stroke did not return after focus left.");
                }
                else Console.WriteLine($"selection ({what}): programmatic focus reported {item.FocusState}; ring check skipped");
                item.Focus(FocusState.Pointer);
                await UntilAsync(() => ((Border)item.Content).BorderThickness.Left == 2, 150);
                if (((Border)item.Content).BorderThickness.Left != 2) throw new InvalidOperationException($"{what}: pointer focus lost the selected stroke.");
                item.Inner!.Focus(FocusState.Programmatic);
                await Task.Delay(150);
                Session.SelectTask(null);
                await UntilAsync(() => Bar(Find(task.Id)).Visibility == Visibility.Collapsed, 400);
                if (Bar(Find(task.Id)).Visibility != Visibility.Collapsed) throw new InvalidOperationException($"{what}: bar still visible after deselect.");
                if (Descendants(RootFrame).OfType<BoardFocusItem>().FirstOrDefault(i => !i.IsCard) is { } header
                    && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(header).GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.SelectionItem) is not null)
                    throw new InvalidOperationException($"{what}: lane header exposes SelectionItem.");
                Console.WriteLine($"selection bar ({what}): {bar.Width}x{bar.Height} contrast {ratio:0.00}");
            }
            // Selecting a task can rebuild the board, so look the card up again afterwards.
            BoardFocusItem FindCard() => Descendants(RootFrame).OfType<BoardFocusItem>().FirstOrDefault(item => item.IsCard && item.IsLoaded)
                ?? throw new InvalidOperationException("No board card to check.");
            Session.SelectTask((TaskSummary)((Border)FindCard().Content).Tag);
            await UntilAsync(() => FindCard().IsSelectedItem, 500);
            var card = FindCard();
            var lane = Descendants(RootFrame).OfType<BoardFocusItem>().First(item => !item.IsCard);
            cases.Add(("board card", card, true, [cardSurface]));
            cases.Add(("lane header", lane, true, [laneSurface]));

            // One ring: a keyboard-focused selected card drops its selected stroke; pointer focus keeps it.
            var cardBorder = (Border)card.Content;
            card.Focus(FocusState.Pointer);
            await UntilAsync(() => cardBorder.BorderThickness.Left == 2, 150);
            var selectedStroke = cardBorder.BorderBrush;
            var selectedThickness = cardBorder.BorderThickness.Left;
            if (selectedThickness != 2) throw new InvalidOperationException($"Selected card stroke is {selectedThickness}px, expected 2.");
            card.Focus(FocusState.Pointer);
            await UntilAsync(() => cardBorder.BorderThickness.Left == 2, 150);
            if (cardBorder.BorderThickness.Left != 2) throw new InvalidOperationException("Pointer-focused selected card lost its selected stroke.");
            card.Inner!.Focus(FocusState.Programmatic); // focus must move off the card for a keyboard focus change to register
            await Task.Delay(150);
            await FocusOnAsync(page, ((TaskSummary)cardBorder.Tag).Id, 150, () => cardBorder.BorderThickness.Left == 1);
            if (page.KeyboardFocusedTask?.Id != ((TaskSummary)cardBorder.Tag).Id) throw new InvalidOperationException($"Card did not take keyboard focus (focus={card.FocusState}).");
            if (cardBorder.BorderThickness.Left != 1 || ReferenceEquals(cardBorder.BorderBrush, selectedStroke))
                throw new InvalidOperationException($"Keyboard-focused selected card still draws its selected stroke ({cardBorder.BorderThickness.Left}px): two rings.");
            var moved = card.Inner is { } inner && inner.Focus(FocusState.Keyboard);
            await UntilAsync(() => cardBorder.BorderThickness.Left == 2, 150);
            if (cardBorder.BorderThickness.Left != 2) throw new InvalidOperationException($"Selected stroke did not return after focus left the card. cardFocus={card.FocusState} kbd={card.KeyboardFocused} moved={moved} inner={card.Inner?.FocusState}");
            Session.SelectTask(null);
            await Task.Delay(200);
            await CheckSelectionAsync("board card");
            if (Descendants(SidebarProjects).OfType<ListViewItem>().FirstOrDefault() is { } projectRow)
                cases.Add(("sidebar project row", projectRow, true, sidebarStops.ToArray()));
            if (Descendants(SidebarNavList).OfType<Button>().FirstOrDefault() is { } navButton)
                cases.Add(("sidebar nav button", navButton, false, sidebarStops.ToArray()));

            // The real command palette: its result rows (items) and the dialog's own Run button (control).
            paletteShowing = await OpenDialogAsync(palette, "Palette");
            List<DependencyObject> PopupTrees() => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Select(popup => popup.Child).Where(child => child is not null).SelectMany(child => Descendants(child).Prepend(child)).ToList();
            await UntilAsync(() => PopupTrees().OfType<ListViewItem>().Any(item => item.ActualHeight > 0));
            var popupTrees = PopupTrees();
            var paletteRow = popupTrees.OfType<ListViewItem>().FirstOrDefault(item => item.ActualHeight > 0) ?? throw new InvalidOperationException("No palette row to check.");
            var runButton = popupTrees.OfType<Button>().FirstOrDefault(button => button.Name == "PrimaryButton") ?? throw new InvalidOperationException("No dialog button to check.");
            cases.Add(("palette row", paletteRow, true, [shell]));
            cases.Add(("dialog button", runButton, false, [shell]));

            Session.SetBoardListView(true);
            await UntilAsync(() => Descendants(RootFrame).OfType<StackPanel>().Any(h => h.Name == "ListHost" && Descendants(h).OfType<BoardFocusItem>().Any(i => i.IsCard)), 500);
            if (Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "ListHost") is { } listHost
                && Descendants(listHost).OfType<BoardFocusItem>().FirstOrDefault(item => item.IsCard) is { } row)
                cases.Add(("list row", row, true, [cardSurface]));
            else throw new InvalidOperationException("No list row to check.");

            await CheckSelectionAsync("list row");
            Session.SelectTask(null);
            await Task.Delay(200);

            var plain = new[] { Windows.UI.Color.FromArgb(255, 0, 0, 0), Windows.UI.Color.FromArgb(255, 255, 255, 255) };
            foreach (var (name, control, item, surfaces) in cases)
            {
                var elementTheme = control.ActualTheme;
                var expected = (FocusRing.RingBrush(elementTheme) ?? throw new InvalidOperationException("No ring brush.")).Color;
                if (control.FocusVisualPrimaryBrush is not SolidColorBrush primary)
                    throw new InvalidOperationException($"{name}: FocusVisualPrimaryBrush is {control.FocusVisualPrimaryBrush?.GetType().Name ?? "null"}, not a SolidColorBrush.");
                if (primary.Color != expected)
                    throw new InvalidOperationException($"{name}: focus ring {primary.Color} is not ObFocusRingBrush {expected}.");
                if (plain.Any(c => c.R == primary.Color.R && c.G == primary.Color.G && c.B == primary.Color.B) || primary.Color.A != 255)
                    throw new InvalidOperationException($"{name}: focus ring {primary.Color} is black, white or translucent (the Fluent default).");
                if (control.FocusVisualSecondaryBrush is not SolidColorBrush secondary || secondary.Color != FocusRing.RingBrushInner(elementTheme))
                    throw new InvalidOperationException($"{name}: secondary focus brush does not match ObFocusRingInnerBrush.");
                const double margin = -4.0; // items and controls share the ring geometry: a 2px gap makes focus visible by offset, not colour alone (WCAG 1.4.1)
                var thin = control.FocusVisualSecondaryThickness;
                if (item && (thin.Left != 0 || thin.Top != 0 || thin.Right != 0 || thin.Bottom != 0))
                    throw new InvalidOperationException($"{name}: item tier must have no inner focus line (secondary thickness {thin.Left}).");
                if (!item && thin.Left == 0) throw new InvalidOperationException($"{name}: control tier lost its inner focus line.");
                var m = control.FocusVisualMargin;
                if (m.Left != margin || m.Top != margin || m.Right != margin || m.Bottom != margin)
                    throw new InvalidOperationException($"{name}: FocusVisualMargin is {m.Left},{m.Top},{m.Right},{m.Bottom}, expected {margin} ({(item ? "item" : "control")} tier).");
                if (m.Left > -2 || control.FocusVisualPrimaryThickness.Left < 2)
                    throw new InvalidOperationException($"{name}: focus indicator relies on colour alone (margin {m.Left}, thickness {control.FocusVisualPrimaryThickness.Left}); need offset <= -2 and thickness >= 2.");
                if (!control.UseSystemFocusVisuals) throw new InvalidOperationException($"{name}: UseSystemFocusVisuals is off.");
                foreach (var surface in surfaces.Concat(FocusRing.Surfaces(elementTheme).Select(u => Windows.UI.Color.FromArgb(255, (byte)(u >> 16), (byte)(u >> 8), (byte)u))))
                {
                    var ratio = OpenBoard.Shell.Contrast.Ratio(primary.Color.R, primary.Color.G, primary.Color.B, surface.R, surface.G, surface.B);
                    if (ratio < 3.0) throw new InvalidOperationException($"{name}: focus ring {primary.Color} is {ratio:0.00}:1 on {surface}, under 3:1.");
                }
            }

            // Shared hover/pressed fill, dialog field focus indicator and combo hover, in BOTH themes (static tokens, so it does not depend on the running theme).
            double Ratio(Windows.UI.Color a, Windows.UI.Color b) => OpenBoard.Shell.Contrast.Ratio(a.R, a.G, a.B, b.R, b.G, b.B);
            var hoverReport = new List<string>();
            foreach (var t in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                var dict = FocusRing.FindThemeDictionary(Application.Current.Resources, t.ToString()) ?? throw new InvalidOperationException($"{t}: theme dictionary missing.");
                if (!dict.TryGetValue("ObHoverFillBrush", out var hb) || hb is not SolidColorBrush hover || !dict.TryGetValue("ObPressedFillBrush", out var pb) || pb is not SolidColorBrush pressed)
                    throw new InvalidOperationException($"{t}: ObHoverFillBrush / ObPressedFillBrush missing.");
                if (hover.Color != ObTheme.ControlHover(t) || pressed.Color != ObTheme.ControlPressed(t))
                    throw new InvalidOperationException($"{t}: hover/pressed tokens {hover.Color}/{pressed.Color} differ from ObTheme.ControlHover/ControlPressed.");
                var cardRest = ObTheme.CardFill(t);
                var cardHover = ObTheme.CardFillHover(t);
                if (cardHover == cardRest) throw new InvalidOperationException($"{t}: card hover fill equals the resting fill.");
                var text = FocusRing.Over(ObTheme.PageText(t), cardHover);
                var muted = FocusRing.Over(ObTheme.MutedText(t), cardHover);
                var textRatio = Ratio(text, cardHover);
                var mutedRatio = Ratio(muted, cardHover);
                var pressedText = Ratio(ObTheme.PageText(t), FocusRing.Over(ObTheme.ControlPressed(t), cardRest));
                if (textRatio < 4.5 || mutedRatio < 4.5 || pressedText < 4.5)
                    throw new InvalidOperationException($"{t}: text on hover fill {textRatio:0.00}, muted {mutedRatio:0.00}, pressed {pressedText:0.00}; need 4.5:1.");
                var step = Ratio(cardHover, cardRest);
                if (step < 1.05) throw new InvalidOperationException($"{t}: hover fill is not distinguishable from rest ({step:0.00}:1).");
                // Dialog fields: visible rest border, single accent focus indicator, both >= 3:1 on the field fill and the dialog surface.
                var surface = ObTheme.DialogSurface(t);
                var fieldFill = ObTheme.DialogFieldFill(t);
                var box = new TextBox();
                DialogChrome.StyleField(box, t);
                var ringColor = (box.Resources["TextControlBorderBrushFocused"] as SolidColorBrush ?? throw new InvalidOperationException($"{t}: field has no focused border brush.")).Color;
                if (ringColor != FocusRing.RingBrush(t)!.Color) throw new InvalidOperationException($"{t}: field focus colour {ringColor} is not ObFocusRingBrush.");
                var ringMin = Math.Min(Ratio(ringColor, surface), Ratio(ringColor, fieldFill));
                var restMin = Math.Min(Ratio(ObTheme.FieldBorder(t), surface), Ratio(ObTheme.FieldBorder(t), fieldFill));
                if (ringMin < 3.0 || restMin < 3.0) throw new InvalidOperationException($"{t}: field focus {ringMin:0.00}:1 / rest border {restMin:0.00}:1, need 3:1.");
                var borderless = new TextBox { Tag = DialogChrome.BorderlessTag };
                DialogChrome.StyleField(borderless, t);
                if (borderless.Resources["TextControlBorderBrushFocused"] is not SolidColorBrush { } bf || bf.Color != ringColor)
                    throw new InvalidOperationException($"{t}: borderless field lost its focus indicator.");
                var combo = new ComboBox();
                DialogChrome.StyleCombo(combo, t);
                if (((SolidColorBrush)combo.Resources["ComboBoxBackgroundPointerOver"]).Color != ObTheme.FieldFillHover(t)
                    || ((SolidColorBrush)combo.Resources["ComboBoxBorderBrushFocused"]).Color != ObTheme.FieldBorder(t))
                    throw new InvalidOperationException($"{t}: combo box hover/focus resources do not use the shared fill and a ring-only focus.");
                hoverReport.Add($"{t} text/hover {textRatio:0.0}:1 muted {mutedRatio:0.0}:1 step {step:0.00}:1 field focus {ringMin:0.0}:1 rest {restMin:0.0}:1");
            }
            if (FocusRing.FindThemeDictionary(Application.Current.Resources, "HighContrast") is not { } hcDict || !hcDict.ContainsKey("ObHoverFillBrush") || !hcDict.ContainsKey("ObPressedFillBrush") || !hcDict.ContainsKey("ObHoverOutlineBrush"))
                throw new InvalidOperationException("HighContrast hover/pressed/outline keys missing.");
            if (hcDict["ObHoverFillBrush"] is not SolidColorBrush { Color.A: 0 }) throw new InvalidOperationException("HighContrast hover fill must be transparent (a system-colour fill would hide text).");
            if (card.Inner is { Opacity: not 1.0 }) throw new InvalidOperationException("Task actions button is dimmed (ad-hoc opacity hover).");
            if (((Border)card.Content).Translation.Y < -1 && !card.IsSelectedItem) throw new InvalidOperationException("Unselected card is lifted.");
            if (SidebarNavList.Spacing < 4) throw new InvalidOperationException("Sidebar nav spacing is under the 4px the focus ring needs.");

            var contrast = FocusRing.Surfaces(theme).Min(u => OpenBoard.Shell.Contrast.Ratio(FocusRing.Pack(ring.Color), u));
            string[] keys = ["ObFocusRingBrush", "ObFocusRingInnerBrush", "SystemControlFocusVisualPrimaryBrush", "SystemControlFocusVisualSecondaryBrush",
                "ListViewItemFocusVisualPrimaryBrush", "ListViewItemFocusVisualSecondaryBrush", "GridViewItemFocusVisualPrimaryBrush",
                "GridViewItemFocusVisualSecondaryBrush", "CalendarViewFocusVisualPrimaryBrush", "CalendarViewFocusVisualSecondaryBrush"];
            var hc = FocusRing.FindThemeDictionary(Application.Current.Resources, "HighContrast")
                ?? throw new InvalidOperationException("HighContrast focus dictionary is missing.");
            var missing = keys.Where(key => !hc.ContainsKey(key)).ToList();
            if (missing.Count > 0) throw new InvalidOperationException("HighContrast focus keys missing: " + string.Join(", ", missing));
            var light = FocusRing.FindThemeDictionary(Application.Current.Resources, "Light");
            var dark = FocusRing.FindThemeDictionary(Application.Current.Resources, "Dark");
            if (keys.Any(key => light?.ContainsKey(key) != true || dark?.ContainsKey(key) != true))
                throw new InvalidOperationException("Light or Dark focus dictionary is missing a key.");
            return $"Focus visuals ({theme}): {cases.Count} controls checked, ring {ring.Color} (min {contrast:0.0}:1 on app surfaces), all margin -4 (2px gap, not colour alone), items single ring (card drops selected stroke on keyboard focus), system focus visuals on, HighContrast keys present. Hover: " + string.Join("; ", hoverReport) + ".";
        }
        finally
        {
            RootGrid.Children.Remove(host);
            if (paletteShowing is not null) { palette.Hide(); await paletteShowing; }
            Session.SetBoardListView(false);
            try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, createdId)); } catch { }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(300);
        }
    }

    // Panels have no automation peers, so Narrator names come from AutomationProperties or the content; check them directly.
    // Light theme at the first width only: names do not depend on theme or width.
    private static bool AutomationNamesEnabled =>
        Environment.GetEnvironmentVariable("OPENBOARD_APP_THEME") != "dark"
        && Environment.GetEnvironmentVariable("OPENBOARD_NAV_SELFTEST_WIDTH") is null or "2560";

    private string CheckAutomationNames(DependencyObject root, string where)
    {
        if (!AutomationNamesEnabled) return "Names: skipped.";
        var roots = new List<DependencyObject> { root };
        roots.AddRange(VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Where(popup => popup.Child is not null).Select(popup => popup.Child));
        var offenders = new List<string>();
        var checkedCount = 0;
        foreach (var element in roots.SelectMany(item => Descendants(item).Prepend(item)).OfType<FrameworkElement>().Distinct())
        {
            if (element is not (ButtonBase or ListViewItem or TextBox or RichEditBox or PasswordBox or ComboBox or ToggleSwitch
                    or Slider or CalendarDatePicker or AutoSuggestBox or BoardFocusItem)
                || element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0
                || IsFrameworkPart(element)) continue;
            checkedCount++;
            var name = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName();
            if (!string.IsNullOrWhiteSpace(name) && !name.Contains("OpenBoard_Win.") && !name.StartsWith("PaletteRow {")) continue;
            var near = Descendants(element).OfType<TextBlock>().FirstOrDefault()?.Text;
            DependencyObject? up = element;
            while (up is not null && (up is not FrameworkElement { Name.Length: > 0 } || up == element)) up = VisualTreeHelper.GetParent(up);
            offenders.Add($"{element.GetType().Name} '{element.Name}' near '{near}' in {where}" + (string.IsNullOrWhiteSpace(name) ? "" : $" (name '{name}')")
                + $" [tip '{ToolTipService.GetToolTip(element)}'; tag '{element.Tag}'; under '{(up as FrameworkElement)?.Name}'; content {(element as ContentControl)?.Content?.GetType().Name}; style {(element as Control)?.Style?.TargetType?.Name}; w {element.ActualWidth:F0}; tt {Microsoft.UI.Xaml.Automation.AutomationProperties.GetHelpText(element)}]");
        }
        if (offenders.Count > 0)
            throw new InvalidOperationException($"{offenders.Count} unnamed or default-named controls: " + string.Join("; ", offenders.Take(20)));
        return $"Names ({where}): {checkedCount} controls named.";
    }

    private static bool IsFrameworkPart(FrameworkElement element)
    {
        // Framework-internal parts have no authored name: scroll bars, calendar flyout buttons, combo/suggest box
        // drop-down and clear buttons and inner text boxes, and the title bar's caption buttons.
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollBar or CalendarView or ComboBox or AutoSuggestBox or CalendarDatePicker or TitleBar) return true;
        return false;
    }

    /// <summary>Roving-focus board keyboard navigation, driven through BoardPage.HandleBoardKey (the method the key handler calls).</summary>
    private async Task<string> CheckBoardKeyboardAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the keyboard check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        var previousConfirm = AppPreferences.ConfirmDeletes;
        AppPreferences.OpenTaskInDialog = false;
        AppPreferences.ConfirmDeletes = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        try
        {
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var lane0 = board.Lanes[0].Id;
            var lane1 = board.Lanes[1].Id;
            async Task<string> CreateAsync(string laneId, string name)
            {
                var title = $"Kbd {name} {suffix}";
                board = await Task.Run(() => StoreClient.CreateTask(_storePath, laneId, title));
                var id = board.Tasks.Single(task => task.Title == title).Id;
                created.Add(id);
                return id;
            }

            await CreateAsync(lane0, "A");
            await CreateAsync(lane0, "B");
            await CreateAsync(lane1, "C");
            Session.SetBoard(board);
            await UntilAsync(() => created.All(id => Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => i.IsCard && i.IsLoaded && i.TaskId == id)), 600);

            var lanesHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost");
            List<BoardFocusItem> Items() => Descendants(lanesHost).OfType<BoardFocusItem>().ToList();
            List<BoardFocusItem> Cards(string laneId) => Items().Where(item => item.IsCard && item.LaneId == laneId).ToList();
            BoardFocusItem Header(string laneId) => Items().First(item => !item.IsCard && item.LaneId == laneId);
            BoardFocusItem Card(string taskId) => Items().First(item => item.TaskId == taskId);
            Button AddButton(string laneId) => (Button)((Panel)((FrameworkElement)Cards(laneId)[0]).Parent).Children.OfType<StackPanel>().First().Children[0];
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            async Task KeyAsync(VirtualKey key)
            {
                if (!page.HandleBoardKey(key, false, false, false)) throw new InvalidOperationException($"{key} was not handled.");
                await Task.Delay(60);
            }

            // Takes a lookup because the board can rebuild between keys (an external poll or a resize), replacing the elements.
            void Expect(Func<object?> expected, string what)
            {
                if (!ReferenceEquals(Focused(), expected()))
                {
                    var f = Focused() as FrameworkElement;
                    throw new InvalidOperationException($"{what}: focus is on (loaded={f?.IsLoaded}, same-id={(f as BoardFocusItem)?.TaskId == (expected() as BoardFocusItem)?.TaskId}, expected={Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(expected() as DependencyObject)}) {f?.GetType().Name}'{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f)}'.");
                }
            }

            void ExpectTabStops(int count, string what)
            {
                var stops = Items().Where(item => item.IsTabStop).Count() + Items().Count(item => item.Inner?.IsTabStop == true)
                    + Descendants(lanesHost).OfType<Button>().Count(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "Add work item" && b.IsTabStop);
                if (stops != count) throw new InvalidOperationException($"{what}: {stops} tab stops, expected {count}.");
            }

            var cards0 = Cards(lane0);
            var cards1 = Cards(lane1);
            if (cards0.Count < 2 || cards1.Count < 1) throw new InvalidOperationException("Seeded cards were not rendered.");
            var (aId, bId) = (cards0[0].TaskId!, cards0[1].TaskId!);

            // Start on the first card, then Esc to its lane header.
            page.FocusTaskForReturn(aId);
            await UntilAsync(() => ReferenceEquals(Focused(), Card(aId)), 60);
            Expect(() => Card(aId), "focus first card");
            ExpectTabStops(2, "card focused");
            await KeyAsync(VirtualKey.Escape);
            Expect(() => Header(lane0), "Esc from a card");
            ExpectTabStops(2, "header focused");
            await KeyAsync(VirtualKey.Down);
            Expect(() => Card(aId), "Down from header");
            await KeyAsync(VirtualKey.Down);
            Expect(() => Card(bId), "Down to second card");
            await KeyAsync(VirtualKey.Right);
            var rightRow = Math.Min(2, cards1.Count); // Left/Right keep the row, clamped to the target lane
            var rightId = cards1[rightRow - 1].TaskId!;
            Expect(() => Card(rightId), "Right to lane 1");
            await KeyAsync(VirtualKey.Left);
            Expect(() => Card(cards0[rightRow - 1].TaskId!), "Left back to lane 0");
            for (var row = rightRow; row >= 1; row--) await KeyAsync(VirtualKey.Up);
            Expect(() => Header(lane0), "Up to header");
            await KeyAsync(VirtualKey.Enter);
            Expect(() => Card(aId), "Enter on a header");
            if (Session.SelectedTask is not null) throw new InvalidOperationException("Arrowing selected a task.");

            // Down past the last card reaches the lane's Add row; the roving stop moves there alone.
            for (var i = 0; i < cards0.Count; i++) await KeyAsync(VirtualKey.Down);
            Expect(() => AddButton(lane0), "Down past the last card");
            ExpectTabStops(1, "Add row focused");
            await KeyAsync(VirtualKey.Down); // edge: handled, no wraparound
            Expect(() => AddButton(lane0), "Down at the bottom edge");
            if (Session.SelectedTask is not null) throw new InvalidOperationException("Arrowing selected a task.");

            // Tab order: the card's own Task actions button follows it, and leaves the board's cards afterwards.
            page.FocusTaskForReturn(aId);
            await UntilAsync(() => ReferenceEquals(Focused(), Card(aId)), 60);
            var options = new FindNextElementOptions { SearchRoot = RootGrid.XamlRoot.Content };
            if (!ReferenceEquals(FocusManager.FindNextElement(FocusNavigationDirection.Next, options), Card(aId).Inner))
                throw new InvalidOperationException("Tab from a card did not reach its Task actions button.");
            Card(aId).Inner!.Focus(FocusState.Keyboard);
            await Task.Delay(60);
            var after = FocusManager.FindNextElement(FocusNavigationDirection.Next, options);
            if (after is BoardFocusItem { IsCard: true } || Items().Any(item => ReferenceEquals(item.Inner, after) && item.IsCard))
                throw new InvalidOperationException("Tab from Task actions landed on another card stop.");
            await KeyAsync(VirtualKey.Escape);
            Expect(() => Card(aId), "Esc from an inner button");

            // Rebuilds keep keyboard focus on the same task: a store change, then a direct re-render.
            page.FocusTaskForReturn(bId);
            await UntilAsync(() => ReferenceEquals(Focused(), Card(bId)), 60);
            var keepId = bId;
            await CreateAsync(lane1, "D");
            Session.SetBoard(board);
            await UntilAsync(() => { Expect(() => Card(keepId), ""); ExpectTabStops(2, ""); return Card(keepId).FocusState == FocusState.Keyboard; }, 500);
            Expect(() => Card(keepId), "after a board update");
            if (Card(keepId).FocusState != FocusState.Keyboard) throw new InvalidOperationException("Focus lost its Keyboard state after a board update.");
            ExpectTabStops(2, "after a board update");
            page.RerenderForTest();
            await UntilAsync(() => { Expect(() => Card(keepId), ""); ExpectTabStops(2, ""); return Card(keepId).FocusState == FocusState.Keyboard; }, 300);
            Expect(() => Card(keepId), "after a direct re-render");
            ExpectTabStops(2, "after a direct re-render");

            // Enter opens the panel with the caret in the title; closing it returns focus to the card.
            Session.SelectTask(null);
            await Task.Delay(100);
            page.FocusTaskForReturn(aId);
            await UntilAsync(() => ReferenceEquals(Focused(), Card(aId)), 60);
            await KeyAsync(VirtualKey.Enter);
            TextBox? title = null;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await Task.Delay(100);
                title = TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                    ? Descendants(panel).OfType<TextBox>().FirstOrDefault(box => box.Name == "InspectorTitleBox")
                    : null;
                if (title is not null && ReferenceEquals(Focused(), title)) break;
            }

            Expect(() => title, "Enter on a card");
            if (Session.SelectedTask?.Id != aId) throw new InvalidOperationException("Enter did not select the card's task.");
            Session.SelectTask(null);
            await UntilAsync(() => ReferenceEquals(Focused(), Card(aId)), 300);
            Expect(() => Card(aId), "closing the panel");

            // Screen-reader Invoke opens the card too.
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Card(aId));
            var invoke = peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("Card has no Invoke provider.");
            invoke.Invoke();
            for (var attempt = 0; attempt < 200 && Session.SelectedTask?.Id != aId; attempt++) await Task.Delay(100);
            if (Session.SelectedTask?.Id != aId) throw new InvalidOperationException("Invoking the card did not select its task.");

            // Commands act on the keyboard-focused card, not on a different selected task.
            Session.SelectTask(null);
            ResetInspectorDirty();
            var ids = new Dictionary<string, string>();
            foreach (var name in new[] { "CA", "CB", "CC", "CD", "CE", "CF" }) ids[name] = await CreateAsync(lane0, name);
            Session.SetBoard(board);
            await UntilAsync(() => ids.Values.All(id => Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => i.IsCard && i.IsLoaded && i.TaskId == id)), 600);
            async Task<TaskSummary?> StoredAsync(string name) =>
                (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.FirstOrDefault(t => t.Id == ids[name]);
            async Task SelectAsync(string name)
            {
                ResetInspectorDirty();
                page.SelectTask((await StoredAsync(name))!);
                await UntilAsync(() => Session.SelectedTask?.Id == ids[name] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            }
            async Task FocusAsync(string name)
            {
                await FocusOnAsync(page, ids[name], 100);
                if (page.KeyboardFocusedTask?.Id != ids[name]) throw new InvalidOperationException($"{name} did not get keyboard focus.");
            }

            await SelectAsync("CA");
            await FocusAsync("CB");
            await DeleteKeyAsync();
            if (await StoredAsync("CB") is not null || await StoredAsync("CA") is null)
                throw new InvalidOperationException("Delete key did not delete only the focused card.");
            if (Session.SelectedTask?.Id != ids["CA"]) throw new InvalidOperationException("Delete key on another card changed the selection.");
            await Task.Delay(250);

            await FocusAsync("CC");
            await MarkDoneKeyAsync();
            if ((await StoredAsync("CC"))?.CompletedAt is null || (await StoredAsync("CA"))?.CompletedAt is not null
                || (await StoredAsync("CD"))?.CompletedAt is not null)
                throw new InvalidOperationException("Ctrl+Enter did not complete only the focused card.");
            await Task.Delay(250);

            await FocusAsync("CD");
            await RenameKeyAsync();
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await Task.Delay(100);
                title = TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } p2
                    ? Descendants(p2).OfType<TextBox>().FirstOrDefault(box => box.Name == "InspectorTitleBox")
                    : null;
                if (title is not null && ReferenceEquals(Focused(), title) && Session.SelectedTask?.Id == ids["CD"]) break;
            }
            Expect(() => title, "F2 on a focused card");
            if (Session.SelectedTask?.Id != ids["CD"]) throw new InvalidOperationException("F2 did not select the focused card.");

            // Dirty selected task (CD), focused other card (CE): Delete saves the edit and removes only CE.
            var cdTitle = (await StoredAsync("CD"))!.Title;
            await UntilAsync(() => title!.Text == cdTitle);
            await UntilAsync(() => TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 300);
            title!.Text = $"Edited {cdTitle}";
            for (var attempt = 0; attempt < 60 && !Session.InspectorHasUnsavedChanges; attempt++) await Task.Delay(25);
            if (!Session.InspectorHasUnsavedChanges) throw new InvalidOperationException("Editing the title did not make the task panel dirty.");
            await FocusAsync("CE");
            await DeleteKeyAsync();
            if (await StoredAsync("CE") is not null || (await StoredAsync("CD"))?.Title != $"Edited {cdTitle}")
                throw new InvalidOperationException("Delete key lost the selected task's unsaved edit or the wrong card.");
            await Task.Delay(250);

            // Lane nudge moves the focused card, not the selected one.
            await SelectAsync("CA");
            await FocusAsync("CF");
            NudgeSelectedTaskLaneFromKeyboard(1);
            for (var attempt = 0; attempt < 200 && (await StoredAsync("CF"))?.LaneId == lane0; attempt++) await Task.Delay(100);
            if ((await StoredAsync("CF"))?.LaneId == lane0 || (await StoredAsync("CA"))?.LaneId != lane0)
                throw new InvalidOperationException("Lane nudge did not move only the focused card.");
            return "Board keyboard: roving focus, edges, Esc, tab stops, rebuild focus, Enter-to-open and return, Invoke, and Delete/Ctrl+Enter/F2/lane nudge on the focused card verified.";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            AppPreferences.ConfirmDeletes = previousConfirm;
            ResetInspectorDirty();
            Session.SelectTask(null);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { } // already deleted by the check
            }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
        }
    }

    /// <summary>List layout keyboard navigation (groups, rows, no Add row), driven through BoardPage.HandleBoardKey.</summary>
    private async Task<string> CheckBoardListKeyboardAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the list keyboard check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        var previousConfirm = AppPreferences.ConfirmDeletes;
        AppPreferences.OpenTaskInDialog = false;
        AppPreferences.ConfirmDeletes = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        try
        {
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            async Task<string> CreateAsync(string laneId, string name)
            {
                var title = $"LKbd {name} {suffix}";
                board = await Task.Run(() => StoreClient.CreateTask(_storePath, laneId, title));
                var id = board.Tasks.Single(task => task.Title == title).Id;
                created.Add(id);
                return id;
            }

            var seeded = new List<(string Lane, string Id)>();
            var laneIds = board.Lanes.Take(3).Select(l => l.Id).ToList();
            for (var i = 0; i < laneIds.Count; i++)
                for (var k = 0; k <= i; k++) seeded.Add((laneIds[i], await CreateAsync(laneIds[i], $"{i}{k}")));
            Session.SetBoard(board);
            Session.SetBoardListView(true);
            await UntilAsync(() => seeded.All(s => Descendants(RootFrame).OfType<StackPanel>().Where(h => h.Name == "ListHost").SelectMany(Descendants).OfType<BoardFocusItem>().Any(i => i.TaskId == s.Id)), 700);
            if (!page.UsesListLayout) throw new InvalidOperationException("List layout did not activate.");

            var listHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "ListHost");
            List<BoardFocusItem> Items() => Descendants(listHost).OfType<BoardFocusItem>().ToList();
            List<BoardFocusItem> Headers() => Items().Where(item => !item.IsCard).ToList();
            List<BoardFocusItem> Rows(string laneId) => Items().Where(item => item.IsCard && item.LaneId == laneId).ToList();
            BoardFocusItem Header(string laneId) => Headers().First(item => item.LaneId == laneId);
            BoardFocusItem Row(string taskId) => Items().First(item => item.TaskId == taskId);
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            async Task KeyAsync(VirtualKey key, bool handled = true)
            {
                if (page.HandleBoardKey(key, false, false, false) != handled) throw new InvalidOperationException($"{key} handled={!handled}, expected {handled}.");
                await Task.Delay(60);
            }

            void Expect(Func<object?> expected, string what)
            {
                if (!ReferenceEquals(Focused(), expected()))
                {
                    var f = Focused() as FrameworkElement;
                    throw new InvalidOperationException($"{what}: focus is on {f?.GetType().Name}'{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f)}', expected '{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(expected() as DependencyObject)}'.");
                }
            }

            void ExpectTabStops(int count, string what)
            {
                var stops = Items().Count(item => item.IsTabStop) + Items().Count(item => item.Inner?.IsTabStop == true);
                if (stops != count) throw new InvalidOperationException($"{what}: {stops} tab stops, expected {count}.");
            }

            void NoSelection(string what)
            {
                if (Session.SelectedTask is not null) throw new InvalidOperationException($"{what}: arrowing selected a task.");
            }

            if (Descendants(listHost).OfType<Button>().Any(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "Add work item"))
                throw new InvalidOperationException("List layout shows an Add row.");
            var groups = Headers().Select(h => h.LaneId!).ToList();
            if (groups.Count < 2 || groups.Any(g => Rows(g).Count == 0)) throw new InvalidOperationException("List groups were not rendered as expected.");
            var first = groups[0];
            var second = groups[1];
            var firstRows = Rows(first);
            var secondRows = Rows(second);

            // Automation: rows are list items named "<ID>, <title>...", headers are groups named "<lane>, <n> work items".
            var rowPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(firstRows[0]);
            if (rowPeer.GetAutomationControlType() != Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.ListItem)
                throw new InvalidOperationException("List row is not a ListItem.");
            var rowTask = board.Tasks.First(t => t.Id == firstRows[0].TaskId);
            var rowName = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(firstRows[0]);
            if (!rowName.StartsWith($"{rowTask.Label(project.Key)}, {rowTask.Title}", StringComparison.Ordinal))
                throw new InvalidOperationException($"List row name is '{rowName}'.");
            var headerPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Header(first));
            if (headerPeer.GetAutomationControlType() != Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group)
                throw new InvalidOperationException("List header is not a Group.");
            var headerName = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Header(first));
            var laneName = board.Lanes.First(l => l.Id == first).Name;
            if (headerName != $"{laneName}, {firstRows.Count} work item{(firstRows.Count == 1 ? "" : "s")}")
                throw new InvalidOperationException($"List header name is '{headerName}'.");

            // One roving stop plus its "..." button, on a row and on a header (no inner).
            var a = firstRows[0].TaskId!;
            page.FocusTaskForReturn(a);
            await UntilAsync(() => ReferenceEquals(Focused(), Row(a)), 60);
            Expect(() => Row(a), "focus first row");
            ExpectTabStops(2, "row focused");
            await KeyAsync(VirtualKey.Escape);
            Expect(() => Header(first), "Esc row to header");
            ExpectTabStops(1, "header focused");
            await KeyAsync(VirtualKey.Enter);
            Expect(() => Row(a), "Enter header to first row");

            // Down and Up cross the group boundary; no wraparound.
            for (var i = 1; i < firstRows.Count; i++) await KeyAsync(VirtualKey.Down);
            Expect(() => Row(firstRows[^1].TaskId!), "Down to last row of group");
            await KeyAsync(VirtualKey.Down);
            Expect(() => Header(second), "Down across the group boundary");
            await KeyAsync(VirtualKey.Up);
            Expect(() => Row(firstRows[^1].TaskId!), "Up across the group boundary");

            // Home/End, PageDown/PageUp, Left/Right.
            await KeyAsync(VirtualKey.Home);
            Expect(() => Header(first), "Home");
            await KeyAsync(VirtualKey.End);
            Expect(() => Row(Rows(groups[^1])[^1].TaskId!), "End");
            await KeyAsync(VirtualKey.Home);
            await KeyAsync(VirtualKey.PageDown);
            Expect(() => Header(second), "PageDown");
            await KeyAsync(VirtualKey.Down);
            await KeyAsync(VirtualKey.PageUp);
            Expect(() => Header(second), "PageUp from a row");
            await KeyAsync(VirtualKey.PageUp);
            Expect(() => Header(first), "PageUp from a header");
            await KeyAsync(VirtualKey.Left, handled: false);
            await KeyAsync(VirtualKey.Right, handled: false);
            Expect(() => Header(first), "Left/Right");
            NoSelection("moving");

            // Tab reaches the row's "..." button; Esc returns to the row.
            page.FocusTaskForReturn(a);
            await UntilAsync(() => ReferenceEquals(Focused(), Row(a)), 60);
            var options = new FindNextElementOptions { SearchRoot = RootGrid.XamlRoot.Content };
            if (!ReferenceEquals(FocusManager.FindNextElement(FocusNavigationDirection.Next, options), Row(a).Inner))
                throw new InvalidOperationException("Tab from a list row did not reach its Task actions button.");
            Row(a).Inner!.Focus(FocusState.Keyboard);
            await Task.Delay(60);
            await KeyAsync(VirtualKey.Escape);
            Expect(() => Row(a), "Esc from the row's button");

            // Rebuild keeps focus on the same task.
            var keep = secondRows[0].TaskId!;
            page.FocusTaskForReturn(keep);
            await UntilAsync(() => ReferenceEquals(Focused(), Row(keep)), 60);
            page.RerenderForTest();
            await UntilAsync(() => { Expect(() => Row(keep), ""); ExpectTabStops(2, ""); return Row(keep).FocusState == FocusState.Keyboard; }, 300);
            Expect(() => Row(keep), "after a direct re-render");
            ExpectTabStops(2, "after a direct re-render");
            if (Row(keep).FocusState != FocusState.Keyboard) throw new InvalidOperationException("Focus lost its Keyboard state after a re-render.");

            // Enter opens the task; closing returns focus to the row.
            page.FocusTaskForReturn(a);
            await UntilAsync(() => ReferenceEquals(Focused(), Row(a)), 60);
            await KeyAsync(VirtualKey.Enter);
            TextBox? title = null;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await Task.Delay(100);
                title = TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                    ? Descendants(panel).OfType<TextBox>().FirstOrDefault(box => box.Name == "InspectorTitleBox")
                    : null;
                if (title is not null && ReferenceEquals(Focused(), title)) break;
            }

            Expect(() => title, "Enter on a list row");
            if (Session.SelectedTask?.Id != a) throw new InvalidOperationException("Enter did not select the row's task.");
            Session.SelectTask(null);
            await UntilAsync(() => ReferenceEquals(Focused(), Row(a)), 300);
            Expect(() => Row(a), "closing the panel");

            var invoke = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Row(a))
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
                ?? throw new InvalidOperationException("List row has no Invoke provider.");
            invoke.Invoke();
            for (var attempt = 0; attempt < 200 && Session.SelectedTask?.Id != a; attempt++) await Task.Delay(100);
            if (Session.SelectedTask?.Id != a) throw new InvalidOperationException("Invoking the row did not select its task.");

            // Delete acts on the focused row, not the selected task.
            Session.SelectTask(null);
            ResetInspectorDirty();
            var keepSel = await CreateAsync(first, "KeepSel");
            var victim = await CreateAsync(first, "Victim");
            Session.SetBoard(board);
            await UntilAsync(() => Items().Any(i => i.TaskId == keepSel) && Items().Any(i => i.TaskId == victim), 600);
            async Task<bool> ExistsAsync(string id) =>
                (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.Any(t => t.Id == id);
            ResetInspectorDirty();
            page.SelectTask(board.Tasks.First(t => t.Id == keepSel));
            await UntilAsync(() => Session.SelectedTask?.Id == keepSel && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            await FocusOnAsync(page, victim, 100);
            if (page.KeyboardFocusedTask?.Id != victim) throw new InvalidOperationException("Victim row did not get keyboard focus.");
            await DeleteKeyAsync();
            if (await ExistsAsync(victim) || !await ExistsAsync(keepSel))
                throw new InvalidOperationException("Delete key did not delete only the focused list row.");
            if (Session.SelectedTask?.Id != keepSel) throw new InvalidOperationException("Delete key on another row changed the selection.");
            return "Board list keyboard: roving focus, group edges, Home/End, PageUp/PageDown, Esc, Enter, Left/Right ignored, tab stops, automation, rebuild focus, Invoke and Delete on the focused row verified.";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            AppPreferences.ConfirmDeletes = previousConfirm;
            ResetInspectorDirty();
            Session.SelectTask(null);
            Session.SetBoardListView(false);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { } // already deleted by the check
            }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(400);
        }
    }

    /// <summary>Focus requests survive a rebuild that happens while focus is off the board, and dialogs give focus back.</summary>
    private async Task<string> CheckBoardFocusMechanismAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the focus check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        AppPreferences.OpenTaskInDialog = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        try
        {
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var lane0 = board.Lanes[0].Id;
            var lanesHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost");
            List<BoardFocusItem> Cards() => Descendants(lanesHost).OfType<BoardFocusItem>().Where(i => i.IsCard && i.LaneId == lane0).ToList();
            BoardFocusItem? Card(string id) => Descendants(lanesHost).OfType<BoardFocusItem>().FirstOrDefault(i => i.TaskId == id);
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            string Describe(object? f) => $"{f?.GetType().Name} '{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f as DependencyObject)}'";
            async Task ExpectCardAsync(string id, string what)
            {
                await UntilAsync(() => ReferenceEquals(Focused(), Card(id)));
                if (!ReferenceEquals(Focused(), Card(id))) throw new InvalidOperationException($"{what}: focus is on {Describe(Focused())}.");
            }
            async Task<TextBox> PanelTitleAsync(string id)
            {
                page.SelectTask((await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.First(t => t.Id == id));
                for (var i = 0; i < 200; i++)
                {
                    await Task.Delay(100);
                    if (TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                        && Descendants(panel).OfType<TextBox>().FirstOrDefault(b => b.Name == "InspectorTitleBox") is { } box
                        && box.Focus(FocusState.Programmatic)) return box;
                }
                throw new InvalidOperationException("Task panel title box did not take focus.");
            }

            // (a) Add from a lane composer: focus lands on the new card, not the menu bar.
            var addTitle = $"Focus add {suffix}";
            await page.AddFromComposerForTestAsync(lane0, addTitle);
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var addedId = board.Tasks.First(t => t.Title == addTitle).Id;
            created.Add(addedId);
            Session.SelectTask(null);
            await UntilAsync(() => Focused() is BoardFocusItem f0 && Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(f0).GetName().Contains(addTitle), 300);
            var addName = Focused() is BoardFocusItem fa
                ? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(fa).GetName() : "";
            if (Focused() is MenuBarItem || !addName.Contains(addTitle))
                throw new InvalidOperationException($"Add: focus is on {Describe(Focused())}.");

            foreach (var name in new[] { "X", "Y", "Z" })
            {
                var title = $"Focus {name} {suffix}";
                board = await Task.Run(() => StoreClient.CreateTask(_storePath, lane0, title));
                created.Add(board.Tasks.Single(t => t.Title == title).Id);
            }
            Session.SetBoard(board);
            await UntilAsync(() => created.TakeLast(3).All(id => Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => i.IsCard && i.IsLoaded && i.TaskId == id)), 500);

            // (b) Leave armed from the panel (focus in a text box), task removed: focus goes to its successor.
            // Only touch this check's own tasks: pick two adjacent created cards.
            var order = Cards().Select(c => c.TaskId!).ToList();
            var at = Enumerable.Range(0, order.Count - 1).First(i => created.Contains(order[i]) && created.Contains(order[i + 1]));
            var (leaveId, successor) = (order[at], order[at + 1]);
            var keeper = created.Last(id => id != leaveId && id != successor);
            await PanelTitleAsync(keeper);
            page.ExpectBoardFocus(BoardFocus.Leave, leaveId, fromPanel: true);
            Session.SetBoard(await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, leaveId)));
            page.RerenderForTest();
            await ExpectCardAsync(successor, "Leave from the panel");

            // (c) An expired request does nothing: focus stays in the panel's title box.
            var title2 = await PanelTitleAsync(keeper);
            page.ExpectBoardFocus(BoardFocus.Leave, successor, fromPanel: true);
            page.ExpireBoardFocusForTest();
            Session.SetBoard(await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, successor)));
            page.RerenderForTest();
            await Task.Delay(400);
            if (!ReferenceEquals(Focused(), title2)) throw new InvalidOperationException($"Expired request moved focus to {Describe(Focused())}.");
            Session.SelectTask(null);
            await Task.Delay(300);

            // Timing: does ContentDialog restore focus before ShowAsync returns (so before any command's render)?
            // raw: plain ContentDialog.ShowAsync, without the ShellDialogs hook, to see what WinUI does by itself.
            async Task<string> DialogRoundTripAsync(bool rerender, bool raw)
            {
                page.FocusTaskForReturn(keeper);
                await UntilAsync(() => ReferenceEquals(Focused(), Card(keeper)), 100);
                var dialog = new ContentDialog { Title = "Focus check", Content = "Focus check", CloseButtonText = "Close", XamlRoot = RootGrid.XamlRoot };
                var opened = false;
                dialog.Opened += (_, _) => opened = true;
                var shown = raw ? dialog.ShowAsync().AsTask() : ShellDialogs.ShowAsync(dialog);
                await UntilAsync(() => opened, 400);
                if (rerender) page.RerenderForTest();
                await Task.Delay(100);
                dialog.Hide();
                await shown;
                string Where() => ReferenceEquals(Focused(), Card(keeper)) ? "card" : Describe(Focused());
                var atReturn = Where();
                await Task.Delay(50);
                var soon = Where();
                await Task.Delay(400);
                return $"return={atReturn}, +50ms={soon}, +450ms={Where()}";
            }

            var raw = await DialogRoundTripAsync(rerender: false, raw: true);
            var rawRebuilt = await DialogRoundTripAsync(rerender: true, raw: true);
            var plain = await DialogRoundTripAsync(rerender: false, raw: false);
            await ExpectCardAsync(keeper, "Dialog without rebuild");

            // (d) The board rebuilt while the dialog was open: the hook brings focus back to the same task.
            var rebuilt = await DialogRoundTripAsync(rerender: true, raw: false);
            await ExpectCardAsync(keeper, "Dialog closed after a rebuild");
            return $"Board focus mechanism: add focuses the new card; pending Leave lands on the successor from the panel; expired request ignored; dialog hook returns focus after a rebuild. "
                + $"Dialog timing: raw [{raw}]; raw+rebuild [{rawRebuilt}]; hooked [{plain}]; hooked+rebuild [{rebuilt}].";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            ResetInspectorDirty();
            Session.SelectTask(null);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { } // already deleted by the check
            }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
        }
    }

    /// <summary>Where focus lands after each board command (delete, done, archive, add, lanes, pickers, dialogs): exact target, never lost.</summary>
    private async Task<string> CheckBoardFocusAfterCommandsAsync()
    {
        var clock = global::System.Diagnostics.Stopwatch.StartNew();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the command focus check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var lanesMade = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        var previousConfirm = AppPreferences.ConfirmDeletes;
        AppPreferences.OpenTaskInDialog = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var lane0 = board.Lanes[0].Id;
        try
        {
            string L1 = "", L2 = "";
            foreach (var name in new[] { "L1", "L2" })
            {
                board = await Task.Run(() => StoreClient.CreateLane(_storePath, project.Id, $"AF {name} {suffix}", "doing"));
                var id = board.Lanes.Single(l => l.Name == $"AF {name} {suffix}").Id;
                lanesMade.Add(id);
                if (name == "L1") L1 = id; else L2 = id;
            }

            Session.SetBoard(board);
            await UntilAsync(() => Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => !i.IsCard && i.LaneId == L1) && Descendants(RootFrame).OfType<BoardFocusItem>().Any(i => !i.IsCard && i.LaneId == L2), 500);
            var lanesHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost");
            List<BoardFocusItem> Items() => Descendants(lanesHost).OfType<BoardFocusItem>().ToList();
            List<string> CardIds(string laneId) => Items().Where(i => i.IsCard && i.LaneId == laneId).Select(i => i.TaskId!).ToList();
            BoardFocusItem? Card(string id) => Items().FirstOrDefault(i => i.IsCard && i.TaskId == id);
            BoardFocusItem Header(string laneId) => Items().First(i => !i.IsCard && i.LaneId == laneId);
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            string Describe(object? f) => $"{f?.GetType().Name} '{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f as DependencyObject)}'";
            async Task<TaskSummary> StoredAsync(string id) =>
                (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.First(t => t.Id == id);

            // Fails when focus fell off the board: nowhere, the menu bar, the title bar, or any other chrome.
            void ExpectNotLost(string what, bool allowPanel = false)
            {
                var f = Focused() as DependencyObject;
                if (f is null or MenuBarItem or TitleBar || !(MainWindow.IsInside(f, lanesHost) || (allowPanel && IsInTaskPanel(f))))
                    throw new InvalidOperationException($"{what}: focus was lost to {Describe(f)}.");
            }

            // innerOk: the card's own "..." button counts as the card (a picker chosen from that button keeps focus there).
            async Task ExpectAsync(Func<BoardFocusItem, bool> match, string target, string what, bool innerOk = false)
            {
                BoardFocusItem? Current() => Focused() as BoardFocusItem ?? (innerOk ? Items().FirstOrDefault(i => ReferenceEquals(i.Inner, Focused())) : null);
                await UntilAsync(() => Current() is { } f0 && match(f0));
                ExpectNotLost(what);
                if (!(Current() is { } f && match(f)))
                    throw new InvalidOperationException($"{what}: expected {target}, focus is on {Describe(Focused())} (id {(Focused() as BoardFocusItem)?.TaskId}); board cards [{string.Join(", ", Items().Where(i => i.IsCard).Select(i => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(i)))}] expected [{Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Card(target.Replace("card ", "")))}].");
            }

            Task ExpectCardAsync(string id, string what, string? laneId = null, bool innerOk = false) =>
                ExpectAsync(f => f.IsCard && f.TaskId == id && (laneId is null || f.LaneId == laneId), $"card {id}", what, innerOk);
            Task ExpectHeaderAsync(string laneId, string what) =>
                ExpectAsync(f => !f.IsCard && f.LaneId == laneId, $"header of lane {laneId}", what);

            async Task<List<string>> SeedAsync(string laneId, int count)
            {
                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
                foreach (var old in board.Tasks.Where(t => t.LaneId == laneId).ToList())
                    board = await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, old.Id));
                for (var i = 0; i < count; i++)
                {
                    var title = $"AF {created.Count} {suffix}";
                    board = await Task.Run(() => StoreClient.CreateTask(_storePath, laneId, title));
                    created.Add(board.Tasks.Single(t => t.Title == title).Id);
                }

                Session.SetBoard(board);
                await UntilAsync(() => CardIds(laneId).Count == count, 400);
                var ids = CardIds(laneId);
                if (ids.Count != count) throw new InvalidOperationException($"Seeded {count} cards, board shows {ids.Count}.");
                return ids;
            }

            async Task FocusAsync(string id)
            {
                await FocusOnAsync(page, id, 80);
                if (page.KeyboardFocusedTask?.Id != id) throw new InvalidOperationException($"{id} did not get keyboard focus.");
            }

            // The card's "..." button the way a keyboard user presses it; returns the opened menu.
            async Task<MenuFlyout> OpenCardMenuAsync(string id)
            {
                // Arrow to the card first: only the roving stop's button is a tab stop; Focus() on any other is refused,
                // and the menu would then act from whichever card happened to have focus.
                // A late redraw (the store poll, a context reload) can replace the card under the test; retry then.
                Button button;
                for (var attempt = 0; ; attempt++)
                {
                    await FocusAsync(id);
                    button = (Button)Card(id)!.Inner!;
                    // Still focused a moment later: no redraw replaced it (a dead button's click reads as a mouse click).
                    if (button.Focus(FocusState.Keyboard)) { await Task.Delay(150); if (ReferenceEquals(Focused(), button) && button.FocusState == FocusState.Keyboard) break; }
                    if (attempt == 10) throw new InvalidOperationException($"The Task actions button of {id} did not keep focus.");
                }

                Invoke(button);
                await UntilAsync(() => button.Flyout.IsOpen, 300);
                return (MenuFlyout)button.Flyout;
            }

            async Task<TextBox> PanelTitleAsync(string id)
            {
                ResetInspectorDirty();
                page.SelectTask(await StoredAsync(id));
                for (var i = 0; i < 200; i++)
                {
                    await Task.Delay(100);
                    if (TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                        && Descendants(panel).OfType<TextBox>().FirstOrDefault(b => b.Name == "InspectorTitleBox") is { } box
                        && Session.SelectedTask?.Id == id && box.Focus(FocusState.Programmatic)) return box;
                }

                throw new InvalidOperationException("Task panel title box did not take focus.");
            }

            // 1. Delete key, confirmation off: middle -> next, last -> previous, first -> new first, only card -> lane header.
            AppPreferences.ConfirmDeletes = false;
            var ids = await SeedAsync(L1, 4); // a b c d
            await FocusAsync(ids[1]); await DeleteKeyAsync();
            await ExpectCardAsync(ids[2], "Delete a middle card");
            await FocusAsync(ids[3]); await DeleteKeyAsync();
            await ExpectCardAsync(ids[2], "Delete the last card");
            await FocusAsync(ids[0]); await DeleteKeyAsync();
            await ExpectCardAsync(ids[2], "Delete the first card");
            await FocusAsync(ids[2]); await DeleteKeyAsync();
            await ExpectHeaderAsync(L1, "Delete the only card");

            // 2. Delete key, confirmation on: focus comes back from the dialog to the successor (not the menu bar).
            AppPreferences.ConfirmDeletes = true;
            ids = await SeedAsync(L1, 3);
            await FocusAsync(ids[1]);
            var deleting = DeleteKeyAsync();
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete"); await deleting;
            await ExpectCardAsync(ids[2], "Confirmed delete of a middle card");
            await FocusAsync(ids[2]);
            deleting = DeleteKeyAsync();
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete"); await deleting;
            await ExpectCardAsync(ids[0], "Confirmed delete of the last card");

            // 3. Mark done: the next card in the old lane.
            AppPreferences.ConfirmDeletes = false;
            ids = await SeedAsync(L1, 3);
            await FocusAsync(ids[0]); await MarkDoneKeyAsync();
            await ExpectCardAsync(ids[1], "Mark done on the first card", L1);

            // 4. Palette archive and delete act on the selected task; focus stays on the board's successor.
            ids = await SeedAsync(L1, 3);
            ResetInspectorDirty(); page.SelectTask(await StoredAsync(ids[0])); await UntilAsync(() => Session.SelectedTask?.Id == ids[0] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            await FocusAsync(ids[0]);
            await TryRunShellPaletteCommandAsync("task-archive");
            await ExpectCardAsync(ids[1], "Palette archive");
            ResetInspectorDirty(); page.SelectTask(await StoredAsync(ids[1])); await UntilAsync(() => Session.SelectedTask?.Id == ids[1] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            await FocusAsync(ids[1]);
            await TryRunShellPaletteCommandAsync("task-delete");
            await ExpectCardAsync(ids[2], "Palette delete");

            // 5. Card "..." menu opened from the keyboard. Targets come from the order on screen right before each command.
            await SeedAsync(L1, 5);
            AppPreferences.ConfirmDeletes = true;
            var order = CardIds(L1);
            var before = string.Join(", ", order.Select(x => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Card(x))));
            var slowMenu = await OpenCardMenuAsync(order[1]);
            await Task.Delay(2500); // a slow reader: where focus came from must outlast the open menu
            Choose(slowMenu, "Delete task…");
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete");
            try { await ExpectCardAsync(order[2], "Card menu delete"); } catch (InvalidOperationException e) { throw new InvalidOperationException($"before [{before}] {e.Message}"); }
            AppPreferences.ConfirmDeletes = false;
            order = CardIds(L1);
            Choose(await OpenCardMenuAsync(order[1]), "Archive");
            await ExpectCardAsync(order[2], "Card menu archive");
            order = CardIds(L1);
            Choose(await OpenCardMenuAsync(order[^1]), "Mark done");
            await ExpectCardAsync(order[^2], "Card menu mark done on the last card");
            var picked = order[^2];
            Choose(await OpenCardMenuAsync(picked), "high", "Priority");
            for (var i = 0; i < 200 && (await StoredAsync(picked)).Priority != "high"; i++) await Task.Delay(100);
            await ExpectCardAsync(picked, "Card menu priority picker", innerOk: true);
            Choose(await OpenCardMenuAsync(picked), board.Lanes.First(l => l.Id == L2).Name, "Status");
            for (var i = 0; i < 200 && (await StoredAsync(picked)).LaneId != L2; i++) await Task.Delay(100);
            await ExpectCardAsync(picked, "Card menu status picker", L2, innerOk: true);

            // 6. Delete from the task panel: panel closes, successor card takes focus.
            Session.SelectTask(null); ResetInspectorDirty(); await Task.Delay(300);
            ids = await SeedAsync(L1, 3);
            async Task OpenPanelAsync(string id)
            {
                await FocusAsync(id);
                if (!page.HandleBoardKey(VirtualKey.Enter, false, false, false)) throw new InvalidOperationException("Enter was not handled.");
                await UntilAsync(() => Session.SelectedTask?.Id == id && Focused() is TextBox { Name: "InspectorTitleBox" });
                if (Focused() is not TextBox { Name: "InspectorTitleBox" }) throw new InvalidOperationException("Enter did not put focus in the panel title.");
            }

            await OpenPanelAsync(ids[1]);
            await DeleteSelectedTaskAsync();
            await ExpectCardAsync(ids[2], "Delete from the task panel");
            if (Session.SelectedTask is not null) throw new InvalidOperationException("Delete from the panel left a task selected.");
            await OpenPanelAsync(ids[2]);
            await DeleteSelectedTaskAsync();
            await ExpectCardAsync(ids[0], "Delete the last card from the task panel");

            // 7. Lane nudge follows the card; a picker keeps focus on the card.
            ids = await SeedAsync(L1, 2);
            await FocusAsync(ids[0]);
            NudgeSelectedTaskLaneFromKeyboard(1);
            await ExpectCardAsync(ids[0], "Lane nudge", L2);

            // 8. Adding: composer, New task dialog, Add lane form.
            var composerTitle = $"AF composer {suffix}";
            await page.AddFromComposerForTestAsync(L1, composerTitle);
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var composerId = board.Tasks.First(t => t.Title == composerTitle).Id;
            created.Add(composerId);
            await ExpectCardAsync(composerId, "Add from the composer");
            Session.SelectTask(null);

            var dialogTitle = $"AF dialog {suffix}";
            var adding = ShowNewTaskDialogAsync();
            var newTask = await WaitDialogAsync<NewTaskDialog>();
            Descendants(newTask).OfType<TextBox>().First(b => b.PlaceholderText == "What needs doing?").Text = dialogTitle;
            await PressDialogAsync("Create");
            await adding;
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var dialogId = board.Tasks.First(t => t.Title == dialogTitle).Id;
            created.Add(dialogId);
            await ExpectCardAsync(dialogId, "Add from the New task dialog");

            Invoke(Descendants(lanesHost).OfType<Button>().First(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "Add lane"));
            await UntilAsync(() => Descendants(lanesHost).OfType<TextBox>().Any(b => b.PlaceholderText == "Name"), 150);
            var laneName = $"AF added {suffix}";
            Descendants(lanesHost).OfType<TextBox>().First(b => b.PlaceholderText == "Name").Text = laneName;
            Invoke(Descendants(lanesHost).OfType<Button>().First(b => b.Content as string == "Add lane"));
            string? addedLane = null;
            for (var i = 0; i < 200 && addedLane is null; i++)
            {
                await Task.Delay(100);
                addedLane = Items().FirstOrDefault(f => !f.IsCard && f.LaneId is not null
                    && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(f).StartsWith(laneName))?.LaneId;
            }

            addedLane = addedLane ?? throw new InvalidOperationException("The added lane did not appear.");
            lanesMade.Add(addedLane);
            await ExpectHeaderAsync(addedLane, "Add lane");

            // 9. Lane header menu: Move right and Rename keep focus on that header.
            async Task LaneMenuAsync(string laneId, string text, string? sub = null)
            {
                var header = Header(laneId);
                await FocusAsync(CardIds(laneId)[0]);
                var handled = page.HandleBoardKey(VirtualKey.Escape, false, false, false); await UntilAsync(() => ReferenceEquals(Focused(), Header(laneId)), 80); header = Header(laneId);
                if (!ReferenceEquals(Focused(), header)) throw new InvalidOperationException($"Esc did not focus the lane header (handled={handled}): {Describe(Focused())}.");
                await Task.Delay(80);
                var menu = (MenuFlyout)header.ContextFlyout;
                menu.ShowAt(header);
                await UntilAsync(() => menu.IsOpen, 300);
                var items = sub is null ? menu.Items : menu.Items.OfType<MenuFlyoutSubItem>().First(s => s.Text == sub).Items;
                Invoke(items.OfType<MenuFlyoutItem>().First(i => i.Text == text));
            }

            await LaneMenuAsync(L1, "Move right");
            for (var i = 0; i < 200 && Items().Where(f => !f.IsCard).ToList().FindIndex(f => f.LaneId == L1) < Items().Where(f => !f.IsCard).ToList().FindIndex(f => f.LaneId == L2); i++)
                await Task.Delay(100);
            await ExpectHeaderAsync(L1, "Lane Move right");
            await LaneMenuAsync(L1, "Rename…");
            var rename = await WaitDialogAsync<ContentDialog>();
            Descendants(rename).OfType<TextBox>().First().Text = $"AF renamed {suffix}";
            await PressDialogAsync("Save");
            await UntilAsync(() => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(Header(L1)).StartsWith($"AF renamed"));
            await ExpectHeaderAsync(L1, "Lane Rename");

            // 10. A dialog that closes after the board rebuilt returns focus to the card.
            ids = await SeedAsync(L1, 2);
            ResetInspectorDirty(); page.SelectTask(await StoredAsync(ids[1])); await UntilAsync(() => Session.SelectedTask?.Id == ids[1] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 500); ResetInspectorDirty();
            await FocusAsync(ids[1]);
            var editing = ShowTaskEditorAsync();
            var editor = await WaitDialogAsync<ContentDialog>($"selected={Session.SelectedTask?.Id} done={editing.IsCompleted} dirty={Session.InspectorHasUnsavedChanges}");
            page.RerenderForTest();
            editor.Hide();
            await editing;
            await ExpectCardAsync(ids[1], "Editor dialog closed after a rebuild");
            Session.SelectTask(null);
            await Task.Delay(300);

            // 11. Not stealing: an external change rebuilds the board while the panel's title box has focus.
            ids = await SeedAsync(L1, 2);
            var titleBox = await PanelTitleAsync(ids[0]);
            var externalTitle = $"AF external {suffix}";
            board = await Task.Run(() => StoreClient.CreateTask(_storePath, L1, externalTitle));
            created.Add(board.Tasks.Single(t => t.Title == externalTitle).Id);
            Session.SetBoard(board);
            page.RerenderForTest();
            await Task.Delay(600);
            if (!ReferenceEquals(Focused(), titleBox)) throw new InvalidOperationException($"External rebuild stole focus: {Describe(Focused())}.");

            // 12. An expired request does not move focus.
            page.ExpectBoardFocus(BoardFocus.Leave, ids[1], fromPanel: true);
            page.ExpireBoardFocusForTest();
            Session.SetBoard(await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, ids[1])));
            page.RerenderForTest();
            await Task.Delay(400);
            if (!ReferenceEquals(Focused(), titleBox)) throw new InvalidOperationException($"Expired request moved focus to {Describe(Focused())}.");
            ExpectNotLost("Expired request", allowPanel: true);

            // 13. Archived-restore: archive from the card menu, restore through the dialog; focus lands on the restored card.
            Session.SelectTask(null); ResetInspectorDirty(); await Task.Delay(300);
            AppPreferences.ConfirmDeletes = false;
            ids = await SeedAsync(L1, 3);
            var archivedId = ids[1];
            var archivedTitle = (await StoredAsync(archivedId)).Title;
            Choose(await OpenCardMenuAsync(archivedId), "Archive");
            await ExpectCardAsync(ids[2], "Archive before restore");
            var restoring = ShowArchivedTasksForActiveProjectAsync();
            var archivedDialog = await WaitDialogAsync<ArchivedTasksDialog>();
            var archivedList = Descendants(archivedDialog).OfType<ListView>().First();
            var row = -1;
            for (var i = 0; i < 200 && row < 0; i++)
            {
                await Task.Delay(100);
                row = archivedList.Items.Select(item => item.ToString() ?? "").ToList().FindIndex(text => text.Contains(archivedTitle));
            }

            if (row < 0) throw new InvalidOperationException("The archived task did not appear in the archived dialog.");
            archivedList.SelectedIndex = row;
            await PressDialogAsync("Restore");
            await restoring;
            await ExpectCardAsync(archivedId, "Restore from the archived dialog");

            // 14. Counts as: the lane header keeps focus (reached with Esc from a card).
            await LaneMenuAsync(L1, "To do", "Counts as");
            for (var i = 0; i < 200 && (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Lanes.First(l => l.Id == L1).Status != "todo"; i++) await Task.Delay(100);
            await Task.Delay(400);
            await ExpectHeaderAsync(L1, "Lane Counts as");

            // 15. Delete lane (empty of the focus target): focus goes to the neighbouring header at the same position.
            var headerOrder = Items().Where(f => !f.IsCard).Select(f => f.LaneId!).ToList();
            var at = headerOrder.IndexOf(L2);
            headerOrder.RemoveAt(at);
            var neighbour = headerOrder[Math.Min(at, headerOrder.Count - 1)];
            var deletingLane = LaneMenuAsync(L2, "Delete lane…");
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete"); await deletingLane;
            await UntilAsync(() => !Items().Any(f => !f.IsCard && f.LaneId == L2));
            await ExpectHeaderAsync(neighbour, "Delete lane");
            return $"Board focus after commands: delete (key, confirmed, panel, palette, card menu), mark done, archive, pickers, lane nudge, add (composer, dialog, lane), lane header menu, archived restore, lane delete, counts as, dialog return, no stealing, and expired requests verified ({clock.Elapsed.TotalSeconds:0} s).";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            AppPreferences.ConfirmDeletes = previousConfirm;
            ResetInspectorDirty();
            Session.SelectTask(null);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { } // already deleted or archived by the check
            }

            foreach (var id in lanesMade)
            {
                try { await Task.Run(() => StoreClient.DeleteLane(_storePath, project.Id, id, lane0)); }
                catch { }
            }

            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
        }
    }

    /// <summary>List layout: where focus lands after each board command, and a layout switch keeps the focused task.</summary>
    private async Task<string> CheckBoardListFocusAfterCommandsAsync()
    {
        var clock = global::System.Diagnostics.Stopwatch.StartNew();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the list focus check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var lanesMade = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        var previousConfirm = AppPreferences.ConfirmDeletes;
        AppPreferences.OpenTaskInDialog = false;
        AppPreferences.ConfirmDeletes = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var lane0 = board.Lanes[0].Id;
        try
        {
            // L1 and L2 are adjacent; L3 is a Done lane, which the store puts last.
            var made = new List<string>();
            foreach (var (name, status) in new[] { ("L1", "doing"), ("L2", "doing"), ("L3", "done") })
            {
                board = await Task.Run(() => StoreClient.CreateLane(_storePath, project.Id, $"LF {name} {suffix}", status));
                made.Add(board.Lanes.Single(l => l.Name == $"LF {name} {suffix}").Id);
            }

            lanesMade.AddRange(made);
            var (L1, L2, L3) = (made[0], made[1], made[2]);

            Session.SetBoard(board);
            Session.SetBoardListView(true);
            await Task.Delay(500);
            if (!page.UsesListLayout) throw new InvalidOperationException("List layout did not activate.");
            var listHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "ListHost");
            var lanesHost = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost");
            StackPanel Host() => page.UsesListLayout ? listHost : lanesHost;
            List<BoardFocusItem> Items() => Descendants(Host()).OfType<BoardFocusItem>().ToList();
            List<string> RowIds(string laneId) => Items().Where(i => i.IsCard && i.LaneId == laneId).Select(i => i.TaskId!).ToList();
            List<string> Groups() => Items().Where(i => !i.IsCard).Select(i => i.LaneId!).ToList();
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            static string Name(object? o) => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(o as DependencyObject);
            string Describe(object? f) => $"{f?.GetType().Name} '{Name(f)}'";
            async Task<TaskSummary> StoredAsync(string id) =>
                (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.First(t => t.Id == id);

            // Fails when focus fell off the board: nowhere, the menu bar, the title bar, or any other chrome.
            void ExpectNotLost(string what)
            {
                var f = Focused() as DependencyObject;
                if (f is null or MenuBarItem or TitleBar || !MainWindow.IsInside(f, Host()))
                    throw new InvalidOperationException($"{what}: focus was lost to {Describe(f)}.");
            }

            async Task ExpectAsync(Func<BoardFocusItem, bool> match, string target, string what, bool innerOk = false)
            {
                BoardFocusItem? Current() => Focused() as BoardFocusItem ?? (innerOk ? Items().FirstOrDefault(i => ReferenceEquals(i.Inner, Focused())) : null);
                await UntilAsync(() => Current() is { } f0 && match(f0));
                ExpectNotLost(what);
                if (!(Current() is { } f && match(f)))
                    throw new InvalidOperationException($"{what}: expected {target}, focus is on {Describe(Focused())}; items [{string.Join(", ", Items().Select(Name))}].");
            }

            Task ExpectRowAsync(string id, string what, string? laneId = null, bool innerOk = false) =>
                ExpectAsync(f => f.IsCard && f.TaskId == id && (laneId is null || f.LaneId == laneId), $"row {id}", what, innerOk);
            Task ExpectHeaderAsync(string laneId, string what) =>
                ExpectAsync(f => !f.IsCard && f.LaneId == laneId, $"header of group {laneId}", what);

            // An emptied group disappears: its next group's header takes focus, else the new last group's.
            string HeaderAfterRemoving(string laneId)
            {
                var groups = Groups();
                var at = groups.IndexOf(laneId);
                groups.RemoveAt(at);
                return groups[Math.Min(at, groups.Count - 1)];
            }

            async Task<List<string>> SeedAsync(string laneId, int count)
            {
                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
                foreach (var old in board.Tasks.Where(t => t.LaneId == laneId).ToList())
                    board = await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, old.Id));
                for (var i = 0; i < count; i++)
                {
                    var title = $"LF {created.Count} {suffix}";
                    board = await Task.Run(() => StoreClient.CreateTask(_storePath, laneId, title));
                    created.Add(board.Tasks.Single(t => t.Title == title).Id);
                }

                Session.SetBoard(board);
                await UntilAsync(() => RowIds(laneId).Count == count, 400);
                var ids = RowIds(laneId);
                if (ids.Count != count) throw new InvalidOperationException($"Seeded {count} rows, the list shows {ids.Count}.");
                return ids;
            }

            async Task FocusAsync(string id)
            {
                await FocusOnAsync(page, id, 80);
                if (page.KeyboardFocusedTask?.Id != id) throw new InvalidOperationException($"{id} did not get keyboard focus.");
            }

            async Task<MenuFlyout> OpenRowMenuAsync(string id)
            {
                // The row must be the roving stop, or its button is not a tab stop and refuses focus; a late redraw can
                // replace the row between the two steps, so retry then.
                Button button;
                for (var attempt = 0; ; attempt++)
                {
                    await FocusAsync(id);
                    button = (Button)Items().First(i => i.TaskId == id).Inner!;
                    // Still focused a moment later: no redraw replaced it (a dead button's click reads as a mouse click).
                    if (button.Focus(FocusState.Keyboard)) { await Task.Delay(150); if (ReferenceEquals(Focused(), button) && button.FocusState == FocusState.Keyboard) break; }
                    if (attempt == 10) throw new InvalidOperationException($"The Task actions button of {id} did not keep focus.");
                }

                Invoke(button);
                await UntilAsync(() => button.Flyout.IsOpen, 300);
                return (MenuFlyout)button.Flyout;
            }

            async Task<TextBox> PanelTitleAsync(string id)
            {
                ResetInspectorDirty();
                page.SelectTask(await StoredAsync(id));
                for (var i = 0; i < 200; i++)
                {
                    await Task.Delay(100);
                    if (TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } panel
                        && Descendants(panel).OfType<TextBox>().FirstOrDefault(b => b.Name == "InspectorTitleBox") is { } box
                        && Session.SelectedTask?.Id == id && box.Focus(FocusState.Programmatic)) return box;
                }

                throw new InvalidOperationException("Task panel title box did not take focus.");
            }

            // 1. Delete key: middle -> next row, last -> previous row, only row -> next group's header, or the last group's.
            var ids = await SeedAsync(L1, 3);
            await SeedAsync(L2, 1);
            var other = await SeedAsync(L3, 1);
            if (Groups()[^1] != L3) throw new InvalidOperationException($"The Done check lane is not the last group: [{string.Join(", ", Groups())}].");
            await FocusAsync(ids[1]); await DeleteKeyAsync();
            await ExpectRowAsync(ids[2], "Delete a middle row");
            await FocusAsync(ids[2]); await DeleteKeyAsync();
            await ExpectRowAsync(ids[0], "Delete the last row of a group");
            var expected = HeaderAfterRemoving(L1);
            await FocusAsync(ids[0]); await DeleteKeyAsync();
            await ExpectHeaderAsync(expected, "Delete the only row of a group");
            expected = HeaderAfterRemoving(L3);
            await FocusAsync(other[0]); await DeleteKeyAsync();
            await ExpectHeaderAsync(expected, "Delete the only row of the last group");

            // 2. Confirmed delete: focus comes back from the dialog to the next row.
            AppPreferences.ConfirmDeletes = true;
            ids = await SeedAsync(L1, 3);
            await FocusAsync(ids[1]);
            var deleting = DeleteKeyAsync();
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete"); await deleting;
            await ExpectRowAsync(ids[2], "Confirmed delete");
            AppPreferences.ConfirmDeletes = false;

            // 3. Mark done, palette archive and palette delete: the neighbour row in the old group.
            ids = await SeedAsync(L1, 4);
            await FocusAsync(ids[0]); await MarkDoneKeyAsync();
            await ExpectRowAsync(ids[1], "Mark done", L1);
            ResetInspectorDirty(); page.SelectTask(await StoredAsync(ids[1])); await UntilAsync(() => Session.SelectedTask?.Id == ids[1] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            await FocusAsync(ids[1]);
            await TryRunShellPaletteCommandAsync("task-archive");
            await ExpectRowAsync(ids[2], "Palette archive");
            ResetInspectorDirty(); page.SelectTask(await StoredAsync(ids[2])); await UntilAsync(() => Session.SelectedTask?.Id == ids[2] && TaskPanelFrame.Content is TaskPanelPage { IsReady: true }, 350);
            await FocusAsync(ids[2]);
            await TryRunShellPaletteCommandAsync("task-delete");
            await ExpectRowAsync(ids[3], "Palette delete");

            // 4. The row's "..." menu opened from the keyboard.
            ids = await SeedAsync(L1, 5);
            AppPreferences.ConfirmDeletes = true;
            Choose(await OpenRowMenuAsync(ids[1]), "Delete task…");
            await WaitDialogAsync<ContentDialog>(); await PressDialogAsync("Delete");
            await ExpectRowAsync(ids[2], "Row menu delete");
            AppPreferences.ConfirmDeletes = false;
            Choose(await OpenRowMenuAsync(ids[2]), "Archive");
            await ExpectRowAsync(ids[3], "Row menu archive");
            Choose(await OpenRowMenuAsync(ids[4]), "Mark done");
            await ExpectRowAsync(ids[3], "Row menu mark done on the last row", L1);
            Choose(await OpenRowMenuAsync(ids[3]), "high", "Priority");
            for (var i = 0; i < 200 && (await StoredAsync(ids[3])).Priority != "high"; i++) await Task.Delay(100);
            await ExpectRowAsync(ids[3], "Row menu priority picker", innerOk: true);
            Choose(await OpenRowMenuAsync(ids[3]), board.Lanes.First(l => l.Id == L2).Name, "Status");
            for (var i = 0; i < 200 && (await StoredAsync(ids[3])).LaneId != L2; i++) await Task.Delay(100);
            await ExpectRowAsync(ids[3], "Row menu status picker", L2, innerOk: true);

            // 5. Delete from the task panel, then Ctrl+] follows the task into its new group.
            Session.SelectTask(null); ResetInspectorDirty(); await Task.Delay(300);
            ids = await SeedAsync(L1, 3);
            await FocusAsync(ids[1]);
            if (!page.HandleBoardKey(VirtualKey.Enter, false, false, false)) throw new InvalidOperationException("Enter was not handled.");
            await UntilAsync(() => Session.SelectedTask?.Id == ids[1] && Focused() is TextBox { Name: "InspectorTitleBox" });
            if (Focused() is not TextBox { Name: "InspectorTitleBox" }) throw new InvalidOperationException("Enter did not put focus in the panel title.");
            await DeleteSelectedTaskAsync();
            await ExpectRowAsync(ids[2], "Delete from the task panel");
            await FocusAsync(ids[0]);
            NudgeSelectedTaskLaneFromKeyboard(1);
            await ExpectRowAsync(ids[0], "Lane nudge", L2);

            // 6. New task dialog (Ctrl+N): the new row.
            Session.SelectTask(null);
            var dialogTitle = $"LF dialog {suffix}";
            var adding = ShowNewTaskDialogAsync();
            var newTask = await WaitDialogAsync<NewTaskDialog>();
            Descendants(newTask).OfType<TextBox>().First(b => b.PlaceholderText == "What needs doing?").Text = dialogTitle;
            await PressDialogAsync("Create");
            await adding;
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var dialogId = board.Tasks.First(t => t.Title == dialogTitle).Id;
            created.Add(dialogId);
            await ExpectRowAsync(dialogId, "Add from the New task dialog");

            // 7. Layout switches keep focus on the task; the Kanban Add row lands on the group header.
            Session.SelectTask(null); ResetInspectorDirty(); await Task.Delay(300);
            ids = await SeedAsync(L1, 2);
            await FocusAsync(ids[1]);
            Session.SetBoardListView(false);
            await ExpectRowAsync(ids[1], "List to Kanban");
            Session.SetBoardListView(true);
            await ExpectRowAsync(ids[1], "Kanban to list");
            Session.SetBoardListView(false);
            await ExpectRowAsync(ids[1], "List to Kanban again");
            page.HandleBoardKey(VirtualKey.Down, false, false, false);
            await UntilAsync(() => Name(Focused()) == "Add work item", 80);
            if (Name(Focused()) != "Add work item") throw new InvalidOperationException($"Down from the last card did not reach the Add row: {Describe(Focused())}.");
            Session.SetBoardListView(true);
            await ExpectHeaderAsync(L1, "Kanban Add row to list");

            // 8. From the palette with focus in the task panel: focus stays put, the roving stop follows the task.
            await FocusAsync(ids[1]);
            var titleBox = await PanelTitleAsync(ids[0]);
            void ExpectStay(string what)
            {
                if (!ReferenceEquals(Focused(), titleBox)) throw new InvalidOperationException($"{what} moved focus to {Describe(Focused())}.");
                var stops = Items().Where(i => i.IsTabStop).Select(i => i.TaskId).ToList();
                if (stops.Count != 1 || stops[0] != ids[1]) throw new InvalidOperationException($"{what}: roving stop is on [{string.Join(", ", stops)}], expected {ids[1]}.");
            }

            await TryRunShellPaletteCommandAsync("layout-kanban");
            await UntilAsync(() => { ExpectStay(""); return true; }, 400);
            ExpectStay("Palette Kanban");
            await TryRunShellPaletteCommandAsync("layout-list");
            await UntilAsync(() => { ExpectStay(""); return true; }, 400);
            ExpectStay("Palette list");
            return $"Board list focus after commands: delete (key, confirmed, panel, palette, row menu; next/previous row, next and last group header), mark done, archive, pickers, lane nudge, New task dialog, layout switches (focus kept, Add row to header, palette leaves focus, roving follows) verified ({clock.Elapsed.TotalSeconds:0} s).";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            AppPreferences.ConfirmDeletes = previousConfirm;
            ResetInspectorDirty();
            Session.SelectTask(null);
            Session.SetBoardListView(false);
            AppPreferences.UpdateBoard(project.Id, bd => bd with { ListLayout = null }); // the palette steps above remembered List for this project
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { } // already deleted or archived by the check
            }

            foreach (var id in lanesMade)
            {
                try { await Task.Run(() => StoreClient.DeleteLane(_storePath, project.Id, id, lane0)); }
                catch { }
            }

            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(400);
        }
    }

    // Links: the Blocked chip and card name in both layouts and both densities, the panel rows, adding from the panel and
    // the focus rules for removing (next row, else previous, else Add link).
    private async Task<string> CheckLinksAsync()
    {
        var clock = global::System.Diagnostics.Stopwatch.StartNew();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the links check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var created = new List<string>();
        var previousDialog = AppPreferences.OpenTaskInDialog;
        var previousCompact = AppPreferences.Board(project.Id).Compact;
        var previousList = Session.BoardListView;
        AppPreferences.OpenTaskInDialog = false;
        Session.SelectTask(null);
        ResetInspectorDirty();
        try
        {
            var lane0 = (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Lanes[0].Id;
            foreach (var name in new[] { "blocker", "blocked" })
            {
                var title = $"LK {name} {suffix}";
                var made = await Task.Run(() => StoreClient.CreateTask(_storePath, lane0, title));
                created.Add(made.Tasks.Single(t => t.Title == title).Id);
            }

            var (blocker, blocked) = (created[0], created[1]);
            var board = await Task.Run(() => StoreClient.AddLink(_storePath, project.Id, blocker, LinkKind.Blocks, blocked));
            if (board.Blocked.GetValueOrDefault(blocked) != 1 || board.Blocked.ContainsKey(blocker))
                throw new InvalidOperationException("The core did not report the task as blocked.");
            Session.SetBoard(board);
            static string Name(object? o) => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(o as DependencyObject);
            object? Focused() => FocusManager.GetFocusedElement(RootGrid.XamlRoot);
            string Describe(object? f) => $"{f?.GetType().Name} '{Name(f)}'";

            // 1. Badge and card name: both layouts, both densities.
            foreach (var list in new[] { false, true })
            {
                foreach (var compact in new[] { false, true })
                {
                    AppPreferences.UpdateBoard(project.Id, display => display with { Compact = compact });
                    Session.SetBoardListView(list);
                    await UntilAsync(() => Descendants(RootFrame).OfType<StackPanel>().First(i => i.Name == (list ? "ListHost" : "LanesHost")) is var h
                        && Descendants(h).OfType<BoardFocusItem>().FirstOrDefault(i => i.IsCard && i.TaskId == blocked) is { } c
                        && Name(c).EndsWith(", blocked by 1", StringComparison.Ordinal) && Descendants(c).OfType<TextBlock>().Any(t => t.Text == "Blocked" && t.ActualWidth > 0), 500);
                    var layout = $"{(list ? "list" : "Kanban")}{(compact ? " compact" : string.Empty)}";
                    var host = Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == (list ? "ListHost" : "LanesHost"));
                    BoardFocusItem Card(string id) => Descendants(host).OfType<BoardFocusItem>().FirstOrDefault(i => i.IsCard && i.TaskId == id)
                        ?? throw new InvalidOperationException($"{layout}: no card for {id}.");
                    var card = Card(blocked);
                    if (!Name(card).EndsWith(", blocked by 1", StringComparison.Ordinal))
                        throw new InvalidOperationException($"{layout}: card name is '{Name(card)}'.");
                    var chip = Descendants(card).OfType<TextBlock>().FirstOrDefault(t => t.Text == "Blocked")
                        ?? throw new InvalidOperationException($"{layout}: no Blocked chip.");
                    if (!InsideHorizontalBounds(chip, card)) throw new InvalidOperationException($"{layout}: the Blocked chip is clipped.");
                    if (Name(Card(blocker)).Contains("blocked", StringComparison.Ordinal)
                        || Descendants(Card(blocker)).OfType<TextBlock>().Any(t => t.Text == "Blocked"))
                        throw new InvalidOperationException($"{layout}: the blocker is marked blocked.");
                }
            }

            AppPreferences.UpdateBoard(project.Id, display => display with { Compact = previousCompact });
            Session.SetBoardListView(previousList);
            await Task.Delay(300);

            // 2. Panel rows for the blocked task.
            ResetInspectorDirty();
            page.SelectTask(board.Tasks.First(t => t.Id == blocked));
            TaskPanelPage? panel = null;
            for (var i = 0; i < 200 && panel is null; i++)
            {
                await Task.Delay(100);
                if (TaskPanelFrame.Content is TaskPanelPage { IsLoaded: true } p && Session.SelectedTask?.Id == blocked
                    && Descendants(p).OfType<Button>().Any(b => Name(b).StartsWith("Remove link: blocked by ", StringComparison.Ordinal))
                    // the blocker-title row can load after the Remove button at 800 px
                    && Descendants(p).OfType<Button>().Any(b => b.IsLoaded && Name(b).Contains($"LK blocker {suffix}") && !Name(b).StartsWith("Remove", StringComparison.Ordinal))) panel = p;
            }

            if (panel is null) throw new InvalidOperationException("The panel did not list the blocked-by row.");
            Button? ByName(Func<string, bool> match) => Descendants(panel).OfType<Button>().FirstOrDefault(b => b.IsLoaded && match(Name(b)));
            if (ByName(n => n.Length > 0 && n.Contains($"LK blocker {suffix}") && !n.StartsWith("Remove", StringComparison.Ordinal)) is null)
                throw new InvalidOperationException("The blocker row button is missing.");
            if (!Name(ByName(n => n.StartsWith("Remove link: blocked by ", StringComparison.Ordinal))!).EndsWith($"LK blocker {suffix}", StringComparison.Ordinal))
                throw new InvalidOperationException("The remove button does not name the link.");

            // 3. Add from the panel (the dialog, evidence): focus lands on the new row.
            var addButton = ByName(n => n == "Add link…") ?? throw new InvalidOperationException("The panel has no Add link button.");
            addButton.Focus(FocusState.Programmatic);
            var adding = AddLinkAsync(Session.SelectedTask);
            var dialog = await WaitDialogAsync<AddLinkDialog>();
            dialog.KindBox.SelectedIndex = 3;
            dialog.ReferenceBox.Text = "https://example.com/spec";
            await PressDialogAsync("Add link");
            await adding;
            await UntilAsync(() => Focused() is Button b && Name(b) == "Open https://example.com/spec", 400);
            if (Focused() is not Button { } added || Name(added) != "Open https://example.com/spec")
                throw new InvalidOperationException($"After adding from the panel focus is on {Describe(Focused())}.");

            // A file path is shown in Explorer, never run; a refused link is reported inline and nothing changes.
            board = await Task.Run(() => StoreClient.AddLink(_storePath, project.Id, blocked, LinkKind.Evidence, @"C:\openboard-links-test.txt"));
            Session.SetBoard(board);
            await panel.RefreshLinksAsync();
            await UntilAsync(() => ByName(n => n == @"Show in Explorer: C:\openboard-links-test.txt") is not null, 300); // new buttons count as loaded after the next layout pass
            if (ByName(n => n == @"Show in Explorer: C:\openboard-links-test.txt") is null)
                throw new InvalidOperationException("A path reference does not offer Show in Explorer.");

            // A linked task changing elsewhere (done here via the store, then the normal board reload) updates the row
            // without rebuilding the others, so focus on an unchanged row stays put.
            var keep = ByName(n => n == "Open https://example.com/spec") ?? throw new InvalidOperationException("The url evidence row is missing.");
            keep.Focus(FocusState.Programmatic);
            Session.SetBoard(await Task.Run(() => StoreClient.MarkDone(_storePath, project.Id, blocker)));
            await UntilAsync(() => ByName(n => n.EndsWith($"LK blocker {suffix} (done)", StringComparison.Ordinal)) is not null);
            if (ByName(n => n.EndsWith($"LK blocker {suffix} (done)", StringComparison.Ordinal)) is null)
                throw new InvalidOperationException("The blocker row did not show (done) after the reload.");
            if (Name(Focused()) != "Open https://example.com/spec")
                throw new InvalidOperationException($"A link reload moved focus to {Describe(Focused())}.");
            keep = (Button)Focused()!; // the rebuild replaced the row; from here on it must stay
            await Task.Delay(300);
            board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            Session.SetBoard(board); // nothing changed: the rows must not be rebuilt
            await Task.Delay(500);
            if (!ReferenceEquals(Focused(), keep))
                throw new InvalidOperationException($"An unchanged reload rebuilt the focused row; focus is on {Describe(Focused())}.");

            // 4. Remove: next row, else previous, else Add link.
            async Task RemoveAsync(string rowName, string expectFocus, string what)
            {
                Button? button = null;
                for (var i = 0; i < 200 && button is null; i++)
                {
                    button = ByName(n => n == $"Remove link: {rowName}");
                    if (button is null) await Task.Delay(50); // a rebuilt row counts as loaded after the next layout pass
                }

                if (button is null) throw new InvalidOperationException($"{what}: no remove button for {rowName}.");
                button.Focus(FocusState.Programmatic);
                Invoke(button);
                await UntilAsync(() => Name(Focused()) == expectFocus);
                if (Name(Focused()) != expectFocus) throw new InvalidOperationException($"{what}: expected focus on '{expectFocus}', it is on {Describe(Focused())}.");
                if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is DependencyObject f && f is MenuBarItem or TitleBar)
                    throw new InvalidOperationException($"{what}: focus fell to the chrome.");
                if (Descendants(panel).OfType<TextBlock>().FirstOrDefault(t => t.Name == "PanelStatus")?.Text != "Link removed")
                    throw new InvalidOperationException($"{what}: the status did not say 'Link removed'.");
            }

            // Rows are ordered Blocked by, Evidence (url), Evidence (path).
            var blockerRow = Name(ByName(n => n.StartsWith("Remove link: blocked by ", StringComparison.Ordinal))!)["Remove link: blocked by ".Length..];
            await RemoveAsync("evidence https://example.com/spec", @"Show in Explorer: C:\openboard-links-test.txt", "Remove a middle row");
            await RemoveAsync(@"evidence C:\openboard-links-test.txt", blockerRow, "Remove the last row");
            await RemoveAsync($"blocked by {blockerRow}", "Add link…", "Remove the only row");
            return $"Links: Blocked chip and card name (Kanban, list, compact), panel rows, add from the panel, focus after remove (next, previous, Add link) verified ({clock.Elapsed.TotalSeconds:0} s).";
        }
        finally
        {
            AppPreferences.OpenTaskInDialog = previousDialog;
            AppPreferences.UpdateBoard(project.Id, display => display with { Compact = previousCompact });
            ResetInspectorDirty();
            Session.SelectTask(null);
            page.ClearTaskSelection();
            Session.SetBoardListView(previousList);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); }
                catch { }
            }

            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(400);
        }
    }

    // The Done lane as a rail: collapse, name and count, open by invoking, hide, and another project is left alone.
    private async Task<string> CheckDoneLaneAsync()
    {
        var clock = global::System.Diagnostics.Stopwatch.StartNew();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the Done lane check.");
        var previous = AppPreferences.Board(project.Id).DoneLane;
        var previousList = Session.BoardListView;
        string? created = null;
        try
        {
            Session.SetBoardListView(false);
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var done = board.Lanes.First(lane => lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase));
            var title = $"DL {Guid.NewGuid():N}"[..9];
            var made = await Task.Run(() => StoreClient.CreateTask(_storePath, done.Id, title));
            created = made.Tasks.Single(t => t.Title == title).Id;
            Session.SetBoard(made);
            static string Name(object? o) => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(o as DependencyObject);
            // Only the Kanban host: the list host can still hold the rows of an earlier list-view step.
            List<BoardFocusItem> Items() => Descendants(Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost"))
                .OfType<BoardFocusItem>().ToList();
            AppPreferences.UpdateBoard(project.Id, display => display with { DoneLane = DoneLaneState.Collapsed });
            await UntilAsync(() => Items().Any(item => item.IsRail && item.ActualWidth > 20));
            var rail = Items().SingleOrDefault(item => item.IsRail) ?? throw new InvalidOperationException("Collapsed: no rail.");
            if (!Name(rail).StartsWith($"{done.Name}, ", StringComparison.Ordinal) || !Name(rail).Contains("collapsed", StringComparison.Ordinal))
                throw new InvalidOperationException($"Collapsed: rail name is '{Name(rail)}'.");
            if (Items().Any(item => item.TaskId == created)) throw new InvalidOperationException("Collapsed: a Done card is still shown.");
            if (rail.ActualWidth < 20) throw new InvalidOperationException("Collapsed: the rail has no width.");

            // Keyboard: the rail takes focus as a tab stop, and Enter opens it.
            page.FocusLaneForTest(done.Id);
            await UntilAsync(() => FocusManager.GetFocusedElement(RootGrid.XamlRoot) is BoardFocusItem { IsRail: true, IsTabStop: true }, 200);
            if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is not BoardFocusItem { IsRail: true, IsTabStop: true })
                throw new InvalidOperationException($"Collapsed: the rail did not take keyboard focus (focused: {FocusManager.GetFocusedElement(RootGrid.XamlRoot)?.GetType().Name}).");
            if (!page.HandleBoardKey(global::Windows.System.VirtualKey.Enter, false, false, false))
                throw new InvalidOperationException("Collapsed: Enter on the rail was not handled.");
            await UntilAsync(() => !Items().Any(item => item.IsRail));
            if (Items().Any(item => item.IsRail)) throw new InvalidOperationException("Collapsed: Enter did not open the lane.");
            AppPreferences.UpdateBoard(project.Id, display => display with { DoneLane = DoneLaneState.Collapsed });
            await UntilAsync(() => Items().Any(item => item.IsRail && item.ActualWidth > 20));
            rail = Items().Single(item => item.IsRail);

            Invoke(rail);
            await UntilAsync(() => !Items().Any(item => item.IsRail) && Items().Any(item => item.TaskId == created));
            if (Items().Any(item => item.IsRail) || !Items().Any(item => item.TaskId == created))
                throw new InvalidOperationException("Invoking the rail did not open the lane.");
            if (AppPreferences.Board(project.Id).DoneLane != DoneLaneState.Expanded) throw new InvalidOperationException("Invoking the rail did not save Expanded.");

            AppPreferences.UpdateBoard(project.Id, display => display with { DoneLane = DoneLaneState.Hidden });
            await UntilAsync(() => !Items().Any(item => item.IsRail || item.TaskId == created || item.LaneId == done.Id));
            if (Items().Any(item => item.IsRail || item.TaskId == created || item.LaneId == done.Id))
                throw new InvalidOperationException("Hidden: the Done lane is still on the board.");
            if (AppPreferences.Board("no-such-project").DoneLane != DoneLaneState.Expanded)
                throw new InvalidOperationException("Another project's Done lane changed.");
            return $"Done lane: collapse to a named rail, open by invoke, hide, per project verified ({clock.Elapsed.TotalSeconds:0} s).";
        }
        finally
        {
            AppPreferences.UpdateBoard(project.Id, display => display with { DoneLane = previous });
            Session.SetBoardListView(previousList);
            if (created is not null)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, created)); }
                catch { }
            }

            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(400);
        }
    }

    // List layout: a drop on a group header lands first in that lane, on a row in that lane, and on the collapsed Done row marks done.
    private async Task<string> CheckListDropTargetsAsync()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the list drop check.");
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var previousDisplay = AppPreferences.Board(project.Id);
        var previousList = Session.BoardListView;
        var made = new List<string>();
        var created = new List<string>();
        var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
        var lane0 = board.Lanes[0].Id;
        try
        {
            foreach (var (name, status) in new[] { ("A", "doing"), ("B", "doing"), ("D", "done") })
            {
                board = await Task.Run(() => StoreClient.CreateLane(_storePath, project.Id, $"LD {name} {suffix}", status));
                var lane = board.Lanes.Single(l => l.Name == $"LD {name} {suffix}").Id;
                made.Add(lane);
                board = await Task.Run(() => StoreClient.CreateTask(_storePath, lane, $"LD task {name} {suffix}"));
                created.Add(board.Tasks.Single(t => t.Title == $"LD task {name} {suffix}").Id);
            }

            AppPreferences.UpdateBoard(project.Id, d => d with { DoneLane = DoneLaneState.Expanded });
            Session.SetBoard(board);
            Session.SetBoardListView(true);
            await UntilAsync(() => page.ListDropForTest(made[1], "header") == $"{made[1]}:0", 500);
            if (!page.UsesListLayout) throw new InvalidOperationException("List layout did not activate.");
            void Expect(string laneId, string part, string want)
            {
                var got = page.ListDropForTest(laneId, part);
                if (got != want) throw new InvalidOperationException($"List drop on the {part} of {laneId}: got {got}, wanted {want}.");
            }

            Expect(made[1], "header", $"{made[1]}:0");
            Expect(made[0], "header", $"{made[0]}:0");
            Expect(made[1], "row", $"{made[1]}:1");
            AppPreferences.UpdateBoard(project.Id, d => d with { DoneLane = DoneLaneState.Collapsed });
            var done = board.Lanes.Where(l => l.Status.Equals("done", StringComparison.OrdinalIgnoreCase)).Select(l => l.Id).First(id => made.Contains(id));
            await UntilAsync(() => page.ListDropForTest(done, "stack").StartsWith(done + ":", StringComparison.Ordinal), 500);
            if (!page.ListDropForTest(done, "stack").StartsWith(done + ":", StringComparison.Ordinal))
                throw new InvalidOperationException("The collapsed Done row in List is not a drop target.");
            return "List drop targets: headers, rows and the collapsed Done row resolve to their lane.";
        }
        finally
        {
            Session.SetBoardListView(previousList);
            AppPreferences.UpdateBoard(project.Id, _ => previousDisplay);
            foreach (var id in created)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, id)); } catch { }
            }
            foreach (var id in made)
            {
                try { await Task.Run(() => StoreClient.DeleteLane(_storePath, project.Id, id, lane0)); } catch { }
            }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(300);
        }
    }

    private async Task<string> CheckSwimlanesAsync()
    {
        var clock = global::System.Diagnostics.Stopwatch.StartNew();
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        if (!TryGetBoardPage(out var page) || page is null) throw new InvalidOperationException("No board page for the swimlane check.");
        var previousDisplay = AppPreferences.Board(project.Id);
        var previousEnabled = AppPreferences.SwimlanesEnabled;
        var previousList = Session.BoardListView;
        string? created = null, labelId = null, moduleId = null;
        try
        {
            Session.SetBoardListView(false);
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id));
            var lane = board.Lanes.First(l => !l.Status.Equals("done", StringComparison.OrdinalIgnoreCase));
            var title = $"SW {Guid.NewGuid():N}"[..9];
            created = (await Task.Run(() => StoreClient.CreateTask(_storePath, lane.Id, title))).Tasks.Single(t => t.Title == title).Id;
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(300);
            static string Name(object? o) => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(o as DependencyObject);
            DependencyObject Host() => Descendants(RootFrame).OfType<StackPanel>().First(item => item.Name == "LanesHost");
            List<Button> RowHeaders() => Descendants(Host()).OfType<Button>().Where(b => Name(b).Contains(" work item") && (Name(b).EndsWith("expanded") || Name(b).EndsWith("collapsed"))).ToList();
            // Off by default: choosing a grouping does nothing until Settings turns swimlanes on.
            AppPreferences.SwimlanesEnabled = false;
            AppPreferences.UpdateBoard(project.Id, display => display with { Swimlanes = BoardSwimlanes.Priority });
            await Task.Delay(400);
            if (RowHeaders().Count != 0) throw new InvalidOperationException("Swimlane rows are shown while the setting is off.");

            AppPreferences.SwimlanesEnabled = true;
            await UntilAsync(() => RowHeaders().Count == 5);
            if (RowHeaders().Count != 5) throw new InvalidOperationException($"Priority mode: {RowHeaders().Count} row headers, not 5.");
            if (!Name(RowHeaders()[0]).StartsWith("Urgent, ", StringComparison.Ordinal) || !Name(RowHeaders()[4]).StartsWith("No priority, ", StringComparison.Ordinal))
                throw new InvalidOperationException($"Priority rows are in the wrong order: {Name(RowHeaders()[0])} … {Name(RowHeaders()[4])}.");

            // Drop on the High row: the task takes that priority and stays in its lane.
            await page.DropOnRowForTestAsync(created, lane.Id, "priority:high");
            await Task.Delay(300);
            var moved = (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.Single(t => t.Id == created);
            if (moved.Priority != "high" || moved.LaneId != lane.Id) throw new InvalidOperationException($"Drop on High: priority {moved.Priority}, lane {moved.LaneId}.");

            // Collapse and expand a row from the keyboard path (Invoke), with focus kept on its header.
            Invoke(RowHeaders().First(b => Name(b).StartsWith("High, ", StringComparison.Ordinal)));
            await UntilAsync(() => RowHeaders().Any(b => Name(b).StartsWith("High, ", StringComparison.Ordinal) && Name(b).Contains("collapsed")));
            if (!RowHeaders().Any(b => Name(b).StartsWith("High, ", StringComparison.Ordinal) && Name(b).Contains("collapsed")))
                throw new InvalidOperationException("The High row did not collapse.");
            await UntilAsync(() => FocusManager.GetFocusedElement(RootGrid.XamlRoot) is Button b && Name(b).StartsWith("High, ", StringComparison.Ordinal), 300);
            if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is not Button focused || !Name(focused).StartsWith("High, ", StringComparison.Ordinal))
                throw new InvalidOperationException($"Focus did not return to the High row header (focused: {FocusManager.GetFocusedElement(RootGrid.XamlRoot)?.GetType().Name}).");
            Invoke(RowHeaders().First(b => Name(b).StartsWith("High, ", StringComparison.Ordinal)));
            await UntilAsync(() => RowHeaders().Any(b => Name(b).StartsWith("High, ", StringComparison.Ordinal) && Name(b).Contains("expanded")));

            // Label and Module: one row per label or module plus the "No ..." row, and a drop adds, moves or clears the value.
            var tag = Guid.NewGuid().ToString("N")[..6];
            var labelName = $"SW label {tag}";
            var moduleName = $"SW module {tag}";
            labelId = (await Task.Run(() => StoreClient.CreateLabel(_storePath, project.Id, labelName))).Labels.Single(l => l.Name == labelName).Id;
            moduleId = (await Task.Run(() => StoreClient.CreateModule(_storePath, project.Id, moduleName))).Modules.Single(m => m.Name == moduleName).Id;
            bool HasRow(string prefix) => RowHeaders().Any(b => Name(b).StartsWith(prefix, StringComparison.Ordinal));
            async Task<TaskSummary> StoredAsync() => (await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id))).Tasks.Single(t => t.Id == created);

            AppPreferences.UpdateBoard(project.Id, display => display with { Swimlanes = BoardSwimlanes.Label });
            await UntilAsync(() => HasRow($"{labelName}, ") && HasRow("No label, "));
            if (!HasRow($"{labelName}, ") || !HasRow("No label, ")) throw new InvalidOperationException("Label mode: no row for the new label, or no 'No label' row.");
            await page.DropOnRowForTestAsync(created, lane.Id, $"label:{labelId}");
            await Task.Delay(300);
            if (!(await StoredAsync()).LabelIds.SequenceEqual([labelId])) throw new InvalidOperationException("Drop on a label row did not add the label.");
            await UntilAsync(() => HasRow($"{labelName}, 1 work item, "));
            if (!HasRow($"{labelName}, 1 work item, ")) throw new InvalidOperationException("The label row does not count the task.");
            await page.DropOnRowForTestAsync(created, lane.Id, "label:none");
            await Task.Delay(300);
            if ((await StoredAsync()).LabelIds.Count != 0) throw new InvalidOperationException("Drop on 'No label' did not clear the label.");

            AppPreferences.UpdateBoard(project.Id, display => display with { Swimlanes = BoardSwimlanes.Module });
            await UntilAsync(() => HasRow($"{moduleName}, ") && HasRow("No module, "));
            if (!HasRow($"{moduleName}, ") || !HasRow("No module, ")) throw new InvalidOperationException("Module mode: no row for the new module, or no 'No module' row.");
            await page.DropOnRowForTestAsync(created, lane.Id, $"module:{moduleId}");
            await Task.Delay(300);
            if ((await StoredAsync()).ModuleId != moduleId) throw new InvalidOperationException("Drop on a module row did not set the module.");
            await page.DropOnRowForTestAsync(created, lane.Id, "module:none");
            await Task.Delay(300);
            if (!string.IsNullOrEmpty((await StoredAsync()).ModuleId)) throw new InvalidOperationException("Drop on 'No module' did not clear the module.");

            // Switching to None puts the plain lanes back.
            AppPreferences.UpdateBoard(project.Id, display => display with { Swimlanes = BoardSwimlanes.None });
            await UntilAsync(() => RowHeaders().Count == 0);
            if (RowHeaders().Count != 0) throw new InvalidOperationException("None: swimlane rows are still shown.");
            return $"Swimlanes: off by default, priority, label and module rows, drop reassigns, collapse keeps focus verified ({clock.Elapsed.TotalSeconds:0} s).";
        }
        finally
        {
            AppPreferences.UpdateBoard(project.Id, _ => previousDisplay);
            AppPreferences.SwimlanesEnabled = previousEnabled;
            Session.SetBoardListView(previousList);
            if (created is not null)
            {
                try { await Task.Run(() => StoreClient.DeleteTask(_storePath, project.Id, created)); }
                catch { }
            }

            if (labelId is not null) { try { await Task.Run(() => StoreClient.DeleteLabel(_storePath, project.Id, labelId)); } catch { } }
            if (moduleId is not null) { try { await Task.Run(() => StoreClient.DeleteModule(_storePath, project.Id, moduleId)); } catch { } }
            Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(_storePath, project.Id)));
            await Task.Delay(400);
        }
    }

    // Shared by the board focus self-tests.
    private static void Invoke(FrameworkElement element)
    {
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) invoke.Invoke();
        else if (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle) is Microsoft.UI.Xaml.Automation.Provider.IToggleProvider toggle) toggle.Toggle();
        else throw new InvalidOperationException($"{element.GetType().Name} cannot be invoked.");
    }

    // Presses a button of the open modal (by its text) and waits for that modal to go: a closing one ignores clicks.
    private static async Task PressDialogAsync(string label)
    {
        ContentDialog? dialog = null;
        Button? button = null;
        for (var i = 0; i < 200 && button is null; i++)
        {
            await Task.Delay(100);
            dialog = ShellDialogs.OpenDialog;
            button = dialog is null ? null : Descendants(dialog).OfType<Button>().FirstOrDefault(b => b.Content as string == label && b.IsLoaded);
        }

        Invoke(button ?? throw new InvalidOperationException($"Dialog button '{label}' did not appear."));
        await UntilAsync(() => !ReferenceEquals(ShellDialogs.OpenDialog, dialog));
    }

    private static async Task<T> WaitDialogAsync<T>(string detail = "") where T : ContentDialog
    {
        for (var i = 0; i < 200; i++)
        {
            if (ShellDialogs.OpenDialog is T d && d.IsLoaded && Descendants(d).OfType<Control>().Any(c => c.IsLoaded && c.ActualWidth > 0))
            {
                await Task.Delay(300);
                return d;
            }
            await Task.Delay(100);
        }

        throw new InvalidOperationException($"{typeof(T).Name} did not open. {detail}");
    }

    private static void Choose(MenuFlyout menu, string text, string? sub = null)
    {
        var items = sub is null ? menu.Items : menu.Items.OfType<MenuFlyoutSubItem>().First(s => s.Text == sub).Items;
        Invoke(items.OfType<MenuFlyoutItem>().First(i => i.Text == text));
    }

    private static bool InsideHorizontalBounds(FrameworkElement element, FrameworkElement host)
    {
        if (element.ActualWidth <= 0 || element.Visibility != Visibility.Visible) return false;
        var point = element.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(0, 0));
        return point.X >= -1 && point.X + element.ActualWidth <= host.ActualWidth + 1;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
