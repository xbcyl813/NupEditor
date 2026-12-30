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
        public List<int> BadFileIndices = new List<int>();

        public int FailCount => Items.Count(x => x.Level == DiagLevel.Fail && x.Section != "结论");
        public int WarnCount => Items.Count(x => x.Level == DiagLevel.Warn && x.Section != "结论");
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
            log?.Report("读取 superblock / TOC…");
            NupInfo info = NupCore.Inspect(r.Path);
            r.Size = info.Size;
            r.PkgCount = info.Pkgs.Count;

            Add(r, info.SizeOk ? DiagLevel.Ok : DiagLevel.Fail, "容器",
                $"文件大小: {info.Size:N0} 字节（sb.file_size={info.FileSize:N0}）",
                info.SizeOk ? null : "sb.file_size 与真实文件大小不符，需先修复容器");
            Add(r, info.TocShaOk ? DiagLevel.Ok : DiagLevel.Fail, "容器", "TOC SHA-256",
                info.TocShaOk ? $"TOC {info.TocSize:N0} 字节，摘要吻合" : "TOC 摘要不匹配，需先修复容器");
            bool uuidOk = NupCore.ComputeUuid(info.Pkgs).SequenceEqual(info.Uuid);
            Add(r, uuidOk ? DiagLevel.Ok : DiagLevel.Fail, "容器", "身份 UUID（权威算法）",
                uuidOk ? Hex(info.Uuid) : $"实际 {Hex(info.Uuid)}，按 pkg 重算 {Hex(NupCore.ComputeUuid(info.Pkgs))}");

            NupArchive ar = null;
            NupCore.NupStructure st = null;
            NupCore.ResolvedMeta resolved = null;
            try
            {
                ar = NupArchive.Open(r.Path, ct);
                r.FileCount = ar.Files.Count;
                r.FileNames = ar.Files.Select(f => f.Name).ToList();
                Add(r, DiagLevel.Ok, "容器", "目录树 / extent / pkg 归属完整校验",
                    $"{ar.Packages.Count} pkg，{ar.Files.Count} 条文件记录，未压缩总量 {ar.UncompressedTotal / (1024.0 * 1024 * 1024):F2} GB" +
                    (ar.SharedFileNodes > 0 ? $"；{ar.SharedFileNodes} 个文件节点被多目录共享（更新包去重复用，正常）" : ""));
                if (info.TocOffset != 0x80UL)
                {
                    bool tail = info.TocOffset + info.TocSize == (ulong)info.Size;
                    bool canReloc = tail && 0x80UL + info.TocSize <= ar.BlobOffset;
                    Add(r, tail ? DiagLevel.Fail : DiagLevel.Warn, "容器",
                        tail ? "TOC 位于文件尾部（导致 SeedSwap MTP 流式安装失败）" : "TOC 不在标准位置（MTP 流式安装风险）",
                        $"toc_off={info.TocOffset:N0}（标准 128），toc_size={info.TocSize:N0}，blob_off={ar.BlobOffset:N0}" +
                        (tail ? "，TOC 位于文件尾部" : "") +
                        "。SeedSwap 通过 MTP 流式安装时先读 TOC 会把读取位置推到该偏移，位于其前的 code/control 数据无法注册 stream cache，" +
                        (tail
                            ? "会报 'A code/control range was read before the stream cache was ready'，游戏无法完成安装。"
                            : "可能报 'A code/control range was read before the stream cache was ready'。") +
                        (canReloc
                            ? "诊断完成后可点本页「TOC 前置修复（另存新文件）」轻量修复（payload 逐字节不动，原件只读）。"
                            : "建议「解包 → 压制」重建标准头部 TOC 布局。"));
                    r.NeedTocRelocate = canReloc;
                }
                if (ar.OrphanDirs > 0 || ar.OrphanFiles > 0 || ar.UnusedSlots > 0)
                    Add(r, DiagLevel.Warn, "容器", "TOC 含未引用节点（冗余，非故障）",
                        $"{ar.OrphanDirs} 个未引用目录、{ar.OrphanFiles} 条未引用文件记录、{ar.UnusedSlots} 个未使用子项槽；" +
                        "SeedSwap 仅从 pkg root 遍历，不影响读取，通常为修复/替换 pkg 后的旧节点残留；如需清理可用「解包 → 压制」重建");
                st = NupCore.Analyze(info, r.Path);
                resolved = NupCore.Resolve(st);
                Add(r, DiagLevel.Info, "容器", "SeedSwap 角色", st.DescribeRoles());
                foreach (var pm in st.Pkgs)
                {
                    var p = pm.Pkg;
                    Add(r, DiagLevel.Info, "pkg 列表",
                        $"pkg{pm.Index} [{pm.Role}] 0x{p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} flags=0x{p.Flags:X2}",
                        pm.TlvSummary);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, "容器", "结构校验未通过",
                    ex.Message + "\n容器结构损坏或头部/TOC 不一致；建议「解包 → 压制」重建容器，或按该异常核对 TOC 结构");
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
                x.Title.StartsWith("TOC 位于文件尾部", StringComparison.Ordinal));
            string tocAdvice = tocIssue
                ? "其中 TOC 位于文件尾部会导致 SeedSwap MTP 流式安装失败；诊断完成后请点本页「TOC 前置修复（另存新文件）」处理。"
                : "";
            if (r.FailCount == 0 && warnChecks == 0)
                Add(r, DiagLevel.Ok, "结论",
                    fullSha ? "未发现结构性故障；容器、身份与全量 SHA-256 摘要均正常"
                            : "未发现结构性故障；容器、身份与结构检查均正常（未启用全量 SHA-256 校验）",
                    (fullSha ? "" : "如需逐文件核对实际数据与记录摘要，请勾选诊断页「全量 SHA-256 校验」后重新诊断；") +
                    "静态检查不能替代实机验证；若游戏仍异常，请按 skill 判据检查 exefs 代码或资源层");
            else if (r.CanFixS2eUnder && r.FailCount == 1 && warnChecks == 0)
                Add(r, DiagLevel.Info, "结论", "仅发现 S2E under 命名空间错误，可点「修复 S2E under 命名空间」输出新文件（原件不动）");
            else if (r.FailCount == 0)
                Add(r, DiagLevel.Warn, "结论", $"发现 {warnChecks} 项需关注的问题（0 FAIL / {warnChecks} WARN），诊断未全部通过",
                    tocAdvice + "可按上方各检查点给出的处置建议点本页对应修复按钮；所有修复均先 dry-run 预览并另存新文件，原件不动");
            else
                Add(r, DiagLevel.Warn, "结论", $"存在 {r.FailCount} 项结构性/兼容性故障，游戏可能无法正常安装或启动",
                    tocAdvice + "可按上方各检查点给出的处置建议点本页对应修复按钮；所有修复均先 dry-run 预览并另存新文件，原件不动");

            pct?.Report(100);
            BuildLines(r);
            return r;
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
            r.SuggestedDisplayVersion = suggested;
            r.VersionZeroPkgs = zeros;
            if (zeros.Count > 0)
            {
                Add(r, DiagLevel.Fail, "版本一致性",
                    $"pkg.version == 0（pkg{string.Join(", pkg", zeros)}）—— HOME 显示 0.0.0 / 一直提示更新",
                    (NupSurgicalFix.ParseDisplayVersion(suggested).HasValue
                        ? $"从包内 NACP 0x3060 读到 {suggested}，可点本页「修复 HOME 版本 0.0.0」一键补齐 pkg.version 与 meta TLV 0002/0004/0006（另存新文件）。"
                        : "包内未找到合法 x.y.z 显示版本，请先在「信息修改/压制nup」页填写显示版本号；") +
                    "不要改 payload 或整包重打包");
                return;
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
             .Select(x => (x.Src, Val: NupSurgicalFix.ParseDisplayVersion(x.Val.Length > 15 ? x.Val.Substring(0, 15) : x.Val).HasValue
                                    ? (x.Val.Length > 15 ? x.Val.Substring(0, 15) : x.Val) : null))
             .Where(x => x.Val != null).ToList();
            if (trio.Select(x => x.Val).Distinct().Count() > 1)
                Add(r, DiagLevel.Warn, "版本一致性",
                    $"版本四处不一致：pkg.version={verStr}，TLV 0004={fromTlv ?? "(无)"}，NACP 0x3060={fromNacp ?? "(无)"}，System/Version.txt={fromVersionTxt ?? "(无)"}",
                    "HOME 显示版本取自 TOC 的 pkg.version，游戏内/更新提示可能读 NACP 或 Version.txt；如出现版本错乱请先在「信息修改/压制nup」统一填写显示版本号");
            else
                Add(r, DiagLevel.Info, "版本一致性", $"版本四处核对：pkg.version={verStr}；TLV 0004 / NACP 0x3060 / Version.txt 均一致或不存在");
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
                Add(r, DiagLevel.Fail, "NACP 完整性",
                    $"pkg{string.Join("、pkg", missing)} meta 缺 TLV 0002 (control.nacp)",
                    "SeedSwap HOME 会用全 0 NACP 合成 control 并按 control_fix() 兜底（account save 256/128 MiB、cache 64/16 MiB）；" +
                    "若游戏实际申请量高于兜底值（如 Minecraft S2E 申请 save 288/288 MiB、cache idx3 1024/256 MiB），会出现运行报错或存档异常。" +
                    "可点本页「完全补齐 NACP」按默认 512 / 1024 MiB 或自定义容量补全（另存新文件、payload 一字不动）");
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
                Add(r, DiagLevel.Info, "NACP 完整性",
                    $"存档/缓存容量{(zero ? "全 0" : "恰等于 HOME 兜底值")}（save={save / MiB} MiB / journal={saveJ / MiB} MiB，cache={cache / MiB} MiB / journal={cacheJ / MiB} MiB）",
                    "HOME 的 control_fix() 会按兜底值 256/128 MiB + cache 64/16 MiB 处理；若游戏申请量更大可能运行报错或存档异常。" +
                    "可按游戏实际需要点本页「完全补齐 NACP」调整（默认 512 / 1024 MiB，另存新文件）");
            }
            else
                Add(r, DiagLevel.Ok, "NACP 完整性",
                    $"存档 {save / MiB} MiB / 日志 {saveJ / MiB} MiB，缓存 {cache / MiB} MiB / 日志 {cacheJ / MiB} MiB（非零且非兜底值）");
        }

        // B 档只读增强：复刻 seedswap/source/nup.c select_merged_romfs() 的四个 System/ 标记（§7 #14）
        private static void CheckMergedRomfs(DiagReport r, NupArchive ar, NupCore.NupStructure st)
        {
            if (st.BaseIndex < 0 || st.UnderIndex >= 0) return;
            var basePkg = ar.Packages[st.BaseIndex];
            if ((basePkg.TitleId >> 56) != 4) return; // 仅 S2E 命名空间
            int pkg = st.NewestIndex >= 0 ? st.NewestIndex : st.BaseIndex;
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
            Add(r, merged ? DiagLevel.Info : DiagLevel.Warn, "S2E merged_romfs",
                $"SeedSwap select_merged_romfs 复刻：{hit}/4 个 System/ 标记 → merged_romfs={(merged ? "true" : "false")}",
                (merged
                    ? "四标记齐全，SeedSwap 会保留游戏自身原生 RomFS 选择（PR 53 路径）。"
                    : "缺少 " + string.Join("、", missing) + "；若游戏依赖 s2e-merged-conorig 适配层，强行开启 merged_romfs 会实机报错（§7 #14 已证否）。" +
                      "本诊断只读，不提供强制开关；需对照 SeedSwap 转换日志判断") +
                "\n注意：2162-0102 / 2168-0002 多为上游适配层与 build 问题，容器侧三条改法已证否，勿盲目改 addon namespace 或补 S1 under");
        }

        // B 档只读增强：NSO0 段头自洽（§5 / §6 第 5 条），仅报告不自动改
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
                        Add(r, DiagLevel.Warn, "NSO 段头", $"pkg{pkg.Index} {kv.Key} 读取失败", ex.Message);
                        continue;
                    }
                    if (nso.Length < 0x100 || Ascii(nso, 0, 4) != "NSO0")
                    {
                        Add(r, DiagLevel.Warn, "NSO 段头", $"pkg{pkg.Index} {kv.Key} 不是 NSO0", "跳过段头核对");
                        continue;
                    }
                    uint textOff = NupCore.U32(nso, 0x04), roOff = NupCore.U32(nso, 0x0C);
                    uint textSize = NupCore.U32(nso, 0x20), roSize = NupCore.U32(nso, 0x28);
                    uint compSize = NupCore.U32(nso, 0x60);
                    bool ok = textOff >= 0x100 && textOff < nso.Length && textOff + textSize <= nso.Length &&
                              roOff >= 0x100 && roOff < nso.Length && roOff + roSize <= nso.Length &&
                              compSize > 0 && compSize <= nso.Length - textOff;
                    Add(r, ok ? DiagLevel.Ok : DiagLevel.Fail, "NSO 段头",
                        $"pkg{pkg.Index} {kv.Key} 段头自洽",
                        ok ? $"text=0x{textOff:X}..0x{textOff + textSize:X}，ro=0x{roOff:X}..0x{roOff + roSize:X}，comp_size=0x{compSize:X}"
                           : $"text=0x{textOff:X}+0x{textSize:X}，ro=0x{roOff:X}+0x{roSize:X}，comp_size=0x{compSize:X}，文件长 0x{nso.Length:X}；可能未解压或段头损坏");
                }
            }
            if (hits == 0) Add(r, DiagLevel.Info, "NSO 段头", "未发现可检查的 exefs/main 模块");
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
                Add(r, DiagLevel.Ok, "S2E under", $"S1 under 层存在: 0x{s1:X16}",
                    "SeedSwap 可正常定位 S1 下层（完整游戏 + 升级叠加）");
                return;
            }
            if (wrong.Count == 0)
            {
                Add(r, DiagLevel.Info, "S2E under", "无独立 S1 under 包",
                    "合并式 S2E 包（走 merged_romfs），不属 §8.1 命名空间错误");
                return;
            }

            foreach (var w in wrong)
                Add(r, DiagLevel.Fail, "S2E under",
                    $"pkg{w.Index} 命名空间错误: 0x{w.Pkg.TitleId:X16} → 应为 0x{s1:X16}",
                    "S1 本体被错写成 04...X000，SeedSwap 找不到 under 层，只会安装约 1GB 升级补丁且无法运行（重打包也修不了）\n" +
                    "可点「修复 S2E under 命名空间」一键生成新文件（原件不动，payload 不变）");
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
                Add(r, DiagLevel.Info, "NPDM", $"pkg{st.BaseIndex} 无 exefs/main.npdm，跳过身份校验");
                return;
            }
            var f = ar.Files[fi];
            byte[] npdm;
            try
            {
                using var s = ar.OpenFile(fi);
                if (f.Size > MaxNpdmBytes) throw new InvalidDataException("NPDM 超过 32 MiB，跳过");
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                npdm = ms.ToArray();
            }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, "NPDM", "读取 exefs/main.npdm 失败",
                    ex.Message + "\n请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0");
                return;
            }
            bool shaOk = f.Sha != null && NupCore.Sha256(npdm).SequenceEqual(f.Sha);
            Add(r, shaOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM",
                $"文件记录 #{fi} SHA-256",
                $"size={f.Size} stored={f.Stored} codec={f.Codec} sha={Hex(f.Sha).Substring(0, Math.Min(16, Hex(f.Sha).Length))}…" +
                (shaOk ? "" : "（记录摘要与实际数据不符）"));

            if (npdm.Length < 0x80 || Ascii(npdm, 0, 4) != "META")
            {
                Add(r, DiagLevel.Fail, "NPDM", "不是有效 NPDM（缺少 META 魔数）",
                    "请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0");
                return;
            }
            int aci = (int)NupCore.U32(npdm, 0x70);
            int acid = (int)NupCore.U32(npdm, 0x78);
            if (aci + 0x40 > npdm.Length || Ascii(npdm, aci, 4) != "ACI0")
            {
                Add(r, DiagLevel.Fail, "NPDM", "ACI0 块无效",
                    "请恢复原始/干净的 NPDM（exefs/main.npdm 与 meta TLV 0001 一起），不要只改明文 ACI0");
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
                Add(r, DiagLevel.Fail, "NPDM", "ACID 魔数未找到（签名块损坏）",
                    $"ACI0 ProgramId=0x{pid:X16}\n签名块受 RSA 保护，请恢复原始/干净的 NPDM（exefs 与 TLV 0001 一起），不要只改明文 ACI0");
                return;
            }
            ulong amin = NupCore.U64(npdm, magicAt + 0x10);
            ulong amax = NupCore.U64(npdm, magicAt + 0x18);
            bool inRange = amin <= pid && pid <= amax;
            bool seedOk = pid == (basePkg.TitleId & ~0x800UL);

            Add(r, DiagLevel.Info, "NPDM", $"签名: {sig}；ACI0 ProgramId=0x{pid:X16}；ACID 范围 0x{amin:X16}..0x{amax:X16}");
            Add(r, seedOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", "(1) SeedSwap 名字校验",
                $"ACI0 0x{pid:X16} vs base title_id&~0x800 0x{basePkg.TitleId & ~0x800UL:X16}");
            Add(r, inRange ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", "(2) 内核 ACID 签名范围校验",
                inRange ? "ACI0 在 RSA 签名的 ACID 范围内" : "ACI0 越出签名范围（NPDM 自相矛盾）");

            var tlv1 = basePkg.Tlvs.FirstOrDefault(t => t.Type == 0x0001);
            bool npdmAtZero = basePkg.Tlvs.Any(t => t.Type == 0x0000 && NupCore.IsNpdmPayload(t.Payload));
            if (tlv1 == null && npdmAtZero)
                Add(r, DiagLevel.Warn, "NPDM", "meta TLV 0000 误放 NPDM（非标准 0-based 布局）",
                    "SeedSwap 见到 TLV 0000 的 \"META\" 头会把所有字段编号减一读取，HOME 名称会错位为版本号、图标丢失；在「信息修改/压制nup」打开并另存新文件，程序会自动规范化为 TLV 0001");
            else if (tlv1 == null)
                Add(r, DiagLevel.Warn, "NPDM", "meta TLV 0001 缺失", "部分 packer 不写 0001；若 HOME 报错需补齐与 exefs/main.npdm 一致的副本");
            else
                Add(r, tlv1.Payload.SequenceEqual(npdm) ? DiagLevel.Ok : DiagLevel.Fail, "NPDM",
                    $"meta TLV 0001 ({tlv1.Payload.Length} B) 与 exefs/main.npdm",
                    tlv1.Payload.SequenceEqual(npdm) ? "逐字节一致" : "两份 NPDM 不一致，须以原始干净 NPDM 同步两份（不要只改明文 ACI0）");

            if (!inRange)
                Add(r, DiagLevel.Fail, "NPDM 处置建议", "先恢复原始/干净的 NPDM（exefs 文件与 TLV 0001 一起）",
                    "ACID 范围被 RSA 签名锁死，不能只改明文 ACI0：那样 SeedSwap 放行但内核拒绝启动（能加 HOME、无法启动）");
            else if (!seedOk)
                Add(r, DiagLevel.Fail, "NPDM 处置建议", "NPDM 自洽，错的是容器 → 迁移整套容器 title_id 体系",
                    $"按 NPDM 的 namespace（0x{pid:X16}）同步改全部 pkg title_id、NACP 内所有自身 ID、UUID 与 TOC SHA；不要改 NPDM 明文 ACI0");
            else if (tlv1 != null && !tlv1.Payload.SequenceEqual(npdm))
                Add(r, DiagLevel.Fail, "NPDM 处置建议", "以原始干净的 NPDM 同步 exefs/main.npdm 与 meta TLV 0001",
                    "两份 NPDM 必须逐字节一致；手上没有原始 NPDM 时不要盲目改明文 ACI0 或重算签名");
        }

        // §2 D / §3 / §7 #20：每个声明的语言位必须有 name[i]，中文位是 13(zh-TW)/14(zh-CN)
        private static void CheckLanguageMask(DiagReport r, NupCore.ResolvedMeta resolved)
        {
            if (resolved?.Nacp == null || resolved.Nacp.Length < 0x3080)
            {
                Add(r, DiagLevel.Warn, "语言掩码", "无有效 NACP（TLV 0002），无法核对语言掩码");
                return;
            }
            byte[] nacp = resolved.Nacp;
            uint mask = NupCore.U32(nacp, 0x302C);
            bool packedBroken = nacp[NupCore.NacpTitlesFormat] == 1 && !NupCore.IsPackedNacp(nacp);
            if (packedBroken)
                Add(r, DiagLevel.Fail, "NACP 标题表",
                    "0x3215=1 声明压缩标题表，但 0x0002 起的 zlib 流已损坏（HOME 会无图标/名称回退为版本号）",
                    "用新版 NupEditor 打开此 NUP 并点「应用」，另存为新文件即可自动将标题表转成明文格式并恢复 HOME 显示；诊断本身不会自动改写文件");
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
            Add(r, DiagLevel.Info, "语言掩码", $"0x302C = 0x{mask:X4}（标题表 {(nacp[NupCore.NacpTitlesFormat] == 1 ? (packedBroken ? "packed 损坏" : "packed") : "plain")}）；中文位 zh-TW(13)={((mask & (1u << 13)) != 0 ? "开" : "关")}、zh-CN(14)={((mask & (1u << 14)) != 0 ? "开" : "关")}");

            if (declaredNoName.Count == 0 && namedNotDeclared.Count == 0)
                Add(r, DiagLevel.Ok, "语言掩码", "16 槽名称与支持语言位完全一致");
            if (declaredNoName.Count > 0)
                Add(r, DiagLevel.Fail, "语言掩码", $"已声明支持但名称为空: {string.Join("、", declaredNoName)}",
                    "HOME 可能显示空白或回退异常；请切到「信息修改/压制nup」→「语言 / 掩码」子页修正：" +
                    "若首页尚未打开此 NUP，先在「基础信息」页打开同一个文件，再补齐上述语言的名称或取消勾选对应支持语言位，最后另存为新文件（诊断本身不会自动改写）");
            if (namedNotDeclared.Count > 0)
                Add(r, DiagLevel.Warn, "语言掩码", $"有名称但未声明支持: {string.Join("、", namedNotDeclared)}",
                    "系统 GetDesiredLanguage 不会返回未声明的语言；可在「信息修改/压制nup」→「语言 / 掩码」子页勾选对应语言位（如需中文请勾选 bit13/bit14 并确保槽内有名称），另存为新文件");

            byte startup = nacp[0x3025];
            r.NeedStartupUserFix = startup != 1;
            Add(r, startup == 1 ? DiagLevel.Ok : DiagLevel.Warn, "语言掩码",
                $"startup_user_account (0x3025) = {startup}",
                startup == 1 ? null : "真机恒为 1；为 0 时点游戏不会弹「选择用户」；可点本页「修复启动时选用户」另存新文件");
            const uint chineseBits = (1u << 13) | (1u << 14);
            bool hasSeed = titles.Cast<string>().Any(x => !string.IsNullOrWhiteSpace(x));
            r.NeedChineseLangBits = (mask & chineseBits) != chineseBits && hasSeed;
            if (r.NeedChineseLangBits)
                Add(r, DiagLevel.Info, "语言掩码",
                    $"NACP 未声明中文位（0x302C=0x{mask:X4}）",
                    "若包内有中文资源但系统不提供中文选项，可点本页「安全补中文语言位」：仅置 bit13/bit14 并从已有标题复制占位名，不会把掩码改成 0xFFFF；" +
                    "若游戏代码有固定 6 语言槽映射，仍需按 skill 逆向 exefs");
        }

        // §6 收尾校验第 3 条：抽查 ≥3 条 file 记录的实际解压数据 SHA-256
        private static void CheckFileShas(DiagReport r, NupArchive ar, CancellationToken ct,
            IProgress<string> log, IProgress<int> pct, bool fullSha)
        {
            int n = ar.Files.Count;
            if (n == 0) { Add(r, DiagLevel.Info, "文件摘要", "归档中没有文件记录"); return; }
            if (!fullSha)
            {
                Add(r, DiagLevel.Info, "文件摘要", "未启用全量 SHA-256 校验（默认不勾选）",
                    "如需逐文件核对实际数据与文件记录摘要，请勾选诊断页「全量 SHA-256 校验」后重新诊断；" +
                    "SeedSwap 安装时会逐文件校验摘要，损坏文件会报 'fails its checksum: the dump is damaged'");
                pct?.Report(95);
                return;
            }

            int bad = 0;
            long checkedBytes = 0;
            for (int idx = 0; idx < n; idx++)
            {
                ct.ThrowIfCancellationRequested();
                var f = ar.Files[idx];
                log?.Report($"全量 SHA-256 校验 #{idx + 1}/{n}（{f.Name}，{f.Size:N0} B，codec={f.Codec}）…");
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
                    Add(r, DiagLevel.Fail, "全量摘要", $"文件 #{idx}（{f.Name}）读取/解压失败",
                        ex.Message + "\n建议「解包 → 压制」重建容器，并逐文件对比 payload 或重新获取干净来源");
                    bad++;
                    r.BadFileIndices.Add(idx);
                    continue;
                }
                checkedBytes += (long)f.Size;
                if (!ok)
                {
                    r.BadFileIndices.Add(idx);
                    Add(r, DiagLevel.Fail, "全量摘要",
                        $"文件 #{idx}（{f.Name}）size={f.Size:N0} codec={f.Codec} 摘要不符",
                        $"记录 sha={Hex(f.Sha)}\n实际 sha={Hex(actual)}\n" +
                        "SeedSwap 安装此文件时会报 'fails its checksum: the dump is damaged'；" +
                        "可在同 title 的旧版本包中查找同名同大小且记录/实际 SHA 均吻合的完好副本，点本页「执行定点替换」只替换这一条记录并全量复验；" +
                        "否则需重新获取干净来源后压制");
                    bad++;
                }
                pct?.Report(70 + (int)(25.0 * (idx + 1) / n));
            }
            if (bad == 0)
                Add(r, DiagLevel.Ok, "全量摘要", $"全部 {n} 条文件记录 SHA-256 与实际数据吻合",
                    $"已逐文件校验 {checkedBytes:N0} 字节（含 codec 1/2 解压流）");
            else
                Add(r, DiagLevel.Info, "全量摘要", $"{bad}/{n} 条文件记录摘要不符（明细见上方各 FAIL）",
                    "file 记录 sha256 与实际 payload 不一致：按 §9 Case F 解包 → 压制重建，或用同 SHA 完好副本定点替换并全量复验");
            pct?.Report(95);
        }

        private static void BuildLines(DiagReport r)
        {
            var lines = new List<string> { "══ NUP 完整性诊断（只读） ══", $"文件: {r.Path}", $"大小: {r.Size:N0} 字节  pkg: {r.PkgCount}  文件记录: {r.FileCount}" };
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
        // 重算 UUID 与 TOC SHA；仅重写 superblock / TOC，payload 一字不动，输出新文件不覆盖源。
        public static FixResult FixS2eUnderNamespace(string src, string dst, int pkgIndex,
            IProgress<string> log = null, CancellationToken ct = default)
        {
            string source = Path.GetFullPath(src);
            string target = Path.GetFullPath(dst);
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("修复必须输出为新文件，不能覆盖源文件");
            if (File.Exists(target))
                throw new IOException("输出文件已存在，拒绝覆盖: " + target);

            var info = NupCore.Inspect(source);
            if (!info.SizeOk || !info.TocShaOk)
                throw new InvalidDataException("源文件大小或 TOC SHA-256 不符，请先修复原包");
            using (var ar = NupArchive.Open(source, ct))
            {
                if (pkgIndex < 0 || pkgIndex >= ar.Packages.Count)
                    throw new ArgumentOutOfRangeException(nameof(pkgIndex));
                var p = ar.Packages[pkgIndex];
                if (p.Kind == 1 || p.Kind == 2 || p.Romfs == NupArchive.None)
                    throw new InvalidDataException($"pkg{pkgIndex} 不是 base（或没有 romfs），不是 S1 under 误标");

                ulong oldTid = p.TitleId;
                ulong newTid = (oldTid & Low48Mask) | S1Namespace;
                if (oldTid >> 56 != 0x04)
                    throw new InvalidDataException($"pkg{pkgIndex} 当前命名空间不是 04，不属于本修复范围");
                if (newTid == oldTid)
                    throw new InvalidOperationException("目标 Title ID 与当前相同，无需修复");

                var pkgs = info.Pkgs.Select(x => x.Clone()).ToList();
                pkgs[pkgIndex].TitleId = newTid;
                byte[] newUuid = NupCore.ComputeUuid(pkgs);
                byte[] toc = (byte[])info.Toc.Clone();
                NupCore.PutU64(toc, info.Pkgs[pkgIndex].Rec, newTid);
                byte[] sb = (byte[])info.Sb.Clone();
                NupCore.Sha256(toc).CopyTo(sb, 0x18);
                newUuid.CopyTo(sb, 0x50);

                log?.Report($"复制原文件到新文件（{info.Size / (1024.0 * 1024 * 1024):F2} GB）…");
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
                    throw new InvalidDataException("修复后容器校验失败");
                using (var checkAr = NupArchive.Open(target, ct))
                {
                    if (checkAr.Packages.Count != ar.Packages.Count || checkAr.Files.Count != ar.Files.Count)
                        throw new InvalidDataException("修复后结构不一致");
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
                        if (!a.SequenceEqual(b)) throw new InvalidDataException($"payload 记录 #{idx} 发生变化");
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
                        "══ S2E under 命名空间修复完成 ══",
                        $"修复: pkg{pkgIndex} 0x{oldTid:X16} → 0x{newTid:X16}",
                        $"新文件: {target}",
                        $"UUID: {Hex(info.Uuid)} → {Hex(newUuid)}",
                        "TOC SHA-256 已重算；仅 superblock / TOC 变更，payload 逐字节不变；原件未改动",
                    },
                };
                return res;
            }
        }
    }
}
