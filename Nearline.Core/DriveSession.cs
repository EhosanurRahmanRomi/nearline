using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Nearline.Core;

public sealed record DriveProgress(Guid Id, string Peer, string Name, long Size, long Done, bool Finished = false, string? Error = null);

public sealed class DriveInvitation
{
    internal DriveInvitation(Peer host, string label) { Host = host; Label = label; }
    public Peer Host { get; }
    public string Label { get; }
    internal TaskCompletionSource<bool> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Answer(bool accept) => Decision.TrySetResult(accept);
}

public sealed class DriveReader
{
    private readonly SslStream _stream;
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _request = new(1);
    internal DriveReader(DriveInvitation offer, SslStream tls, CancellationTokenSource stop)
    {
        Offer = offer;
        _stream = tls;
        _stop = stop;
        Token = stop.Token;
    }
    public DriveInvitation Offer { get; }
    internal CancellationToken Token { get; }
    public bool Connected => !Token.IsCancellationRequested;
    public void Disconnect() { try { _stop.Cancel(); } catch (ObjectDisposedException) { } }

    public Task<DriveView> BrowseAsync(string action, int revision = 0, int key = -1) =>
        ExchangeAsync(new DriveCommand(action, revision, key));

    public Task<DriveView> GetDirectoryAsync(int node, bool navigate = false) =>
        ExchangeAsync(new DriveCommand(navigate ? "goto" : "tree", Node: node));

    public async Task<byte[]> ReadAsync(DriveItem item, long offset, int length)
    {
        byte[] data = [];
        await ExchangeAsync(new DriveCommand("bytes", Node: item.Node, Offset: offset, Length: length,
            Modified: item.Modified), value => data = value);
        return data;
    }

    // Queue the next sequential reads before waiting for the first reply. The host
    // sees ordinary 1.6 byte requests, and answers them in the same order.
    public async Task<byte[][]> ReadWindowAsync(DriveItem item, long offset, int blockSize, int count)
    {
        if (count is < 1 or > 8 || blockSize is < 1 or > 524288 || offset < 0 ||
            item.Size <= offset || item.Size - offset <= (count - 1) * blockSize)
            throw new ArgumentOutOfRangeException(nameof(count));
        await _request.WaitAsync(Token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(Wire.IdleLimit);
            var result = new byte[count][];
            string? failure = null;
            try
            {
                for (int i = 0; i < count; i++)
                    await Wire.WriteAsync(_stream, new DriveCommand("bytes", Node: item.Node,
                        Offset: offset + i * blockSize, Length: blockSize, Modified: item.Modified), timeout.Token);

                // Drain the entire window on file errors so the next directory
                // operation cannot consume a pending byte response.
                for (int i = 0; i < count; i++)
                {
                    timeout.CancelAfter(Wire.IdleLimit);
                    var reply = await Wire.ReadAsync<DriveResponse>(_stream, timeout.Token);
                    if (reply.Count != 0 || reply.Payload < 0 || reply.Payload > blockSize)
                        throw new IOException("Invalid read-ahead response.");
                    var data = new byte[reply.Payload];
                    if (data.Length > 0) await _stream.ReadExactlyAsync(data, timeout.Token);
                    failure ??= reply.Error;
                    if (data.Length != Math.Min(blockSize, item.Size - offset - i * blockSize))
                        failure ??= "File size changed during a read.";
                    result[i] = data;
                }
            }
            catch { Disconnect(); throw; }
            if (failure is not null) throw new IOException(failure);
            return result;
        }
        finally { _request.Release(); }
    }

