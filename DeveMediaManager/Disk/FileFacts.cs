using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DeveMediaManager.Disk;

/// <summary>What the disk knows about a file. .NET has no way to ask how many hard links a file has, so this asks the system itself.</summary>
/// <param name="FileId">The disk and the number of the file on it. Hard links to the same file have the same one.</param>
/// <param name="Links">How many names the file has. The space only comes back when the last one is gone.</param>
/// <param name="Access">The owner, group and permissions, to compare them with those of another file.</param>
public readonly record struct FileFacts(string FileId, string Disk, long SizeBytes, int Links, DateTime ChangedAt, string Access)
{
    /// <summary>Always so on Windows, where a link has permissions of its own.</summary>
    public bool IsReadableByAll => Access.Length == 0 || CanRead(1);
    public bool IsReadableByGroup => IsReadableByAll || CanRead(2);

    /// <summary>Whether everyone who can read the other file, can read this one as well. The owner can always give itself access.</summary>
    public bool IsAsReadableAs(FileFacts other) => IsReadableByAll || (!other.IsReadableByAll && Owner == other.Owner && (IsReadableByGroup || !other.IsReadableByGroup));

    private string Owner => Access.Split(' ')[0];
    private bool CanRead(int fromEnd) => (Access.PadLeft(3, '0')[^fromEnd] - '0' & 4) != 0;

    /// <summary>Returns null when it isn't there, or isn't a normal file. Doesn't follow symbolic links.</summary>
    /// <exception cref="UnauthorizedAccessException">When this app may not look at it.</exception>
    public static FileFacts? Read(string path) =>
        OperatingSystem.IsLinux() ? ReadLinux(path) : OperatingSystem.IsWindows() ? ReadWindows(path) : throw new PlatformNotSupportedException("Hardlinks are only supported on Linux and Windows.");

    private const int NotFound = 2, NotAFolder = 20, NoAccess = 13;
    private const int TypeMask = 0xF000, NormalFile = 0x8000;

    [SupportedOSPlatform("linux")]
    private static FileFacts? ReadLinux(string path)
    {
        Span<byte> stat = stackalloc byte[256];
        if (LinkStat(path, ref MemoryMarshal.GetReference(stat)) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is NotFound or NotAFolder) return null;
            throw error == NoAccess ? new UnauthorizedAccessException($"Permission denied: {path}") : new IOException($"Unable to read {path}: {Marshal.GetPInvokeErrorMessage(error)}");
        }

        // The order of the fields depends on the processor.
        var isArm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var device = MemoryMarshal.Read<ulong>(stat);
        var number = MemoryMarshal.Read<ulong>(stat[8..]);
        var mode = MemoryMarshal.Read<uint>(stat[(isArm ? 16 : 24)..]);
        var links = isArm ? MemoryMarshal.Read<uint>(stat[20..]) : MemoryMarshal.Read<ulong>(stat[16..]);
        var (owner, group) = (MemoryMarshal.Read<uint>(stat[(isArm ? 24 : 28)..]), MemoryMarshal.Read<uint>(stat[(isArm ? 28 : 32)..]));
        if ((mode & TypeMask) != NormalFile) return null;
        return new FileFacts($"{device:x}-{number:x}", $"{device:x}", MemoryMarshal.Read<long>(stat[48..]), (int)links, DateTime.UnixEpoch.AddSeconds(MemoryMarshal.Read<long>(stat[88..])), $"{owner}:{group} {Convert.ToString(mode & 0xFFF, 8)}");
    }

    [SupportedOSPlatform("linux")]
    public static bool CanWrite(string folder) => CheckAccess(folder, 2) == 0;

    /// <summary>
    /// What is in a folder, without looking at the files themselves. .NET asks about each of them, and on a big disk that is
    /// the part that takes long.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">When this app may not look in it.</exception>
    /// <exception cref="IOException">When it isn't there, or can't be read.</exception>
    [SupportedOSPlatform("linux")]
    public static List<(string Name, EntryKind Kind)> ReadNames(string folder)
    {
        var handle = OpenFolder(folder);
        if (handle == 0) throw Marshal.GetLastPInvokeError() == NoAccess ? new UnauthorizedAccessException($"Permission denied: {folder}") : new IOException($"Unable to read {folder}: {Marshal.GetLastPInvokeErrorMessage()}");
        try
        {
            var found = new List<(string Name, EntryKind Kind)>();
            while (true)
            {
                Marshal.SetLastSystemError(0);
                var entry = ReadFolder(handle);
                if (entry == 0) return Marshal.GetLastPInvokeError() is not 0 and var error ? throw new IOException($"Unable to read {folder}: {Marshal.GetPInvokeErrorMessage(error)}") : found;
                var name = Marshal.PtrToStringUTF8(entry + 19)!;
                if (name is "." or "..") continue;
                found.Add((name, Marshal.ReadByte(entry + 18) switch { 4 => EntryKind.Folder, 8 => EntryKind.File, 10 => EntryKind.Link, 0 => ReadKind(Path.Combine(folder, name)), _ => EntryKind.Other }));
            }
        }
        finally
        {
            CloseFolder(handle);
        }
    }

    /// <summary>For the disks that don't say it with the name.</summary>
    [SupportedOSPlatform("linux")]
    private static EntryKind ReadKind(string path) =>
        new FileInfo(path) is var file && file.LinkTarget is not null ? EntryKind.Link : Directory.Exists(path) ? EntryKind.Folder : Read(path) is not null ? EntryKind.File : EntryKind.Other;

    [DllImport("libc", EntryPoint = "opendir", SetLastError = true)]
    private static extern nint OpenFolder([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static extern nint ReadFolder(nint folder);

    [DllImport("libc", EntryPoint = "closedir")]
    private static extern int CloseFolder(nint folder);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int CheckAccess([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern int LinkStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref byte stat);

    [SupportedOSPlatform("windows")]
    private static FileFacts? ReadWindows(string path)
    {
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(handle, out var info)) throw new IOException($"Unable to read {path}: {Marshal.GetLastPInvokeErrorMessage()}");
        var changedAt = DateTime.FromFileTimeUtc(((long)info.LastWriteTime.dwHighDateTime << 32) | (uint)info.LastWriteTime.dwLowDateTime);
        return new FileFacts($"{info.VolumeSerialNumber:x}-{info.FileIndexHigh:x}{info.FileIndexLow:x8}", $"{info.VolumeSerialNumber:x}", ((long)info.FileSizeHigh << 32) | info.FileSizeLow, (int)info.NumberOfLinks,
            new DateTime(changedAt.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc), "");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out WindowsFileInformation information);
}

public enum EntryKind
{
    File,
    Folder,
    Link,

    /// <summary>Such as a socket. Nothing that belongs to a library or a download.</summary>
    Other
}
