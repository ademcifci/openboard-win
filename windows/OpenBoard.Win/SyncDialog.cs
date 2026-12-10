using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>Turn sync on, pair PCs, see and unpair them. Polls the status every 2 s while it is open.</summary>
public sealed class SyncDialog : ContentDialog
{
    private readonly string _store;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private SyncStatus _status;
    private bool _polling;
    private string _peerSignature = "\0";
    private HashSet<string>? _devicesAtCode; // set while a code is on screen: a new device means it was used
    private Func<Task>? _confirmed;
    private Control? _confirmOrigin;

    private readonly StackPanel _offPanel = new() { Spacing = 12 };
    private readonly StackPanel _onPanel = new() { Spacing = 12 };
    private readonly TextBox _nameBox = new() { Header = "Name of this PC" };
    private readonly Button _turnOn = new() { Content = "Turn on sync" };
    private readonly TextBlock _thisPc;
    private readonly StackPanel _peers = new() { Spacing = 8 };
    private readonly TextBlock _noPeers;
    private readonly TextBlock _notRunning;
    private readonly Button _showCode = new() { Content = "Show a code" };
    private readonly StackPanel _codePanel = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBox _codeBox = new() { IsReadOnly = true, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono") };
    private readonly Button _copy = new() { Content = "Copy code" };
    private readonly TextBlock _pairedLine = Live();
    private readonly TextBox _enterBox = new() { Header = "Code from the other PC" };
    private readonly Button _pair = new() { Content = "Pair" };
    private readonly TextBlock _enterError = Live();
    private readonly Button _syncNow = new() { Content = "Sync now" };
    private readonly Button _turnOff = new() { Content = "Turn off sync" };
    private readonly TextBlock _message = Live();
    private readonly StackPanel _confirmPanel = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _confirmText = Live();
    private readonly Button _confirmYes = new();
    private readonly Button _confirmNo = new() { Content = "Cancel" };
    private readonly TextBox _relayBox = new() { Header = "Relay server (leave empty for the default)", PlaceholderText = "https://" };
    private readonly CheckBox _localOnly = new() { Content = "Local network only (no relay; your PCs must be on the same network)" };
    private readonly Button _saveNetwork = new() { Content = "Save network settings" };
    private readonly TextBlock _networkMessage = Live();

    public SyncDialog(string storePath, SyncStatus status)
    {
        _store = storePath;
        _status = status;
        Title = "Sync";
        CloseButtonText = "Close";

        _nameBox.Text = status.Name;
        _nameBox.MaxLength = 64;
        var nameField = DialogChrome.EnsureLabeled(_nameBox);
        _turnOn.Click += async (_, _) => await TurnOnAsync();
        _offPanel.Children.Add(DialogChrome.Hint(
            "Sync keeps your projects the same on your PCs. Pair two PCs once with a code; after that a change on one " +
            "shows up on the other by itself. Your data goes straight between your PCs, encrypted. The relay servers " +
            "that help them find each other see network addresses and how much is sent, never your projects or tasks."));
        _offPanel.Children.Add(nameField);
        _offPanel.Children.Add(_turnOn);

        _thisPc = DialogChrome.Hint(string.Empty);
        _noPeers = DialogChrome.Hint("No paired devices yet.");
        _notRunning = DialogChrome.Hint("Sync is on but not running. Restart OpenBoard, or turn sync off and on again.");
        _notRunning.Visibility = Visibility.Collapsed;

        _showCode.Click += async (_, _) => await ShowCodeAsync();
        AutomationProperties.SetName(_codeBox, "Pairing code");
        DialogChrome.StyleField(_codeBox);
        _copy.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(_codeBox.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            _pairedLine.Text = "Code copied.";
        };
        _codePanel.Children.Add(_codeBox);
        _codePanel.Children.Add(_copy);
        _codePanel.Children.Add(DialogChrome.Hint("Valid for 10 minutes. Type it into OpenBoard on the other PC (Settings, Sync, Enter a code)."));

        var enterField = DialogChrome.EnsureLabeled(_enterBox);
        _pair.Click += async (_, _) => await PairAsync();
        _enterBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await PairAsync(); }
        };