    public async Task<string> CopyNodeAsync(int node, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ExchangeAsync(new DriveCommand("start", Node: node));
        try
        {
            while (true)
            {
                await Task.Delay(350, cancellationToken);
                var answer = await ExchangeAsync(new DriveCommand("poll"));
                if (!string.IsNullOrEmpty(answer.Location)) return answer.Location;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && Connected)
        {
            await ExchangeAsync(new DriveCommand("cancel"));
            throw;
        }
    }

    public async Task<string> CopyAsync(int revision, int key)
    {
        var result = await ExchangeAsync(new DriveCommand("copy", revision, key));
        return result.Location;
    }

    internal async Task KeepAliveAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        while (await timer.WaitForNextTickAsync(Token))
            await ExchangeAsync(new DriveCommand("ping"));
    }

    private async Task<DriveView> ExchangeAsync(DriveCommand command, Action<byte[]>? receive = null)
    {
        await _request.WaitAsync(Token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            if (command.Action != "copy") timeout.CancelAfter(Wire.IdleLimit);
            DriveResponse response;
            var entries = new List<DriveItem>();
            try
            {
                await Wire.WriteAsync(_stream, command, timeout.Token);
                response = await Wire.ReadAsync<DriveResponse>(_stream, timeout.Token);
                if (response.Payload < 0 || response.Payload > command.Length || response.Payload > 1048576)
                    throw new IOException("Invalid read length.");
                if (response.Payload > 0)
                {
                    var data = new byte[response.Payload];
                    await _stream.ReadExactlyAsync(data, timeout.Token);
                    receive?.Invoke(data);
                }
                if (response.Count is < 0 or > DriveCatalog.MaxItems) throw new IOException("Invalid directory size.");
                while (entries.Count < response.Count)
                {
                    timeout.CancelAfter(Wire.IdleLimit);
                    var batch = await Wire.ReadAsync<DriveItem[]>(_stream, timeout.Token);
                    if (batch.Length is 0 or > 8 || batch.Length + entries.Count > response.Count)
                        throw new IOException("Invalid directory response.");
                    foreach (var item in batch)
                    {
                        if (item is null || !ReceivedFile.IsValidName(item.Name) || item.Key != entries.Count || item.Size < 0)
                            throw new IOException("Invalid directory item.");
                        entries.Add(item);
                    }
                }
            }
            catch { Disconnect(); throw; }
            if (response.Error is not null) throw new IOException(response.Error);
            return new DriveView(response.Saved ?? response.Location, response.Revision, entries.ToArray(),
                response.Node, response.Capacity, response.Free);
        }
        finally { _request.Release(); }
    }
}

public sealed partial class LanSession
{
    public event Action<DriveInvitation>? DriveOffered;
    public event Action<DriveInvitation, DriveReader?>? DriveChanged;
    public event Action<DriveProgress>? DriveSending;
    public event Action<string,int>? ExplorerReading;
    private int _invited;
    private int _offering;

