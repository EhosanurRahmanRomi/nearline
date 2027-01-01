using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Nearline.Core;

public sealed record Peer(string Fingerprint, string Name, IPAddress Address, int Port, long SeenAt);
public sealed record IncomingFile(Guid Id, string Name, string From, long Size, bool IsFolder = false);
public sealed record Receipt(string SavedAs);
public sealed record IncomingText(string From, string Text);

public sealed partial class LanSession : IAsyncDisposable
{
    public const int Port = 43871;
    public const int TextLimit = 32 * 1024;
    private static readonly UTF8Encoding TextEncoding = new(false, true);
    private static readonly TimeSpan PeerInterval = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(7);
    private const long PeerExpiryMs = 9_000;
    private const int MaxDiscoveryCandidates = 8;
    private static readonly TimeSpan RecoveryProbeLimit = TimeSpan.FromSeconds(2);
    private volatile string _device;
    private string _folder;
    private readonly X509Certificate2 _certificate;
    private readonly SslStreamCertificateContext _certificateContext;
    private readonly TcpListener _tcp;
    private readonly UdpClient? _udp;
    private readonly int _port;
    private readonly bool _localTest;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _sessionToken;
    private readonly ConcurrentDictionary<string, Peer> _peers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<IPAddress, int> _directPeers = new();
    private readonly ConcurrentDictionary<string, Peer> _recentLanPeers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingStream> _pendingStreams = new();
    private readonly Task _acceptLoop;
    private readonly Task _discoveryLoop;
    private readonly Task _announceLoop;
    private LanAddress[] _networks;
    private readonly ExtremeLink? _direct;
    public IPAddress? DirectAddress => _direct?.Local;
    public bool IsPaired(Peer peer) => _direct?.Matches(peer.Fingerprint) == true && IsLocal(peer.Address);
    private LanAddress[] Interfaces() => LanAddress.Active()
        .Where(n => _direct is null || n.Address.Equals(_direct.Local)).ToArray();

