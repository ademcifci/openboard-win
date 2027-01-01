using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using QRCoder;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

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
    private readonly StackPanel _confirmPanel = new() { Spacing = 8, MaxWidth = 300 };
    private readonly Flyout _confirmFlyout = new();
    private bool _confirmRestoreFocus = true;
    private readonly TextBlock _confirmText = Live();
    private readonly Button _confirmYes = new();
    private readonly Button _confirmNo = new() { Content = "Cancel" };
    private readonly TextBox _relayBox = new() { Header = "Relay server (leave empty for the default)", PlaceholderText = "https://" };
    private readonly CheckBox _localOnly = new() { Content = "Local network only (no relay; your PCs must be on the same network)" };
    private readonly Button _saveNetwork = new() { Content = "Save network settings" };
    private readonly TextBlock _networkMessage = Live();

    private readonly StackPanel _serverOut = new() { Spacing = 8 };
    private readonly StackPanel _serverIn = new() { Spacing = 8 };
    private readonly TextBox _serverUrl = new() { Header = "Server address", PlaceholderText = "https://" };
    private readonly TextBox _serverSecret = new() { Header = "Setup secret (to claim a new server)" };
    private readonly Button _claim = new() { Content = "Claim server" };
    private readonly TextBox _serverLogin = new() { Header = "Sign-in code (to join a server)" };
    private readonly Button _signIn = new() { Content = "Sign in" };
    private readonly TextBlock _serverState = DialogChrome.Hint(string.Empty);
    private readonly Button _serverShowCode = new() { Content = "Show sign-in code" };
    private readonly TextBox _serverCode = new() { IsReadOnly = true, Visibility = Visibility.Collapsed, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono") };
    private readonly StackPanel _serverProvision = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly Image _serverQr = new() { Width = 200, Height = 200, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly TextBox _serverSetupKey = new() { Header = "Authenticator setup key", IsReadOnly = true, Visibility = Visibility.Collapsed };
    private readonly TextBlock _serverCodeExpiry = DialogChrome.Hint(string.Empty);
    private readonly Button _serverRotate = new() { Content = "Rotate code" };
    private readonly Button _serverForget = new() { Content = "Forget server" };
    private readonly StackPanel _serverDevices = new() { Spacing = 8 };
    private readonly TextBlock _serverMessage = Live();
    private string? _serverUrlShown = "\0";
    private DateTimeOffset? _serverCodeExpires;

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
        Ime.OnKeyDown(_enterBox, async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await PairAsync(); }
        });

        _syncNow.Click += async (_, _) => await SyncNowAsync();
        _turnOff.Click += (_, _) => Ask(
            "This PC forgets its paired devices. Your projects stay.", "Yes, turn off sync", _turnOff, TurnOffAsync);

        // The question pops up next to the button that asked it, so it is in view wherever the dialog is scrolled.
        _confirmText.TextWrapping = TextWrapping.Wrap;
        _confirmFlyout.Content = _confirmPanel;
        _confirmFlyout.Opened += (_, _) => _confirmNo.Focus(FocusState.Programmatic); // the safe answer is the default
        _confirmFlyout.Closed += (_, _) => EndConfirm();
        _confirmNo.Click += (_, _) => _confirmFlyout.Hide();
        _confirmYes.Click += async (_, _) =>
        {
            var run = _confirmed;
            _confirmed = null;
            _confirmRestoreFocus = false; // the command moves focus itself
            _confirmFlyout.Hide();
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

        _onPanel.Children.Add(DialogChrome.Section("Server"));
        AutomationProperties.SetName(_serverCode, "Server sign-in code");
        DialogChrome.StyleField(_serverCode);
        _claim.Click += async (_, _) => await ServerSignInAsync(claim: true);
        _signIn.Click += async (_, _) => await ServerSignInAsync(claim: false);
        _serverShowCode.Click += async (_, _) => await ServerCodeAsync(rotate: false);
        _serverRotate.Click += (_, _) => Ask(
            "Rotate the server code? Authenticator apps using the old setup key will need the new one.",
            "Yes, rotate code", _serverRotate, () => ServerCodeAsync(rotate: true));
        _serverForget.Click += (_, _) => Ask(
            "This PC signs out of the server. The server keeps its data.", "Yes, forget server", _serverForget, ServerForgetAsync);
        _serverOut.Children.Add(DialogChrome.EnsureLabeled(_serverUrl));
        _serverOut.Children.Add(DialogChrome.EnsureLabeled(_serverSecret));
        _serverOut.Children.Add(_claim);
        _serverOut.Children.Add(DialogChrome.EnsureLabeled(_serverLogin));
        _serverOut.Children.Add(_signIn);
        _serverIn.Children.Add(_serverState);
        _serverIn.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _serverShowCode, _serverRotate } });
        _serverIn.Children.Add(_serverCode);
        _serverIn.Children.Add(_serverCodeExpiry);
        AutomationProperties.SetName(_serverQr, "Authenticator setup QR code");
        _serverProvision.Children.Add(DialogChrome.Hint("Scan with an authenticator app, or enter the setup key below."));
        _serverProvision.Children.Add(_serverQr);
        _serverProvision.Children.Add(DialogChrome.EnsureLabeled(_serverSetupKey));
        _serverIn.Children.Add(_serverProvision);
        _serverIn.Children.Add(DialogChrome.Section("Devices on the server"));
        _serverIn.Children.Add(_serverDevices);
        _serverIn.Children.Add(_serverForget);
        _onPanel.Children.Add(_serverOut);
        _onPanel.Children.Add(_serverIn);
        _onPanel.Children.Add(_serverMessage);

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
        _poll.Tick += async (_, _) => { UpdateServerCodeExpiry(); await RefreshAsync(); };
        Opened += (_, _) => _poll.Start();
        Closed += (_, _) => _poll.Stop();
    }

    private static TextBlock Live()
        => DialogChrome.LiveHint();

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

        ApplyServer(status.Server);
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

    private void ApplyServer(SyncServerState? server)
    {
        _serverOut.Visibility = server is null ? Visibility.Visible : Visibility.Collapsed;
        _serverIn.Visibility = server is null ? Visibility.Collapsed : Visibility.Visible;
        if (server is null) { _serverUrlShown = null; return; }
        var seen = server.LastSync is { } t ? DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime().ToString("g") : "not yet";
        _serverState.Text = $"{server.Url}: {SyncText.Presence(server.Online)}. Last sync: {seen}." +
            (string.IsNullOrEmpty(server.LastError) ? string.Empty : $" Last error: {server.LastError}");
        if (_serverUrlShown == server.Url) return;
        _serverUrlShown = server.Url;
        _ = LoadServerDevicesAsync(() => StoreClient.SyncServerDevices(_store));
    }

    private async Task LoadServerDevicesAsync(Func<SyncServerDevices> load)
    {
        try
        {
            var list = await Task.Run(load);
            _serverDevices.Children.Clear();
            foreach (var d in list.Devices)
            {
                var remove = new Button { Content = "Remove" };
                AutomationProperties.SetName(remove, $"Remove {d.Name}");
                remove.Click += (_, _) => Ask($"Remove {d.Name} from the server? It will have to sign in again.", "Yes, remove", remove,
                    () => LoadServerDevicesAsync(() => StoreClient.SyncServerRemove(_store, d.Device)));
                var seen = DateTimeOffset.FromUnixTimeSeconds(d.LastSeen).ToLocalTime().ToString("g");
                _serverDevices.Children.Add(new StackPanel
                {
                    Spacing = 4,
                    Children = { DialogChrome.Hint($"{d.Name}, last seen {seen}"), remove },
                });
            }
        }
        catch (Exception error) { _serverMessage.Text = $"Could not load the server's devices: {error.Message}"; }
    }

    private async Task ServerSignInAsync(bool claim)
    {
        var url = _serverUrl.Text.Trim();
        var secret = (claim ? _serverSecret : _serverLogin).Text.Trim();
        if (url.Length == 0 || secret.Length == 0)
        {
            _serverMessage.Text = claim ? "Type the server address and the setup secret first." : "Type the server address and the sign-in code first.";
            (url.Length == 0 ? _serverUrl : claim ? _serverSecret : _serverLogin).Focus(FocusState.Programmatic);
            return;
        }
        _claim.IsEnabled = _signIn.IsEnabled = false;
        _serverMessage.Text = claim ? "Claiming..." : "Signing in...";
        try
        {
            if (await BackupFailureAsync("connect") is { } failure) { _serverMessage.Text = failure; return; }
            await Task.Run(() => claim ? (object)StoreClient.SyncServerClaim(_store, url, secret) : StoreClient.SyncServerLogin(_store, url, secret));
            _serverSecret.Text = _serverLogin.Text = string.Empty;
            _serverMessage.Text = claim ? "Server claimed. This PC is signed in." : "Signed in.";
            await RefreshAsync();
            _serverShowCode.Focus(FocusState.Programmatic);
        }
        catch (Exception error) { _serverMessage.Text = $"Could not sign in: {error.Message}"; }
        finally { _claim.IsEnabled = _signIn.IsEnabled = true; }
    }

    private async Task ServerCodeAsync(bool rotate)
    {
        _serverShowCode.IsEnabled = _serverRotate.IsEnabled = false;
        _serverCode.Visibility = Visibility.Collapsed;
        _serverCodeExpires = null;
        _serverCodeExpiry.Text = string.Empty;
        _serverProvision.Visibility = Visibility.Collapsed;
        _serverQr.Source = null;
        _serverSetupKey.Text = string.Empty;
        try
        {
            var code = await Task.Run(() => rotate ? StoreClient.SyncServerRotate(_store) : StoreClient.SyncServerCode(_store));
            _serverCode.Text = code.Code;
            _serverCode.Visibility = Visibility.Visible;
            _serverCodeExpires = DateTimeOffset.UtcNow.AddSeconds(code.SecondsLeft);
            UpdateServerCodeExpiry();
            var uri = new Uri(code.Otpauth);
            _serverSetupKey.Text = uri.Query.TrimStart('?').Split('&')
                .Select(part => part.Split('=', 2))
                .Where(part => part.Length == 2 && part[0] == "secret")
                .Select(part => Uri.UnescapeDataString(part[1])).FirstOrDefault() ?? string.Empty;
            _serverSetupKey.Visibility = Visibility.Visible;
            var png = await Task.Run(() => PngByteQRCodeHelper.GetQRCode(code.Otpauth, QRCodeGenerator.ECCLevel.Q, 5));
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            _serverQr.Source = bitmap;
            _serverQr.Visibility = Visibility.Visible;
            _serverProvision.Visibility = Visibility.Visible;
            _serverMessage.Text = rotate ? "Code rotated. The old code no longer works." : "Sign-in code shown.";
            _serverCode.Focus(FocusState.Programmatic);
        }
        catch (Exception error) { _serverMessage.Text = $"Could not get the sign-in code: {error.Message}"; }
        finally { _serverShowCode.IsEnabled = _serverRotate.IsEnabled = true; }
    }

    private void UpdateServerCodeExpiry()
    {
        if (_serverCodeExpires is not { } expires) return;
        _serverCodeExpiry.Text = SyncText.ServerCodeExpiry(expires, DateTimeOffset.UtcNow);
    }

    private async Task ServerForgetAsync()
    {
        try
        {
            Apply(await Task.Run(() => StoreClient.SyncServerForget(_store)));
            _serverCode.Visibility = Visibility.Collapsed;
            _serverCode.Text = string.Empty;
            _serverCodeExpires = null;
            _serverCodeExpiry.Text = string.Empty;
            _serverProvision.Visibility = Visibility.Collapsed;
            _serverQr.Source = null;
            _serverQr.Visibility = Visibility.Collapsed;
            _serverSetupKey.Text = string.Empty;
            _serverSetupKey.Visibility = Visibility.Collapsed;
            _serverMessage.Text = "Server forgotten.";
            _serverUrl.Focus(FocusState.Programmatic);
        }
        catch (Exception error) { _serverMessage.Text = $"Could not forget the server: {error.Message}"; }
    }

    private void Ask(string question, string verb, Control origin, Func<Task> run)
    {
        _confirmed = run;
        _confirmOrigin = origin;
        _confirmText.Text = question;
        _confirmYes.Content = verb;
        AutomationProperties.SetName(_confirmYes, verb);
        _confirmRestoreFocus = true;
        _confirmFlyout.ShowAt(origin);
    }

    private void EndConfirm()
    {
        _confirmed = null;
        _confirmText.Text = string.Empty;
        if (_confirmRestoreFocus) _confirmOrigin?.Focus(FocusState.Programmatic);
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
    private async Task<string?> BackupFailureAsync(string action = "pair")
    {
        try
        {
            await Task.Run(() => Backups.Create(_store));
            return null;
        }
        catch (Exception error)
        {
            return $"Could not {action} because the backup failed: {error.Message}";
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
