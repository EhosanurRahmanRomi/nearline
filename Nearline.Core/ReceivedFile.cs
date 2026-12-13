namespace Nearline.Core;

internal static class ReceivedFile
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    public static bool IsValidName(string? name) => name is { Length: > 0 and <= 255 } &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.') && !name.EndsWith(' ') &&
        !Reserved.Contains(name.Split('.', 2)[0].TrimEnd()) && !name.StartsWith(".nearline-", StringComparison.OrdinalIgnoreCase);

    public static string TemporaryPath(string directory) => Path.Combine(directory, $".nearline-{Guid.NewGuid():N}.part");

    public static async Task<string> CommitAsync(string directory, string temporary, string name, bool folder)
    {
        // A previewer or indexer may hold the downloaded folder open. Keep the
        // completed item under its real name inside the staging directory if
        // Windows still denies the rename after the retry window.
        int[] delays = [60, 120, 250, 500, 900, 1400, 2000, 2500];
        for (var retry = 0; ; retry++)
        {
            try { return Commit(directory, temporary, name, folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (retry < delays.Length && (error.HResult & 0xffff) is 5 or 32 or 33 or 170)
                {
                    await Task.Delay(delays[retry]);
                    continue;
                }
                if (folder ? Directory.Exists(temporary) : File.Exists(temporary)) return temporary;
                throw;
            }
        }
    }

    private static string Commit(string directory, string temporary, string name, bool folder)
    {
        for (var index = 0; index < 10_000; index++)
        {
            var candidate = Path.Combine(directory, index == 0 ? name : NumberedName(name, index, folder));
            if (File.Exists(candidate) || Directory.Exists(candidate)) continue;
            try
            {
                if (folder) Directory.Move(temporary, candidate);
                else File.Move(temporary, candidate);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
        }
        throw new IOException("Too many files share this name in the receive folder.");
    }

    private static string NumberedName(string name, int index, bool folder)
    {
        var suffix = $" ({index})";
        var extension = folder ? "" : Path.GetExtension(name);
        var stem = name[..(name.Length - extension.Length)];
        if (extension.Length > 255 - suffix.Length - 1)
        {
            stem = name;
            extension = "";
        }
        var limit = Math.Min(stem.Length, 255 - suffix.Length - extension.Length);
        if (limit > 0 && limit < stem.Length && char.IsHighSurrogate(stem[limit - 1])) limit--;
        return stem[..limit] + suffix + extension;
    }
}
