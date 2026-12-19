using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>Connectors in the shell: the Connectors dialog, Run all, and what the Mac app does when one needs a look: a notice,
/// and a connector's question over the window when nothing else is open (put off until it changes or the app restarts).</summary>
public sealed partial class MainWindow
{
    private readonly DispatcherTimer _connectorTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly HashSet<string> _putOffQuestions = [];
    private ulong _connectorGeneration = ulong.MaxValue;
    private string _attentionSeen = string.Empty;
    private bool _connectorNoticeShown;
    private bool _connectorBusy;

    public async Task ShowConnectorsAsync()
    {
        if (string.IsNullOrEmpty(_storePath)) _storePath = StoreClient.DefaultStorePath();
        await ShellDialogs.ShowAsync(new ConnectorsDialog(_storePath) { XamlRoot = Content.XamlRoot });
    }

    /// <summary>Runs every connector that is on and ready, now.</summary>
    public async Task RunAllConnectorsAsync()
    {
        var path = _storePath;
        try
        {
            await Task.Run(() =>
            {
                foreach (var connector in StoreClient.Connectors(path).Where(OpenBoard.Shell.ConnectorText.CanRunAll))
                    StoreClient.ConnectorRunNow(path, connector.Id);
            });
            ShowShellNotice("Connectors", "Running the connectors that are on.");
        }
        catch (Exception error)
        {
            ShowShellError("Connectors could not run", error.Message);
        }
    }

    private void StartConnectorWatch()
    {
        _connectorTimer.Tick += async (_, _) => await WatchConnectorsAsync();
        _connectorTimer.Start();
    }

    private static string QuestionKey(ConnectorInfo connector) =>
        string.Join('\n', connector.Id, connector.Question?.Title, connector.Question?.Message);

    private async Task WatchConnectorsAsync()
    {
        if (_connectorBusy || string.IsNullOrEmpty(_storePath)) return;
        _connectorBusy = true;
        try
        {
            var path = _storePath;
            var seen = _connectorGeneration;
            var (generation, list) = await Task.Run(() =>
            {
                var g = StoreClient.ConnectorsGeneration(path);
                return g == seen ? (g, null) : (g, StoreClient.Connectors(path));
            });
            if (list is null) return;
            _connectorGeneration = generation;

            // A failed run or a missing setting; a pending question is offered below instead.
            var needing = list.Where(c => c.Attention.Length > 0 && (c.Question is null || c.Attention != c.Question.Title)).ToList();
            var signature = string.Join('\n', needing.Select(c => $"{c.Id}|{c.Attention}"));
            if (signature != _attentionSeen)
            {
                _attentionSeen = signature;
                if (needing.Count > 0)
                {
                    var more = needing.Count > 1 ? $" (and {needing.Count - 1} more)" : string.Empty;
                    ShowShellError("A connector needs a look", $"{needing[0].Name}: {needing[0].Attention}{more}. See Settings › Connectors.");
                    _connectorNoticeShown = true;
                }
                else if (_connectorNoticeShown)
                {
                    ShellNotice.IsOpen = false;
                    _connectorNoticeShown = false;
                }
            }

            if (!ShellDialogs.IsDialogOpen
                && list.FirstOrDefault(c => c.Question is not null && !c.Running && !_putOffQuestions.Contains(QuestionKey(c))) is { } asking)
            {
                await AskConnectorAsync(asking);
            }
        }
        catch
        {
            // The next tick tries again; a store that will not open is reported elsewhere.
        }
        finally
        {
            _connectorBusy = false;
        }
    }

    private async Task AskConnectorAsync(ConnectorInfo connector)
    {
        var question = connector.Question!;
        string? chosen = null;
        var dialog = new ContentDialog { Title = question.Title, CloseButtonText = "Decide later", XamlRoot = Content.XamlRoot };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var choice in question.Choices)
        {
            var button = new Button { Content = choice.Label };
            button.Click += (_, _) => { chosen = choice.Action; dialog.Hide(); };
            buttons.Children.Add(button);
        }

        dialog.Content = new StackPanel
        {
            Spacing = 12,
            Children = { DialogChrome.Hint($"{connector.Name}: {question.Message}".Trim()), buttons },
        };
        await ShellDialogs.ShowAsync(dialog);
        if (chosen is null)
        {
            _putOffQuestions.Add(QuestionKey(connector));
            return;
        }

        try
        {
            var path = _storePath;
            var action = chosen;
            var answer = await Task.Run(() => StoreClient.ConnectorRunAction(path, connector.Id, action, null));
            if (!answer.Ok) ShowShellError(connector.Name, answer.Message);
        }
        catch (Exception error)
        {
            ShowShellError(connector.Name, error.Message);
        }
    }
}
