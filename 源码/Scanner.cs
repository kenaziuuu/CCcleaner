using System.Diagnostics;

namespace CacheCleaner;

internal sealed class Scanner(ScanContext context, IProgress<string>? progress = null)
{
    private readonly RuleCatalog catalog = new(context);
    private readonly ScanResult result = new();
    private readonly Dictionary<string, long> large = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long lastUpdate;
    private int candidateCount;
    private const int MaxCandidates = 450_000;
    private const int MaxVisited = 3_000_000;

    public ScanResult Run(CancellationToken token)
    {
        try
        {
            foreach (string name in new[] { "Local", "Roaming", "LocalLow" })
            {
                string root = Path.Combine(context.AppData, name);
                if (context.IsOnDrive(root) && Directory.Exists(root)) Discover(root, token);
            }
            foreach (string root in catalog.ExtraRoots())
            {
                if (!context.IsOnDrive(root) || !Directory.Exists(root) || !seen.Add(root)) continue;
                if (!CanVisit(root)) continue;
                var rule = catalog.Match(root);
                if (rule != null) result.Items.Add(ScanDirectory(rule, token));
            }
            foreach (string name in new[] { "Downloads", "Documents", "Desktop", "Videos", "Pictures" })
            {
                var root = Path.Combine(context.Profile, name);
                if (context.IsOnDrive(root) && Directory.Exists(root)) ReadOnlySize(root, token);
            }
        }
        catch (OperationCanceledException) { result.Partial = true; result.Notices.Add("扫描已停止，显示已完成的部分；已完成扫描的缓存仍可单独选择。"); }
        catch (ScanLimitException) { result.Partial = true; result.Notices.Add("扫描达到文件数量上限，当前结果为部分结果。请先清理或停止大型构建后重新扫描。"); }
        result.Items.Sort((a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
        foreach (var entry in large.Where(x => x.Value > 100L * 1024 * 1024).OrderByDescending(x => x.Value).Take(30))
        {
            string advice = entry.Key.IndexOf("Docker", StringComparison.OrdinalIgnoreCase) >= 0 || entry.Key.IndexOf("wsl", StringComparison.OrdinalIgnoreCase) >= 0
                ? "可能含容器、Linux 磁盘或项目数据，请使用对应应用管理存储。"
                : "仅供定位占用。这里可能包含文档、软件或账号数据，请打开目录核对后再整理。";
            result.LargeFolders.Add(new(entry.Key, entry.Value, advice));
        }
        result.Finished = DateTime.Now;
        if (result.Links > 0) result.Notices.Add("已跳过 " + result.Links + " 个连接目录或云占位项目，包括迁移到其他盘的目录。");
        if (result.Errors > 0) result.Notices.Add(result.Errors + " 处无法访问或在扫描中消失，结果不含这些内容；无需提升权限。");
        return result;
    }

    private void Discover(string root, CancellationToken token)
    {
        if (!CanVisit(root)) return;
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string path = stack.Pop();
            if (!seen.Add(path)) continue;
            if (!CanVisit(path)) continue;
            var rule = catalog.Match(path);
            if (rule != null)
            {
                var item = ScanDirectory(rule, token);
                result.Items.Add(item); AddLarge(path, item.TotalBytes);
                continue;
            }
            foreach (var entry in Entries(path))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((entry.Attributes & Native.SkippedAttributes) != 0) { result.Links++; continue; }
                    if (entry is DirectoryInfo) stack.Push(entry.FullName);
                    else if (entry is FileInfo file) { Visit(file.FullName); AddLarge(file.FullName, file.Length); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Errors++; }
            }
        }
    }

