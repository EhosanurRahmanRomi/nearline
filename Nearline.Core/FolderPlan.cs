namespace Nearline.Core;

// Directories precede their children. Each file follows its own short header,
// with no round trip or archive between files.
public sealed class FolderPlan
{
    internal const int MaxEntries = 250_000;
    private const int MaxPath = 2048;
    internal sealed record Entry(string Name, bool Folder, long Size);
    internal List<Entry> Entries { get; } = [];
    internal string Root { get; }
    internal long LargestFile { get; private set; }
    public long Size { get; private set; }
    private FolderPlan(string root) => Root = root;

    public static FolderPlan Create(string directory, CancellationToken token) => Build(directory, token, false);

    internal static FolderPlan Build(string directory, CancellationToken token, bool visibleOnly)
    {
        var root = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
        if (root.Parent is null) throw new IOException("Open Drives to share a whole drive.");
        if (!ReceivedFile.IsValidName(root.Name)) throw new IOException("Rename this folder before sending it.");
        var plan = new FolderPlan(root.FullName);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            CheckLink(folder);
            if (visibleOnly && !DriveCatalog.Visible(folder)) throw new IOException("Folder is unavailable.");
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (visibleOnly && !DriveCatalog.Visible(item)) continue;
                if (plan.Entries.Count >= MaxEntries) throw new IOException("Send up to 250,000 items per folder.");
                CheckLink(item);
                var name = Path.GetRelativePath(plan.Root, item.FullName).Replace('\\', '/');
                if (name.Length > MaxPath || !ReceivedFile.IsValidName(item.Name))
                    throw new IOException($"Shorten or rename “{item.Name}” before sending this folder.");
                long length = 0;
                if (item is DirectoryInfo subfolder) pending.Push(subfolder);
                else length = ((FileInfo)item).Length;
                if (length > long.MaxValue - plan.Size) throw new IOException("The folder is too large.");
                plan.Size += length;
                plan.LargestFile = Math.Max(plan.LargestFile, length);
                plan.Entries.Add(new Entry(name, item is DirectoryInfo, length));
            }
        }
        return plan;
    }

    private static void CheckLink(FileSystemInfo item)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget is not null)
            throw new IOException($"“{item.Name}” is a link or junction. Send the original folder instead.");
    }

    private static string Destination(string root, Entry entry, HashSet<string> directories)
    {
        var name = entry.Name;
        if (name is not { Length: > 0 and <= MaxPath } || name.Contains('\\') ||
            name.Split('/').Any(segment => !ReceivedFile.IsValidName(segment)))
            throw new IOException("Invalid folder entry.");
        var slash = name.LastIndexOf('/');
        if (slash >= 0 && !directories.Contains(name[..slash]))
            throw new IOException("Missing parent folder.");
        var full = Path.GetFullPath(Path.Combine(root, name));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid folder path.");
        if (entry.Folder)
        {
            if (!directories.Add(name) || Directory.Exists(full)) throw new IOException("Duplicate subfolder.");
            Directory.CreateDirectory(full);
        }
        return full;
    }

    internal static async Task CopyAsync(string root, int count, long total, List<Stream> streams,
        FolderPlan? source, Action<long> progress, CancellationTokenSource timeout, bool packed)
    {
        var sending = source is not null;
        var directories = new HashSet<string>(StringComparer.Ordinal);
        // Combine small writes into TLS records. The caller owns the stream
        // and needs it for the receipt, so flush only on successful completion.
        Stream[] primary = [sending ? new BufferedStream(streams[0], 64 * 1024) : streams[0]];
        long done = 0;
        long last = Environment.TickCount64;
        void Report(long value)
        {
            var now = Environment.TickCount64;
            if (now - last < 150 && done + value < total) return;
            last = now;
            progress(done + value);
        }

        for (var index = 0; index < count; index++)
        {
            timeout.CancelAfter(Wire.IdleLimit);
            var entry = source is null ? await Wire.ReadAsync<Entry>(primary[0], timeout.Token) : source.Entries[index];
            if (entry.Size < 0 || entry.Size > total - done || entry.Folder && entry.Size != 0)
                throw new IOException("Invalid folder size.");
            var path = sending ? Path.Combine(root, entry.Name) : Destination(root, entry, directories);
            if (entry.Folder)
            {
                if (sending) await Wire.WriteAsync(primary[0], entry, timeout.Token);
                continue;
            }
            if (sending) CheckLink(new FileInfo(path));
            using var handle = File.OpenHandle(path, sending ? FileMode.Open : FileMode.CreateNew,
                sending ? FileAccess.Read : FileAccess.Write, sending ? FileShare.Read : FileShare.None,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (sending && RandomAccess.GetLength(handle) != entry.Size)
                throw new IOException($"“{Path.GetFileName(path)}” changed while sending. Try again.");
            if (sending) await Wire.WriteAsync(primary[0], entry, timeout.Token);
            if (entry.Size == 0) continue;
            var large = entry.Size >= FileTransfer.PackingThreshold;
            if (large && sending) await primary[0].FlushAsync(timeout.Token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var transfer = new FileTransfer(handle, entry.Size, sending, Report, large && packed);
            IReadOnlyList<Stream> channels = entry.Size >= FileTransfer.ParallelThreshold ? streams :
                large ? [streams[0]] : primary;
            await transfer.CopyAsync(channels, true, timeout.Token);
            done += entry.Size;
        }
        if (done != total) throw new IOException("The folder ended before all data arrived.");
        timeout.CancelAfter(Wire.IdleLimit);
        if (sending) await primary[0].FlushAsync(timeout.Token);
    }
}
