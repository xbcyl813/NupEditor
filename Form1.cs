using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NupEditor;

public partial class Form1 : Form
{
    // 统一行高：WinForms 单行 TextBox 会按字体强制固定高度（9F 微软雅黑 ≈ 23px），
    // 因此按钮/标签统一取该高度，保证视觉上完全齐平。
    private const int RowH = 23;
    // 标签列宽 = 所有行标签中最宽者 + 6px 间距：标签与文本框距离紧凑，且所有文本框/下拉框左端严格对齐
    private static readonly int LabelW = ComputeLabelWidth();
    private static int ComputeLabelWidth()
    {
        string[] labels = { L10n.T("NUP 文件:"), L10n.T("游戏文件夹:"), L10n.T("游戏名:"), L10n.T("发行商:"), L10n.T("显示版本:"), L10n.T("图标文件:"),
            L10n.T("输出路径:"), L10n.T("输出文件夹:"), L10n.T("选择 pkg:"), L10n.T("写入目标:"), "Title ID:", L10n.T("pkg 版本:"), "Kind:", "Flags:" };
        using var f = new Font("Microsoft YaHei UI", 9F);
        int max = 0;
        foreach (var s in labels) max = Math.Max(max, TextRenderer.MeasureText(s, f).Width);
        return max + 6;
    }

    private TextBox txtNup = null, txtName = null, txtPublisher = null, txtVersion = null, txtIcon = null, txtOutput = null;
    private TextBox txtLog = null;
    private TextBox txtTitleId = null, txtPkgVersion = null, txtKind = null, txtFlags = null;
    private PictureBox picIcon = null;
    private Label lblStatus = null, lblOutputHint = null;
    private ToolTip iconTip = null;
    private ToolTip nacpTip = null;
    private string lastIconTipText = null;
    private ProgressBar progress = null;
    private TabControl tabs = null, editTabs = null;
    private DataGridView dgvLangs = null, dgvFields = null;
    private ComboBox cmbTargetPkg = null;
    private NupInfo currentInfo = null;
    private NupCore.NupStructure currentStructure = null;
    private NupCore.ResolvedMeta currentResolved = null;
    private byte[] processedIcon;           // 用户新选图标的 JPEG；null = 沿用包内图标
    private bool langLoaded, fieldsLoaded, containerLoaded;
    private uint baselineLangMask;
    private string baselineName = "", baselinePublisher = "", baselineVersion = "";
    private ulong baselineTitleId, baselinePkgVersion;
    private byte baselineKind, baselineFlags;
    private string autoOutputPath = null;      // 输出框当前为自动推荐路径时记录该值；null = 用户手动指定
    private bool settingOutputText = false;    // 抑制程序赋值触发 TextChanged
    private Button btnApply = null, btnLookup = null, btnOutputBrowse = null;
    private CheckBox chkBackup = null, chkSaveIconCopy = null;
    private string savedOutputText = null;     // 取消勾选「备份原文件」时暂存输出路径
    private bool outputPlaceholderMode = false; // 输出框当前显示「不备份：直接修改原文件」占位
    private bool busy = false;                 // 防止「应用 / 联网查询 / 解包 / 压制」并发执行

    // 首页双模式：由「修改方式」单选决定界面布局；NUP 文件 / 游戏文件夹共用全部编辑页与输出路径
    private enum SourceKind { None, Nup, Folder }
    private enum EditMode { Nup, Folder }
    private EditMode editMode = EditMode.Nup;      // 默认 NUP 文件方式
    private SourceKind sourceKind = SourceKind.None;
    private string currentFolder = null;
    private List<NupArchive.PkgSpec> folderSpecs = null;
    private RadioButton rbModeNup = null, rbModeFolder = null;
    private Panel rowNupSource = null, rowFolderSource = null;
    private TableLayoutPanel packOpts = null;
    private RowStyle rowPackOpts = null, rowBackup = null, rowSaveIconCopy = null;
    private ulong? lastLookupTitleId = null;
    private TextBox txtArcFolder = null;
    private Button btnPack = null, btnPackCancel = null, btnApplyCancel = null;
    private CancellationTokenSource applyCts = null;
    private ComboBox cmbPackLevel = null;
    private CheckBox chkPackLargeRaw = null, chkPackVerify = null;
    private CancellationTokenSource packCts = null;

    // 解包页控件
    private TextBox txtArcNup = null, txtArcOutDir = null;
    private TextBox txtArcLog = null;
    private string arcAutoOutDir = null;   // 最近一次由程序自动生成的解包输出目录
    private CheckedListBox lstArcPkgs = null;
    private CheckBox chkArcControl = null, chkArcNoExefs = null, chkArcNoRomfs = null;
    private Button btnArcExtract = null, btnArcCancel = null;
    private ProgressBar arcProgress = null;
    private Label arcStatus = null;
    private CancellationTokenSource arcCts = null;

    // 游戏诊断与修复顶层页控件
    private TextBox txtDiagNup = null;
    private RichTextBox txtDiagReport = null;
    private Button btnDiagRun = null, btnDiagFix = null, btnDiagToc = null, btnDiagCancel = null;
    private Button btnDiagFixVersion = null, btnDiagFixStartup = null, btnDiagFixChinese = null;
    private Button btnDiagFixNacp = null;
    private TextBox txtDiagSaveMiB = null, txtDiagCacheMiB = null;
    private Button btnDiagReplacePreview = null, btnDiagReplaceRun = null, btnDiagDonorBrowse = null;
    private ComboBox cmbDiagTarget = null;
    private TextBox txtDiagDonor = null;
    private CheckBox chkDiagFullSha = null;
    private ProgressBar diagProgress = null;
    private Label diagStatus = null;
    private CancellationTokenSource diagCts = null;
    private DiagReport lastDiagReport = null;
    private TocRelocatePlan lastTocPlan = null;
    private SurgicalPlan lastSurgicalPlan = null;

    // 游戏文件重组顶层页控件
    private TextBox txtOrderNup = null, txtOrderOut = null;
    private RichTextBox txtOrderReport = null;
    private bool orderInConclusion = false, orderConclusionWarn = false;
    private Font orderStatusNormalFont = null, orderStatusBoldFont = null;
    private Button btnOrderRun = null, btnOrderCancel = null;
    private ProgressBar orderProgress = null;
    private Label orderStatus = null;
    private CancellationTokenSource orderCts = null;
    private HomeOrderEstimate lastOrderEstimate = null;
    private string orderAutoOut = null;

    private ComboBox cmbLang = null;
    private bool langSwitching = false;

