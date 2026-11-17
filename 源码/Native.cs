using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace CacheCleaner;

internal enum DirectoryState { Safe, Redirected, Unavailable }

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct FileTime { public uint Low; public uint High; public readonly long Value => ((long)High << 32) | Low; }
    [StructLayout(LayoutKind.Sequential)] internal struct FileInformation
    {
        public uint Attributes;
        public FileTime Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        public readonly long Length => ((long)SizeHigh << 32) | SizeLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder buffer, uint length, uint flags);

    private const uint OpenReparse = 0x00200000, BackupSemantics = 0x02000000;
    private const uint Reparse = 0x400, DirectoryAttribute = 0x10;
    internal const FileAttributes SkippedAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private static string LongPath(string path) => @"\\?\" + Path.GetFullPath(path);

    public static bool SafeAncestors(string path) => InspectDirectory(path) == DirectoryState.Safe;

    public static DirectoryState InspectDirectory(string path)
    {
        try
        {
            string expected = LongPath(path);
            using var handle = CreateFileW(expected, 0, 7, IntPtr.Zero, 3, OpenReparse | BackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return DirectoryState.Unavailable;
            if ((info.Attributes & (uint)SkippedAttributes) != 0) return DirectoryState.Redirected;
            string? resolved = ResolvedPath(handle);
            return resolved == null ? DirectoryState.Unavailable : RuleCatalog.Same(resolved, expected) ? DirectoryState.Safe : DirectoryState.Redirected;
        }
        catch { return DirectoryState.Unavailable; }
    }

    private static string? ResolvedPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    // Holding each directory without FILE_SHARE_DELETE prevents a rename or junction
    // replacement between the ancestor check and the deletion of the opened file.
    public static string DeleteSnapshot(Candidate candidate, RuleCatalog catalog)
    {
        var rule = catalog.Match(candidate.Root);
        if (rule == null || rule.Kind != candidate.Kind || !RuleCatalog.Under(candidate.Path, candidate.Root)) return "范围校验失败";
        if (RuleCatalog.IsPersistentFile(candidate.Path) || RuleCatalog.HasProtectedSubdirectory(candidate.Path, candidate.Root)) return "持久数据保护规则";
        if (candidate.Kind == CacheKind.Temp &&
            (Math.Max(candidate.Created, candidate.Modified) >= DateTime.UtcNow.AddDays(-7).ToFileTimeUtc() ||
             RuleCatalog.PersonalExtensions.Contains(Path.GetExtension(candidate.Path)) || RuleCatalog.DownloadExtensions.Contains(Path.GetExtension(candidate.Path))))
            return "临时文件保护规则";
        var path = Path.GetFullPath(candidate.Path);
        if (!RuleCatalog.Same(path, candidate.Path) || path[2..].Contains(':')) return "路径校验失败";
        var locks = new List<SafeFileHandle>();
        try
        {
            var parents = new List<string>();
            for (var p = Path.GetDirectoryName(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p)) parents.Add(p);
            parents.Reverse();
            foreach (string parent in parents)
            {
                var handle = CreateFileW(LongPath(parent), 0, 3, IntPtr.Zero, 3, OpenReparse | BackupSemantics, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); return "目录不可用或正在切换"; }
                locks.Add(handle);
                if (!GetFileInformationByHandle(handle, out var directory) || (directory.Attributes & Reparse) != 0 || (directory.Attributes & DirectoryAttribute) == 0)
                    return "目录连接或目录状态变化";
            }
            // DELETE only: no content access or ACL changes; share=0 skips active readers/writers.
            using var file = CreateFileW(LongPath(path), 0x00010000, 0, IntPtr.Zero, 3, OpenReparse, IntPtr.Zero);
            if (file.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                return error is 32 or 33 ? "文件正在使用" : error is 2 or 3 ? "文件已不存在" : "无权限或无法独占（" + error + "）";
            }
            if (!GetFileInformationByHandle(file, out var info)) return "无法复核文件信息";
            if (!RuleCatalog.Same(ResolvedPath(file) ?? "", LongPath(path))) return "文件实际路径发生变化";
            if ((info.Attributes & (uint)(SkippedAttributes | FileAttributes.Directory)) != 0) return "连接、云文件或目录";
            if (info.Links != 1) return "硬链接文件";
            if (info.Length != candidate.Length || info.Creation.Value != candidate.Created || info.Write.Value != candidate.Modified)
                return "扫描后文件发生变化";
            byte disposition = 1;
            if (!SetFileInformationByHandle(file, 4, ref disposition, 1))
                return "系统拒绝删除（" + Marshal.GetLastWin32Error() + "）";
            return "已删除";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return "已跳过：" + ex.Message; }
        finally { for (int i = locks.Count - 1; i >= 0; i--) locks[i].Dispose(); }
    }
}