    private TcpClient CreateConnection()
    {
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            if (_direct is not null) client.Client.Bind(new IPEndPoint(_direct.Local, 0));
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    public string Fingerprint { get; }
    public NetworkLink? LinkTo(Peer peer) =>
        Volatile.Read(ref _networks).FirstOrDefault(network => network.Includes(peer.Address))?.Link;
    public IPAddress? LocalAddressFor(Peer peer) =>
        Volatile.Read(ref _networks).FirstOrDefault(network => network.Includes(peer.Address))?.Address;
    public static string LocalAddressLabel() => LanAddress.Active().FirstOrDefault()?.Address.ToString() ?? "No IPv4 connection";
    public static bool IsOtherLanAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address) ||
            address.GetAddressBytes()[0] is 0 or >= 224) return false;
        var active = LanAddress.Active();
        return active.All(network => !network.Address.Equals(address) && !network.Broadcast.Equals(address)) &&
            active.Any(network => network.Includes(address));
    }
    public event Action<IncomingFile>? Receiving;
    public event Action<IncomingFile, long>? ReceiveProgress;
    public event Action<IncomingFile, string?, string?>? ReceiveFinished;
    public event Action<IncomingText>? TextReceived;
    public void SetReceiveFolder(string path) => Volatile.Write(ref _folder, path);
    public void SetDeviceName(string name) => _device = Wire.DeviceName(name);

    public LanSession(string device, string folder, X509Certificate2 certificate, IPAddress? listen = null,
        int port = Port, bool discovery = true, ExtremeLink? direct = null)
    {
        _direct = direct;
        _networks = Interfaces();
        if (direct is not null)
        {
            listen = direct.Local;
            discovery = false;
        }
        _device = Wire.DeviceName(device);
        _folder = folder;
        _certificate = certificate;
        _sessionToken = _stop.Token;
        _certificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true);
        Fingerprint = DeviceIdentity.Fingerprint(certificate);
        _port = port;
        _localTest = listen is not null && IPAddress.IsLoopback(listen);
        _tcp = new TcpListener(listen ?? IPAddress.Any, port);
        _tcp.ExclusiveAddressUse = true;

        try
        {
            _tcp.Start(24);
            if (discovery)
            {
                _udp = new UdpClient(AddressFamily.InterNetwork);
                _udp.ExclusiveAddressUse = true;
                _udp.EnableBroadcast = true;
                _udp.Client.Bind(new IPEndPoint(listen ?? IPAddress.Any, port));
            }
        }
        catch
        {
            _tcp.Stop();
            _udp?.Dispose();
            _stop.Dispose();
            throw;
        }

        _acceptLoop = Task.Run(AcceptLoopAsync);
        _discoveryLoop = _udp is null ? Task.CompletedTask : Task.Run(DiscoveryLoopAsync);
        _announceLoop = Task.Run(AnnounceLoopAsync);
    }

    public Peer[] Peers()
    {
        var expiredBefore = Environment.TickCount64 - PeerExpiryMs;
        foreach (var entry in _peers)
        {
            if (entry.Value.SeenAt < expiredBefore || !IsLocal(entry.Value.Address)) _peers.TryRemove(entry);
        }
        return _peers.Values.OrderBy(peer => peer.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(peer => peer.Address.ToString(), StringComparer.Ordinal).ToArray();
    }

    public async Task<Peer> ConnectAsync(IPAddress address, int port = Port)
    {
        if (_direct is not null)
            throw new IOException("Exit Extreme mode before connecting by IP.");
        if (!IsLocal(address) || (!_localTest && Volatile.Read(ref _networks).Any(network => network.Address.Equals(address))))
            throw new IOException("Enter the other PC’s IPv4 address on this local network.");
        var peer = await ProbeAsync(address, port, _sessionToken);
        _directPeers[address] = port;
        return peer;
    }

    public Task<Receipt> SendAsync(Peer peer, string path, Action<long> progress, CancellationToken cancellationToken) =>
        SendItemAsync(peer, path, null, progress, cancellationToken);

    public Task<Receipt> SendFolderAsync(Peer peer, FolderPlan plan, Action<long> progress, CancellationToken cancellationToken) =>
        SendItemAsync(peer, plan.Root, plan, progress, cancellationToken);

    private async Task<Receipt> SendItemAsync(Peer peer, string path, FolderPlan? plan, Action<long> progress, CancellationToken cancellationToken)
    {
        if (!IsLocal(peer.Address)) throw new IOException("The destination is no longer on this local network.");
        var name = Path.GetFileName(path);
        if (!ReceivedFile.IsValidName(name)) throw new IOException("This file name cannot be saved on the destination PC.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken, cancellationToken);
        timeout.CancelAfter(ConnectLimit);
        using var connection = CreateConnection();
        using var input = plan is null ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            FileOptions.Asynchronous | FileOptions.SequentialScan) : null;
        var length = plan?.Size ?? RandomAccess.GetLength(input!);
        await connection.ConnectAsync(peer.Address, peer.Port, timeout.Token);
        await using var tls = CreateClientStream(connection, peer.Fingerprint);
        await AuthenticateClientAsync(tls, timeout.Token);
        timeout.CancelAfter(Wire.IdleLimit);
        var largest = plan?.LargestFile ?? length;
        var streamCount = SelectStreamCount(peer, largest);
        var offerPacking = largest >= FileTransfer.PackingThreshold;
        await Wire.WriteAsync(tls, new Request(Wire.Version, plan is null ? "send" : "folder", _device, name, length,
            Parallel: streamCount > 1, Streams: streamCount, Entries: plan?.Entries.Count ?? 0, Packed: offerPacking), timeout.Token);
        var accepted = await Wire.ReadAsync<Reply>(tls, timeout.Token);
        if (!accepted.Ok && plan is not null && accepted.Error == "That file name or transfer request is invalid.")
            throw new IOException("For folders, install Nearline 1.3 or later on both Windows PCs.");
        EnsureAccepted(accepted);

        var streams = new List<Stream> { tls };
        Channel?[] extras = [];
        try
        {
            if (streamCount > 1 && accepted.JoinId is { } joinId)
            {
                var count = accepted.Streams == 0 ? 2 : Math.Min(streamCount, accepted.Streams);
                if (count < 2) throw new IOException("Invalid parallel transfer settings.");
                extras = await Task.WhenAll(Enumerable.Range(0, count - 1)
                    .Select(index => TryJoinAsync(peer, joinId, index, timeout.Token)));
                timeout.Token.ThrowIfCancellationRequested();
                foreach (var channel in extras)
                {
                    if (channel is null) break;
                    streams.Add(channel.Stream);
                }
                await tls.WriteAsync(new byte[] { (byte)streams.Count }, timeout.Token);
            }
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var packed = offerPacking && accepted.Packed;
            if (plan is not null)
                await FolderPlan.CopyAsync(plan.Root, plan.Entries.Count, length, streams, plan, progress, timeout, packed);
            else
                await new FileTransfer(input!, length, true, progress, packed).CopyAsync(streams, accepted.Streams > 1, timeout.Token);
            timeout.CancelAfter(Wire.IdleLimit);
            var receipt = await Wire.ReadAsync<Reply>(tls, timeout.Token);
            EnsureAccepted(receipt);
            return new Receipt(receipt.SavedAs ?? name);
        }
        finally
        {
            foreach (var channel in extras) channel?.Dispose();
        }
    }

    private sealed record Channel(TcpClient Client, SslStream Stream) : IDisposable
    {
        public void Dispose()
        {
            Stream.Dispose();
            Client.Dispose();
        }
    }

    private async Task<Channel> OpenChannelAsync(Peer peer, Request request, CancellationToken token)
    {
        var client = CreateConnection();
        SslStream? stream = null;
        try
        {
            await client.ConnectAsync(peer.Address, peer.Port, token);
            stream = CreateClientStream(client, peer.Fingerprint);
            await AuthenticateClientAsync(stream, token);
            await Wire.WriteAsync(stream, request, token);
            var response = await Wire.ReadAsync<Reply>(stream, token);
            if (!response.Ok && request.Action == SpeedAction)
                throw new IOException("Run Nearline 1.2 or later on both Windows PCs to test speed.");
            EnsureAccepted(response);
            return new Channel(client, stream);
        }
        catch
        {
            stream?.Dispose();
            client.Dispose();
            throw;
        }
    }

    private async Task<Channel?> TryJoinAsync(Peer peer, string joinId, int index, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var request = new Request(Wire.Version, "join", _device, JoinId: joinId, Index: index);
            return await OpenChannelAsync(peer, request, timeout.Token);
        }
        catch (Exception error) when (IsConnectionFailure(error)) { return null; }
    }

    public async Task SendTextAsync(Peer peer, string text, CancellationToken cancellationToken)
    {
        if (!IsLocal(peer.Address)) throw new IOException("The destination is no longer on this local network.");
        var bytes = TextEncoding.GetBytes(text);
        if (bytes.Length is 0 or > TextLimit) throw new IOException("Share up to 32 KB of text at a time.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken, cancellationToken);
        timeout.CancelAfter(ConnectLimit);
        using var connection = CreateConnection();
        await connection.ConnectAsync(peer.Address, peer.Port, timeout.Token);
        await using var tls = CreateClientStream(connection, peer.Fingerprint);
        await AuthenticateClientAsync(tls, timeout.Token);
        await Wire.WriteAsync(tls, new Request(Wire.Version, "text", _device, Size: bytes.Length), timeout.Token);
        EnsureAccepted(await Wire.ReadAsync<Reply>(tls, timeout.Token));
        await tls.WriteAsync(bytes, timeout.Token);
        EnsureAccepted(await Wire.ReadAsync<Reply>(tls, timeout.Token));
    }

    private SslStream CreateClientStream(TcpClient connection, string? expectedFingerprint) => new(connection.GetStream(),
        leaveInnerStreamOpen: false, (sender, certificate, chain, errors) => certificate is not null &&
            (expectedFingerprint is null || (DeviceIdentity.Fingerprint(certificate) == expectedFingerprint &&
                (_direct is null || _direct.Matches(expectedFingerprint)))),
        (sender, host, local, remote, issuers) => _certificate);

    private Task AuthenticateClientAsync(SslStream tls, CancellationToken token) => tls.AuthenticateAsClientAsync(
        new SslClientAuthenticationOptions
        {
            TargetHost = "Nearline",
            ClientCertificates = new X509CertificateCollection { _certificate },
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            AllowTlsResume = false
        }, token);

    private async Task<Peer> ProbeAsync(IPAddress address, int port, CancellationToken token, string? expectedFingerprint = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ConnectLimit);
        using var connection = CreateConnection();
        await connection.ConnectAsync(address, port, timeout.Token);
        await using var tls = CreateClientStream(connection, expectedFingerprint);
        await AuthenticateClientAsync(tls, timeout.Token);
        using var remote = tls.RemoteCertificate;
        if (remote is null) throw new IOException("The other app did not provide a device identity.");
        var fingerprint = DeviceIdentity.Fingerprint(remote);
        if (fingerprint == Fingerprint) throw new IOException("That address belongs to this PC.");
        var hello = _direct is null ? new Request(Wire.Version, "hello", _device, Size: _port) :
            new Request(Wire.Version, "extreme-1", _device, Size: _port,
                JoinId: _direct.Proof("join", Fingerprint, fingerprint));
        await Wire.WriteAsync(tls, hello, timeout.Token);
        var reply = await Wire.ReadAsync<Reply>(tls, timeout.Token);
        EnsureAccepted(reply);
        if (_direct is not null && !_direct.Verify(reply.JoinId, "host", fingerprint, Fingerprint))
            throw new AuthenticationException("The hotspot code did not match.");
        return Observe(fingerprint, reply.Device, address, port);
    }

    private async Task AcceptLoopAsync()
    {
        var active = new List<Task>();
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var connection = await _tcp.AcceptTcpClientAsync(_stop.Token);
                active.RemoveAll(task => task.IsCompleted);
                if (active.Count >= 12 || connection.Client.RemoteEndPoint is not IPEndPoint from || !IsLocal(from.Address))
                {
                    connection.Dispose();
                    continue;
                }
                active.Add(HandleAsync(connection, from.Address));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (SocketException) when (_stop.IsCancellationRequested) { }
        finally { await Task.WhenAll(active); }
    }

    private async Task HandleAsync(TcpClient connection, IPAddress from)
    {
        using (connection)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(ConnectLimit);
            try
            {
                connection.NoDelay = true;
                await using var tls = new SslStream(connection.GetStream(), false, (_, certificate, _, _) => certificate is not null);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = _certificateContext,
                    ClientCertificateRequired = true,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    AllowTlsResume = false
                }, timeout.Token);
                var request = await Wire.ReadAsync<Request>(tls, timeout.Token);
                using var remote = tls.RemoteCertificate;
                if (remote is null) return;
                var fingerprint = DeviceIdentity.Fingerprint(remote);
                if (request.Version != Wire.Version || fingerprint == Fingerprint)
                {
                    await Wire.WriteAsync(tls, new Reply(false, Error: "The devices cannot connect with these versions or identities."), timeout.Token);
                    return;
                }
                if (_direct is not null && request.Action == "extreme-1")
                {
                    if (_direct.Host is not null || request.Size is < 1 or > 65535 ||
                        !_direct.Verify(request.JoinId, "join", fingerprint, Fingerprint))
                    {
                        await Wire.WriteAsync(tls, new Reply(false, Error: "Check the code or restart the paired session."), timeout.Token);
                        return;
                    }
                    Observe(fingerprint, request.Device, from, (int)request.Size);
                    await Wire.WriteAsync(tls, new Reply(true, Device: _device,
                        JoinId: _direct.Proof("host", Fingerprint, fingerprint)), timeout.Token);
                }
                else if (_direct is not null && !_direct.Matches(fingerprint))
                {
                    await Wire.WriteAsync(tls, new Reply(false, Error: "Pair with this hotspot first."), timeout.Token);
                }
                else if (request.Action == "hello" && request.Size is > 0 and <= 65535)
                {
                    Observe(fingerprint, request.Device, from, (int)request.Size);
                    await Wire.WriteAsync(tls, new Reply(true, Device: _device), timeout.Token);
                }
                else if ((request.Action == "send" || request.Action == "folder" && request.Entries is >= 0 and <= FolderPlan.MaxEntries)
                    && request.Size >= 0 && ReceivedFile.IsValidName(request.FileName))
                {
                    await ReceiveAsync(tls, request, fingerprint, from, timeout);
                }
                else if (request.Action == "drive-offer-1")
                {
                    await AcceptDriveOfferAsync(tls, request, from, fingerprint, timeout);
                }
                else if (request.Action == EditMountAction)
                {
                    await HandleEditMountAsync(tls, from, fingerprint, timeout);
                }
                else if (request.Action == WritableRequestAction)
                {
                    await HandleWritableRequestAsync(tls, from, fingerprint, timeout);
                }
                else if (request.Action == SpeedAction)
                {
                    await ReceiveSpeedTestAsync(tls, timeout);
                }
                else if (request.Action == "join" && request.JoinId is { Length: 32 } id &&
                    _pendingStreams.TryGetValue(id, out var pending) && pending.Owner == fingerprint &&
                    pending.Address.Equals(from) && pending.Attach(request.Index, tls))
                {
                    await Wire.WriteAsync(tls, new Reply(true), timeout.Token);
                    // The main handler owns both streams until the staged file is closed.
                    await pending.Released.Task.WaitAsync(_sessionToken);
                }
                else if (request.Action == "text" && request.Size is > 0 and <= TextLimit)
                {
                    await Wire.WriteAsync(tls, new Reply(true), timeout.Token);
                    var bytes = new byte[(int)request.Size];
                    await tls.ReadExactlyAsync(bytes, timeout.Token);
                    TextReceived?.Invoke(new IncomingText(Wire.DeviceName(request.Device), TextEncoding.GetString(bytes)));
                    await Wire.WriteAsync(tls, new Reply(true), timeout.Token);
                }
                else
                {
                    await Wire.WriteAsync(tls, new Reply(false, Error: "That file name or transfer request is invalid."), timeout.Token);
                }
            }
            catch (Exception error) when (IsConnectionFailure(error)) { }
        }
    }

    private sealed record PendingStream(string Owner, IPAddress Address, int Count)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        private readonly SslStream?[] _attached = new SslStream?[Count - 1];
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Attach(int index, SslStream stream) =>
            index >= 0 && index < _attached.Length && Interlocked.CompareExchange(ref _attached[index], stream, null) is null;

        public void AddTo(List<Stream> streams, int selected)
        {
            if (selected < 1 || selected > Count) throw new IOException("Invalid stream count.");
            for (var index = 0; index < selected - 1; index++)
                streams.Add(Volatile.Read(ref _attached[index]) ?? throw new IOException("An extra connection could not be verified."));
        }
    }

    private async Task ReceiveAsync(SslStream tls, Request request, string fingerprint, IPAddress from, CancellationTokenSource timeout)
    {
        var file = new IncomingFile(Guid.NewGuid(), request.FileName!, Wire.DeviceName(request.Device), request.Size, request.Action == "folder");
        var folder = Volatile.Read(ref _folder);
        var stage = ReceivedFile.TemporaryPath(folder);
        var temporary = Path.Combine(stage, file.Name);
        var requested = Math.Clamp(request.Streams, 2, FileTransfer.MaxStreams);
        var pending = request.Parallel && file.Size >= FileTransfer.ParallelThreshold
            ? new PendingStream(fingerprint, from, requested) : null;
        var created = false;
        var complete = false;
        string? saved = null;
        Receiving?.Invoke(file);
        try
        {
            timeout.CancelAfter(Wire.IdleLimit);
            var volumeRoot = Path.GetPathRoot(folder);
            if (volumeRoot is { Length: 3 } && volumeRoot[1] == ':' && file.Size > new DriveInfo(volumeRoot).AvailableFreeSpace)
            {
                const string noSpace = "The receiving drive doesn’t have enough free space for this transfer.";
                ReceiveFinished?.Invoke(file, null, noSpace);
                await Wire.WriteAsync(tls, new Reply(false, Error: noSpace), timeout.Token);
                return;
            }
            Directory.CreateDirectory(stage);
            created = true;
            if (file.IsFolder) Directory.CreateDirectory(temporary);
            using (var output = file.IsFolder ? null : File.OpenHandle(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (pending is not null) _pendingStreams[pending.Id] = pending;
                var adaptive = pending is not null && request.Streams >= 2;
                var packed = request.Packed && file.Size >= FileTransfer.PackingThreshold;
                await Wire.WriteAsync(tls, new Reply(true, JoinId: pending?.Id, Streams: adaptive ? requested : 0, Packed: packed), timeout.Token);
                var streams = new List<Stream> { tls };
                if (pending is not null)
                {
                    var choices = new byte[1];
                    await tls.ReadExactlyAsync(choices, timeout.Token);
                    _pendingStreams.TryRemove(pending.Id, out _);
                    pending.AddTo(streams, choices[0]);
                }
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                void Report(long count) => ReceiveProgress?.Invoke(file, count);
                if (file.IsFolder)
                    await FolderPlan.CopyAsync(temporary, request.Entries, file.Size, streams, null, Report, timeout, packed);
                else
                    await new FileTransfer(output!, file.Size, false, Report, packed).CopyAsync(streams, adaptive, timeout.Token);
                timeout.CancelAfter(Wire.IdleLimit);
            }
            complete = true;
            saved = await ReceivedFile.CommitAsync(folder, temporary, file.Name, file.IsFolder);
            ReceiveFinished?.Invoke(file, saved, null);
            await Wire.WriteAsync(tls, new Reply(true, SavedAs: Path.GetRelativePath(folder, saved)), timeout.Token);
        }
        catch (Exception error) when (IsConnectionFailure(error))
        {
            if (saved is not null) return;
            var message = error is UnauthorizedAccessException ? "Check permission to write to the receive folder." :
                error is OperationCanceledException ? "The transfer stopped before the file was saved." : error.Message;
            ReceiveFinished?.Invoke(file, null, message);
            if (!timeout.IsCancellationRequested)
            {
                timeout.CancelAfter(ConnectLimit);
                try { await Wire.WriteAsync(tls, new Reply(false, Error: "The receiver could not save the file."), timeout.Token); }
                catch (Exception responseError) when (IsConnectionFailure(responseError)) { }
            }
        }
        finally
        {
            if (pending is not null)
            {
                _pendingStreams.TryRemove(pending.Id, out _);
                pending.Released.TrySetResult();
            }
            if (created)
            {
                try
                {
                    if (!complete)
                    {
                        if (file.IsFolder && Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
                        else if (!file.IsFolder) File.Delete(temporary);
                    }
                    // Never recursively remove a staging directory after delivery.
                    if (saved != temporary) Directory.Delete(stage, recursive: false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private async Task DiscoveryLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await _udp!.ReceiveAsync(_stop.Token); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (SocketException)
            {
                try { await Task.Delay(250, _stop.Token); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            if (packet.Buffer.Length is 0 or > 1024 || !IsLocal(packet.RemoteEndPoint.Address)) continue;
            try
            {
                var item = JsonSerializer.Deserialize<Announcement>(packet.Buffer);
                if (item is not { App: Wire.App, Version: Wire.Version, Fingerprint.Length: 64, Port: > 0 and <= 65535 } ||
                    item.Fingerprint == Fingerprint || !item.Fingerprint.All(Uri.IsHexDigit)) continue;
                var fingerprint = item.Fingerprint.ToUpperInvariant();
                if (item.Ready) Observe(fingerprint, item.Device, packet.RemoteEndPoint.Address, item.Port);
                else if (_peers.TryGetValue(fingerprint, out var peer) && peer.Address.Equals(packet.RemoteEndPoint.Address))
                {
                    _peers.TryRemove(new KeyValuePair<string, Peer>(fingerprint, peer));
                    if (_recentLanPeers.TryGetValue(fingerprint, out var candidate) && candidate.Address.Equals(packet.RemoteEndPoint.Address))
                        _recentLanPeers.TryRemove(new KeyValuePair<string, Peer>(fingerprint, candidate));
                }
            }
            catch (JsonException) { }
        }
    }

    private async Task AnnounceLoopAsync()
    {
        using var timer = new PeriodicTimer(PeerInterval);
        var cycle = 0;
        try
        {
            do
            {
                Volatile.Write(ref _networks, Interfaces());
                if (_direct?.Host is { } host && IsLocal(host))
                {
                    try { await ProbeAsync(host, _direct.HostPort, _sessionToken); }
                    catch (Exception error) when (IsConnectionFailure(error)) { }
                }
                await AnnounceAsync(true, _stop.Token);
                if (++cycle % 3 == 0)
                    await Task.WhenAll(RefreshDirectPeersAsync(), RecoverLanPeersAsync());
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private Task RefreshDirectPeersAsync() => Task.WhenAll(_directPeers.Where(entry => IsLocal(entry.Key)).Select(async entry =>
    {
        try { await ProbeAsync(entry.Key, entry.Value, _stop.Token); }
        catch (Exception error) when (IsConnectionFailure(error)) { }
    }));

    private Task RecoverLanPeersAsync()
    {
        if (_direct is not null) return Task.CompletedTask;
        var before = Environment.TickCount64;
        var candidates = _recentLanPeers.Values.Where(peer => IsLocal(peer.Address) &&
            !_directPeers.ContainsKey(peer.Address) && before - peer.SeenAt is >= 4000 and < 60000 &&
            (!_peers.TryGetValue(peer.Fingerprint, out var current) || before - current.SeenAt >= 4000));
        return Task.WhenAll(candidates.Select(async peer =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken);
            timeout.CancelAfter(RecoveryProbeLimit);
            try { await ProbeAsync(peer.Address, peer.Port, timeout.Token, peer.Fingerprint); }
            catch (Exception error) when (IsConnectionFailure(error)) { }
        }));
    }

    private async Task AnnounceAsync(bool ready, CancellationToken token)
    {
        if (_udp is null) return;
        var packet = JsonSerializer.SerializeToUtf8Bytes(new Announcement(Wire.App, Wire.Version, Fingerprint, _device, _port, ready));
        var networks = Volatile.Read(ref _networks).DistinctBy(network => network.Address);
        foreach (var network in networks)
        {
            try
            {
                using var source = new UdpClient(new IPEndPoint(network.Address, 0)) { EnableBroadcast = true };
                await source.SendAsync(packet, new IPEndPoint(network.Broadcast, _port), token);
            }
            catch (SocketException) { }
        }
    }

    private Peer Observe(string fingerprint, string? name, IPAddress address, int port)
    {
        var peer = new Peer(fingerprint, Wire.DeviceName(name), address, port, Environment.TickCount64);
        _peers[fingerprint] = peer;
        if (_direct is null)
        {
            _recentLanPeers[fingerprint] = peer;
            if (_recentLanPeers.Count > MaxDiscoveryCandidates)
            {
                var oldest = _recentLanPeers.Values.MinBy(value => value.SeenAt);
                if (oldest is not null) _recentLanPeers.TryRemove(new KeyValuePair<string, Peer>(oldest.Fingerprint, oldest));
            }
        }
        return peer;
    }

    private bool IsLocal(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork &&
        (_direct?.Host is null || _direct.Host.Equals(address)) &&
        (IPAddress.IsLoopback(address) ? _localTest : Volatile.Read(ref _networks).Any(network => network.Includes(address)));

    private static void EnsureAccepted(Reply reply)
    {
        if (!reply.Ok) throw new IOException(reply.Error ?? "The other PC declined the transfer.");
    }

    private static bool IsConnectionFailure(Exception ex) => ex is SocketException or IOException or JsonException or
        AuthenticationException or OperationCanceledException or UnauthorizedAccessException or DecoderFallbackException;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await Task.WhenAll(_acceptLoop, _discoveryLoop, _announceLoop);
        using var lastAnnouncement = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try { await AnnounceAsync(false, lastAnnouncement.Token); }
        catch (OperationCanceledException) { }
        _tcp.Stop();
        _udp?.Dispose();
        _stop.Dispose();
    }
}
