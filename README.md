# Nearline

**Send files, folders and text across your home network.** Open Nearline on two devices, click **Ready** on each, and drop a file onto the other device. Your data travels directly between them. No cloud account or relay is required.

[**Download for Windows x64**](https://github.com/EhosanurRahmanRomi/nearline/releases/download/v1.6.0/Nearline-Setup-x64.exe) · [**Download for Android**](https://github.com/EhosanurRahmanRomi/nearline/releases/download/v1.6.0/Nearline-Android.apk) · [Release notes and checksums](https://github.com/EhosanurRahmanRomi/nearline/releases/tag/v1.6.0) · [User guide](docs/GUIDE.md)

![Nearline on Windows sending field recordings and receiving lab notes, with the destination, transfer speed and time remaining visible](docs/screenshots/transfers.png)

*The screenshots show the Windows app with sample devices and files. The speed readings illustrate the interface and do not represent a benchmark.*

## Send your first file

1. Connect both devices to the same **trusted private network**. Install Nearline and keep it open on both.
2. Click **Ready** on each device. The only available peer is selected automatically. If several appear, choose one under **Devices**.
3. Drop files onto the Windows window or use **Choose files**. Find the result in **Downloads → Nearline**, or choose a different receive folder in settings.

> [!IMPORTANT]
> **Ready automatically accepts files and text.** Discovery is unauthenticated. Use a network you trust, check device IDs on both screens before sharing a drive, and go offline when finished. Ready alone never shares a drive.

| Capability | Windows 1.6.0 | Android 1.0.0 |
| --- | --- | --- |
| Send and receive individual files, links and notes | Yes | Yes |
| Choose a receive folder, discover devices or connect by IP | Yes | Yes |
| Drop a whole folder, including empty subfolders | Windows to Windows | — |
| Test upload speed and select the fastest stream count | Windows to Windows | — |
| Browse a shared drive or mount it in File Explorer | Windows to Windows | — |
| Requirements | Windows 10 build 19041+ or Windows 11, x64 | Android 10+, app in foreground |

## Browse a laptop from your desktop

On the source PC, choose **Drives**, verify the recipient ID and select **Share C:**. Accept the invitation on the other PC. Browse in Nearline immediately, or install the optional signed Dokan driver on the receiver to get a drive letter under **This PC**.

[![A shared drive showing free space, folder navigation, a selected folder and an ongoing transfer](docs/screenshots/drives.png)](docs/GUIDE.md#see-the-other-pcs-drive-in-file-explorer)

**Back** restores your selection, filter and scroll position. Click a breadcrumb to jump up the tree, use **Ctrl+F** to filter the current folder, then copy selected items to your receive folder. File Explorer reads requested blocks on demand. The original drive stays read-only through Nearline.

The separate [advanced Windows SMB mode](docs/GUIDE.md#advanced-windows-smb-mapping-with-write-access) can change or delete originals. It requires Windows credentials and stays active after closing Nearline. Stop it explicitly on the host.

## Pass a link between screens

Open **Share text**, paste a URL or note, then choose **Send text**. Copy it on the other device. The inbox lasts for the current session and accepts up to 32 KB of UTF-8 per message.

![Share text with a draft message, destination selector and a received link ready to copy](docs/screenshots/share-text.png)

## How transfers work

- [Discovery and identity](Nearline.Core/LanSession.cs) use IPv4 beacons on UDP 43871. Transfers use TLS on TCP 43871. The sender checks the certificate against the discovered fingerprint. A network peer can impersonate a device during discovery.
- [Large files](Nearline.Core/FileTransfer.cs) can use up to four connections between Windows PCs. **Test speed** compares one, two and four streams in memory. The fastest result applies to subsequent large uploads to that peer in the Ready session.
- [Folders](Nearline.Core/FolderPlan.cs) stream without a ZIP step. The receiver stages incoming data, handles name collisions and publishes completed items. Windows uses Brotli for blocks that compress well.
- [Drive sharing](Nearline.Core/DriveSession.cs) uses short-lived invitations and directory entries scoped to a view. [The Explorer bridge](Nearline.Desktop/ExplorerDrive.cs) serves read-only file operations through Dokan.

File progress uses original file bytes. Wi-Fi signal, shared airtime, storage and compression all affect the reading. See [measuring speed](docs/GUIDE.md#measure-your-network-speed) and [connection troubleshooting](docs/GUIDE.md#if-the-other-pc-does-not-appear).

## Build and test

On Windows with the .NET 10 SDK, run these commands from the repository root.

```powershell
dotnet build .\Nearline.Desktop\Nearline.Desktop.csproj -c Release
dotnet run --project .\CoreChecks\Nearline.Checks.csproj -c Release
dotnet run --project .\tests\ShareTests.csproj -c Release
```

The checks create temporary test data under `work/`. They use local test clients. [Build the installer or Android app](docs/GUIDE.md#build-the-app) and [run the Explorer tests](docs/GUIDE.md#explorer-tests) for the driver-dependent paths.

| Directory | Contents |
| --- | --- |
| [Nearline.Core](Nearline.Core) | C# transport, discovery, storage, throughput tests and drive protocol |
| [Nearline.Desktop](Nearline.Desktop) | WPF interface, transfer queue and Windows integration |
| [android](android) | Native Java client, Android storage integration and APK build script |
| [installer](installer) | Inno Setup project, verified driver download and [third-party notices](installer/Licenses/Components.txt) |
| [CoreChecks](CoreChecks) · [tests](tests) · [DriveChecks](DriveChecks) | Transfer, invitation, navigation and mounted-drive checks |

To report a problem, include the app versions, operating systems, transfer direction and steps to reproduce it. Please remove device IDs, personal filenames and network addresses from reports.
