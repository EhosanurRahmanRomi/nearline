using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Nearline.Core;
using Windows.Devices.WiFiDirect;
using Windows.Networking.NetworkOperators;
using Windows.Security.Credentials;
using Connectivity = Windows.Networking.Connectivity.NetworkInformation;

namespace Nearline.Desktop;

internal enum DirectMode { FiveGHz, Offline, Existing, Join, CurrentWifi }

internal sealed class DirectWifi : IAsyncDisposable
{
    private NetworkOperatorTetheringManager? _mobile;
    private WiFiDirectAdvertisementPublisher? _publisher;
    private WiFiDirectConnectionListener? _listener;
    private WiFiDirectDevice? _offlinePeer;
    private readonly object _peerLock = new();
    private bool _connecting;
    private volatile bool _offlineError;
    private string? _adapter;
    public bool Hosting { get; }
    public DirectMode Mode { get; }
    public string Code { get; }
    public string NetworkName => ExtremeLink.NetworkName(Code);
    public ExtremeLink Link { get; private set; } = null!;
    public string WifiPassword { get; }

    public DirectWifi(DirectMode mode, string code, string wifiPassword = "")
    {
        Mode = mode;
        Hosting = mode is DirectMode.FiveGHz or DirectMode.Offline or DirectMode.Existing;
        Code = Hosting ? ExtremeLink.Generate() : ExtremeLink.Normalize(code);
        WifiPassword = mode is DirectMode.Existing or DirectMode.CurrentWifi || wifiPassword.Length == 0
            ? Code : WifiJoin.ValidatePassword(wifiPassword);
    }

