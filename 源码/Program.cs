namespace CacheCleaner;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if NETFRAMEWORK
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
#else
        ApplicationConfiguration.Initialize();
#endif
        try
        {
            if (args.Length == 2 && args[0] == "--self-test") return SelfTests.Run(Path.GetFullPath(args[1]));
            if (args.Length == 2 && args[0] is "--scan-report" or "--render-preview")
            {
                var update = new DirectProgress(text => File.WriteAllText(Path.GetFullPath(args[1]) + ".progress.txt", text));
                var result = new Scanner(new ScanContext(), update).Run(CancellationToken.None);
                if (args[0] == "--render-preview")
                { Reports.SaveScan(result); using var form = new MainForm(false); form.RenderPreview(result, Path.GetFullPath(args[1])); }
                else File.Copy(Reports.SaveScan(result), Path.GetFullPath(args[1]), true);
                return 0;
            }
            if (args.Length != 0) throw new ArgumentException("不支持此启动参数。请直接双击程序。");
            using var mutex = new Mutex(true, @"Local\CDriveCacheCleaner.v1", out bool created);
            if (!created) { MessageBox.Show("清理器已经在运行，请切换到已打开的窗口。", "C 盘缓存清理器"); return 0; }
            Application.Run(new MainForm());
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length > 0)
            {
                try { Directory.CreateDirectory(Reports.DirectoryPath); File.WriteAllText(Path.Combine(Reports.DirectoryPath, "诊断错误.txt"), ex.ToString()); } catch { }
            }
            else MessageBox.Show(ex.Message, "清理器未能启动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    private sealed class DirectProgress(Action<string> action) : IProgress<string>
    { public void Report(string value) => action(value); }
}
