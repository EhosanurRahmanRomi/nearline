using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Nearline.Core;

namespace Nearline.Desktop;

internal static class WindowsDrives
{
    internal const string ShareName = "NearlineDrive";
    private const string Marker = "Nearline temporary drive ";
    internal sealed record Mapping(string Letter, string Remote);
    internal sealed record Snapshot(string[] Fixed, Mapping? Connected, string? Free, string? Hosted, string? Issue);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo
    {
        public string Name;
        public uint Type;
        public string? Description;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Resource
    {
        public uint Scope, Type, DisplayType, Usage;
        public string? Local, Remote, Comment, Provider;
    }

    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareGetInfo(string? server, string name, int level, out IntPtr buffer);
    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string letter, StringBuilder remote, ref int length);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection3(IntPtr owner, ref Resource resource, string? password, string? user, uint flags);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string letter, uint flags, bool force);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetProviderName(uint networkType, StringBuilder provider, ref int length);

    private static string? CurrentShare(out string? issue)
    {
        issue = null;
        var result = NetShareGetInfo(null, ShareName, 1, out var data);
        if (result == 2310) return null; // NERR_NetNameNotFound
        if (result != 0)
        {
            issue = $"Cannot check Windows sharing. {new Win32Exception(result).Message}";
            return null;
        }
        try
        {
            var share = Marshal.PtrToStructure<ShareInfo>(data);
            using var account = WindowsIdentity.GetCurrent();
            if (share.Description is { } label && label.StartsWith(Marker, StringComparison.Ordinal))
            {
                var tail = label[Marker.Length..];
                if (tail == "edits " + account.User?.Value) return "Selected location";
                if (tail.Length > 2 && char.IsAsciiLetterUpper(tail[0]) && tail[1..] == " " + account.User?.Value)
                    return tail[0] + @":\";
            }
            issue = "Windows already has another share called NearlineDrive. Nearline left it unchanged.";
            return null;
        }
        finally { NetApiBufferFree(data); }
    }

    internal static Snapshot Inspect()
    {
        var fixedDrives = new List<string>();
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in DriveInfo.GetDrives())
        {
            occupied.Add(drive.Name[..2]);
            if (drive.DriveType == DriveType.Fixed && drive.IsReady) fixedDrives.Add(drive.Name);
        }
        string? free = null;
        Mapping? connected = null;
        for (var c = 'Z'; c >= 'D'; --c)
        {
            var letter = c + ":";
            var code = ReadMapping(letter, out var path);
            if (code == 2250 && !occupied.Contains(letter)) free ??= letter;
            if (code is 0 or 1201 && IsDrivePath(path)) connected ??= new Mapping(letter, path);
        }
        var share = CurrentShare(out var issue);
        return new Snapshot(fixedDrives.ToArray(), connected, free, share, issue);
    }

    private static int ReadMapping(string letter, out string path)
    {
        var buffer = new StringBuilder(1024);
        var count = buffer.Capacity;
        var code = WNetGetConnection(letter, buffer, ref count);
        path = buffer.ToString();
        return code;
    }

    private static bool IsDrivePath(string path)
    {
        var parts = path.Split('\\');
        return parts is ["", "", var host, var name] && name.Equals(ShareName, StringComparison.OrdinalIgnoreCase) &&
            IPAddress.TryParse(host, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
    }

    internal static string ShareCommand(string? location, IPAddress? local, IPAddress? peer, bool stop)
    {
        using var user = WindowsIdentity.GetCurrent();
        var sid = user.User?.Value ?? throw new IOException("Could not identify your Windows account.");
        var label = Marker + "edits " + sid;
        var rule = "Nearline-Editable-" + sid;
        var path = stop ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(location ??
            throw new IOException("Choose a local folder or drive.")));
        if (!stop && (!Directory.Exists(path) || path.StartsWith(@"\\") ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)))
            throw new IOException("Choose a folder on a drive connected to this PC.");
        if (!stop && (local?.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            peer is null || !LanSession.IsOtherLanAddress(peer) || local.Equals(peer)))
            throw new IOException("Connect to the other PC before allowing edits.");

        var setup = $$"""
            $ErrorActionPreference = 'Stop'
            $env:PSModulePath = Join-Path $PSHOME 'Modules'
            $account = [Security.Principal.WindowsIdentity]::GetCurrent()
            if ($account.User.Value -ne '{{sid}}') { exit 21 }
            $name = '{{ShareName}}'
            $path = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.Unicode.GetBytes(path))}}'))
            $label = '{{label}}'
            $rule = '{{rule}}'
            function Remove-ShareFirewallRule {
                if (Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue) {
                    Remove-NetFirewallRule -Name $rule
                }
            }
            $existing = Get-SmbShare -Name $name -ErrorAction SilentlyContinue

            """;
        return setup + (stop ? $$"""
            if ($existing) {
                if (!$existing.Temporary -or ($existing.Description -cne $label -and
                    $existing.Description -cnotmatch '^{{Marker}}[A-Z] {{sid}}$')) { exit 22 }
                Remove-SmbShare -Name $name -Force
            }
            Remove-ShareFirewallRule
            """ : $$"""
            if ($existing) { exit 22 }
            if (!(Test-Path -LiteralPath $path -PathType Container)) { exit 23 }
            if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).DriveType -notin @('Fixed','Removable')) { exit 23 }
            for ($folder = Get-Item -LiteralPath $path -Force; $folder; $folder = $folder.Parent) {
                if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { exit 23 }
            }
            $adapter = Get-NetIPAddress -AddressFamily IPv4 -IPAddress '{{local}}' -ErrorAction SilentlyContinue
            if (!$adapter) { exit 24 }
            Remove-ShareFirewallRule
            try {
                New-NetFirewallRule -Name $rule -DisplayName 'Nearline editable file share' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 445 -LocalAddress '{{local}}' -RemoteAddress '{{peer}}' -InterfaceAlias $adapter.InterfaceAlias -Profile Any -EdgeTraversalPolicy Block | Out-Null
                New-SmbShare -Name $name -Path $path -Description $label -ChangeAccess $account.Name -Temporary -EncryptData $true -CachingMode None -FolderEnumerationMode AccessBased | Out-Null
            } catch {
                Remove-ShareFirewallRule
                throw
            }
            """);
    }

    internal static async Task SetShareAsync(string? location, IPAddress? local = null, IPAddress? peer = null, bool stop = false)
    {
        var settings = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        settings.ArgumentList.Add("-NoProfile");
        settings.ArgumentList.Add("-NonInteractive");
        settings.ArgumentList.Add("-EncodedCommand");
        settings.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(ShareCommand(location, local, peer, stop))));
        using var setup = Process.Start(settings) ?? throw new IOException("Could not start Windows sharing.");
        await setup.WaitForExitAsync();
        if (setup.ExitCode != 0)
            throw new IOException(setup.ExitCode switch
            {
                21 => "Use the same Windows account for administrator approval and sharing.",
                22 => "The Windows share changed. Refresh to check its status.",
                23 => "Choose an available local drive or a folder that is not a link.",
                24 => "The connection changed. Reconnect both PCs and try again.",
                _ => $"Windows could not {(stop ? "stop" : "start")} sharing. Check administrator access and the Windows Server service. Code {setup.ExitCode}."
            });
    }

    internal static Mapping Map(IntPtr owner, IPAddress address, string letter)
    {
        if (!LanSession.IsOtherLanAddress(address)) throw new IOException("Enter the other PC’s IPv4 address on this LAN.");
        if (letter is not [>= 'D' and <= 'Z', ':'] || ReadMapping(letter, out _) != 2250)
            throw new IOException("This drive letter is unavailable. Refresh and try again.");
        var remote = $@"\\{address}\{ShareName}";
        var provider = new StringBuilder(256);
        var length = provider.Capacity;
        var lookup = WNetGetProviderName(0x00020000, provider, ref length); // WNNC_NET_LANMAN
        if (lookup != 0) throw new Win32Exception(lookup);
        var resource = new Resource { Type = 1, Local = letter, Remote = remote, Provider = provider.ToString() };
        const uint temporary = 4, interactive = 8;
        var code = WNetAddConnection3(owner, ref resource, null, null, temporary | interactive);
        if (code != 0) throw new IOException(code switch
        {
            1223 => "Windows sign-in canceled.",
            5 or 86 or 1326 or 1327 => "Use the sharing PC’s Windows account and password. A Windows Hello PIN works only on that PC.",
            53 or 64 or 67 or 1231 => "Couldn’t reach the shared drive. Keep both PCs connected and choose Allow edits on the other PC.",
            1219 => "Windows already uses another account for this PC. Close its other network connections before switching accounts.",
            85 => "The drive letter was taken. Refresh to pick another letter.",
            _ => new Win32Exception(code).Message
        });
        return new Mapping(letter, remote);
    }

    internal static void CheckMapping(Mapping drive)
    {
        if (ReadMapping(drive.Letter, out var current) is not (0 or 1201) || !IsDrivePath(current) ||
            !current.Equals(drive.Remote, StringComparison.OrdinalIgnoreCase))
            throw new IOException("That mapping has changed. Refresh to see the current drives.");
    }

    internal static void Disconnect(Mapping drive)
    {
        CheckMapping(drive);
        var code = WNetCancelConnection2(drive.Letter, 0, false);
        if (code is 2401 or 2404) throw new IOException("Close files and Explorer windows using this drive before disconnecting.");
        if (code != 0) throw new Win32Exception(code);
    }
}