        _syncNow.Click += async (_, _) => await SyncNowAsync();
        _turnOff.Click += (_, _) => Ask(
            "This PC forgets its paired devices. Your projects stay.", "Yes, turn off sync", _turnOff, TurnOffAsync);

        _confirmNo.Click += (_, _) => EndConfirm();
        _confirmYes.Click += async (_, _) =>
        {
            var run = _confirmed;
            EndConfirm(restoreFocus: false);
            if (run is not null) await run();
        };
        _confirmPanel.Children.Add(_confirmText);
        _confirmPanel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _confirmYes, _confirmNo },
        });

        _onPanel.Children.Add(_thisPc);
        _onPanel.Children.Add(_notRunning);
        _onPanel.Children.Add(DialogChrome.Section("Paired devices"));
        _onPanel.Children.Add(_noPeers);
        _onPanel.Children.Add(_peers);
        _onPanel.Children.Add(DialogChrome.Section("Pair a device"));
        _onPanel.Children.Add(DialogChrome.Hint("On one PC choose Show a code. On the other, enter it."));
        _onPanel.Children.Add(_showCode);
        _onPanel.Children.Add(_codePanel);
        _onPanel.Children.Add(_pairedLine);
        _onPanel.Children.Add(enterField);
        _onPanel.Children.Add(_pair);
        _onPanel.Children.Add(_enterError);
        _onPanel.Children.Add(_confirmPanel);
        _onPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _syncNow, _turnOff } });

        _relayBox.Text = status.Relay ?? string.Empty;
        _localOnly.IsChecked = status.LocalOnly;
        _saveNetwork.Click += async (_, _) => await SaveNetworkAsync();
        _onPanel.Children.Add(DialogChrome.Section("Network"));
        _onPanel.Children.Add(DialogChrome.EnsureLabeled(_relayBox));
        AutomationProperties.SetFullDescription(_localOnly, SyncText.FirewallHint);
        _onPanel.Children.Add(_localOnly);
        _onPanel.Children.Add(DialogChrome.Hint(SyncText.FirewallHint));
        _onPanel.Children.Add(_saveNetwork);
        _onPanel.Children.Add(_networkMessage);

        Content = DialogChrome.Scroll(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _offPanel,
                _onPanel,
                _message,
                DialogChrome.Hint("If Windows asks to allow OpenBoard on the network, allowing it lets your PCs connect directly."),
            },
        });

        Apply(status);
        _poll.Tick += async (_, _) => await RefreshAsync();
        Opened += (_, _) => _poll.Start();
        Closed += (_, _) => _poll.Stop();
    }

    private static TextBlock Live()
    {
        var text = DialogChrome.Hint(string.Empty);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    internal static async Task<SyncStatus> LoadStatusAsync(string storePath)
    {
        try { return await Task.Run(() => StoreClient.SyncStatus(storePath)); }
        catch { return new SyncStatus(); }
    }

    private async Task RefreshAsync()
    {
        if (_polling) return;
        _polling = true;
        try { Apply(await Task.Run(() => StoreClient.SyncStatus(_store))); }
        catch { /* the next tick tries again */ }
        finally { _polling = false; }
    }

    private void Apply(SyncStatus status)
    {
        _status = status;
        _offPanel.Visibility = status.Enabled ? Visibility.Collapsed : Visibility.Visible;
        _onPanel.Visibility = status.Enabled ? Visibility.Visible : Visibility.Collapsed;
        _notRunning.Visibility = status.Enabled && !status.Running ? Visibility.Visible : Visibility.Collapsed;
        _thisPc.Text = $"This PC: {status.Name}";
        _noPeers.Visibility = status.Peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_devicesAtCode is not null && status.Peers.FirstOrDefault(p => !_devicesAtCode.Contains(p.Device)) is { } paired)
        {
            _devicesAtCode = null; // the code is single use
            _codePanel.Visibility = Visibility.Collapsed;
            _pairedLine.Text = SyncText.PairedWith(paired.Name);
        }

        var now = DateTimeOffset.UtcNow;
        var signature = string.Join('\n', status.Peers.Select(p =>
            $"{p.Device}|{p.Name}|{p.Online}|{SyncText.LastSynced(p.LastSync, now)}|{p.LastError}"));
        if (signature == _peerSignature) return;
        _peerSignature = signature;

        // XamlRoot is null on the first Apply, called from the constructor.
        var focusedDevice = XamlRoot is null ? null : (FocusManager.GetFocusedElement(XamlRoot) as Button)?.Tag as string;
        _peers.Children.Clear();
        foreach (var peer in status.Peers)
        {
            var unpair = new Button { Content = "Unpair", Tag = peer.Device };
            AutomationProperties.SetName(unpair, $"Unpair {peer.Name}");
            // A StackPanel has no automation peer, so the row's state is read with its button.
            AutomationProperties.SetFullDescription(unpair, $"{SyncText.Presence(peer.Online)}, {SyncText.LastSynced(peer.LastSync, now)}");
            unpair.Click += (_, _) => Ask(
                $"Unpair {peer.Name}? Neither PC will sync with the other until you pair them again.",
                "Yes, unpair", unpair, () => UnpairAsync(peer));
            var lines = new StackPanel { Spacing = 2 };
            lines.Children.Add(new TextBlock
            {
                Text = $"{peer.Name} · {SyncText.Presence(peer.Online)}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = DialogChrome.Hint(string.Empty).Foreground,
                TextWrapping = TextWrapping.Wrap,
            });
            lines.Children.Add(DialogChrome.Hint(SyncText.LastSynced(peer.LastSync, now)));
            if (!string.IsNullOrEmpty(peer.LastError)) lines.Children.Add(DialogChrome.Hint(peer.LastError));
            var row = new StackPanel { Spacing = 4, Children = { lines, unpair } };
            _peers.Children.Add(row);
        }

        if (focusedDevice is not null)
        {
            var again = _peers.Children.OfType<StackPanel>().Select(r => r.Children.OfType<Button>().FirstOrDefault())
                .FirstOrDefault(b => b?.Tag as string == focusedDevice);
            again?.Focus(FocusState.Programmatic);
        }
    }

    private void Ask(string question, string verb, Control origin, Func<Task> run)
    {
        _confirmed = run;
        _confirmOrigin = origin;
        _confirmText.Text = question;
        _confirmYes.Content = verb;
        AutomationProperties.SetName(_confirmYes, verb);
        _confirmPanel.Visibility = Visibility.Visible;
        _confirmNo.Focus(FocusState.Programmatic); // the safe answer is the default
    }

    private void EndConfirm(bool restoreFocus = true)
    {
        _confirmed = null;
        _confirmText.Text = string.Empty;
        _confirmPanel.Visibility = Visibility.Collapsed;
        if (restoreFocus) _confirmOrigin?.Focus(FocusState.Programmatic);
    }

    private async Task TurnOnAsync()
    {
        _turnOn.IsEnabled = false;
        try
        {
            var name = SyncText.DeviceName(_nameBox.Text, _status.Name);
            Apply(await Task.Run(() =>
            {
                StoreClient.SyncEnable(_store, name);
                return StoreClient.SyncStart(_store);
            }));
            _message.Text = "Sync is on.";
            _showCode.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            _message.Text = $"Could not turn on sync: {error.Message}";
            await RefreshAsync();
        }
        finally { _turnOn.IsEnabled = true; }
    }

    private async Task TurnOffAsync()
    {
        try
        {
            Apply(await Task.Run(() => StoreClient.SyncDisable(_store)));
            _devicesAtCode = null;
            _codePanel.Visibility = Visibility.Collapsed;
            _pairedLine.Text = string.Empty;
            _enterError.Text = string.Empty;
            _message.Text = "Sync is off. Your projects stay.";
            _nameBox.Text = _status.Name;
            _turnOn.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            _message.Text = $"Could not turn off sync: {error.Message}";
            _turnOff.Focus(FocusState.Programmatic);
        }
    }

    private async Task UnpairAsync(SyncPeer peer)
    {
        try
        {
            Apply(await Task.Run(() => StoreClient.SyncUnpair(_store, peer.Device)));
            _message.Text = $"Unpaired {peer.Name}.";
            _showCode.Focus(FocusState.Programmatic);
        }
        catch (Exception error)
        {
            _message.Text = $"Could not unpair {peer.Name}: {error.Message}";
        }
    }

    /// <summary>Syncing a new device can change a lot, so the store is exported to a backup first. No backup, no pairing.</summary>
    private async Task<string?> BackupFailureAsync()
    {
        try
        {
            await Task.Run(() => Backups.Create(_store));
            return null;
        }
        catch (Exception error)
        {
            return $"Nothing was paired, because the backup before pairing failed: {error.Message}";
        }
    }

    private async Task ShowCodeAsync()
    {
        _showCode.IsEnabled = false;
        try
        {
            _message.Text = string.Empty;
            if (await BackupFailureAsync() is { } failure) { _message.Text = failure; return; }
            var code = await Task.Run(() => StoreClient.SyncPairCode(_store));
            _devicesAtCode = _status.Peers.Select(p => p.Device).ToHashSet();
            _codeBox.Text = code.Code;
            _pairedLine.Text = string.Empty;
            _codePanel.Visibility = Visibility.Visible;
            _copy.Focus(FocusState.Programmatic);
        }
        catch (Exception error) { _message.Text = $"Could not make a code: {error.Message}"; }
        finally { _showCode.IsEnabled = true; }
    }

    private async Task PairAsync()
    {
        var code = _enterBox.Text.Trim();
        _enterError.Text = string.Empty;
        if (code.Length == 0)
        {
            _enterError.Text = "Type the code shown on the other PC first.";
            _enterBox.Focus(FocusState.Programmatic);
            return;
        }

        _pair.IsEnabled = false;
        try
        {
            if (await BackupFailureAsync() is { } failure) { _enterError.Text = failure; return; }
            _enterError.Text = "Pairing...";
            var paired = await Task.Run(() => StoreClient.SyncPair(_store, code));
            _enterBox.Text = string.Empty;
            _enterError.Text = string.Empty;
            _pairedLine.Text = SyncText.PairedWith(paired.Name);
            await RefreshAsync();
        }
        catch (Exception error)
        {
            // Turning sync off ends a pair in progress; its panel is hidden by then, so leave message and focus alone.
            if (!_status.Enabled) { _enterError.Text = string.Empty; return; }
            _enterError.Text = SyncText.ReachError(error.Message, _status.LocalOnly);
            _enterBox.Focus(FocusState.Programmatic);
        }
        finally { _pair.IsEnabled = true; }
    }

    private async Task SaveNetworkAsync()
    {
        _saveNetwork.IsEnabled = false;
        _networkMessage.Text = "Saving...";
        try
        {
            var relay = _relayBox.Text.Trim();
            var local = _localOnly.IsChecked == true;
            Apply(await Task.Run(() => StoreClient.SyncSettings(_store, relay, local)));
            _relayBox.Text = _status.Relay ?? string.Empty;
            _networkMessage.Text = "Network settings saved.";
        }
        catch (Exception error)
        {
            _networkMessage.Text = $"Could not save: {error.Message}";
            _relayBox.Focus(FocusState.Programmatic);
        }
        finally { _saveNetwork.IsEnabled = true; }
    }

    private async Task SyncNowAsync()
    {
        _syncNow.IsEnabled = false;
        _message.Text = "Syncing...";
        try
        {
            var results = await Task.Run(() => StoreClient.SyncNow(_store));
            var failed = results.FirstOrDefault(r => !r.Synced);
            _message.Text = results.Count == 0 ? "There are no paired devices to sync with."
                : failed is null ? "Sync finished."
                : $"Could not sync with {_status.Peers.FirstOrDefault(p => p.Device == failed.Device)?.Name ?? "a device"}: {SyncText.ReachError(failed.Error ?? string.Empty, _status.LocalOnly)}";
            await RefreshAsync();
        }
        catch (Exception error) { _message.Text = $"Sync failed: {error.Message}"; }
        finally { _syncNow.IsEnabled = true; }
    }
}
