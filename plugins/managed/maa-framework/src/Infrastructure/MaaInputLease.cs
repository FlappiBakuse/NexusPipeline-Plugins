using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaInputLease : IDisposable
{
    private readonly List<IDisposable> held = [];
    private bool disposed;
    internal void Create(string path)
    {
        RequireCurrent();
        if (!CreateDirectory(MaaNativePath.Vendor(path), 0)) throw new IOException("maa_input_directory_exists");
        Directory(path);
    }
    internal void Directory(string path)
    {
        RequireCurrent(); MaaNativePath.Capture(path, true);
        var handle = OpenDirectory(MaaNativePath.Vendor(path), 0x80, 3, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) { handle.Dispose(); throw new IOException("maa_directory_lease_unavailable"); }
        held.Add(handle);
    }
    internal void HoldVerifiedFile(string path, long size, string sha)
    {
        RequireCurrent(); MaaNativePath.Capture(path, false);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != size || Convert.ToHexStringLower(SHA256.HashData(stream)) != sha)
                throw new IOException("maa_frozen_file_changed");
            held.Add(stream);
        }
        catch { stream.Dispose(); throw; }
    }
    internal void RequireCurrent() => ObjectDisposedException.ThrowIf(disposed, this);
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        for (var index = held.Count - 1; index >= 0; index--) held[index].Dispose();
        held.Clear();
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenDirectory(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectory(string path, nint security);
}

internal static class MaaNativePath
{
    internal static string Vendor(string path)
    {
        // The vendor CRT does not inherit .NET's long-path normalization.
        if (!OperatingSystem.IsWindows() || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
    internal static string Capture(string path, bool directory)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("maa_input_path_must_be_absolute");
        var full = Path.GetFullPath(path);
        if (directory ? !Directory.Exists(full) : !File.Exists(full)) throw new IOException("maa_input_missing");
        FileSystemInfo? item = directory ? new DirectoryInfo(full) : new FileInfo(full);
        while (item is not null)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("maa_input_reparse_point");
            item = item is DirectoryInfo folder ? folder.Parent : ((FileInfo)item).Directory;
        }
        return full;
    }
}
