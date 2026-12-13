using System.Buffers.Binary;
using System.Text.Json;

namespace Nearline.Core;

internal sealed record Request(int Version, string Action, string? Device, string? FileName = null, long Size = 0,
    bool Parallel = false, string? JoinId = null, int Streams = 0, int Index = 0, int Entries = 0, bool Packed = false);
internal sealed record Reply(bool Ok, string? Device = null, string? SavedAs = null, string? Error = null, string? JoinId = null,
    int Streams = 0, bool Packed = false);
internal sealed record Announcement(string App, int Version, string Fingerprint, string Device, int Port, bool Ready);

internal static class Wire
{
    public const int Version = 1;
    public const string App = "Nearline";
    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(45);
    private const int MaxHeader = 16 * 1024;

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token);
        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length is <= 0 or > MaxHeader) throw new IOException("The other device sent an invalid message.");
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize<T>(data) ?? throw new IOException("The other device sent an empty message.");
    }

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(message);
        if (data.Length > MaxHeader) throw new IOException("The transfer message is too large.");
        var frame = new byte[4 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, data.Length);
        data.CopyTo(frame, 4);
        await stream.WriteAsync(frame, token);
    }

    public static string DeviceName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Windows PC";
        var name = new string(value.Take(64).Where(character =>
            !char.IsControl(character) && char.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        return name.Length == 0 ? "Windows PC" : name;
    }
}
