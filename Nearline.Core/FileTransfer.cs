using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.Win32.SafeHandles;

namespace Nearline.Core;

internal sealed class FileTransfer(SafeFileHandle file, long length, bool sending, Action<long> progress, bool packed = false)
{
    public const long PackingThreshold = 64 * 1024;
    public const long ParallelThreshold = 32L * 1024 * 1024;
    public const int MaxStreams = 4;
    private const int BlockSize = 256 * 1024;
    private readonly object _progressLock = new();
    private readonly HashSet<long> _receivedBlocks = [];
    private long _nextBlock = -1;
    private long _completed;
    private long _lastReport = Environment.TickCount64;

    public async Task CopyAsync(IReadOnlyList<Stream> streams, bool adaptive, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (streams.Count == 1 && !packed)
        {
            await CopyRangeAsync(streams[0], 0, length, stop);
            return;
        }
        if (adaptive || packed)
        {
            // Each free stream takes the next block, so one slower connection
            // cannot leave the other streams idle for the second half of a file.
            await Task.WhenAll(streams.Select(stream => CopyBlocksAsync(stream, stop)));
            if (_completed != length) throw new IOException("The file ended before all blocks arrived.");
            return;
        }
        // Version 1.1 uses two fixed ranges and no block headers.
        var midpoint = length / 2;
        await Task.WhenAll(CopyRangeAsync(streams[0], 0, midpoint, stop),
                           CopyRangeAsync(streams[1], midpoint, length, stop));
    }

    private async Task CopyBlocksAsync(Stream network, CancellationTokenSource stop)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        var headerSize = sizeof(long) + (packed ? sizeof(int) : 0);
        var payloadSize = BlockSize - headerSize;
        var header = buffer.AsMemory(0, headerSize);
        var blocks = 1 + (length - 1) / payloadSize;
        var compressed = packed ? ArrayPool<byte>.Shared.Rent(BlockSize) : null;
        var skipCompression = 0;
        try
        {
            while (true)
            {
                idle.CancelAfter(Wire.IdleLimit);
                long index;
                if (sending)
                {
                    index = Interlocked.Increment(ref _nextBlock);
                    BinaryPrimitives.WriteInt64BigEndian(header.Span, index < blocks ? index : -1);
                    if (index >= blocks)
                    {
                        if (packed) BinaryPrimitives.WriteInt32BigEndian(header.Span[8..], 0);
                        await network.WriteAsync(header, idle.Token);
                        return;
                    }
                }
                else
                {
                    await network.ReadExactlyAsync(header, idle.Token);
                    index = BinaryPrimitives.ReadInt64BigEndian(header.Span);
                    if (index == -1) return;
                    lock (_receivedBlocks)
                    {
                        if (index < 0 || index >= blocks || !_receivedBlocks.Add(index))
                            throw new IOException("Received an invalid or duplicate file block.");
                    }
                }

                var offset = index * payloadSize;
                var data = buffer.AsMemory(headerSize, (int)Math.Min(payloadSize, length - offset));
                if (sending)
                {
                    var read = 0;
                    while (read < data.Length)
                    {
                        var size = await RandomAccess.ReadAsync(file, data[read..], offset + read, idle.Token);
                        if (size == 0) throw new EndOfStreamException("The source file ended early.");
                        read += size;
                    }
                    var outgoing = buffer.AsMemory(0, headerSize + data.Length);
                    if (packed)
                    {
                        // Quality 1 keeps CPU cost low. Require a real saving
                        // and periodically resample already compressed media.
                        var encoded = 0;
                        if (skipCompression > 0) skipCompression--;
                        else if (data.Length >= 1024 && !BrotliEncoder.TryCompress(data.Span,
                            compressed.AsSpan(headerSize, data.Length - data.Length / 32), out encoded, 1, 18))
                        {
                            encoded = 0;
                            skipCompression = 7;
                        }
                        BinaryPrimitives.WriteInt32BigEndian(header.Span[8..], encoded);
                        if (encoded > 0)
                        {
                            header.CopyTo(compressed);
                            outgoing = compressed.AsMemory(0, headerSize + encoded);
                        }
                    }
                    await network.WriteAsync(outgoing, idle.Token);
                }
                else
                {
                    var encoded = packed ? BinaryPrimitives.ReadInt32BigEndian(header.Span[8..]) : 0;
                    if (encoded < 0 || encoded >= data.Length) throw new IOException("Invalid compressed block length.");
                    if (encoded == 0) await network.ReadExactlyAsync(data, idle.Token);
                    else
                    {
                        var input = compressed.AsMemory(0, encoded);
                        await network.ReadExactlyAsync(input, idle.Token);
                        if (!BrotliDecoder.TryDecompress(input.Span, data.Span, out var decoded) || decoded != data.Length)
                            throw new IOException("The compressed block did not match its declared size.");
                    }
                    await RandomAccess.WriteAsync(file, data, offset, idle.Token);
                }
                Report(data.Length);
            }
        }
        catch
        {
            await stop.CancelAsync();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (compressed is not null) ArrayPool<byte>.Shared.Return(compressed);
        }
    }

    private async Task CopyRangeAsync(Stream network, long offset, long end, CancellationTokenSource stop)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            while (offset < end)
            {
                var block = buffer.AsMemory(0, (int)Math.Min(BlockSize, end - offset));
                idle.CancelAfter(Wire.IdleLimit);
                if (sending)
                {
                    var read = await RandomAccess.ReadAsync(file, block, offset, idle.Token);
                    if (read == 0) throw new EndOfStreamException("The file ended early.");
                    block = block[..read];
                    await network.WriteAsync(block, idle.Token);
                }
                else
                {
                    await network.ReadExactlyAsync(block, idle.Token);
                    await RandomAccess.WriteAsync(file, block, offset, idle.Token);
                }
                offset += block.Length;
                Report(block.Length);
            }
        }
        catch
        {
            await stop.CancelAsync();
            throw;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void Report(int count)
    {
        lock (_progressLock)
        {
            _completed += count;
            var now = Environment.TickCount64;
            if (now - _lastReport < 150 && _completed != length) return;
            _lastReport = now;
            progress(_completed);
        }
    }
}
