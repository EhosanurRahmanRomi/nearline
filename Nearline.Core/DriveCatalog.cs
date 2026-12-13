using System.Text.Json.Serialization;

namespace Nearline.Core;

public sealed record DriveItem(int Key, string Name, bool Folder, long Size, int Node = 0, long Modified = 0)
{
    [JsonIgnore] public string Kind => Folder ? "Folder" : "File";
    [JsonIgnore] public string DisplayDate => Modified > 504911232000000000 && Modified < DateTime.MaxValue.Ticks ?
        new DateTime(Modified, DateTimeKind.Utc).ToLocalTime().ToString("dd MMM yy  HH:mm") : "";
    [JsonIgnore] public string DisplaySize => Folder ? "" : Size >= 1_000_000_000 ? $"{Size / 1e9:0.##} GB" :
        Size >= 1_000_000 ? $"{Size / 1e6:0.##} MB" : Size >= 1000 ? $"{Size / 1000d:0.#} KB" : $"{Size} B";
}
public sealed record DriveView(string Location, int Revision, DriveItem[] Items, int Node = 0, long Capacity = 0, long Free = 0);
internal sealed record DriveCommand(string Action, int Revision = 0, int Key = -1, int Node = 0, long Offset = 0, int Length = 0, long Modified = 0);
internal sealed record DriveResponse(string Location = "", int Revision = 0, int Count = 0, string? Error = null,
    string? Saved = null, int Node = 0, long Capacity = 0, long Free = 0, int Payload = 0);

// The offering PC alone chooses local paths. A remote request can select
// only an item issued in this particular TLS connection.
internal sealed class DriveCatalog
{
    public const int MaxItems = 100_000;
    private readonly string _root;
    private readonly string _label;
    private string _current;
    private DriveItem[] _items = [];
    private int _revision;
    private readonly Dictionary<string,int> _ids = new(StringComparer.Ordinal);
    private readonly List<string> _paths = [];
    private readonly DriveInfo _disk;
    public DriveCatalog(string root, string label)
    {
        _root = _current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _label = label;
        _disk = new DriveInfo(Path.GetPathRoot(_root)!);
        Register(_root);
    }

    private int Register(string path)
    {
        if (_ids.TryGetValue(path, out var value)) return value;
        if (_paths.Count >= 500_000) throw new InvalidOperationException("Reconnect to refresh this drive.");
        _paths.Add(path);
        return _ids[path] = _paths.Count;
    }

    private string Resolve(int node)
    {
        if (node < 1 || node > _paths.Count) throw new IOException("That item has expired.");
        var path = _paths[node - 1];
        CheckPath(path);
        return path;
    }

    public (string Path, DriveItem Item) SelectNode(int node)
    {
        if (node <= 1) throw new IOException("Select a file or folder.");
        var path = Resolve(node);
        var folder = Directory.Exists(path);
        return (path, new DriveItem(0, Path.GetFileName(path), folder, folder ? 0 : new FileInfo(path).Length, node));
    }

    public async Task<byte[]> ReadBytesAsync(DriveCommand command, CancellationToken token)
    {
        if (command.Node <= 1 || command.Offset < 0 || command.Length is <= 0 or > 1048576)
            throw new IOException("Invalid read.");
        var path = Resolve(command.Node);
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous | FileOptions.RandomAccess);
        if (File.GetLastWriteTimeUtc(file).Ticks != command.Modified) throw new IOException("File changed.");
        var length = RandomAccess.GetLength(file);
        if (command.Offset >= length) return [];
        var data = new byte[(int)Math.Min(command.Length, length - command.Offset)];
        var done = 0;
        while (done < data.Length)
        {
            var read = await RandomAccess.ReadAsync(file, data.AsMemory(done), command.Offset + done, token);
            if (read == 0) throw new IOException("File ended early.");
            done += read;
        }
        return data;
    }

    public static bool Visible(FileSystemInfo item) =>
        !item.Name.StartsWith('.') && ReceivedFile.IsValidName(item.Name) &&
        (item.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0;

    private void CheckPath(string path)
    {
        var relative = Path.GetRelativePath(_root, path);
        if (relative == ".") return;
        var current = _root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            if (!ReceivedFile.IsValidName(part) || part.StartsWith('.')) throw new IOException("Invalid selection.");
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("This item is unavailable.");
        }
    }

    public (string Path, DriveItem Item) Select(DriveCommand command)
    {
        if (_revision != command.Revision || command.Key < 0 || command.Key >= _items.Length)
            throw new IOException("Refresh this folder and select the item again.");
        var item = _items[command.Key];
        var path = Path.Combine(_current, item.Name);
        CheckPath(path);
        if (item.Folder != Directory.Exists(path)) throw new IOException("The item changed.");
        return (path, item);
    }

    public DriveView Read(DriveCommand command, CancellationToken token)
    {
        var next = command.Action switch
        {
            "root" => _root,
            "tree" or "goto" => Resolve(command.Node),
            "profile" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "refresh" => _current,
            "up" => _current == _root ? _root : Path.GetDirectoryName(_current)!,
            "open" => Select(command).Path,
            _ => throw new IOException("Unknown action.")
        };
        CheckPath(next);
        var entries = new List<DriveItem>();
        foreach (var info in new DirectoryInfo(next).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Visible(info)) continue;
                entries.Add(new DriveItem(0, info.Name, info is DirectoryInfo, info is FileInfo f ? f.Length : 0,
                    Register(info.FullName), info.LastWriteTimeUtc.Ticks));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException) { continue; }
            if (entries.Count > MaxItems) throw new IOException("This directory contains too many items.");
        }
        var relative = Path.GetRelativePath(_root, next);
        var location = _label + @"\" + (relative == "." ? "" : relative);
        if (location.Length > 2048) throw new IOException("This path is too long.");
        var sorted = entries.OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select((entry, i) => entry with { Key = i }).ToArray();
        if (command.Action != "tree")
        {
            _current = next;
            _items = sorted;
            ++_revision;
        }
        return new DriveView(location, _revision, sorted, Register(next), _disk.TotalSize, _disk.AvailableFreeSpace);
    }
}
