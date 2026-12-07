using OpenBoard.Shell;

namespace OpenBoard_Win;

public sealed partial class BoardPage
{
    private bool _chromeAttached;
    private int _loadSerial;
    private bool _capturePrepApplied;

    internal bool HasLoadedBoard => _board is not null;

    private static bool CapturePrepEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("OPENBOARD_CAPTURE_PREP"),
            "1",
            StringComparison.Ordinal);

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _args = e.Parameter as ProjectNavigationArgs;
        RequestBoardLoad(selectInitialTask: !string.IsNullOrEmpty(_args?.SelectedTaskId));
    }

    private void RequestBoardLoad(bool selectInitialTask)
    {
        if (_args is null)
        {
            return;
        }

        var serial = Interlocked.Increment(ref _loadSerial);
        _ = RunBoardLoadAsync(serial, selectInitialTask);
    }

    private async Task RunBoardLoadAsync(int serial, bool selectInitialTask)
    {
        if (!_chromeAttached)
        {
            await Task.Delay(1);
        }

        if (serial != _loadSerial || _args is null)
        {
            return;
        }

        await LoadBoardAndContextAsync(selectInitialTask);
    }
}