    public Form1()
    {
        L10n.Init();
        Text = L10n.T("NUP 管理器 v1.0.5  2026-12-30");
        StartPosition = FormStartPosition.CenterScreen;
        // DPI 策略：DpiUnawareGdiScaled（csproj）+ AutoScaleMode.None。
        // 程序始终按 96 DPI 逻辑坐标布局，Windows 对整个窗口做等比 GDI 缩放，
        // 字体/控件/窗体比例恒一致，彻底避免高分屏下错位、裁切、字体溢出。
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9F);
        MinimumSize = new Size(940, 676);
        Size = new Size(1120, 706);
        BuildUi();
    }

    private void BuildUi()
    {
        tabs = new TabControl { Dock = DockStyle.Fill };
        // 高 DPI GDI 缩放下切换标签页时，强制整页重绘以清除残影/杂色
        tabs.SelectedIndexChanged += (s, e) => { tabs.SelectedTab?.Invalidate(true); tabs.SelectedTab?.Update(); cmbLang?.BringToFront(); };
        // 顶层四页：「信息修改/压制nup」（内部 4 个子页）、「解包」「游戏诊断与修复」与「游戏文件重组」
        var editPage = new TabPage(L10n.T("信息修改/压制nup"));
        editTabs = new TabControl { Dock = DockStyle.Fill };
        editTabs.SelectedIndexChanged += (s, e) => { editTabs.SelectedTab?.Invalidate(true); editTabs.SelectedTab?.Update(); };
        editTabs.TabPages.Add(BuildBasicTab());
        editTabs.TabPages.Add(BuildLangTab());
        editTabs.TabPages.Add(BuildFieldsTab());
        editTabs.TabPages.Add(BuildContainerTab());
        editPage.Controls.Add(editTabs);
        tabs.TabPages.Add(editPage);
        tabs.TabPages.Add(BuildArchiveTab());
        tabs.TabPages.Add(BuildDiagnosticsTab());
        tabs.TabPages.Add(BuildHomeOrderTab());

        txtLog = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220) };
        progress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        lblStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = L10n.T("就绪") };
        var logPanel = new Panel { Dock = DockStyle.Bottom, Height = 266 };
        logPanel.Controls.Add(txtLog);
        logPanel.Controls.Add(progress);
        logPanel.Controls.Add(lblStatus);

        // 黑底日志 / 进度 / 状态条只放在第一个子页（基础信息），其余 3 个子页不显示
        editTabs.TabPages[0].Controls.Add(logPanel);
        Controls.Add(tabs);
        // 语言下拉框悬浮于窗体最上层右上角，不占用额外高度、不随页签切换隐藏（标题保持中文）
        // 标准 ComboBox 受系统最小高度限制（25 px），自绘固定项高 16 px 可将实际高度压至 22 px
        cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 16,
            Width = 96, Height = 19,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(ClientSize.Width - 106, 2),
            Tag = "L10N_LOCK", Font = Font };
        cmbLang.DrawItem += (s, e) =>
        {
            var cb = (ComboBox)s;
            if (e.Index < 0 || e.Index >= cb.Items.Count) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var br = new SolidBrush(sel ? SystemColors.Highlight : SystemColors.Window))
                e.Graphics.FillRectangle(br, e.Bounds);
            TextRenderer.DrawText(e.Graphics, cb.Items[e.Index].ToString(), cb.Font, e.Bounds,
                sel ? SystemColors.HighlightText : cb.ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };
        cmbLang.Items.Add("中文");
        cmbLang.Items.Add("English");
        cmbLang.Items.Add(L10n.T("跟随系统"));
        cmbLang.SelectedIndex = L10n.Auto ? 2 : (L10n.Lang == "en" ? 1 : 0);
        cmbLang.SelectedIndexChanged += (s, e) =>
        {
            // 修改 Items[2] 文案也会触发 SelectedIndexChanged，需重入保护
            if (langSwitching) return;
            langSwitching = true;
            try
            {
                L10n.SetLang(cmbLang.SelectedIndex == 2 ? "auto" : cmbLang.SelectedIndex == 1 ? "en" : "zh");
                cmbLang.Items[2] = L10n.T("跟随系统");
                L10n.ApplyTo(this);
                RefreshDynamicL10n();
                if (txtLog != null)
                {
                    int sel = txtLog.SelectionStart;
                    txtLog.Text = L10n.TranslateLog(txtLog.Text);
                    txtLog.SelectionStart = Math.Min(sel, txtLog.TextLength);
                }
                ApplyTips();
                cmbLang.BringToFront();
            }
            finally { langSwitching = false; }
        };
        Controls.Add(cmbLang);
        cmbLang.BringToFront();
        Log(L10n.T("提示：在首页顶部选择「修改方式」（默认 NUP 文件），界面会自动切换为对应布局。只改容器元数据（NACP / 图标 / TLV / pkg 记录），游戏数据不修改。"));
        Log(L10n.T("NUP 文件方式：默认勾选「备份原文件」输出新文件，取消勾选则原地修改；游戏文件夹方式：改动暂存在内存，压制时写入新 NUP，源文件夹只读。两种方式共用全部编辑页与输出路径。"));
    }

    // 垂直堆叠容器：每加一个控件自动占一行，宽度由 TableLayoutPanel 按 100% 分配，
    // 与窗口大小 / DPI 无关，永不需要绝对宽度或绝对 Y 坐标。
    private TableLayoutPanel MakeStack() => new TableLayoutPanel
    {
        Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true,
        Padding = new Padding(8), Margin = Padding.Empty,
        ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) },
    };

    private RowStyle AddStack(TableLayoutPanel stack, Control c, int height)
    {
        int row = stack.RowStyles.Count;
        stack.RowCount = row + 1;          // 显式行数，避免 RowCount=0 时行样式与控件行错位
        var rs = new RowStyle(SizeType.Absolute, height);
        stack.RowStyles.Add(rs);
        c.Dock = DockStyle.Fill;
        c.Margin = new Padding(0, 0, 0, 4);
        stack.Controls.Add(c, 0, row);      // 显式绑定行列
        return rs;
    }

    // 末尾弹性填充行：吸收剩余高度，防止上方固定行被压缩
    private void AddFillRow(TableLayoutPanel stack)
    {
        int row = stack.RowStyles.Count;
        stack.RowCount = row + 1;
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty }, 0, row);
    }

    private TabPage BuildBasicTab()
    {
        var page = new TabPage(L10n.T("基础信息"));
        var stack = MakeStack();
        stack.Padding = new Padding(8, 8, 8, 6); // 按钮行下边距 4px + 此处 6px = 距日志框上沿 10px
        page.Controls.Add(stack);

        // 图标预览高度 = 共用编辑区前 6 行的实际内容下沿（最后一行含 4px 下 Margin），
        // 保证预览框下沿与「输出路径」文本框下沿严格对齐
        int previewH = 5 * (RowH + 4) + 24 - 4;
        int previewRightPad = previewH + 20; // 右侧预览列宽 (previewH+12) + 列间距 8，用于让源路径行与下方编辑区左右对齐

        // 修改方式选择行：决定首页显示 NUP 文件布局还是游戏文件夹布局
        var modeRow = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(8, 0, 0, 0), WrapContents = false };
        modeRow.Controls.Add(new Label { Text = L10n.T("修改方式:"), AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold), Margin = new Padding(0, 0, 14, 0) });
        rbModeNup = new RadioButton { Text = L10n.T("NUP 文件"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 24, 0) };
        rbModeFolder = new RadioButton { Text = L10n.T("游戏文件夹"), AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
        rbModeNup.CheckedChanged += (s, e) => { if (rbModeNup.Checked) SwitchEditMode(EditMode.Nup); };
        rbModeFolder.CheckedChanged += (s, e) => { if (rbModeFolder.Checked) SwitchEditMode(EditMode.Folder); };
        modeRow.Controls.Add(rbModeNup);
        modeRow.Controls.Add(rbModeFolder);
        AddStack(stack, modeRow, 26);

        // 源路径行：按修改方式只显示对应的一行
        rowNupSource = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        rowNupSource.Controls.Add(MakeRow(L10n.T("NUP 文件:"), out txtNup, L10n.T("选择 nup 文件…"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup|所有文件 (*.*)|*.*") };
                if (ofd.ShowDialog() == DialogResult.OK) OpenNupFile(ofd.FileName);
            })));
        rowFolderSource = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        rowFolderSource.Controls.Add(MakeRow(L10n.T("游戏文件夹:"), out txtArcFolder, L10n.T("选择已解包的游戏文件夹…"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var fbd = new FolderBrowserDialog { Description = L10n.T("选择已解包的游戏文件夹（含 base / updates / dlc 或 nup-manifest.json）") };
                if (fbd.ShowDialog() == DialogResult.OK) OpenGameFolder(fbd.SelectedPath);
            })));
        // 源路径行左右与下方编辑区严格对齐（左侧 8px 内边距，右侧避开图标预览列）
        var sourceRow = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(8, 0, previewRightPad, 0) };
        sourceRow.Controls.Add(rowNupSource);
        sourceRow.Controls.Add(rowFolderSource);
        AddStack(stack, sourceRow, RowH + 4);

        // 左右分栏：左侧共用字段行，右侧图标预览从最上沿开始
        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Padding = new Padding(8), Margin = Padding.Empty,
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, previewH + 12));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) left.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 4 ? 24 : RowH + 4));
        // 弹性空白行吸收 main 内多余高度，防止最后一行（输出路径）被拉伸导致浏览按钮变形
        left.RowCount = 7;
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        left.Controls.Add(MakeRow(L10n.T("游戏名:"), out txtName, L10n.T("输入 HOME 显示的游戏名（填进 16 个语言槽）")), 0, 0);
        left.Controls.Add(MakeRow(L10n.T("发行商:"), out txtPublisher, L10n.T("（可留空，保留原值）")), 0, 1);
        left.Controls.Add(MakeRow(L10n.T("显示版本:"), out txtVersion, L10n.T("如 1.0.12（可留空，保留原值）")), 0, 2);
        left.Controls.Add(MakeRow(L10n.T("图标文件:"), out txtIcon, L10n.T("选择图片…"),
            MakeButton(L10n.T("选图…"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = L10n.T("图片 (*.jpg;*.png;*.jpeg;*.bmp)|*.jpg;*.png;*.jpeg;*.bmp") };
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    txtIcon.Text = ofd.FileName;
                    txtIcon.ForeColor = SystemColors.WindowText;
                    PreviewIcon(); // 选图后直接刷新预览，无需额外按钮
                }
            })), 0, 3);
        lblOutputHint = MakeLabel(L10n.T("输出 NUP 文件:"));
        left.Controls.Add(lblOutputHint, 0, 4);
        btnOutputBrowse = MakeButton(L10n.T("浏览…"), 82, (s, e) =>
        {
            using var sfd = new SaveFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup"), FileName = SuggestOutputName() };
            if (sfd.ShowDialog() == DialogResult.OK) SetOutputPath(sfd.FileName, false);
        });
        left.Controls.Add(MakeRow(L10n.T("输出路径:"), out txtOutput, L10n.T("自动或手动指定"), btnOutputBrowse), 0, 5);
        txtOutput.TextChanged += (s, e) => { if (!settingOutputText) autoOutputPath = null; };
        main.Controls.Add(left, 0, 0);

        // 右侧图标预览：上沿与共用编辑区齐平，下沿与输出路径文本框下沿对齐；说明改为 ToolTip
        var previewCol = new Panel { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
        iconTip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 150, ReshowDelay = 150, ShowAlways = true };
        picIcon = new PictureBox { Size = new Size(previewH, previewH), Location = new Point(0, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Margin = Padding.Empty };
        iconTip.SetToolTip(picIcon, L10n.T("未选择图标 / 打开 NUP 或游戏文件夹后自动显示包内图标"));
        previewCol.Controls.Add(picIcon);
        main.Controls.Add(previewCol, 1, 0);
        // +16 为 main 自身上下 Padding，+4 为 AddStack 附加的下 Margin，+2 防 1px 裁切
        AddStack(stack, main, previewH + 26);

        // 备份原文件：紧随输出路径下方（与输出相关），仅「NUP 文件」方式显示
        chkBackup = new CheckBox
        {
            Text = L10n.T("备份原文件（推荐：输出新文件；不勾选将直接原地修改原文件，存在损坏且不可恢复的风险）"),
            Checked = true, AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(8, 0, 0, 0), // 与上方编辑区标签左端对齐
            Font = new Font("Microsoft YaHei UI", 8.5F),
        };
        chkBackup.CheckedChanged += (s, e) => SetBackupMode(chkBackup.Checked);
        rowBackup = AddStack(stack, chkBackup, 22);

        // 压制选项：仅「游戏文件夹」方式显示；与上方行共用 LabelW 标签列，下拉框左端与所有文本框严格对齐
        packOpts = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(8, 0, 0, 0), ColumnCount = 2, RowCount = 1 };
        packOpts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        packOpts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        packOpts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        packOpts.Controls.Add(new Label { Text = L10n.T("压制选项:"), Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty }, 0, 0);
        var packFields = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        cmbPackLevel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Margin = new Padding(0, 0, 16, 0) };
        cmbPackLevel.Items.AddRange(new object[] { "Fast (1)", "Balanced (3)", "Smaller (9)" });
        cmbPackLevel.SelectedIndex = 1;
        packFields.Controls.Add(cmbPackLevel);
        chkPackLargeRaw = new CheckBox { Text = L10n.T(">256 MiB 存 raw"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkPackVerify = new CheckBox { Text = L10n.T("提交前全量复验"), Checked = true, AutoSize = true };
        packFields.Controls.Add(chkPackLargeRaw);
        packFields.Controls.Add(chkPackVerify);
        packOpts.Controls.Add(packFields, 1, 0);
        rowPackOpts = AddStack(stack, packOpts, 26);

        // 本地保存网络图标副本：两种修改方式共用，默认勾选
        chkSaveIconCopy = new CheckBox
        {
            Text = L10n.T("在本地保存图标文件副本（勾选时，从网络下载的图标同时保存到程序目录下的 icon 文件夹）"),
            Checked = true, AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(8, 0, 0, 0), // 与上方编辑区标签左端对齐
            Font = new Font("Microsoft YaHei UI", 8.5F),
        };
        rowSaveIconCopy = AddStack(stack, chkSaveIconCopy, 22);

        // 弹性空白行：吸收剩余高度并推开上方编辑区，使按钮行始终贴近黑底日志框上沿
        AddFillRow(stack);

        // 按钮行上方留出约 10px 间距（6px 行高 + 4px 下边距）
        AddStack(stack, new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty }, 6);

        // 按钮行：「按 Title ID 查询」+ 当前方式对应的操作/取消按钮，整体水平居中
        var applyBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        applyBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        applyBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        applyBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        applyBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var actionBar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
        btnLookup = MakeButton(L10n.T("按 Title ID 查询"), 140, (s, e) => LookupTitleId());
        btnApply = MakeButton(L10n.T("应用（修改游戏信息）"), 210, (s, e) => ApplySingle());
        btnApply.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnApplyCancel = MakeButton(L10n.T("取消应用"), 96, (s, e) => applyCts?.Cancel());
        btnPack = MakeButton(L10n.T("压制（文件夹 → NUP）"), 190, (s, e) => PackFolder());
        btnPack.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnPackCancel = MakeButton(L10n.T("取消压制"), 96, (s, e) => packCts?.Cancel());
        actionBar.Controls.Add(btnLookup);
        actionBar.Controls.Add(btnApply);
        actionBar.Controls.Add(btnApplyCancel);
        actionBar.Controls.Add(btnPack);
        actionBar.Controls.Add(btnPackCancel);
        applyBar.Controls.Add(actionBar, 1, 0);
        AddStack(stack, applyBar, RowH + 8);

        UpdateModeUi();
        return page;
    }

    // ==================== 独立「解包」页（只读原件；压制已移至首页） ====================
    private TabPage BuildArchiveTab()
    {
        var page = new TabPage(L10n.T("解包"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(L10n.T("解包：NUP → 文件夹（只读原件，逐文件 SHA-256 校验）"), true), 22);
        AddStack(stack, MakeRow(L10n.T("NUP 文件:"), out txtArcNup, L10n.T("选择 nup 文件…"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup|所有文件 (*.*)|*.*") };
                if (ofd.ShowDialog() == DialogResult.OK) SetArchiveNup(ofd.FileName);
            }),
            MakeButton(L10n.T("读取结构"), 84, (s, e) => LoadArchivePkgs(txtArcNup.Text))), RowH + 4);

        AddStack(stack, MakeRow(L10n.T("输出文件夹:"), out txtArcOutDir, L10n.T("自动: <NUP 文件名>-extracted（必须不存在）"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var fbd = new FolderBrowserDialog { Description = L10n.T("选择解包输出文件夹的父目录") };
                if (fbd.ShowDialog() == DialogResult.OK)
                {
                    string stem = Path.GetFileNameWithoutExtension(txtArcNup.Text);
                    txtArcOutDir.Text = Path.Combine(fbd.SelectedPath,
                        string.IsNullOrWhiteSpace(stem) ? "nup-extracted" : stem + "-extracted");
                    txtArcOutDir.ForeColor = SystemColors.WindowText;
                    arcAutoOutDir = null; // 用户手动选过目录，后续自动同步路径不再覆盖
                }
            })), RowH + 4);

        var pkgRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        pkgRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        pkgRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pkgRow.Controls.Add(MakeLabel(L10n.T("选择 pkg:")), 0, 0);
        lstArcPkgs = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
            Font = new Font("Microsoft YaHei UI", 8.5F), Margin = new Padding(0, 0, 0, 4) };
        pkgRow.Controls.Add(lstArcPkgs, 1, 0);
        // 行高按 8 行 pkg 计算（含边框与下边距，并留足余量避免末行裁切），便于一次看到多 pkg 结构
        int pkgRowsH = Math.Max(149, lstArcPkgs.ItemHeight * 8 + 13);
        AddStack(stack, pkgRow, pkgRowsH);

        var extractOpts = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        chkArcControl = new CheckBox { Text = L10n.T("导出 control（从 meta TLV）"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkArcNoExefs = new CheckBox { Text = L10n.T("跳过 exefs"), AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkArcNoRomfs = new CheckBox { Text = L10n.T("跳过 romfs"), AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        extractOpts.Controls.Add(chkArcControl);
        extractOpts.Controls.Add(chkArcNoExefs);
        extractOpts.Controls.Add(chkArcNoRomfs);
        AddStack(stack, extractOpts, 24);

        // 「开始解包」在左、「取消解包」在右，整体水平居中（与第一子页「主操作在前、取消在后」一致）
        var extractBtnRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        extractBtnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        extractBtnRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        extractBtnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        extractBtnRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var extractBtns = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
        btnArcExtract = MakeButton(L10n.T("开始解包"), 180, (s, e) => StartExtract());
        btnArcExtract.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnArcCancel = MakeButton(L10n.T("取消解包"), 130, (s, e) => arcCts?.Cancel());
        btnArcCancel.Enabled = false;
        btnArcCancel.Margin = Padding.Empty;
        extractBtns.Controls.Add(btnArcExtract);
        extractBtns.Controls.Add(btnArcCancel);
        extractBtnRow.Controls.Add(extractBtns, 1, 0);
        AddStack(stack, extractBtnRow, RowH + 8);

        AddStack(stack, MakeLabel(L10n.T("提示：解包后切回「信息修改/压制nup」页，将「修改方式」切到「游戏文件夹」并打开解包目录，即可查看/修改游戏信息与图标，再设置输出路径并点「压制」。"), true), 22);

        var logPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        txtArcLog = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220) };
        arcProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        arcStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = L10n.T("就绪") };
        logPanel.Controls.Add(txtArcLog);
        logPanel.Controls.Add(arcProgress);
        logPanel.Controls.Add(arcStatus);
        int logRow = stack.RowStyles.Count;
        stack.RowCount = logRow + 1;
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.Controls.Add(logPanel, 0, logRow);
        return page;
    }

    private string SuggestPackOutputName()
    {
        string src = currentFolder ?? (txtArcFolder != null ? txtArcFolder.Text : "");
        if (string.IsNullOrWhiteSpace(src) || !Directory.Exists(src)) return "output.nup";
        string trimmed = src.TrimEnd('\\', '/');
        return Path.Combine(Path.GetDirectoryName(trimmed), Path.GetFileName(trimmed) + ".nup");
    }

    private void LogArc(string msg)
    {
        if (txtArcLog.InvokeRequired) { BeginInvoke(new Action(() => LogArc(msg))); return; }
        AppendWrapped(txtArcLog, $"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
        arcStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
        LogOnly(msg);
    }

    private void SetArcProgress(ArchiveProgress p)
    {
        if (arcProgress.InvokeRequired) { BeginInvoke(new Action<ArchiveProgress>(SetArcProgress), p); return; }
        arcProgress.Value = Math.Max(0, Math.Min(100, p.Percent));
        string msg = string.IsNullOrEmpty(p.Detail) ? p.Stage : $"{p.Stage}: {p.Detail}";
        arcStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
    }

    // 同步 NUP 路径到解包页（首页打开 NUP 或解包页浏览时共用）：
    // 自动建议输出目录（仅当仍为占位或此前由程序自动生成时更新），并只读解析 pkg 列表。
    private void SetArchiveNup(string path)
    {
        if (txtArcNup == null || string.IsNullOrWhiteSpace(path)) return;
        txtArcNup.Text = path;
        txtArcNup.ForeColor = SystemColors.WindowText;
        string stem = Path.GetFileNameWithoutExtension(path);
        string suggested = Path.Combine(Path.GetDirectoryName(path), stem + "-extracted");
        string cur = txtArcOutDir.Text.Trim();
        bool autoSafe = txtArcOutDir.ForeColor == Color.Gray ||
            string.IsNullOrEmpty(cur) ||
            cur.StartsWith(L10n.T("自动:"), StringComparison.Ordinal) ||
            (arcAutoOutDir != null && string.Equals(cur, arcAutoOutDir, StringComparison.OrdinalIgnoreCase));
        if (autoSafe)
        {
            txtArcOutDir.Text = suggested;
            txtArcOutDir.ForeColor = SystemColors.WindowText;
            arcAutoOutDir = suggested;
        }
        LoadArchivePkgs(path);
    }

    private void LoadArchivePkgs(string nupPath)
    {
        if (string.IsNullOrWhiteSpace(nupPath) || !File.Exists(nupPath)) { LogArc(L10n.T("请先选择有效的 NUP 文件")); return; }
        RunArchiveAsync(ct =>
        {
            LogArc(L10n.T("只读解析 NUP 结构…"));
            using var ar = NupArchive.Open(nupPath, ct);
            BeginInvoke(new Action(() =>
            {
                lstArcPkgs.Items.Clear();
                for (int i = 0; i < ar.Packages.Count; i++)
                {
                    var p = ar.Packages[i];
                    lstArcPkgs.Items.Add($"pkg{i}: {p.KindName} title=0x{p.TitleId:X16} ver=0x{p.Version:X} " +
                        $"files={p.Files.Count} TLV=[{string.Join(",", p.Tlvs.Select(t => t.Type.ToString("X4")))}]", true);
                }
            }));
            LogArc(L10n.T("解析完成：{0} pkg / {1} 文件 / 未压缩 {2} GB；默认全选", (ar.Packages.Count), (ar.Files.Count), L10n.Fmt((ar.UncompressedTotal / (1024.0 * 1024 * 1024)), "F2")));
        });
    }

    private void StartExtract()
    {
        if (string.IsNullOrWhiteSpace(txtArcNup.Text) || !File.Exists(txtArcNup.Text))
        { MessageBox.Show(this, L10n.T("请先选择有效的 NUP 文件"), L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string outDir = txtArcOutDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(outDir)) outDir = Path.Combine(Path.GetDirectoryName(txtArcNup.Text),
            Path.GetFileNameWithoutExtension(txtArcNup.Text) + "-extracted");
        if (Directory.Exists(outDir) || File.Exists(outDir))
        { MessageBox.Show(this, L10n.T("输出文件夹已存在，解包不会覆盖已有文件：\n") + outDir, L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var selected = new List<int>();
        for (int i = 0; i < lstArcPkgs.Items.Count; i++) if (lstArcPkgs.GetItemChecked(i)) selected.Add(i);
        if (selected.Count == 0) { MessageBox.Show(this, L10n.T("请至少勾选一个 pkg"), L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string nup = txtArcNup.Text;
        var opt = new ExtractOptions
        {
            PackageIndexes = selected,
            IncludeControl = chkArcControl.Checked,
            SkipExefs = chkArcNoExefs.Checked,
            SkipRomfs = chkArcNoRomfs.Checked,
        };
        RunArchiveAsync(ct =>
        {
            var res = NupArchive.Extract(nup, outDir, opt, new Progress<ArchiveProgress>(SetArcProgress), ct);
            foreach (var line in res.Lines) LogArc(line);
        });
    }

    // ==================== 首页文件夹模式：查看/修改后压制 ====================
    private void OpenNupFile(string path)
    {
        txtNup.Text = path;
        txtNup.ForeColor = SystemColors.WindowText;
        txtArcFolder.Text = "";
        txtArcFolder.ForeColor = Color.Gray;
        InspectSingle(path);
    }

    private void OpenGameFolder(string path)
    {
        txtArcFolder.Text = path;
        txtArcFolder.ForeColor = SystemColors.WindowText;
        txtNup.Text = "";
        txtNup.ForeColor = Color.Gray;
        InspectFolder(path);
    }

    private void InspectFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) { Log(L10n.T("文件夹不存在")); return; }
            Log(L10n.T("读取游戏文件夹 {0} …", (path)));
            var specs = NupArchive.ReadFolderPackages(path);
            if (specs.Count == 0)
                throw new InvalidDataException(L10n.T("未找到可识别的 pkg 文件夹（base / updates/<ver> / dlc/<tid>/<ver>）"));

            var pkgs = new List<PkgRecord>();
            var tlvSets = new List<List<Tlv>>();
            foreach (var sp in specs)
            {
                string pkgDir = System.IO.Path.Combine(path, sp.Rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                pkgs.Add(new PkgRecord
                {
                    TitleId = sp.TitleId, Version = sp.Version, Kind = sp.Kind, Flags = sp.Flags,
                    Root = 0,
                    Exefs = Directory.Exists(System.IO.Path.Combine(pkgDir, "exefs")) ? 0u : NupCore.DirNone,
                    Romfs = Directory.Exists(System.IO.Path.Combine(pkgDir, "romfs")) ? 0u : NupCore.DirNone,
                });
                tlvSets.Add(sp.Tlvs);
            }
            var st = NupCore.AnalyzeMeta(pkgs, tlvSets);
            var resolved = NupCore.Resolve(st);
            sourceKind = SourceKind.Folder;
            currentFolder = Path.GetFullPath(path);
            folderSpecs = specs;
            currentInfo = null; currentStructure = st; currentResolved = resolved;

            bool hasManifest = File.Exists(System.IO.Path.Combine(path, "nup-manifest.json"));
            Log(L10n.T("文件夹模式：{0} 个 pkg（{1}）；meta 来源={2}", (specs.Count), (st.DescribeRoles()), ((hasManifest ? "nup-manifest.json" : L10n.T("目录布局 + control 文件")))));
            foreach (var pm in st.Pkgs)
                Log($"  pkg{pm.Index} [{pm.Role}] {specs[pm.Index].Rel} title=0x{pm.Pkg.TitleId:X16} ver=0x{pm.Pkg.Version:X} meta=[{pm.TlvSummary}]");
            LoadBasicFields(resolved);
            LoadLangGrid(resolved);
            LoadFieldsGrid(resolved);
            LoadContainerFields(st);
            PopulateTargetCombo(st);

            bool outputPlaceholder = txtOutput.ForeColor == Color.Gray
                || string.IsNullOrWhiteSpace(txtOutput.Text) || txtOutput.Text.Contains("…");
            if (autoOutputPath != null || outputPlaceholder)
            {
                SetOutputPath(SuggestPackOutputName(), true);
                Log(L10n.T("输出路径已自动更新: ") + txtOutput.Text);
            }
            else Log(L10n.T("输出路径保持手动指定: ") + txtOutput.Text);
            UpdateModeUi();
            Log(L10n.T("已按完整结构加载全部编辑页；修改暂存在内存，点「压制」时写入新 NUP，源文件夹不修改"));
        }
        catch (Exception ex)
        {
            sourceKind = SourceKind.None; currentFolder = null; folderSpecs = null;
            UpdateModeUi();
            Log(L10n.T("读取文件夹失败: ") + ex.Message);
        }
    }

    private bool HasMetaChanges(NupCore.WriteOptions opt) =>
        opt.NewName != null || opt.NewPublisher != null || opt.DisplayVersion != null ||
        opt.IconJpeg != null || opt.LangNames != null || opt.LangPublishers != null ||
        opt.NacpOverrides != null || opt.PkgVersion.HasValue || opt.PkgTitleId.HasValue ||
        opt.PkgKind.HasValue || opt.PkgFlags.HasValue;

    // 把首页编辑结果套用到内存中的 pkg 描述与树内 control 文件覆盖，不改动源文件夹
    private void PrepareFolderPackOverrides(NupCore.WriteOptions opt,
        out List<NupArchive.PkgSpec> specs, out Dictionary<string, byte[]> fileOverrides)
    {
        specs = folderSpecs.Select(s => new NupArchive.PkgSpec
        {
            Rel = s.Rel, TitleId = s.TitleId, Version = s.Version, Kind = s.Kind, Flags = s.Flags,
            Tlvs = s.Tlvs.Select(t => new Tlv(t.Type, (byte[])t.Payload.Clone())).ToList(),
        }).ToList();
        fileOverrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        int target = opt.TargetPkgIndex ?? currentStructure.PrimaryIndex;
        if (target < 0 || target >= specs.Count) throw new InvalidDataException(L10n.T("写入目标 pkg 无效"));
        var sp = specs[target];
        var donorNacp = currentResolved.Nacp;
        string version = opt.DisplayVersion;
        if (!NupCore.IsValidDisplayVersion(version)) version = currentStructure.Pkgs[target].VersionText;
        if (!NupCore.IsValidDisplayVersion(version)) version = currentResolved.DisplayVersion;
        if (!NupCore.IsValidDisplayVersion(version)) version = donorNacp != null ? NupCore.CStr(donorNacp, 0x3060, 0x10).Trim() : "";
        if (!NupCore.IsValidDisplayVersion(version)) version = "1.0.0";
        ulong pid = opt.PkgTitleId ?? sp.TitleId;
        byte[] nacp = NupCore.ApplyMetaOptions(sp.Tlvs, opt, donorNacp, version, pid);

        if (opt.PkgTitleId.HasValue) sp.TitleId = opt.PkgTitleId.Value;
        if (opt.PkgVersion.HasValue) sp.Version = opt.PkgVersion.Value;
        if (opt.PkgKind.HasValue) sp.Kind = opt.PkgKind.Value;
        if (opt.PkgFlags.HasValue) sp.Flags = opt.PkgFlags.Value;

        // 同步树内已存在的 control 文件，避免与 meta TLV 内容不一致
        var iconTlv = sp.Tlvs.FirstOrDefault(t => t.Type == 0x0003);
        byte[] icon = iconTlv != null && NupCore.IsValidJpeg(iconTlv.Payload) ? iconTlv.Payload : null;
        string pkgDir = System.IO.Path.Combine(currentFolder, sp.Rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
        foreach (string dir in new[] { System.IO.Path.Combine(pkgDir, "control"),
                                       sp.Rel == "base" ? System.IO.Path.Combine(currentFolder, "control") : null })
        {
            if (dir == null) continue;
            string nacpPath = System.IO.Path.Combine(dir, "control.nacp");
            string iconPath = System.IO.Path.Combine(dir, "icon.jpg");
            if (File.Exists(nacpPath)) fileOverrides[nacpPath] = nacp;
            if (File.Exists(iconPath) && icon != null) fileOverrides[iconPath] = icon;
        }
        Log(L10n.T("压制将套用修改：目标 pkg{0}（{1}），donor NACP={2}", (target), (currentStructure.Pkgs[target].Role), (currentResolved.NacpSource)));
    }

    private void PackFolder()
    {
        if (busy) return;
        if (sourceKind != SourceKind.Folder || string.IsNullOrWhiteSpace(currentFolder) || !Directory.Exists(currentFolder))
        { MessageBox.Show(this, L10n.T("请先在「基础信息」页选择「游戏文件夹」方式并打开解包目录"), L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string outNup = txtOutput.ForeColor == Color.Gray ? "" : txtOutput.Text.Trim();
        if (string.IsNullOrWhiteSpace(outNup) || outNup.Contains("…")) outNup = SuggestPackOutputName();
        if (!outNup.EndsWith(".nup", StringComparison.OrdinalIgnoreCase)) outNup += ".nup";
        if (File.Exists(outNup) || Directory.Exists(outNup))
        { MessageBox.Show(this, L10n.T("输出文件已存在，压制不会覆盖：\n") + outNup, L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        NupCore.WriteOptions opt;
        try { opt = CollectOptions(); }
        catch (Exception ex)
        { MessageBox.Show(this, L10n.T("参数错误: ") + ex.Message, L10n.T("参数错误"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var errs = NupCore.ValidateOptions(opt);
        if (errs.Count > 0)
        {
            MessageBox.Show(this, L10n.T("以下新值无效，请修正后再压制：\n\n - ") + string.Join("\n - ", errs),
                L10n.T("参数校验失败"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        List<NupArchive.PkgSpec> editedSpecs = null;
        Dictionary<string, byte[]> fileOverrides = null;
        try
        {
            if (HasMetaChanges(opt)) PrepareFolderPackOverrides(opt, out editedSpecs, out fileOverrides);
        }
        catch (Exception ex)
        { MessageBox.Show(this, L10n.T("准备压制元数据失败: ") + ex.Message, L10n.T("错误"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        int level = cmbPackLevel.SelectedIndex == 0 ? 1 : cmbPackLevel.SelectedIndex == 2 ? 9 : 3;
        var packOpt = new PackOptions
        {
            Level = level, LargeRaw = chkPackLargeRaw.Checked, Verify = chkPackVerify.Checked,
            PkgSpecsOverride = editedSpecs, FileOverrides = fileOverrides,
        };
        string src = currentFolder;
        // 点击压制时先只读预分析：按默认压制规则模拟 HOME 单调性，只在会走回退时询问策略
        void StartPack(bool direct, bool degraded = false)
        {
            packOpt.HomeDirectOrder = direct;
            Log(L10n.T("开始压制 {0} → {1}（档位 {2}，大文件 raw={3}，重组策略={4}，复验={5}）", (src), (outNup), (level), (packOpt.LargeRaw), (packOpt.HomeDirectOrder), (packOpt.Verify)));
            RunPackAsync(ct =>
            {
                var res = NupArchive.Pack(src, outNup, packOpt,
                    new Progress<ArchiveProgress>(p => SetPackProgress(p.Percent, p.Stage, p.Detail)), ct);
                foreach (var line in res.Lines) LogOnly(line);
                SetProgress(100);
                if (degraded)
                {
                    LogOnly(L10n.T("【提示】") + BuildPackDegradedNotice().Replace("\r\n", " "));
                    BeginInvoke(new Action(() =>
                    {
                        lblStatus.Text = L10n.T("就绪");
                        MessageBox.Show(this, BuildPackDegradedNotice(), L10n.T("未进行游戏文件重组"),
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }));
                }
                else BeginInvoke(new Action(() => lblStatus.Text = L10n.T("就绪")));
            });
        }
        busy = true;
        var preCts = new CancellationTokenSource();
        packCts = preCts;
        SetBusy(true);
        lblStatus.Text = L10n.T("正在分析压制结构（只读，仅读文件指纹，可点「取消压制」中止）…");
        void EndPreAnalysis()
        {
            if (ReferenceEquals(packCts, preCts)) { packCts?.Dispose(); packCts = null; }
            busy = false;
            SetBusy(false);
        }
        void CancelPreAnalysis()
        {
            EndPreAnalysis();
            LogOnly(L10n.T("已取消压制，未写入任何文件"));
            lblStatus.Text = L10n.T("就绪");
        }
        Task.Run(() =>
        {
            try
            {
                var pv = NupArchive.PreviewHomeDirect(src, packOpt, preCts.Token);
                preCts.Token.ThrowIfCancellationRequested();
                BeginInvoke(new Action(() =>
                {
                    if (preCts.IsCancellationRequested) { CancelPreAnalysis(); return; }
                    EndPreAnalysis();
                    bool direct = false;
                    if (pv.NeedsReorder)
                    {
                        LogOnly(pv.Summary);
                        string msg = BuildHomeOrderPrompt(pv.ExpandBytesUpper, true);
                        var ans = MessageBox.Show(this, msg, L10n.T("游戏文件重组"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                        if (ans == DialogResult.Cancel)
                        {
                            LogOnly(L10n.T("已取消压制，未写入任何文件"));
                            lblStatus.Text = L10n.T("就绪");
                            return;
                        }
                        direct = ans == DialogResult.Yes;
                    }
                    else LogOnly(pv.Summary);
                    StartPack(direct);
                }));
            }
            catch (OperationCanceledException)
            {
                BeginInvoke(new Action(CancelPreAnalysis));
            }
            catch (Exception ex)
            {
                // 预分析属于增强提示，失败不得阻断原有压制功能：按默认策略继续，并明确告知未做重组
                BeginInvoke(new Action(() =>
                {
                    if (preCts.IsCancellationRequested) { CancelPreAnalysis(); return; }
                    EndPreAnalysis();
                    Log(L10n.T("压制前分析失败（不影响压制，按默认策略继续）: ") + ex.Message);
                    Log(L10n.T("注意：本次未进行游戏文件重组优化，输出为默认压制文件；完成后另会弹出提示。"));
                    StartPack(false, true);
                }));
            }
        });
    }

    // 压制前分析失败、降级为默认压制时的明确告知文案
    internal static string BuildPackDegradedNotice()
    {
        return L10n.T("本次压制前分析失败，已按默认策略完成压制，未进行游戏文件重组优化。\r\n") +
               L10n.T("用 SeedSwap 安装时可能占用主机双倍存储空间；如需避免，可对输出的 NUP 使用「游戏文件重组」页处理。");
    }

    // 策略询问文案（用户定稿，简洁直述）；forPack=true 用于文件夹压制，false 用于另存
    private static string BuildHomeOrderPrompt(long growBytes, bool forPack = false)
    {
        string size = growBytes >= 1_000_000_000
            ? $"{growBytes / 1e9:F2} GB" : $"{growBytes / 1e6:F1} MB";
        string head = forPack
            ? L10n.T("当前游戏如果采用默认压制策略，会在使用seedswap安装时占用主机双倍存储空间，")
            : L10n.T("当前游戏会在使用seedswap安装时占用主机双倍存储空间，");
        return head + L10n.T("进行游戏文件重组优化后，") +
               L10n.T("可通过seedswap串流安装，不占用额外空间。") +
               L10n.T("预计重组会使游戏文件变大 {0}。\r\n", (size)) +
               L10n.T("需要进行文件重组，请选择“是”；不重组，选择“否”；不进入下一步，选择“取消”。");
    }

    // 重组另存的原子提交：outPath 由本次 WriteFile 刚写出，必然已存在，需覆盖替换
    internal static void CommitReorderOutput(string outPath, string tmpOrder)
    {
        File.Move(tmpOrder, outPath, true);
    }

    private void SetPackProgress(int pct, string stage, string detail)
    {
        if (progress.InvokeRequired) { BeginInvoke(new Action(() => SetPackProgress(pct, stage, detail))); return; }
        progress.Value = Math.Max(0, Math.Min(100, pct));
        string msg = string.IsNullOrEmpty(detail) ? stage : $"{stage}: {detail}";
        lblStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
    }

    private void RunPackAsync(Action<CancellationToken> work)
    {
        if (busy) return;
        busy = true;
        var cts = new CancellationTokenSource();
        packCts = cts;
        SetBusy(true);
        txtLog.Clear();
        SetProgress(0);
        lblStatus.Text = L10n.T("处理中…");
        Task.Run(() =>
        {
            try { work(cts.Token); }
            catch (OperationCanceledException) { Log(L10n.T("已取消压制")); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(L10n.T("错误: ") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    packCts?.Dispose();
                    packCts = null;
                    SetBusy(false);
                    if (lblStatus.Text == L10n.T("处理中…")) lblStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }

    // 开启双缓冲的 DataGridView，避免高分屏 GDI 缩放切换页面时出现重绘残影
    private sealed class BufferedGrid : DataGridView
    {
        public BufferedGrid()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
    }

    // 原生 DataGridView 表头样式：禁用系统主题直绘后才能自定义表头，
    // 用浅蓝底 + 加粗 + 28px 高 + 内边距，与数据行明显区分
    private void StyleGrid(DataGridView g)
    {
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersVisible = true;
        g.ColumnHeadersHeight = 28;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(224, 233, 246),
            ForeColor = Color.FromArgb(30, 50, 80),
            Font = new Font(Font, FontStyle.Bold),
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 4, 0),
            WrapMode = DataGridViewTriState.False,
        };
        g.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            ForeColor = SystemColors.WindowText,
            Font = Font,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 4, 0),
            SelectionBackColor = Color.FromArgb(205, 226, 255),
            SelectionForeColor = SystemColors.WindowText,
        };
        g.CellBorderStyle = DataGridViewCellBorderStyle.Single;
        g.GridColor = Color.FromArgb(208, 215, 224);
        g.BackgroundColor = Color.White;
    }

    // 表格页统一布局：提示行 / 表格 / 按钮行依次占独立行，绝不重叠遮挡表头
    private TableLayoutPanel MakeGridLayout(out Label head, out FlowLayoutPanel bar)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8), Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH + 10));
        head = new Label { Dock = DockStyle.Fill, AutoSize = false, Font = Font, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft };
        bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Margin = Padding.Empty };
        layout.Controls.Add(head, 0, 0);
        layout.Controls.Add(bar, 0, 2);
        return layout;
    }

    private TabPage BuildLangTab()
    {
        var page = new TabPage(L10n.T("语言 / 掩码"));
        var layout = MakeGridLayout(out var head, out var bar);
        head.Text = L10n.T("「支持」勾选 = 写入 supported_languages 掩码；「新名字 / 新发行商」留空 = 沿用基础名 / 原值。");

        dgvLangs = new BufferedGrid
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, ColumnHeadersVisible = true,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            Font = Font, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            Margin = Padding.Empty,
        };
        StyleGrid(dgvLangs);
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("语言"), ReadOnly = true, FillWeight = 70 });
        dgvLangs.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = L10n.T("支持"), FillWeight = 45 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("当前名字"), ReadOnly = true, FillWeight = 130 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("新名字"), FillWeight = 130 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("当前发行商"), ReadOnly = true, FillWeight = 110 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("新发行商"), FillWeight = 110 });
        dgvLangs.Columns[1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        dgvLangs.Columns[1].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        for (int i = 0; i < 16; i++)
            dgvLangs.Rows.Add(NupCore.LangNames[i], false, "", "", "", "");
        layout.Controls.Add(dgvLangs, 0, 1);

        bar.Controls.Add(MakeButton(L10n.T("读取当前语言"), 120, (s, e) => { if (currentResolved != null) LoadLangGrid(currentResolved); else Log(L10n.T("请先在「基础信息」页打开 NUP 文件或游戏文件夹")); }));
        bar.Controls.Add(MakeButton(L10n.T("全部勾选"), 90, (s, e) => SetAllLangChecks(true)));
        bar.Controls.Add(MakeButton(L10n.T("全部取消"), 90, (s, e) => SetAllLangChecks(false)));
        bar.Controls.Add(MakeButton(L10n.T("补中日韩"), 90, (s, e) => AddCjkLangs()));
        // 长提示独占一行并允许自动换行，避免放进不换行的按钮行被右侧裁切
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        var langTip = MakeLabel(L10n.T("「支持」= 写入 supported_languages 掩码；勾选的语言必须有有效游戏名（填「新名字」或沿用「当前名字」，发行商可留空）；联网查询会自动勾选官方返回的语言位。想让 HOME 显示中文名：勾选 zh-CN(14)/zh-TW(13) 并填中文名。"), true);
        langTip.Dock = DockStyle.Fill;
        langTip.AutoSize = false;
        langTip.TextAlign = ContentAlignment.TopLeft;
        langTip.Margin = new Padding(8, 0, 0, 2);
        langTip.Font = new Font("Microsoft YaHei UI", 8.5F);
        layout.Controls.Add(langTip, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildFieldsTab()
    {
        var page = new TabPage(L10n.T("高级 NACP 字段"));
        var layout = MakeGridLayout(out var head, out var bar);
        head.Text = L10n.T("「新值」留空 = 不改。数值：无前缀按十进制、带 0x 按十六进制，失焦自动转为 0x 显示；字符串按 UTF-8；分级为 32 字节十六进制（空格分隔）。");

        dgvFields = new BufferedGrid
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, ColumnHeadersVisible = true,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            Font = Font, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            Margin = Padding.Empty,
        };
        StyleGrid(dgvFields);
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("字段"), ReadOnly = true, FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("偏移"), ReadOnly = true, FillWeight = 50 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("当前值"), ReadOnly = true, FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("新值（留空不改）"), FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L10n.T("说明"), ReadOnly = true, FillWeight = 260 });
        foreach (var f in NupCore.NacpFields)
            dgvFields.Rows.Add(f.Key, "0x" + f.Offset.ToString("X4"), "", "", NupCore.FieldLabel(f) + " — " + NupCore.FieldNote(f));
        // 离开单元格前先校验新值，非法则阻止离开并明确提示
        dgvFields.CellValidating += (s, e) =>
        {
            if (e.ColumnIndex != 3 || e.RowIndex < 0 || e.RowIndex >= NupCore.NacpFields.Length) return;
            // 必须用 e.FormattedValue（正在编辑的新值）：此时 Cells[3].Value 仍是已提交的旧值，
            // 用旧值校验会导致改回合法值时被旧值挡住、编辑框卡死。
            string v = e.FormattedValue?.ToString() ?? dgvFields.Rows[e.RowIndex].Cells[3].Value?.ToString();
            string err = NupCore.ValidateFieldValue(NupCore.NacpFields[e.RowIndex], v);
            if (err != null)
            {
                e.Cancel = true;
                MessageBox.Show(this, err, L10n.T("NACP 字段值无效"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        // 输入结束即把数值规范化为 0x 十六进制显示（无前缀按十进制解析）
        dgvFields.CellEndEdit += (s, e) =>
        {
            if (e.ColumnIndex != 3 || e.RowIndex < 0 || e.RowIndex >= NupCore.NacpFields.Length) return;
            try
            {
                var f = NupCore.NacpFields[e.RowIndex];
                string v = dgvFields.Rows[e.RowIndex].Cells[3].Value?.ToString()?.Trim();
                if (string.IsNullOrEmpty(v)) return;
                string norm = v;
                if (f.Kind == FieldKind.U8 || f.Kind == FieldKind.U16 || f.Kind == FieldKind.U32 || f.Kind == FieldKind.U64)
                    norm = "0x" + NupCore.ParseNum(v, ulong.MaxValue).ToString("X" + (f.Size * 2));
                else if (f.Kind == FieldKind.Blob)
                {
                    string hex = v.Replace(" ", "").Replace("-", "").ToUpperInvariant();
                    norm = string.Join(" ", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
                }
                dgvFields.Rows[e.RowIndex].Cells[3].Value = norm;
            }
            catch { /* 非法输入保留原样，应用时会给出明确报错 */ }
        };
        layout.Controls.Add(dgvFields, 0, 1);

        bar.Controls.Add(MakeButton(L10n.T("读取当前值"), 120, (s, e) => { if (currentResolved != null) LoadFieldsGrid(currentResolved); else Log(L10n.T("请先在「基础信息」页打开 NUP 文件或游戏文件夹")); }));
        bar.Controls.Add(MakeButton(L10n.T("清空所有新值"), 130, (s, e) =>
        {
            for (int i = 0; i < dgvFields.Rows.Count; i++) dgvFields.Rows[i].Cells[3].Value = "";
            Log(L10n.T("已清空高级字段的新值"));
        }));
        var fieldTip = MakeLabel(L10n.T("字段定义来自项目实测文档 nacp.md；不确定的字段保持留空最安全。"), true);
        fieldTip.Dock = DockStyle.None; fieldTip.Margin = new Padding(8, 6, 0, 0);
        bar.Controls.Add(fieldTip);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildContainerTab()
    {
        var page = new TabPage(L10n.T("容器 / pkg 记录"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        var warn = MakeLabel(L10n.T("⚠ 高危：改 title_id / kind 会改变安装身份，必须与 NPDM 签名一致，改错可能无法启动。\n" +
                   "version 编码 = (major<<16)|(minor<<8)|micro，例如 1.0.12 = 0x1000C。改版本会让 HOME 认为装了新版本。\n" +
                   "留空 = 不改。改 title_id/version/kind 后程序会自动重算容器 UUID。"), true);
        warn.ForeColor = Color.Firebrick;
        AddStack(stack, warn, 84);
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH + 4));
        var targetRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty,
            ColumnCount = 2, RowCount = 1,
        };
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        targetRow.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));
        targetRow.Controls.Add(new Label { Text = L10n.T("写入目标:"), Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = Font, Margin = Padding.Empty }, 0, 0);
        cmbTargetPkg = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Font, Margin = new Padding(0, 0, 6, 0) };
        cmbTargetPkg.SelectedIndexChanged += (s, e) =>
        {
            if (cmbTargetPkg.SelectedIndex >= 0)
                Log(L10n.T("写入目标已切换: ") + cmbTargetPkg.SelectedItem);
        };
        targetRow.Controls.Add(cmbTargetPkg, 1, 0);
        stack.Controls.Add(targetRow, 0, 1);
        AddStack(stack, MakeRow("Title ID:", out txtTitleId, L10n.T("0x…（16 位十六进制，留空不改）")), 36);
        AddStack(stack, MakeRow(L10n.T("pkg 版本:"), out txtPkgVersion, L10n.T("0x…（如 0x1000C = 1.0.12）")), 36);
        AddStack(stack, MakeRow("Kind:", out txtKind, L10n.T("0=base 2=add-on（留空不改）")), 36);
        AddStack(stack, MakeRow("Flags:", out txtFlags, L10n.T("0x…（8 位十六进制，留空不改）")), 36);
        var btnBar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
        btnBar.Controls.Add(MakeButton(L10n.T("读取当前值"), 130, (s, e) => { if (currentStructure != null) LoadContainerFields(currentStructure); else Log(L10n.T("请先在「基础信息」页打开 NUP 文件或游戏文件夹")); }));
        AddStack(stack, btnBar, 40);
        return page;
    }

    // ==================== 游戏诊断与修复顶层页（只读体检 + 定点修复） ====================
    private TabPage BuildDiagnosticsTab()
    {
        var page = new TabPage(L10n.T("游戏诊断与修复"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(L10n.T("先诊断、再按结果点对应修复：容器 / TOC 位置 / S2E under / merged_romfs / NPDM 身份 / NSO 段头 / 版本一致性 / 语言掩码 / 可选全量 SHA-256 校验；所有修复先 dry-run 预览并另存新文件，原件保持不变。"), true), 44);
        AddStack(stack, MakeRow(L10n.T("NUP 文件:"), out txtDiagNup, L10n.T("选择要诊断的 nup 文件…"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var dlg = new OpenFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup|所有文件 (*.*)|*.*"), Title = L10n.T("选择要诊断的 NUP 文件") };
                if (dlg.ShowDialog(this) == DialogResult.OK) SetDiagNup(dlg.FileName);
            })), RowH + 4);
        txtDiagNup.TextChanged += (s, e) =>
        {
            lastDiagReport = null;
            lastTocPlan = null;
            lastSurgicalPlan = null;
            if (cmbDiagTarget != null) cmbDiagTarget.Items.Clear();
            UpdateModeUi();
        };

        // 按钮行与首页一致，用 50% / AutoSize / 50% 三列整体水平居中
        TableLayoutPanel CenteredBar(FlowLayoutPanel inner)
        {
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = Padding.Empty, Padding = Padding.Empty,
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bar.Controls.Add(inner, 1, 0);
            return bar;
        }
        FlowLayoutPanel NewBar(bool wrap) => new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = wrap, Margin = Padding.Empty,
        };

        // 全量 SHA-256 校验与「开始诊断 / 取消诊断」同一排：复选框居左、按钮居右，默认不勾选
        var diagRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        diagRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diagRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diagRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        diagRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        chkDiagFullSha = new CheckBox
        {
            Text = L10n.T("全量 SHA-256 校验（逐文件核对实际数据与记录摘要；大包需数分钟，默认不勾选）"),
            AutoSize = true, Checked = false, Margin = new Padding(0, 0, 14, 0),
        };
        var diagBar = NewBar(false);
        btnDiagRun = MakeButton(L10n.T("开始诊断"), 130, (s, e) => RunDiagnostics());
        btnDiagRun.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnDiagCancel = MakeButton(L10n.T("取消诊断"), 96, (s, e) => diagCts?.Cancel());
        diagBar.Controls.Add(btnDiagRun);
        diagBar.Controls.Add(btnDiagCancel);
        diagRow.Controls.Add(chkDiagFullSha, 0, 0);
        diagRow.Controls.Add(new Panel { Margin = Padding.Empty }, 1, 0);
        diagRow.Controls.Add(diagBar, 2, 0);
        AddStack(stack, diagRow, RowH + 8);

        // 修复操作行一排 5 个按钮、不换行：WrapContents=false 避免 AutoSize 列测量时被折成两行裁切
        var fixBar = NewBar(false);
        btnDiagToc = MakeButton(L10n.T("TOC 前置修复（另存新文件）"), 180, (s, e) => RunDiagTocRelocate());
        btnDiagFix = MakeButton(L10n.T("修复 S2E under 命名空间"), 170, (s, e) => FixS2eUnder());
        btnDiagFixVersion = MakeButton(L10n.T("修复 HOME 版本 0.0.0"), 155, (s, e) =>
            RunSurgicalRepair(SurgicalKind.FixVersionZero, null, null, "_verfix.nup", false));
        btnDiagFixStartup = MakeButton(L10n.T("修复启动时选用户"), 135, (s, e) =>
            RunSurgicalRepair(SurgicalKind.FixStartupUser, null, null, "_userfix.nup", false));
        btnDiagFixChinese = MakeButton(L10n.T("安全补中文语言位"), 135, (s, e) =>
            RunSurgicalRepair(SurgicalKind.AddChineseLangBits, null, null, "_langfix.nup", false));
        fixBar.Controls.Add(btnDiagToc);
        fixBar.Controls.Add(btnDiagFix);
        fixBar.Controls.Add(btnDiagFixVersion);
        fixBar.Controls.Add(btnDiagFixStartup);
        fixBar.Controls.Add(btnDiagFixChinese);
        AddStack(stack, CenteredBar(fixBar), RowH + 8);

        // NACP 补齐行：存档/缓存容量可自定义，默认 512 / 1024 MiB 高于 HOME 兜底值（Case O）
        Label SmallLabel(string text) => new Label
        { Text = text, AutoSize = true, Font = Font, Margin = new Padding(0, 0, 6, 0) };
        TextBox NumBox(int w, string val) => new TextBox
        { Text = val, Width = w, Height = RowH, Font = Font, TextAlign = HorizontalAlignment.Center,
          Margin = new Padding(0, 0, 6, 0) };
        var nacpBar = NewBar(false);
        txtDiagSaveMiB = NumBox(64, NupSurgicalFix.DefaultSaveMiB.ToString());
        txtDiagCacheMiB = NumBox(64, NupSurgicalFix.DefaultCacheMiB.ToString());
        nacpBar.Controls.Add(SmallLabel(L10n.T("NACP 补齐:  存档")));
        nacpBar.Controls.Add(txtDiagSaveMiB);
        nacpBar.Controls.Add(SmallLabel(L10n.T("MiB    ｜    缓存")));
        nacpBar.Controls.Add(txtDiagCacheMiB);
        nacpBar.Controls.Add(SmallLabel("MiB"));
        btnDiagFixNacp = MakeButton(L10n.T("完全补齐 NACP"), 145, (s, e) =>
            RunSurgicalRepair(SurgicalKind.FixNacp, null, null, "_nacpfix.nup", false));
        nacpBar.Controls.Add(btnDiagFixNacp);
        nacpTip = new ToolTip { AutoPopDelay = 15000, InitialDelay = 200, ReshowDelay = 100, ShowAlways = true };
        ApplyTips();
        txtDiagSaveMiB.TextChanged += (s, e) => UpdateModeUi();
        txtDiagCacheMiB.TextChanged += (s, e) => UpdateModeUi();
        AddStack(stack, CenteredBar(nacpBar), RowH + 8);

        // 文件替换：用坏文件列表或任意内部路径作目标，用同游戏旧版本 .nup / 本地完好文件作来源文件
        AddStack(stack, MakeLabel(L10n.T("文件替换：勾选全量 SHA-256 后可选择校验失败的文件，或手填内部路径 / #索引；来源文件可为同游戏旧版本 .nup 或本地完好文件，不能与当前诊断包相同。"), true), 22);
        var rowTarget = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        rowTarget.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        rowTarget.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rowTarget.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rowTarget.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));
        cmbDiagTarget = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown, Font = Font,
            Margin = new Padding(0, 0, 6, 0),
        };
        btnDiagReplacePreview = MakeButton(L10n.T("预览文件替换计划"), 150, (s, e) =>
            RunSurgicalRepair(SurgicalKind.ReplaceFile, cmbDiagTarget.Text, txtDiagDonor.Text.Trim(), "_pakfix.nup", true));
        rowTarget.Controls.Add(MakeLabel(L10n.T("替换目标:"), false), 0, 0);
        rowTarget.Controls.Add(cmbDiagTarget, 1, 0);
        rowTarget.Controls.Add(btnDiagReplacePreview, 2, 0);
        AddStack(stack, rowTarget, RowH + 4);

        var rowDonor = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        rowDonor.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        rowDonor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rowDonor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rowDonor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rowDonor.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));
        txtDiagDonor = new TextBox { Dock = DockStyle.Fill, Font = Font, Margin = new Padding(0, 0, 6, 0) };
        btnDiagDonorBrowse = MakeButton(L10n.T("浏览…"), 82, (s, e) =>
        {
            using var dlg = new OpenFileDialog { Filter = L10n.T("来源文件 (*.nup;*.*)|*.nup;*.*"), Title = L10n.T("选择完好来源文件（.nup 或单个文件）") };
            if (dlg.ShowDialog(this) == DialogResult.OK) txtDiagDonor.Text = dlg.FileName;
        });
        btnDiagReplaceRun = MakeButton(L10n.T("执行文件替换"), 130, (s, e) =>
            RunSurgicalRepair(SurgicalKind.ReplaceFile, cmbDiagTarget.Text, txtDiagDonor.Text.Trim(), "_pakfix.nup", false, lastSurgicalPlan));
        rowDonor.Controls.Add(MakeLabel(L10n.T("来源文件:"), false), 0, 0);
        rowDonor.Controls.Add(txtDiagDonor, 1, 0);
        rowDonor.Controls.Add(btnDiagDonorBrowse, 2, 0);
        rowDonor.Controls.Add(btnDiagReplaceRun, 3, 0);
        AddStack(stack, rowDonor, RowH + 8);
        // 输入替换目标 / 来源文件后立即刷新按钮状态，并丢弃旧计划以免执行时误用
        cmbDiagTarget.TextChanged += (s, e) => { lastSurgicalPlan = null; UpdateModeUi(); };
        cmbDiagTarget.SelectedIndexChanged += (s, e) => { lastSurgicalPlan = null; UpdateModeUi(); };
        txtDiagDonor.TextChanged += (s, e) => { lastSurgicalPlan = null; UpdateModeUi(); };

        // 诊断报告区占满剩余高度（黑底只读；FAIL 红 / WARN 橘黄，参考重组报告风格）
        var reportPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
        txtDiagReport = new RichTextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.RichTextBoxScrollBars.Vertical, WordWrap = true,
            HideSelection = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220),
        };
        diagProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        diagStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = L10n.T("就绪") };
        reportPanel.Controls.Add(txtDiagReport);
        reportPanel.Controls.Add(diagProgress);
        reportPanel.Controls.Add(diagStatus);
        int row = stack.RowStyles.Count;
        stack.RowCount = row + 1;
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.Controls.Add(reportPanel, 0, row);

        UpdateModeUi();
        return page;
    }

    private TabPage BuildHomeOrderTab()
    {
        var page = new TabPage(L10n.T("游戏文件重组"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(L10n.T("打开 NUP 后自动判断文件结构并估算重组增容（只读，不读游戏内容）。若 SeedSwap 安装时会走回退路线，建议先在 PC 上重组以省下 Switch 2 主机上的双倍空间；若 TOC 位于文件尾部，头部空间足够时可到「游戏诊断与修复」页执行轻量「TOC 前置修复」，空间不足时直接在本页重组即可将 TOC 前置到 0x80。原件始终只读。"), true), 30);
        AddStack(stack, MakeRow(L10n.T("NUP 文件:"), out txtOrderNup, L10n.T("选择要检查 / 重组的 nup 文件…"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var dlg = new OpenFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup|所有文件 (*.*)|*.*"), Title = L10n.T("选择要检查的 NUP 文件") };
                if (dlg.ShowDialog(this) == DialogResult.OK) SetOrderNup(dlg.FileName);
            })), RowH + 4);
        txtOrderNup.TextChanged += (s, e) =>
        {
            lastOrderEstimate = null;
            orderAutoOut = null;
            SuggestOrderOutput();
            UpdateModeUi();
            string p = txtOrderNup.Text?.Trim();
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) RunOrderEstimate();
            else if (txtOrderReport != null) { txtOrderReport.Clear(); SetOrderProgress(0, L10n.T("就绪：选择 NUP 后自动分析")); }
        };
        AddStack(stack, MakeRow(L10n.T("输出路径:"), out txtOrderOut, L10n.T("自动: <NUP 文件名>_reordered.nup"),
            MakeButton(L10n.T("浏览…"), 82, (s, e) =>
            {
                using var dlg = new SaveFileDialog { Filter = L10n.T("NUP 文件 (*.nup)|*.nup"), Title = L10n.T("选择重组输出路径"), FileName = Path.GetFileName(txtOrderOut.Text) };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    txtOrderOut.Text = dlg.FileName;
                    txtOrderOut.ForeColor = SystemColors.WindowText;
                    orderAutoOut = null;
                }
            })), RowH + 4);

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var actionBar = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty,
        };
        btnOrderRun = MakeButton(L10n.T("重组并复验（另存新文件）"), 190, (s, e) => RunOrderReorder());
        btnOrderRun.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnOrderCancel = MakeButton(L10n.T("取消"), 72, (s, e) => orderCts?.Cancel());
        actionBar.Controls.Add(btnOrderRun);
        actionBar.Controls.Add(btnOrderCancel);
        bar.Controls.Add(actionBar, 1, 0);
        AddStack(stack, bar, RowH + 8);

        var reportPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
        txtOrderReport = new RichTextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.RichTextBoxScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220),
            DetectUrls = false,
        };
        orderProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        orderStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = L10n.T("就绪") };
        reportPanel.Controls.Add(txtOrderReport);
        reportPanel.Controls.Add(orderProgress);
        reportPanel.Controls.Add(orderStatus);
        int row = stack.RowStyles.Count;
        stack.RowCount = row + 1;
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.Controls.Add(reportPanel, 0, row);

        UpdateModeUi();
        return page;
    }

    private static string SuggestOrderOutputPath(string src, bool tocOnly = false)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(src));
        string stem = Path.GetFileNameWithoutExtension(src);
        return Path.Combine(dir, stem + (tocOnly ? "_tochdr.nup" : "_reordered.nup"));
    }

    private void SuggestOrderOutput()
    {
        if (txtOrderOut == null) return;
        string src = txtOrderNup?.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !File.Exists(src)) return;
        string want = SuggestOrderOutputPath(src);
        bool untouched = orderAutoOut == null || txtOrderOut.ForeColor == Color.Gray ||
            string.IsNullOrWhiteSpace(txtOrderOut.Text) || txtOrderOut.Text.Contains("…") ||
            string.Equals(txtOrderOut.Text, orderAutoOut, StringComparison.OrdinalIgnoreCase);
        if (want != orderAutoOut && untouched)
        {
            txtOrderOut.Text = want;
            txtOrderOut.ForeColor = SystemColors.WindowText;
            orderAutoOut = want;
        }
    }

    private void SetOrderNup(string path)
    {
        if (txtOrderNup == null) return;
        bool same = string.Equals(txtOrderNup.Text, path, StringComparison.OrdinalIgnoreCase);
        txtOrderNup.Text = path;
        txtOrderNup.ForeColor = SystemColors.WindowText;
        txtOrderNup.SelectionStart = txtOrderNup.Text.Length;
        lastOrderEstimate = null;
        orderAutoOut = null;
        SuggestOrderOutput();
        UpdateModeUi();
        // TextChanged triggers the automatic analysis; handle the identical-path case too.
        if (same && File.Exists(path)) RunOrderEstimate();
    }

    private static readonly Color OrderNormalFg = Color.FromArgb(220, 220, 220);
    private static readonly Color OrderNormalBg = Color.FromArgb(30, 30, 30);
    private static readonly Color OrderWarnFg = Color.FromArgb(255, 184, 92);
    private static readonly Color OrderWarnBodyFg = Color.FromArgb(255, 220, 170);
    private static readonly Color OrderWarnBg = Color.FromArgb(66, 44, 18);
    private static readonly Color OrderOkFg = Color.FromArgb(110, 224, 140);
    private static readonly Color OrderOkBodyFg = Color.FromArgb(190, 240, 205);
    private static readonly Color OrderOkBg = Color.FromArgb(20, 56, 32);
    private static readonly Font OrderConclusionFont = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

    private void SetOrderStyle(Color fg, Color bg, Font font)
    {
        txtOrderReport.SelectionStart = txtOrderReport.TextLength;
        txtOrderReport.SelectionLength = 0;
        txtOrderReport.SelectionColor = fg;
        txtOrderReport.SelectionBackColor = bg;
        txtOrderReport.SelectionFont = font;
    }

    private void AppendOrder(string line)
    {
        if (txtOrderReport == null) return;
        if (txtOrderReport.InvokeRequired) { BeginInvoke(new Action<string>(AppendOrder), line); return; }
        if (string.IsNullOrEmpty(line) || line.TrimStart(' ').Length == 0)
        {
            var t = txtOrderReport.Text.Replace("\r\n", "\n");
            if (t.Length == 0 || !t.EndsWith("\n\n"))
            {
                SetOrderStyle(OrderNormalFg, OrderNormalBg, txtOrderReport.Font);
                txtOrderReport.AppendText("\r\n");
            }
        }
        else
        {
            if (line.StartsWith(L10n.T("══ 开始重组写入"), StringComparison.Ordinal) ||
                (orderInConclusion && line.StartsWith("────", StringComparison.Ordinal)))
                orderInConclusion = false;
            if (line.Contains(L10n.T("【结论】")))
            {
                orderInConclusion = true;
                // 只有「不需要文件重组」属于无需用户关注的绿色结论；其余建议处理情形一律橘色醒目显示。
                orderConclusionWarn = !line.Contains(L10n.T("不需要文件重组"));
            }
            bool head = line.Contains(L10n.T("【结论】"));
            Color fg = orderConclusionWarn ? (head ? OrderWarnFg : OrderWarnBodyFg) : (head ? OrderOkFg : OrderOkBodyFg);
            Color bg = orderInConclusion ? (orderConclusionWarn ? OrderWarnBg : OrderOkBg) : OrderNormalBg;
            SetOrderStyle(orderInConclusion ? fg : OrderNormalFg, bg, head ? OrderConclusionFont : txtOrderReport.Font);
            AppendWrapped(txtOrderReport, line + "\r\n");
            SetOrderStyle(OrderNormalFg, OrderNormalBg, txtOrderReport.Font);
        }
        txtOrderReport.SelectionStart = txtOrderReport.TextLength;
        txtOrderReport.ScrollToCaret();
    }

    private void SetOrderProgress(int pct, string msg = null, bool? warnOverride = null)
    {
        if (orderProgress == null) return;
        if (orderProgress.InvokeRequired) { BeginInvoke(new Action<int, string, bool?>(SetOrderProgress), pct, msg, warnOverride); return; }
        orderProgress.Value = Math.Max(0, Math.Min(100, pct));
        if (!string.IsNullOrEmpty(msg)) orderStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
        // 建议用户处理时橘色加粗，无需关注时绿色；由估算结果显式传入，避免依赖文案前缀漏判新增建议类型或英文界面。
        bool warn = warnOverride ?? (msg != null && (msg.StartsWith(L10n.T("建议进行游戏文件重组"), StringComparison.Ordinal) || msg.Contains(L10n.T("建议 TOC 前置"))));
        bool ok = warnOverride == false && msg != null && msg.StartsWith(L10n.T("不需要文件重组"), StringComparison.Ordinal);
        orderStatus.ForeColor = warn ? Color.FromArgb(165, 78, 0) : ok ? Color.FromArgb(0, 118, 54) : SystemColors.ControlText;
        if (orderStatusNormalFont == null) { orderStatusNormalFont = orderStatus.Font; orderStatusBoldFont = new Font(orderStatus.Font, FontStyle.Bold); }
        orderStatus.Font = warn || ok ? orderStatusBoldFont : orderStatusNormalFont;
    }

    private void RunOrderEstimate()
    {
        string path = txtOrderNup?.Text?.Trim();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        if (busy) return;
        busy = true;
        lastOrderEstimate = null;
        orderCts = new CancellationTokenSource();
        SetBusy(true);
        txtOrderReport.Clear();
        orderInConclusion = false;
        orderConclusionWarn = false;
        SetOrderProgress(0, L10n.T("正在判断文件结构并估算增容（只读，不读游戏内容）…"));
        var token = orderCts.Token;
        Task.Run(() =>
        {
            try
            {
                var est = NupHomeOrder.Estimate(path, token);
                BeginInvoke(new Action(() =>
                {
                    lastOrderEstimate = est;
                    foreach (var l in est.Lines) AppendOrder(l);
                    SetOrderProgress(100, est.AdviceShort + (est.NeedsReorder || est.NeedTocStandardize
                        ? L10n.T("：预计增量 ") + est.Delta.ToString("+#,##0;-#,##0;0") + " B"
                        : est.CanRelocateToc ? "" : L10n.T("，SeedSwap 可直接安装")),
                        est.NeedsReorder || est.NeedTocStandardize);
                    SuggestOrderOutput();
                    UpdateModeUi();
                }));
            }
            catch (OperationCanceledException)
            {
                BeginInvoke(new Action(() => { AppendOrder(L10n.T("已取消")); SetOrderProgress(0, L10n.T("已取消")); }));
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(() => { AppendOrder(L10n.T("分析失败: ") + ex.Message); SetOrderProgress(0, L10n.T("分析失败")); }));
            }
            finally { BeginInvoke(new Action(() => { busy = false; orderCts = null; SetBusy(false); UpdateModeUi(); })); }
        }, token);
    }

    private void RunOrderReorder()
    {
        string src = txtOrderNup?.Text?.Trim();
        string dst = txtOrderOut?.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !File.Exists(src))
        { MessageBox.Show(this, L10n.T("请先选择有效的 NUP 文件"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (string.IsNullOrEmpty(dst))
        { MessageBox.Show(this, L10n.T("请指定输出路径"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this, L10n.T("输出路径不能与源文件相同；重组只输出新文件，原件保持不变。"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (busy) return;
        var est = lastOrderEstimate;
        if (est == null || est.SourcePath != Path.GetFullPath(src))
        {
            MessageBox.Show(this, L10n.T("请等待自动分析完成后再重组。"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!est.NeedsReorder && !est.NeedTocStandardize)
        { MessageBox.Show(this, L10n.T("不需要文件重组：SeedSwap 安装该游戏时不会走回退路线，TOC 也在标准位置。"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (!est.Monotonic)
        { MessageBox.Show(this, L10n.T("重组后结构预检未通过，拒绝写入。"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (File.Exists(dst))
        { MessageBox.Show(this, L10n.T("输出文件已存在，请先换一个路径（不会覆盖已有文件）。"), L10n.T("游戏文件重组"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        string msg = L10n.T("即将重组并另存为新文件：\r\n{0}\r\n\r\n", (dst)) +
            L10n.T("当前: {0} GB → 预计: {1} GB（增量 {2} B）\r\n", L10n.Fmt((est.SourceSize / 1e9), "F2"), L10n.Fmt((est.EstimatedNewSize / 1e9), "F2"), L10n.Fmt((est.Delta), "+#,##0;-#,##0;0")) +
            L10n.T("跨 title 共享展开: {0} 个 extent\r\n", L10n.Fmt((est.SharedDiffExtents), "N0")) +
            (est.NeedTocStandardize && !est.NeedsReorder
                ? L10n.T("本次重组将把非标准位置 TOC 前置到 0x80，消除 MTP 流式安装失败；payload 内容不修改。\r\n")
                : "") +
            L10n.T("\r\n原件全程只读；完成后会全量复验 SHA-256 与 meta TLV。继续？");
        if (MessageBox.Show(this, msg, L10n.T("确认游戏文件重组"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        busy = true;
        orderCts = new CancellationTokenSource();
        SetBusy(true);
        txtOrderReport.Clear();
        orderInConclusion = false;
        orderConclusionWarn = false;
        foreach (var l in est.Lines) AppendOrder(l);
        AppendOrder(L10n.T("══ 开始重组写入 ══"));
        SetOrderProgress(0, L10n.T("写入新文件…"));
        var token = orderCts.Token;
        Task.Run(() =>
        {
            try
            {
                var done = NupHomeOrder.Reorder(src, dst,
                    new Progress<string>(m => AppendOrder("  " + m)),
                    new Progress<int>(p => SetOrderProgress(p)), token);
                BeginInvoke(new Action(() =>
                {
                    AppendOrder(L10n.T("OK — 已完成并复验通过：") + dst);
                    SetOrderProgress(100, L10n.T("完成：") + dst);
                }));
            }
            catch (OperationCanceledException)
            {
                BeginInvoke(new Action(() => { AppendOrder(L10n.T("已取消，临时文件已清理")); SetOrderProgress(0, L10n.T("已取消")); }));
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(() => { AppendOrder(L10n.T("重组失败: ") + ex.Message); SetOrderProgress(0, L10n.T("重组失败")); }));
            }
            finally { BeginInvoke(new Action(() => { busy = false; orderCts = null; SetBusy(false); UpdateModeUi(); })); }
        }, token);
    }

    private void SetDiagNup(string path)
    {
        if (txtDiagNup == null) return;
        txtDiagNup.Text = path;
        txtDiagNup.ForeColor = SystemColors.WindowText;
        txtDiagNup.SelectionStart = txtDiagNup.Text.Length;
        lastDiagReport = null;
        lastTocPlan = null;
        UpdateModeUi();
    }

    private static readonly Color DiagFailFg = Color.FromArgb(255, 105, 105);
    private static readonly Color DiagFailBodyFg = Color.FromArgb(255, 195, 195);
    private static readonly Color DiagFailBg = Color.FromArgb(64, 24, 24);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    private static readonly Font DiagConclusionFont = new Font("Consolas", 9, FontStyle.Bold);

    private void SetDiagLineStyle(Color fg, Color bg, Font font = null)
    {
        txtDiagReport.SelectionStart = txtDiagReport.TextLength;
        txtDiagReport.SelectionLength = 0;
        txtDiagReport.SelectionColor = fg;
        txtDiagReport.SelectionBackColor = bg;
        txtDiagReport.SelectionFont = font ?? txtDiagReport.Font;
        txtDiagReport.SelectionIndent = 0;
        txtDiagReport.SelectionHangingIndent = 0;
    }

    // 诊断报告按行着色：FAIL 红 / WARN 橘黄（与文件重组报告同一色系），详情行继承所属级别；
    // 「── 结论 ──」段主行按健康度三分并加粗醒目：无故障绿、非故障警告橘、影响运行的错误红。
    // WM_SETREDRAW 抑制逐行选区重绘，避免 RichTextBox 蓝条晃动，写完不留选区、光标停在末尾。
    private void AppendDiagColored(string text)
    {
        if (txtDiagReport == null) return;
        if (txtDiagReport.InvokeRequired) { BeginInvoke(new Action<string>(AppendDiagColored), text); return; }
        if (string.IsNullOrEmpty(text)) return;
        var parts = text.Replace("\r\n", "\n").Split('\n');
        int level = 0; // 0=普通 1=WARN 2=FAIL
        bool inConclusion = false;
        int conclusionTone = 0; // 0=未定 1=绿(OK) 2=橘(仅非故障提示) 3=红(有故障)
        bool wroteAny = txtDiagReport.TextLength > 0, prevBlank = false;
        SendMessage(txtDiagReport.Handle, 0x000B, 0, 0); // WM_SETREDRAW off
        try
        {
            for (int i = 0; i < parts.Length; i++)
            {
                string raw = parts[i];
                string line = raw.TrimStart(' ');
                if (line.Length == 0)
                {
                    if (i < parts.Length - 1 && !prevBlank && wroteAny)
                    {
                        SetDiagLineStyle(OrderNormalFg, OrderNormalBg);
                        txtDiagReport.AppendText("\r\n");
                        prevBlank = true;
                    }
                    continue;
                }
                if (line.StartsWith("══", StringComparison.Ordinal))
                {
                    inConclusion = false; conclusionTone = 0; level = 0;
                }
                else if (line.StartsWith(L10n.T("── 结论"), StringComparison.Ordinal))
                {
                    inConclusion = true; conclusionTone = 0; level = 0;
                }
                else if (line.StartsWith("──", StringComparison.Ordinal))
                {
                    inConclusion = false; conclusionTone = 0; level = 0;
                }
                else if (line.Contains("[✗ FAIL]") || line.StartsWith(L10n.T("错误:"), StringComparison.Ordinal) ||
                    line.StartsWith(L10n.T("修复失败:"), StringComparison.Ordinal) || line.StartsWith(L10n.T("定点修复失败:"), StringComparison.Ordinal))
                    level = 2;
                else if (line.Contains("[! WARN]")) level = 1;
                else if (line.Contains("[✓ PASS]") || line.Contains("[· INFO]")) level = 0;

                bool isConclusionHead = inConclusion &&
                    (line.Contains("[✓ PASS]") || line.Contains("[· INFO]") || line.Contains("[! WARN]") || line.Contains("[✗ FAIL]"));
                if (isConclusionHead && conclusionTone == 0)
                {
                    if (line.Contains("[✓ PASS]")) conclusionTone = 1;
                    else if (line.Contains("[· INFO]")) conclusionTone = 2;
                    else conclusionTone = 3;
                }

                Color fg = OrderNormalFg, bg = OrderNormalBg;
                Font font = txtDiagReport.Font;
                if (level == 2) { fg = raw.StartsWith("  ") ? DiagFailFg : DiagFailBodyFg; bg = DiagFailBg; }
                else if (level == 1) { fg = raw.StartsWith("  ") ? OrderWarnFg : OrderWarnBodyFg; bg = OrderWarnBg; }
                if (inConclusion && conclusionTone > 0)
                {
                    if (conclusionTone == 1) { fg = isConclusionHead ? OrderOkFg : OrderOkBodyFg; bg = OrderOkBg; }
                    else if (conclusionTone == 2) { fg = isConclusionHead ? OrderWarnFg : OrderWarnBodyFg; bg = OrderWarnBg; }
                    else { fg = isConclusionHead ? DiagFailFg : DiagFailBodyFg; bg = DiagFailBg; }
                    if (isConclusionHead) font = DiagConclusionFont;
                }
                // 结论中的「本页有可用修复」提示行用橘色醒目显示，且不改变后续行的继承级别
                if (line.StartsWith("▶", StringComparison.Ordinal)) { fg = OrderWarnFg; bg = OrderWarnBg; font = txtDiagReport.Font; }
                SetDiagLineStyle(fg, bg, font);
                txtDiagReport.AppendText(line + "\r\n");
                wroteAny = true;
                prevBlank = false;
            }
            SetDiagLineStyle(OrderNormalFg, OrderNormalBg);
            txtDiagReport.SelectionStart = txtDiagReport.TextLength;
            txtDiagReport.SelectionLength = 0;
        }
        finally
        {
            SendMessage(txtDiagReport.Handle, 0x000B, 1, 0); // WM_SETREDRAW on
            txtDiagReport.Invalidate();
        }
        txtDiagReport.ScrollToCaret();
    }

    private void AppendDiag(string line)
    {
        if (txtDiagReport.InvokeRequired) { BeginInvoke(new Action<string>(AppendDiag), line); return; }
        AppendDiagColored(line + "\r\n");
    }

    private void SetDiagProgress(int pct, string msg = null)
    {
        if (diagProgress.InvokeRequired) { BeginInvoke(new Action<int, string>(SetDiagProgress), pct, msg); return; }
        diagProgress.Value = Math.Max(0, Math.Min(100, pct));
        if (!string.IsNullOrEmpty(msg)) diagStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
    }

    private void RunDiagnostics()
    {
        string path = txtDiagNup?.Text?.Trim();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        { MessageBox.Show(this, L10n.T("请先选择有效的 NUP 文件"), L10n.T("游戏诊断与修复"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (busy) return;
        busy = true;
        lastDiagReport = null;
        lastTocPlan = null;
        lastSurgicalPlan = null;
        if (cmbDiagTarget != null) cmbDiagTarget.Items.Clear();
        diagCts = new CancellationTokenSource();
        bool fullSha = chkDiagFullSha != null && chkDiagFullSha.Checked;
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, fullSha ? L10n.T("诊断中（全量 SHA-256 校验）…") : L10n.T("诊断中…"));
        Task.Run(() =>
        {
            try
            {
                var report = NupDiagnostics.Run(path,
                    new Progress<string>(m => AppendDiag("  " + m)),
                    new Progress<int>(p => SetDiagProgress(p)),
                    diagCts.Token, fullSha);
                TocRelocatePlan tocPlan = null;
                try { tocPlan = NupTocRelocate.Inspect(path); } catch { /* 诊断本身已给出结论，TOC 预检失败不影响报告 */ }
                BeginInvoke(new Action(() =>
                {
                    lastDiagReport = report;
                    lastTocPlan = tocPlan;
                    lastSurgicalPlan = null;
                    if (cmbDiagTarget != null)
                    {
                        cmbDiagTarget.Items.Clear();
                        if (report.BadFileIndices.Count > 0)
                            foreach (int idx in report.BadFileIndices)
                                cmbDiagTarget.Items.Add("#" + idx + " " +
                                    (idx < report.FileNames.Count ? report.FileNames[idx] : L10n.T("(未知)")));
                        else
                            foreach (int idx in Enumerable.Range(0, Math.Min(300, report.FileNames.Count)))
                                cmbDiagTarget.Items.Add("#" + idx + " " + report.FileNames[idx]);
                        if (cmbDiagTarget.Items.Count > 0 && report.BadFileIndices.Count > 0)
                            cmbDiagTarget.SelectedIndex = 0;
                    }
                    txtDiagReport.Clear();
                    // 按行着色输出（FAIL 红 / WARN 橘黄），完成后光标停在报告末尾并滚到底部结论段
                    AppendDiagColored(string.Join("\r\n", report.Lines) + "\r\n");
                    diagStatus.Text = L10n.T("诊断完成：{0} 项 FAIL / {1} 项 WARN", (report.FailCount), (report.WarnCount)) +
                        (report.CanFixS2eUnder ? L10n.T("（可修复 S2E under 命名空间）") : "") +
                        (tocPlan != null && tocPlan.CanRelocate ? L10n.T("（可 TOC 前置修复）") : "") +
                        (report.NeedNacpFix ? L10n.T("（可完全补齐 NACP）") : "") +
                        (report.BadFileIndices.Count > 0 ? L10n.T("（{0} 个文件摘要异常，可用文件替换修复）", (report.BadFileIndices.Count)) : "");
                    SetDiagProgress(100);
                    UpdateModeUi();
                }));
            }
            catch (OperationCanceledException) { AppendDiag(L10n.T("已取消诊断")); }
            catch (Exception ex) { AppendDiag(L10n.T("错误: ") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (diagStatus.Text == L10n.T("诊断中…")) diagStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }

    private void FixS2eUnder()
    {
        var rep = lastDiagReport;
        if (rep == null || !rep.CanFixS2eUnder || busy) return;
        string src = rep.Path;
        string dst = Path.Combine(Path.GetDirectoryName(src),
            Path.GetFileNameWithoutExtension(src) + "_s2efix.nup");
        if (File.Exists(dst))
        {
            MessageBox.Show(this, L10n.T("默认修复输出已存在，请移走旧文件后再试：\n") + dst,
                L10n.T("游戏诊断与修复"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string msg =
            L10n.T("将 pkg{0} 的 Title ID 从 0x{1} 改为 0x{2}，\n", (rep.S2eUnderFixPkg), L10n.Fmt((rep.S2eUnderCurrentId), "X16"), L10n.Fmt((rep.S2eUnderExpectedId), "X16")) +
            L10n.T("输出新文件：\n{0}\n\n", (dst)) +
            L10n.T("原件保持不变；只重写 superblock / TOC（重算 UUID 与 TOC SHA），游戏数据不修改。确定继续吗？");
        if (MessageBox.Show(this, msg, L10n.T("修复 S2E under 命名空间"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        busy = true;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, L10n.T("修复中…"));
        string fixedPath = null;
        Task.Run(() =>
        {
            try
            {
                var res = NupDiagnostics.FixS2eUnderNamespace(src, dst, rep.S2eUnderFixPkg,
                    new Progress<string>(m => AppendDiag("  " + m)), diagCts.Token);
                fixedPath = res.NewPath;
                foreach (var line in res.Lines) AppendDiag(line);
            }
            catch (OperationCanceledException) { AppendDiag(L10n.T("已取消修复")); }
            catch (Exception ex) { AppendDiag(L10n.T("修复失败: ") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (fixedPath != null)
                    {
                        SetDiagNup(fixedPath);
                        RunDiagnostics(); // 自动复验修复后的新文件
                    }
                    else diagStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private static string SuggestDiagFixOutput(string src, string suffix)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(src));
        string stem = Path.GetFileNameWithoutExtension(src);
        return Path.Combine(dir, stem + suffix);
    }

    // 所有定点修复统一走「只读 dry-run 计划 → 确认 → .partial 原子提交 → 全量复验」。
    // Behind a Background Task so hashing a 13 GB donor never freezes the UI.
    private void RunSurgicalRepair(SurgicalKind kind, string target, string donor, string suffix,
        bool previewOnly, SurgicalPlan reusePlan = null)
    {
        if (busy) return;
        var rep = lastDiagReport;
        if (rep == null || !SamePath(rep.Path, txtDiagNup.Text))
        { MessageBox.Show(this, L10n.T("请先完成诊断，再按结果点修复按钮"), L10n.T("游戏诊断与修复"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string src = rep.Path;
        string dst = SuggestDiagFixOutput(src, suffix);
        int saveMiB = 0, cacheMiB = 0;
        if (kind == SurgicalKind.FixNacp &&
            (!int.TryParse(txtDiagSaveMiB?.Text.Trim(), out saveMiB) ||
             !int.TryParse(txtDiagCacheMiB?.Text.Trim(), out cacheMiB) ||
             saveMiB < 1 || saveMiB > 8192 || cacheMiB < 1 || cacheMiB > 8192))
        {
            MessageBox.Show(this, L10n.T("存档与缓存大小须为 1..8192 之间的 MiB 整数"), L10n.T("游戏诊断与修复"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var plan = reusePlan != null && reusePlan.Kind == kind ? reusePlan : null;
        if (plan != null && plan.CanExecute)
        {
            foreach (var line in plan.DryRunLines) AppendDiag(line);
        }
        else
        {
            busy = true;
            diagCts = new CancellationTokenSource();
            SetBusy(true);
            txtDiagReport.Clear();
            SetDiagProgress(0, L10n.T("生成修复计划（只读 dry-run）…"));
            AppendDiag(L10n.T("══ 生成修复计划（只读，dry-run）══"));
            var token = diagCts.Token;
            Task.Run(() =>
            {
                SurgicalPlan p = null;
                string err = null;
                try
                {
                    p = kind switch
                    {
                        SurgicalKind.FixVersionZero => NupSurgicalFix.PlanFixVersionZero(src, dst,
                            rep.CanFixS2eUnder ? rep.S2eUnderFixPkg : -1),
                        SurgicalKind.FixStartupUser => NupSurgicalFix.PlanFixNacpFlags(src, dst, SurgicalKind.FixStartupUser),
                        SurgicalKind.AddChineseLangBits => NupSurgicalFix.PlanFixNacpFlags(src, dst, SurgicalKind.AddChineseLangBits),
                        SurgicalKind.ReplaceFile => NupSurgicalFix.PlanReplaceFile(src, target, donor, dst),
                        SurgicalKind.FixNacp => NupSurgicalFix.PlanFixNacp(src, dst, saveMiB, cacheMiB),
                        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
                    };
                }
                catch (OperationCanceledException) { err = L10n.T("已取消生成计划"); }
                catch (Exception ex) { err = L10n.T("生成修复计划失败: ") + ex.Message; }
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (err != null)
                    {
                        AppendDiag(err);
                        diagStatus.Text = L10n.T("就绪");
                        UpdateModeUi();
                        return;
                    }
                    lastSurgicalPlan = p;
                    foreach (var line in p.DryRunLines) AppendDiag(line);
                    txtDiagReport.SelectionStart = txtDiagReport.TextLength;
                    txtDiagReport.ScrollToCaret();
                    SetDiagProgress(100);
                    UpdateModeUi();
                    if (!p.CanExecute)
                    {
                        diagStatus.Text = L10n.T("修复计划不可执行：") + p.Reason;
                        MessageBox.Show(this, L10n.T("修复计划不可执行：\n") + p.Reason, L10n.T("游戏诊断与修复"),
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (previewOnly)
                    {
                        diagStatus.Text = L10n.T("文件替换计划已生成：核对无误后点「执行文件替换」");
                        return;
                    }
                    string msg = L10n.T("将输出新文件：\n{0}\n\n原件保持不变；提交前会全量复验 SHA-256 与非替换区逐字节 0 DIFF。确定执行吗？", (dst));
                    if (MessageBox.Show(this, msg, L10n.T("确认定点修复"), MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    { diagStatus.Text = L10n.T("已取消修复"); return; }
                    ExecuteSurgical(p);
                }));
            }, token);
            return;
        }
        if (!plan.CanExecute)
        {
            MessageBox.Show(this, L10n.T("修复计划不可执行：\n") + plan.Reason, L10n.T("游戏诊断与修复"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (previewOnly)
        {
            diagStatus.Text = L10n.T("文件替换计划已生成：核对无误后点「执行文件替换」");
            return;
        }
        string confirm = L10n.T("将输出新文件：\n{0}\n\n原件保持不变；提交前会全量复验 SHA-256 与非替换区逐字节 0 DIFF。确定执行吗？", (dst));
        if (MessageBox.Show(this, confirm, L10n.T("确认定点修复"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        { diagStatus.Text = L10n.T("已取消修复"); return; }
        ExecuteSurgical(plan);
    }

    private void ExecuteSurgical(SurgicalPlan plan)
    {
        busy = true;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, L10n.T("定点修复中…"));
        foreach (var line in plan.DryRunLines) AppendDiag(line);
        AppendDiag(L10n.T("══ 开始执行定点修复 ══"));
        string fixedPath = null;
        var token = diagCts.Token;
        Task.Run(() =>
        {
            try
            {
                var result = NupSurgicalFix.Execute(plan,
                    new Progress<string>(m => AppendDiag("  " + m)),
                    new Progress<int>(p => SetDiagProgress(p)), token);
                fixedPath = result.OutputPath;
                foreach (var line in result.Lines) AppendDiag(line);
            }
            catch (OperationCanceledException) { AppendDiag(L10n.T("已取消，临时文件已清理")); }
            catch (Exception ex) { AppendDiag(L10n.T("定点修复失败: ") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (fixedPath != null) { SetDiagNup(fixedPath); RunDiagnostics(); }
                    else { diagStatus.Text = L10n.T("就绪"); UpdateModeUi(); }
                }));
            }
        }, token);
    }

    private void RunDiagTocRelocate()
    {
        var rep = lastDiagReport;
        var plan = lastTocPlan;
        if (rep == null || plan == null || !plan.CanRelocate || busy) return;
        string src = rep.Path;
        string dst = SuggestOrderOutputPath(src, true);
        if (File.Exists(dst))
        {
            MessageBox.Show(this, L10n.T("默认修复输出已存在，请移走旧文件后再试：\n") + dst,
                L10n.T("TOC 前置修复"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string msg = L10n.T("将尾部 TOC（{0} B）搬到 0x80，同步修正 sb.toc_off=128 与 sb.file_size。\n", L10n.Fmt((plan.TocSize), "N0")) +
            L10n.T("输出新文件：\n{0}\n\n", (dst)) +
            L10n.T("当前: {0} GB → 输出: {1} GB；", L10n.Fmt((plan.SourceSize / 1e9), "F2"), L10n.Fmt((plan.NewSize / 1e9), "F2")) +
            L10n.T("payload 不修改；原件保持不变；完成后全量复验 TOC SHA-256、UUID、结构与 payload SHA-256。确定继续吗？");
        if (MessageBox.Show(this, msg, L10n.T("确认 TOC 前置修复"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        busy = true;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, L10n.T("TOC 前置修复中…"));
        foreach (var line in plan.Lines) AppendDiag(line);
        AppendDiag(L10n.T("══ 开始 TOC 前置修复 ══"));
        string fixedPath = null;
        var token = diagCts.Token;
        Task.Run(() =>
        {
            try
            {
                NupTocRelocate.Relocate(src, dst,
                    new Progress<string>(m => AppendDiag("  " + m)),
                    new Progress<int>(p => SetDiagProgress(p)), token);
                fixedPath = dst;
                AppendDiag(L10n.T("OK — 已完成并复验通过：") + dst);
            }
            catch (OperationCanceledException) { AppendDiag(L10n.T("已取消，临时文件已清理")); }
            catch (Exception ex) { AppendDiag(L10n.T("TOC 前置修复失败: ") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (fixedPath != null)
                    {
                        SetDiagNup(fixedPath);
                        RunDiagnostics(); // 自动复验修复后的新文件
                    }
                    else { diagStatus.Text = L10n.T("就绪"); UpdateModeUi(); }
                }));
            }
        }, token);
    }

    // 行容器：用单列多列格式的 TableLayoutPanel，行内所有控件（标签 / 文本框 / 按钮）
    // 共用同一行高 RowH，因此按钮高度与文本框高度严格一致，不随字体或 DPI 变化而错位。
    private TableLayoutPanel MakeRow(string label, out TextBox box, string placeholder, params Button[] rightButtons)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty,
            ColumnCount = 2 + rightButtons.Length, RowCount = 1,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelW));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rightButtons.Length; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));

        var lbl = new Label { Text = label, Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = Font, Margin = Padding.Empty };
        box = new TextBox { Dock = DockStyle.Fill, Text = placeholder, ForeColor = Color.Gray,
            Font = Font, Margin = new Padding(0, 0, 6, 0) };
        var local = box;
        // 仅当内容仍是未修改过的灰色占位提示时才清空；已填入的路径/值永远不会被点击清空
        local.Enter += (s, e) =>
        {
            if (local.ForeColor == Color.Gray && local.Text == placeholder)
            { local.Text = ""; local.ForeColor = SystemColors.WindowText; }
        };
        row.Controls.Add(lbl, 0, 0);
        row.Controls.Add(box, 1, 0);
        for (int i = 0; i < rightButtons.Length; i++)
        {
            rightButtons[i].Dock = DockStyle.Fill;
            row.Controls.Add(rightButtons[i], 2 + i, 0);
        }
        return row;
    }

    private Label MakeLabel(string text, bool autoSize = false) => new Label
    { Text = text, Dock = DockStyle.Fill, AutoSize = autoSize, Font = Font,
      TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };

    private Button MakeButton(string text, int w, EventHandler click)
    {
        var b = new Button { Text = text, Size = new Size(w, RowH), Font = Font,
            AutoSize = false, MinimumSize = new Size(1, 1), Margin = new Padding(0, 0, 6, 0) };
        b.Click += click;
        return b;
    }

    // 黑底日志/报告框用普通 TextBox + WordWrap 自动折行，不插入固定宽度的硬换行；
    // 所有行统一左端对齐、不缩进，窗口任意缩放均自动重排。
    // 整块文本一次 AppendText 完成，不做逐行选区/段落属性设置，避免 RichTextBox 的
    // 选区蓝条晃动与额外重绘开销，刷新流畅度与普通文本框一致。
    private static void AppendWrapped(TextBoxBase box, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var sb = new System.Text.StringBuilder(text.Length);
        bool prevBlank = false;
        string[] parts = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < parts.Length; i++)
        {
            string line = parts[i].TrimStart(' ');
            if (line.Length == 0)
            {
                // 保留内部单个空行（合并连续空行、不把末尾换行算作空行），用于分隔结论段
                if (i < parts.Length - 1 && !prevBlank &&
                    (sb.Length > 0 || (box.TextLength > 0 && box.Text.Replace("\r\n", "\n").EndsWith("\n"))))
                {
                    sb.Append("\r\n");
                    prevBlank = true;
                }
                continue;
            }
            sb.Append(line).Append("\r\n");
            prevBlank = false;
        }
        if (sb.Length > 0) box.AppendText(sb.ToString());
    }

    private void Log(string msg)
    {
        if (txtLog.InvokeRequired) { BeginInvoke(new Action<string>(Log), msg); return; }
        AppendWrapped(txtLog, $"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
        lblStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
    }

    // 只写入黑底日志框，不同步到底部状态条（用于应用完成的 OK 详情）
    private void LogOnly(string msg)
    {
        if (txtLog.InvokeRequired) { BeginInvoke(new Action<string>(LogOnly), msg); return; }
        AppendWrapped(txtLog, $"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
    }

    private string SuggestOutputName()
    {
        if (editMode == EditMode.Folder) return SuggestPackOutputName();
        if (string.IsNullOrWhiteSpace(txtNup.Text) || !File.Exists(txtNup.Text)) return "output_edited.nup";
        string dir = Path.GetDirectoryName(txtNup.Text)!;
        string stem = Path.GetFileNameWithoutExtension(txtNup.Text);
        return Path.Combine(dir, stem + "_edited.nup");
    }

    private void SetOutputPath(string path, bool isAuto)
    {
        settingOutputText = true;
        try
        {
            txtOutput.Text = path;
            bool placeholder = string.IsNullOrWhiteSpace(path) || path.Contains("…");
            txtOutput.ForeColor = placeholder ? Color.Gray : SystemColors.WindowText;
            autoOutputPath = isAuto && !placeholder ? path : null;
        }
        finally { settingOutputText = false; }
    }

    // 切换「修改方式」时清空已加载源与各编辑页，避免跨模式误用旧基线
    private void SwitchEditMode(EditMode mode)
    {
        if (busy || editMode == mode) return;
        editMode = mode;
        ClearLoaded();
        UpdateModeUi();
        Log(mode == EditMode.Nup
            ? L10n.T("已切换为「NUP 文件」方式：请选择 .nup 文件，修改后点「应用（修改游戏信息）」")
            : L10n.T("已切换为「游戏文件夹」方式：请选择已解包的游戏文件夹，修改后点「压制（文件夹 → NUP）」"));
    }

    private void SetPlaceholder(TextBox box, string text)
    {
        if (box == null) return;
        box.Text = text;
        box.ForeColor = Color.Gray;
    }

    private void ClearLoaded()
    {
        sourceKind = SourceKind.None;
        currentInfo = null; currentStructure = null; currentResolved = null;
        currentFolder = null; folderSpecs = null;
        processedIcon = null;
        baselineLangMask = 0; baselineName = baselinePublisher = baselineVersion = "";
        baselineTitleId = baselinePkgVersion = 0; baselineKind = baselineFlags = 0;
        langLoaded = fieldsLoaded = containerLoaded = false;

        SetPlaceholder(txtNup, L10n.T("选择 nup 文件…"));
        SetPlaceholder(txtArcFolder, L10n.T("选择已解包的游戏文件夹…"));
        SetPlaceholder(txtName, L10n.T("输入 HOME 显示的游戏名（填进 16 个语言槽）"));
        SetPlaceholder(txtPublisher, L10n.T("（可留空，保留原值）"));
        SetPlaceholder(txtVersion, L10n.T("如 1.0.12（可留空，保留原值）"));
        SetPlaceholder(txtIcon, L10n.T("选择图片…"));
        SetPlaceholder(txtTitleId, L10n.T("0x…（16 位十六进制，留空不改）"));
        SetPlaceholder(txtPkgVersion, L10n.T("0x…（如 0x1000C = 1.0.12）"));
        SetPlaceholder(txtKind, L10n.T("0=base 2=add-on（留空不改）"));
        SetPlaceholder(txtFlags, L10n.T("0x…（8 位十六进制，留空不改）"));
        if (picIcon != null) { picIcon.Image?.Dispose(); picIcon.Image = null; }
        SetIconTip(L10n.T("未选择图标 / 打开 NUP 或游戏文件夹后自动显示包内图标"));
        if (dgvLangs != null)
            for (int i = 0; i < 16; i++)
                for (int c = 1; c < 6; c++) dgvLangs.Rows[i].Cells[c].Value = c == 1 ? (object)false : "";
        if (dgvFields != null)
            for (int i = 0; i < NupCore.NacpFields.Length; i++)
            { dgvFields.Rows[i].Cells[2].Value = ""; dgvFields.Rows[i].Cells[3].Value = ""; }
        if (cmbTargetPkg != null) { cmbTargetPkg.Items.Clear(); cmbTargetPkg.Text = ""; }
        autoOutputPath = null; savedOutputText = null;
        SetOutputPath("", true);
    }

    // 仅 NUP 方式显示「备份原文件」；取消勾选时禁用输出路径，改为直接原地修改源文件
    private void SetBackupMode(bool backup)
    {
        SyncOutputForMode();
    }

    // 输出路径在两种模式间共用：文件夹方式始终可设输出 NUP，不受「备份原文件」复选框影响
    private void SyncOutputForMode()
    {
        if (txtOutput == null || btnOutputBrowse == null || chkBackup == null) return;
        bool folderMode = editMode == EditMode.Folder;
        bool backup = !folderMode && chkBackup.Checked;
        bool wantPlaceholder = !folderMode && !backup;
        if (wantPlaceholder != outputPlaceholderMode)
        {
            settingOutputText = true;
            try
            {
                if (wantPlaceholder)
                {
                    savedOutputText = txtOutput.Text;
                    txtOutput.Text = L10n.T("（不备份：直接修改原文件）");
                    txtOutput.ForeColor = Color.Gray;
                }
                else
                {
                    string text = savedOutputText;
                    if (string.IsNullOrWhiteSpace(text) || text.Contains("…") || text.Contains(L10n.T("不备份")) || text.Contains(L10n.T("自动或手动")))
                        text = folderMode ? SuggestPackOutputName() : (autoOutputPath ?? SuggestOutputName());
                    txtOutput.Text = text;
                    bool placeholder = string.IsNullOrWhiteSpace(text) || text.Contains("…");
                    txtOutput.ForeColor = placeholder ? Color.Gray : SystemColors.WindowText;
                }
            }
            finally { settingOutputText = false; }
            outputPlaceholderMode = wantPlaceholder;
        }
        txtOutput.Enabled = !wantPlaceholder;
        btnOutputBrowse.Enabled = txtOutput.Enabled;
    }

    private void UpdateModeUi()
    {
        bool folderMode = editMode == EditMode.Folder;
        bool nup = !folderMode && sourceKind == SourceKind.Nup;
        bool folder = folderMode && sourceKind == SourceKind.Folder;

        // 按「修改方式」切换首页专属布局：隐藏的控件连同 TableLayoutPanel 行高一起收起
        rowNupSource.Visible = !folderMode;
        rowFolderSource.Visible = folderMode;
        packOpts.Visible = folderMode;
        rowPackOpts.Height = folderMode ? 26 : 0;
        packOpts.Margin = folderMode ? new Padding(0, 0, 0, 4) : Padding.Empty;
        chkBackup.Visible = !folderMode;
        rowBackup.Height = folderMode ? 0 : 22;
        chkBackup.Margin = folderMode ? Padding.Empty : new Padding(0, 0, 0, 4);
        btnApply.Visible = !folderMode;
        btnApplyCancel.Visible = !folderMode;
        btnPack.Visible = folderMode;
        btnPackCancel.Visible = folderMode;
        if (lblOutputHint != null)
            lblOutputHint.Text = folderMode
                ? L10n.T("输出 NUP 文件（压制目标，源文件夹只读）:")
                : L10n.T("输出 NUP 文件（勾选「备份原文件」时生效）:");
        if (rbModeNup != null && rbModeNup.Checked != !folderMode) rbModeNup.Checked = !folderMode;
        if (rbModeFolder != null && rbModeFolder.Checked != folderMode) rbModeFolder.Checked = folderMode;
        if (rbModeNup != null) rbModeNup.Enabled = !busy;
        if (rbModeFolder != null) rbModeFolder.Enabled = !busy;

        if (btnApply != null) btnApply.Enabled = !busy && nup;
        if (btnApplyCancel != null) btnApplyCancel.Enabled = busy && !folderMode && applyCts != null;
        if (btnPack != null) btnPack.Enabled = !busy && folder;
        if (btnLookup != null) btnLookup.Enabled = !busy && (nup || folder);
        if (btnArcExtract != null) btnArcExtract.Enabled = !busy;
        if (btnPackCancel != null) btnPackCancel.Enabled = busy && folder && packCts != null;
        if (chkBackup != null) chkBackup.Enabled = !busy && !folderMode;
        if (cmbPackLevel != null) cmbPackLevel.Enabled = !busy;
        if (chkPackLargeRaw != null) chkPackLargeRaw.Enabled = !busy;
        if (chkPackVerify != null) chkPackVerify.Enabled = !busy;
        if (btnDiagRun != null) btnDiagRun.Enabled = !busy &&
            !string.IsNullOrWhiteSpace(txtDiagNup.Text) && File.Exists(txtDiagNup.Text);
        if (btnDiagFix != null) btnDiagFix.Enabled = !busy && lastDiagReport != null && lastDiagReport.CanFixS2eUnder;
        if (btnDiagToc != null) btnDiagToc.Enabled = !busy && lastDiagReport != null &&
            lastTocPlan != null && lastTocPlan.CanRelocate &&
            lastTocPlan.SourcePath == Path.GetFullPath(lastDiagReport.Path);
        if (btnDiagCancel != null) btnDiagCancel.Enabled = busy && diagCts != null;
        if (chkDiagFullSha != null) chkDiagFullSha.Enabled = !busy;
        bool diagReady = !busy && lastDiagReport != null && !string.IsNullOrWhiteSpace(txtDiagNup.Text) &&
            SamePath(lastDiagReport.Path, txtDiagNup.Text);
        if (btnDiagFixVersion != null) btnDiagFixVersion.Enabled = diagReady && lastDiagReport.VersionZeroPkgs.Count > 0 &&
            NupSurgicalFix.IsDisplayVersion(lastDiagReport.SuggestedDisplayVersion);
        if (btnDiagFixStartup != null) btnDiagFixStartup.Enabled = diagReady && lastDiagReport.NeedStartupUserFix;
        if (btnDiagFixChinese != null) btnDiagFixChinese.Enabled = diagReady && lastDiagReport.NeedChineseLangBits;
        if (btnDiagFixNacp != null)
        {
            int sm, cm;
            bool numbers = int.TryParse(txtDiagSaveMiB?.Text.Trim(), out sm) && sm >= 1 && sm <= 8192 &&
                           int.TryParse(txtDiagCacheMiB?.Text.Trim(), out cm) && cm >= 1 && cm <= 8192;
            btnDiagFixNacp.Enabled = diagReady && lastDiagReport.NeedNacpFix && numbers;
        }
        bool replaceInputsReady = diagReady &&
            !string.IsNullOrWhiteSpace(cmbDiagTarget?.Text) && !string.IsNullOrWhiteSpace(txtDiagDonor?.Text) &&
            !SamePath(txtDiagDonor.Text, lastDiagReport.Path);
        if (btnDiagReplacePreview != null) btnDiagReplacePreview.Enabled = replaceInputsReady;
        // 选好替换目标与来源文件后两个按钮同时可用；执行时若无现成计划会自动先生成 dry-run 计划并弹窗确认
        if (btnDiagReplaceRun != null) btnDiagReplaceRun.Enabled = replaceInputsReady;
        bool orderPathOk = txtOrderNup != null && !string.IsNullOrWhiteSpace(txtOrderNup.Text) && File.Exists(txtOrderNup.Text);
        bool orderOutOk = orderPathOk && !string.Equals(Path.GetFullPath(txtOrderNup.Text),
            string.IsNullOrWhiteSpace(txtOrderOut?.Text) ? "" : Path.GetFullPath(txtOrderOut.Text),
            StringComparison.OrdinalIgnoreCase);
        bool orderEstOk = orderPathOk && lastOrderEstimate != null &&
            lastOrderEstimate.SourcePath == Path.GetFullPath(txtOrderNup.Text);
        if (btnOrderRun != null) btnOrderRun.Enabled = !busy && orderOutOk && orderEstOk &&
            (lastOrderEstimate.NeedsReorder || lastOrderEstimate.NeedTocStandardize) &&
            lastOrderEstimate.Monotonic;
        if (btnOrderCancel != null) btnOrderCancel.Enabled = busy && orderCts != null;
        SyncOutputForMode();
    }

    private NupInfo RequireInfo()
    {
        if (currentInfo == null || !File.Exists(txtNup.Text)) { Log(L10n.T("请先在「基础信息」选择并读取 NUP 文件")); return null; }
        return currentInfo;
    }

    private void PopulateTargetCombo(NupCore.NupStructure st)
    {
        cmbTargetPkg.Items.Clear();
        var primary = st.Pkgs[st.PrimaryIndex];
        cmbTargetPkg.Items.Add(L10n.T("自动（pkg{0} {1}） — 推荐", (st.PrimaryIndex), (primary.Role)));
        foreach (var pm in st.Pkgs)
            cmbTargetPkg.Items.Add($"pkg{pm.Index} [{pm.Role}] title=0x{pm.Pkg.TitleId:X16} ver=0x{pm.Pkg.Version:X} meta=[{pm.TlvSummary}]");
        cmbTargetPkg.SelectedIndex = 0;
    }

    private void LoadBasicFields(NupCore.ResolvedMeta r)
    {
        processedIcon = null;
        baselineName = r.Name; baselinePublisher = r.Publisher; baselineVersion = r.DisplayVersion;
        txtName.Text = string.IsNullOrEmpty(r.Name) ? L10n.T("输入 HOME 显示的游戏名（填进 16 个语言槽）") : r.Name;
        txtName.ForeColor = string.IsNullOrEmpty(r.Name) ? Color.Gray : SystemColors.WindowText;
        txtPublisher.Text = string.IsNullOrEmpty(r.Publisher) ? L10n.T("（可留空，保留原值）") : r.Publisher;
        txtPublisher.ForeColor = string.IsNullOrEmpty(r.Publisher) ? Color.Gray : SystemColors.WindowText;
        txtVersion.Text = string.IsNullOrEmpty(r.DisplayVersion) ? L10n.T("如 1.0.12（可留空，保留原值）") : r.DisplayVersion;
        txtVersion.ForeColor = string.IsNullOrEmpty(r.DisplayVersion) ? Color.Gray : SystemColors.WindowText;

        picIcon.Image?.Dispose();
        picIcon.Image = null;
        if (r.Icon != null)
        {
            try
            {
                using var ms = new MemoryStream(r.Icon);
                picIcon.Image = new Bitmap(ms);
                SetIconTip(L10n.T("包内已有图标（{0}）：{1} KB\n默认保留原图标；选新图片可替换", (r.IconSource), L10n.Fmt((r.Icon.Length / 1024.0), "F1")));
                txtIcon.Text = L10n.T("包内已有图标（选新图片可替换）");
                txtIcon.ForeColor = Color.Gray;
            }
            catch
            {
                SetIconTip(L10n.T("包内图标（{0}）无法解码，可选新图片替换", (r.IconSource)));
                txtIcon.Text = L10n.T("选择图片…");
                txtIcon.ForeColor = Color.Gray;
            }
        }
        else
        {
            SetIconTip(L10n.T("全部 pkg 均无有效图标：可选外部图片写入 TLV 0003"));
            txtIcon.Text = L10n.T("选择图片…");
            txtIcon.ForeColor = Color.Gray;
        }
        Log(L10n.T("基础信息已载入：游戏名={0}；发行商={1}；显示版本={2}", (r.Name), (r.Publisher), (r.DisplayVersion)));
        Log(L10n.T("有效信息来源: ") + r.Summary().Replace("\n", "；"));
    }

    private void InspectSingle(string path)
    {
        try
        {
            if (!File.Exists(path)) { Log(L10n.T("文件不存在")); return; }
            Log(L10n.T("解析 {0} …", (Path.GetFileName(path))));
            var info = NupCore.Inspect(path);
            var st = NupCore.Analyze(info, path);
            var resolved = NupCore.Resolve(st);
            sourceKind = SourceKind.Nup;
            currentFolder = null; folderSpecs = null;
            currentInfo = info; currentStructure = st; currentResolved = resolved;
            Log(L10n.T("大小 {0} GB；TOC SHA {1}；大小字段 {2}；{3} 个 package", L10n.Fmt((info.Size / (1024.0*1024*1024)), "F2"), ((info.TocShaOk ? "OK" : L10n.T("失败"))), ((info.SizeOk ? "OK" : L10n.T("失败"))), (info.Pkgs.Count)));
            Log(L10n.T("结构角色: ") + st.DescribeRoles());
            foreach (var pm in st.Pkgs)
            {
                var p = pm.Pkg;
                Log($"  pkg{pm.Index} [{pm.Role}]: {p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} flags=0x{p.Flags:X2} meta=[{pm.TlvSummary}]");
                if (pm.Nacp != null) foreach (var l in NupCore.DescribeNacpLines(pm.Nacp)) Log("    " + l);
            }
            LoadBasicFields(resolved);
            LoadLangGrid(resolved);
            LoadFieldsGrid(resolved);
            LoadContainerFields(st);
            PopulateTargetCombo(st);
            if (chkBackup != null && !chkBackup.Checked)
            {
                autoOutputPath = SuggestOutputName();
                savedOutputText = autoOutputPath;
                Log(L10n.T("当前为原地修改模式（不备份原文件），输出路径不生效"));
            }
            else
            {
                bool outputPlaceholder = txtOutput.ForeColor == Color.Gray
                    || string.IsNullOrWhiteSpace(txtOutput.Text) || txtOutput.Text.Contains("…");
                if (autoOutputPath != null || outputPlaceholder)
                {
                    SetOutputPath(SuggestOutputName(), true);
                    Log(L10n.T("输出路径已自动更新: ") + txtOutput.Text);
                }
                else
                {
                    Log(L10n.T("输出路径保持手动指定: ") + txtOutput.Text);
                }
            }
            SetDiagNup(path);    // 同步到「游戏诊断与修复」顶层页，方便直接一键体检
            SetArchiveNup(path); // 同步到「解包」页，自动带出输出目录并读取 pkg 列表
            SetOrderNup(path);   // 同步到「HOME 顺序重排」顶层页
            UpdateModeUi();
            Log(L10n.T("已按完整结构加载全部编辑页（基础 / 语言 / 高级字段 / 容器）；解包页与诊断页已同步 NUP 路径"));
        }
        catch (Exception ex) { sourceKind = SourceKind.None; UpdateModeUi(); Log(L10n.T("解析失败: ") + ex.Message); }
    }

    private void LoadLangGrid(NupCore.ResolvedMeta r)
    {
        var nacp = r.Nacp;
        uint mask = nacp != null ? NupCore.U32(nacp, 0x302C) : 0;
        var titles = nacp != null ? NupCore.ReadNacpTitles(nacp) : null;
        baselineLangMask = mask;
        for (int i = 0; i < 16; i++)
        {
            dgvLangs.Rows[i].Cells[0].Value = NupCore.LangNames[i];
            dgvLangs.Rows[i].Cells[1].Value = (mask & (1u << i)) != 0;
            dgvLangs.Rows[i].Cells[2].Value = titles != null ? titles[i, 0] : "";
            dgvLangs.Rows[i].Cells[3].Value = "";
            dgvLangs.Rows[i].Cells[4].Value = titles != null ? titles[i, 1] : "";
            dgvLangs.Rows[i].Cells[5].Value = "";
        }
        langLoaded = true;
        string fmt = nacp != null && nacp[NupCore.NacpTitlesFormat] == 1
            ? (NupCore.IsPackedNacp(nacp) ? L10n.T("压缩标题表") : L10n.T("压缩标题表损坏，应用时将转为明文修复")) : L10n.T("明文标题表");
        Log(nacp != null
            ? L10n.T("已读入 16 语言槽（来源 {0}，{1}）；掩码 0x{2}", (r.NacpSource), (fmt), L10n.Fmt((mask), "X4"))
            : L10n.T("全部 pkg 均无有效 NACP，语言槽当前值留空；可从下方「按 Title ID 查询」或手动填写"));
    }

    private void SetAllLangChecks(bool on)
    {
        for (int i = 0; i < 16; i++) dgvLangs.Rows[i].Cells[1].Value = on;
        langLoaded = true;
    }

    private void AddCjkLangs()
    {
        // 只补简中/繁中/日/韩，保留原有语言勾选状态
        foreach (int i in new[] { 2, 12, 13, 14 }) dgvLangs.Rows[i].Cells[1].Value = true;
        langLoaded = true;
    }

    private void LoadFieldsGrid(NupCore.ResolvedMeta r)
    {
        var nacp = r.Nacp;
        for (int i = 0; i < NupCore.NacpFields.Length; i++)
        {
            var f = NupCore.NacpFields[i];
            dgvFields.Rows[i].Cells[2].Value = nacp != null ? NupCore.GetFieldString(nacp, f) : "";
            dgvFields.Rows[i].Cells[3].Value = ""; // 切换文件时清空上一次的新值
        }
        fieldsLoaded = true;
        Log(nacp != null ? L10n.T("已读入 {0} 个 NACP 字段的当前值（来源 {1}）", (NupCore.NacpFields.Length), (r.NacpSource))
                         : L10n.T("全部 pkg 均无有效 NACP，高级字段当前值留空"));
    }

    private void LoadContainerFields(NupCore.NupStructure st)
    {
        // 容器页默认显示 SeedSwap 语义下的 newest（安装版本与身份的来源），同时日志列出全部 pkg
        var p = st.Pkgs[st.PrimaryIndex].Pkg;
        baselineTitleId = p.TitleId; baselinePkgVersion = p.Version;
        baselineKind = p.Kind; baselineFlags = p.Flags;
        txtTitleId.Text = "0x" + p.TitleId.ToString("X16");
        txtTitleId.ForeColor = SystemColors.WindowText;
        txtPkgVersion.Text = "0x" + p.Version.ToString("X");
        txtPkgVersion.ForeColor = SystemColors.WindowText;
        txtKind.Text = p.Kind.ToString();
        txtKind.ForeColor = SystemColors.WindowText;
        txtFlags.Text = "0x" + p.Flags.ToString("X2");
        txtFlags.ForeColor = SystemColors.WindowText;
        containerLoaded = true;
        Log(L10n.T("容器字段已载入 pkg{0}（{1}）：title=0x{2} ver=0x{3} kind={4} flags=0x{5}", (st.PrimaryIndex), (st.Pkgs[st.PrimaryIndex].Role), L10n.Fmt((p.TitleId), "X16"), L10n.Fmt((p.Version), "X"), (p.Kind), L10n.Fmt((p.Flags), "X2")));
    }

    /// <summary>切换语言后刷新表格单元格等不随控件 Text 自动翻译的动态内容。</summary>
    private void RefreshDynamicL10n()
    {
        if (dgvLangs != null && dgvLangs.Rows.Count == 16)
        {
            var names = NupCore.LangNames;
            for (int i = 0; i < 16; i++) dgvLangs.Rows[i].Cells[0].Value = names[i];
        }
        if (dgvFields != null && dgvFields.Rows.Count == NupCore.NacpFields.Length)
        {
            for (int i = 0; i < NupCore.NacpFields.Length; i++)
            {
                var f = NupCore.NacpFields[i];
                dgvFields.Rows[i].Cells[4].Value = NupCore.FieldLabel(f) + " — " + NupCore.FieldNote(f);
            }
        }
        if (cmbTargetPkg != null && currentStructure != null)
        {
            int sel = cmbTargetPkg.SelectedIndex;
            PopulateTargetCombo(currentStructure);
            if (sel >= 0 && sel < cmbTargetPkg.Items.Count) cmbTargetPkg.SelectedIndex = sel;
        }
        // 英文界面优先显示英文游戏名：切换语言后按当前语言重新解析已加载的 NUP，
        // 仅当基础信息未被用户手动改动时同步刷新名称/发行商，避免覆盖未保存的编辑。
        if (currentStructure != null && currentResolved != null)
        {
            var prev = currentResolved;
            var rr = NupCore.Resolve(currentStructure);
            currentResolved = rr;
            if (txtName != null && (txtName.Text == prev.Name || txtName.ForeColor == Color.Gray))
            {
                baselineName = rr.Name;
                txtName.Text = string.IsNullOrEmpty(rr.Name) ? L10n.T("输入 HOME 显示的游戏名（填进 16 个语言槽）") : rr.Name;
                txtName.ForeColor = string.IsNullOrEmpty(rr.Name) ? Color.Gray : SystemColors.WindowText;
            }
            if (txtPublisher != null && (txtPublisher.Text == prev.Publisher || txtPublisher.ForeColor == Color.Gray))
            {
                baselinePublisher = rr.Publisher;
                txtPublisher.Text = string.IsNullOrEmpty(rr.Publisher) ? L10n.T("（可留空，保留原值）") : rr.Publisher;
                txtPublisher.ForeColor = string.IsNullOrEmpty(rr.Publisher) ? Color.Gray : SystemColors.WindowText;
            }
        }
    }

    /// <summary>设置或刷新所有悬浮提示（随语言切换同步更新）。</summary>
    private void ApplyTips()
    {
        if (nacpTip != null && txtDiagSaveMiB != null && txtDiagCacheMiB != null)
        {
            nacpTip.SetToolTip(txtDiagSaveMiB, L10n.T(
                "含义：单用户存档与日志容量及其上限（NACP 0x3080 / 0x3088 / 0x3148 / 0x3150），补齐缺失 TLV 0002 时写入。\n" +
                "取值范围：1–8192 之间的 MiB 整数。\n" +
                "建议值：512 MiB（默认；高于 HOME 兜底 256 / 128 MiB，可满足多数大型游戏；偏大会多占主机空间）。"));
            nacpTip.SetToolTip(txtDiagCacheMiB, L10n.T(
                "含义：缓存存储空间（NACP 0x3170）；缓存日志 0x3178 自动取缓存的 1/4，缓存上限 0x3180 取 2×(缓存+日志)。\n" +
                "取值范围：1–8192 之间的 MiB 整数。\n" +
                "建议值：1024 MiB（默认；高于 HOME 兜底 64 / 16 MiB，可满足多数大型游戏；偏大会多占主机空间）。"));
        }
        if (iconTip != null && picIcon != null && lastIconTipText != null)
            iconTip.SetToolTip(picIcon, L10n.T(lastIconTipText));
    }

    private void SetIconTip(string text)
    {
        lastIconTipText = text;
        if (iconTip != null && picIcon != null) iconTip.SetToolTip(picIcon, text);
    }

    private void PreviewIcon()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(txtIcon.Text) || !File.Exists(txtIcon.Text)) { Log(L10n.T("请先选择图标文件")); return; }
            var r = IconProcessor.Process(txtIcon.Text);
            processedIcon = r.Jpeg;
            using var ms = new MemoryStream(r.Jpeg);
            picIcon.Image?.Dispose();
            picIcon.Image = new Bitmap(ms);
            SetIconTip(L10n.T("新图标：原图 → 256×256 JPEG\n质量 Q{0}，{1} KB（上限 128 KB）\n应用时写入 TLV 0003", (r.Quality), L10n.Fmt((r.Bytes / 1024.0), "F1")));
            Log(L10n.T("图标预处理完成：256×256 JPEG，Q{0}，{1} 字节", (r.Quality), (r.Bytes)));
        }
        catch (Exception ex) { Log(L10n.T("图标处理失败: ") + ex.Message); }
    }

    private NupCore.WriteOptions CollectOptions()
    {
        // 基础信息框已预填当前值：仅在用户实际改动时作为覆盖项，避免把原有 16 语言名字/发行商抹平
        string name = txtName.ForeColor == Color.Gray ? "" : txtName.Text.Trim();
        string pub = txtPublisher.ForeColor == Color.Gray ? "" : txtPublisher.Text.Trim();
        string ver = txtVersion.ForeColor == Color.Gray ? "" : txtVersion.Text.Trim();
        var opt = new NupCore.WriteOptions
        {
            NewName = !string.IsNullOrEmpty(name) && name != baselineName ? name : null,
            NewPublisher = !string.IsNullOrEmpty(pub) && pub != baselinePublisher ? pub : null,
            DisplayVersion = !string.IsNullOrEmpty(ver) && ver != baselineVersion ? ver : null,
            IconJpeg = processedIcon,
            TargetPkgIndex = cmbTargetPkg != null && cmbTargetPkg.SelectedIndex > 0 ? cmbTargetPkg.SelectedIndex - 1 : -1,
        };

        if (langLoaded)
        {
            var names = new string[16];
            var pubs = new string[16];
            var existing = new string[16];
            bool anyName = false, anyPub = false;
            uint mask = 0;
            for (int i = 0; i < 16; i++)
            {
                if (dgvLangs.Rows[i].Cells[1].Value is bool b && b) mask |= 1u << i;
                existing[i] = dgvLangs.Rows[i].Cells[2].Value?.ToString() ?? "";
                string n = dgvLangs.Rows[i].Cells[3].Value?.ToString();
                string pb = dgvLangs.Rows[i].Cells[5].Value?.ToString();
                if (!string.IsNullOrEmpty(n)) { names[i] = n; anyName = true; }
                if (!string.IsNullOrEmpty(pb)) { pubs[i] = pb; anyPub = true; }
            }
            opt.ExistingLangNames = existing;
            opt.SupportedLanguages = mask;
            opt.EnforceSupportedLangNames = true;
            if (anyName) opt.LangNames = names;
            if (anyPub) opt.LangPublishers = pubs;
            if (mask != baselineLangMask)
            {
                opt.NacpOverrides = opt.NacpOverrides ?? new Dictionary<string, string>();
                opt.NacpOverrides["supported_languages"] = "0x" + mask.ToString("X8");
            }
        }

        if (fieldsLoaded)
        {
            for (int i = 0; i < NupCore.NacpFields.Length; i++)
            {
                string v = dgvFields.Rows[i].Cells[3].Value?.ToString();
                if (string.IsNullOrWhiteSpace(v)) continue;
                opt.NacpOverrides = opt.NacpOverrides ?? new Dictionary<string, string>();
                opt.NacpOverrides[NupCore.NacpFields[i].Key] = v;
            }
        }

        if (containerLoaded)
        {
            // 与基线（newest 的当前值）比较，仅当实际改动时才作为覆盖项，避免无改动也重写 TOC/UUID
            if (!string.IsNullOrWhiteSpace(txtPkgVersion.Text))
            {
                uint v = ParseHexU32(txtPkgVersion.Text, L10n.T("pkg 版本"));
                if (v != baselinePkgVersion) opt.PkgVersion = v;
            }
            if (!string.IsNullOrWhiteSpace(txtTitleId.Text))
            {
                ulong v = ParseHexU64(txtTitleId.Text, "Title ID");
                if (v != baselineTitleId) opt.PkgTitleId = v;
            }
            if (!string.IsNullOrWhiteSpace(txtKind.Text))
            {
                byte v = (byte)NupCore.ParseNum(txtKind.Text, byte.MaxValue);
                if (v != baselineKind) opt.PkgKind = v;
            }
            if (!string.IsNullOrWhiteSpace(txtFlags.Text))
            {
                byte v = (byte)ParseHexU32(txtFlags.Text, "Flags");
                if (v != baselineFlags) opt.PkgFlags = v;
            }
        }
        return opt;
    }

    // 与高级字段统一：无前缀按十进制，0x 前缀按十六进制
    private uint ParseHexU32(string s, string what) => (uint)NupCore.ParseNum(s, uint.MaxValue);
    private ulong ParseHexU64(string s, string what) => NupCore.ParseNum(s, ulong.MaxValue);

    private void ApplySingle()
    {
        if (sourceKind != SourceKind.Nup || string.IsNullOrWhiteSpace(txtNup.Text) || !File.Exists(txtNup.Text))
        { MessageBox.Show(this, L10n.T("请先选择有效的 NUP 文件"), L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        NupCore.WriteOptions opt;
        try { opt = CollectOptions(); }
        catch (Exception ex)
        { MessageBox.Show(this, L10n.T("参数错误: ") + ex.Message, L10n.T("参数错误"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var errs = NupCore.ValidateOptions(opt);
        if (errs.Count > 0)
        {
            MessageBox.Show(this, L10n.T("以下新值无效，请修正后再应用：\n\n - ") + string.Join("\n - ", errs),
                L10n.T("参数校验失败"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!HasMetaChanges(opt))
        { MessageBox.Show(this, L10n.T("没有检测到改动：请修改游戏名、发行商、版本、图标或其他字段"), L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

        string src = txtNup.Text;
        bool backup = chkBackup == null || chkBackup.Checked;
        string outPath = src;
        bool outExistedBefore = false;
        if (backup)
        {
            outPath = txtOutput.ForeColor == Color.Gray ? "" : txtOutput.Text;
            if (string.IsNullOrWhiteSpace(outPath) || outPath.Contains("…")) outPath = SuggestOutputName();
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase))
            { Log(L10n.T("输出路径不能等于源文件")); return; }
            outExistedBefore = File.Exists(outPath);
            if (outExistedBefore &&
                MessageBox.Show(L10n.T("输出文件已存在，覆盖吗？"), L10n.T("确认"), MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        }
        else
        {
            string warn =
                L10n.T("⚠ 原地修改风险提示 ⚠\n\n") +
                L10n.T("你没有勾选「备份原文件」，程序将直接修改原文件：\n  ") + src + "\n\n" +
                L10n.T("修改仅涉及 meta / TOC / superblock，游戏数据本体不改动，也不会做文件重组判断或额外耗时分析；但：\n") +
                L10n.T(" • 写入过程中若断电、蓝屏或强制退出，原文件可能损坏且无法恢复；\n") +
                L10n.T(" • 修改后无法撤销（除非你事先自行另存副本）。\n\n") +
                L10n.T("强烈建议勾选「备份原文件」输出新文件。确定仍要直接修改原文件吗？");
            if (MessageBox.Show(this, warn, L10n.T("高风险操作确认"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        }
        if (!string.IsNullOrWhiteSpace(txtIcon.Text) && File.Exists(txtIcon.Text) && processedIcon == null)
            PreviewIcon();

        // 未勾选「备份原文件」时用户本意是快速修改信息：直接原地写入，不调用 Estimate、不弹窗询问重组策略
        if (!backup)
        {
            RunApplyAsync(ct =>
            {
                Log(L10n.T("原地快速修改信息：仅更新 meta / TOC / superblock，不进行文件重组判断，游戏数据不修改"));
                var res = NupCore.WriteFile(src, outPath, -1, opt, new Progress<string>(Log),
                    new Progress<NupCore.WriteProgress>(p => SetProgress(p.Percent, p.Message)), ct);
                foreach (var line in res.SummaryLines) LogOnly(line);
                SetProgress(100);
                BeginInvoke(new Action(() => lblStatus.Text = L10n.T("就绪")));
            });
            return;
        }

        // 另存新文件时，先只读分析源 NUP 的 HOME 顺序；若会走回退，由用户选择是否采用重组策略
        void StartWrite(bool reorder)
        {
            string tmpOrder = null;
            bool reorderReady = false; // 重组已全量复验通过：后续提交异常不得删除已生成的成果
            void Cleanup()
            {
                if (reorderReady) return;
                try { if (tmpOrder != null && File.Exists(tmpOrder)) File.Delete(tmpOrder); }
                catch { /* 清理失败不掩盖原始错误 */ }
                // 取消/失败时清理本次新建但未提交的输出文件；已存在的覆盖目标保持不变
                try { if (!outExistedBefore && File.Exists(outPath)) File.Delete(outPath); }
                catch { /* 清理失败不掩盖原始错误 */ }
            }
            RunApplyAsync(ct =>
            {
                try
                {
                    Log(L10n.T("【另存策略】{0}", ((reorder ? L10n.T("减少主机安装空间占用（保存信息后按 HOME 顺序重组）") : L10n.T("默认保存（仅改信息，保持原物理布局）")))));
                    var res = NupCore.WriteFile(src, outPath, -1, opt, new Progress<string>(Log),
                        new Progress<NupCore.WriteProgress>(p => SetProgress(p.Percent, p.Message)), ct);
                    foreach (var line in res.SummaryLines) LogOnly(line);
                    if (reorder)
                    {
                        tmpOrder = outPath + ".reorder.tmp";
                        if (File.Exists(tmpOrder)) File.Delete(tmpOrder);
                        Log(L10n.T("正在按减少主机安装空间占用策略重组另存文件（源文件不修改）…"));
                        NupHomeOrder.Reorder(outPath, tmpOrder,
                            new Progress<string>(m => LogOnly("  " + m)),
                            new Progress<int>(p => SetProgress(p, L10n.T("重组另存"))), ct);
                        reorderReady = true;
                        CommitReorderOutput(outPath, tmpOrder);
                        tmpOrder = null;
                        Log(L10n.T("重组策略完成：另存文件已按 HOME 单调顺序排列，SeedSwap 可直接串流安装"));
                    }
                    SetProgress(100);
                    BeginInvoke(new Action(() => lblStatus.Text = L10n.T("就绪")));
                }
                catch (OperationCanceledException) { Cleanup(); throw; }
                catch { Cleanup(); throw; }
            });
        }

        busy = true;
        SetBusy(true);
        lblStatus.Text = L10n.T("正在分析 NUP 文件结构（只读，不读游戏内容）…");
        Task.Run(() =>
        {
            try { return NupHomeOrder.Estimate(src); }
            catch { return null; }
        }).ContinueWith(t =>
        {
            BeginInvoke(new Action(() =>
            {
                busy = false;
                SetBusy(false);
                var est = t.Result;
                bool reorder = false;
                if (est != null && est.NeedsReorder)
                {
                    LogOnly(est.Summary);
                    string msg = BuildHomeOrderPrompt(est.Delta);
                    var ans = MessageBox.Show(this, msg, L10n.T("游戏文件重组"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (ans == DialogResult.Cancel)
                    {
                        LogOnly(L10n.T("已取消另存，未写入任何文件"));
                        lblStatus.Text = L10n.T("就绪");
                        return;
                    }
                    reorder = ans == DialogResult.Yes;
                }
                else if (est != null) LogOnly(est.AdviceShort);
                StartWrite(reorder);
            }));
        });
    }

    // 按 Title ID 联网查询任天堂官方商店信息（手动触发，不自动联网）
    private void LookupTitleId()
    {
        ulong? tid = containerLoaded ? TitleIdLookup.ParseTitleId(txtTitleId.Text) : null;
        if (tid == null && currentStructure != null && currentStructure.PrimaryIndex >= 0)
            tid = currentStructure.Pkgs[currentStructure.PrimaryIndex].Pkg.TitleId;
        if (tid == null)
        {
            MessageBox.Show(this, L10n.T("无法取得 Title ID：请先在「基础信息」页打开 NUP 文件或游戏文件夹，或在「容器 / pkg 记录」页填写 16 位十六进制 Title ID。"),
                L10n.T("提示"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        lastLookupTitleId = tid.Value;
        string hex = tid.Value.ToString("X16");
        if (MessageBox.Show(this,
            L10n.T("将并行查询 Title ID {0} 的 4 个任天堂官方商店（US / GB / JP / HK）与官方商店索引，\n", (hex)) +
            L10n.T("若输入为更新补丁或 DLC 的 Title ID，官方商店未命中时会自动尝试对应游戏本体 ID。\n") +
            L10n.T("优先使用任天堂官网的名称、发行商、nsuid、语言与图标；若官方全部不可用，会再询问是否从候选接口提取。\n") +
            L10n.T("填入后仍需点「应用」（NUP 文件方式）或「压制」（游戏文件夹方式）才会写入修改结果。是否继续？"),
            L10n.T("联网查询"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        string hintName = currentResolved?.Name;
        RunAsync(() =>
        {
            SetProgress(10, L10n.T("正在并行查询 4 个任天堂官方商店…"));
            var official = TitleIdLookup.QueryOfficial(tid.Value, Log);
            if (official.OfficialOk)
            {
                SetProgress(100);
                BeginInvoke(new Action(() => ApplyOnlineMeta(official.Official)));
                return;
            }
            SetProgress(50);
            bool useCandidates = false;
            Invoke(new Action(() =>
            {
                useCandidates = MessageBox.Show(this,
                    L10n.T("4 个任天堂官方商店均未返回信息。\n是否从候选接口（任天堂商店索引 / TitleDB）提取近似信息？\n") +
                    L10n.T("若存在多个近似结果，会列出候选供你挑选名称与图标。"),
                    L10n.T("官方商店不可用"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }));
            if (!useCandidates)
            {
                BeginInvoke(new Action(() => Log(L10n.T("已跳过候选接口查询"))));
                return;
            }
            var cands = TitleIdLookup.QueryCandidates(tid.Value, hintName, Log);
            SetProgress(100);
            BeginInvoke(new Action(() => ShowCandidatePicker(cands)));
        });
    }

    private void ShowCandidatePicker(List<LookupCandidate> cands)
    {
        if (cands == null || cands.Count == 0)
        {
            Log(L10n.T("候选接口未返回任何可用信息（可手动填写游戏名并选图）"));
            MessageBox.Show(this, L10n.T("候选接口未返回任何可用信息，请手动填写游戏名并选择图标。"), L10n.T("无结果"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (cands.Count == 1)
        {
            Log(L10n.T("候选接口仅 1 条结果，直接采用：{0}", (cands[0].Display)));
            ApplyCandidate(cands[0]);
            return;
        }
        using var picker = new CandidatePickerForm(cands);
        if (picker.ShowDialog(this) != DialogResult.OK || picker.Selected == null)
        {
            Log(L10n.T("已取消候选选择"));
            return;
        }
        Log(L10n.T("已选择候选：{0}", (picker.Selected.Display)));
        ApplyCandidate(picker.Selected);
    }

    private void ApplyCandidate(LookupCandidate c)
    {
        var m = new OnlineMeta
        {
            Publisher = c.Publisher,
            NsuId = c.NsuId,
            IconJpeg = c.IconJpeg,
            IconSource = c.IconSource,
            Languages = c.Languages,
            Sources = new List<string> { c.Source },
        };
        if (!string.IsNullOrWhiteSpace(c.Title))
        {
            int slot = System.Text.RegularExpressions.Regex.IsMatch(c.Title, @"[\u3400-\u9fff]") ? 14 : 0;
            m.LangNames[slot] = c.Title;
        }
        ApplyOnlineMeta(m);
        Log(L10n.T("注意：以上信息来自候选接口，非任天堂官方商店确认，请核对后使用"));
    }

    // 候选信息选择窗口：列出每条候选的名称 / 发行商 / 来源 / nsuid，并预览对应图标
    private sealed class CandidatePickerForm : Form
    {
        private readonly List<LookupCandidate> cands;
        private readonly ListBox list;
        private readonly PictureBox pic;
        private readonly Label detail;
        public LookupCandidate Selected { get; private set; }

        public CandidatePickerForm(List<LookupCandidate> candidates)
        {
            cands = candidates;
            Text = L10n.T("选择要使用的候选信息与图标");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(680, 400);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10), Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            list = new ListBox { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 9F), IntegralHeight = false };
            foreach (var c in cands) list.Items.Add(c.Display);
            list.SelectedIndexChanged += (s, e) => ShowSelected();
            body.Controls.Add(list, 0, 0);

            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(8, 0, 0, 0) };
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
            detail = new Label { Dock = DockStyle.Fill, AutoSize = false, ForeColor = SystemColors.GrayText,
                Font = new Font("Microsoft YaHei UI", 8.5F) };
            right.Controls.Add(pic, 0, 0);
            right.Controls.Add(detail, 0, 1);
            body.Controls.Add(right, 1, 0);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 10, 6) };
            var ok = new Button { Text = L10n.T("使用所选"), Width = 100, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = L10n.T("取消"), Width = 80, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            Controls.Add(body);
            Controls.Add(buttons);
            if (cands.Count > 0) list.SelectedIndex = 0;
        }

        private void ShowSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= cands.Count) return;
            var c = cands[i];
            Selected = c;
            pic.Image?.Dispose();
            pic.Image = null;
            if (c.IconJpeg != null)
            {
                try { using var ms = new MemoryStream(c.IconJpeg); pic.Image = new Bitmap(ms); } catch { }
            }
            detail.Text = L10n.T("来源：{0}\n", (c.Source)) +
                          L10n.T("名称：{0}\n", (c.Title)) +
                          L10n.T("发行商：{0}\n", ((string.IsNullOrEmpty(c.Publisher) ? L10n.T("(空)") : c.Publisher))) +
                          L10n.T("匹配度：{0}", L10n.Fmt((c.Score), "F2")) +
                          (string.IsNullOrEmpty(c.IconSource) ? L10n.T("\n图标：无") : L10n.T("\n图标：{0}", (c.IconSource)));
        }
    }

    private void ApplyOnlineMeta(OnlineMeta m)
    {
        // 若由更新/DLC ID 回退到游戏本体查询命中，图标回退文件名也使用本体 Title ID
        ulong? metaTid = TitleIdLookup.ParseTitleId(m.TitleId);
        if (metaTid.HasValue) lastLookupTitleId = metaTid.Value;
        // 官方商店优先级：港服(HK) → 美服(US) → 欧服(GB) → 日服(JP)；仅官方全无结果时才用 TitleDB 简中名
        int[] pref = { 13, 0, 1, 2, 14 };
        int best = pref.FirstOrDefault(i => m.LangNames.ContainsKey(i), -1);
        if (best < 0 && m.LangNames.Count > 0) best = m.LangNames.Keys.Min();
        if (best >= 0)
        {
            string name = m.LangNames[best];
            txtName.Text = name;
            txtName.ForeColor = SystemColors.WindowText;
            Log(L10n.T("已填入游戏名（{0}）: {1}", (NupCore.LangNames[best].Split(' ')[0]), (name)));
        }
        if (!string.IsNullOrEmpty(m.Publisher))
        {
            txtPublisher.Text = m.Publisher;
            txtPublisher.ForeColor = SystemColors.WindowText;
            Log(L10n.T("已填入发行商: ") + m.Publisher);
        }
        if (m.LangNames.Count > 0)
        {
            foreach (var kv in m.LangNames)
            {
                dgvLangs.Rows[kv.Key].Cells[3].Value = kv.Value;
                if (!string.IsNullOrEmpty(m.Publisher)) dgvLangs.Rows[kv.Key].Cells[5].Value = m.Publisher;
            }
            langLoaded = true;
            Log(L10n.T("已填入语言页 {0} 个语言槽的官方名称", (m.LangNames.Count)));
        }
        // 官方区域商店 / 官方索引确认过的语言，自动勾选「支持」位；
        // 只置位，不清除原包已勾选的其他语言位，避免误关原本支持的语言。
        if (m.OfficialSlots.Count > 0)
        {
            var slots = m.OfficialSlots.Where(i => i >= 0 && i < 16).OrderBy(i => i).ToArray();
            foreach (int i in slots) dgvLangs.Rows[i].Cells[1].Value = true;
            langLoaded = true;
            string tags = string.Join(", ", slots.Select(i => NupCore.LangNames[i].Split(' ')[0]));
            Log(L10n.T("已自动勾选 {0} 个官方支持语言位：{1}（应用时这些语言必须有游戏名，缺名请填「新名字」或取消勾选）", (slots.Length), (tags)));
        }
        else if (m.LangNames.Count > 0)
        {
            Log(L10n.T("仅第三方数据库命中，未自动勾选「支持」位，请在语言页手动确认"));
        }
        if (m.IconJpeg != null)
        {
            processedIcon = m.IconJpeg;
            using var ms = new MemoryStream(m.IconJpeg);
            picIcon.Image?.Dispose();
            picIcon.Image = new Bitmap(ms);
            txtIcon.Text = L10n.T("联网获取：") + m.IconSource;
            txtIcon.ForeColor = SystemColors.WindowText;
            SetIconTip(L10n.T("联网获取图标（{0}）\n256×256 JPEG，{1} KB\n应用时写入 TLV 0003", (m.IconSource), L10n.Fmt((m.IconJpeg.Length / 1024.0), "F1")));
            if (chkSaveIconCopy != null && chkSaveIconCopy.Checked)
            {
                try
                {
                    // 文件名优先用官方英文名（槽 0 英文美国，其次槽 1 英文英国）；无英文名时回退 Title ID
                    string enName = m.LangNames.TryGetValue(0, out var en0) && !string.IsNullOrWhiteSpace(en0) ? en0
                                  : m.LangNames.TryGetValue(1, out var en1) && !string.IsNullOrWhiteSpace(en1) ? en1 : null;
                    string saved = SaveIconCopy(m.IconJpeg, lastLookupTitleId, null, enName);
                    Log(L10n.T("已保存图标副本: ") + saved);
                }
                catch (Exception ex) { Log(L10n.T("保存图标副本失败: ") + ex.Message); }
            }
        }
        Log(L10n.T("联网查询完成，来源: ") + (m.Sources.Count > 0 ? string.Join(" + ", m.Sources) : L10n.T("无")) +
            L10n.T("；请检查后点「应用」写入新文件"));
    }

    // 把从网络下载并预处理后的 256×256 JPEG 图标保存到程序目录的 icon 文件夹，
    // 文件名与游戏英文名一致（冒号替换为 "-"，其余非法字符若造成单词粘连则补一个空格）；
    // 无英文名时回退 Title ID，重复查询覆盖为最新图标。
    public static string SaveIconCopy(byte[] jpeg, ulong? titleId, string baseDir = null, string gameName = null)
    {
        if (jpeg == null || jpeg.Length == 0) throw new InvalidDataException(L10n.T("图标数据为空"));
        string dir = Path.Combine(baseDir ?? AppContext.BaseDirectory, "icon");
        Directory.CreateDirectory(dir);
        string stem = SafeIconFileName(gameName);
        if (string.IsNullOrEmpty(stem))
            stem = titleId.HasValue ? titleId.Value.ToString("X16") : "icon_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string path = Path.Combine(dir, stem + ".jpg");
        File.WriteAllBytes(path, jpeg);
        return path;
    }

    private static string SafeIconFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        char[] invalid = Path.GetInvalidFileNameChars();
        bool IsValid(char c) => Array.IndexOf(invalid, c) < 0 && !char.IsControl(c);
        string src = name.Trim();
        var sb = new StringBuilder();
        for (int i = 0; i < src.Length; )
        {
            // 冒号是 Windows 非法文件名字符，替换为 "-" 更贴近原名称风格：
            // "Game: Subtitle" → "Game - Subtitle"（连字符前补空格），"Game:Subtitle" → "Game-Subtitle"
            if (src[i] == ':')
            {
                bool colonLeftWord = sb.Length > 0 && !char.IsWhiteSpace(sb[sb.Length - 1]);
                bool rightSpace = i + 1 < src.Length && char.IsWhiteSpace(src[i + 1]);
                if (colonLeftWord && rightSpace) sb.Append(' ');
                sb.Append('-');
                i++;
                continue;
            }
            if (IsValid(src[i])) { sb.Append(src[i]); i++; continue; }
            // 其余连续非法字符视为一个分隔符：仅当它夹在两个非空白有效字符之间时补空格，
            // 避免 "Game/Name" 去掉 "/" 后粘连成 "GameName"；原有空格旁不重复补空格。
            int j = i;
            while (j < src.Length && !IsValid(src[j]) && src[j] != ':') j++;
            bool leftWord = sb.Length > 0 && !char.IsWhiteSpace(sb[sb.Length - 1]);
            bool rightWord = j < src.Length && !char.IsWhiteSpace(src[j]);
            if (leftWord && rightWord) sb.Append(' ');
            i = j;
        }
        // 折叠连续空白（例如 "A : B" 去掉 ":" 后），避免文件名出现多余空格
        var normalized = new StringBuilder();
        foreach (char c in sb.ToString())
        {
            if (char.IsWhiteSpace(c))
            {
                if (normalized.Length > 0 && !char.IsWhiteSpace(normalized[normalized.Length - 1]))
                    normalized.Append(' ');
            }
            else normalized.Append(c);
        }
        string s = normalized.ToString().Trim().Trim('.', ' ');
        if (s.Length > 100) s = s.Substring(0, 100).TrimEnd('.', ' ');
        return s.Length == 0 ? null : s;
    }

    private void SetProgress(int v, string msg = null)
    {
        if (progress.InvokeRequired) { BeginInvoke(new Action(() => SetProgress(v, msg))); return; }
        progress.Value = Math.Max(0, Math.Min(100, v));
        if (!string.IsNullOrEmpty(msg)) lblStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
    }

    private void SetBusy(bool on)
    {
        UpdateModeUi();
    }

    private void RunArchiveAsync(Action<CancellationToken> work)
    {
        if (busy) return;
        busy = true;
        SetBusy(true);
        arcCts = new CancellationTokenSource();
        if (btnArcCancel != null) btnArcCancel.Enabled = true;
        if (txtArcLog != null) txtArcLog.Clear();
        SetArcProgress(new ArchiveProgress { Percent = 0, Stage = L10n.T("处理中…") });
        Task.Run(() =>
        {
            try { work(arcCts.Token); }
            catch (OperationCanceledException) { LogArc(L10n.T("已取消")); }
            catch (Exception ex) { LogArc(L10n.T("错误: ") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    SetBusy(false);
                    arcCts?.Dispose();
                    arcCts = null;
                    if (btnArcCancel != null) btnArcCancel.Enabled = false;
                    if (arcStatus.Text == L10n.T("处理中…")) arcStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }

    private void RunApplyAsync(Action<CancellationToken> work)
    {
        if (busy) return;
        busy = true;
        var cts = new CancellationTokenSource();
        applyCts = cts;
        SetBusy(true);
        txtLog.Clear();
        SetProgress(0);
        lblStatus.Text = L10n.T("处理中…");
        Task.Run(() =>
        {
            try { work(cts.Token); }
            catch (OperationCanceledException) { BeginInvoke(new Action(() => Log(L10n.T("已取消应用")))); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(L10n.T("错误: ") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    applyCts?.Dispose();
                    applyCts = null;
                    SetBusy(false);
                    if (lblStatus.Text == L10n.T("处理中…")) lblStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }

    private void RunAsync(Action work)
    {
        if (busy) return;
        busy = true;
        SetBusy(true);
        txtLog.Clear();
        SetProgress(0);
        lblStatus.Text = L10n.T("处理中…");
        Task.Run(() =>
        {
            try { work(); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(L10n.T("错误: ") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    SetBusy(false);
                    if (lblStatus.Text == L10n.T("处理中…")) lblStatus.Text = L10n.T("就绪");
                }));
            }
        });
    }
}
