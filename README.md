# Nearline

[![Nearline for Windows. Extreme mode pairs two PCs over a direct Wi-Fi connection.](docs/screenshots/extreme-cover.png)](docs/GUIDE.md#extreme-mode)

[**Download Windows 1.9.1 · x64**](https://github.com/EhosanurRahmanRomi/nearline/releases/download/v1.9.1/Nearline-1.9.1-Setup-x64.exe) &nbsp; · &nbsp; [**Android 1.0 · APK**](https://github.com/EhosanurRahmanRomi/nearline/releases/download/v1.7.0/Nearline-Android.apk) &nbsp; · &nbsp; [Release notes and checksums](https://github.com/EhosanurRahmanRomi/nearline/releases/tag/v1.9.1) &nbsp; · &nbsp; [User guide](docs/GUIDE.md)

Nearline sends files and text directly between devices. Drop a folder onto a second Windows PC, browse its files in Explorer, or send a link from your Android phone. Your data stays on the local connection. No cloud account is required.

**Build your own version** &nbsp; · &nbsp; [Download the source](https://github.com/EhosanurRahmanRomi/nearline/archive/refs/heads/main.zip) &nbsp; · &nbsp; [Contribute](CONTRIBUTING.md) &nbsp; · &nbsp; [Architecture and protocol](docs/ARCHITECTURE.md) &nbsp; · &nbsp; [MIT license](LICENSE)

## What’s new in Windows 1.9.1

- **Share Desktop** opens the host’s actual Desktop, including a OneDrive-backed Desktop.
- One approval opens a writable File Explorer drive without a Windows username or password.
- Ready mode can keep a recently discovered peer visible by verifying its identity over TCP when broadcasts stop. **Connect by IP** is now available on the Drives screen.

## Connect directly with Extreme mode

**One laptop hosts. The other joins. Either one can send.** Install the latest Nearline on both PCs and open **Extreme mode**. You can skip the usual Ready step.

| 1 · Start a hotspot | 2 · Enter the code | 3 · Send or browse |
| --- | --- | --- |
| [![Hotspot and connection options](docs/screenshots/extreme.png)](docs/screenshots/extreme.png) | [![A temporary pairing code on the host PC](docs/screenshots/pairing.png)](docs/screenshots/pairing.png) | [![The paired PC with buttons for files, drives, text and a speed test](docs/screenshots/connected.png)](docs/screenshots/connected.png) |
| On the first PC, select **Turn on hotspot**. | On the second PC, enter the host’s 12-character code and click **Connect**. | Choose **Send files**, **Drives** or **Share text**. |

**Choose the link that fits your setup.** The 5 GHz option uses a compatible Windows 11 24H2 or newer host and shares its internet connection. Away from a router, choose **Offline · Wi-Fi Direct** and Windows selects the band. Already running a Windows hotspot? Choose **Existing hotspot**. [See the connection guide](docs/GUIDE.md#extreme-mode).

**Check the speed on your own hardware.** Compare the same file over your router and hotspot. **Test speed** tries one, two and four upload streams for large transfers. File Explorer uses a separate read path that now requests up to eight blocks together to reduce waiting between reads.

*Screenshots use sample devices, a demonstration code and illustrative transfer readings.*

## Send over your home network

1. Connect both devices to the same **trusted private network**. Install Nearline and keep it open on both.
2. Click **Find nearby PCs** on Windows or **Ready** on Android. The only available peer is selected automatically. If several appear, choose one under **Devices**.
3. Drop files onto the Windows window or use **Choose files**. Find the result in **Downloads → Nearline**, or choose a different receive folder in settings.

![Nearline on Windows sending field recordings and receiving lab notes, with the destination, speed and time remaining visible](docs/screenshots/transfers.png)

> [!IMPORTANT]
> **Ready automatically accepts files and text.** Discovery is unauthenticated. Use a network you trust, check device IDs on both screens before sharing a drive, and go offline when finished. Ready alone never shares a drive.

### Platform support

| Capability | Windows 1.9.1 | Android 1.0.0 |
| --- | --- | --- |
| Send and receive individual files, links and notes | Yes | Yes |
| Choose a receive folder, discover devices or connect by IP | Yes | Yes |
| Drop a whole folder, including empty subfolders | Windows to Windows | — |
| Test upload speed and select the fastest stream count | Windows to Windows | — |
| Browse a shared drive or mount it in File Explorer | Windows to Windows | — |
| Approve two-way editing in File Explorer | Windows to Windows | — |
| Extreme mode with a temporary hotspot and pairing code | Windows to Windows | — |
| Requirements | Windows 10 build 19041+ or Windows 11, x64 | Android 10+, app in foreground |

## Browse a laptop from your desktop

On the source PC, choose **Drives**, verify the recipient ID and select **Share C:**. In Ready mode, accept the invitation on the other PC. In Extreme mode, the paired PC automatically accepts read-only drives by default. You can turn this off. Starting a session never shares your own drive.

Browse in Nearline immediately, or install the optional signed Dokan driver on the receiver to get a drive letter under **This PC**.

[![A shared drive showing free space, folder navigation, a selected folder and an ongoing transfer](docs/screenshots/drives.png)](docs/GUIDE.md#see-the-other-pcs-drive-in-file-explorer)

**Back** restores your selection, filter and scroll position. Click a breadcrumb to jump up the tree, use **Ctrl+F** to filter the current folder, then copy selected items to your receive folder. File Explorer reads requested blocks on demand. The original drive stays read-only through Nearline.

## Edit files on both PCs

Open **Drives** and click **Open other PC’s files**. Click **Allow edits** or **Share Desktop** on the owner PC. File Explorer opens on the requesting laptop without a Windows username or password. Repeat from the other PC for two-way access. Windows file permissions still apply, and **Stop sharing** revokes access on the owner PC.

[![Nearline's shared files screen with the Windows Explorer actions, local folder and quick guide](docs/screenshots/writable-drive.png)](docs/GUIDE.md#edit-files-in-windows-explorer)

## Pass a link between screens

Open **Share text**, paste a URL or note, then choose **Send text**. Copy it on the other device. The inbox lasts for the current session and accepts up to 32 KB of UTF-8 per message.

![Share text with a draft message, destination selector and a received link ready to copy](docs/screenshots/share-text.png)

## How transfers work

- [Ready mode](Nearline.Core/LanSession.cs) discovers devices with IPv4 beacons on UDP 43871. Transfers use TLS on TCP 43871. The sender checks the certificate against the discovered fingerprint. A network peer can impersonate a device during discovery.
- [Extreme mode](Nearline.Desktop/DirectWifi.cs) binds to the hotspot interface and skips broadcast discovery. A [pairing exchange](Nearline.Core/ExtremeLink.cs) uses the temporary code and both TLS fingerprints to verify the two endpoints. Each side accepts one peer identity for the session.
- [Large files](Nearline.Core/FileTransfer.cs) can use up to four connections between Windows PCs. **Test speed** compares one, two and four streams in memory. The fastest result applies to subsequent large uploads to that peer in the Ready session.
- [Folders](Nearline.Core/FolderPlan.cs) stream without a ZIP step. The receiver stages incoming data, handles name collisions and publishes completed items. Windows uses Brotli for blocks that compress well.
- [Drive sharing](Nearline.Core/DriveSession.cs) uses short-lived invitations and directory entries scoped to a view. [The Explorer bridge](Nearline.Desktop/ExplorerDrive.cs) serves read-only file operations through Dokan.

File progress uses original file bytes. Wi-Fi signal, shared airtime, storage and compression all affect the reading. See [measuring speed](docs/GUIDE.md#measure-your-network-speed) and [connection troubleshooting](docs/GUIDE.md#if-the-other-pc-does-not-appear).

## Build and test

Open [Nearline.slnx](Nearline.slnx) or run the following in PowerShell from the repository root on Windows with the .NET 10 SDK.

```powershell
.\build.ps1 -Test
dotnet run --project Nearline.Desktop -c Release --no-build
```

The checks create temporary test data under `work/`. They use local test clients. [Build the installer or Android app](docs/GUIDE.md#build-the-app) and [run the Explorer tests](docs/GUIDE.md#explorer-tests) for the driver-dependent paths.

Android contributors can build a separate development APK and sign it with a personal test key. The [contributor guide](CONTRIBUTING.md) covers both platforms, screenshots, network diagnostics and release packaging.

| Directory | Contents |
| --- | --- |
| [Nearline.Core](Nearline.Core) | C# transport, discovery, storage, throughput tests and drive protocol |
| [Nearline.Desktop](Nearline.Desktop) | WPF interface, transfer queue and Windows integration |
| [android](android) | Native Java client, Android storage integration and APK build script |
| [installer](installer) | Inno Setup project, verified driver download and [third-party notices](installer/Licenses/Components.txt) |
| [CoreChecks](CoreChecks) · [tests](tests) · [DriveChecks](DriveChecks) | Transfer, invitation, navigation and mounted-drive checks |
| [tools](tools) | Screenshot and icon generators, Wi-Fi checks, transfer counters and the drive benchmark |

## Contributing and license

Nearline's source and documentation are available under the [MIT license](LICENSE). You can modify the project, distribute a fork or [propose changes](CONTRIBUTING.md#submit-a-change). Keep the copyright and license notice with copies. [Third-party components](installer/Licenses/Components.txt) retain their own licenses.

To report a problem, include the app versions, operating systems, transfer direction and steps to reproduce it. Please remove device IDs, personal filenames and network addresses from reports.