    // Only an outbound, locally initiated invitation can expose a folder.
    // The listening side can accept a view, never request host access.
    private async Task AcceptDriveOfferAsync(SslStream tls, Request request, IPAddress from, string fingerprint,
        CancellationTokenSource timeout)
    {
        if (DriveOffered is null || request.FileName is not [>= 'A' and <= 'Z', ':'] ||
            !_peers.TryGetValue(fingerprint, out var host) || !host.Address.Equals(from) ||
            Environment.TickCount64 - host.SeenAt > PeerExpiryMs || Interlocked.CompareExchange(ref _invited, 1, 0) != 0)
        {
            await Wire.WriteAsync(tls, new Reply(false, Error: "Both PCs must be Ready with no other pending invitation."), timeout.Token);
            return;
        }

        var offer = new DriveInvitation(host, request.FileName);
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(70));
            DriveOffered?.Invoke(offer);
            // The offerer confirms that the invitation is still live before
            // we display the browser. Closing the connection withdraws it.
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
            {
                var ack = new byte[1];
                var confirm = tls.ReadExactlyAsync(ack, waiting.Token).AsTask();
                try
                {
                    var first = await Task.WhenAny(confirm, offer.Decision.Task);
                    if (first == confirm) { await confirm; return; }
                    var decision = await offer.Decision.Task;
                    await Wire.WriteAsync(tls, new Reply(decision, Error: decision ? null : "The other PC declined the invitation."), timeout.Token);
                    if (!decision) return;
                    await confirm;
                    if (ack[0] != 1) return;
                }
                finally
                {
                    waiting.Cancel();
                    try { await confirm; }
                    catch (Exception error) when (IsConnectionFailure(error)) { }
                }
            }
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var reader = new DriveReader(offer, tls, timeout);
            DriveChanged?.Invoke(offer, reader);
            await reader.KeepAliveAsync();
        }
        finally
        {
            DriveChanged?.Invoke(offer, null);
            Interlocked.Exchange(ref _invited, 0);
        }
    }

    private async Task<Receipt> SendSelectionAsync(Peer target, (string Path, DriveItem Item) selected,
        Action<string> status, CancellationToken token)
    {
        var item = selected.Item;
        var id = Guid.NewGuid();
        var size = item.Folder ? -1 : item.Size;
        void Report(long count) => DriveSending?.Invoke(new DriveProgress(id, target.Name, item.Name, size, count));
        status($"Preparing {item.Name}…");
        Report(0);
        try
        {
            var plan = item.Folder ? FolderPlan.Build(selected.Path, token, true) : null;
            size = plan?.Size ?? item.Size;
            Report(0);
            var receipt = await SendItemAsync(target, selected.Path, plan, Report, token);
            DriveSending?.Invoke(new DriveProgress(id, target.Name, item.Name, size, size, true));
            status($"Sent {item.Name} to {target.Name}");
            return receipt;
        }
        catch
        {
            DriveSending?.Invoke(new DriveProgress(id, target.Name, item.Name, size, 0, true,
                token.IsCancellationRequested ? "Copy canceled." : "Copy failed."));
            status($"Copy stopped for {item.Name}");
            throw;
        }
    }

    public async Task OfferDriveAsync(Peer target, string directory, Action<string> status, CancellationToken cancel)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!_localTest && (root != Path.GetPathRoot(root) || new DriveInfo(root).DriveType != DriveType.Fixed))
            throw new IOException("Select an internal drive.");
        if (!IsLocal(target.Address) || !Peers().Any(p => p.Fingerprint == target.Fingerprint &&
            p.Address.Equals(target.Address) && p.Port == target.Port))
            throw new IOException("Choose a Ready device.");
        if (Interlocked.CompareExchange(ref _offering, 1, 0) != 0) throw new IOException("Another drive is already shared.");
        CancellationTokenSource? jobStop = null;
        Task<Receipt>? job = null;
        try
        {
            var label = Path.GetPathRoot(root)![..2];
            var catalog = new DriveCatalog(root, label);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken, cancel);
            using var client = CreateConnection();
            stop.CancelAfter(ConnectLimit);
            // An authenticated direct hello also works when broadcasts are
            // received on only one laptop.
            using (await OpenChannelAsync(target, new Request(Wire.Version, "hello", _device, Size: _port), stop.Token)) { }
            await client.ConnectAsync(target.Address, target.Port, stop.Token);
            await using var tls = CreateClientStream(client, target.Fingerprint);
            await AuthenticateClientAsync(tls, stop.Token);
            await Wire.WriteAsync(tls, new Request(Wire.Version, "drive-offer-1", _device, label), stop.Token);
            status("Waiting for the other PC to accept…");
            stop.CancelAfter(TimeSpan.FromSeconds(75));
            var response = await Wire.ReadAsync<Reply>(tls, stop.Token);
            if (!response.Ok && response.Error == "That file name or transfer request is invalid.")
                throw new IOException("Install Nearline 1.5 on the other Windows PC to use this feature.");
            EnsureAccepted(response);
            await tls.WriteAsync(new byte[] { 1 }, stop.Token);
            var connected = $"Sharing {label} with {target.Name}  ·  {target.Address}";
            status(connected);
            Task<DriveCommand>? pending = null;
            while (!stop.IsCancellationRequested)
            {
                stop.CancelAfter(Wire.IdleLimit);
                var command = await (pending ?? Wire.ReadAsync<DriveCommand>(tls, stop.Token));
                pending = null;
                stop.CancelAfter(Timeout.InfiniteTimeSpan);
                DriveResponse result;
                DriveView? view = null;
                byte[]? payload = null;
                try
                {
                    if (command.Action == "ping") result = new DriveResponse();
                    else if (command.Action == "bytes")
                    {
                        payload = await catalog.ReadBytesAsync(command, stop.Token);
                        if (ExplorerReading is not null)
                            ExplorerReading(catalog.SelectNode(command.Node).Item.Name, payload.Length);
                        result = new DriveResponse(Payload: payload.Length);
                    }
                    else if (command.Action == "start")
                    {
                        if (job is not null) throw new IOException("Copy already active.");
                        var selected = catalog.SelectNode(command.Node);
                        jobStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        var jobToken = jobStop.Token;
                        job = Task.Run(() => SendSelectionAsync(target, selected, status, jobToken), jobToken);
                        result = new DriveResponse();
                    }
                    else if (command.Action is "poll" or "cancel")
                    {
                        if (job is null || jobStop is null) throw new IOException("No active copy.");
                        if (command.Action == "cancel") jobStop.Cancel();
                        if (command.Action == "poll" && !job.IsCompleted) result = new DriveResponse();
                        else
                        {
                            try { result = new DriveResponse(Saved: (await job).SavedAs); }
                            catch (Exception ex) when (IsConnectionFailure(ex))
                            {
                                result = command.Action == "cancel" ? new DriveResponse() :
                                    new DriveResponse(Error: "The copy stopped. Check file access and free space.");
                            }
                            finally { jobStop.Dispose(); jobStop = null; job = null; }
                        }
                    }
                    else if (command.Action == "copy")
                    {
                        if (job is not null) throw new IOException("Copy already active.");
                        var selected = catalog.Select(command);
                        // The reader serializes its requests. During a copy a
                        // closed control channel must cancel the data channel.
                        pending = Wire.ReadAsync<DriveCommand>(tls, stop.Token);
                        var delivery = SendSelectionAsync(target, selected, status, stop.Token);
                        if (await Task.WhenAny(delivery, pending) == pending)
                        {
                            stop.Cancel();
                            try { await delivery; } catch (Exception failure) when (IsConnectionFailure(failure)) { }
                            await pending;
                            return;
                        }
                        var receipt = await delivery;
                        result = new DriveResponse(Saved: receipt.SavedAs);
                    }
                    else
                    {
                        view = catalog.Read(command, stop.Token);
                        result = new DriveResponse(view.Location, view.Revision, view.Items.Length,
                            Node: view.Node, Capacity: view.Capacity, Free: view.Free);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or SocketException or InvalidOperationException)
                {
                    result = new DriveResponse(Error: "This item is unavailable. Check access on the sharing PC or refresh the folder.");
                    if (command.Action == "copy") status($"{connected}  ·  Could not send that item.");
                }
                stop.CancelAfter(Wire.IdleLimit);
                await Wire.WriteAsync(tls, result, stop.Token);
                if (payload is { Length: > 0 }) await tls.WriteAsync(payload, stop.Token);
                if (view is not null)
                {
                    foreach (var group in view.Items.Chunk(8))
                    {
                        stop.CancelAfter(Wire.IdleLimit);
                        await Wire.WriteAsync(tls, group, stop.Token);
                    }
                }
            }
        }
        finally
        {
            if (jobStop is not null)
            {
                jobStop.Cancel();
                if (job is not null)
                {
                    try { await job; }
                    catch (Exception error) when (IsConnectionFailure(error) || error is ArgumentException) { }
                }
                jobStop.Dispose();
            }
            Interlocked.Exchange(ref _offering, 0);
        }
    }
}
