// Read-only integrity diagnostics and the S2E under-namespace repair for NUP v1.
// Criteria ported from switch-nup-repair SKILL.md §2 D / §3 / §6 / §7 #20 / §8 / §8.1 / §9
// and scripts/npdm_identity.py, nup_fix_s2e_under_namespace.py, nup_inspect.py --check.
// Diagnostics never modify the source file; the repair always writes a NEW file and
// refuses to overwrite an existing output.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NupEditor
{
    public enum DiagLevel { Ok, Info, Warn, Fail }

    public sealed class DiagItem
    {
        public DiagLevel Level;
        public string Section;
        public string Title;
        public string Detail;
    }

    public sealed class DiagReport
    {
        public string Path;
        public long Size;
        public int PkgCount, FileCount;
        public List<string> FileNames = new List<string>();
        public List<DiagItem> Items = new List<DiagItem>();

        // Set when the exact §8.1 S2E under-namespace bug is detected and can be repaired.
        public int S2eUnderFixPkg = -1;
        public ulong S2eUnderExpectedId, S2eUnderCurrentId;
        public bool CanFixS2eUnder => S2eUnderFixPkg >= 0;

        // Structured hints for the repair actions on the same page.
        public bool NeedTocRelocate;
        public List<int> VersionZeroPkgs = new List<int>();
        public string SuggestedDisplayVersion;
        public bool NeedStartupUserFix;
        public bool NeedChineseLangBits;
        public bool NeedNacpFix;
        public bool HasRepairAction;
        public List<int> BadFileIndices = new List<int>();

        public int FailCount => Items.Count(x => x.Level == DiagLevel.Fail && x.Section != L10n.T("结论"));
        public int WarnCount => Items.Count(x => x.Level == DiagLevel.Warn && x.Section != L10n.T("结论"));
        public List<string> Lines = new List<string>();
    }

    public sealed class FixResult
    {
        public string NewPath;
        public int PkgIndex;
        public ulong OldTitleId, NewTitleId;
        public List<string> Lines = new List<string>();
    }

    public static class NupDiagnostics
    {
        private const ulong S1Namespace = 0x0100000000000000UL;
        private const ulong Low56Mask = 0x00FFFFFFFFFFFFFFUL;
        private const ulong Low48Mask = 0x00FFFFFFFFFFF000UL;
        private const int MaxNpdmBytes = 32 << 20;

        public static string LevelText(DiagLevel l) => l switch
        {
            DiagLevel.Ok => "PASS",
            DiagLevel.Info => "INFO",
            DiagLevel.Warn => "WARN",
            DiagLevel.Fail => "FAIL",
            _ => "",
        };

        private static void Add(DiagReport r, DiagLevel level, string section, string title, string detail = null)
        {
            r.Items.Add(new DiagItem { Level = level, Section = section, Title = title, Detail = detail });
        }

        private static byte[] Sha256(Stream src, CancellationToken ct = default)
        {
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buf = new byte[8 << 20]; // 8 MiB：大包全量校验时避免 ComputeHash(Stream) 的 4 KiB 小块读取
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, n);
            }
            return sha.GetHashAndReset();
        }

        private static string Hex(byte[] b) => b == null ? "" : BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

        private static string Ascii(byte[] d, int off, int len)
        {
            if (d == null || off < 0 || off + len > d.Length) return "";
            return Encoding.ASCII.GetString(d, off, len);
        }

        // 只读诊断：容器基础 / TOC 位置 / S2E under / merged_romfs / NPDM 身份 / NSO 段头 /
        // 版本四处一致性 / 语言掩码 / 可选全量 SHA-256 校验；修复建议由同页按钮提供
        public static DiagReport Run(string path, IProgress<string> log = null,
            IProgress<int> pct = null, CancellationToken ct = default, bool fullSha = false)
        {
            var r = new DiagReport { Path = Path.GetFullPath(path) };
            log?.Report(L10n.T("读取 superblock / TOC…"));
            NupInfo info = NupCore.Inspect(r.Path);
            r.Size = info.Size;
            r.PkgCount = info.Pkgs.Count;

            Add(r, info.SizeOk ? DiagLevel.Ok : DiagLevel.Fail, L10n.T("容器"),
                L10n.T("文件大小: {0} 字节（sb.file_size={1}）", L10n.Fmt((info.Size), "N0"), L10n.Fmt((info.FileSize), "N0")),
                info.SizeOk ? null : L10n.T("sb.file_size 与真实文件大小不符，需先修复容器"));
            Add(r, info.TocShaOk ? DiagLevel.Ok : DiagLevel.Fail, L10n.T("容器"), "TOC SHA-256",
                info.TocShaOk ? L10n.T("TOC {0} 字节，摘要吻合", L10n.Fmt((info.TocSize), "N0")) : L10n.T("TOC 摘要不匹配，需先修复容器"));
            bool uuidOk = NupCore.ComputeUuid(info.Pkgs).SequenceEqual(info.Uuid);
            Add(r, uuidOk ? DiagLevel.Ok : DiagLevel.Fail, L10n.T("容器"), L10n.T("身份 UUID（权威算法）"),
                uuidOk ? Hex(info.Uuid) : L10n.T("实际 {0}，按 pkg 重算 {1}\n非标准 packer 生成的容器，NSP-Box verify 会报 NUP identity UUID mismatch；建议「解包 → 压制」重建容器（payload 不修改）",
                    (Hex(info.Uuid)), (Hex(NupCore.ComputeUuid(info.Pkgs)))));

            NupArchive ar = null;
            NupCore.NupStructure st = null;
            NupCore.ResolvedMeta resolved = null;
            try
            {
                ar = NupArchive.Open(r.Path, ct, requireUuid: false);
                r.FileCount = ar.Files.Count;
                r.FileNames = ar.Files.Select(f => f.Name).ToList();
                Add(r, DiagLevel.Ok, L10n.T("容器"), L10n.T("目录树 / extent / pkg 归属完整校验"),
                    L10n.T("{0} pkg，{1} 条文件记录，未压缩总量 {2} GB", (ar.Packages.Count), (ar.Files.Count), L10n.Fmt((ar.UncompressedTotal / (1024.0 * 1024 * 1024)), "F2")) +
                    (ar.SharedFileNodes > 0 ? L10n.T("；{0} 个文件节点被多目录共享（更新包去重复用，正常）", (ar.SharedFileNodes)) : ""));
                if (info.TocOffset != 0x80UL)
                {
                    bool tail = info.TocOffset + info.TocSize == (ulong)info.Size;
                    bool canReloc = tail && 0x80UL + info.TocSize <= ar.BlobOffset;
                    Add(r, tail ? DiagLevel.Fail : DiagLevel.Warn, L10n.T("容器"),
                        tail ? L10n.T("TOC 位于文件尾部（导致 SeedSwap MTP 流式安装失败）") : L10n.T("TOC 不在标准位置（MTP 流式安装风险）"),
                        L10n.T("toc_off={0}（标准 128），toc_size={1}，blob_off={2}", L10n.Fmt((info.TocOffset), "N0"), L10n.Fmt((info.TocSize), "N0"), L10n.Fmt((ar.BlobOffset), "N0")) +
                        (tail ? L10n.T("，TOC 位于文件尾部") : "") +
                        L10n.T("。SeedSwap 通过 MTP 流式安装时先读 TOC 会把读取位置推到该偏移，位于其前的 code/control 数据无法注册 stream cache，") +
                        (tail
                            ? L10n.T("会报 'A code/control range was read before the stream cache was ready'，游戏无法完成安装。")
                            : L10n.T("可能报 'A code/control range was read before the stream cache was ready'。")) +
                        (canReloc
                            ? L10n.T("诊断完成后可点本页「TOC 前置修复（另存新文件）」轻量修复（payload 不修改，原件只读）。")
                            : L10n.T("建议「解包 → 压制」重建标准头部 TOC 布局，或到「游戏文件重组」页执行标准布局重组（另存新文件，将 TOC 前置到 0x80，不修改 payload）。")));
                    r.NeedTocRelocate = canReloc;
                }
                if (ar.OrphanDirs > 0 || ar.OrphanFiles > 0 || ar.UnusedSlots > 0)
                    Add(r, DiagLevel.Warn, L10n.T("容器"), L10n.T("TOC 含未引用节点（冗余，非故障）"),
                        L10n.T("{0} 个未引用目录、{1} 条未引用文件记录、{2} 个未使用子项槽；", (ar.OrphanDirs), (ar.OrphanFiles), (ar.UnusedSlots)) +
                        L10n.T("SeedSwap 仅从 pkg root 遍历，不影响读取，通常为修复/替换 pkg 后的旧节点残留；如需清理可用「解包 → 压制」重建"));
                st = NupCore.Analyze(info, r.Path);
                resolved = NupCore.Resolve(st);
                Add(r, DiagLevel.Info, L10n.T("容器"), L10n.T("SeedSwap 角色"), st.DescribeRoles());
                foreach (var pm in st.Pkgs)
                {
                    var p = pm.Pkg;
                    Add(r, DiagLevel.Info, L10n.T("pkg 列表"),
                        $"pkg{pm.Index} [{pm.Role}] 0x{p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} flags=0x{p.Flags:X2}",
                        pm.TlvSummary);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, L10n.T("容器"), L10n.T("结构校验未通过"),
                    ex.Message + L10n.T("\n容器结构损坏或头部/TOC 不一致；建议「解包 → 压制」重建容器，或按该异常核对 TOC 结构"));
                try { st = NupCore.Analyze(info, r.Path); resolved = NupCore.Resolve(st); }
                catch { /* 结构损坏到无法解析 meta 时，仅输出容器错误 */ }
                pct?.Report(100);
                BuildLines(r);
                return r;
            }

            using (ar)
            {
                pct?.Report(15);
                CheckS2eUnder(r, st);
                CheckMergedRomfs(r, ar, st);
                pct?.Report(30);
                CheckNpdm(r, ar, st, ct);
                CheckNsoHeaders(r, ar, ct);
                pct?.Report(50);
                CheckVersionConsistency(r, ar, st, resolved);
                CheckNacpCompleteness(r, ar, st, resolved);
                CheckLanguageMask(r, resolved);
                pct?.Report(70);
                CheckFileShas(r, ar, ct, log, pct, fullSha);
                pct?.Report(95);
            }

            int warnChecks = r.WarnCount;
            bool tocIssue = r.Items.Any(x => x.Level == DiagLevel.Fail &&
                x.Title.StartsWith(L10n.T("TOC 位于文件尾部"), StringComparison.Ordinal));
            bool tocRelocatable = tocIssue && NupTocRelocate.Inspect(r.Path).CanRelocate;
            string tocAdvice = tocRelocatable
                ? L10n.T("▶ 其中 TOC 位于文件尾部会导致 SeedSwap MTP 流式安装失败；诊断完成后请点本页「TOC 前置修复（另存新文件）」处理。")
                : "";
            // 与「游戏诊断与修复」页各修复按钮的启用条件保持一致：仅当本页确有一键修复可用时，
            // 结论才追加修复提示行（▶ 开头，UI 以橘色醒目显示）；否则不误导用户去找不可用的按钮。
            r.HasRepairAction = tocRelocatable || r.CanFixS2eUnder ||
                (r.VersionZeroPkgs.Count > 0 && NupSurgicalFix.IsDisplayVersion(r.SuggestedDisplayVersion)) ||
                r.NeedStartupUserFix || r.NeedChineseLangBits || r.NeedNacpFix;
            // 绿色 PASS（0 FAIL / 0 WARN）时，HasRepairAction 只可能来自 INFO 级条件性可选修复
            //（HOME 版本显示、存档/缓存容量或中文语言位），提示语必须显式区分「非故障、按需处理」，
            // 避免与「未发现结构性故障」的结论字面冲突；存在 WARN/FAIL 时仍用「本页有可用修复」。
            bool cleanPass = r.FailCount == 0 && warnChecks == 0;
            string repairAdvice = r.HasRepairAction
                ? (cleanPass
                    ? L10n.T("▶ 本页有可选修复（未发现故障，仅在 HOME 显示异常等特定情况下才需要处理）：可按上方各检查点的处置建议点本页对应修复按钮；所有修复均先 dry-run 预览并另存新文件，原件保持不变")
                    : L10n.T("▶ 本页有可用修复：可按上方各检查点给出的处置建议点本页对应修复按钮；所有修复均先 dry-run 预览并另存新文件，原件保持不变"))
                : "";
            string conclusionDetail = string.Join("\n", new[] { tocAdvice, repairAdvice }.Where(x => !string.IsNullOrEmpty(x)));
            if (r.FailCount == 0 && warnChecks == 0)
                Add(r, DiagLevel.Ok, L10n.T("结论"),
                    fullSha ? L10n.T("未发现结构性故障；容器、身份与全量 SHA-256 摘要均正常")
                            : L10n.T("未发现结构性故障；容器、身份与结构检查均正常（未启用全量 SHA-256 校验）"),
                    (fullSha ? "" : L10n.T("如需逐文件核对实际数据与记录摘要，请勾选诊断页「全量 SHA-256 校验」后重新诊断；")) +
                    L10n.T("静态检查不能替代实机验证；若游戏仍异常，请按 skill 判据检查 exefs 代码或资源层") +
                    (string.IsNullOrEmpty(conclusionDetail) ? "" : "\n" + conclusionDetail));
            else if (r.CanFixS2eUnder && r.FailCount == 1 && warnChecks == 0)
                Add(r, DiagLevel.Warn, L10n.T("结论"), L10n.T("仅发现 S2E under 命名空间错误，可点「修复 S2E under 命名空间」输出新文件（原件保持不变）"));
            else if (r.FailCount == 0)
                Add(r, DiagLevel.Info, L10n.T("结论"), L10n.T("未发现影响安装或启动的故障，另有 {0} 项非故障提示（可按需优化）", (warnChecks)),
                    conclusionDetail);
            else
                Add(r, DiagLevel.Warn, L10n.T("结论"), L10n.T("存在 {0} 项结构性/兼容性故障，游戏可能无法正常安装或启动", (r.FailCount)),
                    conclusionDetail);

            pct?.Report(100);
            BuildLines(r);
            return r;
        }

        /// <summary>从 pkg 的控制 NACP 文件记录读 0x3060 显示版本（meta 缺 TLV 0002 时的兜底来源）。
        /// 不同 dump 布局可能为 exefs/control.nacp、根目录 control.nacp 或其他子路径。</summary>
        public static string ReadExefsNacpVersion(NupArchive ar, int pkgIndex)
        {
            if (ar == null || pkgIndex < 0 || pkgIndex >= ar.Packages.Count) return null;
            var files = ar.Packages[pkgIndex].Files;
            int fi = -1;
            if (!files.TryGetValue("exefs/control.nacp", out fi) &&
                !files.TryGetValue("control.nacp", out fi))
            {
                foreach (var kv in files)
                    if (kv.Key.EndsWith("/control.nacp", StringComparison.Ordinal)) { fi = kv.Value; break; }
            }
            if (fi < 0) return null;
            try
            {
                using var s = ar.OpenFile(fi);
                byte[] buf = new byte[0x3070];
                int read = 0;
                while (read < buf.Length)
                {
                    int n = s.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return read >= 0x3070 ? NupCore.CStr(buf, 0x3060, 0x10).Trim() : null;
            }
            catch { return null; }
        }

        // B 档只读增强：版本四处一致性 + pkg.version == 0 修复建议（§2 A / §7 #11）
        private static void CheckVersionConsistency(DiagReport r, NupArchive ar, NupCore.NupStructure st,
            NupCore.ResolvedMeta resolved)
        {
            // HOME 的版本取自 newest（无 update 时 base）；addon / S2E under 的 version 为 0 属合法，
            // S2E under 命名空间错误的孪生包已在 §8.1 单独报错，不重复计入。
            int displayPkg = st.NewestIndex >= 0 ? st.NewestIndex : st.BaseIndex;
            var zeros = ar.Packages.Where(p => p.Index == displayPkg && p.Version == 0 && p.Kind <= 1 &&
                                               !(r.CanFixS2eUnder && p.Index == r.S2eUnderFixPkg))
                                   .Select(p => p.Index).ToList();
            string suggested = null;
            if (resolved?.Nacp != null)
                suggested = NupCore.CStr(resolved.Nacp, 0x3060, 0x10).Trim();
            if (string.IsNullOrEmpty(suggested)) suggested = resolved?.DisplayVersion;
            // 部分 dump（如《生化危机8 黄金版》）meta 缺 TLV 0002/0004，但 exefs/control.nacp
            // 文件记录中仍有官方显示版本（0x3060）；这同样是合法包内版本来源，不能误报 FAIL。
            if (string.IsNullOrEmpty(suggested)) suggested = ReadExefsNacpVersion(ar, displayPkg);
            r.SuggestedDisplayVersion = suggested;
            r.VersionZeroPkgs = zeros;
            if (zeros.Count > 0)
            {
                string zlist = "pkg" + string.Join(", pkg", zeros);
                if (NupSurgicalFix.IsDisplayVersion(suggested))
                {
                    // 包内已有合法显示版本（如 SF6 v1.0.17 的 TLV 0004 / NACP 0x3060 = "1.0.17"）时，
                    // pkg.version==0 不影响 HOME 安装与启动（真机已验证）；仅部分 HOME 版本可能显示 0.0.0 或提示更新。
                    Add(r, DiagLevel.Info, L10n.T("版本一致性"),
                        L10n.T("pkg.version == 0（{0}），但包内已有合法显示版本 {1} —— 不影响安装与启动", (zlist), (suggested)),
                        L10n.T("若 HOME 版本号仍显示 0.0.0 或一直提示更新，可点本页「修复 HOME 版本 0.0.0」补齐 pkg.version（另存新文件）；不要改 payload 或整包重打包"));
                }
                else
                {
                    // 第一方极简 dump（如《马力欧网球 狂热》）可同时缺 TLV 0004/0002 与 control.nacp 文件记录，
                    // pkg.version==0 仅可能导致 HOME 显示 0.0.0 / 提示更新，不影响安装与启动，故降 WARN 而非 FAIL。
                    Add(r, DiagLevel.Warn, L10n.T("版本一致性"),
                        L10n.T("pkg.version == 0（{0}）且包内无显示版本 —— HOME 可能显示 0.0.0 / 一直提示更新", (zlist)),
                        L10n.T("包内 TLV 0004 / NACP 0x3060 / control.nacp 均未提供显示版本；不影响安装与启动。若 HOME 版本号显示 0.0.0 或一直提示更新，可在「信息修改/压制nup」页填写显示版本号并另存新文件；") +
                        L10n.T("不要改 payload 或整包重打包"));
                }
            }
            uint ver = st.PrimaryIndex >= 0 ? ar.Packages[st.PrimaryIndex].Version : 0;
            string fromTlv = null;
            if (st.PrimaryIndex >= 0)
            {
                var t = st.Pkgs[st.PrimaryIndex].Tlvs.FirstOrDefault(x => x.Type == 0x0004);
                if (t != null) fromTlv = NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim();
            }
            string fromNacp = resolved?.Nacp != null ? NupCore.CStr(resolved.Nacp, 0x3060, 0x10).Trim() : null;
            string fromVersionTxt = null;
            if (st.NewestIndex >= 0 && ar.Packages[st.NewestIndex].Files.TryGetValue("romfs/System/Version.txt", out int vfi))
            {
                try
                {
                    using var s = ar.OpenFile(vfi);
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    fromVersionTxt = Encoding.UTF8.GetString(ms.ToArray()).Trim('\0', ' ', '\r', '\n');
                }
                catch { }
            }
            string verStr = $"{((ver >> 16) & 0xFF)}.{((ver >> 8) & 0xFF)}.{ver & 0xFF}";
            // 显示版本的三处声明应彼此一致；update 包的 pkg.version 可以高于 NACP 0x3060（§7 #11），
            // 因此不把 pkg.version 与 NACP 版本字符串直接比对，避免误报健康更新包。
            var trio = new (string Src, string Val)[]
            {
                ("TLV 0004", fromTlv), ("NACP 0x3060", fromNacp), ("System/Version.txt", fromVersionTxt),
            }.Where(x => !string.IsNullOrEmpty(x.Val))
             .Select(x => (x.Src, Val: NupSurgicalFix.IsDisplayVersion(x.Val.Length > 15 ? x.Val.Substring(0, 15) : x.Val)
                                    ? (x.Val.Length > 15 ? x.Val.Substring(0, 15) : x.Val) : null))
             .Where(x => x.Val != null).ToList();
            if (trio.Select(x => x.Val).Distinct().Count() > 1)
                Add(r, DiagLevel.Warn, L10n.T("版本一致性"),
                    L10n.T("版本四处不一致：pkg.version={0}，TLV 0004={1}，NACP 0x3060={2}，System/Version.txt={3}", (verStr), (fromTlv ?? L10n.T("(无)")), (fromNacp ?? L10n.T("(无)")), (fromVersionTxt ?? L10n.T("(无)"))),
                    L10n.T("HOME 显示版本取自 TOC 的 pkg.version，游戏内/更新提示可能读 NACP 或 Version.txt；如出现版本错乱请先在「信息修改/压制nup」统一填写显示版本号"));
            else
                Add(r, DiagLevel.Info, L10n.T("版本一致性"), L10n.T("版本四处核对：pkg.version={0}；TLV 0004 / NACP 0x3060 / Version.txt 均一致或不存在", (verStr)));
        }

        // Case O：meta 缺 TLV 0002 (control.nacp) 或存档/缓存容量全 0、恰等于 HOME 兜底值
        private static void CheckNacpCompleteness(DiagReport r, NupArchive ar, NupCore.NupStructure st,
            NupCore.ResolvedMeta resolved)
        {
            const ulong MiB = 1024UL * 1024;
            var missing = st.Pkgs.Where(p => ar.Packages[p.Index].Kind <= 1 && !p.Tlvs.Any(t => t.Type == 0x0002))
                                 .Select(p => p.Index).ToList();
            if (missing.Count > 0)
            {
                r.NeedNacpFix = true;
                // 缺 TLV 0002 判 WARN（橘色提示，不影响安装/启动，不报 FAIL）：任天堂第一方等官方 dump
                // 普遍缺此 TLV，SeedSwap HOME 有 control_fix() 兜底，多数游戏在兜底值下能正常安装运行
                //（如 OoT S2E 双 pkg 均缺 0002 仍正常）；仅当游戏实际申请量高于兜底值时
                // 才可能出现运行报错或存档异常。保留 NeedNacpFix 与「完全补齐 NACP」条件性修复入口。
                Add(r, DiagLevel.Warn, L10n.T("NACP 完整性"),
                    L10n.T("pkg{0} meta 缺 TLV 0002 (control.nacp)", (string.Join(L10n.T("、pkg"), missing))),
                    L10n.T("SeedSwap HOME 会用全 0 NACP 合成 control 并按 control_fix() 兜底（account save 256/128 MiB、cache 64/16 MiB）；") +
                    L10n.T("任天堂第一方等官方 dump 常缺此 TLV，多数游戏在兜底值下可正常安装运行，仅当游戏实际申请量高于兜底值时才可能出现运行报错或存档异常。") +
                    L10n.T("如果游戏安装后报错，可点本页「完全补齐 NACP」按默认 512 / 1024 MiB 或自定义容量补全（另存新文件，不修改payload）后再试"));
                return;
            }
            byte[] nacp = resolved?.Nacp;
            if (nacp == null || nacp.Length < 0x3188) return;
            ulong save = NupCore.U64(nacp, 0x3080), saveJ = NupCore.U64(nacp, 0x3088);
            ulong cache = NupCore.U64(nacp, 0x3170), cacheJ = NupCore.U64(nacp, 0x3178);
            bool zero = save == 0 && saveJ == 0 && cache == 0 && cacheJ == 0;
            bool fallback = save == 256 * MiB && saveJ == 128 * MiB && cache == 64 * MiB && cacheJ == 16 * MiB;
            if (zero || fallback)
            {
                r.NeedNacpFix = true;
                Add(r, DiagLevel.Info, L10n.T("NACP 完整性"),
                    L10n.T("存档/缓存容量{0}（save={1} MiB / journal={2} MiB，cache={3} MiB / journal={4} MiB）", ((zero ? L10n.T("全 0") : L10n.T("恰等于 HOME 兜底值"))), (save / MiB), (saveJ / MiB), (cache / MiB), (cacheJ / MiB)),
                    L10n.T("HOME 的 control_fix() 会按兜底值 256/128 MiB + cache 64/16 MiB 处理；若游戏申请量更大可能运行报错或存档异常。") +
                    L10n.T("可按游戏实际需要点本页「完全补齐 NACP」调整（默认 512 / 1024 MiB，另存新文件）"));
            }
            else
                Add(r, DiagLevel.Ok, L10n.T("NACP 完整性"),
                    L10n.T("存档 {0} MiB / 日志 {1} MiB，缓存 {2} MiB / 日志 {3} MiB（非零且非兜底值）", (save / MiB), (saveJ / MiB), (cache / MiB), (cacheJ / MiB)));
        }

        // B 档只读增强：复刻 seedswap/source/nup.c select_merged_romfs() 的四个 System/ 标记（§7 #14）。
        // 四标记是 BOTW/TOTK 这类「升级数据已合并进官方完整 S2E 本体」的专有证据；普通 S2E 包
        // （04... 本体 + 独立 DLC addon）0/4、部分合并包 3/4（如 TOTK 缺 AocUpgradeVersion.txt）
        // 都可能是正常形态。且本项只读、无可执行处置建议（容器侧三条改法已证否），
        // 故统一报 INFO 保留字节级事实，不升 WARN 污染诊断结论；真报 2162/2168 时再对照转换日志。
        private static void CheckMergedRomfs(DiagReport r, NupArchive ar, NupCore.NupStructure st)
        {
            if (st.BaseIndex < 0 || st.UnderIndex >= 0) return;
            var basePkg = ar.Packages[st.BaseIndex];
            if ((basePkg.TitleId >> 56) != 4) return; // 仅 S2E 命名空间
            int pkg = st.NewestIndex >= 0 ? st.NewestIndex : st.BaseIndex;
            if (basePkg.TitleId != (ar.Packages[pkg].TitleId & ~0x800UL)) return; // nup.c: base->title_id != tid 早退
            var files = ar.Packages[pkg].Files;
            string[] markers =
            {
                "romfs/System/AocUpgradeVersion.txt",
                "romfs/System/AddressTable/",
                "romfs/System/HeapSize/Product.Nin_NX_NVN.HeapDef.byml.zs",
                "romfs/System/HeapSize/Product.Nin_Ounce_NVN2.HeapDef.byml.zs",
            };
            int hit = 0;
            var missing = new List<string>();
            for (int i = 0; i < markers.Length; i++)
            {
                string m = markers[i];
                bool ok;
                if (m.EndsWith("/", StringComparison.Ordinal))
                    ok = files.Keys.Any(k => k.StartsWith(m, StringComparison.OrdinalIgnoreCase));
                else ok = files.ContainsKey(m);
                if (ok) hit++; else missing.Add(m.Substring("romfs/".Length));
            }
            bool merged = hit == 4;
            bool partial = hit > 0 && hit < 4;
            Add(r, DiagLevel.Info, "S2E merged_romfs",
                L10n.T("SeedSwap select_merged_romfs 复刻：{0}/4 个 System/ 标记 → merged_romfs={1}", (hit), ((merged ? "true" : "false"))),
                merged
                    ? L10n.T("四标记齐全，SeedSwap 会保留游戏自身原生 RomFS 选择（PR 53 路径），不应用 s2e-merged-conorig 适配层。")
                    : partial
                        ? L10n.T("四标记仅部分齐全（缺 ") + string.Join(L10n.T("、"), missing) + L10n.T("），属半合并 S2E 形态（如 TOTK 3/4 可正常游玩）；仅当实机报 2162-0102 / 2168-0002 时需对照 SeedSwap 转换日志，容器侧三条改法已证否，勿盲目改 addon namespace、补 S1 under 或强制开关 merged_romfs")
                        : L10n.T("普通 S2E 形态（本体 + 独立 DLC addon）：四标记是官方完整合并本体的专有证据，0/4 属正常，merged_romfs=false 不属故障；仅在实机出现 2162-0102 / 2168-0002 时才需对照 SeedSwap 转换日志"));
        }

        // B 档只读增强：NSO0 三段段头链式自洽（§5 / §6 第 5 条），仅报告不自动改。
        // NSO0 头权威字段：0x10/0x20/0x30 = 三段文件内偏移，0x18/0x28/0x38 = 解压后大小，
        // 0x60/0x64/0x68 = 三段压缩长度；三段在文件内首尾相接，总长等于文件长度。
        // 旧版误读 0x04/0x0C 当段偏移、0x20 当 text_size，会把合法 NSO（如 SF6 v1.0.17）误报 FAIL。
        private static void CheckNsoHeaders(DiagReport r, NupArchive ar, CancellationToken ct)
        {
            int hits = 0;
            foreach (var pkg in ar.Packages)
            {
                foreach (var kv in pkg.Files)
                {
                    if (!kv.Key.EndsWith("/main", StringComparison.Ordinal) &&
                        !kv.Key.Equals("exefs/main", StringComparison.Ordinal)) continue;
                    var f = ar.Files[kv.Value];
                    if (f.Size > 256L << 20) continue; // 大模块仅跳过，避免整段解压
                    hits++;
                    byte[] nso;
                    try
                    {
                        using var s = ar.OpenFile(kv.Value);
                        using var ms = new MemoryStream();
                        s.CopyTo(ms);
                        nso = ms.ToArray();
                    }
                    catch (Exception ex)
                    {
                        Add(r, DiagLevel.Warn, L10n.T("NSO 段头"), L10n.T("pkg{0} {1} 读取失败", (pkg.Index), (kv.Key)), ex.Message);
                        continue;
                    }
                    if (nso.Length < 0x100 || Ascii(nso, 0, 4) != "NSO0")
                    {
                        Add(r, DiagLevel.Warn, L10n.T("NSO 段头"), L10n.T("pkg{0} {1} 不是 NSO0", (pkg.Index), (kv.Key)), L10n.T("跳过段头核对"));
                        continue;
                    }
                    ulong textOff = NupCore.U32(nso, 0x10), textSize = NupCore.U32(nso, 0x18);
                    ulong roOff = NupCore.U32(nso, 0x20), roSize = NupCore.U32(nso, 0x28);
                    ulong dataOff = NupCore.U32(nso, 0x30), dataSize = NupCore.U32(nso, 0x38);
                    ulong textComp = NupCore.U32(nso, 0x60), roComp = NupCore.U32(nso, 0x64), dataComp = NupCore.U32(nso, 0x68);
                    ulong len = (ulong)nso.Length;
                    bool inBounds = textOff >= 0x100 && textSize > 0 && textComp > 0 &&
                                    roOff >= 0x100 && roSize > 0 && roComp > 0 &&
                                    dataOff >= 0x100 && dataSize > 0 && dataComp > 0 &&
                                    textOff + textComp <= len && roOff + roComp <= len && dataOff + dataComp <= len;
                    bool tight = inBounds &&
                                 roOff == textOff + textComp &&
                                 dataOff == roOff + roComp &&
                                 len - (dataOff + dataComp) <= 0x10;
                    bool ok = inBounds;
                    string extra = "";
                    if (inBounds && !tight)
                    {
                        // 非紧密布局（如 FF2 _fixed：重压 text 段后留下未引用空洞，三段总长 < 文件长）：
                        // 加载器按各段自身偏移 + 压缩长读取，不要求首尾相接。逐段做 LZ4 解压与头内
                        // SHA-256 校验，全部吻合即合法可加载，仅附空隙说明；否则才是真段头损坏。
                        var segs = new (string Name, ulong Off, ulong Comp, uint Size, int ShaOff)[]
                        {
                            ("text", textOff, textComp, (uint)textSize, 0xA0),
                            ("ro", roOff, roComp, (uint)roSize, 0xC0),
                            ("data", dataOff, dataComp, (uint)dataSize, 0xE0),
                        };
                        bool decoded = true;
                        foreach (var s in segs)
                        {
                            try
                            {
                                byte[] src = new byte[s.Comp];
                                Buffer.BlockCopy(nso, (int)s.Off, src, 0, (int)s.Comp);
                                byte[] raw = Lz4Decoder.DecompressRecord(src, (int)s.Size);
                                byte[] want = new byte[0x20];
                                Buffer.BlockCopy(nso, s.ShaOff, want, 0, 0x20);
                                if (raw.Length != s.Size ||
                                    (want.Any(x => x != 0) && !SHA256.HashData(raw).SequenceEqual(want)))
                                { decoded = false; break; }
                            }
                            catch { decoded = false; break; }
                        }
                        ok = decoded;
                        ulong slack = len - (textOff + textComp + roComp + dataComp);
                        extra = decoded
                            ? L10n.T("；存在 {0} B 未引用空隙（重压 text 段后常见），但三段 LZ4 解压与头内 SHA-256 均吻合，不影响加载", L10n.Fmt((slack), "N0"))
                            : L10n.T("；非紧密布局且三段 LZ4 解压 / SHA-256 校验失败，段头已损坏");
                    }
                    string segDesc = L10n.T("text=0x{0}+0x{1}(解压 0x{2})，ro=0x{3}+0x{4}(0x{5})，data=0x{6}+0x{7}(0x{8})", L10n.Fmt((textOff), "X"), L10n.Fmt((textComp), "X"), L10n.Fmt((textSize), "X"), L10n.Fmt((roOff), "X"), L10n.Fmt((roComp), "X"), L10n.Fmt((roSize), "X"), L10n.Fmt((dataOff), "X"), L10n.Fmt((dataComp), "X"), L10n.Fmt((dataSize), "X"));
                    Add(r, ok ? DiagLevel.Ok : DiagLevel.Fail, L10n.T("NSO 段头"),
                        L10n.T("pkg{0} {1} 段头自洽", (pkg.Index), (kv.Key)),
                        ok ? segDesc + extra
                           : segDesc + L10n.T("，文件长 0x{0}；可能未解压或段头损坏", L10n.Fmt((len), "X")) + extra);
                }
            }
            if (hits == 0) Add(r, DiagLevel.Info, L10n.T("NSO 段头"), L10n.T("未发现可检查的 exefs/main 模块"));
        }

        // §8.1 / nup_inspect.py --check：S2E base 04...X001 期望精确 S1 under 01...X000。
        // 仅当存在「同低 56 位但命名空间错误」的孪生包且无精确 under 时报警，
        // 以免误伤 BOTW/TOTK 这类没有独立 S1 包、走 merged_romfs 的健康 S2E 包。
        private static void CheckS2eUnder(DiagReport r, NupCore.NupStructure st)
        {
            if (st.BaseIndex < 0) return;
            ulong bt = st.Pkgs[st.BaseIndex].Pkg.TitleId & ~0x800UL;
            if ((bt >> 56) != 0x04) return;
            ulong low12 = bt & 0xFFF;
            if (low12 == 0 || low12 >= 0x10) return;

            ulong s1 = (bt & Low48Mask) | S1Namespace;
            bool hasUnder = st.Pkgs.Any(p => p.Pkg.Kind != 1 && p.Pkg.Kind != 2 && p.Pkg.TitleId == s1);
            var wrong = st.Pkgs.Where(p => p.Pkg.Kind != 1 && p.Pkg.Kind != 2 &&
                (p.Pkg.TitleId & Low56Mask) == (s1 & Low56Mask) &&
                (p.Pkg.TitleId >> 56) != 0x01).ToList();

            if (hasUnder)
            {
                Add(r, DiagLevel.Ok, "S2E under", L10n.T("S1 under 层存在: 0x{0}", L10n.Fmt((s1), "X16")),
                    L10n.T("SeedSwap 可正常定位 S1 下层（完整游戏 + 升级叠加）"));
                return;
            }
            if (wrong.Count == 0)
            {
                Add(r, DiagLevel.Info, "S2E under", L10n.T("无独立 S1 under 包"),
                    L10n.T("合并式 S2E 包（走 merged_romfs），不属 §8.1 命名空间错误"));
                return;
            }

            foreach (var w in wrong)
                Add(r, DiagLevel.Fail, "S2E under",
                    L10n.T("pkg{0} 命名空间错误: 0x{1} → 应为 0x{2}", (w.Index), L10n.Fmt((w.Pkg.TitleId), "X16"), L10n.Fmt((s1), "X16")),
                    L10n.T("S1 本体被错写成 04...X000，SeedSwap 找不到 under 层，只会安装约 1GB 升级补丁且无法运行（重打包也修不了）\n") +
                    L10n.T("可点「修复 S2E under 命名空间」一键生成新文件（原件保持不变，payload 不修改）"));
            r.S2eUnderFixPkg = wrong[0].Index;
            r.S2eUnderExpectedId = s1;
            r.S2eUnderCurrentId = wrong[0].Pkg.TitleId;
        }

        // §8 / npdm_identity.py：两套独立校验
        //   (1) ACI0.ProgramId == base.title_id & ~0x800（SeedSwap 名字校验）
        //   (2) ACID.ProgramIdMin <= ACI0.ProgramId <= ACID.ProgramIdMax（内核签名校验）
        // 并核对 exefs/main.npdm 与 meta TLV 0001 逐字节一致。
        private static void CheckNpdm(DiagReport r, NupArchive ar, NupCore.NupStructure st, CancellationToken ct)
        {
            if (st.BaseIndex < 0) return;
            var basePkg = ar.Packages[st.BaseIndex];
            if (!basePkg.Files.TryGetValue("exefs/main.npdm", out int fi))
            {
                Add(r, DiagLevel.Info, "NPDM", L10n.T("pkg{0} 无 exefs/main.npdm，跳过身份校验", (st.BaseIndex)));
                return;
            }
            var f = ar.Files[fi];
            byte[] npdm;
            try
            {
                using var s = ar.OpenFile(fi);
                if (f.Size > MaxNpdmBytes) throw new InvalidDataException(L10n.T("NPDM 超过 32 MiB，跳过"));
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                npdm = ms.ToArray();
            }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, "NPDM", L10n.T("读取 exefs/main.npdm 失败"),
                    ex.Message + L10n.T("\n请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0"));
                return;
            }
            bool shaOk = f.Sha != null && NupCore.Sha256(npdm).SequenceEqual(f.Sha);
            Add(r, shaOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM",
                L10n.T("文件记录 #{0} SHA-256", (fi)),
                $"size={f.Size} stored={f.Stored} codec={f.Codec} sha={Hex(f.Sha).Substring(0, Math.Min(16, Hex(f.Sha).Length))}…" +
                (shaOk ? "" : L10n.T("（记录摘要与实际数据不符）")));

            if (npdm.Length < 0x80 || Ascii(npdm, 0, 4) != "META")
            {
                Add(r, DiagLevel.Fail, "NPDM", L10n.T("不是有效 NPDM（缺少 META 魔数）"),
                    L10n.T("请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0"));
                return;
            }
            int aci = (int)NupCore.U32(npdm, 0x70);
            int acid = (int)NupCore.U32(npdm, 0x78);
            if (aci + 0x40 > npdm.Length || Ascii(npdm, aci, 4) != "ACI0")
            {
                Add(r, DiagLevel.Fail, "NPDM", L10n.T("ACI0 块无效"),
                    L10n.T("请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0"));
                return;
            }
            ulong pid = NupCore.U64(npdm, aci + 0x10);
            int magicAt = -1;
            string sig = "unknown";
            if (acid + 0x204 <= npdm.Length && Ascii(npdm, acid + 0x200, 4) == "ACID")
            { magicAt = acid + 0x200; sig = "RSA-2048 / Switch 1"; }
            else if (acid + 0x304 <= npdm.Length && Ascii(npdm, acid + 0x300, 4) == "ACID")
            { magicAt = acid + 0x300; sig = "RSA-3072 / Switch 2"; }
            if (magicAt < 0)
            {
                Add(r, DiagLevel.Fail, "NPDM", L10n.T("ACID 魔数未找到（签名块损坏）"),
                    L10n.T("ACI0 ProgramId=0x{0}\n签名块受 RSA 保护，请恢复原始/干净的 NPDM（exefs 与 TLV 0001 一起），不要只改明文 ACI0", L10n.Fmt((pid), "X16")));
                return;
            }
            ulong amin = NupCore.U64(npdm, magicAt + 0x10);
            ulong amax = NupCore.U64(npdm, magicAt + 0x18);
            bool inRange = amin <= pid && pid <= amax;
            bool seedOk = pid == (basePkg.TitleId & ~0x800UL);

            Add(r, DiagLevel.Info, "NPDM", L10n.T("签名: {0}；ACI0 ProgramId=0x{1}；ACID 范围 0x{2}..0x{3}", (sig), L10n.Fmt((pid), "X16"), L10n.Fmt((amin), "X16"), L10n.Fmt((amax), "X16")));
            Add(r, seedOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", L10n.T("(1) SeedSwap 名字校验"),
                $"ACI0 0x{pid:X16} vs base title_id&~0x800 0x{basePkg.TitleId & ~0x800UL:X16}");
            Add(r, inRange ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", L10n.T("(2) 内核 ACID 签名范围校验"),
                inRange ? L10n.T("ACI0 在 RSA 签名的 ACID 范围内") : L10n.T("ACI0 越出签名范围（NPDM 自相矛盾）"));

            var tlv1 = basePkg.Tlvs.FirstOrDefault(t => t.Type == 0x0001);
            bool npdmAtZero = basePkg.Tlvs.Any(t => t.Type == 0x0000 && NupCore.IsNpdmPayload(t.Payload));
            if (tlv1 == null && npdmAtZero)
                Add(r, DiagLevel.Warn, "NPDM", L10n.T("meta TLV 0000 误放 NPDM（非标准 0-based 布局）"),
                    L10n.T("SeedSwap 见到 TLV 0000 的 \"META\" 头会把所有字段编号减一读取，HOME 名称会错位为版本号、图标丢失；在「信息修改/压制nup」打开并另存新文件，程序会自动规范化为 TLV 0001"));
            else if (tlv1 == null)
                Add(r, DiagLevel.Warn, "NPDM", L10n.T("meta TLV 0001 缺失"), L10n.T("部分 packer 不写 0001；若 HOME 报错需补齐与 exefs/main.npdm 一致的副本"));
            else
            {
                bool same = tlv1.Payload.SequenceEqual(npdm);
                Add(r, same ? DiagLevel.Ok : DiagLevel.Warn, "NPDM",
                    L10n.T("meta TLV 0001 ({0} B) 与 exefs/main.npdm", (tlv1.Payload.Length)),
                    same ? L10n.T("逐字节一致")
                         : L10n.T("两份 NPDM 不一致（{0} B vs {1} B）；", (tlv1.Payload.Length), (npdm.Length)) +
                           L10n.T("常见于 base/update 合并重打包时 meta 沿用旧 base 副本。两份的 ProgramId 与 ACID 签名范围均已通过校验，") +
                           L10n.T("真机启动以 exefs/main.npdm 为准，不影响安装与启动；需要同步时可在「信息修改/压制nup」另存新文件，不要回滚已打补丁的 exefs 或盲改明文 ACI0"));
            }

            if (!inRange)
                Add(r, DiagLevel.Fail, L10n.T("NPDM 处置建议"), L10n.T("先恢复原始/干净的 NPDM（exefs 文件与 TLV 0001 一起）"),
                    L10n.T("ACID 范围被 RSA 签名锁死，不能只改明文 ACI0：那样 SeedSwap 放行但内核拒绝启动（能加 HOME、无法启动）"));
            else if (!seedOk)
                Add(r, DiagLevel.Fail, L10n.T("NPDM 处置建议"), L10n.T("NPDM 自洽，错的是容器 → 迁移整套容器 title_id 体系"),
                    L10n.T("按 NPDM 的 namespace（0x{0}）同步改全部 pkg title_id、NACP 内所有自身 ID、UUID 与 TOC SHA；不要改 NPDM 明文 ACI0", L10n.Fmt((pid), "X16")));
        }

        // §2 D / §3 / §7 #20：每个声明的语言位必须有 name[i]，中文位是 13(zh-TW)/14(zh-CN)
        private static void CheckLanguageMask(DiagReport r, NupCore.ResolvedMeta resolved)
        {
            if (resolved?.Nacp == null || resolved.Nacp.Length < 0x3080)
            {
                Add(r, DiagLevel.Info, L10n.T("语言掩码"), L10n.T("无有效 NACP（TLV 0002），无法核对语言掩码"));
                return;
            }
            byte[] nacp = resolved.Nacp;
            uint mask = NupCore.U32(nacp, 0x302C);
            var titleState = NupCore.GetNacpTitleState(nacp);
            bool packedBroken = nacp[NupCore.NacpTitlesFormat] == 1 && titleState == NupCore.NacpTitleState.Damaged;
            if (packedBroken)
                Add(r, DiagLevel.Fail, L10n.T("NACP 标题表"),
                    L10n.T("0x3215=1 且标题区既非合法 zlib 流也无可读明文名称（HOME 会无图标/名称回退为版本号）"),
                    L10n.T("用新版 NupEditor 打开此 NUP 并点「应用」，另存为新文件即可自动将标题表转成明文格式并恢复 HOME 显示；诊断本身不会自动改写文件"));
            var titles = NupCore.ReadNacpTitles(nacp);
            var declaredNoName = new List<string>();
            var namedNotDeclared = new List<string>();
            for (int i = 0; i < 16; i++)
            {
                bool declared = (mask & (1u << i)) != 0;
                bool hasName = !string.IsNullOrEmpty(titles[i, 0]);
                string tag = NupCore.LangNames[i].Split(' ')[0];
                if (declared && !hasName) declaredNoName.Add(tag);
                if (!declared && hasName) namedNotDeclared.Add(tag);
            }
            string titleKind = titleState switch
            {
                NupCore.NacpTitleState.Packed => "packed(zlib)",
                NupCore.NacpTitleState.Plain => nacp[NupCore.NacpTitlesFormat] == 1 ? "plain(0x3215=1)" : "plain",
                _ => L10n.T("packed 损坏"),
            };
            Add(r, DiagLevel.Info, L10n.T("语言掩码"), L10n.T("0x302C = 0x{0}（标题表 {1}）；中文位 zh-TW(13)={2}、zh-CN(14)={3}", L10n.Fmt((mask), "X4"), (titleKind), (((mask & (1u << 13)) != 0 ? L10n.T("开") : L10n.T("关"))), (((mask & (1u << 14)) != 0 ? L10n.T("开") : L10n.T("关")))));

            if (declaredNoName.Count == 0 && namedNotDeclared.Count == 0)
                Add(r, DiagLevel.Ok, L10n.T("语言掩码"), L10n.T("16 槽名称与支持语言位完全一致"));
            if (declaredNoName.Count > 0)
                Add(r, DiagLevel.Warn, L10n.T("语言掩码"), L10n.T("已声明支持但名称为空: {0}", (string.Join(L10n.T("、"), declaredNoName))),
                    L10n.T("常见于重打包器补出 0xFFFF 空 control；HOME 对空名称槽会回退到有名称的语言，不影响安装与启动。") +
                    L10n.T("若希望各语言显示本地化标题，可切到「信息修改/压制nup」→「语言 / 掩码」子页补齐名称或取消勾选对应支持语言位后另存为新文件（诊断本身不会自动改写）"));
            if (namedNotDeclared.Count > 0)
                Add(r, DiagLevel.Info, L10n.T("语言掩码"), L10n.T("未声明支持但槽内有名称: {0}", (string.Join(L10n.T("、"), namedNotDeclared))),
                    L10n.T("厂商常给 en-GB / fr-CA 等别名槽复用标题，属正常填充，非故障；系统 GetDesiredLanguage 不会返回未声明语言。") +
                    L10n.T("若其中包含中文名且需要中文，可点本页「安全补中文语言位」；或在「信息修改/压制nup」→「语言 / 掩码」子页勾选对应语言位后另存为新文件"));

            byte startup = nacp[0x3025];
            r.NeedStartupUserFix = startup != 1;
            Add(r, startup == 1 ? DiagLevel.Ok : DiagLevel.Warn, L10n.T("语言掩码"),
                $"startup_user_account (0x3025) = {startup}",
                startup == 1 ? null : L10n.T("真机恒为 1；为 0 时点游戏不会弹「选择用户」；可点本页「修复启动时选用户」另存新文件"));
            const uint chineseBits = (1u << 13) | (1u << 14);
            bool hasSeed = titles.Cast<string>().Any(x => !string.IsNullOrWhiteSpace(x));
            r.NeedChineseLangBits = (mask & chineseBits) != chineseBits && hasSeed;
            if (r.NeedChineseLangBits)
                Add(r, DiagLevel.Info, L10n.T("语言掩码"),
                    L10n.T("NACP 未声明中文位（0x302C=0x{0}）", L10n.Fmt((mask), "X4")),
                    L10n.T("若包内有中文资源但系统不提供中文选项，可点本页「安全补中文语言位」：仅置 bit13/bit14 并从已有标题复制占位名，不会把掩码改成 0xFFFF；") +
                    L10n.T("若游戏代码有固定 6 语言槽映射，仍需按 skill 逆向 exefs"));
        }

        // §6 收尾校验第 3 条：抽查 ≥3 条 file 记录的实际解压数据 SHA-256
        private static void CheckFileShas(DiagReport r, NupArchive ar, CancellationToken ct,
            IProgress<string> log, IProgress<int> pct, bool fullSha)
        {
            int n = ar.Files.Count;
            if (n == 0) { Add(r, DiagLevel.Info, L10n.T("文件摘要"), L10n.T("归档中没有文件记录")); return; }
            if (!fullSha)
            {
                Add(r, DiagLevel.Info, L10n.T("文件摘要"), L10n.T("未启用全量 SHA-256 校验（默认不勾选）"),
                    L10n.T("如需逐文件核对实际数据与文件记录摘要，请勾选诊断页「全量 SHA-256 校验」后重新诊断；") +
                    L10n.T("SeedSwap 安装时会逐文件校验摘要，损坏文件会报 'fails its checksum: the dump is damaged'"));
                pct?.Report(95);
                return;
            }

            int bad = 0;
            long checkedBytes = 0;
            for (int idx = 0; idx < n; idx++)
            {
                ct.ThrowIfCancellationRequested();
                var f = ar.Files[idx];
                log?.Report(L10n.T("全量 SHA-256 校验 #{0}/{1}（{2}，{3} B，codec={4}）…", (idx + 1), (n), (f.Name), L10n.Fmt((f.Size), "N0"), (f.Codec)));
                bool ok;
                byte[] actual = null;
                try
                {
                    using var s = ar.OpenFile(idx);
                    actual = Sha256(s, ct);
                    ok = f.Sha != null && actual.SequenceEqual(f.Sha);
                }
                catch (Exception ex)
                {
                    ok = false;
                    Add(r, DiagLevel.Fail, L10n.T("全量摘要"), L10n.T("文件 #{0}（{1}）读取/解压失败", (idx), (f.Name)),
                        ex.Message + L10n.T("\n建议「解包 → 压制」重建容器，并逐文件对比 payload 或重新获取干净来源"));
                    bad++;
                    r.BadFileIndices.Add(idx);
                    continue;
                }
                checkedBytes += (long)f.Size;
                if (!ok)
                {
                    r.BadFileIndices.Add(idx);
                    Add(r, DiagLevel.Fail, L10n.T("全量摘要"),
                        L10n.T("文件 #{0}（{1}）size={2} codec={3} 摘要不符", (idx), (f.Name), L10n.Fmt((f.Size), "N0"), (f.Codec)),
                        L10n.T("记录 sha={0}\n实际 sha={1}\n", (Hex(f.Sha)), (Hex(actual))) +
                        L10n.T("SeedSwap 安装此文件时会报 'fails its checksum: the dump is damaged'；") +
                        L10n.T("可在同 title 的旧版本包中查找同名同大小且记录/实际 SHA 均吻合的完好副本，点本页「执行文件替换」只替换这一条记录并全量复验；") +
                        L10n.T("否则需重新获取干净来源后压制"));
                    bad++;
                }
                pct?.Report(70 + (int)(25.0 * (idx + 1) / n));
            }
            if (bad == 0)
                Add(r, DiagLevel.Ok, L10n.T("全量摘要"), L10n.T("全部 {0} 条文件记录 SHA-256 与实际数据吻合", (n)),
                    L10n.T("已逐文件校验 {0} 字节（含 codec 1/2 解压流）", L10n.Fmt((checkedBytes), "N0")));
            else
                Add(r, DiagLevel.Info, L10n.T("全量摘要"), L10n.T("{0}/{1} 条文件记录摘要不符（明细见上方各 FAIL）", (bad), (n)),
                    L10n.T("file 记录 sha256 与实际 payload 不一致：按 §9 Case F 解包 → 压制重建，或用同 SHA 完好副本执行文件替换并全量复验"));
            pct?.Report(95);
        }

        private static void BuildLines(DiagReport r)
        {
            var lines = new List<string> { L10n.T("══ NUP 完整性诊断（只读） ══"), L10n.T("文件: {0}", (r.Path)), L10n.T("大小: {0} 字节  pkg: {1}  文件记录: {2}", L10n.Fmt((r.Size), "N0"), (r.PkgCount), (r.FileCount)) };
            string section = null;
            foreach (var it in r.Items)
            {
                if (it.Section != section)
                {
                    section = it.Section;
                    lines.Add($"── {section} ──");
                }
                string prefix = it.Level == DiagLevel.Fail ? "✗ FAIL" : it.Level == DiagLevel.Warn ? "! WARN"
                              : it.Level == DiagLevel.Info ? "· INFO" : "✓ PASS";
                lines.Add($"  [{prefix}] {it.Title}");
                if (!string.IsNullOrEmpty(it.Detail))
                    foreach (var dl in it.Detail.Split('\n'))
                        lines.Add("            " + dl); // 与 "  [✓ PASS] " 后的正文左端对齐（12 半角列）
            }
            r.Lines = lines;
        }

        // §8.1 一键修复：把误写成 04...X000 的 S1 本体 pkg 改回 01...X000，
        // 重算 UUID 与 TOC SHA；仅重写 superblock / TOC，payload 不修改，输出新文件不覆盖源。
        public static FixResult FixS2eUnderNamespace(string src, string dst, int pkgIndex,
            IProgress<string> log = null, CancellationToken ct = default)
        {
            string source = Path.GetFullPath(src);
            string target = Path.GetFullPath(dst);
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L10n.T("修复必须输出为新文件，不能覆盖源文件"));
            if (File.Exists(target))
                throw new IOException(L10n.T("输出文件已存在，拒绝覆盖: ") + target);

            var info = NupCore.Inspect(source);
            if (!info.SizeOk || !info.TocShaOk)
                throw new InvalidDataException(L10n.T("源文件大小或 TOC SHA-256 不符，请先修复原包"));
            using (var ar = NupArchive.Open(source, ct))
            {
                if (pkgIndex < 0 || pkgIndex >= ar.Packages.Count)
                    throw new ArgumentOutOfRangeException(nameof(pkgIndex));
                var p = ar.Packages[pkgIndex];
                if (p.Kind == 1 || p.Kind == 2 || p.Romfs == NupArchive.None)
                    throw new InvalidDataException(L10n.T("pkg{0} 不是 base（或没有 romfs），不是 S1 under 误标", (pkgIndex)));

                ulong oldTid = p.TitleId;
                ulong newTid = (oldTid & Low48Mask) | S1Namespace;
                if (oldTid >> 56 != 0x04)
                    throw new InvalidDataException(L10n.T("pkg{0} 当前命名空间不是 04，不属于本修复范围", (pkgIndex)));
                if (newTid == oldTid)
                    throw new InvalidOperationException(L10n.T("目标 Title ID 与当前相同，无需修复"));

                var pkgs = info.Pkgs.Select(x => x.Clone()).ToList();
                pkgs[pkgIndex].TitleId = newTid;
                byte[] newUuid = NupCore.ComputeUuid(pkgs);
                byte[] toc = (byte[])info.Toc.Clone();
                NupCore.PutU64(toc, info.Pkgs[pkgIndex].Rec, newTid);
                byte[] sb = (byte[])info.Sb.Clone();
                NupCore.Sha256(toc).CopyTo(sb, 0x18);
                newUuid.CopyTo(sb, 0x50);

                log?.Report(L10n.T("复制原文件到新文件（{0} GB）…", L10n.Fmt((info.Size / (1024.0 * 1024 * 1024)), "F2")));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var fi = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
                using (var fo = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    fi.CopyTo(fo, 1 << 20);
                    fo.Flush(true);
                    fo.Position = 0;
                    fo.Write(sb, 0, sb.Length);
                    fo.Position = (long)info.TocOffset;
                    fo.Write(toc, 0, toc.Length);
                    fo.Flush(true);
                }

                // 写后复验：superblock / TOC / UUID / 完整结构 / payload 抽样
                var check = NupCore.Inspect(target);
                if (!check.SizeOk || !check.TocShaOk || !check.Uuid.SequenceEqual(newUuid) ||
                    check.Pkgs[pkgIndex].TitleId != newTid)
                    throw new InvalidDataException(L10n.T("修复后容器校验失败"));
                using (var checkAr = NupArchive.Open(target, ct))
                {
                    if (checkAr.Packages.Count != ar.Packages.Count || checkAr.Files.Count != ar.Files.Count)
                        throw new InvalidDataException(L10n.T("修复后结构不一致"));
                    using var fa = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                    using var fb = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                    int[] samples = { 0, ar.Files.Count / 2, ar.Files.Count - 1 };
                    foreach (int idx in samples.Distinct())
                    {
                        if (idx < 0 || ar.Files[idx].Size == 0) continue;
                        var f = ar.Files[idx];
                        int len = (int)Math.Min(f.Stored, 4096);
                        byte[] a = new byte[len], b = new byte[len];
                        fa.Position = (long)f.Offset; fa.ReadExactly(a, 0, len);
                        fb.Position = (long)f.Offset; fb.ReadExactly(b, 0, len);
                        if (!a.SequenceEqual(b)) throw new InvalidDataException(L10n.T("payload 记录 #{0} 发生变化", (idx)));
                    }
                }
                var res = new FixResult
                {
                    NewPath = target,
                    PkgIndex = pkgIndex,
                    OldTitleId = oldTid,
                    NewTitleId = newTid,
                    Lines = new List<string>
                    {
                        L10n.T("══ S2E under 命名空间修复完成 ══"),
                        L10n.T("修复: pkg{0} 0x{1} → 0x{2}", (pkgIndex), L10n.Fmt((oldTid), "X16"), L10n.Fmt((newTid), "X16")),
                        L10n.T("新文件: {0}", (target)),
                        $"UUID: {Hex(info.Uuid)} → {Hex(newUuid)}",
                        L10n.T("TOC SHA-256 已重算；仅 superblock / TOC 变更，payload 逐字节不变；原件未改动"),
                    },
                };
                return res;
            }
        }
    }
}
