using Microsoft.UI.Xaml.Controls;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class ImportJsonDialog : ContentDialog
{
    private readonly RadioButton _merge;
    private readonly RadioButton _replace;

    public ImportJsonDialog()
    {
        Title = "Import JSON";
        PrimaryButtonText = "Import";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        _merge = new RadioButton
        {
            Content = "Merge — add and update; keep projects not in the file",
            IsChecked = true,
        };
        _replace = new RadioButton
        {
            Content = "Replace — wipe this store and load the file",
        };

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                DialogChrome.Hint(
                    "Choose how imported tasks and projects combine with your current data."),
                _merge,
                _replace,
                DialogChrome.Hint("Replace removes every project and task before import. A backup is saved first."),
            },
        };

        Content = DialogChrome.Panel(body);
    }

    public string Mode => _replace.IsChecked == true ? "replace" : "merge";
}