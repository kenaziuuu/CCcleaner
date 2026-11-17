using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CacheCleaner;

internal static class SelfTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string newFile, string existing, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

    public static int Run(string report)
    {
        string parent = Path.Combine(AppContext.BaseDirectory, "测试沙盒");
        string sandbox = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        var checks = new List<string>();
        string? failure = null;
        void Assert(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); checks.Add(message); }
        string Make(string path, bool old = true)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "isolated synthetic cache");
            if (old) { File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-12)); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-11)); }
            return path;
        }
        try
        {
            Directory.CreateDirectory(sandbox);
            var context = new ScanContext { Profile = Path.Combine(sandbox, "profile"), WindowsTemp = Path.Combine(sandbox, "Windows", "Temp"), Drive = Path.GetPathRoot(sandbox)! };
            var catalog = new RuleCatalog(context);
            string temp = context.UserTemp;
            string oldFile = Make(Path.Combine(temp, "old.tmp"));
            string recent = Make(Path.Combine(temp, "recent.tmp"), false);
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-12));
            string document = Make(Path.Combine(temp, "document.docx"));
            string video = Make(Path.Combine(temp, "recording.mp4"));
            string partial = Make(Path.Combine(temp, "download", "active.part"));
            string companion = Make(Path.Combine(temp, "download", "companion.bin"));
            string lateDownload = Make(Path.Combine(temp, "late-download", "data.bin"));
            var scanner = new Scanner(context);
            var tempItem = scanner.ScanDirectory(catalog.Match(temp)!, CancellationToken.None);
            Assert(tempItem.Files.Count == 2 && tempItem.Files.Any(f => f.Path == oldFile), "旧临时文件可选，近期创建、文档、录屏及未完成下载伴随文件均保留");
            Make(Path.Combine(temp, "late-download", "new.part"), false);

            string graphics = Path.Combine(context.Local, "AMD", "DxCache");
            string ordinary = Make(Path.Combine(graphics, "normal.bin"));
            string changed = Make(Path.Combine(graphics, "changed.bin"));
            string locked = Make(Path.Combine(graphics, "locked.bin"));
            string outsideHardLink = Make(Path.Combine(sandbox, "outside-hardlink.bin"));
            string hardLink = Path.Combine(graphics, "hardlink.bin");
            if (!CreateHardLinkW(hardLink, outsideHardLink, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            string target = Path.Combine(sandbox, "other-drive-data");
            string targetFile = Make(Path.Combine(target, "must-survive.bin"));
            Directory.CreateDirectory(Path.Combine(target, "nested"));
            string junction = Path.Combine(graphics, "redirected");
            Junction(junction, target);
            Assert(!Native.SafeAncestors(Path.Combine(junction, "nested")), "能识别祖先目录中的连接，不只检查当前目录");
            var graphicsItem = scanner.ScanDirectory(catalog.Match(graphics)!, CancellationToken.None);
            Assert(graphicsItem.Files.All(f => !f.Path.Contains("redirected")) && graphicsItem.Links > 0, "扫描跳过目录连接及其全部内容");
            File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddSeconds(5));
            using (var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var cleaned = new Cleaner(context).Run([tempItem, graphicsItem], DateTime.Now, null, CancellationToken.None, Path.Combine(sandbox, "logs"));
                Assert(cleaned.Deleted == 2 && !File.Exists(oldFile) && !File.Exists(ordinary), "仅删除所选且符合规则的快照文件");
                Assert(File.Exists(changed) && cleaned.Reasons.ContainsKey("扫描后文件发生变化"), "扫描后被修改的文件保留");
                Assert(File.Exists(locked) && cleaned.Reasons.ContainsKey("文件正在使用"), "正在读取或写入的文件保留");
                Assert(File.Exists(hardLink) && File.Exists(outsideHardLink) && cleaned.Reasons.ContainsKey("硬链接文件"), "硬链接及关联文件保留");
                Assert(File.Exists(lateDownload), "扫描后新增的未完成下载会阻止清理伴随文件");
                Assert(File.Exists(document) && File.Exists(video) && File.Exists(recent) && File.Exists(companion), "个人文档、录屏、近期文件和下载数据未受影响");
                Assert(File.Exists(targetFile), "连接目标中的数据未受影响");
                Assert(File.ReadAllLines(cleaned.LogPath).Length == 8, "开始、逐文件结果与完成状态均写入记录");
            }

            string switchedRoot = Path.Combine(context.Local, "D3DSCache");
            Make(Path.Combine(switchedRoot, "x.bin"));
            var switched = scanner.ScanDirectory(catalog.Match(switchedRoot)!, CancellationToken.None).Files[0];
            Directory.Move(switchedRoot, switchedRoot + ".original"); Junction(switchedRoot, target);
            Assert(Native.DeleteSnapshot(switched, catalog) == "目录连接或目录状态变化" && File.Exists(targetFile), "扫描后替换为目录连接时，清理会拒绝进入目标");
            string arbitrary = Path.Combine(context.Local, "Unknown", "Cache"); Directory.CreateDirectory(arbitrary);
            Assert(catalog.Match(arbitrary) == null, "不把任意名为 Cache 的用户目录当作缓存");
            string chromium = Path.Combine(context.Local, "Browser", "Default", "Cache"); Directory.CreateDirectory(Path.Combine(chromium, "Cache_Data"));
            Assert(catalog.Match(chromium)?.Kind == CacheKind.Web, "通过结构识别 Chromium 网络缓存");
            var protectedInfo = new FileInfo(document);
            Assert(Native.DeleteSnapshot(new(document, temp, CacheKind.Temp, protectedInfo.Length, protectedInfo.CreationTimeUtc.ToFileTimeUtc(), protectedInfo.LastWriteTimeUtc.ToFileTimeUtc()), catalog) == "临时文件保护规则", "清理入口再次执行临时文档保护");
            var escaped = new Candidate(targetFile, graphics, CacheKind.Graphics, 0, 0, 0);
            Assert(Native.DeleteSnapshot(escaped, catalog) == "范围校验失败", "拒绝越过所选缓存根目录");
            var allScan = new Scanner(context).Run(CancellationToken.None);
            Assert(!allScan.Partial && allScan.Items.SelectMany(i => i.Files).All(f => !f.Path.Contains("redirected")), "完整扫描保持相同的目录连接保护");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            var cancelledScan = new Scanner(context).Run(cancelled.Token);
            Assert(cancelledScan.Partial, "取消扫描能正常返回部分结果");
            var cancellationItem = scanner.ScanDirectory(catalog.Match(graphics)!, CancellationToken.None);
            var cancellationClean = new Cleaner(context).Run([cancellationItem], DateTime.Now, null, cancelled.Token, Path.Combine(sandbox, "logs"));
            Assert(cancellationClean.Cancelled && cancellationClean.Deleted == 0, "取消清理后停止继续删除");
            bool expiredRejected = false;
            try { new Cleaner(context).Run([cancellationItem], DateTime.Now.AddDays(-2), null, CancellationToken.None, Path.Combine(sandbox, "logs")); }
            catch (InvalidOperationException) { expiredRejected = true; }
            Assert(expiredRejected, "过期扫描结果不能直接清理");

            string companionRoot = context.WindowsTemp;
            string archive = Make(Path.Combine(companionRoot, "archive.zip"));
            Make(Path.Combine(companionRoot, "archive.zip.aria2"));
            var companionScan = new Scanner(context).ScanDirectory(catalog.Match(companionRoot)!, CancellationToken.None);
            Assert(companionScan.Files.All(f => f.Path != archive), "顶层 archive.zip.aria2 会保护对应的 archive.zip");

            string protectedRoot = Path.Combine(context.Local, "ProtectedApp", "GPUCache");
            string normalCache = Make(Path.Combine(protectedRoot, "normal.bin"));
            string cookie = Make(Path.Combine(protectedRoot, "Cookies"));
            string secret = Make(Path.Combine(protectedRoot, "secret.pem"));
            string persistent = Make(Path.Combine(protectedRoot, "IndexedDB", "database.bin"));
            var protectedScan = new Scanner(context).ScanDirectory(catalog.Match(protectedRoot)!, CancellationToken.None);
            Assert(protectedScan.Files.Count == 1 && protectedScan.Files[0].Path == normalCache, "缓存内部的 Cookie、密钥和网站持久存储保持受保护");
            var cookieInfo = new FileInfo(cookie);
            Assert(Native.DeleteSnapshot(new(cookie, protectedRoot, CacheKind.Graphics, cookieInfo.Length, cookieInfo.CreationTimeUtc.ToFileTimeUtc(), cookieInfo.LastWriteTimeUtc.ToFileTimeUtc()), catalog) == "持久数据保护规则", "清理入口再次保护账号与持久数据");
            Assert(catalog.Match(Path.Combine(protectedRoot, "IndexedDB", "GPUCache")) == null, "持久存储中的同名缓存目录不进入清理范围");
            Assert(Native.InspectDirectory(Path.Combine(sandbox, "does-not-exist")) == DirectoryState.Unavailable, "无法访问的目录与重定向目录分开统计");
            string invalidLog = Make(Path.Combine(sandbox, "not-a-directory"));
            bool logRejected = false;
            try { new Cleaner(context).Run([protectedScan], DateTime.Now, null, CancellationToken.None, invalidLog); }
            catch (IOException) { logRejected = true; }
            Assert(logRejected && File.Exists(normalCache), "记录无法创建时不会开始删除缓存");
            bool futureRejected = false;
            try { new Cleaner(context).Run([protectedScan], DateTime.Now.AddDays(2), null, CancellationToken.None, Path.Combine(sandbox, "logs")); }
            catch (InvalidOperationException) { futureRejected = true; }
            Assert(futureRejected, "未来时间的异常扫描快照会被拒绝");
            string readOnly = Make(Path.Combine(protectedRoot, "readonly.bin"));
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            var readOnlyScan = new Scanner(context).ScanDirectory(catalog.Match(protectedRoot)!, CancellationToken.None);
            var readOnlyClean = new Cleaner(context).Run([readOnlyScan], DateTime.Now, null, CancellationToken.None, Path.Combine(sandbox, "logs"));
            Assert(File.Exists(readOnly) && (File.GetAttributes(readOnly) & FileAttributes.ReadOnly) != 0 && readOnlyClean.Skipped == 1, "只读缓存保持原属性并跳过，不强制删除");
            Assert(readOnlyScan.Files.Count == 0 && !File.Exists(normalCache), "处理后的候选一次性移除，避免重复尝试和逐项移动列表");
            string retention = Path.Combine(sandbox, "retention"); Directory.CreateDirectory(retention);
            for (int i = 0; i < 30; i++) { string p = Make(Path.Combine(retention, "扫描-" + i.ToString("D2") + ".json")); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-i)); }
            string keep = Make(Path.Combine(retention, "扫描-keep.json"));
            string unrelated = Make(Path.Combine(retention, "personal.txt"));
            Reports.Prune(retention, keep);
            Assert(Directory.GetFiles(retention, "扫描-*.json").Length == 20 && File.Exists(keep) && File.Exists(unrelated), "记录轮换只处理自己的记录类型，并保留当前记录及无关文件");
            var oversized = new CacheItem(catalog.Match(protectedRoot)!);
            for (int i = 0; i < 1000; i++) oversized.Files.Add(new(Path.Combine(protectedRoot, new string('x', 6000) + i + ".bin"), protectedRoot, CacheKind.Graphics, 1, 0, 0));
            var capped = new Cleaner(context).Run([oversized], DateTime.Now, null, CancellationToken.None, Path.Combine(sandbox, "logs"));
            Assert(capped.UnloggedDetails > 0 && new FileInfo(capped.LogPath).Length < 5L * 1024 * 1024 + 20000, "大型清理逐文件记录有大小上限，并保留最终汇总");
            MainForm.CheckPresentation(Assert, Path.ChangeExtension(report, ".preview.png"));
        }
        catch (Exception ex) { failure = ex.ToString(); }
        finally
        {
            try
            {
                string full = Path.GetFullPath(sandbox);
                if (!RuleCatalog.Under(full, Path.GetFullPath(parent)) || Path.GetFileName(full).Length != 32) throw new Exception("Sandbox boundary check failed");
                RemoveSandbox(full);
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            }
            catch (Exception ex) { failure = (failure ?? "") + "\nSandbox cleanup: " + ex; }
        }
        File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = failure == null, Count = checks.Count, Checks = checks, Failure = failure, Scope = "仅操作程序旁独立 GUID 测试沙盒，无真实缓存清理" }, Reports.JsonOptions));
        return failure == null ? 0 : 1;
    }

    private static void Junction(string link, string target)
    {
        if (Directory.Exists(link) || File.Exists(link)) throw new IOException("Fixture junction already exists");
        Directory.CreateDirectory(link);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(target));
        byte[] print = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
        byte[] buffer = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.TryWriteBytes(buffer.AsSpan(0), 0xA0000003u);
        BitConverter.TryWriteBytes(buffer.AsSpan(4), checked((ushort)(buffer.Length - 8)));
        BitConverter.TryWriteBytes(buffer.AsSpan(10), checked((ushort)substitute.Length));
        BitConverter.TryWriteBytes(buffer.AsSpan(12), checked((ushort)(substitute.Length + 2)));
        BitConverter.TryWriteBytes(buffer.AsSpan(14), checked((ushort)print.Length));
        substitute.CopyTo(buffer, 16); print.CopyTo(buffer, 16 + substitute.Length + 2);
        using var handle = CreateFileW(@"\\?\" + Path.GetFullPath(link), 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x000900A4, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static void RemoveSandbox(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var entry in new DirectoryInfo(directory).GetFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { if (entry is DirectoryInfo) Directory.Delete(entry.FullName, false); else File.Delete(entry.FullName); }
            else if (entry is DirectoryInfo) RemoveSandbox(entry.FullName);
            else { if ((entry.Attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(entry.FullName, entry.Attributes & ~FileAttributes.ReadOnly); File.Delete(entry.FullName); }
        }
        Directory.Delete(directory, false);
    }
}
