# How Nearline works

Nearline has two native clients. Windows uses WPF and a C# transport library. Android uses Java and Android platform APIs. Both operate on the local network. A new contributor can build the clients without a hosted service, API credentials or the original author's signing keys. See [Contributing](../CONTRIBUTING.md) for the build commands.

## Where to make a change

| Feature | Windows | Android |
| --- | --- | --- |
| App lifecycle and interface | [App](../Nearline.Desktop/App.xaml.cs), [window layout](../Nearline.Desktop/MainWindow.xaml), [events](../Nearline.Desktop/MainWindow.xaml.cs), [progress](../Nearline.Desktop/TransferRow.cs) | [MainActivity](../android/src/com/nearline/transfer/MainActivity.java) |
| Peer discovery, sessions and text | [LanSession](../Nearline.Core/LanSession.cs), [LanAddresses](../Nearline.Core/LanAddresses.cs) | [LanService](../android/src/com/nearline/transfer/LanService.java) |
| Protocol and certificates | [Wire](../Nearline.Core/Wire.cs), [DeviceIdentity](../Nearline.Core/DeviceIdentity.cs) | [Protocol](../android/src/com/nearline/transfer/Protocol.java), [Identity](../android/src/com/nearline/transfer/Identity.java) |
| Files and storage | [FileTransfer](../Nearline.Core/FileTransfer.cs), [ReceivedFile](../Nearline.Core/ReceivedFile.cs), [FolderPlan](../Nearline.Core/FolderPlan.cs) | [TransferStorage](../android/src/com/nearline/transfer/TransferStorage.java) |
| Extreme mode | [UI lifecycle](../Nearline.Desktop/MainWindow.Extreme.cs), [host](../Nearline.Desktop/DirectWifi.cs), [join](../Nearline.Desktop/WifiJoin.cs), [pairing](../Nearline.Core/ExtremeLink.cs) | Windows only |
| Drives | [Drive UI](../Nearline.Desktop/MainWindow.Sharing.cs), [protocol](../Nearline.Core/DriveSession.cs), [catalog](../Nearline.Core/DriveCatalog.cs), [Explorer mount](../Nearline.Desktop/ExplorerDrive.cs) | Windows only |

## Connections and protocol version 1

**Ready** starts a TCP listener and exchanges IPv4 broadcasts on UDP 43871. An announcement includes the device name, port, certificate fingerprint, Ready status and protocol version. Manual IP connections use a TCP hello. LAN announcements are unauthenticated. Use this mode only on trusted networks.

**Extreme mode** skips broadcast discovery. The host creates a fresh session code. The joining PC uses the host’s address on the hotspot network. Both sides bind to the selected local IPv4 address. The `extreme-1` handshake uses role-specific HMAC-SHA256 proofs over both TLS certificate fingerprints. Each side pins one peer identity for the session. A new session generates a new code. Keep the code out of logs.

**Framing** uses TLS over TCP, normally port 43871. Each control message starts with a four-byte big-endian length followed by UTF-8 JSON. Both clients limit a header to 16 KiB. The payload follows the negotiated operation. Preserve the JSON field names and defaults on the wire. Check both clients when changing `Request`, `Reply`, `Announcement` or protocol version.

| Operation | Behavior to preserve |
| --- | --- |
| `hello`, `extreme-1` | Establish the peer identity and check versions before making it available in the interface. |
| `send`, `folder`, `join` | Negotiate a file or folder, attach extra streams to the same transfer and wait for completion. Keep the single-stream file path for Android. |
| `text` | Exchange bounded UTF-8 text. Display the received content without opening links or executing it. |
| `speed-v1` | Time acknowledged uploads with one, two and four streams. [SpeedTest](../Nearline.Core/SpeedTest.cs) remembers the fastest result for the peer in this session. |
| `drive-offer-1` | A local user offers a drive to one recipient. The listener can accept the offer and browse the granted view. |

## Following a file

1. The interface selects a peer and calls `SendAsync` or `SendFolderAsync`. A folder has an entry plan with names, sizes and parent relationships. Validate relative names and reject paths outside the selected tree.
2. Windows can negotiate compression and multiple connections. Parallel transfers start at 32 MiB and use at most four streams. The sender checks the receiver’s TLS fingerprint. Extra streams must belong to the pending transfer.
3. The receiver stages the data, handles duplicate names, then acknowledges the saved item. On a cancellation, remove only incomplete staging data. A previously completed file must survive a failed retry.
4. Use [CoreChecks](../CoreChecks/Program.cs) for content integrity, partial transfers, Unicode, folder structure and name collisions. [ShareTests](../tests/Program.cs) covers pairing, extra devices, invitations, revocation and read errors.

## Drives and performance

The catalog resolves drive entries on the source machine. Requests use item IDs and revisions. Keep checks for stale selections, file changes, hidden items and reparse points. Explorer access through Dokan is read-only. Disconnecting ends the mount.

**Copy to this PC** uses the file transfer engine. **Explorer** uses byte-range requests. On sequential reads the Windows bridge batches up to eight 512 KiB blocks and prefetches another group. Read responses must be consumed in order, including errors, before another command uses the same stream. Run the [latency comparison](../tools/DriveBench/Program.cs) for this path. Its in-process timing cannot predict radio throughput.

The [advanced Windows SMB option](../Nearline.Desktop/WindowsDrives.cs) uses separate Windows credentials and operating system shares. It can permit writes and can remain active after a Nearline session ends. Never enable it as a side effect of pairing.

## Identity and local data

- Windows stores the receive path and a per-user protected transport identity under `%LOCALAPPDATA%\Nearline`. Each device creates its own identity. Android uses Android Keystore and private preferences.
- The APK signing key is separate from device identities. Contributors can sign a development APK with their own key. The Windows build does not require a signing certificate.
- Do not commit real transfer contents, identities, test keystores, pairing codes, Wi-Fi profiles or connection logs. The [showcase renderer](../tools/Showcase/Program.cs) uses sample data for public screenshots.
