using DokanNet;
using DokanNet.Logging;
using Nearline.Core;
using System.IO;
using System.Security.AccessControl;
using Access = DokanNet.FileAccess;

namespace Nearline.Desktop;

internal sealed class EditableExplorerDrive : IDokanOperations, IDisposable
{
    private sealed class OpenEntry(string path)
    {
        public string Path { get; set; } = path;
    }

    private readonly EditDriveClient _client;
    private readonly Dokan _dokan;
    private readonly DokanInstance _mount;
    private readonly string _label;
    private int _closed;
    private readonly object _spaceLock = new();
    private long _spaceAt, _capacity, _free;
    public string Letter { get; }

    public EditableExplorerDrive(EditDriveClient client, string letter)
    {
        if (letter is not [>= 'D' and <= 'Z', ':'] || DriveInfo.GetDrives().Any(d => d.Name.StartsWith(letter, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("That drive letter is unavailable.");
        _client = client;
        Letter = letter;
        _label = "Nearline - " + new string(client.Peer.Name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(20).ToArray());
        _dokan = new Dokan(new NullLogger());
        try
        {
            _mount = new DokanInstanceBuilder(_dokan).ConfigureOptions(options =>
            {
                options.MountPoint = letter + @"\";
                options.Options = DokanOptions.FixedDrive | DokanOptions.CurrentSession;
                options.TimeOut = TimeSpan.FromSeconds(65);
            }).Build(this);
        }
        catch { _dokan.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _client.Dispose();
        try { _mount.Dispose(); }
        finally { _dokan.Dispose(); }
    }

    private static string Route(string name, IDokanFileInfo info) =>
        info.Context is OpenEntry entry ? entry.Path : name.TrimStart('\\');

    private static NtStatus Error(Exception error) => (error.HResult & 0xffff) switch
    {
        2 => DokanResult.FileNotFound,
        3 => DokanResult.PathNotFound,
        5 => DokanResult.AccessDenied,
        32 or 33 => NtStatus.SharingViolation,
        80 or 183 => DokanResult.FileExists,
        87 => DokanResult.InvalidParameter,
        112 => DokanResult.DiskFull,
        145 => DokanResult.DirectoryNotEmpty,
        267 => DokanResult.NotADirectory,
        _ => NtStatus.DataError
    };

    private static bool FileError(Exception error) => error is IOException or UnauthorizedAccessException or OperationCanceledException or
        ObjectDisposedException or System.Net.Sockets.SocketException or ArgumentException;

    public NtStatus CreateFile(string name, Access access, FileShare share, FileMode mode, FileOptions options,
        FileAttributes attributes, IDokanFileInfo info)
    {
        try
        {
            var path = Route(name, info);
            var write = (access & (Access.WriteData | Access.AppendData | Access.GenericWrite | Access.GenericAll)) != 0;
            if (path.Length == 0)
            {
                if (mode is not (FileMode.Open or FileMode.OpenOrCreate)) return DokanResult.AccessDenied;
                info.IsDirectory = true;
                return DokanResult.Success;
            }
            var (item, existing) = _client.Open(path, mode, info.IsDirectory, write);
            info.IsDirectory = item.Folder;
            info.Context = new OpenEntry(path);
            return existing && mode is FileMode.OpenOrCreate or FileMode.Create ? DokanResult.AlreadyExists : DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus GetFileInformation(string name, out FileInformation fileInfo, IDokanFileInfo info)
    {
        fileInfo = default;
        try { fileInfo = Information(_client.Stat(Route(name, info))); return DokanResult.Success; }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    private static FileInformation Information(EditEntry item)
    {
        var time = item.Modified is > 0 and < 3155378975999999999 ? new DateTime(item.Modified, DateTimeKind.Utc) : DateTime.UnixEpoch;
        return new FileInformation
        {
            FileName = item.Name, Length = item.Length, LastWriteTime = time, CreationTime = time, LastAccessTime = time,
            Attributes = item.Folder ? FileAttributes.Directory | item.Attributes :
                item.Attributes == 0 ? FileAttributes.Normal : item.Attributes
        };
    }

    public NtStatus FindFiles(string name, out IList<FileInformation> files, IDokanFileInfo info) =>
        FindFilesWithPattern(name, "*", out files, info);

    public NtStatus FindFilesWithPattern(string name, string pattern, out IList<FileInformation> files, IDokanFileInfo info)
    {
        files = new List<FileInformation>();
        try
        {
            foreach (var item in _client.List(Route(name, info)))
                if (pattern is "*" or "*.*" || DokanHelper.DokanIsNameInExpression(pattern, item.Name, true))
                    files.Add(Information(item));
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus ReadFile(string name, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        bytesRead = 0;
        try
        {
            var path = Route(name, info);
            var chunk = buffer.Length <= EditDriveClient.BlockSize ? buffer : new byte[EditDriveClient.BlockSize];
            while (bytesRead < buffer.Length)
            {
                var count = _client.Read(path, chunk, offset + bytesRead);
                if (count == 0) break;
                count = Math.Min(count, buffer.Length - bytesRead);
                if (chunk != buffer) Buffer.BlockCopy(chunk, 0, buffer, bytesRead, count);
                bytesRead += count;
                if (count < chunk.Length) break;
            }
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus WriteFile(string name, byte[] data, out int written, long offset, IDokanFileInfo info)
    {
        written = 0;
        try
        {
            var path = Route(name, info);
            while (written < data.Length)
            {
                var size = Math.Min(EditDriveClient.BlockSize, data.Length - written);
                var writeOffset = info.WriteToEndOfFile || offset < 0 ? -1 : offset + written;
                var count = _client.Write(path, data.AsMemory(written, size), writeOffset);
                if (count != size) return NtStatus.DataError;
                written += count;
            }
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus MoveFile(string name, string destination, bool replace, IDokanFileInfo info)
    {
        try
        {
            var target = destination.TrimStart('\\');
            _client.Move(Route(name, info), target, replace);
            info.Context = new OpenEntry(target);
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus DeleteFile(string name, IDokanFileInfo info)
    {
        try
        {
            if (_client.Stat(Route(name, info)).Folder) return DokanResult.AccessDenied;
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus DeleteDirectory(string name, IDokanFileInfo info)
    {
        try
        {
            var path = Route(name, info);
            if (path.Length == 0) return DokanResult.AccessDenied;
            return _client.List(path).Length == 0 ? DokanResult.Success : DokanResult.DirectoryNotEmpty;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public void Cleanup(string name, IDokanFileInfo info)
    {
        if (!info.DeletePending) return;
        try { _client.Remove(Route(name, info), info.IsDirectory); }
        catch (Exception error) when (FileError(error))
        {
            FileOperationFailed?.Invoke("Windows couldn’t delete an item on the shared drive. It may be open or protected.");
        }
    }

    public event Action<string>? FileOperationFailed;
    public void CloseFile(string name, IDokanFileInfo info) => info.Context = null;

    public NtStatus SetEndOfFile(string name, long size, IDokanFileInfo info)
    {
        try { _client.Resize(Route(name, info), size); return DokanResult.Success; }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus SetFileTime(string name, DateTime? creation, DateTime? access, DateTime? modified, IDokanFileInfo info)
    {
        try
        {
            if (modified is { } time) _client.SetTime(Route(name, info), time);
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus GetVolumeInformation(out string label, out FileSystemFeatures features, out string fs, out uint maxLength, IDokanFileInfo info)
    {
        label = _label;
        fs = "Nearline";
        maxLength = 255;
        features = FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk;
        return DokanResult.Success;
    }

    public NtStatus GetDiskFreeSpace(out long available, out long total, out long free, IDokanFileInfo info)
    {
        available = total = free = 0;
        try
        {
            lock (_spaceLock)
            {
                if (_spaceAt == 0 || Environment.TickCount64 - _spaceAt >= 3000)
                {
                    (_capacity, _free) = _client.Space();
                    _spaceAt = Environment.TickCount64;
                }
                total = _capacity;
                available = free = _free;
            }
            return DokanResult.Success;
        }
        catch (Exception error) when (FileError(error)) { return Error(error); }
    }

    public NtStatus Mounted(string name, IDokanFileInfo info) => DokanResult.Success;
    public NtStatus Unmounted(IDokanFileInfo info) => DokanResult.Success;
    public NtStatus FlushFileBuffers(string name, IDokanFileInfo info) => DokanResult.Success;
    public NtStatus GetFileSecurity(string name, out FileSystemSecurity security, AccessControlSections sections, IDokanFileInfo info)
    { security = null!; return DokanResult.NotImplemented; }
    public NtStatus FindStreams(string name, out IList<FileInformation> streams, IDokanFileInfo info)
    { streams = new List<FileInformation>(); return DokanResult.NotImplemented; }
    public NtStatus SetFileSecurity(string name, FileSystemSecurity security, AccessControlSections sections, IDokanFileInfo info) => DokanResult.AccessDenied;
    public NtStatus LockFile(string name, long offset, long size, IDokanFileInfo info) => DokanResult.NotImplemented;
    public NtStatus UnlockFile(string name, long offset, long size, IDokanFileInfo info) => DokanResult.NotImplemented;
    public NtStatus SetFileAttributes(string name, FileAttributes attributes, IDokanFileInfo info) => DokanResult.NotImplemented;
    public NtStatus SetAllocationSize(string name, long size, IDokanFileInfo info) => DokanResult.Success;
}
