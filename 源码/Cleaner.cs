namespace CacheCleaner;

internal sealed class CleanResult
{
    public int Deleted { get; set; }
    public int Skipped { get; set; }
    public long DeletedBytes { get; set; }
    public bool Cancelled { get; set; }
    public string LogPath { get; set; } = "";
    public int UnloggedDetails { get; set; }
    public Dictionary<string, int> Reasons { get; } = [];
}

internal sealed class Cleaner(ScanContext context)
{
    public CleanResult Run(IReadOnlyList<CacheItem> items, DateTime scanned, IProgress<string>? progress, CancellationToken token, string? logDirectory = null)
    {
        if (scanned == default || scanned > DateTime.Now.AddMinutes(5) || DateTime.Now - scanned > TimeSpan.FromHours(24)) throw new InvalidOperationException("扫描结果已过期或时间异常，请先重新扫描。");
        var catalog = new RuleCatalog(context);
        var result = new CleanResult();
        string folder = logDirectory ?? Reports.DirectoryPath;
        Directory.CreateDirectory(folder);
        result.LogPath = Path.Combine(folder, "清理-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".jsonl");
        // Fail closed if the audit log cannot be created before touching a candidate.
        using var writer = new StreamWriter(new FileStream(result.LogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        writer.WriteLine(Reports.Serialize(new { Event = "开始", Time = DateTime.Now.ToString("O"), Scanned = scanned.ToString("O"), Roots = items.Select(i => i.Rule.Root).ToArray() }));
        int processed = 0, total = items.Sum(i => i.Files.Count);
        var reported = System.Diagnostics.Stopwatch.StartNew();
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (token.IsCancellationRequested) { result.Cancelled = true; break; }
            HashSet<string>? freshTemp = null;
            if (item.Rule.Kind == CacheKind.Temp)
            {
                try
                {
                    var fresh = new Scanner(context, progress).ScanDirectory(item.Rule, token);
                    freshTemp = fresh.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                catch (OperationCanceledException) { result.Cancelled = true; break; }
            }
            var processedFiles = new HashSet<Candidate>();
            try
            {
              foreach (var candidate in item.Files)
              {
                if (token.IsCancellationRequested) { result.Cancelled = true; break; }
                if (!attempted.Add(candidate.Path)) continue;
                string status = freshTemp != null && !freshTemp.Contains(candidate.Path) ? "临时文件保护规则或未完成下载" :
                    RuleCatalog.Same(candidate.Root, item.Rule.Root) ? Native.DeleteSnapshot(candidate, catalog) : "范围校验失败";
                if (status == "已删除")
                {
                    result.Deleted++; result.DeletedBytes += candidate.Length;
                    item.TotalBytes = Math.Max(0, item.TotalBytes - candidate.Length); item.TotalFiles--;
                }
                else
                {
                    result.Skipped++;
                    result.Reasons.TryGetValue(status, out int count);
                    result.Reasons[status] = count + 1;
                    // Retrying changed or locked files requires a fresh scan.
                }
                processedFiles.Add(candidate);
                if (writer.BaseStream.Position < 5L * 1024 * 1024) writer.WriteLine(Reports.Serialize(new { candidate.Path, candidate.Length, Status = status }));
                else result.UnloggedDetails++;
                if (++processed % 150 == 0 || reported.ElapsedMilliseconds > 350)
                { progress?.Report("正在清理 " + processed.ToString("N0") + " / " + total.ToString("N0") + " 个文件  ·  已删除 " + Format.Size(result.DeletedBytes)); reported.Restart(); }
              }
            }
            finally { item.Files.RemoveAll(processedFiles.Contains); }
            if (result.Cancelled) break;
        }
        writer.WriteLine(Reports.Serialize(new { Event = "完成", Time = DateTime.Now.ToString("O"), result.Deleted, result.Skipped, result.DeletedBytes, result.Cancelled, result.Reasons, result.UnloggedDetails }));
        if (logDirectory == null) Reports.Prune(folder, result.LogPath);
        return result;
    }
}
