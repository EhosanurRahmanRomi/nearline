using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow : Window
{
    private static readonly Brush ReadyBackground = BrushFrom("#DCF4EA");
    private static readonly Brush ReadyColor = BrushFrom("#17644F");
    private static readonly Brush IdleBackground = BrushFrom("#E7EDF4");
    private static readonly Brush IdleColor = BrushFrom("#45566C");
    private static readonly Brush IdleDrop = BrushFrom("#F0F6F7");
    private static readonly Brush ActiveDrop = BrushFrom("#EDF9F3");
    private static readonly Brush HoverDrop = BrushFrom("#D9F5E8");
    private static readonly Brush IdleOutline = BrushFrom("#ABBCBF");
    private static readonly Brush ActiveOutline = BrushFrom("#54A78D");
    private static readonly string AppFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nearline");
    private static readonly string PreferencesPath = Path.Combine(AppFolder, "receive-folder.txt");
    private readonly ObservableCollection<TransferRow> _activity = [];
    private readonly ObservableCollection<IncomingText> _messages = [];
    private readonly Dictionary<Guid, TransferRow> _receiving = [];
    private readonly List<Task> _outgoing = [];
    private readonly SemaphoreSlim _outboundSlots = new(3);
    private readonly DispatcherTimer _refresh;
    private static readonly string DeviceNamePath = Path.Combine(AppFolder, "device-name.txt");
    private string _deviceName = LoadDeviceName();
    private string? _lastManualAddress;
    private X509Certificate2? _identity;
    private LanSession? _session;
    private CancellationTokenSource? _outbound;
    private Task? _transition;
    private Peer[] _visiblePeers = [];
    private string? _chosenFingerprint;
    private string _folder;
    private bool _syncingPeers;
    private bool _connecting;
    private bool _closing;
    private bool _closedReady;
    private int _unread;
    private bool _sendingText;
    private CancellationTokenSource? _speedStop;
    private Task? _speedTask;
    private string? _testingPeer;

    public MainWindow()
    {
        InitializeComponent();
        UpdateDriverHelp();
        MainScroll.SizeChanged += (_, _) => RemoteFiles.Height = Math.Clamp(MainScroll.ActualHeight - 415, 148, 720);
        _folder = LoadFolder();
        LocalName.Text = _deviceName;
        LocalName.ToolTip = _deviceName;
        DeviceNameEntry.Text = _deviceName;
        ActivityList.ItemsSource = _activity;
        MessageList.ItemsSource = _messages;
        UpdateFolderLabels();
        UpdateAddress();
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _refresh.Tick += (_, _) =>
        {
            RefreshPeers();
            TickExtreme();
            TickExplorer();
            foreach (var row in _activity) row.Tick();
        };
        _refresh.Start();
        Closing += Window_Closing;
        Loaded += async (_, _) => await RefreshDrivesAsync();
    }

    private async void Ready_Click(object sender, RoutedEventArgs e)
    {
        if (_transition is not null || _driveOperation) return;
        SetNotice(null);
        ReadyButton.IsEnabled = false;
        _transition = _session is null ? StartReadyAsync() : StopReadyAsync();
        try { await _transition; }
        finally
        {
            _transition = null;
            if (!_closing) ReadyButton.IsEnabled = true;
            EnableDriveControls();
        }
    }

    private async Task StartReadyAsync(ExtremeLink? direct = null)
    {
        ReadyLabel.Text = "Starting…";
        var folder = _folder;
        try
        {
            _identity ??= await Task.Run(() => DeviceIdentity.LoadOrCreate(AppFolder));
            var identity = _identity;
            var session = await Task.Run(() =>
            {
                VerifyFolder(folder);
                return new LanSession(_deviceName, folder, identity, direct: direct);
            });
            session.Receiving += file => Post(() => AddIncoming(file));
            session.ReceiveProgress += (file, count) => Post(() =>
            {
                if (_receiving.TryGetValue(file.Id, out var row)) row.Advance(count);
            });
            session.ReceiveFinished += (file, saved, error) => Post(() => CompleteIncoming(file, saved, error));
            session.TextReceived += message => Post(() => { if (_session == session) AddMessage(message); });
            HookDriveSharing(session);
            HookWritableSharing(session);
            session.SetReceiveFolder(_folder);
            _outbound = new CancellationTokenSource();
            _session = session;
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            SetNotice("Nearline’s network port is already in use. Close the other copy of Nearline and try again.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or SocketException)
        {
            SetNotice($"Could not go Ready. {error.Message}");
        }
        SetReadyUi();
    }

    private async Task StopReadyAsync()
    {
        var session = _session;
        if (session is null)
        {
            await ReleaseExtremeAsync();
            return;
        }
        EndDriveSharing();
        ClearEditInvitation()?.Decline();
        StopOfferingEdits();
        await CloseEditableDriveAsync();
        _session = null;
        _chosenFingerprint = null;
        SetReadyUi();
        var outbound = _outbound!;
        outbound.Cancel();
        try
        {
            if (_speedTask is not null) await _speedTask;
            await Task.WhenAll(session.DisposeAsync().AsTask(), Task.WhenAll(_outgoing), _mountTask);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException)
        {
            SetNotice($"Nearline stopped listening. {error.Message}");
        }
        finally
        {
            _outgoing.Clear();
            _outbound = null;
            outbound.Dispose();
            await ReleaseExtremeAsync();
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_driveOperation || _connectingEditable)
        {
            e.Cancel = true;
            ShowDriveMessage("Finish the current drive operation before closing Nearline.", true);
            return;
        }
        if (_closedReady) return;
        if (_session is null && _transition is null && _wifi is null)
        {
            _refresh.Stop();
            _identity?.Dispose();
            return;
        }
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _setupStop?.Cancel();
        _refresh.Stop();
        if (_transition is not null) await _transition;
        await StopReadyAsync();
        _identity?.Dispose();
        _closedReady = true;
        Close();
    }

    private void SetReadyUi()
    {
        var ready = _session is not null;
        ReadyLabel.Text = ready ? "Go offline" : "Find nearby PCs";
        AutomationProperties.SetName(ReadyButton, ready ? "Go offline" : "Find nearby PCs");
        StatusText.Text = _session?.DirectAddress is not null ? "Extreme" : ready ? "Ready" : "Offline";
        StatusText.Foreground = ready ? ReadyColor : IdleColor;
        StatusDot.Fill = ready ? ReadyColor : IdleColor;
        StatusPill.Background = ready ? ReadyBackground : IdleBackground;
        ConnectButton.IsEnabled = ready && !_connecting && _session?.DirectAddress is null;
        ConnectButton.Visibility = _session?.DirectAddress is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateAddress();
        RefreshPeers();
    }

    private void RefreshPeers()
    {
        var peers = _session?.Peers() ?? [];
        if (_visiblePeers.Length != peers.Length ||
            _visiblePeers.Zip(peers).Any(pair => pair.First.Fingerprint != pair.Second.Fingerprint ||
                pair.First.Port != pair.Second.Port || pair.First.Name != pair.Second.Name || !pair.First.Address.Equals(pair.Second.Address)))
        {
            _visiblePeers = peers;
            _syncingPeers = true;
            PeerList.ItemsSource = peers;
            TextPeerList.ItemsSource = peers;
            SharePeerPicker.ItemsSource = peers;
            _syncingPeers = false;
        }
        ApplyDestination();
    }

    private void ApplyDestination()
    {
        var selected = _visiblePeers.FirstOrDefault(peer => peer.Fingerprint == _chosenFingerprint);
        if (selected is null && _visiblePeers.Length == 1) selected = _visiblePeers[0];
        _syncingPeers = true;
        PeerList.SelectedItem = selected;
        TextPeerList.SelectedItem = selected;
        SharePeerPicker.SelectedItem = selected;
        _syncingPeers = false;
        DeviceCount.Text = $"{_visiblePeers.Length} ready";
        PeerList.Visibility = _visiblePeers.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyDevices.Visibility = _visiblePeers.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HotspotShortcut.Visibility = _session is null ? Visibility.Visible : Visibility.Collapsed;
        EmptyDeviceText.Text = _session?.DirectAddress is not null ? "Pair in Extreme mode." :
            _session is null ? "Connect both laptops to the same Wi-Fi." : "Open Nearline on the other PC and click Find nearby PCs.";

        ChooseFilesButton.IsEnabled = selected is not null;
        DropHint.Text = _session is null ? "Click Find nearby PCs on both laptops." :
            _session.DirectAddress is not null && _visiblePeers.Length == 0 ? "Open Extreme mode to finish pairing." :
            _visiblePeers.Length == 0 ? "Waiting for another PC to go Ready." :
            selected is null ? "Select a destination from Devices." : "Items send as soon as you drop them.";
        TargetName.Text = selected?.Name ?? (_visiblePeers.Length == 0 ? "No device selected" : "Choose a ready device");
        TargetName.ToolTip = selected?.Address.ToString();
        UpdateDriveAddress(selected);
        UpdateSharePanel(selected);
        var link = selected is null || _wifi?.Hosting == true ? null : _session?.LinkTo(selected);
        LinkSummary.Visibility = link?.BitsPerSecond > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (link is { BitsPerSecond: > 0 })
            LinkSummary.Text = $"{link.Type} link   ·   {link.BitsPerSecond / 1_000_000d:0.#} Mbps";
        UpdateSpeedTest(selected);
        TextPeerList.IsEnabled = _visiblePeers.Length > 0;
        TextSendHint.Text = selected is null ? DropHint.Text : $"Sending to {selected.Name}";
        UpdateTextButton();
        if (!_dragging)
        {
            DropTarget.Background = selected is null ? IdleDrop : ActiveDrop;
            DropOutline.Stroke = selected is null ? IdleOutline : ActiveOutline;
        }
    }

    private void PeerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPeers || sender is not Selector { SelectedItem: Peer peer }) return;
        _chosenFingerprint = peer.Fingerprint;
        ApplyDestination();
    }

    private void UpdateSpeedTest(Peer? selected)
    {
        if (_speedStop is not null)
        {
            if (selected?.Fingerprint != _testingPeer) _speedStop.Cancel();
            return;
        }
        SpeedButton.Content = "Test speed";
        SpeedButton.IsEnabled = selected is not null && !_activity.Any(row => !row.Finished);
        var result = selected is null ? null : _session?.LastSpeedTest(selected);
        SpeedSummary.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
        if (result is null) return;
        var best = result.Best;
        SpeedSummary.Text = $"{best.MegabytesPerSecond:0.00} MB/s upload  ·  {StreamLabel(best.Streams)}";
        SpeedSummary.ToolTip = string.Join(Environment.NewLine, result.Samples.Select(sample =>
            $"{StreamLabel(sample.Streams)}   {sample.MegabytesPerSecond:0.00} MB/s"));
    }

    private static string StreamLabel(int count) => count == 1 ? "1 stream" : $"{count} streams";

    private async void SpeedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_speedStop is not null)
        {
            _speedStop.Cancel();
            return;
        }
        if (_session is not { } session || _outbound is null || PeerList.SelectedItem is not Peer peer) return;
        SetNotice(null);
        _speedStop = CancellationTokenSource.CreateLinkedTokenSource(_outbound.Token);
        _testingPeer = peer.Fingerprint;
        SpeedButton.Content = "Cancel test";
        SpeedSummary.Visibility = Visibility.Visible;
        SpeedSummary.Text = "Connecting…";
        SpeedSummary.ToolTip = null;
        _speedTask = RunSpeedTestAsync(session, peer, _speedStop.Token);
        try { await _speedTask; }
        finally
        {
            _speedStop.Dispose();
            _speedStop = null;
            _speedTask = null;
            _testingPeer = null;
            UpdateSpeedTest(PeerList.SelectedItem as Peer);
        }
    }

    private async Task RunSpeedTestAsync(LanSession session, Peer peer, CancellationToken token)
    {
        try
        {
            await Task.Run(() => session.TestSpeedAsync(peer, count => Post(() =>
            {
                if (_speedStop?.Token == token && !token.IsCancellationRequested)
                    SpeedSummary.Text = $"Testing upload with {StreamLabel(count)}…";
            }), token), token);
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested) SetNotice("The speed test timed out. Check that both PCs are Ready.");
        }
        catch (Exception error) when (error is IOException or SocketException or AuthenticationException or System.Text.Json.JsonException)
        {
            if (!token.IsCancellationRequested) SetNotice($"Speed test stopped. {error.Message}");
        }
    }

    private void TextPeerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPeers || TextPeerList.SelectedItem is not Peer peer) return;
        _chosenFingerprint = peer.Fingerprint;
        ApplyDestination();
    }

    private void TextComposer_Changed(object sender, TextChangedEventArgs e) => UpdateTextButton();

    private void UpdateTextButton()
    {
        if (SendTextButton is not null)
            SendTextButton.IsEnabled = !_sendingText && _session is not null && TextPeerList.SelectedItem is Peer &&
                !string.IsNullOrWhiteSpace(TextComposer.Text);
    }

    private async void SendText_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session || _outbound is not { } outbound || TextPeerList.SelectedItem is not Peer peer) return;
        var text = TextComposer.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (Encoding.UTF8.GetByteCount(text) > LanSession.TextLimit)
        {
            SetNotice("Share up to 32 KB of text at a time.");
            return;
        }

        _sendingText = true;
        UpdateTextButton();
        SetNotice(null);
        try
        {
            var task = session.SendTextAsync(peer, text, outbound.Token);
            _outgoing.Add(task.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
            await task;
            if (TextComposer.Text == text) TextComposer.Clear();
            SetNotice($"Text sent to {peer.Name}.");
        }
        catch (Exception error) when (error is SocketException or AuthenticationException or IOException or OperationCanceledException or
            System.Text.Json.JsonException or EncoderFallbackException)
        {
            SetNotice(error is OperationCanceledException ? "The text transfer stopped or timed out." : $"Could not send the text. {error.Message}");
        }
        finally
        {
            _sendingText = false;
            UpdateTextButton();
        }
    }

    private void AddMessage(IncomingText message)
    {
        _messages.Insert(0, message);
        if (_messages.Count > 24) _messages.RemoveAt(_messages.Count - 1);
        EmptyMessages.Visibility = Visibility.Collapsed;
        if (TextPage.Visibility == Visibility.Visible) return;
        TextNavLabel.Text = $"Share text ({++_unread})";
    }

    private void CopyMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: IncomingText message }) return;
        try
        {
            Clipboard.SetText(message.Text);
            SetNotice("Text copied.");
        }
        catch (System.Runtime.InteropServices.ExternalException) { SetNotice("The clipboard is busy. Try again."); }
    }

    private bool _dragging;

    private void DropTarget_DragOver(object sender, DragEventArgs e)
    {
        var allowed = _session is not null && PeerList.SelectedItem is Peer && e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.AllowedEffects.HasFlag(DragDropEffects.Copy);
        _dragging = allowed;
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        if (allowed)
        {
            DropTarget.Background = HoverDrop;
            DropOutline.Stroke = ActiveOutline;
            DropTitle.Text = "Release to send";
        }
        else ResetDrop();
        e.Handled = true;
    }

    private void DropTarget_DragLeave(object sender, DragEventArgs e) => ResetDrop();

    private void DropTarget_Drop(object sender, DragEventArgs e)
    {
        ResetDrop();
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && PeerList.SelectedItem is Peer peer)
        {
            QueueFiles(files, peer);
            e.Effects = DragDropEffects.Copy;
        }
        e.Handled = true;
    }

    private void ResetDrop()
    {
        _dragging = false;
        DropTitle.Text = "Drop files or folders";
        ApplyDestination();
    }

    private void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        if (PeerList.SelectedItem is not Peer peer) return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = $"Send files to {peer.Name}", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true && _session?.Peers().FirstOrDefault(item => item.Fingerprint == peer.Fingerprint) is { } online)
            QueueFiles(dialog.FileNames, online);
        else if (dialog.FileNames.Length > 0) SetNotice("The destination went offline. Make it Ready and choose the files again.");
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (PeerList.SelectedItem is not Peer peer) return;
        var dialog = new OpenFolderDialog { Multiselect = true, Title = $"Send folders to {peer.Name}" };
        if (dialog.ShowDialog(this) != true) return;
        if (_session?.Peers().FirstOrDefault(item => item.Fingerprint == peer.Fingerprint) is { } online)
            QueueFiles(dialog.FolderNames, online);
        else SetNotice("The destination went offline. Make it Ready and choose the folder again.");
    }

    private void QueueFiles(string[] paths, Peer peer)
    {
        if (_session is not { } session || _outbound is not { } outbound) return;
        SetNotice(null);
        _outgoing.RemoveAll(task => task.IsCompleted);
        var skipped = 0;
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var directory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(path));
                    var folderRow = new TransferRow(directory.Name, peer.Name, 0, false, (Geometry)FindResource("FolderIcon"));
                    AddRow(folderRow);
                    _outgoing.Add(SendOneAsync(session, peer, directory.FullName, folderRow, outbound.Token, true));
                    continue;
                }
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    skipped++;
                    continue;
                }
                var row = new TransferRow(file.Name, peer.Name, file.Length, false, (Geometry)FindResource("UploadIcon"));
                AddRow(row);
                _outgoing.Add(SendOneAsync(session, peer, file.FullName, row, outbound.Token));
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { skipped++; }
        }
        if (skipped > 0) SetNotice("Some items were unavailable. Check their location and read permissions.");
    }

    private async Task SendOneAsync(LanSession session, Peer peer, string path, TransferRow row, CancellationToken token, bool folder = false)
    {
        var entered = false;
        try
        {
            await _outboundSlots.WaitAsync(token);
            entered = true;
            FolderPlan? plan = null;
            if (folder)
            {
                row.PrepareFolder();
                plan = await Task.Run(() => FolderPlan.Create(path, token), token);
                row.SetFolderSize(plan.Size);
            }
            row.Advance(0);
            void Report(long count) => Post(() => row.Advance(count));
            var receipt = await Task.Run(() => plan is null ? session.SendAsync(peer, path, Report, token) :
                session.SendFolderAsync(peer, plan, Report, token), token);
            row.Complete(true, receipt.SavedAs == row.Name ? null : $"Saved as {receipt.SavedAs}");
        }
        catch (OperationCanceledException)
        {
            row.Complete(false, token.IsCancellationRequested ? "Stopped when Ready was turned off." :
                "Connection timed out. Check that both PCs are Ready and the firewall allows Nearline.");
        }
        catch (SocketException)
        {
            row.Complete(false, "Could not reach the other PC. Check Ready and the Windows firewall.");
        }
        catch (AuthenticationException)
        {
            row.Complete(false, "Could not verify the destination. Wait for it to reappear and drop the file again.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            row.Complete(false, error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted } ?
                "The receiving PC closed the connection. Check its Transfer activity for the reason before retrying." : error.Message);
        }
        finally
        {
            if (entered) _outboundSlots.Release();
            UpdateActivity();
        }
    }

    private void AddIncoming(IncomingFile file)
    {
        var row = new TransferRow(file.Name, file.From, file.Size, true, (Geometry)FindResource(file.IsFolder ? "FolderIcon" : "ReceiveIcon"));
        row.Advance(0);
        _receiving[file.Id] = row;
        AddRow(row);
    }

    private void CompleteIncoming(IncomingFile file, string? saved, string? error)
    {
        if (!_receiving.Remove(file.Id, out var row)) return;
        var parent = saved is null ? null : Path.GetDirectoryName(saved);
        if (parent is not null && Path.GetFileName(parent).StartsWith(".nearline-", StringComparison.OrdinalIgnoreCase))
        {
            row.Complete(true, $"Saved in {parent}");
            SetNotice($"Received all of “{file.Name}”. Windows blocked the final move. Your complete copy is at {saved}");
            UpdateActivity();
            return;
        }
        row.Complete(saved is not null, saved is null ? error :
            Path.GetFileName(saved) == file.Name ? null : $"Saved as {Path.GetFileName(saved)}");
        UpdateActivity();
    }

    private void AddRow(TransferRow row)
    {
        _speedStop?.Cancel();
        _activity.Insert(0, row);
        TransferDock.DataContext = row;
        TransferDock.Visibility = Visibility.Visible;
        UpdateActivity();
    }

    private void UpdateActivity()
    {
        for (var index = _activity.Count - 1; index >= 70; index--)
        {
            if (_activity[index].Finished) _activity.RemoveAt(index);
        }
        EmptyActivity.Visibility = _activity.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = _activity.Any(row => row.Finished) ? Visibility.Visible : Visibility.Collapsed;
        UpdateDock();
        UpdateSpeedTest(PeerList.SelectedItem as Peer);
    }

    private void ClearFinished_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _activity.Where(row => row.Finished).ToArray()) _activity.Remove(row);
        UpdateActivity();
    }

    private void TransfersNav_Click(object sender, RoutedEventArgs e)
    {
        ExtremePage.Visibility = Visibility.Collapsed;
        DrivesPage.Visibility = Visibility.Collapsed;
        MainScroll.ScrollToTop();
        Heading.Text = "File transfers";
        Subheading.Text = "Send and receive files over your local network.";
        TransfersPage.Visibility = Visibility.Visible;
        SettingsPage.Visibility = Visibility.Collapsed;
        TextPage.Visibility = Visibility.Collapsed;
    }

    private void TextNav_Click(object sender, RoutedEventArgs e)
    {
        ExtremePage.Visibility = Visibility.Collapsed;
        DrivesPage.Visibility = Visibility.Collapsed;
        MainScroll.ScrollToTop();
        Heading.Text = "Share text";
        Subheading.Text = "Send a link, note, or other plain text across your local network.";
        TextPage.Visibility = Visibility.Visible;
        TransfersPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        _unread = 0;
        TextNavLabel.Text = "Share text";
    }

    private void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        ExtremePage.Visibility = Visibility.Collapsed;
        DrivesPage.Visibility = Visibility.Collapsed;
        MainScroll.ScrollToTop();
        Heading.Text = "Settings";
        Subheading.Text = "Manage where files arrive and find this PC on the network.";
        TransfersPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        TextPage.Visibility = Visibility.Collapsed;
        UpdateAddress();
    }

    private void UpdateAddress()
    {
        var address = _session?.DirectAddress?.ToString() ?? LanSession.LocalAddressLabel();
        LocalAddress.Text = address;
        SettingsAddress.Text = address;
        CopyAddressButton.IsEnabled = IPAddress.TryParse(address, out _);
    }

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(SettingsAddress.Text);
            CopyAddressButton.Content = "IP address copied";
        }
        catch (System.Runtime.InteropServices.ExternalException) { SetNotice("The clipboard is busy. Try again."); }
    }

    private async void ConnectByIp_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { DirectAddress: null } session || _connecting) return;
        var dialog = new ConnectWindow(_lastManualAddress) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Address is not { } address) return;
        _connecting = true;
        ConnectButton.IsEnabled = false;
        ConnectButton.Content = "Connecting…";
        EnableDriveControls();
        SetNotice(null);
        try
        {
            var peer = await session.ConnectAsync(address);
            if (_session == session)
            {
                _lastManualAddress = peer.Address.ToString();
                _chosenFingerprint = peer.Fingerprint;
                RefreshPeers();
            }
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException or AuthenticationException or IOException or System.Text.Json.JsonException)
        {
            if (_session == session)
                SetNotice(error is IOException ? error.Message : "Couldn’t reach that PC. Check its IP address, Ready status, and Windows firewall.");
        }
        finally
        {
            _connecting = false;
            ConnectButton.IsEnabled = _session is { DirectAddress: null };
            ConnectButton.Content = "Connect by IP";
            EnableDriveControls();
        }
    }

    private static string LoadDeviceName()
    {
        try
        {
            if (File.Exists(DeviceNamePath) && File.ReadAllText(DeviceNamePath).Trim() is { Length: > 0 and <= 64 } name && !name.Any(char.IsControl))
                return name;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return Environment.MachineName;
    }

    private void SaveDeviceName_Click(object sender, RoutedEventArgs e)
    {
        var name = DeviceNameEntry.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
        {
            SetNotice("Enter a device name.");
            return;
        }
        try
        {
            Directory.CreateDirectory(AppFolder);
            File.WriteAllText(DeviceNamePath, name);
            _deviceName = name;
            _session?.SetDeviceName(name);
            LocalName.Text = name;
            LocalName.ToolTip = name;
            SetNotice("Device name saved.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetNotice($"Couldn’t save the device name. {error.Message}");
        }
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the receive folder", InitialDirectory = Directory.Exists(_folder) ? _folder : DefaultFolder() };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var folder = Path.GetFullPath(dialog.FolderName);
            VerifyFolder(folder);
            Directory.CreateDirectory(AppFolder);
            var temporary = PreferencesPath + ".new";
            File.WriteAllText(temporary, folder);
            File.Move(temporary, PreferencesPath, overwrite: true);
            _folder = folder;
            _session?.SetReceiveFolder(folder);
            UpdateFolderLabels();
            SetNotice(null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetNotice($"Could not use this receive folder. {error.Message}");
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            Process.Start(new ProcessStartInfo { FileName = _folder, UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            SetNotice($"Could not open the receive folder. {error.Message}");
        }
    }

    private void UpdateFolderLabels()
    {
        QuickFolder.Text = _folder;
        SettingsFolder.Text = _folder;
    }

    private void SetNotice(string? message)
    {
        Notice.Text = message ?? "";
        NoticeBar.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Post(Action update) => Dispatcher.InvokeAsync(update, DispatcherPriority.Background);

    private static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Nearline");

    private static string LoadFolder()
    {
        try
        {
            if (File.Exists(PreferencesPath) && File.ReadAllText(PreferencesPath).Trim() is { Length: > 0 } path && Path.IsPathFullyQualified(path))
                return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return DefaultFolder();
    }

    private static void VerifyFolder(string directory)
    {
        Directory.CreateDirectory(directory);
        using var probe = new FileStream(Path.Combine(directory, $".nearline-check-{Guid.NewGuid():N}.part"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static Brush BrushFrom(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
}
