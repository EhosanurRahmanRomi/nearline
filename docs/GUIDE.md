# Nearline user guide

Nearline shares files and plain text directly between Windows PCs and Android phones on the same home network. The Windows x64 setup includes the .NET desktop runtime. The Android APK supports Android 10 and later.

[Download Nearline](https://github.com/EhosanurRahmanRomi/nearline/releases/tag/v1.7.0) · [Connect two PCs with Extreme mode](#extreme-mode) · [Open a drive in Explorer](#see-the-other-pcs-drive-in-file-explorer) · [Test speed](#measure-your-network-speed)

## Send a file

1. Install Nearline on both devices and connect them to the same home Wi-Fi.
2. Open Nearline and select **Ready** on both devices. If Windows Firewall prompts you, allow Nearline on **Private networks** for your trusted home connection. Keep the Android app open during transfers.
3. Wait for the other device to appear under **Devices**. On Windows, drag files from File Explorer into the drop box. **Choose files** works on either platform. Nearline selects the other device automatically when it is the only one available. With several Ready devices, select a destination first.
4. Check **Transfer activity** for delivery. Both devices can send and receive at the same time.

Windows shows the current speed and estimated time left on each active transfer. Speed is calculated over the last four seconds of file progress. The completed row shows the average rate and elapsed time. MB/s measures megabytes per second and Mb/s measures megabits per second. Each megabyte equals eight megabits.

Windows 1.2 and later use two encrypted connections for files starting at 32 MiB and up to four starting at 128 MiB. Each free connection takes the next block of the file. Nearline can also send to Windows 1.1 over two connections and to Windows 1.0 or Android 1.0 over one. The receiver publishes one file after all blocks arrive.

Files arrive in the **Nearline** folder inside **Downloads** by default. Use **Change folder** in Nearline settings or in the Android **Receive folder** card to choose a different destination. A duplicate filename gets a suffix such as ` (1)`. You can send an installer or a standalone executable as a file.

## Extreme mode

Install the Windows 1.7 build on **both PCs**. Finish any transfers and disconnect shared drives first. Extreme mode takes the place of Ready for this session. Joining a hotspot can disconnect the second laptop from its usual Wi-Fi.

![Extreme mode. The host controls are on the left and the code entry box is on the right.](screenshots/extreme.png)

1. On one laptop open **Extreme mode**. Leave **5 GHz** selected and click **Turn on hotspot**. This uses [Windows per-session hotspot settings](https://learn.microsoft.com/en-us/uwp/api/windows.networking.networkoperators.networkoperatortetheringsessionaccesspointconfiguration?view=winrt-26100) on Windows 11 24H2 or later with compatible hardware. Windows shares the host’s internet connection and prioritizes the hotspot, which can affect the host’s usual Wi-Fi. The temporary settings leave the saved hotspot configuration intact.
2. On the other laptop open **Extreme mode → Connect with Wi-Fi**, type the 12-character code shown on the first screen and click **Connect**. You can include spaces. Keep the code private. The host waits five minutes for the initial pairing.
3. After pairing, either PC can send files, folders and text. For a drive, select **Drives → Share C:** on the PC holding the files. The paired PC accepts a read-only drive automatically unless you clear the checkbox in Extreme mode. Your own drive stays private until you explicitly share it. File Explorer integration requires Dokan on the receiver.
4. Try **Test speed** once from each PC, one at a time. It compares one, two and four upload streams for large transfers. For a fair comparison, copy the same large file in each mode. Explorer uses separate, buffered reads. For bulk transfers try **Copy to this PC** or drag and drop. Actual speed depends on both adapters, distance, interference and storage.
5. Use **Stop hotspot** or **End session** when done. Nearline stops a hotspot that it created. If Windows remains on a different Wi-Fi network, reconnect to your usual one in **Wi-Fi settings**.

| Waiting for the second PC | Paired and ready to transfer |
| --- | --- |
| [![Example code shown on the host](screenshots/pairing.png)](screenshots/pairing.png) | [![Connected device, direct route and speed test](screenshots/connected.png)](screenshots/connected.png) |

The pictures show sample data. Use the code on your own host screen. It also serves as the Wi-Fi password for a hotspot created by Nearline, so keep it out of screenshots and issue reports.

### Other connection options

- **Offline · Wi-Fi Direct** creates a local access point on compatible Windows adapters without sharing internet. Windows picks the band. Turn off Windows Mobile hotspot first. [Microsoft Wi-Fi Direct desktop sample](https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/WiFiDirectLegacyAP)
- **Existing hotspot** uses Mobile hotspot already running on the host. On the other PC, join that network in Windows with its usual Wi-Fi password. Check **Use current Wi-Fi** in Nearline, enter the separate Nearline code and click **Connect**. The hotspot stays on after Nearline exits.
- If automatic Wi-Fi connection fails with a Nearline-created network, join the displayed network in Windows using the code without spaces as its password. Then check **Use current Wi-Fi**, enter the same code and click **Connect**. If pairing times out, check that Windows Firewall allows Nearline on the hotspot connection on both laptops.

In Extreme mode, Nearline binds to the selected IPv4 interface and uses TCP 43871 without UDP discovery. The joining PC contacts the hotspot host. Both prove possession of the code using HMAC-SHA256 over the two TLS certificate fingerprints and a role label. Each side pins one peer for the session. Starting a new session generates a new code. Ordinary Ready mode still uses LAN discovery. Existing Windows SMB shares are managed separately.

## Send a folder

Install Windows version 1.3 or later on both PCs. Select **Ready** on each one. Drop a folder from Explorer or click **Choose folder**. Nearline sends nested files and empty folders directly without creating a ZIP. Each folder appears as one transfer with speed and time remaining. The receiver saves it under a unique name once the whole folder arrives.

The transfer copies file contents and folder structure. The transfer stops if a file cannot be read. A locked file, a change in file length, a junction or a symbolic link can stop delivery. Close applications using those files and retry. Each folder supports up to 250,000 items and relative paths up to 2,048 characters. Windows file permissions, alternate data streams and timestamps are not copied. Android 1.0 supports individual files and text.

## Improvements in Windows 1.4

Use 1.4 or later on both Windows PCs for compression. Large files use lossless Brotli compression on blocks that benefit. Already compressed data passes through unchanged when compression would save less than about 3%. Nearline combines small folder writes before sending. Older devices still use their existing stream format. The transfer row measures progress in original file bytes, so a highly compressible file can show a higher rate than the network test.

If Windows locks a completed download, Nearline retries the final move for about eight seconds. If Windows still blocks the move, the app keeps the complete item under its original name in a uniquely named `.nearline-….part` folder and displays the location. Open the receive folder and move the item out when the lock is gone. Leave staging folders alone while a transfer is active.

The **Devices** card shows the link rate Windows reports for the local adapter. The link rate is in megabits per second (Mbps). A 50 MB/s transfer requires more than 400 Mbps of link capacity once overhead is included. Wi-Fi signal quality, shared airtime, the other device and disk speed all affect actual throughput. **Test speed** measures upload to the selected peer using temporary data in memory. Run it from the sending PC to choose the fastest stream count in that direction.

## See the other PC's drive in File Explorer

Install Nearline 1.6 or later on both Windows PCs. On the receiver leave **Enable a read-only drive in File Explorer** selected in Setup. Approve the signed Dokan installer once. If you skipped it, select **Drives → Enable File Explorer drive** on the receiver. No driver is required to offer a drive or browse in the app.

1. Select **Ready** on both laptops. On the laptop with the files, select **Drives**, confirm the recipient ID and click **Share C:**.
2. Click **Accept** on the other laptop. Open **File Explorer → This PC → Devices and drives**. Your new disk appears as **Nearline C - computer name** with a free drive letter and a storage bar. **Open in Explorer** opens the folder you are browsing.
3. Read or copy visible files. Explorer reads file blocks on demand. Windows shows its own copy dialog during Explorer copies. The Nearline drive is read-only, and copies on your own disk are editable. Keep both devices awake and Nearline Ready. **Disconnect**, **Stop sharing**, or going offline ends this Nearline mount.

### Navigation and progress

**Back** and **Forward** restore folder history, selection, filter and list position. Use Alt + Left, Alt + Right or mouse side buttons. **Up** or Alt + Up opens the parent. Backspace returns to the previous location. Click a segment of the path to jump to it. Use **Ctrl + F** to filter the current folder, Escape to clear the filter and F5 to refresh. Explorer can cache the directory listing for about six seconds.

Use Ctrl or Shift to select multiple items and click **Copy to this PC**. Nearline copies to the configured receive folder. The bottom bar stays visible on all pages with current progress, speed and estimated time left. Click **Details** for activity or **Cancel** for an in-app drive copy. While copying in Nearline 1.6 you can continue navigating. Explorer reads display current activity on the Drives page. Windows manages Explorer copy progress and cancellation.

The two modes are independent. A previous Windows SMB share stays active until you stop it separately or restart the host. **Stop Windows share** is available on the Drives page. Windows sign-in and writable SMB mapping are under **Advanced**.

Explorer integration uses [DokanNet](https://www.nuget.org/packages/DokanNet/2.3.0.3) and the [Dokan 2.3.1 x64 driver](https://github.com/dokan-dev/dokany/releases/tag/v2.3.1.1000). The installer includes the unmodified signed MSI. Setup and the app check its SHA-256 before starting installation. See [installer/Licenses](../installer/Licenses) for license information. The driver can be removed separately from Installed apps.

## Share a drive inside Nearline

Install Nearline 1.5 or later on both Windows PCs. This option uses the existing encrypted Nearline connection and works without a Windows network password, drive driver or administrator prompt.

1. Click **Ready** on both PCs. If several devices are available, select the recipient under **Transfers**.
2. On the PC holding the files, open **Drives**. Check that the other laptop's ID matches the one shown next to the recipient. Select the local drive and click **Share C:** or the corresponding drive letter.
3. On the receiving PC, check the sender's ID and click **Accept**. Click **User folder** for the sender's Windows profile. Double-click a folder to browse it. Select files or folders and click **Copy to this PC** to save them in your receive folder.
4. Use **Transfers** to see progress. Click **Stop sharing** on the host or **Disconnect** on the receiving PC to end the session. Going offline or closing either app also ends the session.

This view allows the selected recipient to browse and copy readable, visible files on the offered drive. The source stays read-only. Windows permissions apply. Hidden files, system items, dot-prefixed names and reparse points such as junctions are excluded, including inside copied folders. The receiver can keep copies it has already downloaded. Invitations expire after 70 seconds. The host opens the connection to the selected device, validates its certificate, and uses directory item numbers scoped to each view. The recipient cannot supply a local path. Device discovery is unauthenticated, so check both device IDs before sharing. Use only on a trusted LAN.

The separate Windows share can stay active even when a Nearline session ends. Use **Stop Windows share** if you previously turned it on and no longer need it.

GitHub references reviewed for the design include [LocalSend's protocol](https://github.com/localsend/protocol/blob/main/README.md) for local discovery and device identity, [KeibiDrop](https://github.com/KeibiSoft/KeibiDrop) for on-demand copies, [Upgopher](https://github.com/wanetty/upgopher) for read-only browsing and [SSHFS-Win](https://github.com/winfsp/sshfs-win) for comparison with driver-based mapping.

## Advanced Windows SMB mapping with write access

Expand **Drives → Advanced** to use this option on your own trusted network. A mapped drive changes the original files, including deletions. **Ready** alone never shares a drive.

1. On the PC holding the files, open **Drives**. Use **Network settings** to mark your trusted home connection Private. In **Sharing settings**, enable **File and printer sharing** under Private networks. Leave password-protected sharing on. If Ready stops finding devices after switching profiles, allow Nearline on Private networks in Windows Firewall.
2. Choose a local drive such as `C:\`. Click **Share drive**, review the warning and approve Windows PowerShell with the same Windows administrator account. Note the address shown next to **This PC**.
3. On the other PC open **Drives**. Ready fills in the selected PC’s address when available. You can also type it directly. Compare the address to the sharing PC and click **Map as**. Nearline picks a free drive letter and opens File Explorer. If needed, select **Ask for sign-in** and enter the sharing PC’s account and password in Windows. A Windows Hello PIN is local to its PC.
4. Save and close open files. **Disconnect** removes the local mapping. **Stop sharing** on the host ends access. Closing Nearline or going offline leaves Windows sharing active. Signing out clears the mapping. Restarting the host clears its temporary share. Stop sharing before uninstalling.

Repeat with the PCs reversed to work in both directions. Windows file permissions still apply. The share is available to the host account over reachable network interfaces, so treat the account password as sensitive. Selecting a device in Nearline does not restrict the share to that computer. The app never changes your firewall, network profile or file permissions. A local administrator account, Windows SMB services, a Private home network and a usable Windows network sign-in are required on the sharing PC.

The host creates one [temporary encrypted SMB share](https://learn.microsoft.com/en-us/powershell/module/smbshare/new-smbshare?view=windowsserver2025-ps) named `NearlineDrive`. The client calls [Windows drive mapping](https://learn.microsoft.com/en-us/windows/win32/api/winnetwk/nf-winnetwk-wnetaddconnection3w) and uses the Windows credential dialog. Nearline never stores your account password. Explorer handles file operations and their speed display. Nearline’s own speed controls apply to the Transfers page.

Related projects reviewed include [Windows Folder Exposer](https://github.com/TABARC-Code/windows-folder-exposer), [map-network-drive](https://github.com/KieraKujisawa/map-network-drive) and [NeoSSHWinManager](https://github.com/gregorkrebs/neosshwinmanager). See also [Windows file sharing help](https://support.microsoft.com/en-us/windows/experience/connectivity-networking/file-sharing-over-a-network-in-windows).

## Measure your network speed

With both Windows PCs running Nearline 1.2 or later and Ready, select **Test speed** under **Devices** on the sending PC. Nearline uses generated data to measure the upload rate with one, two and four encrypted connections. It discards the data in memory and shows the best result in MB/s. Hover over the result to compare all three rates.

The fastest measured connection count applies automatically to future uploads of at least 32 MiB to that device at that address during the current Ready session. Repeat the test from the other PC to measure the reverse direction. Starting a file transfer cancels a test in progress. Test results measure the network and encryption path. File transfer speeds also depend on storage performance.

## Share a link or note

Open **Share text**, type or paste a message, then select **Send text**. Open **Share text → Received text** on the other device to read or copy the message. Each message can contain up to 32 KB of UTF-8 text. The inbox is kept for the current app session.

Use **Ready** only on a trusted home network. Ready accepts incoming files automatically. Click **Go offline** to stop accepting connections and cancel transfers in progress. Drop a file again to retry an interrupted transfer.

## If the other PC does not appear

Keep both PCs Ready on the same home network. A guest network may isolate the PCs. If discovery is unavailable, use **Connect by IP** and enter the other PC’s IPv4 address shown in its Nearline settings. If Windows Firewall is blocking Nearline, allow the app on the home network’s Private profile. [Windows Firewall guidance](https://support.microsoft.com/en-us/windows/security/firewall/risks-of-allowing-apps-through-windows-firewall)

## Build the app

For a complete walkthrough see [Contributing](../CONTRIBUTING.md). On Windows, `.\build.ps1 -Test -Installer` builds the solution, runs local checks and puts a new setup executable and checksums under `artifacts/`. Use `.\android\build.ps1 -Development` for a separate Android test package. The commands below show the individual build steps.

Use the .NET 10 SDK on Windows and Inno Setup 7 to build the installer. From this directory, run the following in PowerShell with `ISCC.exe` available on PATH.

```powershell
.\installer\Get-Dokan.ps1
dotnet clean .\Nearline.Desktop\Nearline.Desktop.csproj -c Release
dotnet publish .\Nearline.Desktop\Nearline.Desktop.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o .\publish
ISCC.exe .\installer\Nearline.iss
```

The download script checks the SHA-256 and Authenticode signature of the pinned Dokan MSI without running it. The installer is written to `installer/Output`. It uses a per-user installation and adds a Start menu entry. The app data and chosen receive folder are kept outside the installation directory.

Run `dotnet run --project .\tests\ShareTests.csproj -c Release` from this directory on Windows to exercise invitations, selection checks, file copies, folder copies and cancellation on loopback. The tests generate their own sample data under `work/quicktests`. They use no real C: drive share or external peer.

The native Android app builds with JDK 17, Android SDK Platform 35 and Android SDK Build Tools 35. From this directory, set the variables below to the JDK root, the path to android.jar and the build-tools directory. Run the PowerShell build script. The default output is unsigned. Add `-KeyStore` and set `NEARLINE_APK_PASSWORD` to produce an installable signed APK.

```powershell
.\android\build.ps1 -Jdk $jdk -PlatformJar $androidJar -BuildTools $buildTools -Out .\Nearline-Android.apk
```

## Explorer tests

With Dokan installed, run `dotnet run --project DriveChecks/qa/MountChecks.csproj -c Release` to exercise a temporary read-only test disk from two local clients. Run `dotnet run --project DriveChecks/ui/UiTests.csproj -c Release` to exercise navigation, selection, scroll position, progress and teardown. The fixtures live under `work/mount` in the working directory. Neither test offers your actual C: drive.

## Network design

In ordinary Ready mode, each device sends IPv4 discovery beacons on UDP 43871 and listens for TLS connections on TCP 43871. Files use bounded streaming over TLS. Text uses the same encrypted connection and a length-bounded UTF-8 payload. The sender verifies the destination certificate against the discovered fingerprint. Discovery is unauthenticated, and Ready is intended for a trusted LAN. The receiver acknowledges delivery after closing the file and moving it into place. Manual IP discovery uses the same TCP listener. [Extreme mode](#extreme-mode) uses the temporary session code and a direct TCP connection instead of UDP discovery.

[LocalSend protocol reference](https://github.com/localsend/protocol/blob/main/README.md) · [LocalSend Kotlin](https://github.com/mouse233/localsend-kotlin) · [Warpinator for Android](https://github.com/slowscript/warpinator-android) · [Android storage guidance](https://developer.android.com/training/data-storage/shared/documents-files) · [Microsoft .NET publishing guidance](https://learn.microsoft.com/en-us/dotnet/core/deploying/)
