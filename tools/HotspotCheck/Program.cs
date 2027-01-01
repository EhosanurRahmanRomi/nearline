using System.Xml.Linq;
using Nearline.Core;
using Nearline.Desktop;
using Windows.Devices.WiFiDirect;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.Security.Credentials;

// Construct throwaway settings in memory. Never start tethering, enumerate
// Wi-Fi networks, connect to an SSID, or print identity and network details.
var key = ExtremeLink.Generate();
var network = ExtremeLink.NetworkName(key);
var profile = XDocument.Parse(WifiJoin.Profile(key));
XNamespace ns = "http://www.microsoft.com/networking/WLAN/profile/v1";
if (profile.Root?.Element(ns + "name")?.Value != network ||
    profile.Descendants(ns + "SSID").Single().Element(ns + "name")?.Value != network ||
    profile.Descendants(ns + "keyMaterial").Single().Value != key ||
    profile.Descendants(ns + "authentication").Single().Value != "WPA2PSK")
    throw new InvalidDataException("The temporary WLAN profile did not match the session.");
Console.WriteLine("PASS generated WLAN profile");
foreach (var password in new[] { "11111111", "A&b<cd>123" })
{
    var custom = XDocument.Parse(WifiJoin.Profile(key, password));
    if (custom.Descendants(ns + "keyMaterial").Single().Value != password ||
        custom.Root?.Element(ns + "name")?.Value != network)
        throw new InvalidDataException("The custom WPA2 password must round-trip without changing the paired network.");
}
try
{
    WifiJoin.Profile(key, "1234567");
    throw new InvalidDataException("A short password was accepted.");
}
catch (ArgumentException) { }
Console.WriteLine("PASS custom Wi-Fi password, XML escaping and minimum length");

var publisher = new WiFiDirectAdvertisementPublisher();
publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
var legacy = publisher.Advertisement.LegacySettings;
legacy.IsEnabled = true;
legacy.Ssid = network;
legacy.Passphrase = new PasswordCredential { Password = key };
if (legacy.Ssid != network || legacy.Passphrase.Password != key)
    throw new InvalidDataException("The offline hotspot configuration did not match the session.");
Console.WriteLine("PASS offline hotspot settings");

if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
{
    Console.WriteLine("SKIP temporary Mobile hotspot settings require Windows 11 24H2 or later.");
    return;
}

var settings = new NetworkOperatorTetheringSessionAccessPointConfiguration
{
    Ssid = network,
    Passphrase = key,
    AuthenticationKind = TetheringWiFiAuthenticationKind.Wpa2,
    Band = TetheringWiFiBand.FiveGigahertz,
    PerformancePriority = TetheringWiFiPerformancePriority.TetheringOverStation
};
if (settings.Ssid != network || settings.Passphrase != key || settings.Band != TetheringWiFiBand.FiveGigahertz)
    throw new InvalidDataException("The hotspot configuration did not match the session.");
Console.WriteLine("PASS temporary 5 GHz settings");

var current = NetworkInformation.GetInternetConnectionProfile();
if (current is null)
{
    Console.WriteLine("SKIP Mobile hotspot capability check. No upstream profile.");
    return;
}
var capability = NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(current);
Console.WriteLine($"Mobile hotspot capability = {capability}");
if (capability == TetheringCapability.Enabled)
{
    var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(current);
    Console.WriteLine($"Mobile hotspot state = {manager.TetheringOperationalState}");
    Console.WriteLine($"5 GHz supported = {manager.GetCurrentAccessPointConfiguration().IsBandSupported(TetheringWiFiBand.FiveGigahertz)}");
}