    public async Task StartAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Mode is DirectMode.FiveGHz or DirectMode.Offline && HotspotAddresses().Any())
            throw new IOException("A hotspot is already active. Choose Existing hotspot or stop it in Windows first.");

        if (Mode == DirectMode.FiveGHz)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                throw new IOException("For this Windows version, select Offline or start a 5 GHz hotspot in Windows and choose Existing hotspot.");
            await StartMobileAsync();
        }
        else if (Mode == DirectMode.Offline)
        {
            _publisher = new WiFiDirectAdvertisementPublisher();
            _publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
            var settings = _publisher.Advertisement.LegacySettings;
            settings.IsEnabled = true;
            settings.Ssid = NetworkName;
            settings.Passphrase = new PasswordCredential { Password = WifiPassword };
            _publisher.Start();
        }
        else if (Mode == DirectMode.Join)
        {
            _adapter = (await WifiJoin.ConnectAsync(Code, WifiPassword, token)).ToString();
            // WLAN reports association before Windows replaces the previous DHCP lease.
            await Task.Delay(900, token);
        }

        var deadline = Environment.TickCount64 + (Mode is DirectMode.Existing or DirectMode.CurrentWifi ? 2500 : 16000);
        do
        {
            token.ThrowIfCancellationRequested();
            if (_publisher?.Status == WiFiDirectAdvertisementPublisherStatus.Aborted)
                throw new IOException("Windows could not create an offline hotspot. Check that Wi-Fi is on and Mobile hotspot is off.");
            if (_publisher is null || _publisher.Status == WiFiDirectAdvertisementPublisherStatus.Started)
            {
                if (_publisher is not null && _listener is null)
                {
                    _listener = new WiFiDirectConnectionListener();
                    _listener.ConnectionRequested += OfflineRequested;
                }
                var candidates = (Hosting ? HotspotAddresses() : ClientAddresses()).ToArray();
                if (candidates.Length > 1)
                    throw new IOException("More than one Wi-Fi route is active. Disconnect the extra Wi-Fi adapter and retry.");
                if (candidates.Length == 1)
                {
                    _adapter = candidates[0].Adapter;
                    Link = new ExtremeLink(Code, candidates[0].Local, candidates[0].Gateway);
                    return;
                }
            }
            await Task.Delay(350, token);
        } while (Environment.TickCount64 < deadline);
        throw new IOException(Hosting ? "No hotspot address appeared. Turn on Mobile hotspot in Windows and select Existing hotspot." :
            "Waiting for Wi-Fi took too long. Join the hotspot in Windows, then select Use current Wi-Fi.");
    }

    // Keep the OS connection alive while the legacy Wi-Fi client uses the
    // offline access point. Nearline still verifies both TLS identities.
    private async void OfflineRequested(WiFiDirectConnectionListener sender, WiFiDirectConnectionRequestedEventArgs e)
    {
        var reserved = false;
        try
        {
            using var request = e.GetConnectionRequest();
            lock (_peerLock)
            {
                if (_listener != sender || _connecting || _offlinePeer?.ConnectionStatus == WiFiDirectConnectionStatus.Connected)
                    return;
                _connecting = reserved = true;
            }
            var device = await WiFiDirectDevice.FromIdAsync(request.DeviceInformation.Id);
            lock (_peerLock)
            {
                if (_listener != sender) { device?.Dispose(); return; }
                _offlinePeer?.Dispose();
                _offlinePeer = device;
                _offlineError = device is null;
            }
        }
        catch (Exception) { _offlineError = true; }
        finally { if (reserved) lock (_peerLock) _connecting = false; }
    }

    public bool OfflineError => _offlineError;

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100.0")]
    private async Task StartMobileAsync()
    {
        var profile = Connectivity.GetInternetConnectionProfile();
        if (profile is null)
            throw new IOException("Windows needs an upstream connection for Mobile hotspot. Use Offline for a direct link without internet.");
        var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
        if (manager.TetheringOperationalState != TetheringOperationalState.Off)
            throw new IOException("Mobile hotspot is already running or changing. Use Existing hotspot once it is ready.");
        if (!manager.GetCurrentAccessPointConfiguration().IsBandSupported(TetheringWiFiBand.FiveGigahertz))
            throw new IOException("5 GHz hosting is unavailable on this adapter. Try the other PC as host or select Offline.");
        var settings = new NetworkOperatorTetheringSessionAccessPointConfiguration
        {
            Ssid = NetworkName,
            Passphrase = WifiPassword,
            Band = TetheringWiFiBand.FiveGigahertz,
            PerformancePriority = TetheringWiFiPerformancePriority.TetheringOverStation,
            AuthenticationKind = TetheringWiFiAuthenticationKind.Wpa2
        };
        // Session settings keep the saved Windows hotspot name and password intact.
        var result = await manager.StartTetheringAsync(settings);
        if (result.Status != TetheringOperationStatus.Success)
            throw new IOException($"Windows could not start 5 GHz ({result.Status}). Try Offline or use the other PC as host.");
        _mobile = manager;
    }

    private sealed record Route(string Adapter, IPAddress Local, IPAddress? Gateway);

    private static IEnumerable<NetworkInterface> WifiAdapters() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || IsDirect(n)));

    private static bool IsDirect(NetworkInterface nic) =>
        nic.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<IPAddress> IPv4(NetworkInterface nic) =>
        nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
            a.PrefixLength is > 0 and < 32 && a.Address.GetAddressBytes() is
                [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..])
            .Select(a => a.Address);

    private static IEnumerable<Route> HotspotAddresses() =>
        from nic in WifiAdapters()
        where IsDirect(nic) ||
              !nic.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)
        from ip in IPv4(nic)
        where ip.GetAddressBytes()[3] == 1 || IsDirect(nic)
        select new Route(nic.Id, ip, null);

    private IEnumerable<Route> ClientAddresses() =>
        from nic in WifiAdapters()
        where !IsDirect(nic) && (_adapter is null || new Guid(nic.Id) == new Guid(_adapter))
        from ip in IPv4(nic)
        let gateway = Gateway(nic, ip)
        where gateway is not null
        select new Route(nic.Id, ip, gateway);

    private static IPAddress? Gateway(NetworkInterface nic, IPAddress ip)
    {
        var properties = nic.GetIPProperties();
        var gateway = properties.GatewayAddresses.Select(g => g.Address)
            .FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork);
        if (gateway is not null) return gateway;
        // Offline group owners can issue a /24 lease without a default route.
        if (!properties.UnicastAddresses.Any(a => a.Address.Equals(ip) && a.PrefixLength == 24)) return null;
        var bytes = ip.GetAddressBytes();
        if (bytes[3] == 1) return null;
        bytes[3] = 1;
        return new IPAddress(bytes);
    }

    public bool IsConnected()
    {
        if (_mobile is not null && _mobile.TetheringOperationalState == TetheringOperationalState.Off) return false;
        if (_publisher is not null && _publisher.Status != WiFiDirectAdvertisementPublisherStatus.Started) return false;
        return (Hosting ? HotspotAddresses() : ClientAddresses()).Any(r =>
            r.Adapter == _adapter && r.Local.Equals(Link.Local) && Equals(r.Gateway, Link.Host));
    }

    public async ValueTask DisposeAsync()
    {
        if (_listener is { } listener)
        {
            lock (_peerLock) _listener = null;
            listener.ConnectionRequested -= OfflineRequested;
        }
        try { _publisher?.Stop(); }
        finally
        {
            _publisher = null;
            _offlinePeer?.Dispose();
            _offlinePeer = null;
        }
        if (_mobile is { } manager && manager.TetheringOperationalState == TetheringOperationalState.On)
        {
            var result = await manager.StopTetheringAsync();
            if (result.Status != TetheringOperationStatus.Success)
                throw new IOException("Turn off Mobile hotspot in Windows to finish disconnecting.");
        }
        _mobile = null;
    }
}
