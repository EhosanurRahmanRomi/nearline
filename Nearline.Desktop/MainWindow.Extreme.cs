using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nearline.Core;

namespace Nearline.Desktop;

public partial class MainWindow
{
    private DirectWifi? _wifi;
    private CancellationTokenSource? _setupStop;
    private long _nextRouteCheck, _waitingSince;
    private bool _pairedOnce;
    private int _missingRoute;

    private void ExtremeNav_Click(object sender, RoutedEventArgs e)
    {
        TransfersPage.Visibility = TextPage.Visibility = SettingsPage.Visibility = DrivesPage.Visibility = Visibility.Collapsed;
        ExtremePage.Visibility = Visibility.Visible;
        Heading.Text = "Extreme mode";
        Subheading.Text = "Connect two Windows PCs over a direct Wi-Fi link.";
        MainScroll.ScrollToTop();
        SetNotice(null);
        RefreshExtreme();
    }

    private void ExtremeBand_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (BandNote is null) return;
        BandNote.Text = ExtremeBand.SelectedIndex switch
        {
            1 => "No internet needed. Windows chooses the Wi-Fi band automatically.",
            2 => "Turn on Mobile hotspot in Windows first. Nearline will keep your network settings.",
            _ => "Prioritizes the hotspot and shares internet. Requires Windows 11 24H2 or later."
        };
        ExtremeHost.Content = ExtremeBand.SelectedIndex == 2 ? "Use existing hotspot" : "Start hotspot";
        if (HostPassword is not null) HostPassword.IsEnabled = ExtremeBand.SelectedIndex != 2;
    }

    private async void ExtremeHost_Click(object sender, RoutedEventArgs e) =>
        await SwitchToExtremeAsync(ExtremeBand.SelectedIndex switch
        {
            1 => DirectMode.Offline,
            2 => DirectMode.Existing,
            _ => DirectMode.FiveGHz
        });

    private async void ExtremeJoin_Click(object sender, RoutedEventArgs e) =>
        await SwitchToExtremeAsync(AlreadyJoined.IsChecked == true ? DirectMode.CurrentWifi : DirectMode.Join);

    private void ExtremeCode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ExtremeJoin_Click(sender, e);
    }

    private async Task SwitchToExtremeAsync(DirectMode mode)
    {
        if (_transition is not null || _closing || _wifi is not null) return;
        SetNotice(null);
        if (_activity.Any(r => !r.Finished) || _driveOperation || _connectingEditable || _reader is not null ||
            _shareStop is not null || _invitation is not null || _connecting || _speedTask is not null || _sendingText)
        {
            SetNotice("Finish transfers and tests, then disconnect shared drives before switching networks.");
            return;
        }

        DirectWifi wifi;
        try
        {
            var hosting = mode is DirectMode.FiveGHz or DirectMode.Offline or DirectMode.Existing;
            wifi = new DirectWifi(mode, ExtremeCodeInput.Text, hosting ? HostPassword.Password : JoinPassword.Password);
        }
        catch (ArgumentException error)
        {
            SetNotice(error.Message);
            ExtremeCodeInput.Focus();
            return;
        }

        using var stop = new CancellationTokenSource();
        _setupStop = stop;
        ReadyButton.IsEnabled = false;
        ExtremeChoices.Visibility = CodePanel.Visibility = ExtremeActions.Visibility = Visibility.Collapsed;
        ExtremeActive.Visibility = ExtremeProgress.Visibility = Visibility.Visible;
        ExtremeEnd.Content = "Cancel";
        ExtremeTitle.Text = wifi.Hosting ? "Starting the hotspot…" : "Connecting to Wi-Fi…";
        ExtremeSummary.Text = wifi.Mode == DirectMode.Join ? $"Joining {wifi.NetworkName} with a temporary Wi-Fi profile." :
            "Waiting for a local network address.";
        _transition = PrepareExtremeAsync(wifi, stop.Token);
        try { await _transition; }
        finally
        {
            _transition = null;
            _setupStop = null;
            ReadyButton.IsEnabled = !_closing;
            ExtremeEnd.IsEnabled = true;
            EnableDriveControls();
            RefreshExtreme();
        }
    }

    private async Task PrepareExtremeAsync(DirectWifi wifi, CancellationToken token)
    {
        try
        {
            await StopReadyAsync();
            _wifi = wifi;
            await Task.Run(() => wifi.StartAsync(token), token);
            token.ThrowIfCancellationRequested();
            await StartReadyAsync(wifi.Link);
            token.ThrowIfCancellationRequested();
            if (_session is null) return;
            ExtremeCodeInput.Clear();
            JoinPassword.Clear();
            _pairedOnce = false;
            _missingRoute = 0;
            _nextRouteCheck = 0;
            _waitingSince = Environment.TickCount64;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await StopReadyAsync();
            SetNotice("Setup canceled. Check Wi-Fi settings if Windows switched networks.");
        }
        catch (Exception ex)
        {
            SetNotice(ex switch
            {
                IOException => ex.Message,
                TimeoutException => $"Could not join {wifi.NetworkName}. Check the code or join in Windows and select Use current Wi-Fi.",
                Win32Exception => $"Windows could not connect. {ex.Message} Join in Wi-Fi settings and select Use current Wi-Fi.",
                _ => $"Windows could not set up this connection (0x{ex.HResult:X8}). Try the other PC as host or use an existing hotspot."
            });
        }
        finally
        {
            if (_session is null) await ReleaseExtremeAsync();
        }
    }

    private async Task ReleaseExtremeAsync()
    {
        if (_wifi is not { } wifi) return;
        _wifi = null;
        ExtremeCode.Text = "";
        ExtremeCodeInput.Clear();
        JoinPassword.Clear();
        WifiPasswordText.Text = "";
        ExtremeDot.Visibility = Visibility.Collapsed;
        try { await wifi.DisposeAsync(); }
        catch (Exception) { SetNotice("Check Mobile hotspot in Windows and turn it off if it is still running."); }
        RefreshExtreme();
    }

    private void RefreshExtreme()
    {
        if (_setupStop is not null) return;
        ExtremeEnd.IsEnabled = !_driveOperation;
        if (_wifi is not { } wifi || _session?.DirectAddress is null)
        {
            ExtremeChoices.Visibility = Visibility.Visible;
            ExtremeActive.Visibility = Visibility.Collapsed;
            return;
        }
        WifiPasswordText.Text = "";
        var peer = _visiblePeers.FirstOrDefault(p => _session.IsPaired(p));
        var connected = peer is not null;
        _pairedOnce |= connected;
        ExtremeChoices.Visibility = Visibility.Collapsed;
        ExtremeDot.Visibility = ExtremeActive.Visibility = Visibility.Visible;
        ExtremeProgress.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        ExtremeActions.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        CodePanel.Visibility = wifi.Hosting && !connected ? Visibility.Visible : Visibility.Collapsed;
        if (wifi.Hosting && !connected)
        {
            ExtremeCode.Text = $"{wifi.Code[..4]} {wifi.Code[4..8]} {wifi.Code[8..]}";
            CodeLabel.Text = "Pairing code";
            var custom = wifi.WifiPassword != wifi.Code;
            WifiPasswordText.Text = wifi.Mode == DirectMode.Existing ? "" :
                $"Wi-Fi: {wifi.NetworkName}   •   Password: {wifi.WifiPassword}";
            CodeHelp.Text = wifi.Mode == DirectMode.Existing ?
                "Join the existing hotspot in Windows first, then check Use current Wi-Fi on the other PC." :
                custom ? "Enter the pairing code and custom Wi-Fi password on the second PC." :
                    "Enter only the pairing code on the second PC. For a manual Wi-Fi join, use the password above.";
        }
        ExtremeEnd.Content = wifi.Mode is DirectMode.FiveGHz or DirectMode.Offline ? "Stop hotspot" : "End session";
        if (peer is not null)
        {
            ExtremeCode.Text = "";
            ExtremeTitle.Text = $"Connected to {peer.Name}";
            ExtremeSummary.Text = $"Device ID  {Code(peer.Fingerprint)}   ·   Ready to share files, folders or text.";
            DirectRoute.Text = $"{(wifi.Hosting ? "Hosting" : "Wi-Fi")}   {wifi.Link.Local}   →   {peer.Address}";
        }
        else if (_pairedOnce)
        {
            ExtremeTitle.Text = "Reconnecting…";
            ExtremeSummary.Text = "Open Nearline on the paired PC. To connect a different PC, start a new session.";
        }
        else if (wifi.Hosting)
        {
            ExtremeTitle.Text = wifi.Mode switch
            {
                DirectMode.FiveGHz => "5 GHz hotspot ready",
                DirectMode.Offline => "Offline hotspot ready",
                _ => "Existing hotspot ready"
            };
            ExtremeSummary.Text = wifi.OfflineError ? "Windows could not accept the Wi-Fi Direct connection. Try Mobile hotspot or switch hosts." :
                "On the second PC, open Extreme mode and enter this code under Connect with Wi-Fi.";
        }
        else
        {
            ExtremeTitle.Text = "Pairing with the host…";
            ExtremeSummary.Text = $"Waiting for Nearline at {wifi.Link.Host}. Keep Extreme mode open on the host PC.";
        }
    }

    private async void TickExtreme()
    {
        if (_wifi is not { } wifi || _transition is not null || _closing) return;
        RefreshExtreme();
        var now = Environment.TickCount64;
        if (now < _nextRouteCheck) return;
        _nextRouteCheck = now + 2000;
        bool valid;
        try { valid = await Task.Run(wifi.IsConnected); }
        catch (Exception) { valid = false; }
        if (_wifi != wifi || _transition is not null || _closing) return;
        _missingRoute = valid ? 0 : _missingRoute + 1;
        var expired = !_pairedOnce && now - _waitingSince > (wifi.Hosting ? 300_000 : 30_000);
        if (_missingRoute < 2 && !expired) return;
        await EndExtremeAsync();
        SetNotice(!expired ? "The direct Wi-Fi connection ended. Reopen Extreme mode to reconnect." :
            wifi.Hosting ? "Pairing expired after five minutes. Start again for a fresh code." :
            "Pairing timed out. Check the code, the hotspot Wi-Fi and the host’s firewall permission for Nearline.");
    }

    private async void ExtremeEnd_Click(object sender, RoutedEventArgs e)
    {
        if (_setupStop is not null)
        {
            _setupStop.Cancel();
            ExtremeEnd.IsEnabled = false;
            return;
        }
        await EndExtremeAsync();
    }

    private async Task EndExtremeAsync()
    {
        if (_transition is not null || _driveOperation) return;
        ReadyButton.IsEnabled = ExtremeEnd.IsEnabled = false;
        _transition = StopReadyAsync();
        try { await _transition; }
        finally
        {
            _transition = null;
            ReadyButton.IsEnabled = ExtremeEnd.IsEnabled = !_closing;
            EnableDriveControls();
        }
    }

    private void ExtremeFiles_Click(object sender, RoutedEventArgs e)
    {
        TransfersNav.IsChecked = true;
        TransfersNav_Click(sender, e);
    }

    private void ExtremeDrives_Click(object sender, RoutedEventArgs e)
    {
        DrivesNav.IsChecked = true;
        DrivesNav_Click(sender, e);
    }

    private void ExtremeText_Click(object sender, RoutedEventArgs e)
    {
        TextNav.IsChecked = true;
        TextNav_Click(sender, e);
    }

    private void OpenWifi_Click(object sender, RoutedEventArgs e) => OpenNetworkSettings("wifi");
    private void OpenHotspot_Click(object sender, RoutedEventArgs e) => OpenNetworkSettings("mobilehotspot");
    private void OpenNetworkSettings(string page)
    {
        try { Process.Start(new ProcessStartInfo($"ms-settings:network-{page}") { UseShellExecute = true }); }
        catch (Win32Exception) { SetNotice("Open Windows Settings → Network & internet."); }
    }
}
