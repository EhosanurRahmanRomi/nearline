using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Nearline.Core;

public sealed record EditEntry(string Name, bool Folder, long Length, long Modified, FileAttributes Attributes);
internal sealed record EditCommand(string Action, string Path = "", string? To = null, FileMode Mode = FileMode.Open,
    bool Folder = false, bool Write = false, bool Replace = false, long Offset = 0, int Length = 0, long Modified = 0);
internal sealed record EditResponse(EditEntry? Item = null, bool Existing = false, int Bytes = 0, int Count = 0, int Error = 0,
    long Capacity = 0, long Free = 0);

public sealed class EditAccessRequest
{
    internal EditAccessRequest(Peer peer, CancellationToken cancellation, CancellationToken disconnected)
    {
        Peer = peer;
        Cancellation = cancellation;
        Disconnected = disconnected;
    }

    public Peer Peer { get; }
    public CancellationToken Cancellation { get; }
    public CancellationToken Disconnected { get; }
    internal TaskCompletionSource<EditShare?> Choice { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Approve(EditShare share) => !Cancellation.IsCancellationRequested && Choice.TrySetResult(share);
    public void Decline() => Choice.TrySetResult(null);
}

public sealed class EditShare : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;
    internal CancellationToken Token { get; }
    internal EditStore Store { get; }

    public EditShare(string folder)
    {
        Store = new EditStore(folder);
        Token = _stop.Token;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _stop.Dispose();
    }
}

public sealed class EditDriveClient : IDisposable
{
    public const int BlockSize = 256 * 1024;
    private readonly TcpClient _connection;
    private readonly SslStream _tls;
    private readonly SemaphoreSlim _requests = new(1);
    private readonly CancellationTokenRegistration _registration;
    private int _disposed;
    public bool Connected => Volatile.Read(ref _disposed) == 0;
    public Peer Peer { get; }

    internal EditDriveClient(Peer peer, TcpClient connection, SslStream tls, CancellationToken session)
    {
        Peer = peer;
        _connection = connection;
        _tls = tls;
        _registration = session.Register(() => connection.Dispose());
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _registration.Dispose();
        _connection.Dispose();
        _tls.Dispose();
    }

    public async Task KeepAliveAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (Connected && await timer.WaitForNextTickAsync(cancellation))
            await ExchangeAsync(new EditCommand("ping"), cancellation: cancellation);
    }

    public EditEntry Stat(string path) => Run(new EditCommand("stat", path)).Item ?? throw new IOException("The other PC did not return file information.");
    public (long Capacity, long Free) Space()
    {
        var result = Run(new EditCommand("space"));
        return (result.Capacity, result.Free);
    }
    public EditEntry[] List(string path)
    {
        EditEntry[] entries = [];
        Run(new EditCommand("list", path), listing: value => entries = value);
        return entries;
    }

    public (EditEntry Item, bool Existing) Open(string path, FileMode mode, bool directory, bool write)
    {
        var response = Run(new EditCommand("open", path, Mode: mode, Folder: directory, Write: write));
        return (response.Item ?? throw new IOException("The other PC did not return file information."), response.Existing);
    }

    public int Read(string path, byte[] data, long offset) =>
        Run(new EditCommand("read", path, Offset: offset, Length: Math.Min(BlockSize, data.Length)), output: data).Bytes;
    public int Write(string path, ReadOnlyMemory<byte> data, long offset) =>
        Run(new EditCommand("write", path, Offset: offset, Length: data.Length), input: data).Bytes;
    public void Resize(string path, long size) => Run(new EditCommand("length", path, Offset: size));
    public void Move(string source, string target, bool replace) => Run(new EditCommand("move", source, target, Replace: replace));
    public void Remove(string path, bool folder) => Run(new EditCommand("remove", path, Folder: folder));
    public void SetTime(string path, DateTime modified) => Run(new EditCommand("time", path, Modified: modified.ToUniversalTime().Ticks));

    private EditResponse Run(EditCommand command, ReadOnlyMemory<byte> input = default, byte[]? output = null,
        Action<EditEntry[]>? listing = null) =>
        ExchangeAsync(command, input, output, listing).GetAwaiter().GetResult();

    private async Task<EditResponse> ExchangeAsync(EditCommand command, ReadOnlyMemory<byte> input = default,
        byte[]? output = null, Action<EditEntry[]>? listing = null, CancellationToken cancellation = default)
    {
        if (!Connected) throw new IOException("The shared drive disconnected.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(Wire.IdleLimit);
        await _requests.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            EditResponse response;
            try
            {
                await Wire.WriteAsync(_tls, command, timeout.Token).ConfigureAwait(false);
                if (!input.IsEmpty) await _tls.WriteAsync(input, timeout.Token).ConfigureAwait(false);
                response = await Wire.ReadAsync<EditResponse>(_tls, timeout.Token).ConfigureAwait(false);
                if (response.Error == 0 && output is not null)
                {
                    if (response.Bytes < 0 || response.Bytes > command.Length) throw new IOException("Invalid read response.");
                    await _tls.ReadExactlyAsync(output.AsMemory(0, response.Bytes), timeout.Token).ConfigureAwait(false);
                }
                if (response.Error == 0 && listing is not null)
                {
                    if (response.Count is < 0 or > DriveCatalog.MaxItems) throw new IOException("Invalid directory response.");
                    var entries = new List<EditEntry>(response.Count);
                    while (entries.Count < response.Count)
                    {
                        var batch = await Wire.ReadAsync<EditEntry[]>(_tls, timeout.Token).ConfigureAwait(false);
                        if (batch.Length is < 1 or > 8 || batch.Length > response.Count - entries.Count ||
                            batch.Any(entry => entry is null || !ReceivedFile.IsValidName(entry.Name) || entry.Length < 0))
                            throw new IOException("Invalid directory item.");
                        entries.AddRange(batch);
                    }
                    listing(entries.ToArray());
                }
            }
            catch { Dispose(); throw; }
            if (response.Error != 0)
                throw new IOException(new System.ComponentModel.Win32Exception(response.Error).Message,
                    unchecked((int)(0x80070000 | (uint)response.Error)));
            return response;
        }
        finally { _requests.Release(); }
    }
}

