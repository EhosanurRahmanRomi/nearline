using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Nearline.Core;

// A paired session across loopback. The guest offers a temporary folder, so
// drive requests travel from the host to the guest, against the TCP open.
const int block = 512 * 1024;
const int blocks = 32;
const int delayMs = 10;
var loopback = IPAddress.Loopback;
var folder = Directory.CreateDirectory(Path.Combine("work", "drivebench", Guid.NewGuid().ToString("N"))).FullName;
string Make(string name) => Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
int FreePort()
{
    using var socket = new TcpListener(loopback, 0);
    socket.Start();
    return ((IPEndPoint)socket.LocalEndpoint).Port;
}

var offered = Make("sample");
var file = Path.Combine(offered, "bench.bin");
var data = RandomNumberGenerator.GetBytes(block * blocks);
using var clock = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = clock.Token;
using var hostId = DeviceIdentity.LoadOrCreate(Make("host-id"));
using var guestId = DeviceIdentity.LoadOrCreate(Make("guest-id"));
var key = ExtremeLink.Generate();
using var proxy = new TcpListener(loopback, 0);
proxy.Start();
var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
var hostPort = FreePort();
await using var host = new LanSession("Host", Make("host"), hostId, port: hostPort,
    direct: new ExtremeLink(key, loopback));
await using var guest = new LanSession("Guest", Make("guest"), guestId, port: FreePort(),
    direct: new ExtremeLink(key, loopback, loopback, proxyPort));
var relay = RelayAsync();
try
{
    await File.WriteAllBytesAsync(file, data, token);
    while (host.Peers().Length == 0 || guest.Peers().Length == 0) await Task.Delay(40, token);
    var ready = new TaskCompletionSource<DriveReader>(TaskCreationOptions.RunContinuationsAsynchronously);
    host.DriveOffered += offer => offer.Answer(host.IsPaired(offer.Host));
    host.DriveChanged += (_, reader) => { if (reader != null) ready.TrySetResult(reader); };
    var session = guest.OfferDriveAsync(guest.Peers().Single(), offered, _ => { }, token);
    if (await Task.WhenAny(session, ready.Task) == session) await session;
    var disk = await ready.Task.WaitAsync(token);
    var item = (await disk.BrowseAsync("root")).Items.Single();
    await disk.ReadWindowAsync(item, 0, block, 8);
    var output = new byte[data.Length];
    Console.WriteLine($"Synthetic loopback, {delayMs} ms target delay per request batch. No Wi-Fi or disk mount.");
    foreach (var count in new[] { 1, 8, 8, 1, 1, 8 })
    {
        Array.Clear(output);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < blocks; i += count)
        {
            if (count == 1)
                (await disk.ReadAsync(item, i * block, block)).CopyTo(output, i * block);
            else
            {
                var batch = await disk.ReadWindowAsync(item, i * block, block, count);
                for (int j = 0; j < count; j++) batch[j].CopyTo(output, (i + j) * block);
            }
        }
        sw.Stop();
        if (!data.AsSpan().SequenceEqual(output)) throw new IOException("Read content mismatch.");
        Console.WriteLine($"PASS {count} request(s) per batch, 16 MiB byte-verified in {sw.Elapsed.TotalMilliseconds:F1} ms");
    }
    disk.Disconnect();
    try { await session; } catch (IOException) when (!disk.Connected) { }
}
finally
{
    clock.Cancel();
    proxy.Stop();
    File.Delete(file);
    await relay;
}

async Task RelayAsync()
{
    var tasks = new List<Task>();
    try
    {
        while (!token.IsCancellationRequested)
            tasks.Add(BridgeAsync(await proxy.AcceptTcpClientAsync(token)));
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    await Task.WhenAll(tasks);
}

async Task BridgeAsync(TcpClient inbound)
{
    using var client = inbound;
    using var upstream = new TcpClient(AddressFamily.InterNetwork);
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    upstream.NoDelay = client.NoDelay = true;
    try
    {
        await upstream.ConnectAsync(loopback, hostPort, token);
        var fromGuest = client.GetStream();
        var fromHost = upstream.GetStream();
        var requests = DelayRequestsAsync(fromHost, fromGuest, stop.Token);
        var responses = fromGuest.CopyToAsync(fromHost, stop.Token);
        await Task.WhenAny(requests, responses);
        stop.Cancel();
        await Task.WhenAll(requests, responses);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    catch (IOException) when (stop.IsCancellationRequested) { }
}

static async Task DelayRequestsAsync(NetworkStream source, NetworkStream target, CancellationToken stop)
{
    var buffer = new byte[16 * 1024];
    while (true)
    {
        var count = await source.ReadAsync(buffer, stop);
        if (count == 0) return;
        // Batch commands that were already queued while the first was in transit.
        await Task.Delay(delayMs, stop);
        while (source.DataAvailable && count < buffer.Length)
        {
            var extra = await source.ReadAsync(buffer.AsMemory(count), stop);
            if (extra == 0) break;
            count += extra;
        }
        await target.WriteAsync(buffer.AsMemory(0, count), stop);
    }
}
