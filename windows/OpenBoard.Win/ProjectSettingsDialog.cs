using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class ProjectSettingsDialog : ContentDialog
{
  private readonly string _storePath;
  private readonly TextBox _nameBox;
  private readonly TextBox _keyBox;
  private readonly TextBox _iconBox;
  private readonly TextBox _notesBox;
  private readonly TextBox _repoBox;

  public ProjectSummary? SavedProject { get; private set; }

  public ProjectSettingsDialog(string storePath, ProjectSummary project)
  {
    _storePath = storePath;
    Title = "Project settings";
    PrimaryButtonText = "Save";
    CloseButtonText = "Cancel";
    DefaultButton = ContentDialogButton.Primary;
    _nameBox = new TextBox { Header = "Name", Text = project.Name };
    _keyBox = new TextBox { Header = "Key", Text = project.Key, PlaceholderText = "WEB" };
    _iconBox = new TextBox { Header = "Icon", Text = project.Icon, PlaceholderText = "Emoji" };
    DialogChrome.StyleField(_nameBox);
    DialogChrome.StyleField(_keyBox);
    DialogChrome.StyleField(_iconBox);
    var pickIcon = new Button { Content = "Pick icon…", HorizontalAlignment = HorizontalAlignment.Left };
    var iconFlyout = new Flyout();
    iconFlyout.Content = IconPickerDialog.CreatePickerContent(icon =>
    {
      _iconBox.Text = icon;
      iconFlyout.Hide();
    });
    pickIcon.Flyout = iconFlyout;
    _notesBox = new TextBox
    {
      Header = "Description",
      Text = project.Notes,
      AcceptsReturn = true,
      TextWrapping = TextWrapping.Wrap,
      MinHeight = 80,
    };
    DialogChrome.StyleField(_notesBox);
    pickIcon.Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"];
    _repoBox = new TextBox { Header = "Git repository folder", PlaceholderText = @"C:\code\my-project" };
    DialogChrome.StyleField(_repoBox);
    string? repoBefore = null;
    try { repoBefore = StoreClient.LoadProjectRepository(storePath, project.Id); } catch { /* shown when saving */ }
    _repoBox.Text = repoBefore ?? string.Empty;
    var browse = new Button { Content = "Browse…", HorizontalAlignment = HorizontalAlignment.Left };
    browse.Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"];
    browse.Click += async (_, _) =>
    {
      if (App.MainWindowInstance is not { } window) return;
      var picker = new Windows.Storage.Pickers.FolderPicker();
      picker.FileTypeFilter.Add("*");
      WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle.Get(window));
      if (await picker.PickSingleFolderAsync() is { } folder) _repoBox.Text = folder.Path;
    };
    var saveError = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = true };

    var body = new StackPanel
    {
      Spacing = 10,
      Children =
      {
        DialogChrome.EnsureLabeled(_nameBox),
        DialogChrome.EnsureLabeled(_keyBox),
        DialogChrome.EnsureLabeled(_iconBox),
        pickIcon,
        DialogChrome.EnsureLabeled(_notesBox),
        DialogChrome.EnsureLabeled(_repoBox),
        browse,
        DialogChrome.Hint("Lets tasks link to Git commits. This folder is stored on this PC only and is not synced or exported."),
        saveError,
        new ProjectConnectorsPanel(storePath, project),
        DialogChrome.Hint("Tasks show as KEY-12. Use Theme… in the sidebar for colors and grain."),
      },
    };

    Content = DialogChrome.Scroll(DialogChrome.Panel(body));

    PrimaryButtonClick += async (_, args) =>
    {
      var deferral = args.GetDeferral();
      try
      {
        var request = new UpdateProjectThemeRequest
        {
          ProjectId = project.Id,
          Name = _nameBox.Text.Trim(),
          Key = _keyBox.Text.Trim().ToUpperInvariant(),
          Icon = _iconBox.Text.Trim(),
          Notes = _notesBox.Text,
        };
        var repo = _repoBox.Text.Trim();
        if (repo != (repoBefore ?? string.Empty))
        {
          await Task.Run(() => StoreClient.SetProjectRepository(_storePath, project.Id, repo)); // checks it is a Git repository
          repoBefore = repo;
        }

        var projects = await Task.Run(() => StoreClient.UpdateProject(_storePath, request));
        SavedProject = projects.FirstOrDefault(item => item.Id == project.Id);
        if (SavedProject is null)
        {
          args.Cancel = true;
        }
      }
      catch (Exception error)
      {
        args.Cancel = true;
        saveError.Title = "Could not save project";
        saveError.Message = error.Message;
        saveError.IsOpen = true;
      }
      finally
      {
        deferral.Complete();
      }
    };
  }
}
