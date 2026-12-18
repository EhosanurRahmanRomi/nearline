using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Nearline.Core;

// One short-lived key binds the two certificate identities to this hotspot session.
// Neither the code nor an unkeyed discovery announcement is sent by Nearline.
public sealed class ExtremeLink
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int Length = 12;
    private readonly byte[] _key;
    private string? _other;
    public IPAddress Local { get; }
    public IPAddress? Host { get; }
    public int HostPort { get; }

    public ExtremeLink(string code, IPAddress local, IPAddress? host = null, int hostPort = LanSession.Port)
    {
        _key = Encoding.ASCII.GetBytes(Normalize(code));
        Local = local;
        Host = host;
        HostPort = hostPort;
    }

    public static string Generate() => RandomNumberGenerator.GetString(Alphabet, Length);
    public static string Normalize(string text)
    {
        var code = text.Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
        if (code.Length != Length || !code.All(Alphabet.Contains))
            throw new ArgumentException("Enter the 12 characters shown on the hotspot PC. The code has no I, O, 0 or 1.");
        return code;
    }

    public static string NetworkName(string code)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes("Nearline Wi-Fi " + Normalize(code)));
        return "Nearline-" + Convert.ToHexString(hash.AsSpan(0, 3));
    }

    internal bool Matches(string fingerprint) => Volatile.Read(ref _other) == fingerprint;

    internal string Proof(string role, string sender, string receiver)
    {
        var data = Encoding.ASCII.GetBytes($"Nearline Extreme 1|{role}|{sender}|{receiver}");
        return Convert.ToHexString(HMACSHA256.HashData(_key, data));
    }

    internal bool Verify(string? proof, string role, string sender, string receiver)
    {
        if (proof?.Length != 64 || !CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(proof), Encoding.ASCII.GetBytes(Proof(role, sender, receiver)))) return false;
        var other = Interlocked.CompareExchange(ref _other, sender, null);
        return other is null || other == sender;
    }
}
