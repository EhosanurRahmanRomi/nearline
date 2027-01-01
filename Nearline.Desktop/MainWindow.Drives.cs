using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Authentication;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow
{
    private const string SharedFolder = "Shared folder";
    private const string DesktopFolder = "Desktop";
    private readonly SemaphoreSlim _driveRefreshGate = new(1);
    private WindowsDrives.Snapshot? _drives;
    private bool _driveOperation, _refreshingDrives, _connectingEditable;
    private string? _shareLocation;
    private EditAccessRequest? _editInvitation;
    private CancellationTokenRegistration _editInvitationCancellation;
    private CancellationTokenSource? _editRequestStop;
    private EditShare? _offeredEdits;
    private Peer? _editRecipient;
    private string? _sharedEditPath;
    private CancellationTokenRegistration _offeredConnectionEnded;
    private EditableExplorerDrive? _editableMount;
    private EditDriveClient? _editableClient;

    private async void DrivesNav_Click(object sender, RoutedEventArgs e)
    {
        ShowDrivesPage();
        await RefreshDrivesAsync();
    }

    private void ShowDrivesPage()
    {
        ExtremePage.Visibility = TransfersPage.Visibility = TextPage.Visibility = SettingsPage.Visibility = Visibility.Collapsed;
        DrivesPage.Visibility = Visibility.Visible;
        Heading.Text = "Shared files";
        Subheading.Text = "Open or share files directly in File Explorer.";
        MainScroll.ScrollToTop();
        SetNotice(null);
        UpdateDriveAddress(PeerList.SelectedItem as Peer);
        UpdateSharePanel(PeerList.SelectedItem as Peer);
    }

    private void UpdateDriveAddress(Peer? selected)
    {
        if (DrivePeer is null) return;
        DrivePeer.Text = selected is { } peer ?
            $"{(_visiblePeers.Length == 1 ? peer.Name + "  ·  " : "")}{peer.Address}  ·  ID {Code(peer.Fingerprint)}" :
            _session is null ? "Connect both PCs to get started." :
            _visiblePeers.Length == 0 ? "No nearby PC found. Check the other laptop is Ready, or connect by its IP address." :
            "Choose a PC to continue.";
        EnableDriveControls();
    }

    private void EnableDriveControls()
    {
        if (EditAccessButton is null || RequestEditsButton is null || DriveConnectByIp is null) return;
        var idle = !_driveOperation && !_refreshingDrives && !_closing && _transition is null;
        var peer = PeerList.SelectedItem as Peer;
        var sharing = _offeredEdits is not null;
        EditAccessButton.IsEnabled = idle && (sharing || peer is not null && _editInvitation is null);
        EditAccessButton.Content = sharing ? "Stop sharing" : "Share with edit access";
        PickEditFolder.IsEnabled = LocalDrivePicker.IsEnabled = idle && !sharing;
        SharePeerLabel.Visibility = SharePeerPicker.Visibility = _visiblePeers.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        SharePeerPicker.IsEnabled = idle && !_connectingEditable;
        DriveConnectByIp.Visibility = _session is { DirectAddress: null } ? Visibility.Visible : Visibility.Collapsed;
        DriveConnectByIp.IsEnabled = idle && !_connecting && !_connectingEditable;
        DriveConnectionActions.Visibility = _session is null ? Visibility.Visible : Visibility.Collapsed;
        DriveConnectionActions.IsEnabled = idle && !_connectingEditable;
        var letter = _editableMount?.Letter ?? _drives?.Connected?.Letter;
        RequestEditsButton.Content = letter is null ? "Open other PC’s files" : "Open in File Explorer";
        RequestEditsButton.IsEnabled = idle && !_connectingEditable &&
            (letter is not null || peer is not null && _drives?.Free is not null);
        ConnectSharedDrive.IsEnabled = idle && !_connectingEditable && peer is not null && letter is null && _drives?.Free is not null;
        DisconnectMappedDrive.IsEnabled = idle && !_connectingEditable && letter is not null;
        DisconnectMappedDrive.Visibility = letter is null ? Visibility.Collapsed : Visibility.Visible;
        ApproveEditInvitation.IsEnabled = idle && !sharing && _editInvitation is not null;
        ChangeInvitationFolder.IsEnabled = PickEditFolder.IsEnabled;
        ShareDesktopInvitation.IsEnabled = ApproveEditInvitation.IsEnabled;
        StopLegacyShare.Visibility = _drives?.Hosted is not null ? Visibility.Visible : Visibility.Collapsed;
        StopLegacyShare.IsEnabled = idle;
        GuestShareState.Text = _connectingEditable ? GuestShareState.Text :
            letter is not null ? $"Connected as {letter}" :
            _drives is { Free: null } ? "Disconnect an unused drive to free a drive letter." : "";
        HostShareState.Text = sharing ? $"Editing is on for {_editRecipient?.Name}." :
            "The other PC can read, create, edit, rename and delete in the selected location.";
        UpdateChosenLocation();
    }

    private async Task RefreshDrivesAsync()
    {
        await _driveRefreshGate.WaitAsync();
        _refreshingDrives = true;
        EnableDriveControls();
        try
        {
            var state = await Task.Run(WindowsDrives.Inspect);
            _drives = state;
            var disk = QuickDisk.SelectedItem as string;
            var locals = state.Fixed.Where(drive => _mounted?.Letter != drive[..2] && _editableMount?.Letter != drive[..2]).ToArray();
            QuickDisk.ItemsSource = locals;
            QuickDisk.SelectedItem = locals.Contains(disk) ? disk : locals.FirstOrDefault();
            var selected = LocalDrivePicker.SelectedItem as string;
            var choices = new[] { SharedFolder, DesktopFolder }.Concat(locals).ToArray();
            LocalDrivePicker.ItemsSource = choices;
            LocalDrivePicker.SelectedItem = choices.Contains(selected) ? selected : SharedFolder;
            UpdateDriveAddress(PeerList.SelectedItem as Peer);
            UpdateSharePanel(PeerList.SelectedItem as Peer);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowDriveMessage(error.Message, true);
        }
        finally
        {
            _refreshingDrives = false;
            _driveRefreshGate.Release();
            EnableDriveControls();
        }
    }

    private void ShowDriveMessage(string message, bool failed = false)
    {
        DriveResult.Text = message;
        DriveResult.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DriveResult.Foreground = (Brush)FindResource(failed ? "Error" : "Teal");
    }

    private static string DefaultShareLocation =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Nearline Shared");

    private string ChosenLocation() => (LocalDrivePicker.SelectedItem as string) switch
    {
        DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        SharedFolder or null => _shareLocation ?? DefaultShareLocation,
        string drive => drive
    };

    private void PickEditFolder_Click(object sender, RoutedEventArgs e)
    {
        var chosen = ChosenLocation();
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to share",
            InitialDirectory = Directory.Exists(chosen) ? chosen : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;
        _shareLocation = dialog.FolderName;
        LocalDrivePicker.SelectedItem = SharedFolder;
        EnableDriveControls();
    }

    private void EditLocation_Changed(object sender, RoutedEventArgs e) => EnableDriveControls();

    private void UpdateChosenLocation()
    {
        if (LocationLabel is null || EditInvitationLocation is null) return;
        var chosen = ChosenLocation();
        LocationLabel.Text = _sharedEditPath ?? chosen;
        EditInvitationLocation.Text = $"Share {chosen}";
    }

    private void EditAccess_Click(object sender, RoutedEventArgs e)
    {
        if (_offeredEdits is not null)
        {
            StopOfferingEdits();
            ShowDriveMessage("Edit access stopped.");
            return;
        }
        if (PeerList.SelectedItem is Peer peer && !_closing)
            OfferEdits(peer, ChosenLocation());
    }

    private EditShare? OfferEdits(Peer peer, string path)
    {
        if (_session is not { } session || !session.Peers().Any(p => p.Fingerprint == peer.Fingerprint && p.Address.Equals(peer.Address)))
        {
            ShowDriveMessage("Reconnect the other laptop and try again.", true);
            return null;
        }
        try
        {
            if (path == DefaultShareLocation) Directory.CreateDirectory(path);
            var share = new EditShare(path);
            _offeredEdits = share;
            _editRecipient = peer;
            _sharedEditPath = path;
            EnableDriveControls();
            ShowDriveMessage("");
            return share;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowDriveMessage(error.Message, true);
            return null;
        }
    }

    private void StopOfferingEdits()
    {
        _offeredConnectionEnded.Dispose();
        _offeredEdits?.Dispose();
        _offeredEdits = null;
        _editRecipient = null;
        _sharedEditPath = null;
        EnableDriveControls();
    }

    private void HookWritableSharing(LanSession session)
    {
        session.EditMountRequested += request => Post(() => ShowEditInvitation(session, request));
    }

    private void ShowEditInvitation(LanSession session, EditAccessRequest request)
    {
        if (request.Cancellation.IsCancellationRequested || _session != session || _closing || _driveOperation)
        {
            request.Decline();
            return;
        }
        if (_offeredEdits is { } existing)
        {
            if (_editRecipient is { } peer && peer.Fingerprint == request.Peer.Fingerprint && peer.Address.Equals(request.Peer.Address))
                ApproveConnection(request, existing);
            else request.Decline();
            return;
        }
        _editInvitation = request;
        _editInvitationCancellation = request.Cancellation.Register(() => Post(() =>
        {
            if (_editInvitation == request) ClearEditInvitation();
        }));
        EditInvitationTitle.Text = $"{request.Peer.Name} (ID {Code(request.Peer.Fingerprint)}) wants to edit files";
        EditInvitationBar.Visibility = Visibility.Visible;
        MainScroll.ScrollToTop();
        EnableDriveControls();
    }

    private EditAccessRequest? ClearEditInvitation()
    {
        var invitation = _editInvitation;
        _editInvitation = null;
        _editInvitationCancellation.Dispose();
        EditInvitationBar.Visibility = Visibility.Collapsed;
        EnableDriveControls();
        return invitation;
    }

    private void DeclineEditInvitation_Click(object sender, RoutedEventArgs e) => ClearEditInvitation()?.Decline();

    private void ShareDesktopInvitation_Click(object sender, RoutedEventArgs e)
    {
        LocalDrivePicker.SelectedItem = DesktopFolder;
        ApproveEditInvitation_Click(sender, e);
    }

    private void ApproveEditInvitation_Click(object sender, RoutedEventArgs e)
    {
        if (ClearEditInvitation() is not { } invitation) return;
        DrivesNav.IsChecked = true;
        ShowDrivesPage();
        if (invitation.Cancellation.IsCancellationRequested) return;
        if (OfferEdits(invitation.Peer, ChosenLocation()) is not { } share)
        {
            invitation.Decline();
            return;
        }
        ApproveConnection(invitation, share);
    }

    private void ApproveConnection(EditAccessRequest invitation, EditShare share)
    {
        if (!invitation.Approve(share)) { StopOfferingEdits(); return; }
        _offeredConnectionEnded = invitation.Disconnected.Register(() => Post(() =>
        {
            if (_offeredEdits != share) return;
            StopOfferingEdits();
            ShowDriveMessage("The other PC disconnected. Edit access has ended.");
        }));
    }

    private void ShowExtreme_Click(object sender, RoutedEventArgs e)
    {
        ExtremeNav.IsChecked = true;
        ExtremeNav_Click(sender, e);
    }

    private void CancelEditRequest_Click(object sender, RoutedEventArgs e) => _editRequestStop?.Cancel();

    private async void RequestEdits_Click(object sender, RoutedEventArgs e)
    {
        if (_editableMount?.Letter is { } open) { OpenDriveLetter(open); return; }
        if (_drives?.Connected is { } mapped)
        {
            try { WindowsDrives.CheckMapping(mapped); OpenDriveLetter(mapped.Letter); }
            catch (Exception error) when (error is IOException or Win32Exception) { ShowDriveMessage(error.Message, true); }
            return;
        }
        if (_session is not { } session || _outbound is not { } outbound ||
            PeerList.SelectedItem is not Peer peer || _drives?.Free is not { } letter ||
            _connectingEditable || _closing || _transition is not null) return;
        if (!ExplorerDrive.Installed)
        {
            await InstallExplorerSupportAsync();
            if (!ExplorerDrive.Installed || session != _session) return;
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(outbound.Token);
        _editRequestStop = stop;
        _connectingEditable = true;
        EnableDriveControls();
        ShowDriveMessage("");
        GuestShareState.Text = $"Waiting for {peer.Name} to allow edits…";
        CancelEditRequest.Visibility = Visibility.Visible;
        EditDriveClient? client = null;
        try
        {
            client = await session.OpenEditDriveAsync(peer, stop.Token);
            if (session != _session || stop.IsCancellationRequested) return;
            CancelEditRequest.Visibility = Visibility.Collapsed;
            GuestShareState.Text = "Opening in File Explorer…";
            var activeClient = client;
            var mount = await Task.Run(() => new EditableExplorerDrive(activeClient, letter));
            if (session != _session || stop.IsCancellationRequested)
            {
                await Task.Run(mount.Dispose);
                return;
            }
            _editableMount = mount;
            _editableClient = client;
            client = null;
            mount.FileOperationFailed += message => Post(() => ShowDriveMessage(message, true));
            _ = WatchEditableDriveAsync(activeClient, outbound.Token);
            OpenDriveLetter(letter);
        }
        catch (OperationCanceledException)
        {
            ShowDriveMessage(stop.IsCancellationRequested ? "Request canceled." : "The request expired.", !stop.IsCancellationRequested);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or
            AuthenticationException or System.Net.Sockets.SocketException or InvalidOperationException or DokanNet.DokanException)
        {
            ShowDriveMessage(error.Message, true);
        }
        finally
        {
            client?.Dispose();
            _editRequestStop = null;
            CancelEditRequest.Visibility = Visibility.Collapsed;
            _connectingEditable = false;
            EnableDriveControls();
        }
    }

    private async Task WatchEditableDriveAsync(EditDriveClient client, CancellationToken cancellation)
    {
        try { await client.KeepAliveAsync(cancellation); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
        if (_editableClient == client)
        {
            await CloseEditableDriveAsync();
            ShowDriveMessage("The other PC’s edit session ended.");
        }
    }

    private async Task CloseEditableDriveAsync()
    {
        var mounted = _editableMount;
        _editableMount = null;
        _editableClient = null;
        if (mounted is not null) await Task.Run(mounted.Dispose);
        EnableDriveControls();
    }

    private async void DisconnectMappedDrive_Click(object sender, RoutedEventArgs e)
    {
        if (_editableMount is not null) { await CloseEditableDriveAsync(); await RefreshDrivesAsync(); return; }
        if (_drives?.Connected is { } mapped)
            await LegacyDriveOperationAsync(() => Task.Run(() => WindowsDrives.Disconnect(mapped)));
    }

    private async void StopLegacyShare_Click(object sender, RoutedEventArgs e) =>
        await LegacyDriveOperationAsync(() => WindowsDrives.SetShareAsync(null, stop: true));

    private async void ConnectSharedDrive_Click(object sender, RoutedEventArgs e)
    {
        if (PeerList.SelectedItem is not Peer peer || _drives?.Free is not { } letter) return;
        var handle = new WindowInteropHelper(this).Handle;
        await LegacyDriveOperationAsync(async () =>
        {
            var mapped = await Task.Run(() => WindowsDrives.Map(handle, peer.Address, letter));
            OpenDriveLetter(mapped.Letter);
        });
    }

    private async Task LegacyDriveOperationAsync(Func<Task> action)
    {
        if (_driveOperation) return;
        _driveOperation = true;
        EnableDriveControls();
        try { await action(); ShowDriveMessage(""); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        { ShowDriveMessage(error.Message, true); }
        finally { await RefreshDrivesAsync(); _driveOperation = false; EnableDriveControls(); }
    }

    private void OpenDriveLetter(string letter)
    {
        try { Process.Start(new ProcessStartInfo(letter + @"\") { UseShellExecute = true }); }
        catch (Win32Exception error) { ShowDriveMessage(error.Message, true); }
    }
}
