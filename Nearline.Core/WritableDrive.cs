using System.Net;
using System.Net.Security;

namespace Nearline.Core;

public sealed class WritableDriveRequest
{
    internal WritableDriveRequest(Peer peer, CancellationToken cancellation)
    {
        Peer = peer;
        Cancellation = cancellation;
    }

    public Peer Peer { get; }
    public CancellationToken Cancellation { get; }
    internal TaskCompletionSource<bool> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Answer(bool allow) => Decision.TrySetResult(allow);
}

public sealed partial class LanSession
{
    private const string WritableRequestAction = "editable-drive-1";
    public event Action<WritableDriveRequest>? WritableDriveRequested;
    private int _writablePending;

    public async Task RequestWritableDriveAsync(Peer peer, CancellationToken cancellation)
    {
        if (!Peers().Any(p => p.Fingerprint == peer.Fingerprint && p.Address.Equals(peer.Address) && p.Port == peer.Port))
            throw new IOException("Choose a connected PC first.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _sessionToken);
        timeout.CancelAfter(ConnectLimit);
        using (await OpenChannelAsync(peer, new Request(Wire.Version, "hello", _device, Size: _port), timeout.Token)) { }
        using var client = CreateConnection();
        await client.ConnectAsync(peer.Address, peer.Port, timeout.Token);
        await using var tls = CreateClientStream(client, peer.Fingerprint);
        await AuthenticateClientAsync(tls, timeout.Token);
        await Wire.WriteAsync(tls, new Request(Wire.Version, WritableRequestAction, _device), timeout.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(125));
        var response = await Wire.ReadAsync<Reply>(tls, timeout.Token);
        if (!response.Ok && response.Error == "That file name or transfer request is invalid.")
            throw new IOException("Update Nearline on the other PC to request edit access.");
        EnsureAccepted(response);
        await tls.WriteAsync(new byte[] { 1 }, timeout.Token);
    }

    private async Task HandleWritableRequestAsync(SslStream tls, IPAddress from, string fingerprint,
        CancellationTokenSource timeout)
    {
        var notify = WritableDriveRequested;
        if (notify is null || !_peers.TryGetValue(fingerprint, out var peer) ||
            !peer.Address.Equals(from) || Environment.TickCount64 - peer.SeenAt > PeerExpiryMs ||
            Interlocked.CompareExchange(ref _writablePending, 1, 0) != 0)
        {
            await Wire.WriteAsync(tls, new Reply(false, Error: "The other PC cannot accept an edit request right now."), timeout.Token);
            return;
        }

        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var request = new WritableDriveRequest(peer, pending.Token);
            var ack = new byte[1];
            var disconnected = tls.ReadExactlyAsync(ack, pending.Token).AsTask();
            try
            {
                notify(request);
                if (await Task.WhenAny(request.Decision.Task, disconnected).WaitAsync(pending.Token) == disconnected)
                    return;
                var allow = await request.Decision.Task;
                await Wire.WriteAsync(tls, new Reply(allow, Error: allow ? null : "Edit access was declined on the other PC."), pending.Token);
                if (allow) await disconnected;
            }
            finally
            {
                pending.Cancel();
                try { await disconnected; }
                catch (Exception error) when (IsConnectionFailure(error)) { }
            }
        }
        finally { Interlocked.Exchange(ref _writablePending, 0); }
    }
}
