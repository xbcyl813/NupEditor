// HOME monotonic-order NUP rewriter (read-only estimate + copy-on-write reorder).
//
// SeedSwap's OrderedSink emits base RomFS and every bundled add-on RomFS straight
// into HOME in strictly increasing offset order.  When a Switch 2 Edition merged
// package shares physical extents between base and add-on trees at different HOME
// target offsets, a single monotonic pass cannot emit the same extent twice:
// those shared extents must be expanded into independent physical copies.
//
// Estimation is pure TOC arithmetic (no payload reads) and predicts the new file
// size to the byte.  Reordering never modifies the source; it writes <out>.partial
// and commits only after structural + raw-extent SHA-256 verification.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NupEditor
{
    public sealed class HomeOrderEstimate
    {
        public string SourcePath;
        public long SourceSize;
        public long BlobOffset;
        public long TocOffset;
        public long TocSize;
        public bool TailToc;        // non-0x80 TOC placed as the trailing block
        public bool CanRelocateToc; // lightweight TOC-to-0x80 relocation is possible
        public long HomeTargetLimit;    // base + add-on HOME logical RomFS size
        public long ExpansionBytes;     // pure payload bytes added by expanding shared extents
        public long EstimatedNewSize;   // byte-exact predicted new file size
        public long Delta => EstimatedNewSize - SourceSize;
        public int TitleCount;
        public int UniqueRomfsExtents;
        public int HomeBlocks;
        public int SharedDiffExtents;   // extents used at >1 distinct HOME offset
        public int ExtraExtents;        // exefs / orphan extents kept unchanged
        public int Backwards;
        public long MaxGap;
        public bool Monotonic;      // rewritten layout passes OrderedSink
        public bool OriginalMonotonic; // source layout passes OrderedSink as-is
        public int OriginalBackwards;
        public long OriginalMaxGap;
        public bool NeedsReorder;   // add-on title whose source layout would fall back on Switch 2
        public bool NeedTocStandardize; // non-standard TOC offset that lightweight relocation cannot fix
        public string AdviceShort;
        public string[] TitleSummaries;
        public List<string> Lines = new List<string>();
        public string Summary => string.Join("\r\n", Lines);
    }

    public static class NupHomeOrder
    {
        public const long OrderedGap = 4096;
        public const long Chunk = 4L << 20;
        private const ulong DataStart = 0x50;
        private const int IoBuf = 16 << 20;

        private sealed class Block
        {
            public int Title;
            public ulong SrcOff, Size, Stored, Dst, NewOff;
            public byte[] Sha;
            public byte Codec;
        }

        private sealed class Plan
        {
            public HomeOrderEstimate Estimate;
            public NupArchive Archive;
            public List<int> Titles = new List<int>();
            public List<Block> Blocks = new List<Block>();
            public List<Block> Extra = new List<Block>();
            public Dictionary<int, ulong> MetaOff = new Dictionary<int, ulong>();
            public ulong NewTocOff, NewBlobOff, NewSize;
        }

        private static ulong Align(ulong v) => (v + 15UL) & ~15UL;
        private static long Align(long v) => (v + 15L) & ~15L;
        private static string Gb(long v) => (v / 1e9).ToString("F2", CultureInfo.InvariantCulture) + " GB";

        private static void Check(CancellationToken ct) => ct.ThrowIfCancellationRequested();

        private static List<int> Titles(NupArchive ar)
        {
            // SeedSwap uses nup_newest() as base and all kind==2 add-ons ordered by
            // their DLC index (low 12 bits of the add-on Title ID).
            var info = NupCore.Inspect(ar.Path);
            var st = NupCore.Analyze(info, ar.Path);
            int baseIdx = st.PrimaryIndex;
            if (baseIdx < 0 || baseIdx >= ar.Packages.Count) baseIdx = 0;
            var titles = new List<int> { baseIdx };
            titles.AddRange(st.Pkgs
                .Where(p => p.IsAddon && p.Index >= 0 && p.Index < ar.Packages.Count)
                .OrderBy(p => ar.Packages[p.Index].TitleId & 0xFFFUL)
                .Select(p => p.Index));
            return titles;
        }

        /// <summary>Read-only, pure-TOC estimate. No payload bytes are read or decompressed.</summary>
        public static HomeOrderEstimate Estimate(string srcPath, CancellationToken ct = default)
        {
            using var ar = NupArchive.Open(srcPath, ct);
            return BuildPlan(ar, null, ct).Estimate;
        }

        private static Plan BuildPlan(NupArchive ar, IProgress<string> progress, CancellationToken ct)
        {
            Check(ct);
            progress?.Report(L10n.T("解析 TOC 与 pkg 角色…"));
            var plan = new Plan { Archive = ar };
            var titles = Titles(ar);
            plan.Titles = titles;
            var pkgs = ar.Packages;

            // TOC normally sits right after the superblock; some dumps place it at
            // the end of the file (e.g. BotW S2E).  Relocate to 0x80 when rewriting.
            var info = NupCore.Inspect(ar.Path);
            bool tocAtStart = info.TocOffset == 0x80;
            ulong newTocOff = 0x80;
            ulong newBlobOff = tocAtStart ? ar.BlobOffset : Align(0x80UL + info.TocSize);
            plan.NewTocOff = newTocOff;
            plan.NewBlobOff = newBlobOff;

            // Per title: walk its RomFS tree, deduplicate physical extents by
            // (offset,size) and assign HOME target offsets with 16-byte alignment.
            var titleSummaries = new List<string>();
            var frmap = new Dictionary<(int, ulong, ulong), ArchiveFile>();
            var titleBlocks = new Dictionary<int, List<(ulong SrcOff, ulong Size, ulong Foff)>>();
            var titleStarts = new Dictionary<int, ulong>();
            ulong titleCursor = 0;
            for (int ti = 0; ti < titles.Count; ti++)
            {
                Check(ct);
                int pi = titles[ti];
                string role = ti == 0 ? "base" : "addon";
                titleStarts[pi] = titleCursor;
                var fis = pkgs[pi].Files.Where(kv => kv.Key.StartsWith("romfs/", StringComparison.Ordinal))
                    .Select(kv => kv.Value).Distinct().ToList();
                var frs = fis.Select(i => ar.Files[i])
                    .Where(f => f.Size > 0)
                    .OrderBy(f => f.Offset).ThenBy(f => f.Size).ToList();
                var seen = new HashSet<(ulong, ulong)>();
                var blocks = new List<(ulong, ulong, ulong)>();
                ulong at = 0;
                foreach (var fr in frs)
                {
                    var k = (fr.Offset, fr.Size);
                    if (!seen.Add(k)) continue;
                    at = Align(at);
                    blocks.Add((fr.Offset, fr.Size, at));
                    frmap.TryAdd((pi, fr.Offset, fr.Size), fr);
                    at += fr.Size;
                }
                titleBlocks[pi] = blocks;
                titleSummaries.Add($"pkg{pi}({role}): {blocks.Count} extents, HOME {Gb((long)at)}");
                titleCursor = Align(titleStarts[pi] + at);
            }
            ulong homeLimit = titleCursor;

            foreach (int pi in titles)
            {
                ulong baseDst = titleStarts[pi] + DataStart;
                foreach (var (srcOff, size, foff) in titleBlocks[pi])
                {
                    var fr = frmap[(pi, srcOff, size)];
                    plan.Blocks.Add(new Block
                    {
                        Title = pi, SrcOff = srcOff, Size = size, Stored = fr.Stored,
                        Codec = fr.Codec, Sha = fr.Sha, Dst = baseDst + foff,
                    });
                }
            }
            plan.Blocks.Sort((a, b) => a.Dst.CompareTo(b.Dst));

            // Non-RomFS extents (exefs, orphan file records) are preserved once.
            var homeSrc = new HashSet<ulong>(plan.Blocks.Select(b => b.SrcOff));
            var extraByOff = new Dictionary<ulong, ArchiveFile>();
            foreach (var fr in ar.Files)
                if (fr.Stored > 0 && !homeSrc.Contains(fr.Offset))
                    extraByOff.TryAdd(fr.Offset, fr);
            foreach (var off in extraByOff.Keys.OrderBy(x => x))
            {
                var fr = extraByOff[off];
                plan.Extra.Add(new Block { SrcOff = off, Size = fr.Size, Stored = fr.Stored,
                    Codec = fr.Codec, Sha = fr.Sha });
            }

            // Exact physical layout: 16-byte align before every extent / meta.
            ulong atPhys = newBlobOff;
            foreach (var b in plan.Blocks) { atPhys = Align(atPhys); b.NewOff = atPhys; atPhys += b.Stored; }
            foreach (var b in plan.Extra) { atPhys = Align(atPhys); b.NewOff = atPhys; atPhys += b.Stored; }
            foreach (int pi in titles)
            {
                // 空 meta 的 pkg 必须保持 (metaOff=0, metaSize=0)，否则违反 TOC 约束
                if (pkgs[pi].MetaSize == 0) continue;
                atPhys = Align(atPhys);
                plan.MetaOff[pi] = atPhys;
                atPhys += pkgs[pi].MetaSize;
            }
            plan.NewSize = Align(atPhys);

            // Monotonic dry-run matching SeedSwap OrderedSink (4 MiB chunks, 4096 gap).
            ulong next = DataStart;
            int backwards = 0;
            long maxGap = 0;
            foreach (var b in plan.Blocks)
            {
                for (ulong p = 0; p < b.Size; p += Chunk)
                {
                    ulong d = b.Dst + p;
                    ulong ln = Math.Min(Chunk, b.Size - p);
                    if (d < next) { backwards++; maxGap = Math.Max(maxGap, (long)(next - d)); }
                    else maxGap = Math.Max(maxGap, (long)(d - next));
                    next = Math.Max(next, d + ln);
                }
            }

            var uses = plan.Blocks.GroupBy(b => b.SrcOff)
                .ToDictionary(g => g.Key, g => g.ToList());
            int sharedDiff = uses.Values.Count(v => v.Select(x => x.Dst).Distinct().Count() > 1);
            long expansion = 0;
            foreach (var v in uses.Values)
            {
                int copies = v.Select(x => x.Dst).Distinct().Count();
                if (copies > 1) expansion += (long)(copies - 1) * (long)v[0].Stored;
            }

            // SeedSwap's OrderedSink dry run walks source extents in physical offset
            // order and requires the HOME target offsets to advance monotonically
            // (4 MiB chunks, gap <= 4096).  A bundled add-on title that fails this
            // check falls back to romfs.bin.part on the Switch 2.
            ulong origNext = DataStart;
            int origBackwards = 0;
            long origMaxGap = 0;
            foreach (var b in plan.Blocks.OrderBy(x => x.SrcOff).ThenBy(x => x.Dst))
            {
                for (ulong p = 0; p < b.Size; p += Chunk)
                {
                    ulong dst = b.Dst + p;
                    ulong ln = Math.Min(Chunk, b.Size - p);
                    if (dst < origNext) { origBackwards++; origMaxGap = Math.Max(origMaxGap, (long)(origNext - dst)); }
                    else origMaxGap = Math.Max(origMaxGap, (long)(dst - origNext));
                    origNext = Math.Max(origNext, dst + ln);
                }
            }
            bool origMonotonic = origBackwards == 0 && origMaxGap <= OrderedGap;
            bool needsReorder = titles.Count > 1 && !origMonotonic;
            bool tailToc = info.TocOffset != 0x80UL &&
                           info.TocOffset + info.TocSize == (ulong)ar.Size;
            bool canRelocateToc = tailToc && 0x80UL + info.TocSize <= ar.BlobOffset;
            // 尾部 TOC 但头部空间不足（如 BOTW S2E：toc_size=5,086,111 > blob_off-0x80=4,858,784），
            // 轻量前置会覆盖 payload；重组输出本就把 TOC 放到 0x80 并按 HOME 目标重排所有 extent，
            // 故对这类包放行重组入口，作为「解包 → 压制」之外的标准布局修复路径。
            bool needTocStandardize = info.TocOffset != 0x80UL && !canRelocateToc;

            var est = new HomeOrderEstimate
            {
                SourcePath = ar.Path,
                SourceSize = ar.Size,
                BlobOffset = (long)ar.BlobOffset,
                TocOffset = (long)info.TocOffset,
                TocSize = (long)info.TocSize,
                TailToc = tailToc,
                CanRelocateToc = canRelocateToc,
                HomeTargetLimit = (long)homeLimit,
                ExpansionBytes = expansion,
                EstimatedNewSize = (long)plan.NewSize,
                TitleCount = titles.Count,
                UniqueRomfsExtents = uses.Count,
                HomeBlocks = plan.Blocks.Count,
                SharedDiffExtents = sharedDiff,
                ExtraExtents = plan.Extra.Count,
                Backwards = backwards,
                MaxGap = maxGap,
                Monotonic = backwards == 0 && maxGap <= OrderedGap,
                OriginalMonotonic = origMonotonic,
                OriginalBackwards = origBackwards,
                OriginalMaxGap = origMaxGap,
                NeedsReorder = needsReorder,
                NeedTocStandardize = needTocStandardize,
                TitleSummaries = titleSummaries.ToArray(),
            };
            if (needsReorder) est.AdviceShort = L10n.T("建议进行游戏文件重组");
            else if (needTocStandardize) est.AdviceShort = L10n.T("建议重组以将 TOC 前置到标准位置");
            else if (canRelocateToc) est.AdviceShort = L10n.T("不需要文件重组；建议 TOC 前置修复（见「游戏诊断与修复」页）");
            else est.AdviceShort = L10n.T("不需要文件重组");

            est.Lines.Add(L10n.T("══ 游戏文件重组分析（只读，原件保持不变）══"));
            est.Lines.Add(L10n.T("文件: {0}", (ar.Path)));
            est.Lines.Add(L10n.T("当前大小: {0} B ({1})   TOC 偏移: {2}", L10n.Fmt((est.SourceSize), "N0"), (Gb(est.SourceSize)), L10n.Fmt((est.TocOffset), "N0")));
            est.Lines.Add(L10n.T("HOME 逻辑镜像: {0} B ({1})   title 数: {2}", L10n.Fmt((est.HomeTargetLimit), "N0"), (Gb(est.HomeTargetLimit)), (est.TitleCount)));
            foreach (var s in titleSummaries) est.Lines.Add("  " + s);
            est.Lines.Add(L10n.T("唯一 RomFS 物理 extent: {0} → 展开后 {1} 块（非 RomFS 保留 {2} 块）", L10n.Fmt((est.UniqueRomfsExtents), "N0"), L10n.Fmt((est.HomeBlocks), "N0"), (est.ExtraExtents)));
            est.Lines.Add(L10n.T("跨 title 不同目标偏移共享: {0} 个 extent，展开净增 {1} B ({2})", L10n.Fmt((est.SharedDiffExtents), "N0"), L10n.Fmt((est.ExpansionBytes), "N0"), (Gb(est.ExpansionBytes))));
            est.Lines.Add(L10n.T("源文件结构预检: {0}  backwards={1}  max_gap={2} (上限 {3})", ((origMonotonic ? "PASS" : "FAIL")), (origBackwards), (origMaxGap), (OrderedGap)));
            est.Lines.Add(L10n.T("预计新文件大小: {0} B ({1})   增量 {2} B ({3})", L10n.Fmt((est.EstimatedNewSize), "N0"), (Gb(est.EstimatedNewSize)), L10n.Fmt((est.Delta), "+#,##0;-#,##0;0"), (Gb(Math.Abs(est.Delta)))));
            est.Lines.Add(L10n.T("重组后结构预检: {0}  backwards={1}  max_gap={2}", ((est.Monotonic ? "PASS" : "FAIL")), (est.Backwards), (est.MaxGap)));
            est.Lines.Add("────────────────────────────────────────");
            est.Lines.Add("");
            if (needsReorder)
            {
                est.Lines.Add(L10n.T("【结论】建议进行游戏文件重组"));
                est.Lines.Add(L10n.T("SeedSwap 安装该游戏时，会在 Switch 2 主机上进行文件重组再安装，会占用双倍空间（TF 卡库副本 + HOME 副本）。"));
                est.Lines.Add(L10n.T("建议先在 PC 上重组并另存新文件，再用 SeedSwap 安装，可省下主机上的额外空间与等待时间。"));
                est.Lines.Add(L10n.T("增容估算为纯 TOC 计算（不读 payload），精确到字节；重组输出将全量复验 SHA-256 与 meta TLV，原件始终只读。"));
            }
            else if (needTocStandardize)
            {
                est.Lines.Add(L10n.T("【结论】建议重组以将 TOC 前置到标准位置"));
                est.Lines.Add(L10n.T("TOC 位于非标准位置（toc_off={0}，长度 {1} B，blob_off={2}），头部空间不足以直接轻量前置，", L10n.Fmt((info.TocOffset), "N0"), L10n.Fmt((info.TocSize), "N0"), L10n.Fmt((ar.BlobOffset), "N0")) +
                    L10n.T("SeedSwap 经 MTP 流式安装时先读该 TOC 会使 code/control 数据落在读取位置之前，"));
                est.Lines.Add(L10n.T("可能报 'A code/control range was read before the stream cache was ready'，游戏无法完成安装。"));
                est.Lines.Add(L10n.T("可点本页「重组并复验（另存新文件）」输出标准 0x80 头部 TOC 布局：payload 内容不修改，原件始终只读。"));
            }
            else if (titles.Count <= 1)
            {
                est.Lines.Add(L10n.T("【结论】不需要文件重组"));
                est.Lines.Add(L10n.T("该 NUP 没有随包 DLC，SeedSwap 直接安装本体，不会走回退路线。"));
            }
            else
            {
                est.Lines.Add(L10n.T("【结论】不需要文件重组"));
                est.Lines.Add(L10n.T("该 NUP 的游戏与 DLC 数据已按 HOME 顺序排列，SeedSwap 可直接串流安装，不会走回退路线。"));
            }
            if (canRelocateToc)
            {
                est.Lines.Add("");
                est.Lines.Add(L10n.T("【附加提示】TOC 位于文件尾部（toc_off={0}，长度 {1} B），", L10n.Fmt((info.TocOffset), "N0"), L10n.Fmt((info.TocSize), "N0")) +
                    L10n.T("SeedSwap 经 MTP 流式安装时先读尾部 TOC 会使 code/control 数据落在读取位置之前，") +
                    L10n.T("可能报 'A code/control range was read before the stream cache was ready'。"));
                est.Lines.Add(L10n.T("可到「游戏诊断与修复」页点「TOC 前置修复（另存新文件）」轻量处理：仅把 TOC 搬到 0x80，payload 不修改，原件只读。"));
            }
            est.Lines.Add("────────────────────────────────────────");
            plan.Estimate = est;
            return plan;
        }

        /// <summary>Write a new NUP with RomFS extents ordered monotonically for HOME direct streaming.</summary>
        public static HomeOrderEstimate Reorder(string srcPath, string dstPath,
            IProgress<string> progress = null, IProgress<int> pct = null, CancellationToken ct = default)
        {
            void Report(int p, string msg) { pct?.Report(p); progress?.Report(msg); }
            srcPath = Path.GetFullPath(srcPath);
            dstPath = Path.GetFullPath(dstPath);
            if (string.Equals(srcPath, dstPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L10n.T("重排必须输出为新文件，不能覆盖原件"));
            if (File.Exists(dstPath))
                throw new IOException(L10n.T("输出文件已存在，拒绝覆盖：") + dstPath);

            using var ar = NupArchive.Open(srcPath, ct);
            var plan = BuildPlan(ar, progress, ct);
            var est = plan.Estimate;
            if (!est.Monotonic) throw new InvalidDataException(L10n.T("单调预检未通过，拒绝写出"));
            long free = new DriveInfo(Path.GetPathRoot(dstPath)).AvailableFreeSpace;
            if (free < est.EstimatedNewSize)
                throw new IOException(L10n.T("目标盘剩余空间不足：需要 {0}，可用 {1}", (Gb(est.EstimatedNewSize)), (Gb(free))));

            Directory.CreateDirectory(Path.GetDirectoryName(dstPath));
            string partial = dstPath + ".partial";
            byte[] buf = new byte[IoBuf];
            var info = NupCore.Inspect(srcPath);
            byte[] toc = (byte[])info.Toc.Clone();
            byte[] sb = (byte[])info.Sb.Clone();

            // Patch TOC file-record offsets and pkg meta offsets.
            var offMap = new Dictionary<(int, ulong, ulong), ulong>();
            var srcOffMap = new Dictionary<ulong, ulong>();
            foreach (var b in plan.Blocks)
            {
                offMap.TryAdd((b.Title, b.SrcOff, b.Size), b.NewOff);
                srcOffMap.TryAdd(b.SrcOff, b.NewOff);
            }
            foreach (var b in plan.Extra) srcOffMap.TryAdd(b.SrcOff, b.NewOff);

            uint dirCount = (uint)BitConverter.ToUInt64(toc, 8);
            int fileAt = 0x30 + (int)info.PkgCount * 0x40 + (int)dirCount * 0x18;
            var updated = new HashSet<int>();
            foreach (int pi in plan.Titles)
            {
                foreach (var kv in ar.Packages[pi].Files)
                {
                    if (!kv.Key.StartsWith("romfs/", StringComparison.Ordinal)) continue;
                    int fi = kv.Value;
                    var fr = ar.Files[fi];
                    if (fr.Size == 0) continue;
                    if (!offMap.TryGetValue((pi, fr.Offset, fr.Size), out ulong noff))
                        throw new InvalidDataException(L10n.T("未映射 RomFS 记录 {0} (off={1} size={2})", (fi), (fr.Offset), (fr.Size)));
                    NupCore.PutU64(toc, fileAt + fi * 0x50 + 0x10, noff);
                    updated.Add(fi);
                }
            }
            for (int fi = 0; fi < ar.Files.Count; fi++)
            {
                if (updated.Contains(fi)) continue;
                var fr = ar.Files[fi];
                if (fr.Size == 0) continue;
                if (!srcOffMap.TryGetValue(fr.Offset, out ulong noff))
                    throw new InvalidDataException(L10n.T("未映射非 RomFS 记录 {0} (off={1})", (fi), (fr.Offset)));
                NupCore.PutU64(toc, fileAt + fi * 0x50 + 0x10, noff);
            }
            foreach (int pi in plan.Titles)
                if (plan.MetaOff.TryGetValue(pi, out ulong metaOff))
                    NupCore.PutU64(toc, (int)info.Pkgs[pi].Rec + 0x20, metaOff);

            NupCore.PutU64(sb, 0x08, plan.NewTocOff);
            NupCore.PutU64(sb, 0x38, plan.NewBlobOff);
            NupCore.PutU64(sb, 0x40, plan.NewSize);
            NupCore.Sha256(toc).CopyTo(sb, 0x18);
            NupCore.ComputeUuid(info.Pkgs).CopyTo(sb, 0x50);

            try
            {
                using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess))
                using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, IoBuf, FileOptions.SequentialScan))
                {
                    Report(1, L10n.T("写入 superblock / TOC…"));
                    dst.Write(sb);
                    dst.Write(toc);
                    if (dst.Position < (long)plan.NewTocOff + (long)info.TocSize)
                        throw new InvalidDataException(L10n.T("TOC 与 blob 区重叠"));
                    if (dst.Position < (long)plan.NewBlobOff)
                        ZeroFill(dst, (long)plan.NewBlobOff - dst.Position);

                    ulong totalStored = 0;
                    foreach (var b in plan.Blocks) totalStored += b.Stored;
                    foreach (var b in plan.Extra) totalStored += b.Stored;
                    long done = 0;
                    foreach (var list in new[] { plan.Blocks, plan.Extra })
                    {
                        foreach (var b in list)
                        {
                            Check(ct);
                            if (dst.Position < (long)b.NewOff)
                                ZeroFill(dst, (long)b.NewOff - dst.Position);
                            if (dst.Position != (long)b.NewOff)
                                throw new InvalidDataException(L10n.T("物理块布局错位 @ {0}", (b.NewOff)));
                            CopyExact(src, dst, b.SrcOff, b.Stored, buf);
                            done += (long)b.Stored;
                            int p = 2 + (int)(88.0 * done / Math.Max(1, totalStored));
                            pct?.Report(p);
                        }
                    }
                    foreach (int pi in plan.Titles)
                    {
                        if (!plan.MetaOff.TryGetValue(pi, out ulong metaOff)) continue;
                        Check(ct);
                        if (dst.Position < (long)metaOff)
                            ZeroFill(dst, (long)metaOff - dst.Position);
                        if (dst.Position != (long)metaOff)
                            throw new InvalidDataException(L10n.T("meta 布局错位 @ {0}", (metaOff)));
                        CopyExact(src, dst, info.Pkgs[pi].MetaOffset, (ulong)info.Pkgs[pi].MetaSize, buf);
                    }
                    if (dst.Position < (long)plan.NewSize) ZeroFill(dst, (long)plan.NewSize - dst.Position);
                    dst.Flush(true);
                }

                Report(90, L10n.T("重新打开并全量复验（结构 / 块 SHA-256 / TLV）…"));
                Verify(partial, srcPath, plan, buf, progress, ct);
                File.Move(partial, dstPath, true);
                Report(100, L10n.T("完成：") + dstPath);
                return est;
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
                throw;
            }
        }

        private static void ZeroFill(FileStream dst, long count)
        {
            byte[] z = new byte[1 << 16];
            while (count > 0)
            {
                int n = (int)Math.Min(count, z.Length);
                dst.Write(z, 0, n);
                count -= n;
            }
        }

        private static void CopyExact(FileStream src, FileStream dst, ulong off, ulong len, byte[] buf)
        {
            src.Position = (long)off;
            ulong rem = len;
            while (rem > 0)
            {
                int n = (int)Math.Min((ulong)buf.Length, rem);
                src.ReadExactly(buf, 0, n);
                dst.Write(buf, 0, n);
                rem -= (ulong)n;
            }
        }

        private static byte[] RawSha(FileStream fs, ulong off, ulong len, byte[] buf)
        {
            fs.Position = (long)off;
            ulong rem = len;
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (rem > 0)
            {
                int n = (int)Math.Min((ulong)buf.Length, rem);
                fs.ReadExactly(buf, 0, n);
                h.AppendData(buf, 0, n);
                rem -= (ulong)n;
            }
            return h.GetHashAndReset();
        }

        private static void Verify(string partial, string srcPath, Plan plan, byte[] buf,
            IProgress<string> progress, CancellationToken ct)
        {
            using var chk = NupArchive.Open(partial, ct);
            using var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess);
            using var dst = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess);
            if (chk.Files.Count != plan.Archive.Files.Count)
                throw new InvalidDataException(L10n.T("复验失败：file record 数量变化"));
            for (int i = 0; i < chk.Files.Count; i++)
                if (!chk.Files[i].Sha.AsSpan().SequenceEqual(plan.Archive.Files[i].Sha))
                    throw new InvalidDataException(L10n.T("复验失败：file record {0} 的 SHA 变化", (i)));
            var groups = plan.Blocks.Concat(plan.Extra).ToList();
            for (int i = 0; i < groups.Count; i++)
            {
                Check(ct);
                var b = groups[i];
                byte[] a = RawSha(src, b.SrcOff, b.Stored, buf);
                byte[] c = RawSha(dst, b.NewOff, b.Stored, buf);
                if (!a.AsSpan().SequenceEqual(c))
                    throw new InvalidDataException(L10n.T("复验失败：物理块 {0} 内容不一致", (i)));
            }
            foreach (int pi in plan.Titles)
            {
                var p = chk.Packages[pi];
                var orig = plan.Archive.Packages[pi];
                if (p.Tlvs.Count != orig.Tlvs.Count ||
                    !p.Tlvs.Zip(orig.Tlvs, (x, y) => x.Type == y.Type && x.Payload.AsSpan().SequenceEqual(y.Payload)).All(eq => eq))
                    throw new InvalidDataException(L10n.T("复验失败：pkg{0} 的 meta TLV 变化", (pi)));
            }
            progress?.Report(L10n.T("复验通过：结构 / UUID / 全部 file record SHA / 物理块 SHA / meta TLV 均一致"));
        }
    }
}
