using System.Diagnostics;
#if NETFRAMEWORK
using System.Runtime.InteropServices;
#endif

namespace CacheCleaner;

internal sealed class MainForm : Form
{
    private static readonly Color Ink = Color.FromArgb(29, 44, 66), Muted = Color.FromArgb(99, 113, 132), Blue = Color.FromArgb(42, 105, 220);
    private readonly ScanContext context = new();
    private readonly Button scan = Button("开始扫描", true), clean = Button("清理所选", true), recommended = Button("勾选建议项 ▾"), none = Button("取消全部勾选");
    private readonly ContextMenuStrip recommendationMenu = new();
    private readonly Label freeValue = new(), totalValue = new(), selectedValue = new();
    private readonly Label advice = new(), detail = new(), status = new();
    private readonly Label selectionHint = new();
    private readonly ProgressBar progressBar = new();
    private readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly TextBox search = new() { Width = 240, AccessibleName = "搜索应用名称或目录" };
    private readonly DataGridView grid = Grid(), largeGrid = Grid();
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, Padding = new Point(15, 7) };
    private readonly Button open = Button("打开所在目录"), records = Button("查看扫描 / 清理记录");
    private ScanResult? current;
    private CancellationTokenSource? cancellation;
    private bool busy, populating, closeWhenStopped;
    private string? latestReport;
    private string? lastCleanup;
    private int sortColumn = 3;
    private bool sortDescending = true;

    public MainForm(bool autoScan = true)
    {
        var version = typeof(MainForm).Assembly.GetName().Version!;
        Text = $"C 盘缓存清理器 v{version.Major}.{version.Minor}";
#if NETFRAMEWORK
        search.HandleCreated += (_, _) => SendMessageW(search.Handle, 0x1501, IntPtr.Zero, search.AccessibleName);
#else
        search.PlaceholderText = search.AccessibleName;
#endif
        Font = new Font("Microsoft YaHei UI", 9.5f);
        ForeColor = Ink; BackColor = Color.FromArgb(244, 247, 251);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(1240, 830); MinimumSize = new Size(1030, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Application;
        BuildLayout(); BuildGrids();
        scan.Click += async (_, _) => { if (busy) { cancellation?.Cancel(); scan.Enabled = false; status.Text = "正在停止，请稍候…"; } else await ScanAsync(); };
        clean.Click += async (_, _) => await CleanAsync();
        recommendationMenu.Items.Add("只勾选一级", null, (_, _) => SelectRecommended(1));
        recommendationMenu.Items.Add("只勾选二级", null, (_, _) => SelectRecommended(2));
        recommendationMenu.Items.Add("勾选一级和二级", null, (_, _) => SelectRecommended(1, 2));
        recommended.Click += (_, _) => recommendationMenu.Show(recommended, new Point(0, recommended.Height));
        FormClosed += (_, _) => recommendationMenu.Dispose();
        none.Click += (_, _) => { if (current == null) return; foreach (var i in current.Items) i.Selected = false; Populate(); };
        filter.SelectedIndexChanged += (_, _) => Populate(); search.TextChanged += (_, _) => Populate();
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_, e) =>
        {
            if (populating || e.RowIndex < 0 || e.ColumnIndex != 0 || busy) return;
            if (grid.Rows[e.RowIndex].Tag is CacheItem item)
            {
                item.Selected = item.Files.Count > 0 && Convert.ToBoolean(grid.Rows[e.RowIndex].Cells[0].Value);
                if (!item.Selected) { populating = true; try { grid.Rows[e.RowIndex].Cells[0].Value = false; } finally { populating = false; } }
                UpdateSelection();
            }
        };
        grid.SelectionChanged += (_, _) => ShowDetails(); largeGrid.SelectionChanged += (_, _) => ShowDetails(); tabs.SelectedIndexChanged += (_, _) => { UpdateSelection(); ShowDetails(); };
        open.Click += (_, _) => OpenSelected();
        records.Click += (_, _) => { try { Directory.CreateDirectory(Reports.DirectoryPath); OpenPath(Reports.DirectoryPath); } catch (Exception e) { ShowError(e); } };
        FormClosing += (_, e) => { if (!busy) return; e.Cancel = true; closeWhenStopped = true; cancellation?.Cancel(); status.Text = "正在安全停止后关闭…"; };
        Shown += (_, _) => FitScreen();
        if (autoScan) Shown += async (_, _) => await ScanAsync();
        SetBusy(false); UpdateDisk(); UpdateSelection();
    }