    internal CacheItem ScanDirectory(Rule rule, CancellationToken token)
    {
        var item = new CacheItem(rule);
        var potential = new List<Candidate>();
        var downloadGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        var stack = new Stack<string>(); stack.Push(rule.Root);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string directory = stack.Pop();
            if (!CanVisit(directory, item)) continue;
            foreach (var entry in Entries(directory, item))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((entry.Attributes & Native.SkippedAttributes) != 0) { item.Links++; result.Links++; continue; }
                    if (entry is DirectoryInfo)
                    {
                        if (RuleCatalog.ProtectedDirectories.Contains(entry.Name)) { item.Protected++; continue; }
                        stack.Push(entry.FullName); continue;
                    }
                    if (entry is not FileInfo file) continue;
                    Visit(file.FullName); item.TotalBytes += file.Length; item.TotalFiles++;
                    string ext = file.Extension;
                    var candidate = new Candidate(file.FullName, rule.Root, rule.Kind, file.Length, file.CreationTimeUtc.ToFileTimeUtc(), file.LastWriteTimeUtc.ToFileTimeUtc());
                    if (RuleCatalog.IsPersistentFile(file.FullName)) { item.Protected++; continue; }
                    if (rule.Kind == CacheKind.Temp)
                    {
                        if (RuleCatalog.DownloadExtensions.Contains(ext)) downloadGroups.Add(DownloadGroup(file.FullName, rule.Root));
                        if (Math.Max(candidate.Created, candidate.Modified) >= cutoff || RuleCatalog.PersonalExtensions.Contains(ext) || RuleCatalog.DownloadExtensions.Contains(ext))
                        { item.Protected++; continue; }
                    }
                    if (++candidateCount > MaxCandidates) throw new ScanLimitException();
                    potential.Add(candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { item.Errors++; result.Errors++; }
            }
        }
        foreach (var file in potential)
        {
            if (rule.Kind == CacheKind.Temp && downloadGroups.Contains(DownloadGroup(file.Path, rule.Root))) item.Protected++;
            else item.Files.Add(file);
        }
        return item;
    }

    private static string DownloadGroup(string path, string root)
    {
        var relative = RuleCatalog.RelativeWithin(root, path);
        int separator = relative.IndexOf('\\');
        // A top-level incomplete download also protects its matching basename companion.
        if (separator >= 0) return relative.Substring(0, separator);
        while (RuleCatalog.DownloadExtensions.Contains(Path.GetExtension(relative))) relative = Path.GetFileNameWithoutExtension(relative);
        return Path.GetFileNameWithoutExtension(relative);
    }

    private FileSystemInfo[] Entries(string path, CacheItem? item = null)
    {
        try { return new DirectoryInfo(path).GetFileSystemInfos(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { result.Errors++; if (item != null) item.Errors++; return []; }
    }

    private void Visit(string path)
    {
        if (++result.VisitedFiles > MaxVisited) throw new ScanLimitException();
        if (clock.ElapsedMilliseconds - lastUpdate < 350) return;
        lastUpdate = clock.ElapsedMilliseconds;
        progress?.Report("已检查 " + result.VisitedFiles.ToString("N0") + " 个文件  ·  " + path);
    }

    private void AddLarge(string path, long bytes)
    {
        var parts = RuleCatalog.RelativeWithin(context.AppData, path).Split('\\');
        if (parts.Length < 2) return;
        string key = Path.Combine(context.AppData, parts[0], parts[1]);
        large.TryGetValue(key, out long existing);
        large[key] = existing + bytes;
    }

    private void ReadOnlySize(string root, CancellationToken token)
    {
        if (!CanVisit(root)) return;
        long bytes = 0;
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var path = stack.Pop();
            if (!CanVisit(path)) continue;
            foreach (var entry in Entries(path))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((entry.Attributes & Native.SkippedAttributes) != 0) { result.Links++; continue; }
                    if (entry is DirectoryInfo) stack.Push(entry.FullName);
                    else if (entry is FileInfo file) { bytes += file.Length; Visit(file.FullName); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Errors++; }
            }
        }
        large[root] = bytes;
    }

    private bool CanVisit(string path, CacheItem? item = null)
    {
        var state = Native.InspectDirectory(path);
        if (state == DirectoryState.Safe) return true;
        if (state == DirectoryState.Redirected) { result.Links++; if (item != null) item.Links++; }
        else { result.Errors++; if (item != null) item.Errors++; }
        return false;
    }

    private sealed class ScanLimitException : Exception { }
}
