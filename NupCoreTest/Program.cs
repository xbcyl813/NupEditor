using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NupEditor;

class Program
{
    sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _onReport;
        public SyncProgress(Action<T> onReport) { _onReport = onReport; }
        public void Report(T value) => _onReport(value);
    }

    static void Tlv(byte[] meta, ushort type, byte[] payload, ref int o)
    {
        BitConverter.GetBytes(type).CopyTo(meta, o);
        BitConverter.GetBytes((ushort)0).CopyTo(meta, o + 2);
        BitConverter.GetBytes((uint)payload.Length).CopyTo(meta, o + 4);
        payload.CopyTo(meta, o + 8);
        o += 8 + payload.Length;
    }

    static void BuildMinimalNup(string path)
    {
        // 1 pkg, 0 dirs, 0 files, meta with TLV 0001 + 0005
        var meta = new byte[8 + 4 + 8 + 5];
        int mo = 0;
        Tlv(meta, 0x0001, new byte[] { 65, 66, 67, 68 }, ref mo);
        Tlv(meta, 0x0005, System.Text.Encoding.UTF8.GetBytes("HWAoI"), ref mo);

        var toc = new byte[0x30 + 0x40];
        System.Text.Encoding.ASCII.GetBytes("TOC\x01").CopyTo(toc, 0);
        BitConverter.GetBytes(1u).CopyTo(toc, 4);   // pkg count
        BitConverter.GetBytes(0u).CopyTo(toc, 8);   // dirs
        BitConverter.GetBytes(0ul).CopyTo(toc, 0x10); // files
        ulong poolOff = (ulong)toc.Length;
        BitConverter.GetBytes(poolOff).CopyTo(toc, 0x18);
        BitConverter.GetBytes(1ul).CopyTo(toc, 0x20);

        ulong tocOff = 0x80;
        ulong metaOff = (tocOff + (ulong)toc.Length + 15) / 16 * 16;
        ulong fileSize = metaOff + (ulong)meta.Length;

        int r = 0x30;
        BitConverter.GetBytes(0x04003F40232DE000ul).CopyTo(toc, r);
        BitConverter.GetBytes(0u).CopyTo(toc, r + 0x08);
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x0C);
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x10);
        BitConverter.GetBytes(0u).CopyTo(toc, r + 0x14);
        toc[r + 0x18] = 0;
        BitConverter.GetBytes(metaOff).CopyTo(toc, r + 0x20);
        BitConverter.GetBytes((uint)meta.Length).CopyTo(toc, r + 0x28);
        var sb = new byte[0x80];
        System.Text.Encoding.ASCII.GetBytes("NUP\x01").CopyTo(sb, 0);
        BitConverter.GetBytes(tocOff).CopyTo(sb, 0x08);
        BitConverter.GetBytes((ulong)toc.Length).CopyTo(sb, 0x10);
        using (var shaTmp = SHA256.Create())
            shaTmp.ComputeHash(toc).CopyTo(sb, 0x18);
        BitConverter.GetBytes(metaOff).CopyTo(sb, 0x38);
        BitConverter.GetBytes(fileSize).CopyTo(sb, 0x40);
        BitConverter.GetBytes(1u).CopyTo(sb, 0x48);
        using (var s = SHA256.Create())
        {
            var u = new byte[24]; // 8+4+1 padded to 24 to hash exact pack('<QIB')
            BitConverter.GetBytes(0x04003F40232DE000ul).CopyTo(u, 0);
            BitConverter.GetBytes(0u).CopyTo(u, 8);
            u[12] = 0;
            var h = s.ComputeHash(u[0..13]);
            Array.Copy(h, 0, sb, 0x50, 16);
        }
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        fs.Write(sb);
        fs.Write(toc);
        fs.Write(new byte[metaOff - tocOff - (ulong)toc.Length]);
        fs.Write(meta);
    }

        // 复刻《Super Mario Bros. Wonder Switch 2 Edition》异常包特征：
        // TLV 0004 误填 80 字节完整标题，NACP 0x0000 起为压缩标题表（按明文读即乱码），
        // 真实版本在 NACP 0x3060。
        static void BuildLongVersionNup(string path)
        {
            string title = "Super Mario Bros. Wonder – Nintendo Switch 2 Edition + Meetup in Bellabel Park";
            byte[] titleBytes = System.Text.Encoding.UTF8.GetBytes(title);
            var nacp = new byte[0x4000];
            var rnd = new Random(12345);
            for (int i = 0; i < 0x300; i++) nacp[i] = (byte)rnd.Next(1, 256); // 加密/乱码名称与发行商槽
            nacp[0x3025] = 1;
            BitConverter.GetBytes(1u).CopyTo(nacp, 0x302C);
            System.Text.Encoding.ASCII.GetBytes("1.2.1").CopyTo(nacp, 0x3060);

            var meta = new byte[(8 + nacp.Length) + (8 + titleBytes.Length) * 2];
            int mo = 0;
            Tlv(meta, 0x0002, nacp, ref mo);
            Tlv(meta, 0x0004, titleBytes, ref mo);
            Tlv(meta, 0x0005, titleBytes, ref mo);

            var toc = new byte[0x30 + 0x40];
            System.Text.Encoding.ASCII.GetBytes("TOC\x01").CopyTo(toc, 0);
            BitConverter.GetBytes(1u).CopyTo(toc, 4);
            BitConverter.GetBytes(0u).CopyTo(toc, 8);
            BitConverter.GetBytes(0ul).CopyTo(toc, 0x10);
            BitConverter.GetBytes((ulong)toc.Length).CopyTo(toc, 0x18);
            BitConverter.GetBytes(1ul).CopyTo(toc, 0x20);

            ulong tocOff = 0x80;
            ulong metaOff = (tocOff + (ulong)toc.Length + 15) / 16 * 16;
            ulong fileSize = metaOff + (ulong)meta.Length;
            int r = 0x30;
            BitConverter.GetBytes(0x040015100B514001ul).CopyTo(toc, r);
            BitConverter.GetBytes(0u).CopyTo(toc, r + 0x08);
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x0C);
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x10);
            BitConverter.GetBytes(0u).CopyTo(toc, r + 0x14);
            toc[r + 0x18] = 0;
            BitConverter.GetBytes(metaOff).CopyTo(toc, r + 0x20);
            BitConverter.GetBytes((uint)meta.Length).CopyTo(toc, r + 0x28);
            var sb = new byte[0x80];
            System.Text.Encoding.ASCII.GetBytes("NUP\x01").CopyTo(sb, 0);
            BitConverter.GetBytes(tocOff).CopyTo(sb, 0x08);
            BitConverter.GetBytes((ulong)toc.Length).CopyTo(sb, 0x10);
            using (var shaTmp = SHA256.Create())
                shaTmp.ComputeHash(toc).CopyTo(sb, 0x18);
            BitConverter.GetBytes(metaOff).CopyTo(sb, 0x38);
            BitConverter.GetBytes(fileSize).CopyTo(sb, 0x40);
            BitConverter.GetBytes(1u).CopyTo(sb, 0x48);
            using (var s = SHA256.Create())
            {
                var u = new byte[13];
                BitConverter.GetBytes(0x040015100B514001ul).CopyTo(u, 0);
                Array.Copy(s.ComputeHash(u), 0, sb, 0x50, 16);
            }
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(sb);
            fs.Write(toc);
            fs.Write(new byte[metaOff - tocOff - (ulong)toc.Length]);
            fs.Write(meta);
        }

        static void TlvAt(byte[] b, ref int o, ushort type, byte[] payload)
        {
            BitConverter.GetBytes(type).CopyTo(b, o);
            BitConverter.GetBytes((ushort)0).CopyTo(b, o + 2);
            BitConverter.GetBytes((uint)payload.Length).CopyTo(b, o + 4);
            payload.CopyTo(b, o + 8);
            o += 8 + payload.Length;
        }

        static byte[] TlvBuf(ushort type, byte[] payload)
        {
            var b = new byte[8 + payload.Length];
            int o = 0;
            TlvAt(b, ref o, type, payload);
            return b;
        }

        static byte[] Localized(params (string Tag, byte[] Value)[] items)
        {
            using var ms = new MemoryStream();
            foreach (var (tag, val) in items)
            {
                var tb = System.Text.Encoding.UTF8.GetBytes(tag);
                ms.WriteByte((byte)tb.Length);
                ms.Write(tb);
                ms.Write(BitConverter.GetBytes((uint)val.Length));
                ms.Write(val);
            }
            return ms.ToArray();
        }

        // 构造 2 pkg（base + update）样本，每个 pkg 有独立 meta 块
        static void BuildMultiPkgNup(string path, byte[] meta0, byte[] meta1, byte[] donorNacp = null)
        {
            const int ndirs = 6; // 每 pkg 3 个 dir：root/exefs/romfs
            int tocSize = 0x30 + 0x80 + ndirs * 0x18 + 4;
            var toc = new byte[tocSize];
            System.Text.Encoding.ASCII.GetBytes("TOC\x01").CopyTo(toc, 0);
            BitConverter.GetBytes(2u).CopyTo(toc, 4);
            BitConverter.GetBytes((uint)ndirs).CopyTo(toc, 8);
            BitConverter.GetBytes(0ul).CopyTo(toc, 0x10);
            BitConverter.GetBytes((uint)(tocSize - 4)).CopyTo(toc, 0x18);
            BitConverter.GetBytes(4u).CopyTo(toc, 0x20);
            System.Text.Encoding.ASCII.GetBytes("ROOT").CopyTo(toc, tocSize - 4);

            ulong tocOff = 0x80;
            ulong meta0Off = (tocOff + (ulong)tocSize + 15) / 16 * 16;
            ulong meta1Off = (meta0Off + (ulong)meta0.Length + 15) / 16 * 16;
            ulong fileSize = meta1Off + (ulong)meta1.Length;

            var pkgs = new[]
            {
                (TitleId: 0x04003F40232DE000ul, Version: 0u, Kind: (byte)0, Root: 0u, Exefs: 1u, Romfs: 2u, MetaOff: meta0Off, Meta: meta0),
                (TitleId: 0x04003F40232DE000ul, Version: 0x30000u, Kind: (byte)1, Root: 3u, Exefs: 4u, Romfs: 5u, MetaOff: meta1Off, Meta: meta1),
            };
            for (int i = 0; i < 2; i++)
            {
                var p = pkgs[i];
                int r = 0x30 + 0x40 * i;
                BitConverter.GetBytes(p.TitleId).CopyTo(toc, r);
                BitConverter.GetBytes(p.Root).CopyTo(toc, r + 8);
                BitConverter.GetBytes(p.Exefs).CopyTo(toc, r + 12);
                BitConverter.GetBytes(p.Romfs).CopyTo(toc, r + 16);
                BitConverter.GetBytes(p.Version).CopyTo(toc, r + 20);
                toc[r + 0x18] = p.Kind;
                BitConverter.GetBytes(p.MetaOff).CopyTo(toc, r + 0x20);
                BitConverter.GetBytes((uint)p.Meta.Length).CopyTo(toc, r + 0x28);
                int d = 0x30 + 0x80 + 3 * i * 0x18;
                for (int k = 0; k < 3; k++)
                    BitConverter.GetBytes((uint)(tocSize - 4)).CopyTo(toc, d + k * 0x18); // name_off
            }

            var sb = new byte[0x80];
            System.Text.Encoding.ASCII.GetBytes("NUP\x01").CopyTo(sb, 0);
            BitConverter.GetBytes(tocOff).CopyTo(sb, 0x08);
            BitConverter.GetBytes((ulong)tocSize).CopyTo(sb, 0x10);
            using (var sha = SHA256.Create()) sha.ComputeHash(toc).CopyTo(sb, 0x18);
            BitConverter.GetBytes(fileSize).CopyTo(sb, 0x40);
            BitConverter.GetBytes(2u).CopyTo(sb, 0x48);
            using (var sh = SHA256.Create())
            {
                var u = new byte[26]; // 2 * (8+4+1)
                for (int i = 0; i < 2; i++)
                {
                    BitConverter.GetBytes(pkgs[i].TitleId).CopyTo(u, i * 13);
                    BitConverter.GetBytes(pkgs[i].Version).CopyTo(u, i * 13 + 8);
                    u[i * 13 + 12] = pkgs[i].Kind;
                }
                sh.ComputeHash(u).Take(16).ToArray().CopyTo(sb, 0x50);
            }
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(sb);
            fs.Write(toc);
            fs.Write(new byte[meta0Off - tocOff - (ulong)tocSize]);
            fs.Write(meta0);
            fs.Write(new byte[meta1Off - meta0Off - (ulong)meta0.Length]);
            fs.Write(meta1);
        }

        static int Main(string[] args)
        {
            string testCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NupEditor", "lang.txt");
            string savedCfg = File.Exists(testCfg) ? File.ReadAllText(testCfg) : null;
            try
            {
                // 回归断言以中文原文为基准：临时将 lang.txt 固定为中文（避免 Form1 构造时
                // L10n.Init() 重新读取用户手动选择的英文配置），退出时恢复原配置；
                // test-l10n 会自行重判系统语言并恢复到这里设定的中文。
                Directory.CreateDirectory(Path.GetDirectoryName(testCfg));
                File.WriteAllText(testCfg, "zh");
                L10n.Init();
                L10n.Lang = "zh";
                if (args.Length >= 1 && args[0] == "test-ui-dump")
                {
                    using var f = new Form1();
                    f.Show();
                    System.Windows.Forms.Application.DoEvents();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var tabs = (System.Windows.Forms.TabControl)typeof(Form1).GetField("tabs", flags).GetValue(f);
                    var editTabs = (System.Windows.Forms.TabControl)typeof(Form1).GetField("editTabs", flags).GetValue(f);
                    Console.WriteLine("LabelW=" + typeof(Form1).GetField("LabelW",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null));
                    Console.WriteLine("top tabs=[" + string.Join(",", tabs.TabPages.Cast<System.Windows.Forms.TabPage>().Select(t => t.Text)) + "]");
                    Console.WriteLine("edit sub tabs=[" + string.Join(",", editTabs.TabPages.Cast<System.Windows.Forms.TabPage>().Select(t => t.Text)) + "]");
                    var stack = (System.Windows.Forms.TableLayoutPanel)editTabs.TabPages[0].Controls[0];
                    Console.WriteLine("stack rows=" + stack.RowStyles.Count + " rowCount=" + stack.RowCount + " ctrls=" + stack.Controls.Count +
                        " heights=[" + string.Join(",", stack.GetRowHeights()) + "] client=" + stack.ClientSize);
                    for (int i = 0; i < stack.RowStyles.Count; i++)
                        Console.WriteLine($"  rs{i} {stack.RowStyles[i].SizeType} {stack.RowStyles[i].Height}");
                    for (int i = 0; i < stack.Controls.Count; i++)
                    {
                        var c = stack.Controls[i];
                        Console.WriteLine($"  idx{i} (row={stack.GetRow(c)},col={stack.GetColumn(c)}) {c.GetType().Name} vis={c.Visible} b={c.Bounds} margin={c.Margin}");
                        if (c is System.Windows.Forms.TableLayoutPanel tlp)
                        {
                            Console.WriteLine("    inner rows=[" + string.Join(",", tlp.GetRowHeights()) + "] cols=[" + string.Join(",", tlp.GetColumnWidths()) + "]");
                            if (tlp.Controls.Count == 2 && tlp.Controls[0] is System.Windows.Forms.TableLayoutPanel il)
                            {
                                Console.WriteLine("    left rows=[" + string.Join(",", il.GetRowHeights()) + "]");
                                foreach (System.Windows.Forms.Control lc in il.Controls)
                                    Console.WriteLine($"      leftchild (row={il.GetRow(lc)}) {lc.GetType().Name} b={lc.Bounds}");
                            }
                            foreach (System.Windows.Forms.Control ic in tlp.Controls)
                            {
                                Console.WriteLine($"    child {ic.GetType().Name} '{ic.Text}' vis={ic.Visible} b={ic.Bounds}");
                                foreach (System.Windows.Forms.Control cc in ic.Controls)
                                    Console.WriteLine($"      btn '{cc.Text}' vis={cc.Visible} enabled={cc.Enabled} b={cc.Bounds}");
                            }
                        }
                    }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-icon-save")
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "nup-icon-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tmp);
                    try
                    {
                        using var bmp = new System.Drawing.Bitmap(256, 256);
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                            g.Clear(System.Drawing.Color.CornflowerBlue);
                        using var src = new MemoryStream();
                        bmp.Save(src, System.Drawing.Imaging.ImageFormat.Png);
                        byte[] jpeg = IconProcessor.ProcessBytes(src.ToArray()).Jpeg;
                        string enName = "The Legend of Zelda: Tears of the Kingdom";
                        string path = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, enName);
                        string want = Path.Combine(tmp, "icon", "The Legend of Zelda - Tears of the Kingdom.jpg");
                        if (path != want || !File.Exists(want) || !File.ReadAllBytes(want).SequenceEqual(jpeg))
                            throw new Exception("图标副本未按游戏英文名保存到 icon 文件夹或字节不一致: " + path);
                        byte[] jpeg2 = new byte[jpeg.Length];
                        Array.Copy(jpeg, jpeg2, jpeg.Length);
                        jpeg2[100] ^= 0x55;
                        Form1.SaveIconCopy(jpeg2, 0x04009B802881A000UL, tmp, enName);
                        if (!File.ReadAllBytes(want).SequenceEqual(jpeg2))
                            throw new Exception("重复查询未覆盖为最新图标");
                        string joined = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, "Game/Name");
                        if (joined != Path.Combine(tmp, "icon", "Game Name.jpg") || !File.Exists(joined))
                            throw new Exception("去掉非法字符造成单词粘连时应补空格: " + joined);
                        string multi = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, "A//B:C ? D");
                        if (multi != Path.Combine(tmp, "icon", "A B-C D.jpg") || !File.Exists(multi))
                            throw new Exception("连续非法字符与多余空白应折叠为单个空格，冒号替换为 -: " + multi);
                        string tight = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, "A:B");
                        if (tight != Path.Combine(tmp, "icon", "A-B.jpg") || !File.Exists(tight))
                            throw new Exception("无空格冒号应替换为 - 而非补空格: " + tight);
                        string under = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, "Game_Title: Deluxe");
                        if (under != Path.Combine(tmp, "icon", "Game_Title - Deluxe.jpg") || !File.Exists(under))
                            throw new Exception("原有下划线应保留，冒号替换为 - 且不重复补空格: " + under);
                        string fallback = Form1.SaveIconCopy(jpeg, 0x04009B802881A000UL, tmp, null);
                        if (fallback != Path.Combine(tmp, "icon", "04009B802881A000.jpg") || !File.Exists(fallback))
                            throw new Exception("无英文名时应回退 Title ID 文件名");
                        bool threw = false;
                        try { Form1.SaveIconCopy(Array.Empty<byte>(), 0x04009B802881A000UL, tmp, enName); }
                        catch (InvalidDataException) { threw = true; }
                        if (!threw) throw new Exception("空图标数据应抛 InvalidDataException");
                        Console.WriteLine("PASS: 网络图标副本按游戏英文名保存到 icon/<英文名>.jpg、非法字符清洗、覆盖更新、Title ID 兜底与空数据校验均正确");
                    }
                    finally { Directory.Delete(tmp, true); }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-ui-mode")
                {
                    using var f = new Form1();
                    f.Show();
                    System.Windows.Forms.Application.DoEvents();
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    object F(string name) => typeof(Form1).GetField(name, flags).GetValue(f);
                    void Check(string name, bool want)
                    {
                        bool got = ((Control)F(name)).Visible == want;
                        if (!got) throw new Exception($"{name}.Visible 期望 {want}");
                    }
                    void CheckHeight(string name, float want)
                    {
                        float got = ((System.Windows.Forms.RowStyle)F(name)).Height;
                        if (got != want) throw new Exception($"{name}.Height 期望 {want}，实际 {got}");
                    }
                    if (f.Text != "NUP 管理器 v1.0.5  2026-12-30") throw new Exception("程序标题应为「NUP 管理器 v1.0.5  2026-12-30」，实际: " + f.Text);
                    var topTabs = (System.Windows.Forms.TabControl)typeof(Form1).GetField("tabs", flags).GetValue(f);
                    var subTabs = (System.Windows.Forms.TabControl)typeof(Form1).GetField("editTabs", flags).GetValue(f);
                    var basicStack = (System.Windows.Forms.TableLayoutPanel)subTabs.TabPages[0].Controls[0];
                    if (topTabs.TabPages.Count != 4 || topTabs.TabPages[0].Text != "信息修改/压制nup" ||
                        topTabs.TabPages[1].Text != "解包" || topTabs.TabPages[2].Text != "游戏诊断与修复" ||
                        topTabs.TabPages[3].Text != "游戏文件重组")
                        throw new Exception("顶层标签应为「信息修改/压制nup」「解包」「游戏诊断与修复」「游戏文件重组」");
                    if (typeof(Form1).GetField("btnOrderEstimate", flags) != null)
                        throw new Exception("估算增容按钮已取消，选中文件后自动分析");
                    if (typeof(Form1).GetField("chkPackHomeDirect", flags) != null)
                        throw new Exception("压制策略不做常驻开关，点击压制时自动判断并弹窗询问");
                    var suggestOrder = typeof(Form1).GetMethod("SuggestOrderOutputPath",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if (suggestOrder == null) throw new Exception("缺少 SuggestOrderOutputPath");
                    string suggestedOrder = (string)suggestOrder.Invoke(null, new object[] { Path.Combine("C:\\tmp", "Game.nup"), false });
                    if (suggestedOrder != Path.Combine("C:\\tmp", "Game_reordered.nup"))
                        throw new Exception("重组默认输出后缀应为 _reordered.nup，实际: " + suggestedOrder);
                    string suggestedToc = (string)suggestOrder.Invoke(null, new object[] { Path.Combine("C:\\tmp", "Game.nup"), true });
                    if (suggestedToc != Path.Combine("C:\\tmp", "Game_tochdr.nup"))
                        throw new Exception("TOC 前置默认输出后缀应为 _tochdr.nup，实际: " + suggestedToc);
                    if (typeof(Form1).GetField("btnDiagToc", flags) == null)
                        throw new Exception("缺少 TOC 前置修复按钮 btnDiagToc");
                    if (typeof(Form1).GetField("btnOrderToc", flags) != null)
                        throw new Exception("TOC 前置修复按钮不应再位于游戏文件重组页");
                    bool InTab(Control c, TabPage page)
                    {
                        for (var p = c.Parent; p != null; p = p.Parent) if (ReferenceEquals(p, page)) return true;
                        return false;
                    }
                    if (!InTab((Control)F("btnDiagToc"), topTabs.TabPages[2]))
                        throw new Exception("TOC 前置修复按钮应位于「游戏诊断与修复」页");
                    foreach (string fixBtn in new[] { "btnDiagFixVersion", "btnDiagFixStartup", "btnDiagFixChinese",
                                                       "btnDiagReplacePreview", "btnDiagReplaceRun" })
                    {
                        var c = F(fixBtn) as Control;
                        if (c == null || !InTab(c, topTabs.TabPages[2]))
                            throw new Exception(fixBtn + " 应位于「游戏诊断与修复」页");
                    }
                    // 按钮行不自动换行，且 5 个修复按钮同排居中，避免固定行高裁切/重叠
                    foreach (string btn in new[] { "btnDiagRun", "btnDiagToc", "btnDiagFix", "btnDiagFixVersion",
                                                   "btnDiagFixStartup", "btnDiagFixChinese" })
                    {
                        var flow = ((Control)F(btn)).Parent as System.Windows.Forms.FlowLayoutPanel;
                        if (flow == null || flow.WrapContents)
                            throw new Exception(btn + " 所在按钮行不应启用自动换行");
                    }
                    if (((Control)F("btnDiagToc")).Parent != ((Control)F("btnDiagFixChinese")).Parent)
                        throw new Exception("5 个修复按钮应排在同一行且不换行");
                    int fixRowWidth = 0;
                    foreach (string btn in new[] { "btnDiagToc", "btnDiagFix", "btnDiagFixVersion",
                                                   "btnDiagFixStartup", "btnDiagFixChinese" })
                        fixRowWidth += ((System.Windows.Forms.Button)F(btn)).Width + 6;
                    if (fixRowWidth > 820)
                        throw new Exception("修复按钮行总宽过大，窄窗口会溢出: " + fixRowWidth);
                    var chkFullSha = (System.Windows.Forms.CheckBox)F("chkDiagFullSha");
                    if (!InTab(chkFullSha, topTabs.TabPages[2]))
                        throw new Exception("全量 SHA-256 校验选项应位于「游戏诊断与修复」页");
                    if (chkFullSha.Checked)
                        throw new Exception("全量 SHA-256 校验默认不应勾选");
                    var diagRow = chkFullSha.Parent as System.Windows.Forms.TableLayoutPanel;
                    if (diagRow == null || diagRow.ColumnCount != 3 ||
                        diagRow.GetColumn(chkFullSha) != 0 ||
                        diagRow.GetColumn(((Control)F("btnDiagRun")).Parent) != 2 ||
                        diagRow.ColumnStyles[1].SizeType != System.Windows.Forms.SizeType.Percent)
                        throw new Exception("全量 SHA-256 校验复选框应居左、「开始诊断 / 取消诊断」按钮应居右（中间弹性留白）");
                    foreach (string c in new[] { "btnDiagFixNacp", "txtDiagSaveMiB", "txtDiagCacheMiB" })
                        if (!InTab((Control)F(c), topTabs.TabPages[2]))
                            throw new Exception(c + " 应位于「游戏诊断与修复」页");
                    if (((System.Windows.Forms.TextBox)F("txtDiagSaveMiB")).Text != "512" ||
                        ((System.Windows.Forms.TextBox)F("txtDiagCacheMiB")).Text != "1024" ||
                        ((System.Windows.Forms.Button)F("btnDiagFixNacp")).Enabled)
                        throw new Exception("NACP 补齐默认容量应为 512/1024 MiB 且未诊断时按钮禁用");
                    if (!((System.Windows.Forms.TextBoxBase)F("txtOrderOut")).Text.Contains("_reordered.nup"))
                        throw new Exception("重组输出路径提示应显示 _reordered.nup");
                    var promptMethod = typeof(Form1).GetMethod("BuildHomeOrderPrompt",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if (promptMethod == null) throw new Exception("缺少 BuildHomeOrderPrompt");
                    string promptSave = (string)promptMethod.Invoke(null, new object[] { 5_220_000_000L, false });
                    string promptPack = (string)promptMethod.Invoke(null, new object[] { 5_380_000_000L, true });
                    string wantTail = "进行游戏文件重组优化后，可通过seedswap串流安装，不占用额外空间。预计重组会使游戏文件变大 ";
                    string wantChoice = "\r\n需要进行文件重组，请选择“是”；不重组，选择“否”；不进入下一步，选择“取消”。";
                    if (promptSave != "当前游戏会在使用seedswap安装时占用主机双倍存储空间，" + wantTail + "5.22 GB。" + wantChoice ||
                        promptPack != "当前游戏如果采用默认压制策略，会在使用seedswap安装时占用主机双倍存储空间，" + wantTail + "5.38 GB。" + wantChoice)
                        throw new Exception("策略询问文案与用户定稿不一致");
                    Console.WriteLine("【另存策略询问文案】\r\n" + promptSave);
                    Console.WriteLine("【压制策略询问文案】\r\n" + promptPack);
                    if (new PackOptions().HomeDirectOrder)
                        throw new Exception("文件夹压制默认策略必须保持原有行为（HomeDirectOrder=false）");
                    var degradedMethod = typeof(Form1).GetMethod("BuildPackDegradedNotice",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if (degradedMethod == null) throw new Exception("缺少 BuildPackDegradedNotice");
                    string degradedText = (string)degradedMethod.Invoke(null, null);
                    if (!degradedText.Contains("未进行游戏文件重组优化") || !degradedText.Contains("默认策略") ||
                        !degradedText.Contains("「游戏文件重组」页"))
                        throw new Exception("压制降级提示未明确告知未输出重组版 NUP");
                    // 预分析阶段接入取消：PackFolder 生成的后台方法应把 CancellationToken 传入
                    // PreviewHomeDirect，并捕获 OperationCanceledException 后直接结束、不写文件
                    {
                        bool hasCtPreview = false, hasCancelCatch = false;
                        const System.Reflection.BindingFlags mflags =
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                        var types = new[] { typeof(Form1) }
                            .Concat(typeof(Form1).GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));
                        foreach (var t in types)
                        foreach (var mi in t.GetMethods(mflags))
                        {
                            var body = mi.GetMethodBody();
                            if (body == null) continue;
                            foreach (var clause in body.ExceptionHandlingClauses)
                                if (clause.Flags == System.Reflection.ExceptionHandlingClauseOptions.Clause &&
                                    clause.CatchType == typeof(OperationCanceledException))
                                    hasCancelCatch = true;
                            byte[] il = body.GetILAsByteArray();
                            for (int i = 0; i + 4 < il.Length; i++)
                            {
                                if (il[i] != 0x28 /* call */) continue;
                                System.Reflection.MethodBase callee;
                                try { callee = mi.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1)); }
                                catch { continue; }
                                if (callee is System.Reflection.MethodInfo cm && cm.Name == "PreviewHomeDirect" &&
                                    cm.GetParameters().Length == 3 &&
                                    cm.GetParameters()[2].ParameterType == typeof(CancellationToken))
                                    hasCtPreview = true;
                            }
                        }
                        if (!hasCtPreview || !hasCancelCatch)
                            throw new Exception("压制预分析阶段未接入取消（传 ct=" + hasCtPreview + "，捕获取消=" + hasCancelCatch + "）");
                    }
                    var commitMethod = typeof(Form1).GetMethod("CommitReorderOutput",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    if (commitMethod == null) throw new Exception("缺少 CommitReorderOutput");
                    string commitDir = Path.Combine(Path.GetTempPath(), "nupeditor_commit_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(commitDir);
                    try
                    {
                        string dst = Path.Combine(commitDir, "out.nup");
                        string tmpCommit = dst + ".reorder.tmp";
                        File.WriteAllText(dst, "edited-only");
                        File.WriteAllText(tmpCommit, "reordered");
                        commitMethod.Invoke(null, new object[] { dst, tmpCommit });
                        if (File.Exists(tmpCommit) || File.ReadAllText(dst) != "reordered")
                            throw new Exception("重组另存原子覆盖提交失败");
                    }
                    finally { Directory.Delete(commitDir, true); }
                    if (((System.Windows.Forms.Button)F("btnOrderRun")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnOrderCancel")).Enabled)
                        throw new Exception("游戏文件重组顶层页初始按钮状态不正确（未选文件时仅报告区可见）");
                    if (!((System.Windows.Forms.TextBoxBase)F("txtOrderReport")).ReadOnly)
                        throw new Exception("游戏文件重组报告框应为只读");
                    if (subTabs.TabPages.Count != 4 || subTabs.TabPages[0].Text != "基础信息" ||
                        subTabs.TabPages[1].Text != "语言 / 掩码" || subTabs.TabPages[2].Text != "高级 NACP 字段" ||
                        subTabs.TabPages[3].Text != "容器 / pkg 记录")
                        throw new Exception("「信息修改/压制nup」内部应含 4 个子页（游戏诊断与修复已独立为顶层页）");
                    if (((System.Windows.Forms.Button)F("btnDiagRun")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagFix")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagToc")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagCancel")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagFixVersion")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagFixStartup")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagFixChinese")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagReplacePreview")).Enabled ||
                        ((System.Windows.Forms.Button)F("btnDiagReplaceRun")).Enabled)
                        throw new Exception("游戏诊断与修复顶层页初始按钮状态不正确（未诊断时修复按钮应禁用）");
                    if (!((System.Windows.Forms.TextBoxBase)F("txtDiagReport")).ReadOnly)
                        throw new Exception("诊断报告框应为只读");
                    // 文件替换：按钮文案与输入即时刷新
                    if (((Control)F("btnDiagReplacePreview")).Text != "预览文件替换计划" ||
                        ((Control)F("btnDiagReplaceRun")).Text != "执行文件替换")
                        throw new Exception("文件替换按钮文案应为「预览文件替换计划」「执行文件替换」");
                    {
                        string dummyNup = Path.Combine(Path.GetTempPath(), "nupeditor_ui_replace_dummy.nup");
                        File.WriteAllBytes(dummyNup, new byte[16]);
                        try
                        {
                            ((TextBox)F("txtDiagNup")).Text = dummyNup;
                            typeof(Form1).GetField("lastDiagReport", flags).SetValue(f,
                                new DiagReport { Path = dummyNup });
                            var cmbRep = (ComboBox)F("cmbDiagTarget");
                            var src = (TextBox)F("txtDiagDonor");
                            var preview = (Button)F("btnDiagReplacePreview");
                            var run = (Button)F("btnDiagReplaceRun");
                            cmbRep.Text = "#0"; src.Text = "source.bin";
                            if (!preview.Enabled || !run.Enabled)
                                throw new Exception("填好替换目标与来源文件后「预览文件替换计划」「执行文件替换」应同时启用");
                            src.Text = dummyNup;
                            if (preview.Enabled || run.Enabled)
                                throw new Exception("来源文件与当前诊断包相同时两个文件替换按钮应禁用");
                            src.Text = "source.bin";
                            if (!preview.Enabled || !run.Enabled)
                                throw new Exception("换成其它来源文件后两个文件替换按钮应恢复启用");
                            var planField = typeof(Form1).GetField("lastSurgicalPlan", flags);
                            planField.SetValue(f, new SurgicalPlan { Kind = SurgicalKind.FixNacp, CanExecute = true });
                            src.Text = "source2.bin";
                            if (planField.GetValue(f) != null)
                                throw new Exception("修改来源文件后应丢弃旧修复计划，避免执行时误用");
                            src.Text = "";
                            if (preview.Enabled || run.Enabled)
                                throw new Exception("清空来源文件后两个文件替换按钮应立即禁用");
                        }
                        finally { File.Delete(dummyNup); }
                    }
                    foreach (string logName in new[] { "txtLog", "txtArcLog", "txtDiagReport", "txtOrderReport" })
                    {
                        var lb = (System.Windows.Forms.TextBoxBase)F(logName);
                        bool scrollOk;
                        if (lb is System.Windows.Forms.RichTextBox rb)
                            scrollOk = rb.ScrollBars == System.Windows.Forms.RichTextBoxScrollBars.Vertical;
                        else
                            scrollOk = ((System.Windows.Forms.TextBox)lb).ScrollBars == System.Windows.Forms.ScrollBars.Vertical;
                        if (!lb.WordWrap || !scrollOk)
                            throw new Exception(logName + " 应开启自动换行且仅保留垂直滚动条");
                    }
                    // 结论段应保留单个空行，并以加粗样式醒目呈现
                    {
                        var ord = (System.Windows.Forms.RichTextBox)F("txtOrderReport");
                        var appendOrderMi = typeof(Form1).GetMethod("AppendOrder",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        appendOrderMi.Invoke(f, new object[] { "明细行" });
                        appendOrderMi.Invoke(f, new object[] { "" });
                        appendOrderMi.Invoke(f, new object[] { "【结论】建议进行游戏文件重组" });
                        appendOrderMi.Invoke(f, new object[] { "说明行" });
                        string ordText = ord.Text.Replace("\r\n", "\n");
                        if (!ordText.Contains("明细行\n\n【结论】建议进行游戏文件重组"))
                            throw new Exception("结论行与上方内容应空一行，实际: " + ordText.Replace("\n", "|"));
                        int headPos = ord.Text.IndexOf("【结论】", StringComparison.Ordinal);
                        ord.Select(headPos, 4);
                        if (!ord.SelectionFont.Bold)
                            throw new Exception("结论行应加粗显示");
                        if (ord.SelectionColor.ToArgb() == ord.ForeColor.ToArgb())
                            throw new Exception("结论行应着色以区别于普通日志");
                        // 凡建议用户处理（HOME 顺序重组 / TOC 前置标准化）均橘色醒目；仅「不需要文件重组」为绿色。
                        int warnPos = ord.Text.IndexOf("【结论】建议进行游戏文件重组", StringComparison.Ordinal);
                        ord.Select(warnPos, 4);
                        if (ord.SelectionColor.ToArgb() != System.Drawing.Color.FromArgb(255, 184, 92).ToArgb())
                            throw new Exception("建议重组结论应为橘色醒目显示，实际 " + ord.SelectionColor);
                        appendOrderMi.Invoke(f, new object[] { "【结论】建议重组以将 TOC 前置到标准位置" });
                        warnPos = ord.Text.IndexOf("【结论】建议重组以将 TOC 前置到标准位置", StringComparison.Ordinal);
                        ord.Select(warnPos, 4);
                        if (ord.SelectionColor.ToArgb() != System.Drawing.Color.FromArgb(255, 184, 92).ToArgb())
                            throw new Exception("建议 TOC 标准化结论应为橘色醒目显示，实际 " + ord.SelectionColor);
                        appendOrderMi.Invoke(f, new object[] { "【结论】不需要文件重组" });
                        int okPos = ord.Text.IndexOf("【结论】不需要文件重组", StringComparison.Ordinal);
                        ord.Select(okPos, 4);
                        if (ord.SelectionColor.ToArgb() != System.Drawing.Color.FromArgb(110, 224, 140).ToArgb())
                            throw new Exception("不需要关注的结论应为绿色，实际 " + ord.SelectionColor);
                    }
                    // 自动折行 + 统一不缩进 + 无选区蓝条：不插入固定宽度的硬换行，窗口缩放时重排不错乱
                    var appendMi = typeof(Form1).GetMethod("AppendWrapped",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    var report = (System.Windows.Forms.TextBoxBase)F("txtDiagReport");
                    string longDetail = "HOME 可能显示空白或回退异常；请切到「信息修改/压制nup」→「语言 / 掩码」子页修正：若首页尚未打开此 NUP，先在「基础信息」页打开同一个文件，再补齐上述语言的名称或取消勾选对应支持语言位，最后另存为新文件（诊断页只读，不会自动改写）";
                    appendMi.Invoke(null, new object[] { report, "  [✗ FAIL] 已声明支持但名称为空: ja、fr、de\r\n" + new string(' ', 12) + longDetail + "\r\n" });
                    string[] logical = report.Text.Replace("\r\n", "\n").Replace("\r", "\n")
                        .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (logical.Length != 2)
                        throw new Exception("日志/报告不应插入固定宽度的硬换行，实际段落数 " + logical.Length +
                            "，文本: " + report.Text.Replace("\r", "<CR>").Replace("\n", "<LF>"));
                    foreach (var l in logical)
                        if (l.Length != l.TrimStart(' ').Length)
                            throw new Exception("日志/报告应统一左端对齐、不缩进: " + l);
                    if (report.SelectionLength != 0 || report.SelectionStart != report.TextLength)
                        throw new Exception("追加日志后不应选中文本（避免选区蓝条晃动），光标应停在末尾");
                    report.Clear();
                    // 诊断报告按行着色：FAIL 红、WARN 橘黄，详情行继承所属级别
                    {
                        var appendDiagColorMi = typeof(Form1).GetMethod("AppendDiagColored",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        appendDiagColorMi.Invoke(f, new object[] {
                            "  [· INFO] 普通行\r\n  [✗ FAIL] 错误行\r\n            错误详情\r\n  [! WARN] 警告行\r\n            警告详情\r\n  [· INFO] 结论行\r\n            ▶ 本页有可用修复：提示行\r\n" });
                        var dr = (System.Windows.Forms.RichTextBox)F("txtDiagReport");
                        if (dr.SelectionLength != 0 || dr.SelectionStart != dr.TextLength)
                            throw new Exception("着色输出后不应选中文本（避免选区蓝条晃动）");
                        dr.Select(dr.Text.IndexOf("错误行", StringComparison.Ordinal), 3);
                        var failFg = dr.SelectionColor; var failBg = dr.SelectionBackColor;
                        if (!(failFg.R > 200 && failFg.G < 150 && failFg.B < 150 && failBg.R > failBg.G))
                            throw new Exception("FAIL 行应为红色前景 + 暗红底色，实际 " + failFg);
                        dr.Select(dr.Text.IndexOf("错误详情", StringComparison.Ordinal), 3);
                        if (dr.SelectionBackColor.ToArgb() != failBg.ToArgb())
                            throw new Exception("FAIL 详情行应继承红色底色");
                        dr.Select(dr.Text.IndexOf("警告行", StringComparison.Ordinal), 3);
                        var warnFg = dr.SelectionColor; var warnBg = dr.SelectionBackColor;
                        if (!(warnFg.R > 200 && warnFg.G > 150 && warnFg.B < 150 && warnBg.R > warnBg.B))
                            throw new Exception("WARN 行应为橘黄色前景 + 暖棕底色，实际 " + warnFg);
                        dr.Select(dr.Text.IndexOf("警告详情", StringComparison.Ordinal), 3);
                        if (dr.SelectionBackColor.ToArgb() != warnBg.ToArgb())
                            throw new Exception("WARN 详情行应继承橘黄色底色");
                        dr.Select(dr.Text.IndexOf("普通行", StringComparison.Ordinal), 3);
                        if (dr.SelectionColor.ToArgb() == failFg.ToArgb() || dr.SelectionColor.ToArgb() == warnFg.ToArgb())
                            throw new Exception("普通行不应着色为 FAIL/WARN 颜色");
                        dr.Select(dr.Text.IndexOf("提示行", StringComparison.Ordinal), 3);
                        if (dr.SelectionColor.ToArgb() != warnFg.ToArgb() || dr.SelectionBackColor.ToArgb() != warnBg.ToArgb())
                            throw new Exception("▶ 修复提示行应为橘色醒目显示，实际 " + dr.SelectionColor);
                        dr.Clear();
                        // 结论段主行按健康度三分并加粗醒目：无故障绿 / 仅非故障提示橘 / 影响运行的错误红
                        appendDiagColorMi.Invoke(f, new object[] { "── 结论 ──\r\n  [✓ PASS] 绿结论\r\n            绿详情\r\n" });
                        dr.Select(dr.Text.IndexOf("绿结论", StringComparison.Ordinal), 3);
                        var okFg = dr.SelectionColor; var okBg = dr.SelectionBackColor;
                        if (!(okFg.G > 180 && okFg.R < 180 && okBg.G > okBg.R) || !dr.SelectionFont.Bold)
                            throw new Exception("结论无故障应为绿色加粗醒目显示，实际 " + okFg);
                        dr.Select(dr.Text.IndexOf("绿详情", StringComparison.Ordinal), 3);
                        if (dr.SelectionBackColor.ToArgb() != okBg.ToArgb())
                            throw new Exception("绿结论详情行应继承绿色底色");
                        dr.Clear();
                        appendDiagColorMi.Invoke(f, new object[] { "── 结论 ──\r\n  [· INFO] 橘结论\r\n            橘详情\r\n" });
                        dr.Select(dr.Text.IndexOf("橘结论", StringComparison.Ordinal), 3);
                        if (dr.SelectionColor.ToArgb() != warnFg.ToArgb() || dr.SelectionBackColor.ToArgb() != warnBg.ToArgb() ||
                            !dr.SelectionFont.Bold)
                            throw new Exception("结论仅非故障提示应为橘色加粗醒目显示，实际 " + dr.SelectionColor);
                        dr.Select(dr.Text.IndexOf("橘详情", StringComparison.Ordinal), 3);
                        if (dr.SelectionBackColor.ToArgb() != warnBg.ToArgb())
                            throw new Exception("橘结论详情行应继承橘色底色");
                        dr.Clear();
                        appendDiagColorMi.Invoke(f, new object[] { "── 结论 ──\r\n  [! WARN] 红结论\r\n            红详情\r\n" });
                        dr.Select(dr.Text.IndexOf("红结论", StringComparison.Ordinal), 3);
                        if (dr.SelectionColor.ToArgb() != failFg.ToArgb() || dr.SelectionBackColor.ToArgb() != failBg.ToArgb() ||
                            !dr.SelectionFont.Bold)
                            throw new Exception("结论有故障应为红色加粗醒目显示，实际 " + dr.SelectionColor);
                        dr.Select(dr.Text.IndexOf("红详情", StringComparison.Ordinal), 3);
                        if (dr.SelectionBackColor.ToArgb() != failBg.ToArgb())
                            throw new Exception("红结论详情行应继承红色底色");
                        dr.Clear();
                    }
                    Check("rbModeNup", true);
                    Check("rowNupSource", true);
                    Check("rowFolderSource", false);
                    Check("packOpts", false);
                    CheckHeight("rowPackOpts", 0);
                    Check("chkBackup", true);
                    CheckHeight("rowBackup", 22);
                    Check("btnApply", true);
                    Check("btnApplyCancel", true);
                    Check("btnPack", false);
                    Check("btnPackCancel", false);
                    if (((System.Windows.Forms.Button)F("btnApply")).Height != 23)
                        throw new Exception("按钮行被压缩，应用按钮高度不为 23");
                    if (!((System.Windows.Forms.TextBox)F("txtOutput")).Enabled)
                        throw new Exception("默认 NUP 方式输出路径应可编辑");
                    // 切到「游戏文件夹」
                    ((System.Windows.Forms.RadioButton)F("rbModeFolder")).Checked = true;
                    Check("rowNupSource", false);
                    Check("rowFolderSource", true);
                    Check("packOpts", true);
                    CheckHeight("rowPackOpts", 26);
                    Check("chkBackup", false);
                    CheckHeight("rowBackup", 0);
                    Check("chkSaveIconCopy", true);
                    Check("btnApply", false);
                    Check("btnApplyCancel", false);
                    Check("btnPack", true);
                    Check("btnPackCancel", true);
                    // 压制选项下拉框左端与所有文本框左端严格对齐（用父容器坐标，避开 TextBox.PointToScreen 的 2px 边框补偿）
                    var cmb = (System.Windows.Forms.ComboBox)F("cmbPackLevel");
                    var nameBox = (System.Windows.Forms.TextBox)F("txtName");
                    int cmbX = cmb.Parent.PointToScreen(new System.Drawing.Point(cmb.Left, 0)).X;
                    int boxX = nameBox.Parent.PointToScreen(new System.Drawing.Point(nameBox.Left, 0)).X;
                    if (cmbX != boxX) throw new Exception($"压制选项下拉框未与文本框左端对齐: combo={cmbX}, text={boxX}");
                    foreach (int h in basicStack.GetRowHeights())
                        if (h < 0) throw new Exception($"文件夹方式存在被压缩的行高 {h}");
                    var txtOut = (System.Windows.Forms.TextBox)F("txtOutput");
                    if (!txtOut.Enabled || txtOut.ForeColor != System.Drawing.Color.Gray)
                        throw new Exception("切到文件夹方式后输出路径应可编辑且为占位");
                    string tmp = Path.Combine(Path.GetTempPath(), "nup-ui-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(Path.Combine(tmp, "base"));
                    try
                    {
                        typeof(Form1).GetMethod("InspectFolder", flags).Invoke(f, new object[] { tmp });
                        Check("btnPack", true);
                        Check("btnApply", false);
                        string wantOut = Path.Combine(Path.GetDirectoryName(tmp), Path.GetFileName(tmp) + ".nup");
                        if (txtOut.Text != wantOut) throw new Exception("文件夹方式输出建议应为 " + wantOut + "，实际 " + txtOut.Text);
                    }
                    finally { Directory.Delete(tmp, true); }
                    // 切回「NUP 文件」
                    ((System.Windows.Forms.RadioButton)F("rbModeNup")).Checked = true;
                    Check("rowNupSource", true);
                    Check("packOpts", false);
                    Check("chkBackup", true);
                    Check("btnApply", true);
                    Check("btnApplyCancel", true);
                    Check("btnPack", false);

                    // 1) 标签列宽合理，所有文本框左端对齐
                    int labelW = (int)typeof(Form1).GetField("LabelW", flags | System.Reflection.BindingFlags.Static).GetValue(null);
                    if (labelW < 60 || labelW > 95) throw new Exception($"标签列宽不合理: {labelW}");
                    foreach (string boxName in new[] { "txtNup", "txtArcFolder", "txtName", "txtPublisher", "txtVersion",
                                                       "txtIcon", "txtOutput", "txtTitleId", "txtPkgVersion", "txtKind", "txtFlags" })
                    {
                        var box = (System.Windows.Forms.TextBox)F(boxName);
                        var row = (System.Windows.Forms.TableLayoutPanel)box.Parent;
                        if (row.GetColumn(box) != 1 || box.Left != labelW)
                            throw new Exception($"{boxName} 左端未与标签列对齐: left={box.Left}, labelW={labelW}");
                    }
                    // 2) 「备份原文件」紧随输出路径所在 main 行下方
                    int mainRow = basicStack.GetRow(basicStack.Controls[2]);
                    int backupRow = basicStack.GetRow((Control)F("chkBackup"));
                    if (backupRow != mainRow + 1) throw new Exception($"备份选项应在输出路径下方: main={mainRow}, backup={backupRow}");
                    // 「在本地保存图标文件副本」默认勾选、两种模式可见、左端与标签对齐
                    var saveIcon = (System.Windows.Forms.CheckBox)F("chkSaveIconCopy");
                    if (!saveIcon.Checked || !saveIcon.Visible) throw new Exception("本地保存图标副本选项应默认勾选且可见");
                    int saveIconRow = basicStack.GetRow(saveIcon);
                    if (saveIconRow != basicStack.GetRow((Control)F("packOpts")) + 1)
                        throw new Exception("本地保存图标副本选项应位于备份/压制选项下方");
                    int saveIconX = saveIcon.PointToScreen(new System.Drawing.Point(saveIcon.Padding.Left, 0)).X;
                    int labelX0 = ((System.Windows.Forms.TextBox)F("txtName")).Parent.PointToScreen(System.Drawing.Point.Empty).X;
                    if (saveIconX != labelX0) throw new Exception($"本地保存图标副本选项左端未对齐: {saveIconX}/{labelX0}");
                    // 3) 功能按钮组水平居中
                    var applyBar = (System.Windows.Forms.TableLayoutPanel)((Control)F("btnLookup")).Parent.Parent;
                    var btnGroup = applyBar.Controls[0];
                    int delta = Math.Abs((btnGroup.Left + btnGroup.Width / 2) - applyBar.Width / 2);
                    if (delta > 2) throw new Exception($"功能按钮组未水平居中，偏差 {delta}px");
                    var lookup = (System.Windows.Forms.Button)F("btnLookup");
                    var apply = (System.Windows.Forms.Button)F("btnApply");
                    var applyCancel = (System.Windows.Forms.Button)F("btnApplyCancel");
                    if (!(lookup.Left < apply.Left && apply.Left < applyCancel.Left))
                        throw new Exception("按钮顺序应为 查询 / 应用 / 取消");
                    // 4) 黑底日志只在第一个子页
                    var logPanel = ((Control)F("txtLog")).Parent;
                    if (subTabs.TabPages[0].Controls.Count != 2 || !subTabs.TabPages[0].Controls.Contains(logPanel))
                        throw new Exception("黑底日志框应只位于第一个子页");
                    int gapToLog = logPanel.PointToScreen(System.Drawing.Point.Empty).Y
                                 - applyBar.PointToScreen(new System.Drawing.Point(0, applyBar.Height)).Y;
                    if (Math.Abs(gapToLog - 10) > 1)
                        throw new Exception($"按钮行距日志框上沿应约 10px，实际 {gapToLog}px");
                    for (int i = 1; i < subTabs.TabPages.Count; i++)
                        if (subTabs.TabPages[i].Controls.Contains(logPanel))
                            throw new Exception($"第 {i + 1} 个子页不应显示黑底日志框");
                    // 5) 解包页取消按钮在左、开始解包在右，整体居中
                    var arcStack = (System.Windows.Forms.TableLayoutPanel)topTabs.TabPages[1].Controls[0];
                    var arcExtract = (System.Windows.Forms.Button)F("btnArcExtract");
                    var arcCancel = (System.Windows.Forms.Button)F("btnArcCancel");
                    if (arcExtract.Parent != arcCancel.Parent || !(arcExtract.Left < arcCancel.Left))
                        throw new Exception("解包按钮应为「开始解包」在左、「取消解包」在右");
                    var arcGroup = arcExtract.Parent;
                    int arcDelta = Math.Abs((arcGroup.Left + arcGroup.Width / 2) - arcGroup.Parent.Width / 2);
                    if (arcDelta > 2) throw new Exception($"解包按钮组未水平居中，偏差 {arcDelta}px");
                    // 6) 源路径行与下方编辑区左右对齐
                    var srcTxt = (System.Windows.Forms.TextBox)F("txtNup");
                    var nameTxt = (System.Windows.Forms.TextBox)F("txtName");
                    var srcBrowse = (System.Windows.Forms.Button)srcTxt.Parent.Controls[2];
                    var iconTxt = (System.Windows.Forms.TextBox)F("txtIcon");
                    var iconBrowse = (System.Windows.Forms.Button)iconTxt.Parent.Controls[2];
                    int srcLeft = srcTxt.Parent.Left + srcTxt.Left;
                    int nameLeft = nameTxt.Parent.Left + nameTxt.Left;
                    int srcRight = srcTxt.Parent.Left + srcBrowse.Left + srcBrowse.Width;
                    int iconRight = iconTxt.Parent.Left + iconBrowse.Left + iconBrowse.Width;
                    if (srcLeft != nameLeft || srcRight != iconRight)
                        throw new Exception($"源路径行未与下方编辑区对齐: 左 {srcLeft}/{nameLeft}，右 {srcRight}/{iconRight}");
                    // 备份选项与压制选项左端与上方编辑区标签左端对齐
                    int labelX = nameTxt.Parent.PointToScreen(System.Drawing.Point.Empty).X;
                    var chk = (Control)F("chkBackup");
                    var pack = (Control)F("packOpts");
                    int chkX = chk.PointToScreen(new System.Drawing.Point(chk.Padding.Left, 0)).X;
                    int packX = pack.PointToScreen(new System.Drawing.Point(pack.Padding.Left, 0)).X;
                    if (chkX != labelX || packX != labelX)
                        throw new Exception($"备份/压制选项左端未对齐: 期望 {labelX}，实际 chk={chkX} pack={packX}");
                    // 7) 按钮行与上方可见控件之间留出约 10px 间距（6px 行高 + 4px 下边距）
                    int applyRow = basicStack.GetRow(applyBar);
                    int gap = basicStack.GetRowHeights()[applyRow - 1];
                    if (gap < 6 || gap > 12) throw new Exception($"按钮行上方间距应约 10px，实际 {gap}px");
                    // 8) 解包页标题无多余装饰符号
                    var firstLabel = (System.Windows.Forms.Label)arcStack.Controls[0];
                    if (firstLabel.Text.StartsWith("──") || !firstLabel.Text.StartsWith("解包："))
                        throw new Exception("解包页标题不应带「──」前缀: " + firstLabel.Text);
                    // 9) 解包页 pkg 列表高度应能容纳 8 行
                    var arcPkgs = (System.Windows.Forms.CheckedListBox)F("lstArcPkgs");
                    if (arcPkgs.Height < arcPkgs.ItemHeight * 8 + 4)
                        throw new Exception($"解包页 pkg 列表不足 8 行或末行余量不足: Height={arcPkgs.Height}, ItemHeight={arcPkgs.ItemHeight}");
                    // 10) 右上角语言下拉框与中英实时切换（标题保持中文）
                    var cmbLang = (System.Windows.Forms.ComboBox)F("cmbLang");
                    if (cmbLang == null || cmbLang.Items.Count != 3 ||
                        cmbLang.Items[0].ToString() != "中文" || cmbLang.Items[1].ToString() != "English" ||
                        cmbLang.Items[2].ToString() != L10n.T("跟随系统"))
                        throw new Exception("右上角语言下拉框应含 中文 / English / 跟随系统 三项");
                    if (cmbLang.Tag as string != "L10N_LOCK" || cmbLang.Parent != f ||
                        cmbLang.Dock != System.Windows.Forms.DockStyle.None ||
                        cmbLang.Anchor != (System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right) ||
                        cmbLang.Top > 6 || cmbLang.Height != 22 || f.ClientSize.Width - cmbLang.Right > 12 ||
                        f.Controls[0] != cmbLang)
                        throw new Exception($"语言下拉框应悬浮于窗体最上层右上角（Top|Right 锚定、高 22、不占额外高度）且自身不翻译: 实际高 {cmbLang.Height}");
                    int oldTab = topTabs.SelectedIndex;
                    for (int ti = 0; ti < topTabs.TabPages.Count; ti++)
                    {
                        topTabs.SelectedIndex = ti;
                        if (!cmbLang.Visible || f.Controls[0] != cmbLang)
                            throw new Exception("切换顶层页签后语言下拉框不应被遮挡或隐藏");
                    }
                    topTabs.SelectedIndex = oldTab;
                    string titleBefore = f.Text;
                    if (L10n.T("就绪") != "就绪") throw new Exception("默认应为中文");
                    cmbLang.SelectedIndex = 1;
                    if (L10n.Lang != "en" || L10n.T("就绪") != "Ready") throw new Exception("切换英文未生效");
                    if (f.Text != titleBefore) throw new Exception("程序标题应始终保持中文");
                    if (topTabs.TabPages[2].Text != "Game Diagnostics & Repair" || cmbLang.Items[2].ToString() != "Auto")
                        throw new Exception("页签或「跟随系统」项未切换英文: " + topTabs.TabPages[2].Text);
                    // 英文重组结论同样：建议处理橘色、无需关注绿色
                    var appendOrderEn = typeof(Form1).GetMethod("AppendOrder",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var ordEn = (System.Windows.Forms.RichTextBox)F("txtOrderReport");
                    ordEn.Clear();
                    appendOrderEn.Invoke(f, new object[] { L10n.T("【结论】建议重组以将 TOC 前置到标准位置") });
                    ordEn.Select(0, L10n.T("【结论】").Length);
                    if (ordEn.SelectionColor.ToArgb() != System.Drawing.Color.FromArgb(255, 184, 92).ToArgb())
                        throw new Exception("英文建议处理结论应为橘色醒目显示，实际 " + ordEn.SelectionColor);
                    ordEn.Clear();
                    appendOrderEn.Invoke(f, new object[] { L10n.T("【结论】不需要文件重组") });
                    ordEn.Select(0, L10n.T("【结论】").Length);
                    if (ordEn.SelectionColor.ToArgb() != System.Drawing.Color.FromArgb(110, 224, 140).ToArgb())
                        throw new Exception("英文无需关注结论应为绿色，实际 " + ordEn.SelectionColor);
                    if (apply.Text != "Apply (Modify Game Info)")
                        throw new Exception("按钮未切换英文: " + apply.Text);
                    // 存档/缓存 MiB 输入框的 ToolTip：中英均含含义、取值范围与建议值
                    var nacpTip = (System.Windows.Forms.ToolTip)F("nacpTip");
                    var saveBox = (System.Windows.Forms.TextBox)F("txtDiagSaveMiB");
                    var cacheBox = (System.Windows.Forms.TextBox)F("txtDiagCacheMiB");
                    if (nacpTip == null || saveBox == null || cacheBox == null ||
                        !System.Text.RegularExpressions.Regex.IsMatch(nacpTip.GetToolTip(saveBox), @"含义|Meaning") ||
                        !System.Text.RegularExpressions.Regex.IsMatch(nacpTip.GetToolTip(saveBox), @"取值范围|Range") ||
                        !System.Text.RegularExpressions.Regex.IsMatch(nacpTip.GetToolTip(saveBox), @"建议值|Recommended") ||
                        !nacpTip.GetToolTip(saveBox).Contains("0x3080") ||
                        !nacpTip.GetToolTip(saveBox).Contains("8192") ||
                        !nacpTip.GetToolTip(saveBox).Contains("512") ||
                        !nacpTip.GetToolTip(cacheBox).Contains("0x3170") ||
                        !nacpTip.GetToolTip(cacheBox).Contains("1024"))
                        throw new Exception("存档/缓存输入框 ToolTip 缺少含义、取值范围或建议值");
                    if (System.Text.RegularExpressions.Regex.IsMatch(nacpTip.GetToolTip(saveBox), "[\\u4e00-\\u9fff]") ||
                        System.Text.RegularExpressions.Regex.IsMatch(nacpTip.GetToolTip(cacheBox), "[\\u4e00-\\u9fff]"))
                        throw new Exception("英文模式下存档/缓存 ToolTip 残留中文: SAVE=" + nacpTip.GetToolTip(saveBox).Replace("\n", " | ") + "  CACHE=" + nacpTip.GetToolTip(cacheBox).Replace("\n", " | "));
                    // 英文模式下语言名、NACP 说明、容器页高危警示均不得残留中文（切换语言后实时刷新）
                    var enLangs = (System.Windows.Forms.DataGridView)F("dgvLangs");
                    var enFields = (System.Windows.Forms.DataGridView)F("dgvFields");
                    var enWarn = ((System.Windows.Forms.TableLayoutPanel)((System.Windows.Forms.TabControl)F("editTabs")).TabPages[3].Controls[0]).Controls[0];
                    if (enLangs.Rows[0].Cells[0].Value.ToString() != "en-US American English")
                        throw new Exception("英文模式下语言列未翻译: " + enLangs.Rows[0].Cells[0].Value);
                    if (System.Text.RegularExpressions.Regex.IsMatch(enFields.Rows[0].Cells[4].Value.ToString(), "[\\u4e00-\\u9fff]") ||
                        !enFields.Rows[0].Cells[4].Value.ToString().Contains("All zeros"))
                        throw new Exception("英文模式下 NACP 说明列未翻译: " + enFields.Rows[0].Cells[4].Value);
                    if (System.Text.RegularExpressions.Regex.IsMatch(enWarn.Text, "[\\u4e00-\\u9fff]") ||
                        !enWarn.Text.Contains("High risk") || !enWarn.Text.Contains("Blank = no change"))
                        throw new Exception("英文模式下高危警示残留中文: " + enWarn.Text.Replace("\n", " | "));
                    // 全控件扫描：英文模式下除程序标题与语言下拉框外，界面文本与表格单元格均不得残留中文
                    var logBox = (Control)F("txtLog");
                    void ScanZh(Control root)
                    {
                        if (root.Tag as string != "L10N_LOCK" && root != f && root != logBox &&
                            System.Text.RegularExpressions.Regex.IsMatch(root.Text ?? "", "[\\u4e00-\\u9fff]"))
                            throw new Exception("英文模式控件残留中文: " + root.GetType().Name + " " + root.Name +
                                (root is System.Windows.Forms.ComboBox ccb ? " items=[" + string.Join(" / ", ccb.Items.Cast<object>()) + "]" : "") +
                                " = " + root.Text.Replace("\n", " | "));
                        if (root is System.Windows.Forms.ComboBox cb)
                            foreach (var it in cb.Items)
                                if (it is string s && s != "中文" && System.Text.RegularExpressions.Regex.IsMatch(s, "[\\u4e00-\\u9fff]"))
                                    throw new Exception("英文模式下拉框残留中文: " + s);
                        if (root is System.Windows.Forms.DataGridView dg)
                            foreach (System.Windows.Forms.DataGridViewRow row in dg.Rows)
                                foreach (System.Windows.Forms.DataGridViewCell cell in row.Cells)
                                    if (cell.Value is string cs && System.Text.RegularExpressions.Regex.IsMatch(cs, "[\\u4e00-\\u9fff]"))
                                        throw new Exception("英文模式表格残留中文: " + dg.Name + " = " + cs);
                        foreach (Control ch in root.Controls) ScanZh(ch);
                    }
                    ScanZh(f);
                    cmbLang.SelectedIndex = 0;
                    if (L10n.Lang != "zh" || topTabs.TabPages[2].Text != "游戏诊断与修复" ||
                        apply.Text != "应用（修改游戏信息）" ||
                        cmbLang.Items[2].ToString() != "跟随系统" ||
                        !nacpTip.GetToolTip(saveBox).Contains("含义：") ||
                        !nacpTip.GetToolTip(cacheBox).Contains("建议值：") ||
                        enLangs.Rows[0].Cells[0].Value.ToString() != "en-US 美式英语" ||
                        !enFields.Rows[0].Cells[4].Value.ToString().Contains("多数真机包全 0") ||
                        !enWarn.Text.Contains("⚠ 高危：改 title_id"))
                        throw new Exception("切回中文未恢复（含 ToolTip、语言列、NACP 说明、高危警示）");
                    // 切到「跟随系统」：按操作系统 UI 语言自动判定并刷新界面
                    cmbLang.SelectedIndex = 2;
                    string sysLang = L10n.DetectSystemLang();
                    if (!L10n.Auto || L10n.Lang != sysLang)
                        throw new Exception("跟随系统未生效: Auto=" + L10n.Auto + ", Lang=" + L10n.Lang + ", 系统=" + sysLang);
                    if (topTabs.TabPages[2].Text != (sysLang == "zh" ? "游戏诊断与修复" : "Game Diagnostics & Repair"))
                        throw new Exception("跟随系统后界面语言与系统判定不一致");
                    Console.WriteLine("PASS: 顶层四页（游戏诊断与修复、游戏文件重组独立，无估算按钮）+ 内部 4 子页；标签对齐/源行对齐/备份位置/按钮居中与留白/日志仅首页/解包按钮与标题/8 行 pkg 列表/中英切换、跟随系统与标题保持中文均正确");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-l10n")
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "nup_l10n_" + Guid.NewGuid().ToString("N") + ".nup");
                    string cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NupEditor", "lang.txt");
                    string origCfg = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : null;
                    var origUi = System.Globalization.CultureInfo.CurrentUICulture;
                    BuildMinimalNup(tmp);
                    try
                    {
                        L10n.SetLang("zh");
                        var zhRep = NupDiagnostics.Run(tmp);
                        if (!zhRep.Lines.Any(x => x.Contains("NUP 完整性诊断")) ||
                            !zhRep.Lines.Any(x => x.Contains("结构校验未通过")))
                            throw new Exception("中文诊断输出异常:\n" + string.Join("\n", zhRep.Lines));
                        L10n.SetLang("en");
                        var enRep = NupDiagnostics.Run(tmp);
                        if (!enRep.Lines.Any(x => x.Contains("NUP Integrity Diagnostics")) ||
                            !enRep.Lines.Any(x => x.Contains("Structure verification failed")) ||
                            enRep.Lines.Any(x => System.Text.RegularExpressions.Regex.IsMatch(x, "[\\u4e00-\\u9fff]")))
                            throw new Exception("英文诊断输出异常或残留中文:\n" + string.Join("\n", enRep.Lines));
                        if (L10n.T("NUP 管理器 v1.0.5  2026-12-30") != "NUP 管理器 v1.0.5  2026-12-30")
                            throw new Exception("标题不应随语言翻译");
                        // 系统语言自动判定：无用户选择时按 CurrentUICulture；手动选择优先；跟随系统清除记录
                        if (File.Exists(cfgPath)) File.Delete(cfgPath);
                        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("zh-CN");
                        L10n.Init();
                        if (L10n.Lang != "zh" || !L10n.Auto || L10n.T("就绪") != "就绪")
                            throw new Exception("中文系统环境未自动选择中文");
                        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
                        L10n.Init();
                        if (L10n.Lang != "en" || !L10n.Auto || L10n.T("就绪") != "Ready")
                            throw new Exception("英文系统环境未自动选择英文");
                        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("zh-CN");
                        L10n.SetLang("en");
                        L10n.Init();
                        if (L10n.Lang != "en" || L10n.Auto || L10n.T("就绪") != "Ready")
                            throw new Exception("用户手动选择应优先于系统语言");
                        L10n.UseSystemLang();
                        L10n.Init();
                        if (L10n.Lang != "zh" || !L10n.Auto || File.Exists(cfgPath))
                            throw new Exception("跟随系统应恢复按系统语言判定并清除手动记录");
                        // 英文界面优先显示英文游戏名（PR #1 移植）：LanguagePreference 与 Resolve / TLV0009 随语言切换
                        var nacp = new byte[NupCore.NacpSize];
                        nacp[NupCore.NacpTitlesFormat] = 0;
                        void SetTitle(int slot, string name, string pub)
                        {
                            int e = slot * 0x300;
                            var nb = System.Text.Encoding.UTF8.GetBytes(name);
                            var pb = System.Text.Encoding.UTF8.GetBytes(pub ?? "");
                            nb.CopyTo(nacp, e);
                            pb.CopyTo(nacp, e + 0x200);
                        }
                        SetTitle(0, "Super Mario Bros.", "Nintendo");
                        SetTitle(14, "超级马力欧", "任天堂");
                        var stx = new NupCore.NupStructure();
                        stx.Pkgs.Add(new NupCore.NupPkgMeta { Index = 0, Nacp = nacp });
                        stx.BaseIndex = 0; stx.NewestIndex = 0;
                        L10n.Lang = "zh";
                        if (NupCore.LanguagePreference[0] != 14 || NupCore.LanguagePreference[1] != 13)
                            throw new Exception("中文界面应优先简中/繁中名称槽");
                        var zhResolved = NupCore.Resolve(stx);
                        if (zhResolved.NameSlot != 14 || zhResolved.Name != "超级马力欧")
                            throw new Exception("中文界面未优先显示中文游戏名: slot=" + zhResolved.NameSlot + " name=" + zhResolved.Name);
                        L10n.Lang = "en";
                        if (NupCore.LanguagePreference[0] != 0 || NupCore.LanguagePreference[1] != 1)
                            throw new Exception("英文界面应优先英语名称槽");
                        var enResolved = NupCore.Resolve(stx);
                        if (enResolved.NameSlot != 0 || enResolved.Name != "Super Mario Bros.")
                            throw new Exception("英文界面未优先显示英文游戏名: slot=" + enResolved.NameSlot + " name=" + enResolved.Name);
                        if (L10n.T("按 Title ID 查询") != "Look up by Title ID" ||
                            L10n.T("已填入语言页 {0} 个语言槽的官方名称", 16) != "Filled 16 official language slots on the Languages page.")
                            throw new Exception("PR #1 采纳的译文未生效");
                        // TLV 0009 本地化名称同样随界面语言选择
                        var stLoc = new NupCore.NupStructure();
                        var pmLoc = new NupCore.NupPkgMeta { Index = 0 };
                        pmLoc.LocalizedNames = new List<NupCore.LocalizedEntry>
                        {
                            new NupCore.LocalizedEntry { Tag = "en-us", Value = System.Text.Encoding.UTF8.GetBytes("English Title") },
                            new NupCore.LocalizedEntry { Tag = "zh-cn", Value = System.Text.Encoding.UTF8.GetBytes("中文标题") },
                        };
                        stLoc.Pkgs.Add(pmLoc); stLoc.BaseIndex = 0; stLoc.NewestIndex = 0;
                        if (NupCore.Resolve(stLoc).Name != "English Title")
                            throw new Exception("英文界面 TLV0009 未优先英文名称");
                        L10n.Lang = "zh";
                        if (NupCore.Resolve(stLoc).Name != "中文标题")
                            throw new Exception("中文界面 TLV0009 未优先中文名称");
                        Console.WriteLine("PASS: 中英双语诊断报告（无中文残留）+ 标题保持中文 + 词典占位符校验 + 启动自动判定系统语言/手动优先/跟随系统 + 英文界面优先英文游戏名 + PR 译文采纳");
                    }
                    finally
                    {
                        System.Globalization.CultureInfo.CurrentUICulture = origUi;
                        if (origCfg == null) { if (File.Exists(cfgPath)) File.Delete(cfgPath); }
                        else File.WriteAllText(cfgPath, origCfg);
                        L10n.Init();
                        if (File.Exists(tmp)) File.Delete(tmp);
                    }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-sync-paths")
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "nup_sync_" + Guid.NewGuid().ToString("N") + ".nup");
                    BuildMinimalNup(tmp);
                    try
                    {
                        using var f = new Form1();
                        f.Show();
                        System.Windows.Forms.Application.DoEvents();
                        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                        object F(string name) => typeof(Form1).GetField(name, flags).GetValue(f);
                        typeof(Form1).GetMethod("SetDiagNup", flags).Invoke(f, new object[] { tmp });
                        typeof(Form1).GetMethod("SetArchiveNup", flags).Invoke(f, new object[] { tmp });
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        while ((bool)F("busy") && sw.ElapsedMilliseconds < 5000)
                        { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        string expectedOut = Path.Combine(Path.GetDirectoryName(tmp), Path.GetFileNameWithoutExtension(tmp) + "-extracted");
                        if (((System.Windows.Forms.TextBox)F("txtDiagNup")).Text != tmp) throw new Exception("诊断页未同步路径");
                        if (((System.Windows.Forms.TextBox)F("txtArcNup")).Text != tmp) throw new Exception("解包页未同步路径");
                        var outBox = (System.Windows.Forms.TextBox)F("txtArcOutDir");
                        if (outBox.Text != expectedOut) throw new Exception("解包输出目录未自动更新: " + outBox.Text);
                        var arcLog = ((System.Windows.Forms.TextBox)F("txtArcLog")).Text;
                        if (!arcLog.Contains("只读解析 NUP 结构"))
                            throw new Exception("解包页未自动触发读取结构: " + arcLog);
                        typeof(Form1).GetField("arcAutoOutDir", flags).SetValue(f, null);
                        outBox.Text = @"D:\my-custom-extract";
                        typeof(Form1).GetMethod("SetArchiveNup", flags).Invoke(f, new object[] { tmp });
                        sw.Restart();
                        while ((bool)F("busy") && sw.ElapsedMilliseconds < 5000)
                        { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        if (outBox.Text != @"D:\my-custom-extract") throw new Exception("手动输出目录被覆盖: " + outBox.Text);
                        Console.WriteLine("PASS: NUP 路径同步到解包页与诊断页；自动建议输出目录、自动触发读取结构、手动输出目录不被覆盖");
                    }
                    finally { if (File.Exists(tmp)) File.Delete(tmp); }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-titleid-derive")
                {
                    void Derive(ulong tid, bool wantOk, ulong wantBase)
                    {
                        bool ok = TitleIdLookup.TryDeriveBaseTitleId(tid, out ulong b);
                        if (ok != wantOk || (wantOk && b != wantBase))
                            throw new Exception($"Title ID 派生错误: {tid:X16} -> ok={ok}, base={b:X16}");
                    }
                    Derive(0x0400E95004038001UL, true, 0x0100E95004038000UL);
                    Derive(0x0400E95004038801UL, true, 0x0100E95004038000UL);
                    Derive(0x0500E95004038002UL, true, 0x0100E95004038000UL);
                    Derive(0x0100E95004038000UL, false, 0);
                    Derive(0x0400E95004038000UL, false, 0);
                    Console.WriteLine("PASS: 更新/DLC Title ID 回退到游戏本体 Title ID 的派生规则正确");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-gb-title")
                {
                    var parse = typeof(TitleIdLookup).GetMethod("ParseOfficialPage",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    string Name(object o) => (string)o.GetType().GetField("Name").GetValue(o);
                    string GbPage(string extra) => "<html><head>"
                        + "<title>Xenoblade Chronicles 2 | Nintendo Switch games | Games | Nintendo UK</title>"
                        + "<meta itemprop=\"name\" property=\"og:title\" content=\"Search for the ultimate paradise, Elysium, in Xenoblade Chronicles 2\">"
                        + "<meta name=\"twitter:title\" content=\"Search for the ultimate paradise, Elysium, in Xenoblade Chronicles 2\">"
                        + extra + "</head><body><h1>{{ pageTitle }}</h1><h1>Xenoblade Chronicles 2</h1></body></html>";
                    string n1 = Name(parse.Invoke(null, new object[] { GbPage("") }));
                    if (n1 != "Xenoblade Chronicles 2")
                        throw new Exception("GB 商店应取 <title>/<h1> 的真实游戏名，而非 og:title 宣传语: " + n1);
                    string n2 = Name(parse.Invoke(null, new object[] {
                        GbPage("").Replace("<title>Xenoblade Chronicles 2 | Nintendo Switch games | Games | Nintendo UK</title>", "") }));
                    if (n2 != "Xenoblade Chronicles 2")
                        throw new Exception("无 <title> 时应过滤宣传语并回退到 <h1>: " + n2);
                    string n3 = Name(parse.Invoke(null, new object[] {
                        "<html><head><meta property=\"og:title\" content=\"Journey to the Savage Planet - Nintendo Official Site\"></head></html>" }));
                    if (n3 != "Journey to the Savage Planet")
                        throw new Exception("正常 og:title 不应被误判为宣传语: " + n3);
                    Console.WriteLine("PASS: GB 商店宣传语过滤，正确提取游戏名且不影响正常 og:title");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-lookup")
                {
                    ulong tid = args.Length >= 2 ? Convert.ToUInt64(args[1], 16) : 0x04009B802881A000UL;
                    var r = TitleIdLookup.QueryOfficial(tid, s => Console.WriteLine("  " + s));
                    Console.WriteLine($"OfficialOk={r.OfficialOk} name={string.Join("/", r.OfficialNames)} " +
                        $"publisher={r.Official.Publisher} nsuid={r.Official.NsuId} " +
                        $"icon={(r.Official.IconJpeg == null ? 0 : r.Official.IconJpeg.Length)}B ({r.Official.IconSource}) " +
                        $"sources={string.Join("+", r.Official.Sources)}");
                    if (args.Length >= 2) return 0;
                    if (r.Official.Publisher != "Nicalis") throw new Exception("发行商缺失或不对");
                    if (r.Official.NsuId != "70010000126905") throw new Exception("nsuid 缺失或不对");
                    if (r.Official.IconJpeg == null) throw new Exception("官方方图缺失");
                    Console.WriteLine("PASS: 官方商店精确匹配补齐发行商 / nsuid / 官方方图");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-validate")
                {
                    var existing = new string[16];
                    existing[0] = "English Name";
                    // 勾选 0(有当前名) + 14(无名字) → 应报缺 zh-CN，发行商留空不算错
                    var opt = new NupCore.WriteOptions
                    {
                        EnforceSupportedLangNames = true,
                        SupportedLanguages = (1u << 0) | (1u << 14),
                        ExistingLangNames = existing,
                    };
                    var errs = NupCore.ValidateOptions(opt);
                    if (errs.Count != 1 || !errs[0].Contains("zh-CN")) throw new Exception("应报缺 zh-CN 游戏名: " + string.Join("; ", errs));
                    Console.WriteLine("PASS: 勾选支持但缺名被拦下（zh-CN）");
                    // 填入新名字后通过，发行商为空仍通过
                    opt.LangNames = new string[16];
                    opt.LangNames[14] = "中文名";
                    errs = NupCore.ValidateOptions(opt);
                    if (errs.Count != 0) throw new Exception("填名后应通过: " + string.Join("; ", errs));
                    Console.WriteLine("PASS: 填名后通过，发行商可留空");
                    // 统一游戏名覆盖所有语言槽
                    opt.LangNames = null;
                    opt.NewName = "统一游戏名";
                    errs = NupCore.ValidateOptions(opt);
                    if (errs.Count != 0) throw new Exception("统一游戏名应通过: " + string.Join("; ", errs));
                    Console.WriteLine("PASS: 基础信息统一游戏名覆盖通过");
                    // 纯空格 / 过长视为无效
                    opt.NewName = null;
                    opt.LangNames = new string[16];
                    opt.LangNames[14] = "   ";
                    errs = NupCore.ValidateOptions(opt);
                    if (errs.Count != 1) throw new Exception("纯空格应无效");
                    opt.LangNames[14] = new string('中', 300);
                    errs = NupCore.ValidateOptions(opt);
                    if (errs.Count == 0) throw new Exception("超长名字应无效");
                    Console.WriteLine("PASS: 纯空格与超长名字被拦下");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-archive")
                {
                    string root = Path.Combine(Path.GetTempPath(), "nup_arch_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    string srcDir = Path.Combine(root, "src");
                    string outDir = Path.Combine(root, "extracted");
                    string nup = Path.Combine(root, "packed.nup");
                    string nup2 = Path.Combine(root, "repacked.nup");
                    try
                    {
                        Directory.CreateDirectory(Path.Combine(srcDir, "base", "exefs"));
                        Directory.CreateDirectory(Path.Combine(srcDir, "base", "romfs", "data"));
                        Directory.CreateDirectory(Path.Combine(srcDir, "base", "control"));
                        var rnd = new Random(42);
                        byte[] incompressible = new byte[300000]; rnd.NextBytes(incompressible);
                        byte[] compressible = Enumerable.Range(0, 200000).Select(i => (byte)(i % 37)).ToArray();
                        byte[] nacp = new byte[0x4000];
                        byte[] title = System.Text.Encoding.UTF8.GetBytes("Archive RoundTrip");
                        title.CopyTo(nacp, 0);
                        System.Text.Encoding.ASCII.GetBytes("1.0.0").CopyTo(nacp, 0x3060);
                        byte[] icon = new byte[4096]; icon[0] = 0xFF; icon[1] = 0xD8; icon[2] = 0xFF;
                        var files = new Dictionary<string, byte[]>
                        {
                            ["base/exefs/main"] = incompressible,
                            ["base/exefs/main.npdm"] = System.Text.Encoding.ASCII.GetBytes("NPDM"),
                            ["base/romfs/data/a.bin"] = compressible,
                            ["base/romfs/data/b.bin"] = compressible, // 应与 a.bin 共享同一 extent
                            ["base/romfs/big.bin"] = incompressible,  // 重复 + 不可压缩
                            ["base/control/control.nacp"] = nacp,
                            ["base/control/icon.jpg"] = icon,
                        };
                        foreach (var kv in files)
                            File.WriteAllBytes(Path.Combine(srcDir, kv.Key.Replace('/', Path.DirectorySeparatorChar)), kv.Value);
                        string manifest = "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"04009B802881A000\",\"version\":0,\"kind\":0,\"flags\":0,\"metadata\":[[2,\"" +
                            Convert.ToBase64String(nacp) + "\"],[3,\"" + Convert.ToBase64String(icon) + "\"]]}]}";
                        File.WriteAllText(Path.Combine(srcDir, "nup-manifest.json"), manifest);

                        var prog = new List<ArchiveProgress>();
                        var packRes = NupArchive.Pack(srcDir, nup, new PackOptions { Level = 3, LargeRaw = true, Verify = true },
                            new SyncProgress<ArchiveProgress>(p => prog.Add(p)));
                        Console.WriteLine($"压制: {packRes.Size:N0} 字节, {packRes.Files} 文件, 去重 {packRes.Duplicates}");
                        if (packRes.Files != 7 || packRes.Duplicates < 2) throw new Exception("去重或文件数不符");
                        if (prog.Count == 0 || prog[prog.Count - 1].Percent != 100) throw new Exception("压制无进度回调");

                        long uncompressed1;
                        using (var ar = NupArchive.Open(nup))
                        {
                            if (ar.Packages.Count != 1 || ar.Packages[0].Exefs == NupArchive.None || ar.Packages[0].Romfs == NupArchive.None)
                                throw new Exception("exefs/romfs 目录索引未正确写入");
                            if (ar.Packages[0].Tlvs.Count != 2) throw new Exception("manifest TLV 未还原");
                            ar.Verify();
                            uncompressed1 = ar.UncompressedTotal;
                            Console.WriteLine($"解析: {ar.Files.Count} 文件, 原始 {ar.UncompressedTotal:N0} 字节, 全部 SHA-256 OK");
                        }

                        var exRes = NupArchive.Extract(nup, outDir);
                        if (exRes.Files != 7) throw new Exception("解包文件数不符");
                        foreach (var kv in files)
                        {
                            byte[] got = File.ReadAllBytes(Path.Combine(outDir, kv.Key.Replace('/', Path.DirectorySeparatorChar)));
                            if (!got.SequenceEqual(kv.Value)) throw new Exception("解包内容不一致: " + kv.Key);
                        }
                        Console.WriteLine("解包: 7 个文件与源逐字节一致");

                        var pack2 = NupArchive.Pack(outDir, nup2, new PackOptions { Level = 3, Verify = true });
                        using (var ar2 = NupArchive.Open(nup2))
                        {
                            if (ar2.UncompressedTotal != uncompressed1) throw new Exception("二次压制后原始总量变化");
                            ar2.Verify();
                        }
                        Console.WriteLine($"二次压制并复验通过: {pack2.Size:N0} 字节");

                        // 真实 dump 的 root 目录名可以是文件夹名（如 "base" / "262144" / "0"），
                        // SeedSwap 只要求非空名字合法，不要求 root 名为空。
                        string namedRoot = Path.Combine(root, "named-root.nup");
                        byte[] origAll = File.ReadAllBytes(nup);
                        int tocSize = (int)BitConverter.ToUInt64(origAll, 0x10);
                        byte[] tocBytes = origAll.Skip(0x80).Take(tocSize).ToArray();
                        int pkgDirsOff = 0x30 + 0x40; // 1 个 pkg 记录之后
                        uint nameOff = BitConverter.ToUInt32(tocBytes, pkgDirsOff + 0x18);
                        uint nameLen = BitConverter.ToUInt32(tocBytes, pkgDirsOff + 0x18 + 4);
                        BitConverter.GetBytes(nameOff).CopyTo(tocBytes, pkgDirsOff);
                        BitConverter.GetBytes(nameLen).CopyTo(tocBytes, pkgDirsOff + 4);
                        File.Copy(nup, namedRoot, true);
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        using (var fs = new FileStream(namedRoot, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = 0x18;
                            fs.Write(sha.ComputeHash(tocBytes), 0, 0x20);
                            fs.Position = 0x80;
                            fs.Write(tocBytes, 0, tocBytes.Length);
                        }
                        using (var ar3 = NupArchive.Open(namedRoot))
                        {
                            ar3.Verify();
                            if (ar3.Packages.Count != 1 || ar3.Files.Count != 7)
                                throw new Exception("非空根名包解析结果不符");
                        }
                        Console.WriteLine("非空根名包（真实 dump 风格）解析与复验通过");

                        // 修复/替换 pkg 后 TOC 可能残留未引用节点与预留空槽，SeedSwap 允许，不应拒绝打开
                        string orphanRoot = Path.Combine(root, "orphan-root.nup");
                        byte[] orphanToc = (byte[])tocBytes.Clone();
                        uint poolOff = (uint)BitConverter.ToUInt64(orphanToc, 0x18);
                        int dirCount = (int)BitConverter.ToUInt64(orphanToc, 8);
                        int dataDir = -1;
                        for (int i = 0; i < dirCount; i++)
                        {
                            int r = pkgDirsOff + i * 0x18;
                            uint no = BitConverter.ToUInt32(orphanToc, r), nl = BitConverter.ToUInt32(orphanToc, r + 4);
                            if (System.Text.Encoding.UTF8.GetString(orphanToc, (int)poolOff + (int)no, (int)nl) == "data") { dataDir = i; break; }
                        }
                        if (dataDir < 0) throw new Exception("未找到 data 目录");
                        int countOff = pkgDirsOff + dataDir * 0x18 + 12;
                        BitConverter.GetBytes(BitConverter.ToUInt32(orphanToc, countOff) - 1).CopyTo(orphanToc, countOff);
                        File.Copy(nup, orphanRoot, true);
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        using (var fs = new FileStream(orphanRoot, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = 0x18;
                            fs.Write(sha.ComputeHash(orphanToc), 0, 0x20);
                            fs.Position = 0x80;
                            fs.Write(orphanToc, 0, orphanToc.Length);
                        }
                        using (var ar4 = NupArchive.Open(orphanRoot))
                        {
                            ar4.Verify();
                            if (ar4.OrphanFiles != 1 || ar4.UnusedSlots != 1)
                                throw new Exception($"未引用节点统计不符: files={ar4.OrphanFiles}, slots={ar4.UnusedSlots}");
                        }
                        Console.WriteLine("含未引用节点与预留空槽的包（修复残留）解析与复验通过");

                        // 更新包等合法 NUP 允许多个目录的 child slot 指向同一条文件记录（SeedSwap check_tree 释放文件节点标记）
                        string sharedRoot = Path.Combine(root, "shared-file.nup");
                        byte[] sharedToc = (byte[])tocBytes.Clone();
                        int fileCount = (int)BitConverter.ToUInt64(sharedToc, 0x10);
                        int filesOff = pkgDirsOff + dirCount * 0x18;
                        int childOff = filesOff + fileCount * 0x50;
                        int slots = (int)(poolOff - childOff) / 4;
                        int sharedDataDir = -1, sharedExefsDir = -1;
                        for (int i = 1; i < dirCount; i++)
                        {
                            int r = pkgDirsOff + i * 0x18;
                            uint no = BitConverter.ToUInt32(sharedToc, r), nl = BitConverter.ToUInt32(sharedToc, r + 4);
                            string dn = System.Text.Encoding.UTF8.GetString(sharedToc, (int)poolOff + (int)no, (int)nl);
                            uint first = BitConverter.ToUInt32(sharedToc, r + 8);
                            if (dn == "data" && first < slots) sharedDataDir = i;
                            if (dn == "exefs" && first < slots) sharedExefsDir = i;
                        }
                        if (sharedDataDir < 0 || sharedExefsDir < 0) throw new Exception("未找到 data / exefs 目录");
                        uint dFirst = BitConverter.ToUInt32(sharedToc, pkgDirsOff + sharedDataDir * 0x18 + 8);
                        uint eFirst = BitConverter.ToUInt32(sharedToc, pkgDirsOff + sharedExefsDir * 0x18 + 8);
                        uint childD0 = BitConverter.ToUInt32(sharedToc, childOff + (int)dFirst * 4);
                        uint childE0 = BitConverter.ToUInt32(sharedToc, childOff + (int)eFirst * 4);
                        if (childD0 < dirCount || childE0 < dirCount) throw new Exception("首个子项不是文件节点");
                        int fD0 = (int)(childD0 - dirCount), fE0 = (int)(childE0 - dirCount);
                        uint nameOffD0 = BitConverter.ToUInt32(sharedToc, filesOff + fD0 * 0x50);
                        uint nameLenD0 = BitConverter.ToUInt32(sharedToc, filesOff + fD0 * 0x50 + 4);
                        // 让 exefs 首个子项与 data 首个子项同名，并把 data 的首个子项改为指向 exefs 的文件节点
                        BitConverter.GetBytes(nameOffD0).CopyTo(sharedToc, filesOff + fE0 * 0x50);
                        BitConverter.GetBytes(nameLenD0).CopyTo(sharedToc, filesOff + fE0 * 0x50 + 4);
                        BitConverter.GetBytes(1u).CopyTo(sharedToc, pkgDirsOff + sharedExefsDir * 0x18 + 12);
                        BitConverter.GetBytes(childE0).CopyTo(sharedToc, childOff + (int)dFirst * 4);
                        File.Copy(nup, sharedRoot, true);
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        using (var fs = new FileStream(sharedRoot, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = 0x18;
                            fs.Write(sha.ComputeHash(sharedToc), 0, 0x20);
                            fs.Position = 0x80;
                            fs.Write(sharedToc, 0, sharedToc.Length);
                        }
                        using (var ar5 = NupArchive.Open(sharedRoot))
                        {
                            ar5.Verify();
                            if (ar5.SharedFileNodes != 1 || ar5.OrphanFiles < 1)
                                throw new Exception($"共享文件节点统计不符: shared={ar5.SharedFileNodes}, orphan={ar5.OrphanFiles}");
                            if (ar5.Packages[0].Files.Values.Count(v => v == fE0) != 2)
                                throw new Exception("共享文件节点未被两个目录路径正确引用");
                        }
                        Console.WriteLine("多目录共享文件节点（更新包去重）解析与复验通过");

                        // 真实大包变体：TOC 可位于文件末尾（sb[0x08] = fileSize - tocSize，而非固定 128）
                        string endToc = Path.Combine(root, "end-toc.nup");
                        long endTocOff = new FileInfo(nup).Length; // 追加到末尾，避免与原有 meta/extent 重叠
                        File.Copy(nup, endToc, true);
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        using (var fs = new FileStream(endToc, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = 0x08;
                            fs.Write(BitConverter.GetBytes((ulong)endTocOff), 0, 8);
                            fs.Position = 0x18;
                            fs.Write(sha.ComputeHash(tocBytes), 0, 0x20);
                            fs.Position = 0x40;
                            fs.Write(BitConverter.GetBytes((ulong)(endTocOff + tocBytes.Length)), 0, 8);
                            fs.Position = endTocOff;
                            fs.Write(tocBytes, 0, tocBytes.Length);
                        }
                        using (var ar6 = NupArchive.Open(endToc))
                        {
                            ar6.Verify();
                            if (ar6.Files.Count != 7) throw new Exception("末尾 TOC 包解析结果不符");
                        }
                        Console.WriteLine("末尾 TOC 布局包（sb[0x08] != 128）解析与复验通过");

                        // 真实大包变体：文件 extent offset 不必 16 字节对齐，且子项不要求全局名称排序
                        string variantToc = Path.Combine(root, "variant.nup");
                        byte[] vToc = (byte[])tocBytes.Clone();
                        int firstRec = filesOff; // f0 独占 extent，收缩 1 字节不会与去重记录重叠
                        ulong vOff = BitConverter.ToUInt64(vToc, firstRec + 16);
                        ulong vStored = BitConverter.ToUInt64(vToc, firstRec + 24);
                        if (vStored <= 2) throw new Exception("变体测试文件记录太短");
                        BitConverter.GetBytes(vOff + 1).CopyTo(vToc, firstRec + 16);
                        BitConverter.GetBytes(vStored - 1).CopyTo(vToc, firstRec + 24);
                        int dFirst2 = (int)BitConverter.ToUInt32(vToc, pkgDirsOff + sharedDataDir * 0x18 + 8);
                        int s0 = childOff + dFirst2 * 4, s1 = s0 + 4;
                        uint c0 = BitConverter.ToUInt32(vToc, s0), c1 = BitConverter.ToUInt32(vToc, s1);
                        BitConverter.GetBytes(c1).CopyTo(vToc, s0);
                        BitConverter.GetBytes(c0).CopyTo(vToc, s1);
                        File.Copy(nup, variantToc, true);
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        using (var fs = new FileStream(variantToc, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = 0x18;
                            fs.Write(sha.ComputeHash(vToc), 0, 0x20);
                            fs.Position = 0x80;
                            fs.Write(vToc, 0, vToc.Length);
                        }
                        using (var ar7 = NupArchive.Open(variantToc))
                        {
                            if (ar7.Files.Count != 7) throw new Exception("非对齐/乱序包解析结果不符");
                        }
                        Console.WriteLine("非 16 对齐 extent + 子项未排序（无重名）包解析通过");
                        Console.WriteLine("PASS: 原生 C# 解包 / 压制 / 去重 / 复验全流程");
                        return 0;
                    }
                    finally
                    {
                        if (Directory.Exists(root)) Directory.Delete(root, true);
                    }
                }
                if (args.Length >= 1 && args[0] == "test-diagnostics")
                {
                    string root = Path.Combine(Path.GetTempPath(), "nup_diag_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    string src = Path.Combine(root, "src"), healthy = Path.Combine(root, "healthy.nup");
                    string issues = Path.Combine(root, "issues.nup"), issues2 = Path.Combine(root, "issues2.nup");
                    string bad = Path.Combine(root, "bad.nup");
                    string corrupt = Path.Combine(root, "corrupt.nup");
                    string fixedNup = Path.Combine(root, "bad_s2efix.nup");
                    try
                    {
                        byte[] MakeNacp(uint mask, byte startup, params (int Slot, string Name)[] names)
                        {
                            var d = new byte[0x4000];
                            d[0x3025] = startup;
                            BitConverter.GetBytes(mask).CopyTo(d, 0x302C);
                            System.Text.Encoding.UTF8.GetBytes("1.0.0").CopyTo(d, 0x3060);
                            foreach (var (slot, name) in names)
                                System.Text.Encoding.UTF8.GetBytes(name).CopyTo(d, slot * 0x300);
                            return d;
                        }
                        byte[] MakeNpdm(ulong pid, ulong amin, ulong amax)
                        {
                            var d = new byte[0x300];
                            System.Text.Encoding.ASCII.GetBytes("META").CopyTo(d, 0);
                            BitConverter.GetBytes(0x80u).CopyTo(d, 0x70);   // ACI0 offset
                            BitConverter.GetBytes(0x40u).CopyTo(d, 0x74);
                            BitConverter.GetBytes(0xC0u).CopyTo(d, 0x78);   // ACID offset
                            BitConverter.GetBytes(0x240u).CopyTo(d, 0x7C);
                            System.Text.Encoding.ASCII.GetBytes("ACI0").CopyTo(d, 0x80);
                            BitConverter.GetBytes(pid).CopyTo(d, 0x90);     // ACI0.ProgramId
                            System.Text.Encoding.ASCII.GetBytes("ACID").CopyTo(d, 0x2C0); // acid+0x200 (RSA-2048)
                            BitConverter.GetBytes(amin).CopyTo(d, 0x2D0);
                            BitConverter.GetBytes(amax).CopyTo(d, 0x2D8);
                            return d;
                        }
                        string MetaJson(params (int Type, byte[] Payload)[] tlvs) =>
                            "[" + string.Join(",", tlvs.Select(t => $"[{t.Type},\"{Convert.ToBase64String(t.Payload)}\"]")) + "]";
                        string ManifestJson(params (string Path, string Tid, uint Ver, byte Kind, string Meta)[] pkgs) =>
                            "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[" + string.Join(",", pkgs.Select(p =>
                                $"{{\"path\":\"{p.Path}\",\"title_id\":\"{p.Tid}\",\"version\":{p.Ver},\"kind\":{p.Kind},\"flags\":0,\"metadata\":{p.Meta}}}")) + "]}";
                        void Write(string rel, byte[] data)
                        {
                            string full = Path.Combine(src, rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(full));
                            File.WriteAllBytes(full, data);
                        }

                        // 场景 1：健康包（S1 base + DLC，NPDM/语言掩码/摘要全部自洽）
                        byte[] npdm = MakeNpdm(0x0100E95004038000UL, 0x0100000000000000UL, 0x0100E9500403FFFFUL);
                        byte[] nacp = MakeNacp(0x6001, 1, (0, "Game EN"), (13, "遊戲"), (14, "游戏"));
                        Write("base/exefs/main.npdm", npdm);
                        Write("base/romfs/a.bin", Enumerable.Range(0, 2048).Select(i => (byte)i).ToArray());
                        Write("base/romfs/b.bin", Enumerable.Range(0, 1024).Select(i => (byte)(i * 3)).ToArray());
                        Write("dlc/0100E95004039001/0/romfs/d.bin", Enumerable.Range(0, 512).Select(i => (byte)(i * 7)).ToArray());
                        string meta0 = MetaJson((1, npdm), (2, nacp), (4, System.Text.Encoding.UTF8.GetBytes("1.0.0")));
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            ManifestJson(("base", "0100E95004038000", 0x11000, 0, meta0),
                                         ("dlc/0100E95004039001/0", "0100E95004039001", 0, 2, "[]")));
                        NupArchive.Pack(src, healthy, new PackOptions { Level = 3, Verify = true });
                        var rep = NupDiagnostics.Run(healthy);
                        if (rep.FailCount != 0)
                            throw new Exception("健康包不应有 FAIL:\n" + string.Join("\n", rep.Lines));
                        int shaPass = rep.Items.Count(x => x.Section == "全量摘要" && x.Level == DiagLevel.Ok);
                        if (shaPass != 0 || !rep.Items.Any(x => x.Section == "文件摘要" && x.Title.Contains("未启用全量 SHA-256 校验")))
                            throw new Exception("默认不应抽查摘要，应提示未启用全量 SHA-256 校验:\n" + string.Join("\n", rep.Lines));
                        var repFull = NupDiagnostics.Run(healthy, fullSha: true);
                        if (repFull.FailCount != 0 ||
                            !repFull.Items.Any(x => x.Section == "全量摘要" && x.Level == DiagLevel.Ok && x.Title.Contains("全部")))
                            throw new Exception("全量 SHA-256 校验健康包应全部通过:\n" + string.Join("\n", repFull.Lines));
                        if (!rep.Items.Any(x => x.Title.Contains("(1) SeedSwap 名字校验") && x.Level == DiagLevel.Ok) ||
                            !rep.Items.Any(x => x.Title.Contains("(2) 内核 ACID 签名范围校验") && x.Level == DiagLevel.Ok) ||
                            !rep.Items.Any(x => x.Title.Contains("meta TLV 0001") && x.Level == DiagLevel.Ok) ||
                            !rep.Items.Any(x => x.Title.Contains("16 槽名称与支持语言位完全一致") && x.Level == DiagLevel.Ok))
                            throw new Exception("健康包关键诊断项缺失或未通过");
                    int detailLines = rep.Lines.Count(l => l.StartsWith("            ") && !l.StartsWith("  ["));
                    if (detailLines < 3) throw new Exception("报告明细行应与 [✗ FAIL] 后正文对齐（12 半角列缩进）");
                        Console.WriteLine($"PASS: 健康包诊断 0 FAIL / {rep.WarnCount} WARN，默认不抽查摘要，可选全量 SHA-256 校验通过，NPDM 双校验 + 0001 一致 + 语言掩码一致");

                        // 场景 1b：全量 SHA-256 校验选项能检出旧抽查漏掉的损坏文件（模拟 SF6 #11）
                        File.Copy(healthy, corrupt, true);
                        int badIdx; long badOff;
                        using (var ar = NupArchive.Open(corrupt))
                        {
                            int fileCount = ar.Files.Count;
                            var victim = Enumerable.Range(0, fileCount)
                                .FirstOrDefault(i => i != 0 && i != fileCount / 2 && i != fileCount - 1 &&
                                                     ar.Files[i].Size > 64);
                            if (victim == 0) throw new Exception("合成包缺少可篡改的文件用于全量校验测试");
                            badIdx = victim;
                            badOff = (long)ar.Files[victim].Offset;
                        }
                        using (var fs = new FileStream(corrupt, FileMode.Open, FileAccess.ReadWrite))
                        {
                            fs.Position = badOff + 3;
                            int b = fs.ReadByte();
                            fs.Position = badOff + 3;
                            fs.WriteByte((byte)(b ^ 0xFF));
                        }
                        var repOff = NupDiagnostics.Run(corrupt);
                        if (repOff.FailCount != 0)
                            throw new Exception("未勾选全量校验时不应因篡改 payload 报 FAIL:\n" + string.Join("\n", repOff.Lines));
                        var repOn = NupDiagnostics.Run(corrupt, fullSha: true);
                        if (!repOn.Items.Any(x => x.Section == "全量摘要" && x.Level == DiagLevel.Fail &&
                                x.Title.Contains($"文件 #{badIdx}")) ||
                            !repOn.Items.Any(x => x.Section == "全量摘要" && x.Level == DiagLevel.Info &&
                                x.Title.Contains("1/")))
                            throw new Exception("全量 SHA-256 校验未检出损坏文件 #" + badIdx + ":\n" + string.Join("\n", repOn.Lines));
                        Console.WriteLine($"PASS: 全量 SHA-256 校验选项（默认关闭不抽查；勾选后精确检出篡改的文件 #{badIdx}）");

                        // 场景 2：语言掩码盲开 0xFFFF + startup=0 + NPDM 自相矛盾（ACI0 越出 ACID 范围）
                        byte[] badNacp = MakeNacp(0xFFFE, 0, (0, "Only English"));
                        byte[] badNpdm = MakeNpdm(0x0100E95004038000UL, 0x0400000000000000UL, 0x0400E9500403FFFFUL);
                        Write("base/exefs/main.npdm", badNpdm);
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            ManifestJson(("base", "0100E95004038000", 0x11000, 0, MetaJson((1, badNpdm), (2, badNacp))),
                                         ("dlc/0100E95004039001/0", "0100E95004039001", 0, 2, "[]")));
                        NupArchive.Pack(src, issues, new PackOptions { Level = 3, Verify = true });
                        var rep2 = NupDiagnostics.Run(issues);
                        if (!rep2.Items.Any(x => x.Title.Contains("已声明支持但名称为空") && x.Level == DiagLevel.Warn &&
                                                 (x.Detail ?? "").Contains("语言 / 掩码")) ||
                            !rep2.Items.Any(x => x.Title.Contains("未声明支持但槽内有名称") && x.Level == DiagLevel.Info) ||
                            !rep2.Items.Any(x => x.Title.Contains("startup_user_account") && x.Level == DiagLevel.Warn) ||
                            !rep2.Items.Any(x => x.Title.Contains("内核 ACID 签名范围校验") && x.Level == DiagLevel.Fail) ||
                            !rep2.Items.Any(x => x.Title.Contains("恢复原始/干净的 NPDM")))
                            throw new Exception("语言掩码 / NPDM 故障未被正确诊断:\n" + string.Join("\n", rep2.Lines));
                        var conclusion = rep2.Items.LastOrDefault(x => x.Section == "结论");
                        if (conclusion == null || !(conclusion.Detail ?? "").Contains("按上方各检查点") ||
                            (conclusion.Detail ?? "").Contains("若是语言掩码") || (conclusion.Detail ?? "").Contains("若是 NPDM"))
                            throw new Exception("结论应只提示按检查点处置，不应重复列举故障类型与办法:\n" + string.Join("\n", rep2.Lines));
                        // 决策树另一分支：NPDM 自洽但容器 title_id 体系错位 → 应改容器，不碰 NPDM
                        byte[] selfNpdm = MakeNpdm(0x0100E95004038001UL, 0x0100000000000000UL, 0x0100E9500403FFFFUL);
                        Write("base/exefs/main.npdm", selfNpdm);
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            ManifestJson(("base", "0100E95004038000", 0x11000, 0, MetaJson((1, selfNpdm), (2, nacp))),
                                         ("dlc/0100E95004039001/0", "0100E95004039001", 0, 2, "[]")));
                        NupArchive.Pack(src, issues2, new PackOptions { Level = 3, Verify = true });
                        var rep2b = NupDiagnostics.Run(issues2);
                        if (!rep2b.Items.Any(x => x.Title.Contains("(1) SeedSwap 名字校验") && x.Level == DiagLevel.Fail) ||
                            !rep2b.Items.Any(x => x.Title.Contains("(2) 内核 ACID 签名范围校验") && x.Level == DiagLevel.Ok) ||
                            !rep2b.Items.Any(x => x.Title.Contains("迁移整套容器 title_id 体系")))
                            throw new Exception("NPDM 自洽/容器错位分支诊断不正确:\n" + string.Join("\n", rep2b.Lines));
                        uint noDonorMask = NupCore.U32(NupCore.BuildNacp(null, null, "1.0.0", null), 0x302C);
                        if (noDonorMask != 0) throw new Exception("无 donor 且无名字时不应盲开 0xFFFF，实际 0x" + noDonorMask.ToString("X4"));
                        Console.WriteLine($"PASS: 语言掩码盲开/漏声明、startup=0、NPDM 决策树两分支诊断正确；无 donor 掩码=0x{noDonorMask:X4}");

                        // 场景 3：§8.1 S2E under 命名空间错误（双 kind=0）→ 一键修复 → 自动复验
                        byte[] s2Npdm = MakeNpdm(0x0400E95004038001UL, 0x0400000000000000UL, 0x0400E9500403FFFFUL);
                        byte[] s1Npdm = MakeNpdm(0x0100E95004038000UL, 0x0100000000000000UL, 0x0100E9500403FFFFUL);
                        Write("base/exefs/main.npdm", s2Npdm);
                        Write("base/romfs/patch.bin", Enumerable.Range(0, 2048).Select(i => (byte)(i ^ 0x5A)).ToArray());
                        Write("under/exefs/main.npdm", s1Npdm);
                        Write("under/romfs/full.bin", Enumerable.Range(0, 8192).Select(i => (byte)(i % 251)).ToArray());
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            ManifestJson(("base", "0400E95004038001", 0x11000, 0, MetaJson((1, s2Npdm), (2, nacp))),
                                         ("under", "0400E95004038000", 0, 0, MetaJson((1, s1Npdm), (2, nacp))),
                                         ("dlc/0100E95004039001/0", "0100E95004039001", 0, 2, "[]")));
                        NupArchive.Pack(src, bad, new PackOptions { Level = 3, Verify = true });
                        var rep3 = NupDiagnostics.Run(bad);
                        if (!rep3.CanFixS2eUnder || rep3.S2eUnderFixPkg != 1 ||
                            rep3.S2eUnderExpectedId != 0x0100E95004038000UL ||
                            rep3.S2eUnderCurrentId != 0x0400E95004038000UL || rep3.FailCount != 1)
                            throw new Exception("未精确识别 §8.1 S2E under 命名空间错误:\n" + string.Join("\n", rep3.Lines));
                        byte[] srcSha = NupCore.Sha256(File.ReadAllBytes(bad));
                        var fix = NupDiagnostics.FixS2eUnderNamespace(bad, fixedNup, 1);
                        if (fix.NewTitleId != 0x0100E95004038000UL || fix.OldTitleId != 0x0400E95004038000UL)
                            throw new Exception("修复 Title ID 不对");
                        if (!NupCore.Sha256(File.ReadAllBytes(bad)).SequenceEqual(srcSha))
                            throw new Exception("修复不应改动源文件");
                        var rep4 = NupDiagnostics.Run(fixedNup);
                        if (rep4.FailCount != 0 || NupCore.Analyze(fixedNup).UnderIndex != 1)
                            throw new Exception("修复后复验未通过:\n" + string.Join("\n", rep4.Lines));
                        Console.WriteLine("PASS: §8.1 S2E under 命名空间错误识别 → 一键修复（payload/原件不变）→ 复验 0 FAIL / under=pkg1");
                        return 0;
                    }
                    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
                }
                if (args.Length >= 1 && args[0] == "test-s2e-archive")
                {
                    string root = Path.Combine(Path.GetTempPath(), "nup_s2e_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    string src = Path.Combine(root, "src"), outDir = Path.Combine(root, "ex");
                    string nup = Path.Combine(root, "s2e.nup"), bad = Path.Combine(root, "bad.nup");
                    try
                    {
                        // S2E 升级包：base 为 04...X001（S2 升级补丁本体），DLC 为 01...X00n（S1 命名空间）
                        Directory.CreateDirectory(Path.Combine(src, "base", "romfs"));
                        Directory.CreateDirectory(Path.Combine(src, "dlc", "0100E95004039001", "0", "romfs"));
                        byte[] baseData = Enumerable.Range(0, 50000).Select(i => (byte)(i % 17)).ToArray();
                        byte[] dlcData = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();
                        File.WriteAllBytes(Path.Combine(src, "base", "romfs", "s2.bin"), baseData);
                        File.WriteAllBytes(Path.Combine(src, "dlc", "0100E95004039001", "0", "romfs", "d.bin"), dlcData);
                        string Manifest(string dlcTid) =>
                            "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[" +
                            "{\"path\":\"base\",\"title_id\":\"0400E95004038001\",\"version\":69632,\"kind\":0,\"flags\":0,\"metadata\":[]}," +
                            "{\"path\":\"dlc/0100E95004039001/0\",\"title_id\":\"" + dlcTid + "\",\"version\":0,\"kind\":2,\"flags\":0,\"metadata\":[]}]}";
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"), Manifest("0100E95004039001"));
                        var pr = NupArchive.Pack(src, nup, new PackOptions { Level = 3, Verify = true });
                        using (var ar = NupArchive.Open(nup))
                        {
                            if (ar.Packages.Count != 2) throw new Exception("S2E 包应解析出 2 个 pkg");
                            ar.Verify();
                        }
                        NupArchive.Extract(nup, outDir);
                        if (!File.ReadAllBytes(Path.Combine(outDir, "base", "romfs", "s2.bin")).SequenceEqual(baseData) ||
                            !File.ReadAllBytes(Path.Combine(outDir, "dlc", "0100E95004039001", "0", "romfs", "d.bin")).SequenceEqual(dlcData))
                            throw new Exception("S2E 解包内容不一致");
                        Console.WriteLine($"PASS: S2E 升级包（04 base + 01 DLC）压制/校验/解包通过，{pr.Size:N0} 字节");

                        // 真正不同游戏的 DLC 仍须拦截
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"), Manifest("01007EF00011E000"));
                        NupArchive.Pack(src, bad, new PackOptions { Level = 3, Verify = false });
                        bool rejected = false;
                        try { using var arBad = NupArchive.Open(bad); }
                        catch (Exception ex) when (ex.Message.Contains("不属于同一游戏")) { rejected = true; }
                        if (!rejected) throw new Exception("真正不同游戏的 DLC 仍应被拒绝");
                        Console.WriteLine("PASS: 真正不同游戏的 update/DLC 仍被正确拦截");
                        return 0;
                    }
                    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
                }
                if (args.Length >= 5 && args[0] == "test-surgical-file")
                {
                    string s = args[1], target = args[2], donor = args[3], output = args[4];
                    var plan = NupSurgicalFix.PlanReplaceFile(s, target, donor, output);
                    foreach (var line in plan.DryRunLines) Console.WriteLine(line);
                    if (!plan.CanExecute) throw new Exception("计划不可执行: " + plan.Reason);
                    var res = NupSurgicalFix.Execute(plan,
                        new Progress<string>(m => Console.WriteLine("  " + m)),
                        new Progress<int>(p => { if (p % 5 == 0) Console.WriteLine("  progress=" + p + "%"); }));
                    foreach (var line in res.Lines) Console.WriteLine(line);
                    return 0;
                }
                if (args.Length >= 2 && args[0] == "test-diagnose-file")
                {
                    bool fullSha = args.Any(a => a == "--full-sha");
                    string diagPath = args.Skip(1).First(a => a != "--full-sha");
                    var rep = NupDiagnostics.Run(diagPath, new SyncProgress<string>(m => Console.WriteLine("  " + m)), fullSha: fullSha);
                    foreach (var line in rep.Lines) Console.WriteLine(line);
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-open-only")
                {
                    string path = args[1];
                    using (var ar = NupArchive.Open(path))
                    {
                        Console.WriteLine($"NupArchive.Open OK: {ar.Packages.Count} pkg, {ar.Files.Count} files");
                        foreach (var p in ar.Packages)
                            Console.WriteLine($"  pkg{p.Index}: {p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} flags={p.Flags}");
                    }
                    var st = NupCore.Analyze(path);
                    var r = NupCore.Resolve(st);
                    Console.WriteLine($"NupCore.Resolve: base={st.BaseIndex} newest={st.NewestIndex} under={st.UnderIndex} " +
                        $"name='{r.Name}' publisher='{r.Publisher}' ver='{r.DisplayVersion}' icon={(r.Icon == null ? 0 : r.Icon.Length)}B");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-archive-real")
                {
                    string realPath = args.Length >= 2 ? args[1] : "E:/Switch2/Hyrule_Warriors_Age_of_Imprisonment_CN.nup";
                    bool quick = args.Length >= 3 && args[2] == "quick";
                    using var ar = NupArchive.Open(realPath);
                    Console.WriteLine($"真实 NUP 解析: {ar.Packages.Count} pkg, {ar.Files.Count} 文件, " +
                        $"未压缩 {ar.UncompressedTotal / (1024.0 * 1024 * 1024):F2} GiB, 归档 {ar.Size / (1024.0 * 1024 * 1024):F2} GiB");
                    foreach (var p in ar.Packages)
                        Console.WriteLine($"  pkg{p.Index}: {p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} files={p.Files.Count} TLV=[{string.Join(",", p.Tlvs.Select(t => t.Type.ToString("X4")))}]");
                    long codec1 = ar.Files.Count(f => f.Codec == 1), codec2 = ar.Files.Count(f => f.Codec == 2);
                    Console.WriteLine($"  codec: zstd={codec1} lz4b={codec2} raw={ar.Files.Count - codec1 - codec2}");
                    if (quick)
                    {
                        // FILE #3 是 NSP-Box 4.0.0 误判的多帧 zstd extent
                        for (int i = 0; i < Math.Min(10, ar.Files.Count); i++)
                            ar.CopyFileTo(i, Stream.Null);
                        Console.WriteLine("PASS: 前 10 个文件（含多帧 zstd extent #3）解压 SHA-256 全部通过");
                    }
                    else
                    {
                        ar.Verify();
                        Console.WriteLine("PASS: 真实 44 GB NUP 全量解压 SHA-256 校验通过");
                    }
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-inplace")
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "nup_inplace_test.nup");
                    BuildMinimalNup(tmp);
                    byte[] payloadBefore = File.ReadAllBytes(tmp);
                    int beforeLen = payloadBefore.Length;
                    var pcts = new System.Collections.Generic.List<int>();
                    var opt = new NupCore.WriteOptions { NewName = "InPlaceName" };
                    var res = NupCore.WriteFile(tmp, tmp, -1, opt, null,
                        new SyncProgress<NupCore.WriteProgress>(p => pcts.Add(p.Percent)));
                    if (res.NewPath != tmp) throw new Exception("原地修改路径不符");
                    if (pcts.Count < 5 || pcts[0] != 2 || pcts[pcts.Count - 1] != 100)
                        throw new Exception("进度回调异常");
                    for (int i = 1; i < pcts.Count; i++)
                        if (pcts[i] < pcts[i - 1]) throw new Exception("进度非单调");
                    var resolved = NupCore.Resolve(NupCore.Analyze(tmp));
                    if (resolved.Name != "InPlaceName") throw new Exception("原地修改后名称未生效: " + resolved.Name);
                    byte[] after = File.ReadAllBytes(tmp);
                    for (int i = 0x80; i < beforeLen - 0x40; i++)
                        if (after[i] != payloadBefore[i]) throw new Exception("原地修改误改了非 meta/TOC/superblock 区域 @" + i);
                    Console.WriteLine($"PASS: 原地修改成功（{beforeLen} → {after.Length} 字节，进度 {pcts.Count} 次，payload 未变）");
                    return 0;
                }
                if (args.Length >= 1 && args[0] == "test-structure")
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "nup_struct_test.nup");
                    string dst = Path.Combine(Path.GetTempPath(), "nup_struct_test_edited.nup");
                    // pkg0(base) 有 0005 旧名；pkg1(update/newest) 只有 0001/0008
                    byte[] meta0 = System.Linq.Enumerable.Concat(
                        TlvBuf(0x0001, new byte[] { 1, 2, 3, 4 }),
                        TlvBuf(0x0005, System.Text.Encoding.UTF8.GetBytes("HWAoI"))).ToArray();
                    byte[] meta1 = TlvBuf(0x0001, new byte[] { 9, 9 });
                    BuildMultiPkgNup(tmp, meta0, meta1);
                    var st = NupCore.Analyze(tmp);
                    var r = NupCore.Resolve(st);
                    Console.WriteLine($"结构: {st.DescribeRoles()}");
                    Console.WriteLine($"读取: name='{r.Name}' ({r.NameSource}) version='{r.DisplayVersion}' nacp={r.NacpSource}");
                    if (st.BaseIndex != 0 || st.NewestIndex != 1 || st.PrimaryIndex != 1) throw new Exception("角色判定错误");
                    if (r.Name != "HWAoI") throw new Exception("应回退读到 pkg0 的 TLV0005");

                    var opt = new NupCore.WriteOptions
                    {
                        NewName = "塞尔达无双 封印战记",
                        NewPublisher = "Nintendo",
                        DisplayVersion = "1.0.1",
                        PkgVersion = 0x30001,
                    };
                    var pcts = new System.Collections.Generic.List<int>();
                    var res = NupCore.WriteNewFile(tmp, dst, -1, opt,
                        new Progress<string>(m => Console.WriteLine("  " + m)),
                        new SyncProgress<NupCore.WriteProgress>(p => pcts.Add(p.Percent)));
                    if (pcts.Count == 0 || pcts[0] != 2 || pcts[pcts.Count - 1] != 100 ||
                        pcts.Zip(pcts.Skip(1), (a, b) => b >= a).Any(ok => !ok))
                        throw new Exception("进度回调不连续: " + string.Join(",", pcts));
                    Console.WriteLine($"进度回调: {pcts.Count} 次, 2% → 100% 单调递增");
                    Console.WriteLine(res.Summary);
                    var st2 = NupCore.Analyze(dst);
                    var r2 = NupCore.Resolve(st2);
                    Console.WriteLine($"写入后读取: name='{r2.Name}' ({r2.NameSource}) publisher='{r2.Publisher}' version='{r2.DisplayVersion}'");
                    if (st2.BaseIndex != 0 || st2.NewestIndex != 1) throw new Exception("写入后角色变化");
                    if (r2.Name != opt.NewName || r2.NameSource != "pkg1 TLV0002 name[14]") throw new Exception("写入后有效名称不对");
                    if (st2.Pkgs[1].Pkg.Version != 0x30001) throw new Exception("newest 版本未更新");
                    if (NupCore.CStr(st2.Pkgs[0].NameText == null ? new byte[1] : System.Text.Encoding.UTF8.GetBytes(st2.Pkgs[0].NameText), 0, 100) != "HWAoI")
                        throw new Exception("pkg0 不应被改动");
                    if (!NupCore.Inspect(tmp).TocShaOk) throw new Exception("源样本被改动");
                    Console.WriteLine("PASS: 多 pkg 自动选 newest / donor 合成 / 0005 同步 / 其他 pkg 不动");

                    // 场景 2：base 有真 NACP，newest 无 NACP → 写入 newest 时应继承 donor 的年龄分级/存档配额
                    var donor = NupCore.BuildNacp("Base Name", "BasePub", "1.0.0", null);
                    donor[0x3040] = 0xAB; donor[0x305F] = 0xCD;
                    NupCore.PutU64(donor, 0x3080, 123456789ul);
                    byte[] meta0b = TlvBuf(0x0002, donor);
                    byte[] meta1b = System.Linq.Enumerable.Concat(
                        TlvBuf(0x0005, System.Text.Encoding.UTF8.GetBytes("OldName")),
                        TlvBuf(0x0009, Localized(("en-us", System.Text.Encoding.UTF8.GetBytes("Old English")),
                                                  ("zh-hans", System.Text.Encoding.UTF8.GetBytes("旧中文"))))).ToArray();
                    BuildMultiPkgNup(tmp, meta0b, meta1b);
                    var stB = NupCore.Analyze(tmp);
                    var rB = NupCore.Resolve(stB);
                    Console.WriteLine($"场景2 读取: nacp={rB.NacpSource} name='{rB.Name}' ({rB.NameSource})");
                    if (rB.NacpPkgIndex != 0 || rB.Name != "Base Name") throw new Exception("场景2 读取错误");
                    NupCore.WriteNewFile(tmp, dst, -1, new NupCore.WriteOptions { NewName = "新名字" },
                        new Progress<string>(m => Console.WriteLine("  " + m)));
                    var stB2 = NupCore.Analyze(dst);
                    var nacpNew = stB2.Pkgs[1].Nacp;
                    if (nacpNew == null || nacpNew[0x3040] != 0xAB || nacpNew[0x305F] != 0xCD ||
                        NupCore.U64(nacpNew, 0x3080) != 123456789ul) throw new Exception("donor 字段未继承");
                    if (stB2.Pkgs[1].NameText != "新名字") throw new Exception("TLV 0005 未同步");
                    var loc = NupCore.ParseLocalized(stB2.Pkgs[1].Tlvs.First(t => t.Type == 0x0009).Payload);
                    if (NupCore.CStr(loc.First(e => e.Tag == "zh-hans").Value, 0, 200) != "新名字" ||
                        NupCore.CStr(loc.First(e => e.Tag == "en-us").Value, 0, 200) != "新名字")
                        throw new Exception("TLV 0009 未同步");
                    Console.WriteLine("PASS: donor NACP 继承 / TLV 0005 + 0009 同步");
                    return 0;
                }

                if (args.Length >= 1 && args[0] == "test-icon")
            {
                string img = args.Length >= 2 ? args[1] : "E:/icon0.png";
                var r = IconProcessor.Process(img);
                Console.WriteLine($"图标: {r.Width}x{r.Height} Q{r.Quality} {r.Bytes} 字节 (上限 {IconProcessor.MaxBytes})");
                Console.WriteLine($"JPEG 头: {r.Jpeg[0]:X2} {r.Jpeg[1]:X2} {r.Jpeg[2]:X2} (应为 FF D8 FF)");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-publisher")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "nup_pub_test.nup");
                string dst = Path.Combine(Path.GetTempPath(), "nup_pub_test_edited.nup");
                BuildMinimalNup(tmp);
                var names = new string[16];
                names[0] = "Mewgenics";
                names[1] = "Mewgenics";
                var opt = new NupCore.WriteOptions
                {
                    NewPublisher = "Nicalis",
                    LangNames = names,
                    EnforceSupportedLangNames = true,
                    SupportedLanguages = 0x3,
                    ExistingLangNames = new string[16],
                };
                NupCore.WriteNewFile(tmp, dst, 0, opt, null);
                var info = NupCore.Inspect(dst);
                var nacp = NupCore.ReadTlvs(dst, info.Pkgs[0]).First(t => t.Type == 0x0002).Payload;
                    for (int i = 0; i < 16; i++)
                    {
                        string nm = NupCore.CStr(nacp, i * 0x300, 0x200);
                        string pb = NupCore.CStr(nacp, i * 0x300 + 0x200, 0x100);
                        if (i < 2 && (nm != "Mewgenics" || pb != "Nicalis"))
                            throw new Exception($"槽 {i} 应填名字和发行商，实际 n={nm} p={pb}");
                        if (i >= 2 && (!string.IsNullOrEmpty(nm) || !string.IsNullOrEmpty(pb)))
                            throw new Exception($"槽 {i} 应留空，实际 n={nm} p={pb}");
                    }
                Console.WriteLine("PASS: 发行商只写入有游戏名的语言槽，其余槽留空");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-write")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "nup_editor_test.nup");
                string dst = Path.Combine(Path.GetTempPath(), "nup_editor_test_edited.nup");
                BuildMinimalNup(tmp);
                Console.WriteLine($"构造样本: {new FileInfo(tmp).Length} 字节");
                var info = NupCore.Inspect(tmp);
                Console.WriteLine($"解析: size={info.Size} tocsha={info.TocShaOk} sizeok={info.SizeOk} pkgs={info.Pkgs.Count}");
                var tlvs = NupCore.ReadTlvs(tmp, info.Pkgs[0]);
                Console.WriteLine("原 TLV: " + string.Join(", ", tlvs.Select(t => $"{t.Type:X4}({t.Payload.Length})")));

                var opt = new NupCore.WriteOptions
                {
                    NewName = "塞尔达传说 王国之泪",
                    NewPublisher = "Nintendo",
                    DisplayVersion = "1.2.0",
                    IconJpeg = null,
                };
                var res = NupCore.WriteNewFile(tmp, dst, 0, opt, new Progress<string>(m => Console.WriteLine("  " + m)));
                Console.WriteLine("写入结果:\n" + res.Summary);
                Console.WriteLine("源样本校验(未变): " + NupCore.Inspect(tmp).TocShaOk);
                Console.WriteLine($"输出: {dst}");
                return 0;
            }

        // 构造 packed NACP（0x3215=1，raw deflate 32 槽标题表）的单 pkg 样本；
        // broken=true 模拟「压缩标志仍为 1，但标题区被明文覆盖」的损坏包。
        static void BuildPackedNacpNup(string path, bool broken, bool npdmAtZero = false)
        {
            string title = "Super Mario Bros. Wonder – Nintendo Switch 2 Edition + Meetup in Bellabel Park";
            byte[] titleBytes = System.Text.Encoding.UTF8.GetBytes(title);
            var nacp = new byte[0x4000];
            var titles = new string[NupCore.NacpPackedTitles, 2];
            titles[0, 0] = "Super Mario Bros.™ Wonder"; titles[0, 1] = "Nintendo";
            titles[1, 0] = "Super Mario Bros. Wonder"; titles[1, 1] = "Nintendo";
            if (!NupCore.WriteNacpTitles(nacp, titles, !broken))
                throw new Exception("构造 packed NACP 失败");
            if (broken) nacp[NupCore.NacpTitlesFormat] = 1;
            nacp[0x3025] = 1;
            BitConverter.GetBytes(0xFFFFu).CopyTo(nacp, 0x302C);
            System.Text.Encoding.ASCII.GetBytes("1.2.1").CopyTo(nacp, 0x3060);

            byte[] jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46,
                0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9 };
            byte[] fakeNpdm = new byte[0x100];
            System.Text.Encoding.ASCII.GetBytes("META").CopyTo(fakeNpdm, 0);
            BitConverter.GetBytes(0x80u).CopyTo(fakeNpdm, 0x70);
            BitConverter.GetBytes(0x40u).CopyTo(fakeNpdm, 0x74);
            System.Text.Encoding.ASCII.GetBytes("ACI0").CopyTo(fakeNpdm, 0x80);

            var meta = new byte[(npdmAtZero ? 8 + fakeNpdm.Length : 0) +
                                (8 + nacp.Length) + (8 + jpeg.Length) + (8 + titleBytes.Length) * 2];
            int mo = 0;
            if (npdmAtZero) Tlv(meta, 0x0000, fakeNpdm, ref mo);
            Tlv(meta, 0x0002, nacp, ref mo);
            Tlv(meta, 0x0003, jpeg, ref mo);
            Tlv(meta, 0x0004, titleBytes, ref mo);
            Tlv(meta, 0x0005, titleBytes, ref mo);

            var toc = new byte[0x30 + 0x40];
            System.Text.Encoding.ASCII.GetBytes("TOC\x01").CopyTo(toc, 0);
            BitConverter.GetBytes(1u).CopyTo(toc, 4);
            BitConverter.GetBytes(0u).CopyTo(toc, 8);
            BitConverter.GetBytes(0ul).CopyTo(toc, 0x10);
            BitConverter.GetBytes((ulong)toc.Length).CopyTo(toc, 0x18);
            BitConverter.GetBytes(1ul).CopyTo(toc, 0x20);
            ulong tocOff = 0x80;
            ulong metaOff = (tocOff + (ulong)toc.Length + 15) / 16 * 16;
            ulong fileSize = metaOff + (ulong)meta.Length;
            int r = 0x30;
            BitConverter.GetBytes(0x040015100B514001ul).CopyTo(toc, r);
            BitConverter.GetBytes(0u).CopyTo(toc, r + 0x08);
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x0C);
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(toc, r + 0x10);
            BitConverter.GetBytes(0u).CopyTo(toc, r + 0x14);
            toc[r + 0x18] = 0;
            BitConverter.GetBytes(metaOff).CopyTo(toc, r + 0x20);
            BitConverter.GetBytes((uint)meta.Length).CopyTo(toc, r + 0x28);
            var sb = new byte[0x80];
            System.Text.Encoding.ASCII.GetBytes("NUP\x01").CopyTo(sb, 0);
            BitConverter.GetBytes(tocOff).CopyTo(sb, 0x08);
            BitConverter.GetBytes((ulong)toc.Length).CopyTo(sb, 0x10);
            using (var shaTmp = SHA256.Create())
                shaTmp.ComputeHash(toc).CopyTo(sb, 0x18);
            BitConverter.GetBytes(metaOff).CopyTo(sb, 0x38);
            BitConverter.GetBytes(fileSize).CopyTo(sb, 0x40);
            BitConverter.GetBytes(1u).CopyTo(sb, 0x48);
            using (var s = SHA256.Create())
            {
                var u = new byte[13];
                BitConverter.GetBytes(0x040015100B514001ul).CopyTo(u, 0);
                Array.Copy(s.ComputeHash(u), 0, sb, 0x50, 16);
            }
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(sb);
            fs.Write(toc);
            fs.Write(new byte[metaOff - tocOff - (ulong)toc.Length]);
            fs.Write(meta);
        }

            if (args.Length >= 1 && args[0] == "test-zero-npdm")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "nup_zero_npdm_test.nup");
                string dst = Path.Combine(Path.GetTempPath(), "nup_zero_npdm_test_edited.nup");
                if (File.Exists(dst)) File.Delete(dst);
                BuildPackedNacpNup(tmp, false, true);
                byte[] srcSha = SHA256.HashData(File.ReadAllBytes(tmp));
                var srcTlvs = NupCore.ReadTlvs(tmp, NupCore.Inspect(tmp).Pkgs[0]);
                if (srcTlvs[0].Type != 0x0000 || !NupCore.IsNpdmPayload(srcTlvs[0].Payload))
                    throw new Exception("样本 TLV0000 应为 NPDM");

                var opt = new NupCore.WriteOptions { NewName = "超级马力欧兄弟 惊奇" };
                NupCore.WriteNewFile(tmp, dst, 0, opt, null);
                var dstTlvs = NupCore.ReadTlvs(dst, NupCore.Inspect(dst).Pkgs[0]);
                if (dstTlvs.Any(t => t.Type == 0x0000))
                    throw new Exception("输出不应保留 TLV0000 的 NPDM");
                var npdm = dstTlvs.FirstOrDefault(t => t.Type == 0x0001);
                if (npdm == null || !NupCore.IsNpdmPayload(npdm.Payload))
                    throw new Exception("输出应将 NPDM 规范化到 TLV0001");
                string v = NupCore.CStr(dstTlvs.First(t => t.Type == 0x0004).Payload, 0, 16).Trim();
                if (v != "1.2.1") throw new Exception("TLV0004 版本应为 1.2.1，实际 " + v);
                string nameOut = NupCore.CStr(dstTlvs.First(t => t.Type == 0x0005).Payload, 0, 64).Trim();
                if (nameOut != "超级马力欧兄弟 惊奇") throw new Exception("TLV0005 名称错误: " + nameOut);
                if (!NupCore.IsValidJpeg(dstTlvs.First(t => t.Type == 0x0003).Payload))
                    throw new Exception("TLV0003 图标丢失");
                var nacp = dstTlvs.First(t => t.Type == 0x0002).Payload;
                if (NupCore.CStr(nacp, 0x3060, 0x10).Trim() != "1.2.1")
                    throw new Exception("NACP 版本号丢失");
                if (!SHA256.HashData(File.ReadAllBytes(tmp)).SequenceEqual(srcSha))
                    throw new Exception("源文件被改动");
                Console.WriteLine("PASS: TLV0000 误放 NPDM 自动规范化为 TLV0001，SeedSwap 读取不再错位");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-packed-nacp")
            {
                foreach (bool broken in new[] { false, true })
                {
                    string tag = broken ? "broken" : "packed";
                    string tmp = Path.Combine(Path.GetTempPath(), "nup_" + tag + "_nacp_test.nup");
                    string dst = Path.Combine(Path.GetTempPath(), "nup_" + tag + "_nacp_test_edited.nup");
                    if (File.Exists(dst)) File.Delete(dst);
                    BuildPackedNacpNup(tmp, broken);
                    byte[] srcSha = SHA256.HashData(File.ReadAllBytes(tmp));
                    var info = NupCore.Inspect(tmp);
                    if (!info.TocShaOk || !info.SizeOk) throw new Exception(tag + " 样本容器校验失败");
                    var srcNacp = NupCore.ReadTlvs(tmp, info.Pkgs[0]).First(t => t.Type == 0x0002).Payload;
                    if (srcNacp[NupCore.NacpTitlesFormat] != 1)
                        throw new Exception(tag + " 样本 0x3215 应为 1");
                    if (NupCore.IsPackedNacp(srcNacp) != !broken)
                        throw new Exception(tag + " 样本 packed 判定不符");
                    var r = NupCore.Resolve(NupCore.Analyze(info, tmp));
                    if (!r.Name.Contains("Super Mario Bros."))
                        throw new Exception(tag + " 应正确读出名称，实际 '" + r.Name + "'");
                    if (r.DisplayVersion != "1.2.1")
                        throw new Exception(tag + " 版本应为 1.2.1，实际 '" + r.DisplayVersion + "'");

                    var opt = new NupCore.WriteOptions { NewName = "超级马力欧兄弟 惊奇" };
                    NupCore.WriteNewFile(tmp, dst, 0, opt, null);
                    var dstTlvs = NupCore.ReadTlvs(dst, NupCore.Inspect(dst).Pkgs[0]);
                    var nacp = dstTlvs.First(t => t.Type == 0x0002).Payload;
                    var titles = NupCore.ReadNacpTitles(nacp);
                    if (titles[0, 0] != "超级马力欧兄弟 惊奇" || titles[1, 0] != "超级马力欧兄弟 惊奇")
                        throw new Exception(tag + " 写入后名称不正确: " + titles[0, 0]);
                    if (titles[0, 1] != "Nintendo")
                        throw new Exception(tag + " 写入后发行商丢失: '" + titles[0, 1] + "'");
                    if (NupCore.CStr(nacp, 0x3060, 0x10).Trim() != "1.2.1")
                        throw new Exception(tag + " 写入后版本应保留 1.2.1");
                    if (!NupCore.IsValidJpeg(dstTlvs.First(t => t.Type == 0x0003).Payload))
                        throw new Exception(tag + " 图标丢失");
                    if (broken)
                    {
                        if (nacp[NupCore.NacpTitlesFormat] != 0)
                            throw new Exception("损坏的 packed 应自动降级为明文（0x3215=0）");
                    }
                    else
                    {
                        if (nacp[NupCore.NacpTitlesFormat] != 1 || !NupCore.IsPackedNacp(nacp))
                            throw new Exception("合法 packed 应保持压缩格式且解压有效");
                    }
                    if (!SHA256.HashData(File.ReadAllBytes(tmp)).SequenceEqual(srcSha))
                        throw new Exception(tag + " 源文件被改动");
                    Console.WriteLine($"PASS: {tag} NACP 标题表读写正确（损坏包自动降级修复、合法 packed 保持格式）");
                }
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-long-version")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "nup_long_ver_test.nup");
                string dst = Path.Combine(Path.GetTempPath(), "nup_long_ver_test_edited.nup");
                if (File.Exists(dst)) File.Delete(dst);
                BuildLongVersionNup(tmp);
                byte[] srcSha = SHA256.HashData(File.ReadAllBytes(tmp));
                var info = NupCore.Inspect(tmp);
                if (!info.TocShaOk || !info.SizeOk) throw new Exception("样本容器校验失败");
                var st = NupCore.Analyze(info, tmp);
                var r = NupCore.Resolve(st);
                if (r.DisplayVersion != "1.2.1" || r.VersionSource != "pkg0 TLV0002 0x3060")
                    throw new Exception($"超长 TLV0004 应被忽略并回退到 NACP 版本，实际 '{r.DisplayVersion}' 来源 {r.VersionSource}");
                if (!r.Name.Contains("Super Mario Bros. Wonder"))
                    throw new Exception("加密 NACP 名称槽应回退到可读标题，实际 '" + r.Name + "'");
                var opt = new NupCore.WriteOptions { NewName = "超级马力欧兄弟 惊奇" };
                NupCore.WriteNewFile(tmp, dst, 0, opt, null);
                var dstInfo = NupCore.Inspect(dst);
                var dstTlvs = NupCore.ReadTlvs(dst, dstInfo.Pkgs[0]);
                var nacp = dstTlvs.First(t => t.Type == 0x0002).Payload;
                string dv = NupCore.CStr(nacp, 0x3060, 0x10).Trim();
                if (dv != "1.2.1") throw new Exception("写入后版本应保持 1.2.1，实际 " + dv);
                string tlv4 = NupCore.CStr(dstTlvs.First(t => t.Type == 0x0004).Payload, 0, 64).Trim();
                if (tlv4 != "1.2.1") throw new Exception("写入后 TLV0004 应为 1.2.1，实际 " + tlv4);
                if (!SHA256.HashData(File.ReadAllBytes(tmp)).SequenceEqual(srcSha))
                    throw new Exception("源文件被改动");
                Console.WriteLine("PASS: TLV0004 误填长标题回退 NACP 版本，修改信息成功且保留 1.2.1");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-full")
            {
                string tmp = Path.Combine(Path.GetTempPath(), "nup_full_test.nup");
                string dst = Path.Combine(Path.GetTempPath(), "nup_full_test_edited.nup");
                BuildMinimalNup(tmp);
                var info0 = NupCore.Inspect(tmp);
                Console.WriteLine($"构造样本: {new FileInfo(tmp).Length} 字节 tocsha={info0.TocShaOk}");

                // 16 语言：只给 zh-CN(14) 和 en-US(0) 填不同名字
                var names = new string[16];
                names[0] = "Zelda English";
                names[14] = "塞尔达 中文";
                var pubs = new string[16];
                pubs[14] = "任天堂";

                var overrides = new System.Collections.Generic.Dictionary<string, string>
                {
                    ["startup_user_account"] = "0x1",
                    ["data_loss_confirmation"] = "0x1",
                    ["video_capture"] = "0x2",
                    ["presence_group_id"] = "0x04003F40232DE001",
                    ["save_owner"] = "placeholder", // 故意用错 key，应被拒绝
                };
                overrides.Remove("save_owner");
                overrides["save_data_owner_id"] = "0x04003F40232DE002";
                overrides["temporary_storage"] = "0x8000000";

                var opt = new NupCore.WriteOptions
                {
                    NewName = "基础名",
                    NewPublisher = "BasePub",
                    DisplayVersion = "2.0.0",
                    LangNames = names,
                    LangPublishers = pubs,
                    NacpOverrides = overrides,
                    PkgVersion = 0x20000,          // 版本覆盖
                    PkgTitleId = 0x04003F40232DE999, // title id 覆盖 → UUID 应变化
                    PkgKind = 0,
                };
                var res = NupCore.WriteNewFile(tmp, dst, 0, opt, new Progress<string>(m => Console.WriteLine("  " + m)));
                Console.WriteLine("写入结果:\n" + res.Summary);

                var info = NupCore.Inspect(dst);
                Console.WriteLine($"输出校验: tocsha={info.TocShaOk} sizeok={info.SizeOk}");
                var p = info.Pkgs[0];
                Console.WriteLine($"pkg: title=0x{p.TitleId:X16} ver=0x{p.Version:X} kind={p.Kind}");
                var tlvs = NupCore.ReadTlvs(dst, p);
                var nacp = tlvs.First(t => t.Type == 0x0002).Payload;
                Console.WriteLine($"NACP len={nacp.Length}");
                foreach (var f in NupCore.NacpFields)
                    Console.WriteLine($"  {f.Key,-24} = {NupCore.GetFieldString(nacp, f)}");
                Console.WriteLine($"name[0]={NupCore.CStr(nacp,0,0x200)} | name[14]={NupCore.CStr(nacp,14*0x300,0x200)} | pub[14]={NupCore.CStr(nacp,14*0x300+0x200,0x100)}");
                Console.WriteLine($"源样本 TOC(未变): {NupCore.Inspect(tmp).TocShaOk}");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-foldermeta")
            {
                string root = Path.Combine(Path.GetTempPath(), "nup_foldermeta_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string src = Path.Combine(root, "src");
                string outNup = Path.Combine(root, "packed.nup");
                try
                {
                    Directory.CreateDirectory(Path.Combine(src, "base", "exefs"));
                    Directory.CreateDirectory(Path.Combine(src, "base", "romfs"));
                    Directory.CreateDirectory(Path.Combine(src, "base", "control"));
                    var oldNacp = new byte[0x4000];
                    System.Text.Encoding.UTF8.GetBytes("Old Game").CopyTo(oldNacp, 0);
                    System.Text.Encoding.UTF8.GetBytes("OldPub").CopyTo(oldNacp, 0x200);
                    System.Text.Encoding.ASCII.GetBytes("1.0.0").CopyTo(oldNacp, 0x3060);
                    var oldIcon = new byte[512]; oldIcon[0] = 0xFF; oldIcon[1] = 0xD8; oldIcon[2] = 0xFF;
                    File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main"), new byte[] { 1, 2, 3, 4 });
                    File.WriteAllBytes(Path.Combine(src, "base", "romfs", "a.bin"), new byte[] { 9, 9, 9 });
                    File.WriteAllBytes(Path.Combine(src, "base", "control", "control.nacp"), oldNacp);
                    File.WriteAllBytes(Path.Combine(src, "base", "control", "icon.jpg"), oldIcon);
                    string manifest = "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"04009B802881A000\",\"version\":0,\"kind\":0,\"flags\":0,\"metadata\":[[2,\"" +
                        Convert.ToBase64String(oldNacp) + "\"],[3,\"" + Convert.ToBase64String(oldIcon) + "\"],[4,\"" +
                        Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("1.0.0")) + "\"]]}]}";
                    File.WriteAllText(Path.Combine(src, "nup-manifest.json"), manifest);

                    var specs = NupArchive.ReadFolderPackages(src);
                    if (specs.Count != 1 || specs[0].Tlvs.Count != 3) throw new Exception("文件夹元数据读取失败");
                    var pkgs = new List<PkgRecord> { new PkgRecord
                    {
                        TitleId = specs[0].TitleId, Version = specs[0].Version, Kind = specs[0].Kind, Flags = specs[0].Flags,
                        Exefs = 0, Romfs = 0,
                    } };
                    var st = NupCore.AnalyzeMeta(pkgs, specs.Select(s => s.Tlvs).ToList());
                    var resolved = NupCore.Resolve(st);
                    if (resolved.Name != "Old Game" || resolved.Publisher != "OldPub" || resolved.DisplayVersion != "1.0.0" || resolved.Icon == null)
                        throw new Exception($"初始信息解析不符: {resolved.Summary()}");
                    Console.WriteLine("读取文件夹: " + resolved.Summary().Replace("\n", " | "));

                    var newIcon = new byte[600]; newIcon[0] = 0xFF; newIcon[1] = 0xD8; newIcon[2] = 0xFF; newIcon[3] = 0xE0;
                    var opt = new NupCore.WriteOptions
                    {
                        NewName = "塞尔达 中文版",
                        NewPublisher = "任天堂",
                        DisplayVersion = "2.0.0",
                        IconJpeg = newIcon,
                    };
                    var errs = NupCore.ValidateOptions(opt);
                    if (errs.Count > 0) throw new Exception("参数校验失败: " + string.Join("; ", errs));
                    var edited = specs.Select(s => new NupArchive.PkgSpec
                    {
                        Rel = s.Rel, TitleId = s.TitleId, Version = s.Version, Kind = s.Kind, Flags = s.Flags,
                        Tlvs = s.Tlvs.Select(t => new Tlv(t.Type, (byte[])t.Payload.Clone())).ToList(),
                    }).ToList();
                    byte[] nacp = NupCore.ApplyMetaOptions(edited[0].Tlvs, opt, resolved.Nacp, "2.0.0", edited[0].TitleId);
                    var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        [Path.Combine(src, "base", "control", "control.nacp")] = nacp,
                        [Path.Combine(src, "base", "control", "icon.jpg")] = newIcon,
                    };
                    var packRes = NupArchive.Pack(src, outNup, new PackOptions
                    {
                        Level = 3, Verify = true,
                        PkgSpecsOverride = edited, FileOverrides = overrides,
                    });
                    Console.WriteLine($"压制完成: {packRes.Size:N0} 字节, {packRes.Files} 文件");

                    using (var ar = NupArchive.Open(outNup))
                    {
                        ar.Verify();
                        var tlvs = ar.Packages[0].Tlvs;
                        var gotNacp = tlvs.First(t => t.Type == 0x0002).Payload;
                        var gotIcon = tlvs.First(t => t.Type == 0x0003).Payload;
                        var gotVer = System.Text.Encoding.UTF8.GetString(tlvs.First(t => t.Type == 0x0004).Payload);
                        if (NupCore.CStr(gotNacp, 0, 0x200) != "塞尔达 中文版" ||
                            NupCore.CStr(gotNacp, 0x200, 0x100) != "任天堂" ||
                            NupCore.CStr(gotNacp, 0x3060, 0x10) != "2.0.0" || gotVer != "2.0.0")
                            throw new Exception("压制后 TLV 元数据不正确");
                        if (!gotIcon.SequenceEqual(newIcon)) throw new Exception("压制后 TLV 图标不正确");
                        var treeNacp = ar.Files[ar.Packages[0].Files["control/control.nacp"]];
                        var treeIcon = ar.Files[ar.Packages[0].Files["control/icon.jpg"]];
                        using (var ms = new MemoryStream())
                        {
                            ar.CopyFileTo(treeNacp.Index, ms);
                            if (!ms.ToArray().SequenceEqual(nacp)) throw new Exception("树内 control.nacp 未同步修改");
                        }
                        using (var ms = new MemoryStream())
                        {
                            ar.CopyFileTo(treeIcon.Index, ms);
                            if (!ms.ToArray().SequenceEqual(newIcon)) throw new Exception("树内 control/icon.jpg 未同步修改");
                        }
                    }
                    if (!File.ReadAllBytes(Path.Combine(src, "base", "control", "control.nacp")).SequenceEqual(oldNacp) ||
                        !File.ReadAllBytes(Path.Combine(src, "base", "control", "icon.jpg")).SequenceEqual(oldIcon))
                        throw new Exception("源文件夹被改动（应只读）");

                    // 无 manifest 的目录布局：从 control 文件解析
                    File.Delete(Path.Combine(src, "nup-manifest.json"));
                    var specs2 = NupArchive.ReadFolderPackages(src);
                    var st2 = NupCore.AnalyzeMeta(new[] { new PkgRecord { TitleId = specs2[0].TitleId, Exefs = 0, Romfs = 0 } },
                        specs2.Select(s => s.Tlvs).ToList());
                    var r2 = NupCore.Resolve(st2);
                    if (r2.Name != "Old Game" || r2.DisplayVersion != "1.0.0")
                        throw new Exception("无 manifest 布局解析失败: " + r2.Summary());
                    Console.WriteLine("无 manifest 布局: " + r2.Summary().Replace("\n", " | "));
                    Console.WriteLine("PASS: 首页双模式文件夹元数据读取 / 修改 / 内存覆盖压制 / 源目录只读");
                    return 0;
                }
                finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            }

            if (args.Length >= 3 && args[0] == "test-extract")
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = NupArchive.Extract(args[1], args[2], new ExtractOptions());
                sw.Stop();
                Console.WriteLine($"解压完成: {res.Files} 文件, {res.Packages} pkg, {sw.ElapsedMilliseconds} ms");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "test-pack-homedirect")
            {
                bool direct = args.Length >= 4 && args[1] == "direct";
                string folder = direct ? args[2] : args[1];
                string outNup = direct ? args[3] : args[2];
                var pvSw = System.Diagnostics.Stopwatch.StartNew();
                var pv = NupArchive.PreviewHomeDirect(folder);
                pvSw.Stop();
                Console.WriteLine("压制前预分析: " + pv.Summary);
                Console.WriteLine($"  预分析耗时: {pvSw.ElapsedMilliseconds} ms  shared={pv.SharedFiles} upper={pv.ExpandBytesUpper:N0} B");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = NupArchive.Pack(folder, outNup, new PackOptions { HomeDirectOrder = direct });
                sw.Stop();
                foreach (var l in res.Lines) Console.WriteLine(l);
                var est = NupHomeOrder.Estimate(outNup);
                Console.WriteLine($"输出 HOME 单调: {est.OriginalMonotonic}  需要重组: {est.NeedsReorder}  backwards={est.OriginalBackwards}  max_gap={est.OriginalMaxGap}");
                Console.WriteLine($"直装优先复验: {res.HomeDirectVerified}  展开跨 title 文件: {res.HomeDirectExpandedFiles}  多占: {res.HomeDirectExpandedBytes:N0} B");
                Console.WriteLine($"耗时: {sw.ElapsedMilliseconds} ms");
                return 0;
            }
            if (args.Length >= 2 && args[0] == "test-pack-homedirect-synth")
            {
                // 构造 base + addon 含跨 pkg 重复文件的文件夹，对比默认压制与直装优先压制
                string root = args[1];
                if (Directory.Exists(root)) Directory.Delete(root, true);
                string work = Path.Combine(root, "src");
                Directory.CreateDirectory(Path.Combine(work, "base", "romfs"));
                File.WriteAllText(Path.Combine(work, "dump-info.json"), "{\"title_id\":\"040015100B514001\"}");
                string dlcRel = "dlc/010015100B514001/0";
                Directory.CreateDirectory(Path.Combine(work, dlcRel.Replace('/', Path.DirectorySeparatorChar), "romfs"));
                var rng = new Random(20261227);
                byte[] shared = new byte[3 << 20];
                rng.NextBytes(shared);
                byte[] baseOnly = new byte[1 << 20];
                rng.NextBytes(baseOnly);
                byte[] dlcOnly = new byte[1 << 20];
                rng.NextBytes(dlcOnly);
                byte[] zOnly = new byte[1 << 20];
                rng.NextBytes(zOnly);
                // base 字典序 a < shared < z，使默认跨 pkg 去重后共享 extent 的 addon 目标偏移
                // 先于 base 后续 z.bin 出现，构成 HOME 目标倒退（触发回退）
                File.WriteAllBytes(Path.Combine(work, "base", "romfs", "a.bin"), baseOnly);
                File.WriteAllBytes(Path.Combine(work, "base", "romfs", "shared.bin"), shared);
                File.WriteAllBytes(Path.Combine(work, "base", "romfs", "z.bin"), zOnly);
                File.WriteAllBytes(Path.Combine(work, dlcRel.Replace('/', Path.DirectorySeparatorChar), "romfs", "d.bin"), dlcOnly);
                File.WriteAllBytes(Path.Combine(work, dlcRel.Replace('/', Path.DirectorySeparatorChar), "romfs", "shared.bin"), shared);
                Console.WriteLine("ReadFolderPackages: " + string.Join(" | ", NupArchive.ReadFolderPackages(work).Select(s => s.Rel + " kind=" + s.Kind + " tid=" + s.TitleId.ToString("X16"))));
                var pv = NupArchive.PreviewHomeDirect(work);
                using (var preCts = new CancellationTokenSource())
                {
                    preCts.Cancel();
                    bool preCanceled = false;
                    try { NupArchive.PreviewHomeDirect(work, null, preCts.Token); }
                    catch (OperationCanceledException) { preCanceled = true; }
                    if (!preCanceled) throw new Exception("压制前预分析未响应取消令牌");
                    Console.WriteLine("压制前预分析取消令牌: PASS");
                }
                Console.WriteLine("压制前预分析: " + pv.Summary);
                Console.WriteLine($"  明细: monotonic={pv.Monotonic} backwards={pv.Backwards} maxGap={pv.MaxGap} shared={pv.SharedFiles} upper={pv.ExpandBytesUpper}");
                if (!pv.NeedsReorder || pv.SharedFiles < 1 || pv.ExpandBytesUpper < shared.Length)
                    throw new Exception("压制前预分析未识别出需要重组与增容上界");
                string outDefault = Path.Combine(root, "default.nup");
                string outDirect = Path.Combine(root, "direct.nup");
                if (File.Exists(outDefault)) File.Delete(outDefault);
                if (File.Exists(outDirect)) File.Delete(outDirect);
                var rDef = NupArchive.Pack(work, outDefault, new PackOptions { HomeDirectOrder = false });
                var rDir = NupArchive.Pack(work, outDirect, new PackOptions { HomeDirectOrder = true });
                var eDef = NupHomeOrder.Estimate(outDefault);
                var eDir = NupHomeOrder.Estimate(outDirect);
                Console.WriteLine("默认压制: " + string.Join(" | ", rDef.Lines.Skip(3)));
                Console.WriteLine($"  单调={eDef.OriginalMonotonic} 需要重组={eDef.NeedsReorder} 去重={rDef.Duplicates}");
                Console.WriteLine("直装优先: " + string.Join(" | ", rDir.Lines.Skip(3)));
                Console.WriteLine($"  单调={eDir.OriginalMonotonic} 需要重组={eDir.NeedsReorder} 去重={rDir.Duplicates} 展开={rDir.HomeDirectExpandedFiles} ({rDir.HomeDirectExpandedBytes:N0} B)");
                if (!rDir.HomeDirectVerified || !eDir.OriginalMonotonic || eDir.NeedsReorder || rDir.HomeDirectExpandedFiles < 1)
                    throw new Exception("直装优先压制未达到 HOME 单调 / 展开跨 title 共享");
                if (rDef.Duplicates < 1 || !eDef.NeedsReorder)
                    throw new Exception("默认压制应保留跨 pkg 去重并触发跨 title 共享导致的回退");
                // 解压两边并核对文件 SHA 完全一致
                foreach (var nup in new[] { outDefault, outDirect })
                {
                    string ext = Path.Combine(root, Path.GetFileNameWithoutExtension(nup) + "_ext");
                    if (Directory.Exists(ext)) Directory.Delete(ext, true);
                    NupArchive.Extract(nup, ext, new ExtractOptions());
                    foreach (var rel in new[] { "base/romfs/a.bin", "base/romfs/shared.bin", "base/romfs/z.bin",
                        dlcRel + "/romfs/d.bin", dlcRel + "/romfs/shared.bin" })
                    {
                        byte[] got = File.ReadAllBytes(Path.Combine(ext, rel.Replace('/', Path.DirectorySeparatorChar)));
                        byte[] want = rel.EndsWith("shared.bin") ? shared : rel.EndsWith("d.bin") ? dlcOnly
                            : rel.EndsWith("z.bin") ? zOnly : baseOnly;
                        if (!got.SequenceEqual(want)) throw new Exception("解压内容不一致: " + rel + " in " + nup);
                    }
                }
                // 模拟「修改 NUP 信息后另存 + 用户选择重组策略」的串联流程
                string saved = Path.Combine(root, "saved_meta.nup");
                string savedDirect = Path.Combine(root, "saved_meta_reordered.nup");
                if (File.Exists(saved)) File.Delete(saved);
                if (File.Exists(savedDirect)) File.Delete(savedDirect);
                NupCore.WriteFile(outDefault, saved, -1,
                    new NupCore.WriteOptions { DisplayVersion = "1.2.3" },
                    new Progress<string>(_ => { }));
                var eSaved = NupHomeOrder.Estimate(saved);
                if (!eSaved.NeedsReorder || eSaved.SharedDiffExtents < 1 || eSaved.Delta <= 0)
                    throw new Exception("改信息另存后应识别出仍会走回退及增容");
                var infoSaved = NupCore.Inspect(saved);
                if (!infoSaved.SizeOk || !infoSaved.TocShaOk)
                    throw new Exception("改信息另存输出结构校验失败");
                NupHomeOrder.Reorder(saved, savedDirect);
                var eSavedDirect = NupHomeOrder.Estimate(savedDirect);
                var infoDirect = NupCore.Inspect(savedDirect);
                if (!infoDirect.SizeOk || !infoDirect.TocShaOk)
                    throw new Exception("另存后重组输出结构校验失败");
                if (!eSavedDirect.OriginalMonotonic || eSavedDirect.NeedsReorder)
                    throw new Exception("另存后重组输出未达到 HOME 单调");
                string versionAfter = NupCore.Resolve(NupCore.Analyze(infoDirect, savedDirect)).DisplayVersion;
                if (versionAfter != "1.2.3")
                    throw new Exception("重组后元数据改动丢失，实际版本: " + versionAfter);
                Console.WriteLine($"另存串联验证: 另存判定需重组=True（共享 {eSaved.SharedDiffExtents} 块，增容 {eSaved.Delta:N0} B），" +
                    $"重组后单调={eSavedDirect.OriginalMonotonic}，版本={versionAfter}");
                Console.WriteLine("PASS: 直装优先压制与改信息另存重组策略均按 HOME 单调规划、解压内容一致");
                return 0;
            }
            if (args.Length >= 2 && args[0] == "test-homeorder-estimate")
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var e = NupHomeOrder.Estimate(args[1]);
                sw.Stop();
                Console.WriteLine(e.Summary);
                Console.WriteLine($"需要重组: {(e.NeedsReorder ? "YES" : "NO")}  需要 TOC 标准化: {(e.NeedTocStandardize ? "YES" : "NO")}");
                Console.WriteLine($"耗时: {sw.ElapsedMilliseconds} ms");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "test-homeorder-apply")
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var e = NupHomeOrder.Reorder(args[1], args[2],
                    new Progress<string>(m => Console.WriteLine("  " + m)),
                    new Progress<int>(p => { if (p % 10 == 0) Console.WriteLine("  progress=" + p + "%"); }));
                sw.Stop();
                Console.WriteLine(e.Summary);
                Console.WriteLine($"需要重组: {(e.NeedsReorder ? "YES" : "NO")}  需要 TOC 标准化: {(e.NeedTocStandardize ? "YES" : "NO")}");
                Console.WriteLine($"耗时: {sw.ElapsedMilliseconds} ms");
                return 0;
            }

            if (args.Length >= 1 && args[0] == "test-toc-relocate")
            {
                string root = Path.Combine(Path.GetTempPath(), "nup_tocreloc_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                string src = Path.Combine(root, "src"), baseNup = Path.Combine(root, "base.nup");
                string tailNup = Path.Combine(root, "tail.nup"), fixedNup = Path.Combine(root, "tail_tochdr.nup");
                try
                {
                    Directory.CreateDirectory(Path.Combine(src, "base", "exefs"));
                    Directory.CreateDirectory(Path.Combine(src, "base", "romfs"));
                    byte[] npdm = new byte[0x300];
                    System.Text.Encoding.ASCII.GetBytes("META").CopyTo(npdm, 0);
                    BitConverter.GetBytes(0x80u).CopyTo(npdm, 0x70);
                    BitConverter.GetBytes(0x40u).CopyTo(npdm, 0x74);
                    BitConverter.GetBytes(0xC0u).CopyTo(npdm, 0x78);
                    BitConverter.GetBytes(0x240u).CopyTo(npdm, 0x7C);
                    System.Text.Encoding.ASCII.GetBytes("ACI0").CopyTo(npdm, 0x80);
                    BitConverter.GetBytes(0x0100E95004038000UL).CopyTo(npdm, 0x90);
                    System.Text.Encoding.ASCII.GetBytes("ACID").CopyTo(npdm, 0x2C0);
                    BitConverter.GetBytes(0x0100000000000000UL).CopyTo(npdm, 0x2D0);
                    BitConverter.GetBytes(0x0100E9500403FFFFUL).CopyTo(npdm, 0x2D8);
                    byte[] nacp = new byte[0x4000];
                    BitConverter.GetBytes(0x0001u).CopyTo(nacp, 0x302C);
                    nacp[0x3025] = 1;
                    System.Text.Encoding.UTF8.GetBytes("1.0.0").CopyTo(nacp, 0x3060);
                    System.Text.Encoding.UTF8.GetBytes("TOC Test").CopyTo(nacp, 0);
                    File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main.npdm"), npdm);
                    File.WriteAllBytes(Path.Combine(src, "base", "romfs", "payload.bin"),
                        Enumerable.Range(0, 4096).Select(i => (byte)(i * 13)).ToArray());
                    string meta = "[[" + 1 + ",\"" + Convert.ToBase64String(npdm) + "\"],[" + 2 + ",\"" + Convert.ToBase64String(nacp) + "\"]]";
                    File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                        "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"0100E95004038000\",\"version\":69632,\"kind\":0,\"flags\":0,\"metadata\":" + meta + "}]}");
                    NupArchive.Pack(src, baseNup, new PackOptions { Level = 3, Verify = true });

                    var bi = NupCore.Inspect(baseNup);
                    ulong blobOff = BitConverter.ToUInt64(bi.Sb, 0x38);
                    byte[] toc = bi.Toc;
                    long payloadLen = bi.Size - (long)blobOff;
                    long newTocOff = (long)blobOff + payloadLen;
                    byte[] gap = new byte[blobOff - 0x80UL];
                    Array.Copy(toc, 0, gap, 0, Math.Min(gap.Length, toc.Length));
                    byte[] tsb = (byte[])bi.Sb.Clone();
                    NupCore.PutU64(tsb, 0x08, (ulong)newTocOff);
                    NupCore.PutU64(tsb, 0x40, (ulong)(newTocOff + toc.Length));
                    using (var fo = File.Create(tailNup))
                    {
                        fo.Write(tsb);
                        fo.Write(gap);
                        using (var fi = File.OpenRead(baseNup))
                        {
                            fi.Position = (long)blobOff;
                            fi.CopyTo(fo);
                        }
                        fo.Write(toc);
                    }
                    var ti = NupCore.Inspect(tailNup);
                    if (!ti.SizeOk || !ti.TocShaOk || ti.TocOffset != (ulong)newTocOff)
                        throw new Exception("合成尾部 TOC 包无效");

                    var drep = NupDiagnostics.Run(tailNup);
                    if (drep.FailCount != 1 || !drep.Items.Any(x => x.Level == DiagLevel.Fail && x.Title.Contains("TOC 位于文件尾部")))
                        throw new Exception("尾部 TOC 应触发诊断 FAIL:\n" + string.Join("\n", drep.Lines));
                    var dConc = drep.Items.LastOrDefault(x => x.Section == "结论");
                    if (dConc == null || dConc.Level == DiagLevel.Ok ||
                        !(dConc.Detail ?? "").Contains("TOC 前置修复") ||
                        !(dConc.Title ?? "").Contains("故障"))
                        throw new Exception("含尾部 TOC 故障的结论不得判 PASS，且应指向 TOC 前置修复:\n" + string.Join("\n", drep.Lines));
                    var e0 = NupHomeOrder.Estimate(tailNup);
                    if (!e0.CanRelocateToc || e0.NeedsReorder)
                        throw new Exception("尾部 TOC 包应可轻量修复且无需游戏重组");
                    var p0 = NupTocRelocate.Inspect(tailNup);
                    if (!p0.Needed || !p0.CanRelocate || p0.NewSize != newTocOff)
                        throw new Exception("TOC 前置预分析错误");

                    NupTocRelocate.Relocate(tailNup, fixedNup);
                    var fi2 = NupCore.Inspect(fixedNup);
                    if (new FileInfo(fixedNup).Length != newTocOff || !fi2.SizeOk || !fi2.TocShaOk ||
                        fi2.TocOffset != 0x80 || BitConverter.ToUInt64(fi2.Sb, 0x38) != blobOff ||
                        !fi2.Uuid.SequenceEqual(ti.Uuid) || !fi2.Toc.AsSpan().SequenceEqual(toc))
                        throw new Exception("TOC 前置输出 superblock / TOC / UUID 不符");
                    var d2 = NupDiagnostics.Run(fixedNup);
                    if (d2.FailCount != 0 || d2.WarnCount != 0 ||
                        d2.Items.Any(x => x.Title.Contains("TOC 位于文件尾部") || x.Title.Contains("TOC 不在标准位置")) ||
                        !(d2.Items.LastOrDefault(x => x.Section == "结论")?.Title ?? "").Contains("未发现结构性故障"))
                        throw new Exception("修复后不应再有 TOC 位置故障，结论应为 PASS:\n" + string.Join("\n", d2.Lines));
                    if (NupHomeOrder.Estimate(fixedNup).CanRelocateToc)
                        throw new Exception("修复后 CanRelocateToc 应为 false");
                    using (var a = File.OpenRead(tailNup)) using (var b = File.OpenRead(fixedNup))
                    {
                        a.Position = (long)blobOff; b.Position = (long)blobOff;
                        byte[] ba = new byte[1 << 16], bb = new byte[1 << 16];
                        long rem = newTocOff - (long)blobOff;
                        while (rem > 0)
                        {
                            int cnt = (int)Math.Min(ba.Length, rem);
                            if (a.Read(ba, 0, cnt) != cnt || b.Read(bb, 0, cnt) != cnt || !ba.AsSpan(0, cnt).SequenceEqual(bb.AsSpan(0, cnt)))
                                throw new Exception("payload 逐字节不一致");
                            rem -= cnt;
                        }
                    }
                    // 头部空间不足时应拒绝轻量修复
                    byte[] tsb2 = (byte[])tsb.Clone();
                    NupCore.PutU64(tsb2, 0x38, 0x90UL);
                    string tightNup = Path.Combine(root, "tight.nup");
                    using (var fo = File.Create(tightNup))
                    {
                        fo.Write(tsb2);
                        using (var fi = File.OpenRead(tailNup)) { fi.Position = 0x80; fi.CopyTo(fo); }
                    }
                    var tightPlan = NupTocRelocate.Inspect(tightNup);
                    if (tightPlan.CanRelocate || string.IsNullOrEmpty(tightPlan.Reason))
                        throw new Exception("头部空间不足应拒绝轻量 TOC 前置");

                    // 头部空间不足时重组页应放行，且重组输出把 TOC 前置到 0x80 后诊断恢复全 PASS。
                    var tightEst = NupHomeOrder.Estimate(tightNup);
                    if (!tightEst.NeedTocStandardize || tightEst.CanRelocateToc || tightEst.NeedsReorder ||
                        !tightEst.Monotonic || !tightEst.AdviceShort.Contains("重组"))
                        throw new Exception("头部空间不足的尾部 TOC 包应放行重组入口:\n" + tightEst.Summary);
                    var tightDiag = NupDiagnostics.Run(tightNup);
                    if (!tightDiag.Items.Any(x => x.Level == DiagLevel.Fail &&
                        x.Title.Contains("TOC 位于文件尾部") && (x.Detail ?? "").Contains("游戏文件重组")))
                        throw new Exception("尾部 TOC FAIL 详情应指向重组页:\n" + string.Join("\n", tightDiag.Lines));
                    string tightFixed = Path.Combine(root, "tight_fixed.nup");
                    NupHomeOrder.Reorder(tightNup, tightFixed);
                    var tfInfo = NupCore.Inspect(tightFixed);
                    if (!tfInfo.SizeOk || !tfInfo.TocShaOk || tfInfo.TocOffset != 0x80 ||
                        !tfInfo.Uuid.SequenceEqual(ti.Uuid) || NupHomeOrder.Estimate(tightFixed).NeedTocStandardize)
                        throw new Exception("重组后 TOC 应已前置到 0x80 且摘要/UUID 一致");
                    var tfDiag = NupDiagnostics.Run(tightFixed);
                    if (tfDiag.FailCount != 0 || tfDiag.WarnCount != 0)
                        throw new Exception("重组后诊断不应残留 TOC 位置故障:\n" + string.Join("\n", tfDiag.Lines));
                    L10n.SetLang("en");
                    var enTight = NupDiagnostics.Run(tightNup);
                    L10n.SetLang("zh");
                    if (enTight.Lines.Any(x => System.Text.RegularExpressions.Regex.IsMatch(x, "[\\u4e00-\\u9fff]")) ||
                        !enTight.Items.Any(x => x.Level == DiagLevel.Fail && (x.Detail ?? "").Contains("File Reorder")))
                        throw new Exception("英文尾部 TOC 诊断应无中文残留并指向 File Reorder:\n" + string.Join("\n", enTight.Lines));

                    Console.WriteLine($"PASS: 尾部 TOC 诊断 FAIL + 结论非 PASS + 轻量前置修复（{toc.Length} B TOC 搬到 0x80，" +
                        $"{newTocOff - (long)blobOff} B payload 逐字节一致，sb.file_size={newTocOff}）；头部空间不足时重组放行并复验通过");
                }
                finally { try { Directory.Delete(root, true); } catch { } }
                return 0;
            }

            if (args.Length >= 1 && (args[0] == "test-surgical-fix" || args[0] == "test-version-zero" ||
                                     args[0] == "test-nacp-flags" || args[0] == "test-diag-extra" ||
                                     args[0] == "test-nacp-fix"))
            {
                string mode = args[0];
                string root = Path.Combine(Path.GetTempPath(), "nup_surg_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                try
                {
                    byte[] Lz4Lit(byte[] raw)
                    {
                        int n = raw.Length;
                        var bytes = new List<byte>();
                        int token = Math.Min(n, 15) << 4;
                        bytes.Add((byte)token);
                        int rem = n - 15;
                        while (rem >= 255) { bytes.Add(255); rem -= 255; }
                        if (n >= 15) bytes.Add((byte)rem);
                        bytes.AddRange(raw);
                        return bytes.ToArray();
                    }
                    (string Nup, byte[] Payload, byte[] Nacp) Build(uint pkgVersion, byte startupUser, uint langMask, string dispVer, int nsoMode = 0, bool garbledTitles = false, byte titlesFormat = 0, bool staleMetaNpdm = false, bool realSaveCache = false)
                    {
                        string src = Path.Combine(root, mode + "_src");
                        Directory.CreateDirectory(Path.Combine(src, "base", "exefs"));
                        Directory.CreateDirectory(Path.Combine(src, "base", "romfs"));
                        Directory.CreateDirectory(Path.Combine(src, "base", "control"));
                        byte[] npdm = new byte[0x300];
                        System.Text.Encoding.ASCII.GetBytes("META").CopyTo(npdm, 0);
                        BitConverter.GetBytes(0x80u).CopyTo(npdm, 0x70);
                        BitConverter.GetBytes(0x40u).CopyTo(npdm, 0x74);
                        BitConverter.GetBytes(0xC0u).CopyTo(npdm, 0x78);
                        BitConverter.GetBytes(0x240u).CopyTo(npdm, 0x7C);
                        System.Text.Encoding.ASCII.GetBytes("ACI0").CopyTo(npdm, 0x80);
                        BitConverter.GetBytes(0x0100E95004038000UL).CopyTo(npdm, 0x90);
                        System.Text.Encoding.ASCII.GetBytes("ACID").CopyTo(npdm, 0x2C0);
                        BitConverter.GetBytes(0x0100000000000000UL).CopyTo(npdm, 0x2D0);
                        BitConverter.GetBytes(0x0100E9500403FFFFUL).CopyTo(npdm, 0x2D8);
                        byte[] nacp = new byte[0x4000];
                        nacp[0x3025] = startupUser;
                        BitConverter.GetBytes(langMask).CopyTo(nacp, 0x302C);
                        System.Text.Encoding.UTF8.GetBytes(dispVer).CopyTo(nacp, 0x3060);
                        System.Text.Encoding.UTF8.GetBytes("Surgical Test").CopyTo(nacp, 0);
                        nacp[NupCore.NacpTitlesFormat] = titlesFormat;
                        if (realSaveCache)
                        {
                            // FF2 _fixed 真包：存档 256 MiB / 日志 128 MiB，缓存 0/0（非零且非兜底值）
                            const ulong MiB = 1024UL * 1024;
                            BitConverter.GetBytes(256UL * MiB).CopyTo(nacp, 0x3080);
                            BitConverter.GetBytes(128UL * MiB).CopyTo(nacp, 0x3088);
                        }
                        if (garbledTitles)
                            for (int i = 0; i < 0x3000; i++) nacp[i] = 0xFF;
                        byte[] payload = Enumerable.Range(0, 4096).Select(i => (byte)(i * 13)).ToArray();
                        byte[] random = new byte[8192];
                        uint seed = 0x12345678u;
                        for (int i = 0; i < random.Length; i++) { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; random[i] = (byte)seed; }
                        File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main.npdm"), npdm);
                        File.WriteAllBytes(Path.Combine(src, "base", "romfs", "payload.bin"), payload);
                        File.WriteAllBytes(Path.Combine(src, "base", "romfs", "random.bin"), random);
                        File.WriteAllBytes(Path.Combine(src, "base", "control", "control.nacp"), nacp);
                        if (nsoMode == 3 || nsoMode == 4)
                        {
                            // FF2 _fixed 同形态：三段 LZ4 与头内 SHA-256 全部合法，但 text 段后留空洞、
                            // 三段总长 < 文件长；mode=4 额外破坏 text SHA 以验证仍能检出真实损坏。
                            byte[] tRaw = Enumerable.Range(0, 0x40).Select(i => (byte)(i ^ 0x5A)).ToArray();
                            byte[] rRaw = Enumerable.Range(0, 0x30).Select(i => (byte)(i ^ 0xA5)).ToArray();
                            byte[] dRaw = Enumerable.Range(0, 0x20).Select(i => (byte)(i * 7)).ToArray();
                            byte[] tBlk = Lz4Lit(tRaw), rBlk = Lz4Lit(rRaw), dBlk = Lz4Lit(dRaw);
                            uint tOff = 0x100, rOff = tOff + (uint)tBlk.Length + 0x20;
                            uint dOff = rOff + (uint)rBlk.Length;
                            byte[] nso = new byte[dOff + (uint)dBlk.Length + 0x10];
                            System.Text.Encoding.ASCII.GetBytes("NSO0").CopyTo(nso, 0);
                            NupCore.PutU32(nso, 0x10, tOff);
                            NupCore.PutU32(nso, 0x18, (uint)tRaw.Length);
                            NupCore.PutU32(nso, 0x20, rOff);
                            NupCore.PutU32(nso, 0x28, (uint)rRaw.Length);
                            NupCore.PutU32(nso, 0x30, dOff);
                            NupCore.PutU32(nso, 0x38, (uint)dRaw.Length);
                            NupCore.PutU32(nso, 0x60, (uint)tBlk.Length);
                            NupCore.PutU32(nso, 0x64, (uint)rBlk.Length);
                            NupCore.PutU32(nso, 0x68, (uint)dBlk.Length);
                            SHA256.HashData(tRaw).CopyTo(nso, 0xA0);
                            SHA256.HashData(rRaw).CopyTo(nso, 0xC0);
                            SHA256.HashData(dRaw).CopyTo(nso, 0xE0);
                            if (nsoMode == 4) nso[0xA0] ^= 0xFF;
                            Buffer.BlockCopy(tBlk, 0, nso, (int)tOff, tBlk.Length);
                            Buffer.BlockCopy(rBlk, 0, nso, (int)rOff, rBlk.Length);
                            Buffer.BlockCopy(dBlk, 0, nso, (int)dOff, dBlk.Length);
                            File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main"), nso);
                        }
                        else if (nsoMode != 0)
                        {
                            // NSO0 三段链式自洽：0x10/0x20/0x30 文件偏移，0x60/0x64/0x68 压缩长度
                            byte[] nso = new byte[0x190];
                            System.Text.Encoding.ASCII.GetBytes("NSO0").CopyTo(nso, 0);
                            NupCore.PutU32(nso, 0x10, nsoMode == 1 ? 0x100u : 0u);
                            NupCore.PutU32(nso, 0x18, 0x200u);
                            NupCore.PutU32(nso, 0x20, 0x140u);
                            NupCore.PutU32(nso, 0x28, 0x100u);
                            NupCore.PutU32(nso, 0x30, 0x170u);
                            NupCore.PutU32(nso, 0x38, 0x80u);
                            NupCore.PutU32(nso, 0x60, 0x40u);
                            NupCore.PutU32(nso, 0x64, 0x30u);
                            NupCore.PutU32(nso, 0x68, 0x20u);
                            File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main"), nso);
                        }
                        byte[] metaNpdm = npdm;
                        if (staleMetaNpdm)
                        {
                            // base/update 合并残留：meta TLV 0001 沿用旧 base 的短副本，
                            // ProgramId / ACID 范围与 exefs/main.npdm 一致，仅 ACI0 size 不同。
                            metaNpdm = new byte[npdm.Length - 16];
                            Buffer.BlockCopy(npdm, 0, metaNpdm, 0, metaNpdm.Length);
                            NupCore.PutU32(metaNpdm, 0x74, 0x30u);
                        }
                        string meta = "[[" + 1 + ",\"" + Convert.ToBase64String(metaNpdm) + "\"],[" + 2 + ",\"" +
                                      Convert.ToBase64String(nacp) + "\"],[" + 4 + ",\"" +
                                      Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(dispVer)) + "\"],[" + 6 + ",\"" +
                                      Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Test Publisher")) + "\"]]";
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"0100E95004038000\",\"version\":" +
                            pkgVersion + ",\"kind\":0,\"flags\":0,\"metadata\":" + meta + "}]}");
                        string nup = Path.Combine(src, "in_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".nup");
                        NupArchive.Pack(src, nup, new PackOptions { Level = 3, Verify = true });
                        return (nup, payload, nacp);
                    }
                    void CleanDiag(string path, bool fullSha = true)
                    {
                        var rep = NupDiagnostics.Run(path, fullSha: fullSha);
                        if (rep.FailCount != 0 || rep.WarnCount != 0)
                            throw new Exception("预期 0 FAIL / 0 WARN，实际 " + rep.FailCount + " / " + rep.WarnCount +
                                                ":\n" + string.Join("\n", rep.Lines));
                    }

                    if (mode == "test-surgical-fix")
                    {
                        var built = Build(0x00010000, 1, 0x0001, "1.0.0");
                        var before = NupCore.Inspect(built.Nup);
                        string donor = Path.Combine(root, "donor.bin");
                        File.WriteAllBytes(donor, built.Payload);
                        // 篡改 payload.bin 的一条存储字节，制造与 SF6 相同的 file record 摘要不符
                        int payloadIdx = -1;
                        using (var ar = NupArchive.Open(built.Nup))
                        {
                            if (!ar.Packages[0].Files.TryGetValue("romfs/payload.bin", out payloadIdx))
                                throw new Exception("未找到 romfs/payload.bin 记录");
                            using var fs = new FileStream(built.Nup, FileMode.Open, FileAccess.ReadWrite);
                            fs.Position = (long)ar.Files[payloadIdx].Offset;
                            int b = fs.ReadByte();
                            fs.Position = (long)ar.Files[payloadIdx].Offset;
                            fs.WriteByte((byte)(b ^ 0xFF));
                        }
                        var badRep = NupDiagnostics.Run(built.Nup, fullSha: true);
                        if (badRep.FailCount != 1 || !badRep.BadFileIndices.Contains(payloadIdx))
                            throw new Exception("篡改后应检出恰好 1 条坏文件:\n" + string.Join("\n", badRep.Lines));
                        string out1 = Path.Combine(root, "fixed.nup");
                        // 来源文件不能与当前诊断包（目标包）相同
                        try
                        {
                            NupSurgicalFix.PlanReplaceFile(built.Nup, "#" + payloadIdx, built.Nup, out1);
                            throw new Exception("来源文件与目标包相同时应拒绝生成替换计划");
                        }
                        catch (InvalidDataException ex)
                        {
                            if (!ex.Message.Contains("来源文件不能与目标文件相同"))
                                throw new Exception("拒绝自我替换的报错文案不正确: " + ex.Message);
                        }
                        // 下拉框条目形如 "#11 re_chunk_000.pak.patch_001.pak"，必须按 # 后的数字索引解析
                        var planCombo = NupSurgicalFix.PlanReplaceFile(built.Nup, "#" + payloadIdx + " payload.bin", donor, out1);
                        if (!planCombo.CanExecute)
                            throw new Exception("带文件名说明的 #索引下拉文本应正常解析: " + planCombo.Reason);
                        var plan = NupSurgicalFix.PlanReplaceFile(built.Nup, "#" + payloadIdx, donor, out1);
                        if (!plan.CanExecute) throw new Exception("文件替换计划不可执行: " + plan.Reason);
                        var res = NupSurgicalFix.Execute(plan);
                        if (res.OutputPath != out1 || File.Exists(out1 + ".partial"))
                            throw new Exception("文件替换提交/临时文件清理失败");
                        CleanDiag(out1);
                        var after = NupCore.Inspect(out1);
                        if (!after.Uuid.SequenceEqual(before.Uuid))
                            throw new Exception("文件替换不应改变 UUID");
                        using (var a0 = NupArchive.Open(built.Nup)) using (var a1 = NupArchive.Open(out1))
                        {
                            if (a0.Files.Count != a1.Files.Count) throw new Exception("文件记录数量变化");
                            for (int i = 0; i < a0.Files.Count; i++)
                            {
                                if (i == payloadIdx) continue;
                                var x = a0.Files[i]; var y = a1.Files[i];
                                if (x.Offset != y.Offset || x.Stored != y.Stored || x.Size != y.Size ||
                                    !x.Sha.SequenceEqual(y.Sha))
                                    throw new Exception("非替换文件记录 #" + i + " 发生非预期改动");
                            }
                        }
                        // 源自文件未被修改
                        var stillBad = NupDiagnostics.Run(built.Nup, fullSha: true);
                        if (stillBad.FailCount != 1) throw new Exception("源包被意外改写");
                        // 追加分支：用 codec=0 的不可压缩文件，donor 比原记录大
                        int rawIdx;
                        using (var ar = NupArchive.Open(out1))
                        {
                            if (!ar.Packages[0].Files.TryGetValue("romfs/random.bin", out rawIdx))
                                throw new Exception("未找到 romfs/random.bin");
                            if (ar.Files[rawIdx].Codec != 0) throw new Exception("random.bin 应存为 codec=0");
                        }
                        string bigDonor = Path.Combine(root, "big.bin");
                        File.WriteAllBytes(bigDonor, Enumerable.Repeat((byte)0x5A, 12000).ToArray());
                        string out2 = Path.Combine(root, "appended.nup");
                        var plan2 = NupSurgicalFix.PlanReplaceFile(out1, "#" + rawIdx, bigDonor, out2);
                        if (!plan2.CanExecute || !plan2.DryRunLines.Any(x => x.Contains("追加")))
                            throw new Exception("大 donor 应走追加分支: " + plan2.Reason);
                        NupSurgicalFix.Execute(plan2);
                        CleanDiag(out2);
                        if (new FileInfo(out2).Length <= new FileInfo(built.Nup).Length)
                            throw new Exception("追加分支应增大文件大小");
                        Console.WriteLine("PASS: 文件替换（坏文件检出 → 原地/追加替换 → 全量 SHA 0 FAIL/0 WARN、TOC/UUID 不变、原件只读、非替换区 0 DIFF）");
                    }
                    else if (mode == "test-version-zero")
                    {
                        var built = Build(0, 1, 0x0001, "1.2.3");
                        var rep = NupDiagnostics.Run(built.Nup);
                        if (rep.VersionZeroPkgs.Count != 1 || rep.SuggestedDisplayVersion != "1.2.3")
                            throw new Exception("version==0 诊断应给出建议版本 1.2.3:\n" + string.Join("\n", rep.Lines));
                        string out1 = Path.Combine(root, "verfix.nup");
                        var plan = NupSurgicalFix.PlanFixVersionZero(built.Nup, out1);
                        if (!plan.CanExecute) throw new Exception("版本修复计划不可执行: " + plan.Reason);
                        NupSurgicalFix.Execute(plan);
                        var after = NupCore.Inspect(out1);
                        if (after.Pkgs[0].Version != 0x00010203)
                            throw new Exception("version 应为 0x00010203，实际 0x" + after.Pkgs[0].Version.ToString("X"));
                        if (after.Uuid.SequenceEqual(NupCore.Inspect(built.Nup).Uuid))
                            throw new Exception("版本变化后 UUID 必须重算");
                        CleanDiag(out1);
                        Console.WriteLine("PASS: pkg.version==0 一键修复（NACP 0x3060 → 0x00010203，UUID 重算，全量复验通过）");
                    }
                    else if (mode == "test-nacp-flags")
                    {
                        var built = Build(0x00010000, 0, 0x0001, "1.0.0");
                        var rep = NupDiagnostics.Run(built.Nup);
                        if (!rep.NeedStartupUserFix || !rep.NeedChineseLangBits)
                            throw new Exception("应检出 0x3025==0 与缺中文位");
                        string out1 = Path.Combine(root, "userfix.nup");
                        var p1 = NupSurgicalFix.PlanFixNacpFlags(built.Nup, out1, SurgicalKind.FixStartupUser);
                        if (!p1.CanExecute) throw new Exception("启动选用户修复计划不可执行: " + p1.Reason);
                        NupSurgicalFix.Execute(p1);
                        using (var ar = NupArchive.Open(out1))
                        {
                            var titles = NupCore.ReadNacpTitles(ar.Packages[0].Tlvs.First(t => t.Type == 0x0002).Payload);
                            byte[] nacp = ar.Packages[0].Tlvs.First(t => t.Type == 0x0002).Payload;
                            if (nacp[0x3025] != 1) throw new Exception("meta NACP 0x3025 应为 1");
                            using var s = ar.OpenFile(ar.Packages[0].Files["control/control.nacp"]);
                            using var ms = new MemoryStream(); s.CopyTo(ms);
                            if (ms.ToArray()[0x3025] != 1) throw new Exception("control.nacp 文件记录 0x3025 未同步");
                        }
                        CleanDiag(out1);
                        string out2 = Path.Combine(root, "langfix.nup");
                        var p2 = NupSurgicalFix.PlanFixNacpFlags(out1, out2, SurgicalKind.AddChineseLangBits);
                        if (!p2.CanExecute) throw new Exception("中文位修复计划不可执行: " + p2.Reason);
                        NupSurgicalFix.Execute(p2);
                        using (var ar = NupArchive.Open(out2))
                        {
                            byte[] nacp = ar.Packages[0].Tlvs.First(t => t.Type == 0x0002).Payload;
                            uint mask = NupCore.U32(nacp, 0x302C);
                            if ((mask & 0x6000u) != 0x6000u) throw new Exception("中文位 bit13/14 未置起");
                            var titles = NupCore.ReadNacpTitles(nacp);
                            if (string.IsNullOrEmpty(titles[13, 0]) || string.IsNullOrEmpty(titles[14, 0]))
                                throw new Exception("中文槽占位标题未填");
                        }
                        CleanDiag(out2);
                        Console.WriteLine("PASS: 0x3025 / 0x302C 安全同步（meta TLV 与 control.nacp 文件记录双写，全量复验通过）");
                    }
                    else if (mode == "test-diag-extra")
                    {
                        var built = Build(0x00010000, 1, 0x0001, "1.0.0");
                        var rep = NupDiagnostics.Run(built.Nup);
                        if (!rep.Items.Any(x => x.Section == "版本一致性") || !rep.Items.Any(x => x.Section == "NSO 段头"))
                            throw new Exception("诊断应包含版本一致性与 NSO 段头检查");
                        if (rep.Items.Any(x => x.Section == "S2E merged_romfs"))
                            throw new Exception("S1 命名空间包不应触发 merged_romfs 检查");
                        if (rep.FileNames.Count != rep.FileCount || rep.FileNames.Count < 3)
                            throw new Exception("诊断报告应填充文件名列表供文件替换下拉使用");
                        // SF6 v1.0.17 同类：pkg.version=0 但有合法显示版本 + 合法 NSO0 三段自洽，不得误报 FAIL
                        var sf6like = Build(0, 1, 0xF8FD, "1.0.17", 1);
                        var repSf6 = NupDiagnostics.Run(sf6like.Nup);
                        if (repSf6.Items.Any(x => (x.Section == "版本一致性" || x.Section == "NSO 段头") && x.Level == DiagLevel.Fail))
                            throw new Exception("合法 NSO0 + pkg.version=0 且有显示版本不应报 FAIL:\n" + string.Join("\n", repSf6.Lines));
                        if (!repSf6.Items.Any(x => x.Section == "NSO 段头" && x.Level == DiagLevel.Ok))
                            throw new Exception("合法 NSO0 段头应报 OK:\n" + string.Join("\n", repSf6.Lines));
                        if (repSf6.VersionZeroPkgs.Count != 1 || repSf6.SuggestedDisplayVersion != "1.0.17")
                            throw new Exception("version 0 修复建议字段应保留（HOME 显示异常时仍可一键修）");
                        // 绿色 PASS（0 FAIL / 0 WARN）时即使存在 INFO 级条件性可选修复，也不显示 ▶ 提示行
                        var cleanOpt = Build(0, 1, 1u, "1.0.17", 1);
                        var repClean = NupDiagnostics.Run(cleanOpt.Nup);
                        if (repClean.FailCount != 0 || repClean.WarnCount != 0 || !repClean.HasRepairAction ||
                            repClean.VersionZeroPkgs.Count != 1 ||
                            (repClean.Items.LastOrDefault(x => x.Section == "结论")?.Detail ?? "").Contains("▶"))
                            throw new Exception("绿色 PASS 不应输出任何 ▶ 修复提示行:\n" + string.Join("\n", repClean.Lines));
                        // 反向：无显示版本的 pkg.version=0 仅影响 HOME 版本显示/更新提示，不影响安装与启动，降 WARN 而非 FAIL
                        var noVer = Build(0, 1, 0x7FF, "", 1);
                        var repNoVer = NupDiagnostics.Run(noVer.Nup);
                        if (repNoVer.FailCount != 0 ||
                            !repNoVer.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Warn))
                            throw new Exception("pkg.version=0 且无合法显示版本应报 WARN 而非 FAIL:\n" + string.Join("\n", repNoVer.Lines));
                        if ((repNoVer.Items.LastOrDefault(x => x.Section == "结论")?.Title ?? "").Contains("结构性/兼容性故障"))
                            throw new Exception("仅 WARN 时结论不应提示结构性/兼容性故障");
                        var badNso = Build(0x00010000, 1, 0x7FF, "1.0.0", 2);
                        var repBadNso = NupDiagnostics.Run(badNso.Nup);
                        if (!repBadNso.Items.Any(x => x.Section == "NSO 段头" && x.Level == DiagLevel.Fail))
                            throw new Exception("损坏的 NSO0 段头应报 FAIL");
                        if (!(repBadNso.Items.LastOrDefault(x => x.Section == "结论")?.Title ?? "").Contains("结构性/兼容性故障"))
                            throw new Exception("存在 FAIL 时结论仍应提示结构性/兼容性故障");
                        // 仅 WARN 时结论应为中性 INFO，措辞不把非故障提示说成「诊断未全部通过」
                        var repWarnOnly = Build(0x00010000, 0, 0x7FF, "1.0.0", 1);
                        var repWo = NupDiagnostics.Run(repWarnOnly.Nup);
                        if (repWo.FailCount != 0 || repWo.WarnCount == 0)
                            throw new Exception("应构造出 0 FAIL / 有 WARN 的样本");
                        var woConc = repWo.Items.LastOrDefault(x => x.Section == "结论");
                        if (woConc == null || woConc.Level != DiagLevel.Info ||
                            !woConc.Title.Contains("未发现影响安装或启动的故障") || woConc.Title.Contains("诊断未全部通过"))
                            throw new Exception("仅 WARN 的结论应为 INFO 且措辞区分为非故障提示:\n" + (woConc?.Title ?? "无结论"));
                        // ▶ 修复提示行仅在「本页确有可用一键修复」时输出，供 UI 橘色醒目显示
                        if (!repWo.HasRepairAction || !(woConc.Detail ?? "").Contains("▶ 本页有可用修复"))
                            throw new Exception("本页有「修复启动时选用户」可用时，结论应输出 ▶ 修复提示行:\n" + (woConc.Detail ?? "无详情"));
                        // FF2 _fixed 同形态：NSO 三段有未引用空隙但 LZ4 解压与头内 SHA 全吻合，不得 FAIL
                        var ff2Nso = Build(0x00080000, 1, 0xFFFF, "8.0.0", 3, false, 0, true, true);
                        var repFf2 = NupDiagnostics.Run(ff2Nso.Nup);
                        if (repFf2.FailCount != 0 ||
                            !repFf2.Items.Any(x => x.Section == "NSO 段头" && x.Level == DiagLevel.Ok) ||
                            !repFf2.Items.Any(x => x.Title.Contains("meta TLV 0001") && x.Level == DiagLevel.Warn) ||
                            !repFf2.Items.Any(x => x.Title.Contains("已声明支持但名称为空") && x.Level == DiagLevel.Warn))
                            throw new Exception("FF2 _fixed 同形态（非紧密 NSO + 旧 meta TLV 0001 + 0xFFFF 空 control）不应报 FAIL:\n" +
                                                string.Join("\n", repFf2.Lines));
                        var ff2Conc = repFf2.Items.LastOrDefault(x => x.Section == "结论");
                        if (ff2Conc == null || ff2Conc.Level != DiagLevel.Info ||
                            !ff2Conc.Title.Contains($"未发现影响安装或启动的故障，另有 {repFf2.WarnCount} 项非故障提示"))
                            throw new Exception("FF2 _fixed 同形态结论应区分非故障提示，不写「诊断未全部通过」:\n" + (ff2Conc?.Title ?? "无结论"));
                        if (repFf2.HasRepairAction || (ff2Conc.Detail ?? "").Contains("▶"))
                            throw new Exception("FF2 _fixed 同形态没有本页一键修复，不应显示 ▶ 修复提示行:\n" + (ff2Conc.Detail ?? "无详情"));
                        // 反向：非紧密布局但头内 SHA 不符仍须 FAIL
                        var ff2BadSha = Build(0x00080000, 1, 0xFFFF, "8.0.0", 4);
                        if (!NupDiagnostics.Run(ff2BadSha.Nup).Items.Any(x => x.Section == "NSO 段头" && x.Level == DiagLevel.Fail))
                            throw new Exception("非紧密 NSO 的 SHA 不符必须报 FAIL");
                        // DAVE S2E 同形态：TLV 0004 / NACP 0x3060 = "v1.0.5.1111"，pkg.version=0 且真机可正常安装
                        if (NupSurgicalFix.ParseDisplayVersion("v1.0.5.1111") != 0x10005u ||
                            NupSurgicalFix.ParseDisplayVersion("1.0.17") != 0x10011u ||
                            NupSurgicalFix.ParseDisplayVersion("v1.0") != 0x10000u ||
                            NupSurgicalFix.ParseDisplayVersion("0.1") != 0x100u ||
                            NupSurgicalFix.ParseDisplayVersion("1.0.30000") != 0x10000u ||
                            !NupSurgicalFix.IsDisplayVersion("1.0.30000") ||
                            NupSurgicalFix.IsDisplayVersion("Only English") ||
                            NupSurgicalFix.ParseDisplayVersion("v1.0.5.x") != null ||
                            NupSurgicalFix.ParseDisplayVersion("Only English") != null)
                            throw new Exception("ParseDisplayVersion 应接受 v 前缀 + 2~4 段（含 5 位 build 号按 a.b.0 近似）并拒绝非法格式");
                        var daveLike = Build(0, 1, 0xF8DD, "v1.0.5.1111", 1);
                        var repDave = NupDiagnostics.Run(daveLike.Nup);
                        if (repDave.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Fail) ||
                            repDave.SuggestedDisplayVersion != "v1.0.5.1111" || repDave.VersionZeroPkgs.Count != 1)
                            throw new Exception("v1.0.5.1111 + pkg.version=0 不应误报 FAIL:\n" + string.Join("\n", repDave.Lines));
                        // 上古卷轴4 重制版同形态：TLV 0004 / NACP 0x3060 = "0.1"（两段），pkg.version=0 且真机可正常安装
                        var ob4Like = Build(0, 1, 0xC0DF, "0.1", 1, false, 1, false, true);
                        var repOb4 = NupDiagnostics.Run(ob4Like.Nup);
                        if (repOb4.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Fail) ||
                            repOb4.SuggestedDisplayVersion != "0.1" || repOb4.VersionZeroPkgs.Count != 1 || !repOb4.HasRepairAction)
                            throw new Exception("两段版本 0.1 + pkg.version=0 不应误报 FAIL:\n" + string.Join("\n", repOb4.Lines));
                        // 丝之歌同形态：TLV 0004 / NACP 0x3060 = "1.0.30000"（5 位 build 号），pkg.version=0 且真机可正常安装
                        var silksongLike = Build(0, 1, 0x0001, "1.0.30000", 1);
                        var repSilk = NupDiagnostics.Run(silksongLike.Nup);
                        if (repSilk.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Fail) ||
                            repSilk.SuggestedDisplayVersion != "1.0.30000" || repSilk.VersionZeroPkgs.Count != 1 || !repSilk.HasRepairAction)
                            throw new Exception("5 位 build 号版本 1.0.30000 + pkg.version=0 不应误报 FAIL:\n" + string.Join("\n", repSilk.Lines));
                        // UUID 不符合权威算法（非标准 packer）应报 FAIL，但只读诊断不得中断后续结构/内容检查
                        var uuidBad = Build(0x00010000, 1, 0x0001, "1.0.0", 1);
                        using (var fs = new FileStream(uuidBad.Nup, FileMode.Open, FileAccess.ReadWrite))
                        {
                            byte[] u = new byte[16];
                            fs.Position = 0x50;
                            fs.ReadExactly(u, 0, 16);
                            for (int k = 0; k < 16; k++) u[k] ^= 0xFF;
                            fs.Position = 0x50;
                            fs.Write(u, 0, 16);
                        }
                        var repUuid = NupDiagnostics.Run(uuidBad.Nup);
                        if (repUuid.FailCount != 1 ||
                            !repUuid.Items.Any(x => x.Section == "容器" && x.Level == DiagLevel.Fail && x.Title.Contains("UUID")) ||
                            !repUuid.Items.Any(x => x.Section == "容器" && x.Level == DiagLevel.Ok && x.Title.Contains("extent")) ||
                            repUuid.FileCount == 0)
                            throw new Exception("UUID 不符应报 FAIL 但不得中断后续结构检查:\n" + string.Join("\n", repUuid.Lines));
                        // DD2 S2E 同形态：0x3215=1 但 0x0000 起是完整可读的 16 槽明文标题表，不得判「压缩流损坏」FAIL
                        var dd2Like = Build(0, 1, 0xF8FF, "1.4.20", 1, false, 1);
                        if (NupCore.GetNacpTitleState(dd2Like.Nacp) != NupCore.NacpTitleState.Plain)
                            throw new Exception("0x3215=1 + 可读明文标题应判 Plain");
                        var repDd2 = NupDiagnostics.Run(dd2Like.Nup);
                        if (repDd2.Items.Any(x => x.Section == "NACP 标题表" && x.Level == DiagLevel.Fail))
                            throw new Exception("DD2 形态（0x3215=1 明文可读）不应报标题表损坏 FAIL:\n" + string.Join("\n", repDd2.Lines));
                        // 反向：0x3215=1 且标题区全乱码仍须 FAIL
                        var garbled = Build(0x00010000, 1, 0xF8FF, "1.4.20", 1, true, 1, false, true);
                        var repGarbled = NupDiagnostics.Run(garbled.Nup);
                        if (NupCore.GetNacpTitleState(garbled.Nacp) != NupCore.NacpTitleState.Damaged ||
                            !repGarbled.Items.Any(x => x.Section == "NACP 标题表" && x.Level == DiagLevel.Fail))
                            throw new Exception("0x3215=1 且标题区全乱码必须报标题表损坏 FAIL");
                        if (repGarbled.HasRepairAction ||
                            (repGarbled.Items.LastOrDefault(x => x.Section == "结论")?.Detail ?? "").Contains("▶"))
                            throw new Exception("标题表损坏 FAIL 无本页一键修复，不应显示 ▶ 修复提示行");
                        // merged_romfs 四标记是 BOTW/TOTK 类合并本体的专有证据，且本项只读无处置建议：
                        // 普通 S2E 0/4 与半合并 2/4 均统一 INFO，不污染 WARN 结论
                        string s2eSrc = Path.Combine(root, "s2e_src");
                        Directory.CreateDirectory(Path.Combine(s2eSrc, "base", "romfs"));
                        Directory.CreateDirectory(Path.Combine(s2eSrc, "base", "exefs"));
                        File.WriteAllText(Path.Combine(s2eSrc, "base", "exefs", "main"), "NSO0");
                        File.WriteAllText(Path.Combine(s2eSrc, "base", "romfs", "payload.bin"), "ok");
                        string s2eMeta = "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"0400E95004038001\",\"version\":65536,\"kind\":0,\"flags\":0,\"metadata\":\"[]\"}]}";
                        File.WriteAllText(Path.Combine(s2eSrc, "nup-manifest.json"), s2eMeta);
                        string s2eNup = Path.Combine(root, "s2e.nup");
                        NupArchive.Pack(s2eSrc, s2eNup, new PackOptions { Level = 3, Verify = true });
                        var mr0 = NupDiagnostics.Run(s2eNup).Items.FirstOrDefault(x => x.Section == "S2E merged_romfs");
                        if (mr0 == null || mr0.Level != DiagLevel.Info || !mr0.Title.Contains("0/4"))
                            throw new Exception("普通 S2E 0/4 应为 INFO 而非 WARN:\n" + (mr0?.Title ?? "无该检查项"));
                        Directory.CreateDirectory(Path.Combine(s2eSrc, "base", "romfs", "System", "HeapSize"));
                        File.WriteAllText(Path.Combine(s2eSrc, "base", "romfs", "System", "AocUpgradeVersion.txt"), "1.0");
                        File.WriteAllText(Path.Combine(s2eSrc, "base", "romfs", "System", "HeapSize", "Product.Nin_NX_NVN.HeapDef.byml.zs"), "x");
                        string s2ePartial = Path.Combine(root, "s2e_partial.nup");
                        NupArchive.Pack(s2eSrc, s2ePartial, new PackOptions { Level = 3, Verify = true });
                        var mr2 = NupDiagnostics.Run(s2ePartial).Items.FirstOrDefault(x => x.Section == "S2E merged_romfs");
                        if (mr2 == null || mr2.Level != DiagLevel.Info || !mr2.Title.Contains("2/4"))
                            throw new Exception("半合并 S2E 2/4 应报 INFO:\n" + (mr2?.Title ?? "无该检查项"));
                        if (mr2.Detail == null || !mr2.Detail.Contains("2162-0102"))
                            throw new Exception("半合并 S2E 仍应保留 2162/2168 排查线索");
                        // 生化危机8 黄金版同形态：meta 缺 TLV 0002/0004，但 exefs/control.nacp 0x3060 = "1.1.0"
                        var re8Like = Build(0, 1, 0xF8FD, "1.1.0", 1);
                        string re8Src = Path.GetDirectoryName(re8Like.Nup);
                        File.WriteAllBytes(Path.Combine(re8Src, "base", "exefs", "control.nacp"), re8Like.Nacp);
                        string re8Manifest = Path.Combine(re8Src, "nup-manifest.json");
                        var re8Json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(re8Manifest)).AsObject();
                        var re8Pkg = re8Json["packages"].AsArray()[0].AsObject();
                        re8Pkg["version"] = 0;
                        var re8Meta = re8Pkg["metadata"].AsArray();
                        for (int k = re8Meta.Count - 1; k >= 0; k--)
                            if (re8Meta[k].AsArray()[0].GetValue<int>() == 2 || re8Meta[k].AsArray()[0].GetValue<int>() == 4)
                                re8Meta.RemoveAt(k);
                        File.WriteAllText(re8Manifest, re8Json.ToJsonString());
                        string re8Nup = Path.Combine(root, "re8_nacp_only.nup");
                        NupArchive.Pack(re8Src, re8Nup, new PackOptions { Level = 3, Verify = true });
                        var repRe8 = NupDiagnostics.Run(re8Nup);
                        if (repRe8.FailCount != 0 || repRe8.SuggestedDisplayVersion != "1.1.0" ||
                            !repRe8.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Info && x.Title.Contains("1.1.0")))
                            throw new Exception("exefs/control.nacp 0x3060 显示版本应消除 pkg.version=0 误报 FAIL:\n" + string.Join("\n", repRe8.Lines));
                        var re8Plan = NupSurgicalFix.PlanFixVersionZero(re8Nup, Path.Combine(root, "re8_verfix.nup"));
                        if (!re8Plan.CanExecute)
                            throw new Exception("exefs/control.nacp 显示版本也应支持「修复 HOME 版本 0.0.0」: " + re8Plan.Reason);
                        // 根目录 control.nacp 布局（生化危机8 黄金版真包实际形态）
                        File.Move(Path.Combine(re8Src, "base", "exefs", "control.nacp"),
                                  Path.Combine(re8Src, "base", "control.nacp"));
                        string re8RootNup = Path.Combine(root, "re8_root_nacp.nup");
                        NupArchive.Pack(re8Src, re8RootNup, new PackOptions { Level = 3, Verify = true });
                        var repRe8Root = NupDiagnostics.Run(re8RootNup);
                        if (repRe8Root.FailCount != 0 || repRe8Root.SuggestedDisplayVersion != "1.1.0")
                            throw new Exception("根目录 control.nacp 0x3060 显示版本也应消除 pkg.version=0 误报 FAIL:\n" + string.Join("\n", repRe8Root.Lines));
                        // 《马力欧网球 狂热》同形态：meta 无 TLV 0002/0004，且包内根本没有 control.nacp 文件记录，
                        // pkg.version=0 仅可能导致 HOME 显示 0.0.0 / 提示更新，降 WARN 不报 FAIL。
                        File.Delete(Path.Combine(re8Src, "base", "control.nacp"));
                        File.Delete(Path.Combine(re8Src, "base", "control", "control.nacp"));
                        string mtfNup = Path.Combine(root, "mtf_no_version.nup");
                        NupArchive.Pack(re8Src, mtfNup, new PackOptions { Level = 3, Verify = true });
                        var repMtf = NupDiagnostics.Run(mtfNup);
                        if (repMtf.FailCount != 0 || !string.IsNullOrEmpty(repMtf.SuggestedDisplayVersion) ||
                            !repMtf.Items.Any(x => x.Section == "版本一致性" && x.Level == DiagLevel.Warn))
                            throw new Exception("无 TLV 0004/0002 且无 control.nacp 的 pkg.version=0 应报 WARN 而非 FAIL:\n" + string.Join("\n", repMtf.Lines));
                        Console.WriteLine("PASS: B 档只读诊断增强（版本四处一致性 / NSO 段头真偏移与误报回归 / merged_romfs 统一 INFO / control.nacp 显示版本兜底 / 无版本降 WARN / FileNames 列表）");
                    }
                    else if (mode == "test-nacp-fix")
                    {
                        // 模拟 Case O：meta 缺 TLV 0002，仅有 NPDM/名称/发行商，NPDM ACI0 FAC 带 S1 save owner
                        const ulong MiB = 1024UL * 1024;
                        ulong pid = 0x04008A90274EC000UL, saveOwner = 0x0100D71004694000UL;
                        string src = Path.Combine(root, "mc_src");
                        Directory.CreateDirectory(Path.Combine(src, "base", "exefs"));
                        Directory.CreateDirectory(Path.Combine(src, "base", "romfs"));
                        byte[] npdm = new byte[0x440];
                        System.Text.Encoding.ASCII.GetBytes("META").CopyTo(npdm, 0);
                        BitConverter.GetBytes(0x80u).CopyTo(npdm, 0x70);
                        BitConverter.GetBytes(0x40u).CopyTo(npdm, 0x74);
                        BitConverter.GetBytes(0x140u).CopyTo(npdm, 0x78);
                        BitConverter.GetBytes(0x300u).CopyTo(npdm, 0x7C);
                        System.Text.Encoding.ASCII.GetBytes("ACI0").CopyTo(npdm, 0x80);
                        BitConverter.GetBytes(pid).CopyTo(npdm, 0x90);
                        BitConverter.GetBytes(0x40u).CopyTo(npdm, 0xA0); // ACI0 FAC offset -> 0xC0
                        BitConverter.GetBytes(0x40u).CopyTo(npdm, 0xA4); // FAC size
                        npdm[0xC0] = 1;                                    // FAC version
                        BitConverter.GetBytes(1UL).CopyTo(npdm, 0xC4);    // FS flags (no device save)
                        BitConverter.GetBytes(0x20u).CopyTo(npdm, 0xD4);  // SaveDataOwnerInfo offset -> 0xE0
                        BitConverter.GetBytes(0x20u).CopyTo(npdm, 0xD8);  // SaveDataOwnerInfo size
                        BitConverter.GetBytes(1u).CopyTo(npdm, 0xE0);     // SaveDataOwnerIdCount
                        npdm[0xE4] = 3;                                    // ReadWrite
                        BitConverter.GetBytes(saveOwner).CopyTo(npdm, 0xE8);
                        System.Text.Encoding.ASCII.GetBytes("ACID").CopyTo(npdm, 0x340);
                        BitConverter.GetBytes(0x0400000000010000UL).CopyTo(npdm, 0x350);
                        BitConverter.GetBytes(0x04FFFFFFFFFFFFFFUL).CopyTo(npdm, 0x358);
                        byte[] payload = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();
                        File.WriteAllBytes(Path.Combine(src, "base", "exefs", "main.npdm"), npdm);
                        File.WriteAllBytes(Path.Combine(src, "base", "romfs", "payload.bin"), payload);
                        string meta = "[[1,\"" + Convert.ToBase64String(npdm) + "\"],[" +
                                      "5,\"" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Minecraft Switch 2 Edition")) + "\"],[" +
                                      "6,\"" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Mojang Studios")) + "\"],[" +
                                      "8,\"" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Minecraft Switch 2 Edition")) + "\"]]";
                        File.WriteAllText(Path.Combine(src, "nup-manifest.json"),
                            "{\"format\":\"NupEditor NUP extraction v1\",\"packages\":[{\"path\":\"base\",\"title_id\":\"04008A90274EC000\",\"version\":262144,\"kind\":1,\"flags\":1,\"metadata\":" + meta + "}]}");
                        string nup = Path.Combine(src, "in_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".nup");
                        NupArchive.Pack(src, nup, new PackOptions { Level = 3, Verify = true });
                        var before = NupCore.Inspect(nup);
                        var rep = NupDiagnostics.Run(nup);
                        if (!rep.NeedNacpFix || !rep.HasRepairAction ||
                            !rep.Items.Any(x => x.Section == "NACP 完整性" && x.Level == DiagLevel.Warn) ||
                            !rep.Items.Any(x => x.Section == "语言掩码" && x.Level == DiagLevel.Info) ||
                            rep.FailCount != 0 || rep.WarnCount != 1 ||
                            !(rep.Items.LastOrDefault(x => x.Section == "结论")?.Title ?? "").Contains("未发现影响安装或启动的故障") ||
                            !rep.Lines.Any(l => l.Contains("[! WARN] pkg0 meta 缺 TLV 0002")) ||
                            !rep.Lines.Any(l => l.Contains("▶ 本页有可用修复")))
                            throw new Exception("缺 TLV 0002 应诊断 WARN（橘色、非 FAIL）、结论橘色、保留 NeedNacpFix/HasRepairAction:\n" +
                                                string.Join("\n", rep.Lines));
                        string dst = Path.Combine(root, "nacpfix.nup");
                        var plan = NupSurgicalFix.PlanFixNacp(nup, dst, 512, 1024);
                        if (!plan.CanExecute || !plan.DryRunLines.Any(l => l.Contains("0100D71004694000")))
                            throw new Exception("NACP 补齐计划应可执行并从 NPDM 解析出 save owner: " + plan.Reason);
                        NupSurgicalFix.Execute(plan);
                        var after = NupCore.Inspect(dst);
                        if (!after.Uuid.SequenceEqual(before.Uuid))
                            throw new Exception("补齐 NACP 不应改变 UUID");
                        using (var ar = NupArchive.Open(dst))
                        {
                            var tlvs = ar.Packages[0].Tlvs;
                            if (!tlvs.Any(t => t.Type == 0x0002) || !tlvs.Any(t => t.Type == 0x0004) ||
                                !tlvs.Any(t => t.Type == 0x0006))
                                throw new Exception("meta TLV 0002/0004/0006 应全部补齐，实际: " +
                                    string.Join(", ", tlvs.Select(t => $"{t.Type:X4}({t.Payload.Length}B)")));
                            byte[] nacp = tlvs.First(t => t.Type == 0x0002).Payload;
                            if (nacp.Length != NupCore.NacpSize) throw new Exception("NACP 应为 16 KiB");
                            if (NupCore.U64(nacp, 0x3080) != 512 * MiB || NupCore.U64(nacp, 0x3088) != 512 * MiB ||
                                NupCore.U64(nacp, 0x3148) != 512 * MiB || NupCore.U64(nacp, 0x3150) != 512 * MiB ||
                                NupCore.U64(nacp, 0x3170) != 1024 * MiB || NupCore.U64(nacp, 0x3178) != 256 * MiB ||
                                NupCore.U64(nacp, 0x3180) != 2560 * MiB || NupCore.U16(nacp, 0x3188) != 16)
                                throw new Exception("存档/缓存容量字段与默认 512/1024 MiB 推导不符");
                            if (NupCore.U64(nacp, 0x3038) != pid || NupCore.U64(nacp, 0x3078) != saveOwner ||
                                NupCore.U64(nacp, 0x3070) != pid + 0x1000 || nacp[0x3025] != 1)
                                throw new Exception("身份字段（含 NPDM save owner）未正确写入");
                            if (NupCore.CStr(nacp, 0x3060, 0x10).Trim() != "4.0.0")
                                throw new Exception("display version 应为 4.0.0");
                            var titles = NupCore.ReadNacpTitles(nacp);
                            if (titles[0, 0] != "Minecraft Switch 2 Edition" || titles[0, 1] != "Mojang Studios")
                                throw new Exception("16 槽名称/发行商未从 TLV 0005/0008 补齐");
                            using var s = ar.OpenFile(ar.Packages[0].Files["romfs/payload.bin"]);
                            using var ms = new MemoryStream(); s.CopyTo(ms);
                            if (!ms.ToArray().SequenceEqual(payload)) throw new Exception("payload 发生变化");
                        }
                        // 模拟的是 Minecraft S2E 布局，缺 merged_romfs 四标记是会出现的已知 WARN（Case O 已证不影响启动）
                        var repAfter = NupDiagnostics.Run(dst, fullSha: true);
                        if (repAfter.FailCount != 0 || repAfter.NeedNacpFix ||
                            !repAfter.Items.Any(x => x.Section == "NACP 完整性" && x.Level == DiagLevel.Ok))
                            throw new Exception("修复后应 0 FAIL、NACP 完整性 PASS、NeedNacpFix=false:\n" +
                                                string.Join("\n", repAfter.Lines));
                        if (!NupDiagnostics.Run(nup).NeedNacpFix)
                            throw new Exception("原件不应被改写");
                        Console.WriteLine("PASS: 完全补齐 NACP（缺 TLV 0002 → 默认 512/1024 MiB、NPDM save owner、TLV 0004/0006、UUID 不变、payload 0 DIFF、全量 SHA 通过、0 FAIL）");
                    }
                }
                finally { try { Directory.Delete(root, true); } catch { } }
                return 0;
            }

            // 默认：只读解析真实 nup
            string real = args.Length >= 1 ? args[0] : "E:/Switch2/Hyrule_Warriors_Age_of_Imprisonment.nup";
            Console.WriteLine($"只读解析: {real}");
            var n = NupCore.Inspect(real);
            Console.WriteLine($"大小 {n.Size / (1024.0*1024*1024):F2} GB; TOC SHA {(n.TocShaOk?"OK":"FAIL")}; 大小字段 {(n.SizeOk?"OK":"FAIL")}; pkgs={n.Pkgs.Count}");
            for (int i = 0; i < n.Pkgs.Count; i++)
            {
                var p = n.Pkgs[i];
                var t = NupCore.ReadTlvs(real, p);
                Console.WriteLine($"  pkg{i}: {p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} TLV=[{string.Join(", ", t.Select(x=>$"{x.Type:X4}({x.Payload.Length}B)"))}]");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR: " + ex);
            return 1;
        }
        finally
        {
            try
            {
                if (savedCfg == null) { if (File.Exists(testCfg)) File.Delete(testCfg); }
                else File.WriteAllText(testCfg, savedCfg);
            }
            catch { }
        }
    }
}
