#if NETFRAMEWORK
using System.Web.Script.Serialization;
#else
using System.Text.Json;
#endif

namespace CacheCleaner;

internal enum CacheKind { Graphics, Temp, Web, Developer }

internal sealed record Rule(string Root, CacheKind Kind, string Name, int Level, string Advice)
{
    public string LevelText => Level == 1 ? "1  建议清理" : Level == 2 ? "2  按需清理" : "3  开发缓存";
}

internal sealed record Candidate(string Path, string Root, CacheKind Kind, long Length, long Created, long Modified);

internal sealed class CacheItem(Rule rule)
{
    public Rule Rule { get; } = rule;
    public long TotalBytes { get; set; }
    public int TotalFiles { get; set; }
    public List<Candidate> Files { get; } = [];
    public long EligibleBytes => Files.Sum(f => f.Length);
    public bool Selected { get; set; }
    public int Errors { get; set; }
    public int Protected { get; set; }
    public int Links { get; set; }
}

internal sealed record LargeFolder(string Path, long Bytes, string Advice);

internal sealed class ScanResult
{
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime Finished { get; set; }
    public List<CacheItem> Items { get; } = [];
    public List<LargeFolder> LargeFolders { get; } = [];
    public List<string> Notices { get; } = [];
    public int Links { get; set; }
    public int Errors { get; set; }
    public long VisitedFiles { get; set; }
    public bool Partial { get; set; }
    public long TotalBytes => Items.Sum(x => x.TotalBytes);
    public long EligibleBytes => Items.Sum(x => x.EligibleBytes);
}

internal sealed class ScanContext
{
    public string Profile { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string WindowsTemp { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
    public string Drive { get; init; } = @"C:\";
    public string AppData => Path.Combine(Profile, "AppData");
    public string Local => Path.Combine(AppData, "Local");
    public string UserTemp => Path.Combine(Local, "Temp");
    public bool IsOnDrive(string path) => string.Equals(Path.GetPathRoot(Path.GetFullPath(path)), Drive, StringComparison.OrdinalIgnoreCase);
}

internal static class Format
{
    public static string Size(long n)
    {
        if (n >= 1L << 30) return (n / (double)(1L << 30)).ToString("0.00") + " GB";
        if (n >= 1L << 20) return (n / (double)(1L << 20)).ToString("0.0") + " MB";
        if (n >= 1024) return (n / 1024d).ToString("0.0") + " KB";
        return n + " B";
    }

    public static string Kind(CacheKind kind) => kind switch
    {
        CacheKind.Graphics => "图形缓存", CacheKind.Temp => "临时文件",
        CacheKind.Web => "网页缓存", _ => "开发缓存"
    };
}

internal static class Reports
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CDriveCacheCleaner", "Records");
#if NETFRAMEWORK
    private static readonly JavaScriptSerializer Serializer = new() { MaxJsonLength = int.MaxValue };

    public static string Serialize<T>(T data, bool formatted = false) => Serializer.Serialize(data);
#else
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize<T>(T data, bool formatted = false) => JsonSerializer.Serialize(data, formatted ? JsonOptions : null);
#endif

    public static string SaveScan(ScanResult result)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "扫描-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
        var data = new
        {
            Started = result.Started.ToString("O"), Finished = result.Finished.ToString("O"), result.Partial, result.TotalBytes, result.EligibleBytes,
            result.Links, result.Errors, result.VisitedFiles, result.Notices,
            SizeUnit = "界面 GB = 1024³ 字节；均为文件逻辑大小，实际释放量以磁盘为准",
            Items = result.Items.Select(i => new { i.Rule.Root, i.Rule.Name, Kind = Format.Kind(i.Rule.Kind), i.Rule.Level, i.Rule.Advice, i.TotalBytes, i.EligibleBytes, i.TotalFiles, EligibleFiles = i.Files.Count, i.Errors, i.Links, i.Protected }),
            LargeFolders = result.LargeFolders
        };
        File.WriteAllText(path, Serialize(data, formatted: true));
        Prune(DirectoryPath, path);
        return path;
    }

    internal static void Prune(string directory, string keep)
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles().Where(f =>
                (f.Name.StartsWith("扫描-", StringComparison.Ordinal) && f.Extension == ".json") ||
                (f.Name.StartsWith("清理-", StringComparison.Ordinal) && f.Extension == ".jsonl"))
                .OrderByDescending(f => RuleCatalog.Same(f.FullName, keep)).ThenByDescending(f => f.LastWriteTimeUtc).ToArray();
            long bytes = 0;
            int count = 0;
            foreach (var file in files)
            {
                if (RuleCatalog.Same(file.FullName, keep)) { bytes += file.Length; count++; continue; }
                if (++count <= 20 && bytes + file.Length <= 25L * 1024 * 1024) bytes += file.Length;
                else if ((file.Attributes & FileAttributes.ReparsePoint) == 0) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Retention failure must not turn a successful scan into a failure. */ }
    }
}
