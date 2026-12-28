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
    // 按当前界面语言重新测量（切换语言时整体重建 UI 后生效）。
    private int LabelW => ComputeLabelWidth();
    private static int ComputeLabelWidth()
    {
        string[] labels = { Lang.T("label.nup_file"), Lang.T("label.game_folder"), Lang.T("label.game_name"), Lang.T("label.publisher"), Lang.T("label.display_version"), Lang.T("label.icon_file"),
            Lang.T("label.output_path"), Lang.T("label.output_folder"), Lang.T("label.select_pkg"), Lang.T("label.write_target"), "Title ID:", Lang.T("label.pkg_version"), "Kind:", "Flags:" };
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

    // 完整性诊断顶层页控件
    private TextBox txtDiagNup = null;
    private TextBox txtDiagReport = null;
    private Button btnDiagRun = null, btnDiagFix = null, btnDiagCancel = null;
    private Button btnDiagFixLang = null, btnDiagGotoLang = null;
    private Label lblDiagFixStatus = null;
    private ProgressBar diagProgress = null;
    private Label diagStatus = null;
    private CancellationTokenSource diagCts = null;
    private DiagReport lastDiagReport = null;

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

    public Form1()
    {
        Text = Lang.T("app.title");
        StartPosition = FormStartPosition.CenterScreen;
        // DPI 策略：DpiUnawareGdiScaled（csproj）+ AutoScaleMode.None。
        // 程序始终按 96 DPI 逻辑坐标布局，Windows 对整个窗口做等比 GDI 缩放，
        // 字体/控件/窗体比例恒一致，彻底避免高分屏下错位、裁切、字体溢出。
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9F);
        MinimumSize = new Size(940, 676);
        Size = new Size(1120, 706);
        BuildLangBar();
        BuildUi();
    }

    // 顶部语言切换条：置于标签页上方，切换后整体重建 UI（保留已打开的源文件）。
    private Panel langBar = null;
    private ComboBox cmbLang = null;

    private void BuildLangBar()
    {
        langBar = new Panel { Dock = DockStyle.Top, Height = 28, Margin = Padding.Empty, Padding = Padding.Empty };
        var lbl = new Label { Text = Lang.T("lang_ui"), Dock = DockStyle.Left, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = Font, Margin = new Padding(8, 0, 8, 0) };
        lbl.Width = 90;
        cmbLang = new ComboBox { Dock = DockStyle.Left, Width = 140, DropDownStyle = ComboBoxStyle.DropDownList, Font = Font,
            Margin = new Padding(0, 0, 0, 0) };
        cmbLang.Items.Add("简体中文");
        cmbLang.Items.Add("English");
        cmbLang.SelectedIndex = Lang.IsZh ? 0 : 1;
        cmbLang.SelectedIndexChanged += (s, e) => { if (cmbLang.SelectedIndex >= 0) SwitchLanguage(cmbLang.SelectedIndex == 0 ? UiLang.Zh : UiLang.En); };
        langBar.Controls.Add(lbl);
        langBar.Controls.Add(cmbLang);
        Controls.Add(langBar);
    }

    private void SwitchLanguage(UiLang lang)
    {
        if (lang == Lang.Current) return;
        Lang.Set(lang);
        Text = Lang.T("app.title");
        // 记住当前源，整体重建后恢复
        string nupPath = txtNup?.Text; string folderPath = txtArcFolder?.Text;
        bool isFolder = editMode == EditMode.Folder;
        busy = false; applyCts = null; packCts = null; arcCts = null; diagCts = null;
        Controls.Remove(tabs);
        tabs?.Dispose(); editTabs?.Dispose();
        BuildUi();
        lblLangBarText();
        if (isFolder && !string.IsNullOrWhiteSpace(folderPath)) { rbModeFolder.Checked = true; OpenGameFolder(folderPath); }
        else if (!string.IsNullOrWhiteSpace(nupPath)) OpenNupFile(nupPath);
    }

    private void lblLangBarText()
    {
        if (langBar != null && langBar.Controls.Count > 1)
            langBar.Controls[1].Text = Lang.T("lang_ui");
        if (cmbLang != null) cmbLang.SelectedIndex = Lang.IsZh ? 0 : 1;
    }

    private void BuildUi()
    {
        // 重建时移除旧 tabs（语言切换时已 dispose；首次构建时无此项）
        tabs = new TabControl { Dock = DockStyle.Fill };
        // 高 DPI GDI 缩放下切换标签页时，强制整页重绘以清除残影/杂色
        tabs.SelectedIndexChanged += (s, e) => { tabs.SelectedTab?.Invalidate(true); tabs.SelectedTab?.Update(); };
        // 顶层四页：「信息修改/压制nup」（内部 4 个子页）、「解包」「完整性诊断」与「游戏文件重组」
        var editPage = new TabPage(Lang.T("tab.edit"));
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
            AutoEllipsis = true, Text = Lang.T("status.ready") };
        var logPanel = new Panel { Dock = DockStyle.Bottom, Height = 266 };
        logPanel.Controls.Add(txtLog);
        logPanel.Controls.Add(progress);
        logPanel.Controls.Add(lblStatus);

        // 黑底日志 / 进度 / 状态条只放在第一个子页（基础信息），其余 3 个子页不显示
        editTabs.TabPages[0].Controls.Add(logPanel);
        Controls.Add(tabs);
        Log(Lang.T("log.startup_tip"));
        Log(Lang.T("log.startup_modes"));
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
        var page = new TabPage(Lang.T("tab.basic"));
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
        modeRow.Controls.Add(new Label { Text = Lang.T("mode.title"), AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold), Margin = new Padding(0, 0, 14, 0) });
        rbModeNup = new RadioButton { Text = Lang.T("mode.nup"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 24, 0) };
        rbModeFolder = new RadioButton { Text = Lang.T("mode.folder"), AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
        rbModeNup.CheckedChanged += (s, e) => { if (rbModeNup.Checked) SwitchEditMode(EditMode.Nup); };
        rbModeFolder.CheckedChanged += (s, e) => { if (rbModeFolder.Checked) SwitchEditMode(EditMode.Folder); };
        modeRow.Controls.Add(rbModeNup);
        modeRow.Controls.Add(rbModeFolder);
        AddStack(stack, modeRow, 26);

        // 源路径行：按修改方式只显示对应的一行
        rowNupSource = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        rowNupSource.Controls.Add(MakeRow(Lang.T("label.nup_file"), out txtNup, Lang.T("ph.select_nup"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = Lang.T("dlg.nup_filter") };
                if (ofd.ShowDialog() == DialogResult.OK) OpenNupFile(ofd.FileName);
            })));
        rowFolderSource = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        rowFolderSource.Controls.Add(MakeRow(Lang.T("label.game_folder"), out txtArcFolder, Lang.T("ph.select_folder"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var fbd = new FolderBrowserDialog { Description = Lang.T("dlg.select_folder_title") };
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

        left.Controls.Add(MakeRow(Lang.T("label.game_name"), out txtName, Lang.T("ph.game_name_hint")), 0, 0);
        left.Controls.Add(MakeRow(Lang.T("label.publisher"), out txtPublisher, Lang.T("ph.keep_original")), 0, 1);
        left.Controls.Add(MakeRow(Lang.T("label.display_version"), out txtVersion, Lang.T("ph.version_hint")), 0, 2);
        left.Controls.Add(MakeRow(Lang.T("label.icon_file"), out txtIcon, Lang.T("ph.select_image"),
            MakeButton(Lang.T("btn.pick_image"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = Lang.T("dlg.image_filter") };
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    txtIcon.Text = ofd.FileName;
                    txtIcon.ForeColor = SystemColors.WindowText;
                    PreviewIcon(); // 选图后直接刷新预览，无需额外按钮
                }
            })), 0, 3);
        lblOutputHint = MakeLabel(Lang.T("label.output_nup"));
        left.Controls.Add(lblOutputHint, 0, 4);
        btnOutputBrowse = MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
        {
            using var sfd = new SaveFileDialog { Filter = Lang.T("dlg.nup_filter_only"), FileName = SuggestOutputName() };
            if (sfd.ShowDialog() == DialogResult.OK) SetOutputPath(sfd.FileName, false);
        });
        left.Controls.Add(MakeRow(Lang.T("label.output_path"), out txtOutput, Lang.T("ph.auto_or_manual"), btnOutputBrowse), 0, 5);
        txtOutput.TextChanged += (s, e) => { if (!settingOutputText) autoOutputPath = null; };
        main.Controls.Add(left, 0, 0);

        // 右侧图标预览：上沿与共用编辑区齐平，下沿与输出路径文本框下沿对齐；说明改为 ToolTip
        var previewCol = new Panel { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
        iconTip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 150, ReshowDelay = 150, ShowAlways = true };
        picIcon = new PictureBox { Size = new Size(previewH, previewH), Location = new Point(0, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Margin = Padding.Empty };
        iconTip.SetToolTip(picIcon, Lang.T("ph.no_icon"));
        previewCol.Controls.Add(picIcon);
        main.Controls.Add(previewCol, 1, 0);
        // +16 为 main 自身上下 Padding，+4 为 AddStack 附加的下 Margin，+2 防 1px 裁切
        AddStack(stack, main, previewH + 26);

        // 备份原文件：紧随输出路径下方（与输出相关），仅「NUP 文件」方式显示
        chkBackup = new CheckBox
        {
            Text = Lang.T("chk.backup"),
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
        packOpts.Controls.Add(new Label { Text = Lang.T("label.pack_options"), Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty }, 0, 0);
        var packFields = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        cmbPackLevel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Margin = new Padding(0, 0, 16, 0) };
        cmbPackLevel.Items.AddRange(new object[] { "Fast (1)", "Balanced (3)", "Smaller (9)" });
        cmbPackLevel.SelectedIndex = 1;
        packFields.Controls.Add(cmbPackLevel);
        chkPackLargeRaw = new CheckBox { Text = Lang.T("chk.large_raw"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkPackVerify = new CheckBox { Text = Lang.T("chk.verify"), Checked = true, AutoSize = true };
        packFields.Controls.Add(chkPackLargeRaw);
        packFields.Controls.Add(chkPackVerify);
        packOpts.Controls.Add(packFields, 1, 0);
        rowPackOpts = AddStack(stack, packOpts, 26);

        // 本地保存网络图标副本：两种修改方式共用，默认勾选
        chkSaveIconCopy = new CheckBox
        {
            Text = Lang.T("chk.save_icon_copy"),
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
        btnLookup = MakeButton(Lang.T("btn.lookup"), 140, (s, e) => LookupTitleId());
        btnApply = MakeButton(Lang.T("btn.apply"), 210, (s, e) => ApplySingle());
        btnApply.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnApplyCancel = MakeButton(Lang.T("btn.apply_cancel"), 96, (s, e) => applyCts?.Cancel());
        btnPack = MakeButton(Lang.T("btn.pack"), 190, (s, e) => PackFolder());
        btnPack.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnPackCancel = MakeButton(Lang.T("btn.pack_cancel"), 96, (s, e) => packCts?.Cancel());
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
        var page = new TabPage(Lang.T("tab.unpack"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(Lang.T("unpack.heading"), true), 22);
        AddStack(stack, MakeRow(Lang.T("label.nup_file"), out txtArcNup, Lang.T("ph.select_nup"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var ofd = new OpenFileDialog { Filter = Lang.T("dlg.nup_filter") };
                if (ofd.ShowDialog() == DialogResult.OK) SetArchiveNup(ofd.FileName);
            }),
            MakeButton(Lang.T("btn.read_structure"), 84, (s, e) => LoadArchivePkgs(txtArcNup.Text))), RowH + 4);

        AddStack(stack, MakeRow(Lang.T("label.output_folder"), out txtArcOutDir, Lang.T("ph.auto_extract"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var fbd = new FolderBrowserDialog { Description = Lang.T("dlg.select_parent") };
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
        pkgRow.Controls.Add(MakeLabel(Lang.T("label.select_pkg")), 0, 0);
        lstArcPkgs = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
            Font = new Font("Microsoft YaHei UI", 8.5F), Margin = new Padding(0, 0, 0, 4) };
        pkgRow.Controls.Add(lstArcPkgs, 1, 0);
        // 行高按 8 行 pkg 计算（含边框与下边距，并留足余量避免末行裁切），便于一次看到多 pkg 结构
        int pkgRowsH = Math.Max(149, lstArcPkgs.ItemHeight * 8 + 13);
        AddStack(stack, pkgRow, pkgRowsH);

        var extractOpts = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        chkArcControl = new CheckBox { Text = Lang.T("chk.export_control"), Checked = true, AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkArcNoExefs = new CheckBox { Text = Lang.T("chk.skip_exefs"), AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        chkArcNoRomfs = new CheckBox { Text = Lang.T("chk.skip_romfs"), AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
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
        btnArcExtract = MakeButton(Lang.T("btn.unpack"), 180, (s, e) => StartExtract());
        btnArcExtract.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnArcCancel = MakeButton(Lang.T("btn.unpack_cancel"), 130, (s, e) => arcCts?.Cancel());
        btnArcCancel.Enabled = false;
        btnArcCancel.Margin = Padding.Empty;
        extractBtns.Controls.Add(btnArcExtract);
        extractBtns.Controls.Add(btnArcCancel);
        extractBtnRow.Controls.Add(extractBtns, 1, 0);
        AddStack(stack, extractBtnRow, RowH + 8);

        AddStack(stack, MakeLabel(Lang.T("log.unpack_tip"), true), 22);

        var logPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        txtArcLog = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220) };
        arcProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        arcStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = Lang.T("status.ready") };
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
            cur.StartsWith(Lang.T("ph.auto_extract_prefix"), StringComparison.Ordinal) || cur.StartsWith("auto:", StringComparison.Ordinal) ||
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
        if (string.IsNullOrWhiteSpace(nupPath) || !File.Exists(nupPath)) { LogArc(Lang.T("msg.select_valid_nup")); return; }
        RunArchiveAsync(ct =>
        {
            LogArc(Lang.T("log.parse_structure"));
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
            LogArc(Lang.TF("log.parse_done", ar.Packages.Count, ar.Files.Count, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", ar.UncompressedTotal / (1024.0 * 1024 * 1024))));
        });
    }

    private void StartExtract()
    {
        if (string.IsNullOrWhiteSpace(txtArcNup.Text) || !File.Exists(txtArcNup.Text))
        { MessageBox.Show(this, Lang.T("msg.select_valid_nup"), Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string outDir = txtArcOutDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(outDir)) outDir = Path.Combine(Path.GetDirectoryName(txtArcNup.Text),
            Path.GetFileNameWithoutExtension(txtArcNup.Text) + "-extracted");
        if (Directory.Exists(outDir) || File.Exists(outDir))
        { MessageBox.Show(this, Lang.T("msg.output_exists_unpack2") + outDir, Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var selected = new List<int>();
        for (int i = 0; i < lstArcPkgs.Items.Count; i++) if (lstArcPkgs.GetItemChecked(i)) selected.Add(i);
        if (selected.Count == 0) { MessageBox.Show(this, Lang.T("msg.select_pkg_at_least"), Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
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
            if (!Directory.Exists(path)) { Log(Lang.T("msg.folder_not_found")); return; }
            Log(Lang.TF("log.reading_folder", path));
            var specs = NupArchive.ReadFolderPackages(path);
            if (specs.Count == 0)
                throw new InvalidDataException(Lang.T("msg.no_pkg_folder"));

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
            Log(Lang.TF("log.folder_loaded", specs.Count, st.DescribeRoles(), hasManifest ? "nup-manifest.json" : Lang.T("label.dir_layout_control")));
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
                Log(Lang.T("log.output_auto_updated") + txtOutput.Text);
            }
            else Log(Lang.T("log.output_manual_kept") + txtOutput.Text);
            UpdateModeUi();
            Log(Lang.T("log.folder_edit_ready"));
        }
        catch (Exception ex)
        {
            sourceKind = SourceKind.None; currentFolder = null; folderSpecs = null;
            UpdateModeUi();
            Log(Lang.T("log.read_folder_failed") + ex.Message);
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
        if (target < 0 || target >= specs.Count) throw new InvalidDataException(Lang.T("msg.write_target_invalid"));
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
        Log(Lang.TF("log.pack_applying", target, currentStructure.Pkgs[target].Role, currentResolved.NacpSource));
    }

    private void PackFolder()
    {
        if (busy) return;
        if (sourceKind != SourceKind.Folder || string.IsNullOrWhiteSpace(currentFolder) || !Directory.Exists(currentFolder))
        { MessageBox.Show(this, Lang.T("msg.select_folder_mode_first"), Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        string outNup = txtOutput.ForeColor == Color.Gray ? "" : txtOutput.Text.Trim();
        if (string.IsNullOrWhiteSpace(outNup) || outNup.Contains("…")) outNup = SuggestPackOutputName();
        if (!outNup.EndsWith(".nup", StringComparison.OrdinalIgnoreCase)) outNup += ".nup";
        if (File.Exists(outNup) || Directory.Exists(outNup))
        { MessageBox.Show(this, Lang.T("msg.output_exists_pack2") + outNup, Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

        NupCore.WriteOptions opt;
        try { opt = CollectOptions(); }
        catch (Exception ex)
        { MessageBox.Show(this, Lang.T("msg.param_error") + ex.Message, Lang.T("msg.param_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var errs = NupCore.ValidateOptions(opt);
        if (errs.Count > 0)
        {
            MessageBox.Show(this, Lang.T("msg.invalid_values_pack") + string.Join("\n - ", errs),
                Lang.T("msg.validation_failed"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        List<NupArchive.PkgSpec> editedSpecs = null;
        Dictionary<string, byte[]> fileOverrides = null;
        try
        {
            if (HasMetaChanges(opt)) PrepareFolderPackOverrides(opt, out editedSpecs, out fileOverrides);
        }
        catch (Exception ex)
        { MessageBox.Show(this, Lang.T("msg.prepare_pack_failed") + ex.Message, Lang.T("dlg.error"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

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
            Log(Lang.TF("log.pack_start2", src, outNup, level, packOpt.LargeRaw, packOpt.HomeDirectOrder, packOpt.Verify));
            RunPackAsync(ct =>
            {
                var res = NupArchive.Pack(src, outNup, packOpt,
                    new Progress<ArchiveProgress>(p => SetPackProgress(p.Percent, p.Stage, p.Detail)), ct);
                foreach (var line in res.Lines) LogOnly(line);
                SetProgress(100);
                if (degraded)
                {
                    LogOnly(Lang.T("log.tip_prefix") + BuildPackDegradedNotice().Replace("\r\n", " "));
                    BeginInvoke(new Action(() =>
                    {
                        lblStatus.Text = Lang.T("status.ready");
                        MessageBox.Show(this, BuildPackDegradedNotice(), Lang.T("tab.homeorder"),
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }));
                }
                else BeginInvoke(new Action(() => lblStatus.Text = Lang.T("status.ready")));
            });
        }
        busy = true;
        var preCts = new CancellationTokenSource();
        packCts = preCts;
        SetBusy(true);
        lblStatus.Text = Lang.T("status.pre_analyzing");
        void EndPreAnalysis()
        {
            if (ReferenceEquals(packCts, preCts)) { packCts?.Dispose(); packCts = null; }
            busy = false;
            SetBusy(false);
        }
        void CancelPreAnalysis()
        {
            EndPreAnalysis();
            LogOnly(Lang.T("log.pack_cancelled_nowrite"));
            lblStatus.Text = Lang.T("status.ready");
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
                        var ans = MessageBox.Show(this, msg, Lang.T("tab.homeorder"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                        if (ans == DialogResult.Cancel)
                        {
                            LogOnly(Lang.T("log.pack_cancelled_nowrite"));
                            lblStatus.Text = Lang.T("status.ready");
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
                    Log(Lang.T("log.pre_analyze_failed") + ex.Message);
                    Log(Lang.T("log.pre_analyze_degraded_note"));
                    StartPack(false, true);
                }));
            }
        });
    }

    // 压制前分析失败、降级为默认压制时的明确告知文案
    internal static string BuildPackDegradedNotice()
    {
        return Lang.T("order.degraded_notice") + "\r\n" + Lang.T("order.degraded_notice2");
    }

    // 策略询问文案（用户定稿，简洁直述）；forPack=true 用于文件夹压制，false 用于另存
    private static string BuildHomeOrderPrompt(long growBytes, bool forPack = false)
    {
        string size = growBytes >= 1_000_000_000
            ? $"{growBytes / 1e9:F2} GB" : $"{growBytes / 1e6:F1} MB";
        string head = forPack
            ? Lang.TF("order.prompt_head_pack", size)
            : Lang.TF("order.prompt_head_save", size);
        return head + Lang.T("order.prompt_tail") + Lang.T("order.prompt_choice");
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
        lblStatus.Text = Lang.T("status.working");
        Task.Run(() =>
        {
            try { work(cts.Token); }
            catch (OperationCanceledException) { Log(Lang.T("log.pack_cancelled")); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(Lang.T("log.error_prefix") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    packCts?.Dispose();
                    packCts = null;
                    SetBusy(false);
                    if (lblStatus.Text == Lang.T("status.working")) lblStatus.Text = Lang.T("status.ready");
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
        var page = new TabPage(Lang.T("tab.lang"));
        var layout = MakeGridLayout(out var head, out var bar);
        head.Text = Lang.T("lang.head");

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
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("lang.col_lang"), ReadOnly = true, FillWeight = 70 });
        dgvLangs.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = Lang.T("lang.col_supported"), FillWeight = 45 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("lang.col_current_name"), ReadOnly = true, FillWeight = 130 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("lang.col_new_name"), FillWeight = 130 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("lang.col_current_pub"), ReadOnly = true, FillWeight = 110 });
        dgvLangs.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("lang.col_new_pub"), FillWeight = 110 });
        dgvLangs.Columns[1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        dgvLangs.Columns[1].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        for (int i = 0; i < 16; i++)
            dgvLangs.Rows.Add(NupCore.LangNames[i], false, "", "", "", "");
        layout.Controls.Add(dgvLangs, 0, 1);

        bar.Controls.Add(MakeButton(Lang.T("btn.read_current_langs"), 120, (s, e) => { if (currentResolved != null) LoadLangGrid(currentResolved); else Log(Lang.T("msg.open_nup_first")); }));
        bar.Controls.Add(MakeButton(Lang.T("btn.select_all"), 90, (s, e) => SetAllLangChecks(true)));
        bar.Controls.Add(MakeButton(Lang.T("btn.clear_all"), 90, (s, e) => SetAllLangChecks(false)));
        bar.Controls.Add(MakeButton(Lang.T("btn.add_cjk"), 90, (s, e) => AddCjkLangs()));
        // 长提示独占一行并允许自动换行，避免放进不换行的按钮行被右侧裁切
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        var langTip = MakeLabel(Lang.T("lang.tip"), true);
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
        var page = new TabPage(Lang.T("tab.fields"));
        var layout = MakeGridLayout(out var head, out var bar);
        head.Text = Lang.T("tab.fields_head");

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
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("fields.col_field"), ReadOnly = true, FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("fields.col_offset"), ReadOnly = true, FillWeight = 50 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("fields.col_current"), ReadOnly = true, FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("fields.col_new"), FillWeight = 110 });
        dgvFields.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Lang.T("fields.col_note"), ReadOnly = true, FillWeight = 260 });
        foreach (var f in NupCore.NacpFields)
            dgvFields.Rows.Add(f.Key, "0x" + f.Offset.ToString("X4"), "", "", f.Label + " — " + f.Note);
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
                MessageBox.Show(this, err, Lang.T("msg.field_invalid"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

        bar.Controls.Add(MakeButton(Lang.T("btn.read_current_values"), 120, (s, e) => { if (currentResolved != null) LoadFieldsGrid(currentResolved); else Log(Lang.T("msg.open_nup_first")); }));
        bar.Controls.Add(MakeButton(Lang.T("btn.clear_all_new"), 130, (s, e) =>
        {
            for (int i = 0; i < dgvFields.Rows.Count; i++) dgvFields.Rows[i].Cells[3].Value = "";
            Log(Lang.T("log.fields_cleared"));
        }));
        var fieldTip = MakeLabel(Lang.T("fields.foot"), true);
        fieldTip.Dock = DockStyle.None; fieldTip.Margin = new Padding(8, 6, 0, 0);
        bar.Controls.Add(fieldTip);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildContainerTab()
    {
        var page = new TabPage(Lang.T("tab.container"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        var warn = MakeLabel(Lang.T("container.warn") +
                   Lang.T("container.version_hint") +
                   Lang.T("container.leave_empty"), true);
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
        targetRow.Controls.Add(new Label { Text = Lang.T("label.write_target"), Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = Font, Margin = Padding.Empty }, 0, 0);
        cmbTargetPkg = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            Font = Font, Margin = new Padding(0, 0, 6, 0) };
        cmbTargetPkg.SelectedIndexChanged += (s, e) =>
        {
            if (cmbTargetPkg.SelectedIndex >= 0)
                Log(Lang.T("log.write_target_switched") + cmbTargetPkg.SelectedItem);
        };
        targetRow.Controls.Add(cmbTargetPkg, 1, 0);
        stack.Controls.Add(targetRow, 0, 1);
        AddStack(stack, MakeRow("Title ID:", out txtTitleId, Lang.T("ph.hex16")), 36);
        AddStack(stack, MakeRow(Lang.T("label.pkg_version"), out txtPkgVersion, Lang.T("ph.version_hex")), 36);
        AddStack(stack, MakeRow("Kind:", out txtKind, Lang.T("ph.kind")), 36);
        AddStack(stack, MakeRow("Flags:", out txtFlags, Lang.T("ph.hex8")), 36);
        var btnBar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
        btnBar.Controls.Add(MakeButton(Lang.T("btn.read_current_values"), 130, (s, e) => { if (currentStructure != null) LoadContainerFields(currentStructure); else Log(Lang.T("msg.open_nup_first")); }));
        AddStack(stack, btnBar, 40);
        return page;
    }

    // ==================== 完整性诊断顶层页（只读体检 + S2E under 一键修复） ====================
    private TabPage BuildDiagnosticsTab()
    {
        var page = new TabPage(Lang.T("tab.diag"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(Lang.T("diag.intro"), true), 22);
        AddStack(stack, MakeRow(Lang.T("label.nup_file"), out txtDiagNup, Lang.T("ph.select_diag_nup"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var dlg = new OpenFileDialog { Filter = Lang.T("dlg.nup_filter"), Title = Lang.T("dlg.select_diag_nup") };
                if (dlg.ShowDialog(this) == DialogResult.OK) SetDiagNup(dlg.FileName);
            })), RowH + 4);
        txtDiagNup.TextChanged += (s, e) =>
        {
            lastDiagReport = null;
            if (btnDiagFix != null) btnDiagFix.Enabled = false;
            if (btnDiagFixLang != null) btnDiagFixLang.Enabled = false;
            if (btnDiagGotoLang != null) btnDiagGotoLang.Enabled = false;
            if (lblDiagFixStatus != null) lblDiagFixStatus.Text = "";
            UpdateModeUi();
        };

        // 按钮行与首页一致，用 50% / AutoSize / 50% 三列整体水平居中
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
        btnDiagRun = MakeButton(Lang.T("btn.diag_run"), 130, (s, e) => RunDiagnostics());
        btnDiagRun.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnDiagFix = MakeButton(Lang.T("btn.diag_fix"), 210, (s, e) => FixS2eUnder());
        btnDiagFixLang = MakeButton(Lang.T("btn.diag_fix_lang"), 150, (s, e) => FixLangMask());
        btnDiagGotoLang = MakeButton(Lang.T("btn.diag_goto_lang"), 170, (s, e) => GotoLangTab());
        btnDiagCancel = MakeButton(Lang.T("btn.diag_cancel"), 96, (s, e) => diagCts?.Cancel());
        actionBar.Controls.Add(btnDiagRun);
        actionBar.Controls.Add(btnDiagFix);
        actionBar.Controls.Add(btnDiagFixLang);
        actionBar.Controls.Add(btnDiagGotoLang);
        actionBar.Controls.Add(btnDiagCancel);
        bar.Controls.Add(actionBar, 1, 0);
        AddStack(stack, bar, RowH + 8);

        // 修复状态行：解释哪些 FAIL 可自动修复、哪些只能手动处理（灰掉的按钮不再“无声”）
        lblDiagFixStatus = new Label { Dock = DockStyle.Fill, AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft, Font = Font, Margin = new Padding(0, 0, 0, 2) };
        AddStack(stack, lblDiagFixStatus, 22);

        // 诊断报告区占满剩余高度（黑底只读）
        var reportPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
        txtDiagReport = new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9),
            BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220),
        };
        diagProgress = new ProgressBar { Dock = DockStyle.Bottom, Height = 18, Style = ProgressBarStyle.Continuous };
        diagStatus = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, Text = Lang.T("status.ready") };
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
        var page = new TabPage(Lang.T("tab.homeorder"));
        var stack = MakeStack();
        page.Controls.Add(stack);

        AddStack(stack, MakeLabel(Lang.T("tab.homeorder_head"), true), 22);
        AddStack(stack, MakeRow(Lang.T("order.label_nup"), out txtOrderNup, Lang.T("order.ph_select"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var dlg = new OpenFileDialog { Filter = Lang.T("dlg.nup_filter_all"), Title = Lang.T("order.dlg_title") };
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
            else if (txtOrderReport != null) { txtOrderReport.Clear(); SetOrderProgress(0, Lang.T("order.status_ready_auto")); }
        };
        AddStack(stack, MakeRow(Lang.T("order.label_out"), out txtOrderOut, Lang.T("order.ph_out"),
            MakeButton(Lang.T("btn.browse"), 82, (s, e) =>
            {
                using var dlg = new SaveFileDialog { Filter = Lang.T("dlg.nup_filter_only"), Title = Lang.T("order.dlg_out_title"), FileName = Path.GetFileName(txtOrderOut.Text) };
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
        btnOrderRun = MakeButton(Lang.T("order.btn_run"), 190, (s, e) => RunOrderReorder());
        btnOrderRun.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        btnOrderCancel = MakeButton(Lang.T("btn.cancel"), 72, (s, e) => orderCts?.Cancel());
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
            AutoEllipsis = true, Text = Lang.T("status.ready") };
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

    private static string SuggestOrderOutputPath(string src)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(src));
        string stem = Path.GetFileNameWithoutExtension(src);
        return Path.Combine(dir, stem + "_reordered.nup");
    }

    private void SuggestOrderOutput()
    {
        if (txtOrderOut == null) return;
        string src = txtOrderNup?.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !File.Exists(src)) return;
        string want = SuggestOrderOutputPath(src);
        if (orderAutoOut == null || txtOrderOut.ForeColor == Color.Gray ||
            string.IsNullOrWhiteSpace(txtOrderOut.Text) || txtOrderOut.Text.Contains("…"))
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
            if (line.StartsWith(Lang.T("order.write_begin"), StringComparison.Ordinal) ||
                (orderInConclusion && line.StartsWith("────", StringComparison.Ordinal)))
                orderInConclusion = false;
            if (line.Contains(Lang.T("order.conclusion_marker")))
            {
                orderInConclusion = true;
                orderConclusionWarn = line.Contains(Lang.T("order.conclusion_warn"));
            }
            bool head = line.Contains(Lang.T("order.conclusion_marker"));
            Color fg = orderConclusionWarn ? (head ? OrderWarnFg : OrderWarnBodyFg) : (head ? OrderOkFg : OrderOkBodyFg);
            Color bg = orderInConclusion ? (orderConclusionWarn ? OrderWarnBg : OrderOkBg) : OrderNormalBg;
            SetOrderStyle(orderInConclusion ? fg : OrderNormalFg, bg, head ? OrderConclusionFont : txtOrderReport.Font);
            AppendWrapped(txtOrderReport, line + "\r\n");
            SetOrderStyle(OrderNormalFg, OrderNormalBg, txtOrderReport.Font);
        }
        txtOrderReport.SelectionStart = txtOrderReport.TextLength;
        txtOrderReport.ScrollToCaret();
    }

    private void SetOrderProgress(int pct, string msg = null)
    {
        if (orderProgress == null) return;
        if (orderProgress.InvokeRequired) { BeginInvoke(new Action<int, string>(SetOrderProgress), pct, msg); return; }
        orderProgress.Value = Math.Max(0, Math.Min(100, pct));
        if (!string.IsNullOrEmpty(msg)) orderStatus.Text = msg.Length > 110 ? msg.Substring(0, 110) + "…" : msg;
        bool warn = msg != null && msg.StartsWith(Lang.T("order.advice_reorder"), StringComparison.Ordinal);
        bool ok = msg != null && msg.StartsWith(Lang.T("order.advice_no_reorder"), StringComparison.Ordinal);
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
        SetOrderProgress(0, Lang.T("order.status_analyzing"));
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
                    SetOrderProgress(100, est.AdviceShort + (est.NeedsReorder
                        ? Lang.T("order.delta_suffix") + est.Delta.ToString("+#,##0;-#,##0;0") + " B"
                        : Lang.T("order.direct_suffix")));
                    UpdateModeUi();
                }));
            }
            catch (OperationCanceledException)
            {
                BeginInvoke(new Action(() => { AppendOrder(Lang.T("order.cancelled")); SetOrderProgress(0, Lang.T("order.cancelled")); }));
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(() => { AppendOrder(Lang.T("order.analyze_failed") + ex.Message); SetOrderProgress(0, Lang.T("order.analyze_failed_short")); }));
            }
            finally { BeginInvoke(new Action(() => { busy = false; orderCts = null; SetBusy(false); UpdateModeUi(); })); }
        }, token);
    }

    private void RunOrderReorder()
    {
        string src = txtOrderNup?.Text?.Trim();
        string dst = txtOrderOut?.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !File.Exists(src))
        { MessageBox.Show(this, Lang.T("order.msg_select_valid"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (string.IsNullOrEmpty(dst))
        { MessageBox.Show(this, Lang.T("order.msg_specify_out"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this, Lang.T("order.msg_out_eq_src"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        if (busy) return;
        var est = lastOrderEstimate;
        if (est == null || est.SourcePath != Path.GetFullPath(src))
        {
            MessageBox.Show(this, Lang.T("order.msg_wait_analysis"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!est.NeedsReorder)
        { MessageBox.Show(this, Lang.T("order.msg_no_reorder"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (!est.Monotonic)
        { MessageBox.Show(this, Lang.T("order.msg_precheck_fail"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (File.Exists(dst))
        { MessageBox.Show(this, Lang.T("order.msg_out_exists"), Lang.T("tab.homeorder"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        string msg = Lang.TF("order.confirm_msg", dst,
            (est.SourceSize / 1e9).ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            (est.EstimatedNewSize / 1e9).ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            est.Delta.ToString("+#,##0;-#,##0;0", System.Globalization.CultureInfo.InvariantCulture),
            est.SharedDiffExtents.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));
        if (MessageBox.Show(this, msg, Lang.T("order.confirm_title"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        busy = true;
        orderCts = new CancellationTokenSource();
        SetBusy(true);
        txtOrderReport.Clear();
        orderInConclusion = false;
        foreach (var l in est.Lines) AppendOrder(l);
        AppendOrder(Lang.T("order.write_start"));
        SetOrderProgress(0, Lang.T("order.writing"));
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
                    AppendOrder(Lang.TF("order.done_line", dst));
                    SetOrderProgress(100, Lang.TF("order.done_status", dst));
                }));
            }
            catch (OperationCanceledException)
            {
                BeginInvoke(new Action(() => { AppendOrder(Lang.T("order.cancelled_cleaned")); SetOrderProgress(0, Lang.T("order.cancelled")); }));
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(() => { AppendOrder(Lang.T("order.reorder_failed") + ex.Message); SetOrderProgress(0, Lang.T("order.reorder_failed_short")); }));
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
        UpdateModeUi();
    }

    private void AppendDiag(string line)
    {
        if (txtDiagReport.InvokeRequired) { BeginInvoke(new Action<string>(AppendDiag), line); return; }
        AppendWrapped(txtDiagReport, line + "\r\n");
        txtDiagReport.SelectionStart = txtDiagReport.Text.Length;
        txtDiagReport.ScrollToCaret();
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
        { MessageBox.Show(this, Lang.T("msg.select_valid_nup"), Lang.T("tab.diag"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (busy) return;
        busy = true;
        lastDiagReport = null;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, Lang.T("status.diagnosing"));
        Task.Run(() =>
        {
            try
            {
                var report = NupDiagnostics.Run(path,
                    new Progress<string>(m => AppendDiag("  " + m)),
                    new Progress<int>(p => SetDiagProgress(p)),
                    diagCts.Token);
                BeginInvoke(new Action(() =>
                {
                    lastDiagReport = report;
                    txtDiagReport.Clear();
                    AppendWrapped(txtDiagReport, string.Join("\r\n", report.Lines) + "\r\n");
                    // 完成后光标停在报告末尾并滚动到结论段，避免用户还要手动滚到底部查看结果
                    txtDiagReport.SelectionStart = txtDiagReport.TextLength;
                    txtDiagReport.ScrollToCaret();
                    diagStatus.Text = Lang.TF("log.diag_done", report.FailCount, report.WarnCount) +
                        (report.CanFixS2eUnder ? Lang.T("log.diag_done_fixable") : "");
                    UpdateDiagFixStatus(report);
                    SetDiagProgress(100);
                }));
            }
            catch (OperationCanceledException) { AppendDiag(Lang.T("log.diag_cancelled")); }
            catch (Exception ex) { AppendDiag(Lang.T("log.error_prefix") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    diagCts?.Dispose();
                    diagCts = null;
                    SetBusy(false);
                    if (diagStatus.Text == Lang.T("status.diagnosing")) diagStatus.Text = Lang.T("status.ready");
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
            MessageBox.Show(this, Lang.T("msg.fix_output_exists2") + dst,
                Lang.T("tab.diag"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string msg = Lang.TF("dlg.fix_confirm", rep.S2eUnderFixPkg, rep.S2eUnderCurrentId.ToString("X16"), rep.S2eUnderExpectedId.ToString("X16"), dst);
        if (MessageBox.Show(this, msg, Lang.T("btn.diag_fix"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        busy = true;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, Lang.T("status.repairing"));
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
            catch (OperationCanceledException) { AppendDiag(Lang.T("log.fix_cancelled")); }
            catch (Exception ex) { AppendDiag(Lang.T("log.fix_failed") + ex.Message); }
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
                    else diagStatus.Text = Lang.T("status.ready");
                }));
            }
        });
    }

    // 修复状态行：按报告逐类说明可自动修复 / 需手动处理，避免灰掉的按钮看起来“无声”
    private void UpdateDiagFixStatus(DiagReport rep)
    {
        if (lblDiagFixStatus == null) return;
        string text;
        if (rep.FailCount == 0 && rep.WarnCount == 0) text = Lang.T("diag.fix_status_none");
        else if (rep.CanFixS2eUnder && rep.CanFixLangMask) text = Lang.T("diag.fix_status_mixed");
        else if (rep.CanFixS2eUnder) text = Lang.T("diag.fix_status_s2e_only");
        else if (rep.CanFixLangMask) text = Lang.TF("diag.fix_status_lang", rep.LangFixCount);
        else text = Lang.T("diag.fix_status_manual_only");
        lblDiagFixStatus.Text = Lang.T("diag.fix_status") + text;
    }

    private void FixLangMask()
    {
        var rep = lastDiagReport;
        if (rep == null || !rep.CanFixLangMask || busy) return;
        string src = rep.Path;
        string dst = Path.Combine(Path.GetDirectoryName(src),
            Path.GetFileNameWithoutExtension(src) + "_langfix.nup");
        if (File.Exists(dst))
        {
            MessageBox.Show(this, Lang.T("msg.fix_output_exists") + dst,
                Lang.T("tab.diag"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show(this, Lang.TF("diag.lang_fix_confirm", rep.LangFixCount, dst),
            Lang.T("btn.diag_fix_lang"), MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        busy = true;
        diagCts = new CancellationTokenSource();
        SetBusy(true);
        txtDiagReport.Clear();
        SetDiagProgress(0, Lang.T("status.repairing"));
        string fixedPath = null;
        Task.Run(() =>
        {
            try
            {
                var res = NupDiagnostics.FixLanguageMask(src, rep.LangFixMask,
                    new Progress<string>(m => AppendDiag("  " + m)), diagCts.Token);
                fixedPath = res.NewPath;
                foreach (var line in res.Lines) AppendDiag(line);
            }
            catch (OperationCanceledException) { AppendDiag(Lang.T("diag.lang_fix_cancelled")); }
            catch (Exception ex) { AppendDiag(Lang.T("diag.lang_fix_failed") + ex.Message); }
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
                        RunDiagnostics();
                    }
                    else diagStatus.Text = Lang.T("status.ready");
                }));
            }
        });
    }

    // 打开语言 / 掩码子页并载入诊断中的 NUP，方便补名后另存
    private void GotoLangTab()
    {
        var rep = lastDiagReport;
        if (rep == null || busy || !File.Exists(rep.Path)) return;
        tabs.SelectedTab = tabs.TabPages[0];
        editTabs.SelectedTab = editTabs.TabPages[1];
        if (editMode != EditMode.Nup || !string.Equals(txtNup.Text, rep.Path, StringComparison.OrdinalIgnoreCase))
        {
            rbModeNup.Checked = true;
            OpenNupFile(rep.Path);
        }
        else
        {
            LoadLangGrid(currentResolved);
        }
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
            ? Lang.T("log.mode_nup")
            : Lang.T("log.mode_folder"));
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

        SetPlaceholder(txtNup, Lang.T("ph.select_nup"));
        SetPlaceholder(txtArcFolder, Lang.T("ph.select_folder"));
        SetPlaceholder(txtName, Lang.T("ph.game_name_hint"));
        SetPlaceholder(txtPublisher, Lang.T("ph.keep_original"));
        SetPlaceholder(txtVersion, Lang.T("ph.version_hint"));
        SetPlaceholder(txtIcon, Lang.T("ph.select_image"));
        SetPlaceholder(txtTitleId, Lang.T("ph.hex16"));
        SetPlaceholder(txtPkgVersion, Lang.T("ph.version_hex"));
        SetPlaceholder(txtKind, Lang.T("ph.kind"));
        SetPlaceholder(txtFlags, Lang.T("ph.hex8"));
        if (picIcon != null) { picIcon.Image?.Dispose(); picIcon.Image = null; }
        SetIconTip(Lang.T("ph.no_icon"));
        if (dgvLangs != null)
            for (int i = 0; i < 16; i++)
                for (int c = 1; c < 6; c++) dgvLangs.Rows[i].Cells[c].Value = c == 1 ? (object)false : "";
        if (dgvFields != null)
            for (int i = 0; i < NupCore.NacpFields.Length; i++)
            { dgvFields.Rows[i].Cells[2].Value = ""; dgvFields.Rows[i].Cells[3].Value = ""; }
        cmbTargetPkg?.Items.Clear();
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
                    txtOutput.Text = Lang.T("ph.no_backup");
                    txtOutput.ForeColor = Color.Gray;
                }
                else
                {
                    string text = savedOutputText;
                    if (string.IsNullOrWhiteSpace(text) || text.Contains("…") || text.Contains(Lang.T("label.no_backup_short")) || text.Contains(Lang.T("ph.auto_or_manual")))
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
                ? Lang.T("label.output_hint_folder")
                : Lang.T("label.output_hint_nup");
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
        if (btnDiagFixLang != null) btnDiagFixLang.Enabled = !busy && lastDiagReport != null && lastDiagReport.CanFixLangMask;
        if (btnDiagGotoLang != null) btnDiagGotoLang.Enabled = !busy && lastDiagReport != null &&
            lastDiagReport.Items.Any(x => x.Section == Lang.T("diag.sec.lang") && x.Level != DiagLevel.Ok && x.Level != DiagLevel.Info);
        if (btnDiagCancel != null) btnDiagCancel.Enabled = busy && diagCts != null;
        bool orderPathOk = txtOrderNup != null && !string.IsNullOrWhiteSpace(txtOrderNup.Text) && File.Exists(txtOrderNup.Text);
        if (btnOrderRun != null) btnOrderRun.Enabled = !busy && orderPathOk && lastOrderEstimate != null &&
            lastOrderEstimate.NeedsReorder && lastOrderEstimate.Monotonic &&
            lastOrderEstimate.SourcePath == Path.GetFullPath(txtOrderNup.Text) &&
            !string.Equals(Path.GetFullPath(txtOrderNup.Text),
                string.IsNullOrWhiteSpace(txtOrderOut?.Text) ? "" : Path.GetFullPath(txtOrderOut.Text),
                StringComparison.OrdinalIgnoreCase);
        if (btnOrderCancel != null) btnOrderCancel.Enabled = busy && orderCts != null;
        SyncOutputForMode();
    }

    private NupInfo RequireInfo()
    {
        if (currentInfo == null || !File.Exists(txtNup.Text)) { Log(Lang.T("msg.select_and_read")); return null; }
        return currentInfo;
    }

    private void PopulateTargetCombo(NupCore.NupStructure st)
    {
        cmbTargetPkg.Items.Clear();
        var primary = st.Pkgs[st.PrimaryIndex];
        cmbTargetPkg.Items.Add(Lang.TF("log.auto_target", st.PrimaryIndex, primary.Role));
        foreach (var pm in st.Pkgs)
            cmbTargetPkg.Items.Add($"pkg{pm.Index} [{pm.Role}] title=0x{pm.Pkg.TitleId:X16} ver=0x{pm.Pkg.Version:X} meta=[{pm.TlvSummary}]");
        cmbTargetPkg.SelectedIndex = 0;
    }

    private void LoadBasicFields(NupCore.ResolvedMeta r)
    {
        processedIcon = null;
        baselineName = r.Name; baselinePublisher = r.Publisher; baselineVersion = r.DisplayVersion;
        txtName.Text = string.IsNullOrEmpty(r.Name) ? Lang.T("ph.game_name_hint") : r.Name;
        txtName.ForeColor = string.IsNullOrEmpty(r.Name) ? Color.Gray : SystemColors.WindowText;
        txtPublisher.Text = string.IsNullOrEmpty(r.Publisher) ? Lang.T("ph.keep_original") : r.Publisher;
        txtPublisher.ForeColor = string.IsNullOrEmpty(r.Publisher) ? Color.Gray : SystemColors.WindowText;
        txtVersion.Text = string.IsNullOrEmpty(r.DisplayVersion) ? Lang.T("ph.version_hint") : r.DisplayVersion;
        txtVersion.ForeColor = string.IsNullOrEmpty(r.DisplayVersion) ? Color.Gray : SystemColors.WindowText;

        picIcon.Image?.Dispose();
        picIcon.Image = null;
        if (r.Icon != null)
        {
            try
            {
                using var ms = new MemoryStream(r.Icon);
                picIcon.Image = new Bitmap(ms);
                SetIconTip(Lang.TF("msg.icon_existing", r.IconSource, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}", r.Icon.Length / 1024.0)));
                txtIcon.Text = Lang.T("msg.icon_existing_short");
                txtIcon.ForeColor = Color.Gray;
            }
            catch
            {
                SetIconTip(Lang.TF("msg.icon_undecodable", r.IconSource));
                txtIcon.Text = Lang.T("ph.select_image");
                txtIcon.ForeColor = Color.Gray;
            }
        }
        else
        {
            SetIconTip(Lang.T("msg.icon_none"));
            txtIcon.Text = Lang.T("ph.select_image");
            txtIcon.ForeColor = Color.Gray;
        }
        Log(Lang.TF("log.basic_loaded", r.Name, r.Publisher, r.DisplayVersion));
        Log(Lang.T("label.source") + r.Summary().Replace("\n", "；"));
    }

    private void InspectSingle(string path)
    {
        try
        {
            if (!File.Exists(path)) { Log(Lang.T("msg.file_not_found")); return; }
            Log(Lang.TF("log.parsing_file", Path.GetFileName(path)));
            var info = NupCore.Inspect(path);
            var st = NupCore.Analyze(info, path);
            var resolved = NupCore.Resolve(st);
            sourceKind = SourceKind.Nup;
            currentFolder = null; folderSpecs = null;
            currentInfo = info; currentStructure = st; currentResolved = resolved;
            Log(Lang.TF("log.file_size", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", info.Size / (1024.0 * 1024 * 1024)), info.TocShaOk ? Lang.T("label.ok") : Lang.T("label.fail"), info.SizeOk ? Lang.T("label.ok") : Lang.T("label.fail"), info.Pkgs.Count));
            Log(Lang.T("label.roles") + st.DescribeRoles());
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
                Log(Lang.T("log.inplace_mode"));
            }
            else
            {
                bool outputPlaceholder = txtOutput.ForeColor == Color.Gray
                    || string.IsNullOrWhiteSpace(txtOutput.Text) || txtOutput.Text.Contains("…");
                if (autoOutputPath != null || outputPlaceholder)
                {
                    SetOutputPath(SuggestOutputName(), true);
                    Log(Lang.T("log.output_auto_updated") + txtOutput.Text);
                }
                else
                {
                    Log(Lang.T("log.output_manual_kept") + txtOutput.Text);
                }
            }
            SetDiagNup(path);    // 同步到「完整性诊断」顶层页，方便直接一键体检
            SetArchiveNup(path); // 同步到「解包」页，自动带出输出目录并读取 pkg 列表
            SetOrderNup(path);   // 同步到「HOME 顺序重排」顶层页
            UpdateModeUi();
            Log(Lang.T("log.pages_loaded"));
        }
        catch (Exception ex) { sourceKind = SourceKind.None; UpdateModeUi(); Log(Lang.T("log.parse_failed") + ex.Message); }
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
            ? (NupCore.IsPackedNacp(nacp) ? Lang.T("lang.fmt_packed") : Lang.T("lang.fmt_packed_broken")) : Lang.T("lang.fmt_plain");
        Log(nacp != null
            ? Lang.TF("log.langs_loaded2", r.NacpSource, fmt, mask.ToString("X4"))
            : Lang.T("msg.no_nacp_lang"));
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
        Log(nacp != null ? Lang.TF("log.fields_loaded", NupCore.NacpFields.Length, r.NacpSource)
                         : Lang.T("msg.no_nacp_fields"));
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
        Log(Lang.TF("log.container_loaded", st.PrimaryIndex, st.Pkgs[st.PrimaryIndex].Role, p.TitleId.ToString("X16"), p.Version.ToString("X"), p.Kind, p.Flags.ToString("X2")));
    }

    private void SetIconTip(string text)
    {
        if (iconTip != null && picIcon != null) iconTip.SetToolTip(picIcon, text);
    }

    private void PreviewIcon()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(txtIcon.Text) || !File.Exists(txtIcon.Text)) { Log(Lang.T("msg.select_icon_first")); return; }
            var r = IconProcessor.Process(txtIcon.Text);
            processedIcon = r.Jpeg;
            using var ms = new MemoryStream(r.Jpeg);
            picIcon.Image?.Dispose();
            picIcon.Image = new Bitmap(ms);
            SetIconTip(Lang.TF("msg.new_icon", r.Quality, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}", r.Bytes / 1024.0)));
            Log(Lang.TF("log.icon_processed", r.Quality, r.Bytes));
        }
        catch (Exception ex) { Log(Lang.T("log.icon_failed") + ex.Message); }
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
                uint v = ParseHexU32(txtPkgVersion.Text, Lang.T("label.pkg_version_hint"));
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
        { MessageBox.Show(this, Lang.T("msg.select_valid_nup"), Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        NupCore.WriteOptions opt;
        try { opt = CollectOptions(); }
        catch (Exception ex)
        { MessageBox.Show(this, Lang.T("msg.param_error") + ex.Message, Lang.T("msg.param_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        var errs = NupCore.ValidateOptions(opt);
        if (errs.Count > 0)
        {
            MessageBox.Show(this, Lang.T("msg.invalid_values_apply") + string.Join("\n - ", errs),
                Lang.T("msg.validation_failed"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!HasMetaChanges(opt))
        { MessageBox.Show(this, Lang.T("msg.no_changes"), Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

        string src = txtNup.Text;
        bool backup = chkBackup == null || chkBackup.Checked;
        string outPath = src;
        bool outExistedBefore = false;
        if (backup)
        {
            outPath = txtOutput.ForeColor == Color.Gray ? "" : txtOutput.Text;
            if (string.IsNullOrWhiteSpace(outPath) || outPath.Contains("…")) outPath = SuggestOutputName();
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase))
            { Log(Lang.T("msg.output_eq_source")); return; }
            outExistedBefore = File.Exists(outPath);
            if (outExistedBefore &&
                MessageBox.Show(Lang.T("msg.output_overwrite"), Lang.T("dlg.confirm"), MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        }
        else
        {
            string warn =
                Lang.T("dlg.inplace_warn") +
                Lang.TF("dlg.inplace_body", src);
            if (MessageBox.Show(this, warn, Lang.T("dlg.high_risk"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        }
        if (!string.IsNullOrWhiteSpace(txtIcon.Text) && File.Exists(txtIcon.Text) && processedIcon == null)
            PreviewIcon();

        // 未勾选「备份原文件」时用户本意是快速修改信息：直接原地写入，不调用 Estimate、不弹窗询问重组策略
        if (!backup)
        {
            RunApplyAsync(ct =>
            {
                Log(Lang.T("log.inplace_quick"));
                var res = NupCore.WriteFile(src, outPath, -1, opt, new Progress<string>(Log),
                    new Progress<NupCore.WriteProgress>(p => SetProgress(p.Percent, p.Message)), ct);
                foreach (var line in res.SummaryLines) LogOnly(line);
                SetProgress(100);
                BeginInvoke(new Action(() => lblStatus.Text = Lang.T("status.ready")));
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
                // 取消/失败时清理本次新建但未提交的输出文件；已存在的覆盖目标不动
                try { if (!outExistedBefore && File.Exists(outPath)) File.Delete(outPath); }
                catch { /* 清理失败不掩盖原始错误 */ }
            }
            RunApplyAsync(ct =>
            {
                try
                {
                    Log(Lang.TF("log.save_strategy", reorder ? Lang.T("log.save_strategy_reorder") : Lang.T("log.save_strategy_default")));
                    var res = NupCore.WriteFile(src, outPath, -1, opt, new Progress<string>(Log),
                        new Progress<NupCore.WriteProgress>(p => SetProgress(p.Percent, p.Message)), ct);
                    foreach (var line in res.SummaryLines) LogOnly(line);
                    if (reorder)
                    {
                        tmpOrder = outPath + ".reorder.tmp";
                        if (File.Exists(tmpOrder)) File.Delete(tmpOrder);
                        Log(Lang.T("log.reorder_writing"));
                        NupHomeOrder.Reorder(outPath, tmpOrder,
                            new Progress<string>(m => LogOnly("  " + m)),
                            new Progress<int>(p => SetProgress(p, Lang.T("log.reorder_save"))), ct);
                        reorderReady = true;
                        CommitReorderOutput(outPath, tmpOrder);
                        tmpOrder = null;
                        Log(Lang.T("log.reorder_done"));
                    }
                    SetProgress(100);
                    BeginInvoke(new Action(() => lblStatus.Text = Lang.T("status.ready")));
                }
                catch (OperationCanceledException) { Cleanup(); throw; }
                catch { Cleanup(); throw; }
            });
        }

        busy = true;
        SetBusy(true);
        lblStatus.Text = Lang.T("status.analyzing_nup");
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
                    var ans = MessageBox.Show(this, msg, Lang.T("tab.homeorder"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (ans == DialogResult.Cancel)
                    {
                        LogOnly(Lang.T("log.save_cancelled"));
                        lblStatus.Text = Lang.T("status.ready");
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
            MessageBox.Show(this, Lang.T("msg.no_title_id"),
                Lang.T("dlg.prompt"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        lastLookupTitleId = tid.Value;
        string hex = tid.Value.ToString("X16");
        if (MessageBox.Show(this,
            Lang.TF("dlg.lookup_confirm", hex),
            Lang.T("dlg.lookup"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        string hintName = currentResolved?.Name;
        RunAsync(() =>
        {
            SetProgress(10, Lang.T("log.lookup_start"));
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
                    Lang.T("msg.no_official") +
                    Lang.T("msg.multi_candidate_note"),
                    Lang.T("dlg.store_unavailable"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }));
            if (!useCandidates)
            {
                BeginInvoke(new Action(() => Log(Lang.T("log.skipped_candidates"))));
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
            Log(Lang.T("msg.no_candidate_info_short"));
            MessageBox.Show(this, Lang.T("msg.no_candidate_info"), Lang.T("dlg.no_result"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (cands.Count == 1)
        {
            Log(Lang.TF("log.single_candidate", cands[0].Display));
            ApplyCandidate(cands[0]);
            return;
        }
        using var picker = new CandidatePickerForm(cands);
        if (picker.ShowDialog(this) != DialogResult.OK || picker.Selected == null)
        {
            Log(Lang.T("log.candidate_cancelled"));
            return;
        }
        Log(Lang.TF("log.candidate_chosen", picker.Selected.Display));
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
        Log(Lang.T("log.candidate_note"));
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
            Text = Lang.T("dlg.pick_candidate");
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
            var ok = new Button { Text = Lang.T("btn.use_selected"), Width = 100, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = Lang.T("btn.cancel"), Width = 80, DialogResult = DialogResult.Cancel };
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
            detail.Text = Lang.TF("log.candidate_source", c.Source) +
                          Lang.TF("log.candidate_name", c.Title) +
                          Lang.TF("log.candidate_pub", string.IsNullOrEmpty(c.Publisher) ? Lang.T("label.empty") : c.Publisher) +
                          Lang.TF("log.candidate_match", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", c.Score)) +
                          (string.IsNullOrEmpty(c.IconSource) ? Lang.T("log.candidate_icon_none") : Lang.TF("log.candidate_icon", c.IconSource));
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
            Log(Lang.TF("log.filled_name", NupCore.LangNames[best].Split(' ')[0], name));
        }
        if (!string.IsNullOrEmpty(m.Publisher))
        {
            txtPublisher.Text = m.Publisher;
            txtPublisher.ForeColor = SystemColors.WindowText;
            Log(Lang.T("log.filled_pub") + m.Publisher);
        }
        if (m.LangNames.Count > 0)
        {
            foreach (var kv in m.LangNames)
            {
                dgvLangs.Rows[kv.Key].Cells[3].Value = kv.Value;
                if (!string.IsNullOrEmpty(m.Publisher)) dgvLangs.Rows[kv.Key].Cells[5].Value = m.Publisher;
            }
            langLoaded = true;
            Log(Lang.TF("log.filled_lang_slots", m.LangNames.Count));
        }
        // 官方区域商店 / 官方索引确认过的语言，自动勾选「支持」位；
        // 只置位，不清除原包已勾选的其他语言位，避免误关原本支持的语言。
        if (m.OfficialSlots.Count > 0)
        {
            var slots = m.OfficialSlots.Where(i => i >= 0 && i < 16).OrderBy(i => i).ToArray();
            foreach (int i in slots) dgvLangs.Rows[i].Cells[1].Value = true;
            langLoaded = true;
            string tags = string.Join(", ", slots.Select(i => NupCore.LangNames[i].Split(' ')[0]));
            Log(Lang.TF("log.lang_bits_auto", slots.Length, tags));
        }
        else if (m.LangNames.Count > 0)
        {
            Log(Lang.T("log.third_party_only"));
        }
        if (m.IconJpeg != null)
        {
            processedIcon = m.IconJpeg;
            using var ms = new MemoryStream(m.IconJpeg);
            picIcon.Image?.Dispose();
            picIcon.Image = new Bitmap(ms);
            txtIcon.Text = Lang.T("label.online_fetch") + m.IconSource;
            txtIcon.ForeColor = SystemColors.WindowText;
            SetIconTip(Lang.TF("msg.online_icon", m.IconSource, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}", m.IconJpeg.Length / 1024.0)));
            if (chkSaveIconCopy != null && chkSaveIconCopy.Checked)
            {
                try
                {
                    // 文件名优先用官方英文名（槽 0 英文美国，其次槽 1 英文英国）；无英文名时回退 Title ID
                    string enName = m.LangNames.TryGetValue(0, out var en0) && !string.IsNullOrWhiteSpace(en0) ? en0
                                  : m.LangNames.TryGetValue(1, out var en1) && !string.IsNullOrWhiteSpace(en1) ? en1 : null;
                    string saved = SaveIconCopy(m.IconJpeg, lastLookupTitleId, null, enName);
                    Log(Lang.T("log.icon_copy_saved") + saved);
                }
                catch (Exception ex) { Log(Lang.T("log.icon_copy_failed") + ex.Message); }
            }
        }
        Log(Lang.T("log.lookup_done") + (m.Sources.Count > 0 ? string.Join(" + ", m.Sources) : Lang.T("label.none")) +
            Lang.T("log.check_then_apply"));
    }

    // 把从网络下载并预处理后的 256×256 JPEG 图标保存到程序目录的 icon 文件夹，
    // 文件名与游戏英文名一致（冒号替换为 "-"，其余非法字符若造成单词粘连则补一个空格）；
    // 无英文名时回退 Title ID，重复查询覆盖为最新图标。
    public static string SaveIconCopy(byte[] jpeg, ulong? titleId, string baseDir = null, string gameName = null)
    {
        if (jpeg == null || jpeg.Length == 0) throw new InvalidDataException(Lang.T("msg.icon_data_empty"));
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
        SetArcProgress(new ArchiveProgress { Percent = 0, Stage = Lang.T("status.working") });
        Task.Run(() =>
        {
            try { work(arcCts.Token); }
            catch (OperationCanceledException) { LogArc(Lang.T("log.cancelled")); }
            catch (Exception ex) { LogArc(Lang.T("log.error_prefix") + ex.Message); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    SetBusy(false);
                    arcCts?.Dispose();
                    arcCts = null;
                    if (btnArcCancel != null) btnArcCancel.Enabled = false;
                    if (arcStatus.Text == Lang.T("status.working")) arcStatus.Text = Lang.T("status.ready");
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
        lblStatus.Text = Lang.T("status.working");
        Task.Run(() =>
        {
            try { work(cts.Token); }
            catch (OperationCanceledException) { BeginInvoke(new Action(() => Log(Lang.T("log.apply_cancelled")))); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(Lang.T("log.error_prefix") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    applyCts?.Dispose();
                    applyCts = null;
                    SetBusy(false);
                    if (lblStatus.Text == Lang.T("status.working")) lblStatus.Text = Lang.T("status.ready");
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
        lblStatus.Text = Lang.T("status.working");
        Task.Run(() =>
        {
            try { work(); }
            catch (Exception ex) { BeginInvoke(new Action(() => Log(Lang.T("log.error_prefix") + ex.Message))); }
            finally
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    SetBusy(false);
                    if (lblStatus.Text == Lang.T("status.working")) lblStatus.Text = Lang.T("status.ready");
                }));
            }
        });
    }
}
