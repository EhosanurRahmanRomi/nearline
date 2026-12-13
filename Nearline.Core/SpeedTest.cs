using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;

namespace Nearline.Core;

public sealed record SpeedSample(int Streams, double MegabytesPerSecond);
public sealed record SpeedResult(SpeedSample Best, IReadOnlyList<SpeedSample> Samples);

public sealed partial class LanSession
{
    private const string SpeedAction = "speed-v1";
    private const int TestBlockSize = 64 * 1024;
    private const int MaxTestBlocks = 2048;
    private static readonly TimeSpan SampleDuration = TimeSpan.FromSeconds(2);
    private readonly ConcurrentDictionary<(string Id, IPAddress Address), SpeedResult> _results = new();
    private int _testing;

    public SpeedResult? LastSpeedTest(Peer peer) =>
        _results.GetValueOrDefault((peer.Fingerprint, peer.Address));

    private int SelectStreamCount(Peer peer, long length)
    {
        if (length < FileTransfer.ParallelThreshold) return 1;
        var measured = LastSpeedTest(peer);
        if (measured is not null) return measured.Best.Streams;
        return length >= 128L * 1024 * 1024 ? FileTransfer.MaxStreams : 2;
    }

    public async Task<SpeedResult> TestSpeedAsync(Peer peer, Action<int> stage, CancellationToken token)
    {
        if (!IsLocal(peer.Address)) throw new IOException("The destination is no longer on this local network.");
        if (Interlocked.Exchange(ref _testing, 1) != 0) throw new IOException("A speed test is already in progress.");
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _sessionToken);
            var results = new List<SpeedSample>();
            foreach (var count in new[] { 1, 2, 4 })
            {
                stage(count);
                var speed = await MeasureAsync(peer, count, stop.Token);
                results.Add(new SpeedSample(count, speed));
            }
            stop.Token.ThrowIfCancellationRequested();
            var result = new SpeedResult(results.MaxBy(sample => sample.MegabytesPerSecond)!, results);
            _results[(peer.Fingerprint, peer.Address)] = result;
            return result;
        }
        finally { Volatile.Write(ref _testing, 0); }
    }

    private async Task<double> MeasureAsync(Peer peer, int count, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(14));
        var request = new Request(Wire.Version, SpeedAction, _device);
        var channels = new Channel?[count];
        try
        {
            await Task.WhenAll(Enumerable.Range(0, count).Select(async index =>
            {
                channels[index] = await OpenChannelAsync(peer, request, limit.Token);
            }));

            // All handshakes finish before timing starts. Count bytes only after
            // the remote end has drained the stream and acknowledged the sample.
            var block = RandomNumberGenerator.GetBytes(TestBlockSize);
            block[0] = 1;
            var clock = Stopwatch.StartNew();
            var samples = await Task.WhenAll(channels.Select(channel =>
                SendSampleAsync(channel!.Stream, block, MaxTestBlocks / count, clock, limit.Token)));
            return samples.Sum() / 1_000_000d / clock.Elapsed.TotalSeconds;
        }
        finally
        {
            foreach (var channel in channels) channel?.Dispose();
        }
    }

    private static async Task<long> SendSampleAsync(SslStream stream, byte[] block, int maxBlocks,
        Stopwatch clock, CancellationToken token)
    {
        long sent = 0;
        do
        {
            await stream.WriteAsync(block, token);
            sent += block.Length;
        }
        while (clock.Elapsed < SampleDuration && sent < (long)maxBlocks * block.Length);
        await stream.WriteAsync(new byte[] { 0 }, token);
        EnsureAccepted(await Wire.ReadAsync<Reply>(stream, token));
        return sent;
    }

    private static async Task ReceiveSpeedTestAsync(SslStream stream, CancellationTokenSource timeout)
    {
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var block = ArrayPool<byte>.Shared.Rent(TestBlockSize);
        try
        {
            await Wire.WriteAsync(stream, new Reply(true), timeout.Token);
            for (var index = 0; index <= MaxTestBlocks; index++)
            {
                await stream.ReadExactlyAsync(block.AsMemory(0, 1), timeout.Token);
                if (block[0] == 0)
                {
                    await Wire.WriteAsync(stream, new Reply(true), timeout.Token);
                    return;
                }
                if (block[0] != 1 || index == MaxTestBlocks) throw new IOException("Invalid speed test data.");
                await stream.ReadExactlyAsync(block.AsMemory(1, TestBlockSize - 1), timeout.Token);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }
}
