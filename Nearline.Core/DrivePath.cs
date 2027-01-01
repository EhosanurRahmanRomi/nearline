using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Nearline.Core;

internal sealed class DrivePath : IDisposable
{
    private readonly List<SafeFileHandle> _parents = [];
    internal string Value { get; }

    internal DrivePath(string root, string relative)
    {
        if (relative.Length > 1800) throw new IOException("The path is too long.");
        var parts = relative.Length == 0 ? [] : relative.Split('\\');
        if (parts.Any(part => !ReceivedFile.IsValidName(part) || part is "." or ".." ||
            part.Contains('/') || part.Any(char.IsControl)))
            throw new UnauthorizedAccessException("Invalid file name.");
        try
        {
            var volume = Path.GetPathRoot(root)!;
            var current = volume;
            // Check the owner-selected path as well as every remote component before following it.
            foreach (var folder in root[volume.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var handle = OpenEntry(current);
                _parents.Add(handle);
                RequireDirectory(handle);
                current = Expand(Path.Combine(current, folder));
            }
            foreach (var part in parts)
            {
                var handle = OpenEntry(current);
                _parents.Add(handle);
                RequireDirectory(handle);
                current = Expand(Path.Combine(current, part));
            }
            Value = current;
            if (IsInsideIdentity(current))
                throw new UnauthorizedAccessException("Nearline identity data is private.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string Expand(string path)
    {
        if (!Path.GetFileName(path).Contains('~')) return path;
        var expanded = new System.Text.StringBuilder(32768);
        var length = GetLongPathNameW(path, expanded, (uint)expanded.Capacity);
        return length > 0 && length < expanded.Capacity ? expanded.ToString() : path;
    }

    private static string IdentityDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nearline");

    internal static bool ContainsIdentity(string path) => IdentityDirectory.StartsWith(
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static bool IsInsideIdentity(string path) => path.Equals(IdentityDirectory, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(IdentityDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static void CheckEntry(string path)
    {
        using var handle = PinEntry(path, allowDelete: true);
    }

    internal static SafeFileHandle PinEntry(string path, bool allowDelete = false)
    {
        var handle = OpenEntry(path, allowDelete);
        try { CheckEntry(handle); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private static void RequireDirectory(SafeFileHandle handle)
    {
        if ((CheckEntry(handle).Attributes & FileAttributes.Directory) == 0)
            throw new DirectoryNotFoundException();
    }

    internal static void CheckFile(SafeFileHandle file)
    {
        if (!GetFileInformationByHandle(file, out var info)) throw LastError();
        if (info.Links > 1) throw new UnauthorizedAccessException("Files with multiple hard links are protected.");
    }

    private static TagInfo CheckEntry(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 9, out var tag, 8)) throw LastError();
        // Cloud placeholders keep their own contents. Junctions, symlinks and other name redirections can leave the share.
        if ((tag.Attributes & FileAttributes.ReparsePoint) != 0 && (tag.Tag & 0xFFFF0FFF) != 0x9000001A)
            throw new UnauthorizedAccessException("This item redirects to a different location.");
        return tag;
    }

    private static SafeFileHandle OpenEntry(string path, bool allowDelete = false)
    {
        const uint readAttributes = 0x80, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        var file = CreateFileW(path, readAttributes, allowDelete ? FileShare.ReadWrite | FileShare.Delete : FileShare.ReadWrite,
            IntPtr.Zero, FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        if (!file.IsInvalid) return file;
        var error = Marshal.GetLastWin32Error();
        file.Dispose();
        throw error switch
        {
            2 => new FileNotFoundException(),
            3 => new DirectoryNotFoundException(),
            5 => new UnauthorizedAccessException(),
            _ => new IOException(new Win32Exception(error).Message, unchecked((int)(0x80070000 | (uint)error)))
        };
    }

    internal static IOException LastError()
    {
        var error = Marshal.GetLastWin32Error();
        return new IOException(new Win32Exception(error).Message, unchecked((int)(0x80070000 | (uint)error)));
    }

    public void Dispose()
    {
        for (var i = _parents.Count - 1; i >= 0; i--) _parents[i].Dispose();
        _parents.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TagInfo { public FileAttributes Attributes; public uint Tag; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetLongPathNameW(string shortPath, System.Text.StringBuilder longPath, uint bufferLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out TagInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
}