public sealed partial class LanSession
{
    private const string EditMountAction = "editable-mount-1";
    private int _editMountPending;
    public event Action<EditAccessRequest>? EditMountRequested;

    public async Task<EditDriveClient> OpenEditDriveAsync(Peer peer, CancellationToken cancellation)
    {
        if (!Peers().Any(p => p.Fingerprint == peer.Fingerprint && p.Address.Equals(peer.Address) && p.Port == peer.Port))
            throw new IOException("Choose a connected PC first.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _sessionToken);
        timeout.CancelAfter(ConnectLimit);
        using (await OpenChannelAsync(peer, new Request(Wire.Version, "hello", _device, Size: _port), timeout.Token)) { }
        var client = CreateConnection();
        SslStream? tls = null;
        try
        {
            await client.ConnectAsync(peer.Address, peer.Port, timeout.Token);
            tls = CreateClientStream(client, peer.Fingerprint);
            await AuthenticateClientAsync(tls, timeout.Token);
            await Wire.WriteAsync(tls, new Request(Wire.Version, EditMountAction, _device), timeout.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(125));
            var response = await Wire.ReadAsync<Reply>(tls, timeout.Token);
            if (response.Error == "That file name or transfer request is invalid.")
                throw new IOException("Install Nearline 1.9 on the other PC, then try again.");
            EnsureAccepted(response);
            await tls.WriteAsync(new byte[] { 1 }, timeout.Token);
            return new EditDriveClient(peer, client, tls, _sessionToken);
        }
        catch { if (tls is not null) await tls.DisposeAsync(); client.Dispose(); throw; }
    }

    private async Task HandleEditMountAsync(SslStream tls, IPAddress from, string fingerprint, CancellationTokenSource timeout)
    {
        var notify = EditMountRequested;
        if (notify is null || !_peers.TryGetValue(fingerprint, out var peer) || !peer.Address.Equals(from) ||
            Environment.TickCount64 - peer.SeenAt > PeerExpiryMs || Interlocked.CompareExchange(ref _editMountPending, 1, 0) != 0)
        {
            await Wire.WriteAsync(tls, new Reply(false, Error: "The other PC cannot open an edit session right now."), timeout.Token);
            return;
        }

        using var disconnected = new CancellationTokenSource();
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            var request = new EditAccessRequest(peer, timeout.Token, disconnected.Token);
            var ack = new byte[1];
            var waiting = tls.ReadExactlyAsync(ack, timeout.Token).AsTask();
            EditShare? share;
            try
            {
                notify(request);
                if (await Task.WhenAny(request.Choice.Task, waiting).WaitAsync(timeout.Token) == waiting) return;
                share = await request.Choice.Task;
                await Wire.WriteAsync(tls, new Reply(share is not null, Error: share is null ? "Edit access was declined." : null), timeout.Token);
                if (share is null) return;
                await waiting;
                if (ack[0] != 1) return;
            }
            finally
            {
                if (!waiting.IsCompleted) timeout.Cancel();
                try { await waiting; }
                catch (Exception error) when (IsConnectionFailure(error)) { }
            }

            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            using var active = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, share.Token);
            while (true)
            {
                active.CancelAfter(Wire.IdleLimit);
                var command = await Wire.ReadAsync<EditCommand>(tls, active.Token);
                if (command.Action == "ping")
                {
                    await Wire.WriteAsync(tls, new EditResponse(), active.Token);
                    continue;
                }
                if (command.Path is null || command.Length is < 0 or > EditDriveClient.BlockSize ||
                    command.Offset < (command.Action == "write" ? -1 : 0))
                    throw new IOException("Invalid file operation.");
                var bytes = new byte[command.Length];
                if (command.Action == "write") await tls.ReadExactlyAsync(bytes, active.Token);
                EditEntry[]? listing = null;
                EditResponse response;
                try
                {
                    active.Token.ThrowIfCancellationRequested();
                    response = share.Store.Execute(command, bytes, value =>
                    {
                        listing = value;
                        return new EditResponse(Count: value.Length);
                    });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    var code = error switch
                    {
                        FileNotFoundException => 2,
                        DirectoryNotFoundException => 3,
                        UnauthorizedAccessException => 5,
                        ArgumentException or NotSupportedException => 87,
                        _ => error.HResult & 0xffff
                    };
                    response = new EditResponse(Error: code == 0 ? 31 : code);
                }
                await Wire.WriteAsync(tls, response, active.Token);
                if (response.Error != 0) continue;
                if (command.Action == "read" && response.Bytes > 0)
                    await tls.WriteAsync(bytes.AsMemory(0, response.Bytes), active.Token);
                if (listing is not null)
                    foreach (var batch in listing.Chunk(8))
                        await Wire.WriteAsync(tls, batch, active.Token);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _editMountPending, 0);
            disconnected.Cancel();
            timeout.Cancel();
        }
    }
}
