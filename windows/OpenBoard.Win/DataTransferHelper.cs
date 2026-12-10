using System.IO;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace OpenBoard_Win;

internal static class DataTransferHelper
{
    public static async Task<string?> PickImportJsonAsync(Microsoft.UI.Xaml.Window window)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, WindowHandle.Get(window));
        var file = await picker.PickSingleFileAsync();
        return file is null ? null : await FileIO.ReadTextAsync(file);
    }

    public static async Task<string?> PickFilePathAsync(Microsoft.UI.Xaml.Window window)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowHandle.Get(window));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    /// <summary>
    /// Set only by the in-app self-test, in-process: export writes here instead of showing the Save dialog.
    /// Not an environment variable, so nothing that launches the app can turn the dialog off.
    /// </summary>
    internal static string? SelfTestExportPath;

    public static async Task<string?> ExportJsonAsync(Microsoft.UI.Xaml.Window window, string json)
    {
        if (SelfTestExportPath is { Length: > 0 } selfTestPath)
        {
            var directory = Path.GetDirectoryName(selfTestPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(selfTestPath, json);
            return selfTestPath;
        }

        var picker = new FileSavePicker();
        picker.SuggestedFileName = "openboard-export";
        picker.FileTypeChoices.Add("JSON", [".json"]);
        InitializeWithWindow.Initialize(picker, WindowHandle.Get(window));
        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return null;
        }

        await FileIO.WriteTextAsync(file, json);
        return file.Path;
    }
}