namespace CacheCleaner;

internal sealed class RuleCatalog(ScanContext context)
{
    private static readonly HashSet<string> Graphics = new(StringComparer.OrdinalIgnoreCase)
    { "D3DSCache", "DxCache", "GLCache", "OglCache", "DxcCache", "VkCache", "ShaderCache", "GrShaderCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GPUCache" };

    public static readonly HashSet<string> PersonalExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx", ".pdf", ".odt", ".ods", ".odp", ".rtf", ".md", ".csv", ".psd", ".ai", ".dwg", ".blend", ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".mp3", ".wav", ".flac", ".m4a", ".jpg", ".jpeg", ".png", ".webp", ".heic", ".gif", ".bmp", ".sqlite", ".db", ".vhd", ".vhdx", ".kdbx", ".pem", ".key" };

    public static readonly HashSet<string> DownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".crdownload", ".part", ".partial", ".download", ".xltd", ".aria2", ".!qb", ".torrent" };

    public static readonly HashSet<string> ProtectedDirectories = new(StringComparer.OrdinalIgnoreCase)
    { "Local Storage", "IndexedDB", "Session Storage", "Sessions", "databases", "AutoRecover", "Recovery", "Documents", "Downloads", "Videos", "Pictures" };
    private static readonly HashSet<string> PersistentFiles = new(StringComparer.OrdinalIgnoreCase)
    { "Cookies", "Cookies-journal", "Login Data", "Login Data-journal", "Bookmarks", "Bookmarks.bak", "History", "History-journal", "Web Data", "Preferences", "Secure Preferences", "Local State" };
    private static readonly HashSet<string> SecretExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".vhd", ".vhdx", ".kdbx", ".pem", ".key", ".pfx", ".p12" };
    public static bool IsPersistentFile(string path) => PersistentFiles.Contains(Path.GetFileName(path)) || SecretExtensions.Contains(Path.GetExtension(path));
    public static bool HasProtectedSubdirectory(string path, string root)
        => RelativeWithin(root, Path.GetDirectoryName(path)!).Split('\\').Any(ProtectedDirectories.Contains);

    public static bool Under(string path, string root) => path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    public static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // All callers already use normalized paths. Check the directory boundary before stripping the prefix.
    public static string RelativeWithin(string root, string path)
    {
        if (Same(path, root)) return "";
        if (!Under(path, root)) throw new ArgumentException("路径不在预期目录内。", nameof(path));
        return path.Substring(root.TrimEnd('\\').Length + 1);
    }

    public Rule? Match(string path)
    {
        path = Path.GetFullPath(path);
        if (!context.IsOnDrive(path)) return null;
        string name = Path.GetFileName(path);
        if (Same(path, context.UserTemp) || Same(path, context.WindowsTemp))
            return new(path, CacheKind.Temp, Same(path, context.UserTemp) ? "用户临时文件（超过 7 天）" : "Windows 临时文件（超过 7 天）", 1,
                "建议清理。只选创建和修改均超过 7 天的文件；文档、图片、录音录像和未完成下载会保留。近期文件和正在使用的文件会跳过。");
        if (Under(path, context.AppData))
        {
            if (HasProtectedSubdirectory(Path.Combine(path, "_"), context.AppData)) return null;
            if (Graphics.Contains(name))
                return new(path, CacheKind.Graphics, AppLabel(path) + " · 图形缓存", 1,
                    "建议清理。着色器与 GPU 缓存会自动重新生成；下次启动应用或游戏时，加载可能稍慢。可先退出对应应用，减少占用文件的跳过数量。");
            bool chromiumCache = name.Equals("Cache", StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(Path.Combine(path, "Cache_Data")) ||
                 (File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "Preferences")) &&
                  (Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, "Code Cache")) || Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, "GPUCache")))));
            bool codeCache = name.Equals("Code Cache", StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(Path.Combine(path, "js")) || Directory.Exists(Path.Combine(path, "wasm")) || File.Exists(Path.Combine(path, "index")));
            bool firefox = name.Equals("cache2", StringComparison.OrdinalIgnoreCase) && Under(path, Path.Combine(context.Local, "Mozilla", "Firefox", "Profiles"));
            if (chromiumCache || codeCache || firefox)
                return new(path, CacheKind.Web, AppLabel(path) + (codeCache ? " · 网页代码缓存" : " · 网络缓存"), 2,
                    "按需清理。建议先关闭对应浏览器或应用；网页图片和脚本会重新下载，首次访问可能较慢。此项不包含 Cookie、密码、书签、聊天记录或网站本地存储。");
            if (name.Equals("ipch", StringComparison.OrdinalIgnoreCase) && Under(path, Path.Combine(context.Local, "Microsoft", "VisualStudio")))
                return Dev(path, "Visual Studio · C++ 智能提示", "关闭 Visual Studio 后再清理。C++ 预编译和智能提示缓存会在下次打开项目时重新构建。");
        }
        if (Same(path, Path.Combine(context.Local, "pip", "Cache")) || Same(path, Path.Combine(context.Profile, ".cache", "pip")))
            return Dev(path, "pip · 下载缓存", "按需清理。已安装的 Python 包会保留；再次安装时可能需要联网下载。");
        if (Same(path, Path.Combine(context.Local, "npm-cache", "_cacache")) || Same(path, Path.Combine(context.AppData, "Roaming", "npm-cache", "_cacache")))
            return Dev(path, "npm · 下载缓存", "按需清理。项目与已安装依赖会保留；再次安装时可能需要联网下载。");
        if (Same(path, Path.Combine(context.Local, "NuGet", "v3-cache")))
            return Dev(path, "NuGet · HTTP 下载缓存", "按需清理。不会触碰全局 packages 目录；后续还原包时可能需要重新联网。");
        if (Same(path, Path.Combine(context.Profile, ".gradle", "caches")))
            return Dev(path, "Gradle · 构建与依赖缓存", "谨慎按需清理。先关闭 IDE、Gradle 构建与守护进程；之后构建可能较慢，并需要重新下载依赖。离线使用时建议保留。");
        return null;
    }

    private static Rule Dev(string path, string name, string advice) => new(path, CacheKind.Developer, name, 3, advice);

    public IEnumerable<string> ExtraRoots()
    {
        yield return context.WindowsTemp;
        yield return Path.Combine(context.Profile, ".gradle", "caches");
        yield return Path.Combine(context.Profile, ".cache", "pip");
    }

    private string AppLabel(string path)
    {
        string relative = RelativeWithin(context.AppData, path);
        var p = relative.Split('\\');
        if (p.Length < 2) return "Windows";
        string app = p[1];
        if (app.Equals("Google", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (app.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && p.Length > 2)
            return p[2].Equals("Edge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Microsoft " + p[2];
        if (app.Equals("Packages", StringComparison.OrdinalIgnoreCase) && p.Length > 2) return p[2].Split('_')[0];
        return app;
    }
}
