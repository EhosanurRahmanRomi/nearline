using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow
{
    private WindowsDrives.Snapshot? _drives;
    private bool _driveOperation, _refreshingDrives;
    private string? _autoAddress;

    private async void DrivesNav_Click(object sender, RoutedEventArgs e)
    {
        ExtremePage.Visibility = Visibility.Collapsed;
        TransfersPage.Visibility = TextPage.Visibility = SettingsPage.Visibility = Visibility.Collapsed;
        DrivesPage.Visibility = Visibility.Visible;
        Heading.Text = "Network drives";
        Subheading.Text = "Browse and copy files in Nearline or Windows File Explorer.";
        MainScroll.ScrollToTop();
        SetNotice(null);
        UpdateDriveAddress(PeerList.SelectedItem as Peer);
        UpdateSharePanel(PeerList.SelectedItem as Peer);
        await RefreshDrivesAsync();
    }

    private void UpdateDriveAddress(Peer? selected)
    {
        if (!DrivesPage.IsVisible || DriveAddress.IsKeyboardFocusWithin || _driveOperation) return;
        if (DriveAddress.Text.Length > 0 && DriveAddress.Text != _autoAddress) return;
        var next = selected?.Address.ToString() ?? "";
        if (DriveAddress.Text != next) DriveAddress.Text = next;
        _autoAddress = next;
    }

    private void DriveAddress_Changed(object sender, RoutedEventArgs e) => EnableDriveControls();

    private void EnableDriveControls()
    {
        if (DriveRefresh is null || MapButton is null || MappedControls is null) return;
        var idle = !_driveOperation && !_refreshingDrives;
        DriveRefresh.IsEnabled = idle;
        LocalDrivePicker.IsEnabled = idle && _drives?.Hosted is null;
        ShareDriveButton.IsEnabled = idle && _drives is { Issue: null } && LocalDrivePicker.SelectedItem is string;
        MapControls.IsEnabled = MappedControls.IsEnabled = idle;
        MapButton.IsEnabled = idle && _drives?.Free is not null && DriveAddress.Text.Trim().Length > 0;
    }

    private async void DriveRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (DriveAddress.Text.Length == 0) UpdateDriveAddress(PeerList.SelectedItem as Peer);
        ShowDriveMessage("");
        await RefreshDrivesAsync();
    }

    private async Task RefreshDrivesAsync()
    {
        if (_refreshingDrives) return;
        _refreshingDrives = true;
        EnableDriveControls();
        try
        {
            var state = await Task.Run(WindowsDrives.Inspect);
            _drives = state;
            var selected = LocalDrivePicker.SelectedItem as string;
            var choices = state.Hosted is { } shared ? new[] { shared } : state.Fixed;
            LocalDrivePicker.ItemsSource = choices;
            LocalDrivePicker.SelectedItem = choices.Contains(selected) ? selected : choices.FirstOrDefault();
            using var user = WindowsIdentity.GetCurrent();
            var host = state.Hosted is not null;
            HostedStatus.Text = host ? $"Sharing {state.Hosted}" : state.Issue is null ? "Off" : "Unavailable";
            WindowsShareAlert.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
            WindowsShareText.Text = host ? $"Windows is also sharing {state.Hosted} separately. This stays on when Nearline closes." : "";
            var disk = QuickDisk.SelectedItem as string;
            var locals = state.Fixed.Where(d => _mounted?.Letter != d[..2]).ToArray();
            QuickDisk.ItemsSource = locals;
            QuickDisk.SelectedItem = locals.Contains(disk) ? disk : locals.FirstOrDefault();
            UpdateSharePanel(PeerList.SelectedItem as Peer);
            HostAddress.Text = $"This PC   {_session?.DirectAddress?.ToString() ?? LanSession.LocalAddressLabel()}";
            ShareDriveButton.Content = host ? "Stop sharing" : "Share drive";
            HostHelp.Text = state.Issue ?? (host
                ? $"On your other PC, map the address below. If Windows asks, use the password for {user.Name}."
                : "Allow reading, editing and deleting files with your Windows account. Protected files keep their permissions.");
            var mapped = state.Connected;
            MapControls.Visibility = mapped is null ? Visibility.Visible : Visibility.Collapsed;
            MappedControls.Visibility = mapped is null ? Visibility.Collapsed : Visibility.Visible;
            MapButton.Content = state.Free is null ? "No free letter" : $"Map as {state.Free}";
            MapHelp.Text = mapped is null
                ? "Share a drive on the other PC first. Check its address below or enter it manually."
                : $@"{mapped.Letter}\   •   {mapped.Remote}    ·    Mapped until you disconnect or sign out.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowDriveMessage(error.Message, true);
        }
        finally
        {
            _refreshingDrives = false;
            EnableDriveControls();
        }
    }

    private void ShowDriveMessage(string message, bool failed = false)
    {
        DriveResult.Text = message;
        DriveResult.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DriveResult.Foreground = (Brush)FindResource(failed ? "Error" : "Teal");
    }

    private async Task RunDriveOperationAsync(string status, Func<Task<string>> operation)
    {
        if (_driveOperation || _refreshingDrives) return;
        _driveOperation = true;
        EnableDriveControls();
        ShowDriveMessage(status);
        try { ShowDriveMessage(await operation()); }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            ShowDriveMessage("Windows approval canceled.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            ShowDriveMessage(error.Message, true);
        }
        finally
        {
            await RefreshDrivesAsync();
            _driveOperation = false;
            EnableDriveControls();
        }
    }

    private async void ShareDrive_Click(object sender, RoutedEventArgs e)
    {
        if (_drives is not { Issue: null } state || LocalDrivePicker.SelectedItem is not string root) return;
        var stop = state.Hosted is not null;
        using var user = WindowsIdentity.GetCurrent();
        var prompt = stop ? $"Stop sharing {root} now?\n\nSave and close files on the other PC first. Open files could lose unsaved changes." :
            $"Share the entire {root} drive using {user.Name}?\n\nAnyone who can sign in as this account over the network can read, change or delete files it can access, including personal documents. Windows will request administrator approval for PowerShell to create an encrypted share.\n\nSharing continues until you select Stop sharing or restart Windows.";
        if (MessageBox.Show(this, prompt, "Nearline • Drive sharing", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunDriveOperationAsync("Waiting for Windows…", async () =>
        {
            await WindowsDrives.SetShareAsync(root, stop);
            return stop ? "Drive sharing stopped." : $"Sharing {root}   ·   Select Map on the other PC.";
        });
    }

    private async void Map_Click(object sender, RoutedEventArgs e)
    {
        if (_drives is not { Free: { } letter, Connected: null }) return;
        var typed = DriveAddress.Text.Trim();
        if (!IPAddress.TryParse(typed, out var address) || address.ToString() != typed || !LanSession.IsOtherLanAddress(address))
        {
            ShowDriveMessage("Enter the other PC’s local IPv4 address, shown under Drives on that PC.", true);
            return;
        }
        if (MessageBox.Show(this, $"Does the sharing PC show {address} in Nearline?\n\nWindows will connect to this address as drive {letter} using your Windows sign-in. Only continue if you recognize this PC.",
            "Nearline • Verify the other PC", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var handle = new WindowInteropHelper(this).Handle;
        var prompt = PromptAccount.IsChecked == true;
        await RunDriveOperationAsync($"Connecting to {address}…", async () =>
        {
            var mapped = await Task.Run(() => WindowsDrives.Map(handle, address, letter, prompt));
            PromptAccount.IsChecked = false;
            OpenExplorer(mapped);
            return $"Drive {letter} is available in File Explorer.";
        });
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_drives?.Connected is not { } mapped) return;
        await RunDriveOperationAsync("Disconnecting…", async () =>
        {
            await Task.Run(() => WindowsDrives.Disconnect(mapped));
            return $"Disconnected {mapped.Letter}   ·   To end sharing, select Stop sharing on the other PC.";
        });
    }

    private static void OpenExplorer(WindowsDrives.Mapping mapped)
    {
        WindowsDrives.CheckMapping(mapped);
        Process.Start(new ProcessStartInfo(mapped.Letter + @"\") { UseShellExecute = true });
    }

    private void OpenDrive_Click(object sender, RoutedEventArgs e)
    {
        if (_drives?.Connected is not { } mapped) return;
        try { OpenExplorer(mapped); }
        catch (Exception error) when (error is IOException or Win32Exception) { ShowDriveMessage(error.Message, true); }
    }

    private void OpenNetwork_Click(object sender, RoutedEventArgs e) => OpenWindowsSettings("ms-settings:network-status");

    private void OpenSharing_Click(object sender, RoutedEventArgs e) =>
        OpenWindowsSettings(Path.Combine(Environment.SystemDirectory, "control.exe"), "/name Microsoft.NetworkAndSharingCenter /page Advanced");

    private void OpenWindowsSettings(string target, string args = "")
    {
        try { Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true }); }
        catch (Win32Exception error) { ShowDriveMessage(error.Message, true); }
    }
}
