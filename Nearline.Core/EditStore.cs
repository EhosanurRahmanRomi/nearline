using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Nearline.Core;

internal sealed class EditStore
{
    private readonly string _root;
    internal EditStore(string root)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (_root.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(_root)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose a local drive or folder.");
        using var path = new DrivePath(_root, "");
        DrivePath.CheckEntry(path.Value);
        if (!Directory.Exists(path.Value)) throw new DirectoryNotFoundException("The shared folder is unavailable.");
    }

    internal EditResponse Execute(EditCommand command, byte[] bytes, Func<EditEntry[], EditResponse> list)
    {
        using var path = new DrivePath(_root, command.Path);
        var location = path.Value;
        if (command.Path == "" && command.Action is not ("stat" or "list" or "space"))
            throw new UnauthorizedAccessException("The root of the share cannot be changed.");
        switch (command.Action)
        {
            case "space":
                var drive = new DriveInfo(Path.GetPathRoot(_root)!);
                return new EditResponse(Capacity: drive.TotalSize, Free: drive.AvailableFreeSpace);
            case "stat":
                return new EditResponse(Item: Describe(location));
            case "list":
            {
                using var directory = DrivePath.PinEntry(location);
                var entries = new List<EditEntry>();
                foreach (var entry in new DirectoryInfo(location).EnumerateFileSystemInfos())
                {
                    if (!ReceivedFile.IsValidName(entry.Name) || DrivePath.IsInsideIdentity(entry.FullName)) continue;
                    try { entries.Add(Describe(entry.FullName)); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    if (entries.Count > DriveCatalog.MaxItems) throw new IOException("This folder contains too many items.");
                }
                return list(entries.ToArray());
            }
            case "open":
            {
                var existing = Existing(location);
                using var opened = existing ? DrivePath.PinEntry(location) : null;
                if (command.Folder)
                {
                    if (!existing && command.Mode is FileMode.CreateNew or FileMode.OpenOrCreate)
                        CreateFolder(location);
                    else if (existing && command.Mode == FileMode.CreateNew)
                        throw new IOException("A file or folder already exists.", unchecked((int)0x800700B7));
                    else if (!existing)
                        throw new DirectoryNotFoundException();
                    if (!Directory.Exists(location)) throw new IOException("This item is not a folder.", unchecked((int)0x8007010B));
                }
                else if (command.Mode != FileMode.Open || command.Write)
                {
                    // Check the opened file before truncating. The host stays in the owner's normal Windows session.
                    var mode = existing && command.Mode is (FileMode.Create or FileMode.Truncate) ? FileMode.Open :
                        !existing && command.Mode is (FileMode.Create or FileMode.OpenOrCreate) ? FileMode.CreateNew : command.Mode;
                    using var file = OpenFile(location, mode, FileAccess.Write);
                    if (command.Mode is FileMode.Create or FileMode.Truncate) RandomAccess.SetLength(file, 0);
                }
                return new EditResponse(Item: Describe(location), Existing: existing);
            }
            case "read":
                using (var pinned = DrivePath.PinEntry(location))
                using (var file = OpenFile(location, FileMode.Open, FileAccess.Read))
                {
                    var read = RandomAccess.Read(file, bytes, command.Offset);
                    return new EditResponse(Bytes: read);
                }
            case "write":
                using (var pinned = DrivePath.PinEntry(location))
                using (var file = OpenFile(location, FileMode.Open, FileAccess.Write))
                    RandomAccess.Write(file, bytes, command.Offset == -1 ? RandomAccess.GetLength(file) : command.Offset);
                return new EditResponse(Bytes: bytes.Length);
            case "length":
                using (var pinned = DrivePath.PinEntry(location))
                using (var file = OpenFile(location, FileMode.Open, FileAccess.Write))
                    RandomAccess.SetLength(file, command.Offset);
                return new EditResponse();
            case "remove":
                if (DrivePath.ContainsIdentity(location)) throw new UnauthorizedAccessException("Nearline data is protected.");
                DrivePath.CheckEntry(location);
                if (command.Folder) Directory.Delete(location);
                else File.Delete(location);
                return new EditResponse();
            case "move":
                if (DrivePath.ContainsIdentity(location)) throw new UnauthorizedAccessException("Nearline data is protected.");
                DrivePath.CheckEntry(location);
                if (string.IsNullOrEmpty(command.To)) throw new UnauthorizedAccessException("Invalid destination.");
                using (var target = new DrivePath(_root, command.To))
                {
                    if (Existing(target.Value)) DrivePath.CheckEntry(target.Value);
                    if (Directory.Exists(location)) Directory.Move(location, target.Value);
                    else File.Move(location, target.Value, command.Replace);
                }
                return new EditResponse();
            case "time":
            {
                using var timed = DrivePath.PinEntry(location);
                if (command.Modified != 0) File.SetLastWriteTimeUtc(location, new DateTime(command.Modified, DateTimeKind.Utc));
                return new EditResponse();
            }
            default:
                throw new IOException("Unknown file operation.");
        }
    }

    private static bool Existing(string path)
    {
        try { DrivePath.CheckEntry(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static EditEntry Describe(string path)
    {
        DrivePath.CheckEntry(path);
        var attributes = File.GetAttributes(path);
        var folder = (attributes & FileAttributes.Directory) != 0;
        return new EditEntry(Path.GetFileName(path), folder, folder ? 0 : new FileInfo(path).Length,
            File.GetLastWriteTimeUtc(path).Ticks, attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly));
    }

    private static SafeFileHandle OpenFile(string path, FileMode mode, FileAccess access)
    {
        var file = File.OpenHandle(path, mode, access, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            DrivePath.CheckFile(file);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static void CreateFolder(string path)
    {
        if (!CreateDirectoryW(path, IntPtr.Zero)) throw DrivePath.LastError();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr security);
}
