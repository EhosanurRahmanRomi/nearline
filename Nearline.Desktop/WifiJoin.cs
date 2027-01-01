using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Nearline.Core;

namespace Nearline.Desktop;

// Ask Windows to join exactly the generated WPA2 network, without scanning
// nearby SSIDs or writing the credentials to a saved WLAN profile.
internal static class WifiJoin
{
    private const uint Acm = 8;
    private const uint ConnectionComplete = 10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Parameters
    {
        public uint Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid, BssidList;
        public uint BssType, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Notification
    {
        public uint Source, Code;
        public Guid Adapter;
        public uint Length;
        public IntPtr Data;
    }

    private delegate void Callback(ref Notification message, IntPtr context);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr interfaces);
    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanConnect(IntPtr handle, ref Guid adapter, ref Parameters parameters, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanRegisterNotification(IntPtr handle, uint source, bool ignoreDuplicate, Callback callback,
        IntPtr context, IntPtr reserved, out uint previous);

    private static void Check(uint result)
    {
        if (result != 0) throw new Win32Exception((int)result);
    }

    internal static string ValidatePassword(string password)
    {
        if (password.Length is < 8 or > 63 || password[0] == ' ' || password[^1] == ' ' ||
            password.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException("Use 8–63 printable Wi-Fi password characters, with no spaces at the ends.");
        return password;
    }

    internal static string Profile(string code, string? wifiPassword = null)
    {
        var name = ExtremeLink.NetworkName(code);
        var key = System.Security.SecurityElement.Escape(ValidatePassword(wifiPassword ?? ExtremeLink.Normalize(code)));
        return $"""
            <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
              <name>{name}</name>
              <SSIDConfig><SSID><name>{name}</name></SSID></SSIDConfig>
              <connectionType>ESS</connectionType><connectionMode>manual</connectionMode>
              <MSM><security>
                <authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
                <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{key}</keyMaterial></sharedKey>
              </security></MSM>
            </WLANProfile>
            """;
    }

    public static async Task<Guid> ConnectAsync(string code, string wifiPassword, CancellationToken token)
    {
        var network = ExtremeLink.NetworkName(code);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(WlanOpenHandle(2, IntPtr.Zero, out _, out var handle));
        Callback? callback = null;
        try
        {
            Check(WlanEnumInterfaces(handle, IntPtr.Zero, out var list));
            Guid adapter;
            try
            {
                if (Marshal.ReadInt32(list) == 0)
                    throw new IOException("No wireless adapter found. Turn Wi-Fi on and try again.");
                // WLAN_INTERFACE_INFO_LIST begins with a count and a current index.
                adapter = Marshal.PtrToStructure<Guid>(list + 8);
            }
            finally { WlanFreeMemory(list); }

            callback = (ref Notification msg, IntPtr _) =>
            {
                // WLAN_CONNECTION_NOTIFICATION_DATA begins with mode, WCHAR[256],
                // DOT11_SSID, BSS type, security flag and WLAN_REASON_CODE.
                const int ssid = sizeof(uint) + 256 * sizeof(char);
                const int reason = ssid + 36 + 8;
                if (msg.Adapter != adapter || msg.Source != Acm || msg.Code != ConnectionComplete ||
                    msg.Data == IntPtr.Zero || msg.Length < reason + 4 || Marshal.ReadInt32(msg.Data, ssid) != network.Length) return;
                var bytes = new byte[network.Length];
                Marshal.Copy(msg.Data + ssid + 4, bytes, 0, bytes.Length);
                if (Encoding.ASCII.GetString(bytes) == network)
                    connected.TrySetResult(Marshal.ReadInt32(msg.Data, reason) == 0);
            };
            Check(WlanRegisterNotification(handle, Acm, false, callback, IntPtr.Zero, IntPtr.Zero, out _));
            var temporary = new Parameters { Mode = 1, Profile = Profile(code, wifiPassword), BssType = 1 };
            token.ThrowIfCancellationRequested();
            Check(WlanConnect(handle, ref adapter, ref temporary, IntPtr.Zero));
            if (!await connected.Task.WaitAsync(TimeSpan.FromSeconds(23), token))
                throw new IOException($"Windows could not join {network}. Recheck the code or join in Wi-Fi settings first.");
            return adapter;
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
            GC.KeepAlive(callback);
        }
    }
}
