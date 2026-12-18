using DokanNet;
using DokanNet.Logging;
using Nearline.Core;
using System.IO;
using System.Security.AccessControl;
using Access = DokanNet.FileAccess;

namespace Nearline.Desktop;

// The mounted volume only exposes identifiers seen on the approved TLS session.
// Explorer names are looked up locally. No Windows path is sent over the network.
internal sealed class ExplorerDrive : IDokanOperations, IDisposable
{
    private readonly DriveReader _reader;
    private readonly string _label;
    private readonly object _sync = new();
    private readonly Dictionary<int,(long At, DriveView View, Dictionary<string,DriveItem> Names)> _folders = [];
    private readonly Dictionary<(int Id,long Offset,long Version),byte[]> _blocks = [];
    private readonly Queue<(int Id,long Offset,long Version)> _blockOrder = new();
    private readonly DriveItem _root = new(-1, "", true, 0, 1);
    private const int BlockSize = 512 * 1024;
    private sealed record Window(int Node, long Version, long Start, int Count, Task<byte[][]> Data);
    private Window? _next;
    private (int Id, long Offset, long Version)? _previous;
    private long _capacity, _free;
    private readonly Dokan _dokan;
    private DokanInstance? _instance;
    private int _closed;
    public string Letter { get; }
    public bool Running => _instance?.IsFileSystemRunning() == true && _reader.Connected;
    public static bool Installed => File.Exists(Path.Combine(Environment.SystemDirectory,"dokan2.dll"));
    public event Action<string,long,long>? Reading;
    public ExplorerDrive(DriveReader reader, DriveView root, string letter)
    {
        if (letter is not [>= 'D' and <= 'Z', ':'] || DriveInfo.GetDrives().Any(d => d.Name.StartsWith(letter,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose another free drive letter.");
        if (root.Node != 1 || !reader.Connected) throw new IOException("Update both PCs to Nearline 1.6 or later for Explorer access.");
        _reader = reader;
        Letter = letter;
        _label = "Nearline " + reader.Offer.Label[0] + " - " +
            new string(reader.Offer.Host.Name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(16).ToArray());
        Store(root);
        _dokan = new Dokan(new NullLogger());
        try
        {
            _instance = new DokanInstanceBuilder(_dokan).ConfigureOptions(options =>
            {
                options.MountPoint = letter + @"\";
                options.Options = DokanOptions.FixedDrive | DokanOptions.CurrentSession | DokanOptions.WriteProtection;
                options.TimeOut = TimeSpan.FromSeconds(65);
            }).Build(this);
        }
        catch { _dokan.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed,1) != 0) return;
        try { _instance?.Dispose(); }
        finally { _dokan.Dispose(); }
    }

    private void Store(DriveView view)
    {
        while (_folders.Count >= 50 || _folders.Count > 0 && _folders.Values.Sum(v => v.Names.Count) + view.Items.Length > 150_000)
            _folders.Remove(_folders.MinBy(p=>p.Value.At).Key);
        var names = new Dictionary<string,DriveItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in view.Items) names.TryAdd(item.Name, item);
        _folders[view.Node] = (Environment.TickCount64,view,names);
        _capacity = Math.Max(0,view.Capacity);
        _free = Math.Clamp(view.Free,0,_capacity);
    }

    private Dictionary<string,DriveItem> Children(int node)
    {
        if (!_folders.TryGetValue(node,out var value) || Environment.TickCount64 - value.At > 6000)
        {
            var view = _reader.GetDirectoryAsync(node).GetAwaiter().GetResult();
            if (view.Node!=node) throw new IOException("Directory unavailable.");
            Store(view);
        }
        return _folders[node].Names;
    }

    private DriveItem? Lookup(string name)
    {
        if (!_reader.Connected || _closed != 0) return null;
        var current = _root;
        foreach (var part in name.Split('\\',StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Contains(':') || part is "." or ".." || !current.Folder ||
                !Children(current.Node).TryGetValue(part, out var next)) return null;
            current = next;
        }
        return current;
    }

    private static FileInformation Info(DriveItem item)
    {
        var date = item.Modified > 504911232000000000 && item.Modified < DateTime.MaxValue.Ticks ?
            new DateTime(item.Modified, DateTimeKind.Utc) : DateTime.UnixEpoch;
        return new FileInformation
        {
            FileName = item.Name,
            Attributes = item.Folder ? FileAttributes.Directory : FileAttributes.Normal,
            Length = item.Size, CreationTime = date, LastWriteTime = date, LastAccessTime = date
        };
    }

    public NtStatus CreateFile(string name, Access access, FileShare share, FileMode mode, FileOptions options,
        FileAttributes attributes, IDokanFileInfo info)
    {
        if (mode is not (FileMode.Open or FileMode.OpenOrCreate) ||
            (access & (Access.WriteData|Access.AppendData|Access.GenericWrite|Access.Delete|Access.DeleteChild)) != 0)
            return DokanResult.AccessDenied;
        try
        {
            lock (_sync)
            {
                var item = Lookup(name);
                if (item == null) return DokanResult.FileNotFound;
                if (info.IsDirectory && !item.Folder) return DokanResult.NotADirectory;
                info.IsDirectory = item.Folder;
                info.Context = item;
                return DokanResult.Success;
            }
        }
        catch { return DokanResult.AccessDenied; }
    }

    public NtStatus GetFileInformation(string name, out FileInformation fileInfo, IDokanFileInfo info)
    {
        fileInfo = default;
        try
        {
            lock (_sync)
            {
                var file = info.Context as DriveItem ?? Lookup(name);
                if (file is null) return DokanResult.FileNotFound;
                fileInfo = Info(file);
                return DokanResult.Success;
            }
        }
        catch { return DokanResult.NotReady; }
    }

    public NtStatus FindFiles(string name, out IList<FileInformation> files, IDokanFileInfo info) =>
        FindFilesWithPattern(name, "*", out files, info);
    public NtStatus FindFilesWithPattern(string name, string pattern, out IList<FileInformation> files, IDokanFileInfo info)
    {
        files = new List<FileInformation>();
        try
        {
            lock (_sync)
            {
                var folder = Lookup(name);
                if (folder is not { Folder:true }) return DokanResult.PathNotFound;
                foreach (var item in Children(folder.Node).Values)
                    if (pattern is "*" or "*.*" || DokanHelper.DokanIsNameInExpression(pattern, item.Name, true))
                        files.Add(Info(item));
                return DokanResult.Success;
            }
        }
        catch { return DokanResult.AccessDenied; }
    }

    private byte[] LoadBlock(DriveItem item, long start)
    {
        var key = (item.Node, start, item.Modified);
        if (_blocks.TryGetValue(key, out var cached)) return cached;

        var sequential = _previous == (item.Node, start - BlockSize, item.Modified);
        long first;
        byte[][] data;
        if (_next is { } next && next.Node == item.Node && next.Version == item.Modified &&
            start >= next.Start && start - next.Start < next.Count * BlockSize)
        {
            _next = null;
            first = next.Start;
            data = next.Data.GetAwaiter().GetResult();
            sequential = true;
        }
        else
        {
            first = start;
            var count = sequential ? WindowSize(item.Size - first) : 1;
            data = _reader.ReadWindowAsync(item, first, BlockSize, count).GetAwaiter().GetResult();
        }
        for (var i = 0; i < data.Length; i++)
        {
            var position = (item.Node, first + i * BlockSize, item.Modified);
            if (!_blocks.ContainsKey(position))
            {
                if (_blocks.Count >= 24) _blocks.Remove(_blockOrder.Dequeue());
                _blockOrder.Enqueue(position);
            }
            _blocks[position] = data[i];
        }
        var bytes = data.Sum(block => block.Length);
        Reading?.Invoke(item.Name, bytes, item.Size);
        var end = first + bytes;
        _previous = (item.Node, first + (data.Length - 1) * BlockSize, item.Modified);
        if (sequential && end < item.Size && (_next is null || _next.Data.IsCompleted))
        {
            var count = WindowSize(item.Size - end);
            var read = _reader.ReadWindowAsync(item, end, BlockSize, count);
            // An unrelated seek can supersede a speculative read.
            _ = read.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _next = new Window(item.Node, item.Modified, end, count, read);
        }
        return data[(int)((start - first) / BlockSize)];
    }

    private static int WindowSize(long remaining) => (int)Math.Min(8, (remaining - 1) / BlockSize + 1);

    public NtStatus ReadFile(string name, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        bytesRead=0;
        if (offset < 0) return DokanResult.InvalidParameter;
        try
        {
            lock (_sync)
            {
                if (!_reader.Connected || _closed != 0) return DokanResult.NotReady;
                var item = info.Context as DriveItem ?? Lookup(name);
                if (item is not { Folder:false }) return DokanResult.FileNotFound;
                while (bytesRead < buffer.Length && offset < item.Size)
                {
                    var start = offset / BlockSize * BlockSize;
                    var block = LoadBlock(item, start);
                    var relative = (int)(offset-start);
                    var count = Math.Min(block.Length-relative,buffer.Length-bytesRead);
                    if (count <= 0) return NtStatus.DataError;
                    Buffer.BlockCopy(block,relative,buffer,bytesRead,count);
                    offset+=count;
                    bytesRead+=count;
                }
                return DokanResult.Success;
            }
        }
        catch { return NtStatus.DataError; }
    }

    public NtStatus GetVolumeInformation(out string label,out FileSystemFeatures features,out string fs,out uint maxLength,IDokanFileInfo info)
    {
        label=_label;
        fs="Nearline";
        maxLength=255;
        features=FileSystemFeatures.ReadOnlyVolume | FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk;
        return DokanResult.Success;
    }
    public NtStatus GetDiskFreeSpace(out long available,out long total,out long free,IDokanFileInfo info)
    {
        total=_capacity;
        available=free=_free;
        return DokanResult.Success;
    }
    public void Cleanup(string name,IDokanFileInfo info) { }
    public void CloseFile(string name,IDokanFileInfo info) => info.Context=null;
    public NtStatus Mounted(string name,IDokanFileInfo info) => DokanResult.Success;
    public NtStatus Unmounted(IDokanFileInfo info) => DokanResult.Success;
    public NtStatus FlushFileBuffers(string name,IDokanFileInfo info) => DokanResult.Success;
    public NtStatus GetFileSecurity(string name,out FileSystemSecurity security,AccessControlSections sections,IDokanFileInfo info)
    { security=null!; return DokanResult.NotImplemented; }
    public NtStatus FindStreams(string name,out IList<FileInformation> streams,IDokanFileInfo info)
    { streams=new List<FileInformation>(); return DokanResult.NotImplemented; }
    public NtStatus SetFileSecurity(string name,FileSystemSecurity security,AccessControlSections sections,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus WriteFile(string name,byte[] data,out int written,long offset,IDokanFileInfo info)
    { written=0; return DokanResult.AccessDenied; }
    public NtStatus LockFile(string name,long offset,long size,IDokanFileInfo info) => DokanResult.NotImplemented;
    public NtStatus UnlockFile(string name,long offset,long size,IDokanFileInfo info) => DokanResult.NotImplemented;
    public NtStatus SetFileAttributes(string name,FileAttributes attributes,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus SetFileTime(string name,DateTime? creation,DateTime? access,DateTime? modified,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus SetAllocationSize(string name,long size,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus SetEndOfFile(string name,long size,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus DeleteFile(string name,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus DeleteDirectory(string name,IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus MoveFile(string name,string destination,bool replace,IDokanFileInfo info) => DokanResult.AccessDenied;
}