#if NETFRAMEWORK
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr handle, uint message, IntPtr wParam, string text);
#endif

    private void FitScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width - 40), Math.Min(MinimumSize.Height, area.Height - 60));
        Size = new Size(Math.Min(Width, area.Width - 40), Math.Min(Height, area.Height - 60));
        CenterToScreen();
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(22, 0, 22, 10) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        Controls.Add(layout);
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Ink, Margin = new Padding(-22, 0, -22, 15), Padding = new Padding(25, 16, 25, 10) };
        var heading = new Label { Text = "C 盘缓存清理器", Font = new Font(Font.FontFamily, 22, FontStyle.Bold), ForeColor = Color.White, AutoSize = true, Location = new Point(25, 12) };
        var sub = new Label { Text = "看清占用 · 按需选择 · 安全跳过在用文件", ForeColor = Color.FromArgb(187, 203, 227), AutoSize = true, Location = new Point(28, 53) };
        header.Controls.AddRange([heading, sub, scan]);
        scan.Size = new Size(138, 38); scan.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        header.Resize += (_, _) => scan.Location = new Point(header.Width - scan.Width - 28, 22);
        layout.Controls.Add(header, 0, 0);

        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
        for (int i = 0; i < 3; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        cards.Controls.Add(Card("C 盘可用空间", freeValue, "实际剩余容量"), 0, 0);
        cards.Controls.Add(Card("已识别缓存总量", totalValue, "包含暂时保留的临时文件"), 1, 0);
        cards.Controls.Add(Card("所选预计可清理", selectedValue, "实际释放量受文件占用等影响"), 2, 0);
        layout.Controls.Add(cards, 0, 1);

        advice.Dock = DockStyle.Fill; advice.Margin = new Padding(0, 0, 0, 8); advice.Padding = new Padding(12, 9, 12, 5);
        advice.BackColor = Color.FromArgb(232, 240, 254); advice.ForeColor = Color.FromArgb(37, 78, 139);
        advice.Text = "先扫描占用，再选择需要清理的项目。启动只扫描，不会自动删除。";
        layout.Controls.Add(advice, 0, 2);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0, 5, 0, 0) };
        filter.Items.AddRange(["全部缓存", "图形缓存", "临时文件", "网页缓存", "开发缓存"]); filter.SelectedIndex = 0;
        filter.Margin = new Padding(0, 2, 10, 0); search.Margin = new Padding(0, 2, 12, 0);
        recommended.AutoSize = true; recommended.Height = 31; recommended.Margin = new Padding(0, 0, 10, 0);
        none.AutoSize = true; none.Height = 31;
        toolbar.Controls.AddRange([filter, search, recommended, none]); layout.Controls.Add(toolbar, 0, 3);

        var cacheTab = new TabPage("缓存清理") { BackColor = Color.White, Padding = new Padding(1) };
        var largeTab = new TabPage("大目录参考（只读）") { BackColor = Color.White, Padding = new Padding(1) };
        cacheTab.Controls.Add(grid); largeTab.Controls.Add(largeGrid); tabs.TabPages.AddRange([cacheTab, largeTab]); layout.Controls.Add(tabs, 0, 4);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 8, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        detail.Dock = DockStyle.Fill; detail.ForeColor = Muted; detail.Text = "选择一行可查看清理建议和完整目录。"; detail.AutoEllipsis = true;
        bottom.Controls.Add(detail, 0, 0); clean.Dock = DockStyle.Fill; clean.Margin = new Padding(12, 8, 0, 8); bottom.Controls.Add(clean, 1, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), WrapContents = false };
        open.AutoSize = true; open.Height = 30; records.AutoSize = true; records.Height = 30;
        actions.Controls.AddRange([open, records]); bottom.Controls.Add(actions, 0, 1);
        selectionHint.Dock = DockStyle.Fill; selectionHint.Text = "默认不勾选任何项目"; selectionHint.TextAlign = ContentAlignment.MiddleRight; selectionHint.ForeColor = Muted;
        bottom.Controls.Add(selectionHint, 1, 1); layout.Controls.Add(bottom, 0, 5);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.AutoEllipsis = true; status.ForeColor = Muted;
        progressBar.Dock = DockStyle.Fill; progressBar.Margin = new Padding(4, 8, 0, 5); progressBar.Visible = false;
        footer.Controls.Add(status, 0, 0); footer.Controls.Add(progressBar, 1, 0); layout.Controls.Add(footer, 0, 6);
    }

    private Panel Card(string title, Label value, string note)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0, 0, 12, 0), Padding = new Padding(17, 10, 10, 8) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 20)); table.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); table.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        table.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Muted }, 0, 0);
        value.Text = "—"; value.Dock = DockStyle.Fill; value.Font = new Font(Font.FontFamily, 21, FontStyle.Bold); value.ForeColor = Blue;
        table.Controls.Add(value, 0, 1); table.Controls.Add(new Label { Text = note, AutoSize = true, ForeColor = Muted, Font = new Font(Font.FontFamily, 8.5f) }, 0, 2);
        panel.Controls.Add(table); return panel;
    }

    private static Button Button(string text, bool primary = false) => new()
    {
        Text = text, FlatStyle = FlatStyle.Flat, BackColor = primary ? Blue : Color.White,
        ForeColor = primary ? Color.White : Ink, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
        Padding = new Padding(9, 2, 9, 2), FlatAppearance = { BorderColor = primary ? Blue : Color.FromArgb(212, 221, 233) }
    };

    private static DataGridView Grid() => new()
    {
        Dock = DockStyle.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
        AutoGenerateColumns = false, EnableHeadersVisualStyles = false, ColumnHeadersHeight = 38,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        RowTemplate = { Height = 36 }, GridColor = Color.FromArgb(234, 239, 246),
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        DefaultCellStyle = { SelectionBackColor = Color.FromArgb(226, 237, 255), SelectionForeColor = Ink, Padding = new Padding(5, 2, 5, 2) },
        ColumnHeadersDefaultCellStyle = { BackColor = Color.FromArgb(246, 248, 252), ForeColor = Muted, Padding = new Padding(4), SelectionBackColor = Color.FromArgb(246, 248, 252) },
        AlternatingRowsDefaultCellStyle = { BackColor = Color.FromArgb(251, 252, 254) }
    };

    private void BuildGrids()
    {
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "选择", Width = 52, SortMode = DataGridViewColumnSortMode.NotSortable });
        AddColumn(grid, "级别", 120); AddColumn(grid, "项目", 240); AddColumn(grid, "占用", 100); AddColumn(grid, "可清理", 100); AddColumn(grid, "可清理文件", 105);
        AddColumn(grid, "目录", 200, true);
        grid.Columns[1].SortMode = grid.Columns[3].SortMode = DataGridViewColumnSortMode.Programmatic;
        grid.ColumnHeaderMouseClick += (_, e) => SortByColumn(e.ColumnIndex);
        AddColumn(largeGrid, "占用", 110); AddColumn(largeGrid, "目录", 430, true); AddColumn(largeGrid, "整理建议", 430, true);
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != 0) OpenSelected(); };
        largeGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelected(); };
    }

    private static void AddColumn(DataGridView target, string name, int width, bool fill = false) => target.Columns.Add(new DataGridViewTextBoxColumn
    { HeaderText = name, Width = width, ReadOnly = true, AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None, MinimumWidth = 70, SortMode = DataGridViewColumnSortMode.NotSortable });

    private void Populate()
    {
        if (populating) return;
        populating = true;
        try
        {
            grid.Rows.Clear();
            if (current == null) return;
            string q = search.Text.Trim();
            foreach (var item in SortedItems().Where(i => i.TotalFiles > 0).Where(i => filter.SelectedIndex == 0 || Format.Kind(i.Rule.Kind) == filter.Text)
                .Where(i => q.Length == 0 || i.Rule.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || i.Rule.Root.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                int row = grid.Rows.Add(item.Selected, item.Rule.LevelText, item.Rule.Name, Format.Size(item.TotalBytes), Format.Size(item.EligibleBytes), item.Files.Count.ToString("N0"), item.Rule.Root);
                grid.Rows[row].Tag = item;
                grid.Rows[row].Cells[0].ReadOnly = item.Files.Count == 0;
                grid.Rows[row].Cells[1].Style.ForeColor = item.Rule.Level == 1 ? Color.FromArgb(29, 129, 92) : item.Rule.Level == 2 ? Color.FromArgb(163, 106, 21) : Color.FromArgb(125, 85, 169);
                foreach (DataGridViewCell cell in grid.Rows[row].Cells) cell.ToolTipText = item.Rule.Advice + "\n" + item.Rule.Root;
            }
            grid.Columns[1].HeaderCell.SortGlyphDirection = sortColumn == 1 ? (sortDescending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
            grid.Columns[3].HeaderCell.SortGlyphDirection = sortColumn == 3 ? (sortDescending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
            largeGrid.Rows.Clear();
            foreach (var folder in current.LargeFolders)
            { int row = largeGrid.Rows.Add(Format.Size(folder.Bytes), folder.Path, folder.Advice); largeGrid.Rows[row].Tag = folder; }
            totalValue.Text = Format.Size(current.TotalBytes);
            UpdateSelection(); ShowDetails();
        }
        finally { populating = false; }
    }

    private IEnumerable<CacheItem> SortedItems()
    {
        if (current == null) return [];
        IOrderedEnumerable<CacheItem> ordered = sortColumn == 1
            ? sortDescending ? current.Items.OrderByDescending(i => i.Rule.Level) : current.Items.OrderBy(i => i.Rule.Level)
            : sortDescending ? current.Items.OrderByDescending(i => i.TotalBytes) : current.Items.OrderBy(i => i.TotalBytes);
        return sortColumn == 1
            ? ordered.ThenByDescending(i => i.TotalBytes).ThenBy(i => i.Rule.Root, StringComparer.OrdinalIgnoreCase)
            : ordered.ThenBy(i => i.Rule.Level).ThenBy(i => i.Rule.Root, StringComparer.OrdinalIgnoreCase);
    }

    private void SortByColumn(int column)
    {
        if (busy || column is not (1 or 3)) return;
        grid.EndEdit();
        sortDescending = sortColumn == column ? !sortDescending : column == 3;
        sortColumn = column;
        Populate();
    }

    private void SelectRecommended(params int[] levels)
    {
        if (busy || current == null || tabs.SelectedIndex != 0) return;
        foreach (var item in current.Items) item.Selected = levels.Contains(item.Rule.Level) && item.Files.Count > 0;
        Populate();
    }

    private void UpdateSelection()
    {
        var selected = current?.Items.Where(i => i.Selected).ToArray() ?? [];
        long size = selected.Sum(i => i.EligibleBytes);
        selectedValue.Text = Format.Size(size);
        int visibleSelected = grid.Rows.Cast<DataGridViewRow>().Count(r => r.Tag is CacheItem item && item.Selected);
        int hidden = selected.Length - visibleSelected;
        selectionHint.Text = selected.Length == 0 ? "默认不勾选任何项目" : "已选 " + selected.Length + " 项" + (hidden > 0 ? " · 隐藏 " + hidden + " 项" : "");
        clean.Text = selected.Length == 0 ? "清理所选" : "清理所选 · " + selected.Length;
        bool cachePage = tabs.SelectedIndex == 0;
        clean.Enabled = !busy && cachePage && selected.Any(i => i.Files.Count > 0);
        recommended.Enabled = none.Enabled = filter.Enabled = search.Enabled = !busy && cachePage;
    }

    private void ShowDetails()
    {
        if (tabs.SelectedIndex == 0 && grid.CurrentRow?.Tag is CacheItem item)
            detail.Text = item.Rule.Advice + "\n" + item.Rule.Root + (item.Protected > 0 || item.Errors > 0 ? "  ·  保留 " + item.Protected + " 项，访问受限 " + item.Errors + " 项" : "");
        else if (tabs.SelectedIndex == 1 && largeGrid.CurrentRow?.Tag is LargeFolder folder)
            detail.Text = folder.Advice + "\n大目录与缓存可能重叠，不能把两者相加。只读视图不会提供删除操作。\n" + folder.Path;
        else detail.Text = "选择一行查看建议。清理跳过在用文件、目录连接和扫描后变化的文件；文件大小按 1024 进制显示。";
        open.Enabled = !busy && (tabs.SelectedIndex == 0 ? grid.CurrentRow != null : largeGrid.CurrentRow != null);
    }

    private void UpdateDisk()
    {
        try { var disk = new DriveInfo(context.Drive); freeValue.Text = Format.Size(disk.AvailableFreeSpace); }
        catch { freeValue.Text = "无法读取"; }
    }

    private void SetBusy(bool value)
    {
        busy = value; scan.Text = value ? "停止" : current == null ? "开始扫描" : "重新扫描"; scan.Enabled = true;
        filter.Enabled = search.Enabled = recommended.Enabled = none.Enabled = grid.Enabled = largeGrid.Enabled = !value;
        records.Enabled = !value; progressBar.Visible = value; progressBar.Style = value ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
        UpdateSelection(); ShowDetails();
    }

    private async Task ScanAsync()
    {
        if (busy) return;
        SetBusy(true); cancellation = new CancellationTokenSource(); status.Text = "正在读取文件大小，不读取文件内容…";
        current = null; grid.Rows.Clear(); largeGrid.Rows.Clear(); totalValue.Text = "—"; UpdateSelection();
        advice.Text = "正在扫描 C 盘常见缓存和用户目录。扫描不会删除文件，可随时停止。";
        var update = new Progress<string>(text => status.Text = text);
        try
        {
            current = await Task.Run(() => new Scanner(context, update).Run(cancellation.Token));
            foreach (var item in current.Items) item.Selected = false;
            Populate(); UpdateDisk();
            var levelOne = current.Items.Where(i => i.Rule.Level == 1).Sum(i => i.EligibleBytes);
            advice.Text = (current.Partial ? "部分扫描结果。" : "扫描完成。") + "建议优先清理图形和旧临时缓存，当前约 " + Format.Size(levelOne) + "；网页与开发缓存按需选择。\n" +
                "全部可清理上限约 " + Format.Size(current.EligibleBytes) + "。" + (current.Errors > 0 ? "有无法访问的目录，统计可能不完整。" : "清理前会复核文件状态。") + (current.Links > 0 ? "已跳过目录连接。" : "");
            latestReport = Reports.SaveScan(current);
            status.Text = (lastCleanup == null ? "" : lastCleanup + "  ·  ") + "扫描 " + current.Finished.ToString("HH:mm:ss") + "  ·  " + current.VisitedFiles.ToString("N0") + " 文件  ·  跳过连接 " + current.Links + "  ·  访问受限 " + current.Errors;
        }
        catch (Exception ex) { status.Text = "扫描或保存报告未完成：" + ex.Message; ShowError(ex); }
        finally { cancellation.Dispose(); cancellation = null; SetBusy(false); if (closeWhenStopped) Close(); }
    }

    private async Task CleanAsync()
    {
        if (busy || current == null || tabs.SelectedIndex != 0) return;
        grid.EndEdit();
        var chosen = current.Items.Where(i => i.Selected && i.Files.Count > 0).ToArray();
        if (chosen.Length == 0) return;
        if (!Confirm(chosen)) return;
        cancellation = new CancellationTokenSource(); SetBusy(true); status.Text = "正在复核并清理所选缓存…";
        bool rescan = false;
        try
        {
            var update = new Progress<string>(text => status.Text = text);
            var result = await Task.Run(() => new Cleaner(context).Run(chosen, current.Finished, update, cancellation.Token));
            lastCleanup = "最近清理 " + Format.Size(result.DeletedBytes) + "（" + result.Deleted.ToString("N0") + " 文件）";
            UpdateDisk();
            string reasons = string.Join("\n", result.Reasons.OrderByDescending(x => x.Value).Take(5).Select(x => "• " + x.Key + "：" + x.Value));
            if (!closeWhenStopped) MessageBox.Show(this, (result.Cancelled ? "清理已停止。\n\n" : "清理完成。\n\n") + "已删除：" + result.Deleted.ToString("N0") + " 个文件，约 " + Format.Size(result.DeletedBytes) +
                "\n已跳过：" + result.Skipped.ToString("N0") + " 个文件\n" + reasons + "\n\n详细记录：" + result.LogPath + "\n确认后会重新扫描占用。", "清理结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
            rescan = true;
        }
        catch (Exception ex)
        {
            // Never allow a second attempt from a potentially stale partial operation.
            current = null; grid.Rows.Clear(); largeGrid.Rows.Clear(); totalValue.Text = "—";
            status.Text = "操作中断，请重新扫描。已完成的操作可在记录目录查看。"; ShowError(ex);
        }
        finally
        {
            cancellation.Dispose(); cancellation = null; if (current != null) foreach (var item in current.Items) item.Selected = false;
            SetBusy(false); if (closeWhenStopped) { Close(); rescan = false; }
        }
        if (rescan) await ScanAsync();
    }

    private bool Confirm(CacheItem[] selected)
    {
        using var dialog = new Form { Text = "确认清理所选缓存", AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.CenterParent, Font = Font, ClientSize = new Size(790, 460), MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = BackColor };
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        list.Columns.Add("项目", 235); list.Columns.Add("预计可清理", 100); list.Columns.Add("目录", 400);
        foreach (var item in selected) list.Items.Add(new ListViewItem([item.Rule.Name, Format.Size(item.EligibleBytes), item.Rule.Root]));
        var warning = new Label { Dock = DockStyle.Top, Height = 95, Padding = new Padding(15, 12, 15, 5), Text = "所选 " + selected.Length + " 项，共 " + selected.Sum(i => i.Files.Count).ToString("N0") + " 个文件，预计最多 " + Format.Size(selected.Sum(i => i.EligibleBytes)) + "。\n\n缓存文件将永久删除，不进入回收站；在用或变化的文件会跳过。网页和开发缓存后续可能需要重新下载或构建。" };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
        var yes = Button("开始清理", true); yes.AutoSize = true; yes.DialogResult = DialogResult.OK;
        var no = Button("返回"); no.AutoSize = true; no.DialogResult = DialogResult.Cancel;
        bar.Controls.AddRange([yes, no]); dialog.Controls.Add(list); dialog.Controls.Add(warning); dialog.Controls.Add(bar);
        dialog.CancelButton = no; dialog.Shown += (_, _) => no.Focus();
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    private void OpenSelected()
    {
        string? path = tabs.SelectedIndex == 0 ? (grid.CurrentRow?.Tag as CacheItem)?.Rule.Root : (largeGrid.CurrentRow?.Tag as LargeFolder)?.Path;
        if (path == null) return;
        try { if (Directory.Exists(path)) OpenPath(path); else MessageBox.Show(this, "目录已不存在，请重新扫描。", "提示"); }
        catch (Exception ex) { ShowError(ex); }
    }

    private static void OpenPath(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, "未完成操作", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    internal void RenderPreview(ScanResult data, string destination)
    {
        current = data; Populate(); UpdateDisk();
        advice.Text = "扫描完成。建议优先清理图形和旧临时缓存；网页与开发缓存请按需选择。\n所有项目默认不勾选，选中一行可查看目录和清理影响。";
        status.Text = "只读扫描预览  ·  " + data.VisitedFiles.ToString("N0") + " 个文件  ·  目录连接已跳过";
        Show(); PerformLayout(); Application.DoEvents();
        using var bitmap = new Bitmap(Width, Height); DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height)); bitmap.Save(destination);
        Close();
    }

    internal static void CheckPresentation(Action<bool, string> assert, string preview)
    {
        using var form = new MainForm(false) { ShowInTaskbar = false, Opacity = 0 };
        var data = new ScanResult { Finished = DateTime.Now, VisitedFiles = 12345 };
        var graphics = new CacheItem(new(@"C:\Users\Example\AppData\Local\AMD\DxCache", CacheKind.Graphics, "AMD · 图形缓存", 1, "缓存可重新生成。")) { TotalBytes = 9L << 20, TotalFiles = 1 };
        graphics.Files.Add(new(Path.Combine(graphics.Rule.Root, "sample.bin"), graphics.Rule.Root, CacheKind.Graphics, graphics.TotalBytes, 0, 0));
        var web = new CacheItem(new(@"C:\Users\Example\AppData\Local\Browser\Default\Cache", CacheKind.Web, "浏览器 · 网络缓存", 2, "下次访问会重新下载资源。")) { TotalBytes = 2L << 30, TotalFiles = 1 };
        web.Files.Add(new(Path.Combine(web.Rule.Root, "sample.bin"), web.Rule.Root, CacheKind.Web, web.TotalBytes, 0, 0));
        var developer = new CacheItem(new(@"C:\Users\Example\AppData\Local\pip\Cache", CacheKind.Developer, "pip · 下载缓存", 3, "下次安装可能重新下载依赖。")) { TotalBytes = 17L << 20, TotalFiles = 1 };
        developer.Files.Add(new(Path.Combine(developer.Rule.Root, "sample.bin"), developer.Rule.Root, CacheKind.Developer, developer.TotalBytes, 0, 0));
        data.Items.AddRange([graphics, web, developer]);
        data.LargeFolders.Add(new(@"C:\Users\Example\Downloads", 2L << 30, "请打开目录核对文件。"));
        form.current = data; form.Populate(); form.Show(); Application.DoEvents();
        assert(!form.clean.Enabled && !data.Items.Any(i => i.Selected), "界面默认不勾选、不启用清理");
        form.recommendationMenu.Items[0].PerformClick();
        assert(graphics.Selected && !web.Selected && form.clean.Enabled, "建议项只选择第一级缓存并更新清理状态");
        form.recommendationMenu.Items[1].PerformClick();
        assert(!graphics.Selected && web.Selected && !developer.Selected, "可以单独勾选二级，不包含一级或开发缓存");
        form.recommendationMenu.Items[2].PerformClick();
        assert(graphics.Selected && web.Selected && !developer.Selected, "可以同时勾选一级与二级，不默认选择开发缓存");
        assert(ReferenceEquals(form.grid.Rows[0].Tag, web), "占用默认按数值降序，正确比较 GB 与 MB");
        form.SortByColumn(1);
        assert(ReferenceEquals(form.grid.Rows[0].Tag, graphics) && graphics.Selected && web.Selected, "点击级别按一级到三级排序，并保留勾选");
        form.SortByColumn(1);
        assert(ReferenceEquals(form.grid.Rows[0].Tag, developer) && form.grid.Columns[1].HeaderCell.SortGlyphDirection == SortOrder.Descending, "再次点击级别切换降序并显示箭头");
        form.SortByColumn(3);
        assert(ReferenceEquals(form.grid.Rows[0].Tag, web), "点击占用切换为从大到小排序");
        form.SortByColumn(3);
        assert(ReferenceEquals(form.grid.Rows[0].Tag, graphics) && form.grid.Columns[3].HeaderCell.SortGlyphDirection == SortOrder.Ascending, "再次点击占用切换为从小到大排序");
        form.recommendationMenu.Items[0].PerformClick();
        form.tabs.SelectedIndex = 1; Application.DoEvents();
        assert(!form.clean.Enabled, "只读大目录页面禁止触发清理");
        form.tabs.SelectedIndex = 0;
        form.search.Text = "不存在的样例应用";
        assert(form.grid.Rows.Count == 0 && graphics.Selected && form.selectionHint.Text.Contains("隐藏 1 项"), "筛选隐藏行时保留选择，并明确提示隐藏勾选数");
        form.search.Clear(); form.none.PerformClick();
        assert(!data.Items.Any(i => i.Selected) && !form.clean.Enabled, "取消全部勾选会清除隐藏与可见选择");
        form.grid.Rows[0].Cells[0].Value = true;
        assert(graphics.Selected && form.selectedValue.Text == Format.Size(graphics.EligibleBytes), "逐行勾选会更新所选大小");
        form.none.PerformClick();
        assert(form.freeValue.Height >= TextRenderer.MeasureText(form.freeValue.Text, form.freeValue.Font).Height, "容量数字具有足够显示高度");
        form.freeValue.Text = "64.00 GB";
        form.advice.Text = "扫描完成。建议优先清理图形和旧临时缓存，网页与开发缓存按需选择。\n示例界面仅使用合成数据。";
        form.status.Text = "示例扫描结果 · 不包含任何真实账号或文件名";
        using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height)); image.Save(preview); }
        form.cancellation = new CancellationTokenSource(); form.SetBusy(true); form.Close();
        assert(form.closeWhenStopped && form.cancellation.IsCancellationRequested && !form.IsDisposed, "工作中关闭窗口会先请求取消并等待安全停止");
        form.SetBusy(false); form.cancellation.Dispose(); form.cancellation = null; form.Close();
    }
}
