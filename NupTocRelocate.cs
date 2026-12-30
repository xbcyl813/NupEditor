// Lightweight tail-TOC relocation for NUP v1 containers.
//
// Some dumps (e.g. BotW S2E, Street Fighter 6 after appending DLC) keep a valid
// TOC at the very end of the file while the standard 0x80 slot still holds an
// obsolete header or leftover bytes.  SeedSwap's MTP stream reader moves its
// read cursor to toc_off when loading the TOC; code/control spans before that
// cursor can no longer be registered in the stream cache and installation fails
// with "A code/control range was read before the stream cache was ready".
//
// When 0x80 + toc_size <= blob_off, the TOC can be moved to 0x80 without
// touching a single payload byte.  Only sb.toc_off and sb.file_size change.
// The source file is never modified: output is written to <dst>.partial and
// committed only after full structural + SHA-256 verification.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace NupEditor
{
    public sealed class TocRelocatePlan
    {
        public string SourcePath;
        public long SourceSize;
        public long TocOffset;
        public long TocSize;
        public long BlobOffset;
        public long NewSize;
        public bool Needed;      // TOC is not at the standard 0x80 offset
        public bool TailToc;     // TOC is the trailing block of the source file
        public bool CanRelocate; // 0x80 + toc_size <= blob_off
        public string Reason;    // why lightweight relocation is unavailable
        public List<string> Lines = new List<string>();
        public string Summary => string.Join("\r\n", Lines);
    }

    public static class NupTocRelocate
    {
        private const ulong StandardTocOffset = 0x80;
        private const int IoBuf = 16 << 20;
        private const long Chunk = 4L << 20; // SeedSwap OrderedSink granularity

        private static string Gb(long v) => (v / 1e9).ToString("F2", CultureInfo.InvariantCulture) + " GB";

        private static void Check(CancellationToken ct) => ct.ThrowIfCancellationRequested();

        /// <summary>Read-only inspection of TOC placement. Reads superblock + TOC only.</summary>
        public static TocRelocatePlan Inspect(string srcPath)
        {
            srcPath = Path.GetFullPath(srcPath);
            var info = NupCore.Inspect(srcPath);
            if (!info.SizeOk)
                throw new InvalidDataException(L10n.T("sb.file_size 与文件实际大小不符，请先修复容器"));
            if (!info.TocShaOk)
                throw new InvalidDataException(L10n.T("TOC SHA-256 不匹配，请先修复容器"));

            ulong blobOff = BitConverter.ToUInt64(info.Sb, 0x38);
            if (blobOff < StandardTocOffset || blobOff > (ulong)info.Size)
                throw new InvalidDataException(L10n.T("NUP blob 偏移无效"));

            var p = new TocRelocatePlan
            {
                SourcePath = srcPath,
                SourceSize = info.Size,
                TocOffset = (long)info.TocOffset,
                TocSize = (long)info.TocSize,
                BlobOffset = (long)blobOff,
                Needed = info.TocOffset != StandardTocOffset,
                TailToc = info.TocOffset > StandardTocOffset &&
                          info.TocOffset + info.TocSize == (ulong)info.Size,
            };
            p.NewSize = p.TailToc ? (long)info.TocOffset : info.Size;
            p.CanRelocate = p.Needed && p.TailToc &&
                            StandardTocOffset + info.TocSize <= blobOff;
            if (!p.Needed)
                p.Reason = L10n.T("TOC 已在标准 0x80 位置，无需前置修复");
            else if (!p.TailToc)
                p.Reason = L10n.T("TOC 不在文件尾部，不能按轻量方式移除尾部旧 TOC；请使用「解包 → 压制」重建标准布局");
            else if (StandardTocOffset + info.TocSize > blobOff)
                p.Reason = L10n.T("头部 0x80..blob_off 空间不足，无法容纳 TOC；请使用「解包 → 压制」重建标准布局");

            p.Lines.Add(L10n.T("══ TOC 前置修复分析（只读，原件保持不变）══"));
            p.Lines.Add(L10n.T("文件: {0}", (srcPath)));
            p.Lines.Add(L10n.T("当前大小: {0} B ({1})", L10n.Fmt((p.SourceSize), "N0"), (Gb(p.SourceSize))));
            p.Lines.Add(L10n.T("TOC 偏移: {0}  长度: {1} B   blob 偏移: {2}", L10n.Fmt((p.TocOffset), "N0"), L10n.Fmt((p.TocSize), "N0"), L10n.Fmt((p.BlobOffset), "N0")));
            if (!p.Needed)
            {
                p.Lines.Add(L10n.T("【结论】TOC 已在 0x80，无需修复"));
                return p;
            }
            p.Lines.Add(p.TailToc
                ? L10n.T("TOC 位于文件尾部：SeedSwap 流式安装时读 TOC 会把读取位置推到文件末尾，导致 code/control 数据无法注册 stream cache。")
                : L10n.T("TOC 不在标准 0x80 位置，可能无法通过 MTP 流式安装。"));
            p.Lines.Add("────────────────────────────────────────");
            if (!p.CanRelocate)
            {
                p.Lines.Add(L10n.T("【结论】不支持轻量 TOC 前置修复"));
                p.Lines.Add(p.Reason);
            }
            else
            {
                p.Lines.Add(L10n.T("【结论】建议进行 TOC 前置修复"));
                p.Lines.Add(L10n.T("仅把 {0} B 的 TOC 搬到 0x80，同步更新 sb.toc_off=128 与 sb.file_size={1}；", L10n.Fmt((p.TocSize), "N0"), L10n.Fmt((p.NewSize), "N0")));
                p.Lines.Add(L10n.T("其余 {0} B ({1}) payload 逐字节原样拷贝，不解压、不重排。", L10n.Fmt((p.NewSize - p.BlobOffset), "N0"), (Gb(p.NewSize - p.BlobOffset))));
                p.Lines.Add(L10n.T("输出大小: {0} B ({1})，减少 {2} B（去掉末尾旧 TOC）。", L10n.Fmt((p.NewSize), "N0"), (Gb(p.NewSize)), L10n.Fmt((p.TocSize), "N0")));
                p.Lines.Add(L10n.T("完成后全量复验 TOC SHA-256、UUID、结构、file record SHA 与 payload SHA-256；原件始终只读。"));
            }
            p.Lines.Add("────────────────────────────────────────");
            return p;
        }

        /// <summary>Write a new NUP with the tail TOC moved to 0x80. Payload is copied byte-for-byte.</summary>
        public static TocRelocatePlan Relocate(string srcPath, string dstPath,
            IProgress<string> progress = null, IProgress<int> pct = null, CancellationToken ct = default)
        {
            void Report(int percent, string msg) { pct?.Report(percent); progress?.Report(msg); }
            srcPath = Path.GetFullPath(srcPath);
            dstPath = Path.GetFullPath(dstPath);
            if (string.Equals(srcPath, dstPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L10n.T("TOC 前置修复必须输出为新文件，不能覆盖原件"));
            if (File.Exists(dstPath))
                throw new IOException(L10n.T("输出文件已存在，拒绝覆盖：") + dstPath);

            var plan = Inspect(srcPath);
            if (!plan.CanRelocate)
                throw new InvalidDataException(plan.Reason ?? L10n.T("该布局不支持轻量 TOC 前置修复"));

            long free = new DriveInfo(Path.GetPathRoot(dstPath)).AvailableFreeSpace;
            if (free < plan.NewSize)
                throw new IOException(L10n.T("目标盘剩余空间不足：需要 {0}，可用 {1}", (Gb(plan.NewSize)), (Gb(free))));

            var info = NupCore.Inspect(srcPath);
            byte[] nsb = (byte[])info.Sb.Clone();
            byte[] toc = info.Toc;
            NupCore.PutU64(nsb, 0x08, StandardTocOffset);
            NupCore.PutU64(nsb, 0x40, (ulong)plan.NewSize);
            // sb.toc_sha (0x18), sb.blob_off (0x38) and sb.uuid (0x50) remain unchanged.

            long gapStart = (long)StandardTocOffset + plan.TocSize;
            long gapLen = plan.BlobOffset - gapStart;
            long payloadLen = plan.TocOffset - plan.BlobOffset;
            long totalCopy = gapLen + payloadLen;

            Directory.CreateDirectory(Path.GetDirectoryName(dstPath));
            string partial = dstPath + ".partial";
            byte[] buf = new byte[IoBuf];
            try
            {
                using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess))
                using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, IoBuf, FileOptions.SequentialScan))
                {
                    Report(0, L10n.T("写入 superblock / TOC…"));
                    dst.Write(nsb);
                    dst.Write(toc);
                    if (dst.Position != gapStart)
                        throw new InvalidDataException(L10n.T("TOC 与 blob 区重叠或间隙计算错误"));

                    long done = 0;
                    if (gapLen > 0)
                    {
                        Report(2, L10n.T("保留头部间隙原始字节…"));
                        CopyRange(src, dst, gapStart, gapLen, buf, ct);
                        done += gapLen;
                    }
                    Report(3, L10n.T("逐字节拷贝 payload（不解压、不重排）…"));
                    CopyRange(src, dst, plan.BlobOffset, payloadLen, buf, ct, pct, done, totalCopy);
                    if (dst.Position != plan.NewSize)
                        throw new InvalidDataException(L10n.T("输出大小不符：{0} != {1}", L10n.Fmt((dst.Position), "N0"), L10n.Fmt((plan.NewSize), "N0")));
                    dst.Flush(true);
                }

                Report(92, L10n.T("重新打开并全量复验（结构 / TOC SHA / UUID / payload SHA）…"));
                Verify(partial, srcPath, plan, toc, buf, progress, ct);
                File.Move(partial, dstPath, false);
                Report(100, L10n.T("完成：") + dstPath);
                return plan;
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
                throw;
            }
        }

        private static void CopyRange(FileStream src, FileStream dst, long off, long len, byte[] buf,
            CancellationToken ct, IProgress<int> pct = null, long doneBefore = 0, long total = 0)
        {
            src.Position = off;
            long rem = len;
            long done = 0;
            while (rem > 0)
            {
                Check(ct);
                int n = (int)Math.Min(buf.Length, rem);
                src.ReadExactly(buf, 0, n);
                dst.Write(buf, 0, n);
                rem -= n;
                done += n;
                if (pct != null && total > 0)
                {
                    double ratio = (double)(doneBefore + done) / total;
                    pct.Report(3 + (int)(87.0 * ratio));
                }
            }
        }

        private static byte[] ShaRange(FileStream fs, long off, long len, byte[] buf, CancellationToken ct)
        {
            fs.Position = off;
            long rem = len;
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while (rem > 0)
            {
                Check(ct);
                int n = (int)Math.Min(buf.Length, rem);
                fs.ReadExactly(buf, 0, n);
                h.AppendData(buf, 0, n);
                rem -= n;
            }
            return h.GetHashAndReset();
        }

        private static void Verify(string partial, string srcPath, TocRelocatePlan plan,
            byte[] origToc, byte[] buf, IProgress<string> progress, CancellationToken ct)
        {
            var chk = NupCore.Inspect(partial);
            if (!chk.SizeOk || chk.FileSize != (ulong)plan.NewSize)
                throw new InvalidDataException(L10n.T("复验失败：输出 sb.file_size 不符"));
            if (chk.TocOffset != StandardTocOffset || !chk.TocShaOk)
                throw new InvalidDataException(L10n.T("复验失败：TOC 未正确前置或摘要不符"));
            if (!chk.Toc.AsSpan().SequenceEqual(origToc))
                throw new InvalidDataException(L10n.T("复验失败：TOC 内容变化"));
            if (!chk.Uuid.AsSpan().SequenceEqual(NupCore.Inspect(srcPath).Uuid))
                throw new InvalidDataException(L10n.T("复验失败：UUID 变化"));
            if (BitConverter.ToUInt64(chk.Sb, 0x38) != (ulong)plan.BlobOffset)
                throw new InvalidDataException(L10n.T("复验失败：blob_off 变化"));

            int fileCount;
            using (var arc = NupArchive.Open(partial, ct))
            using (var ars = NupArchive.Open(srcPath, ct))
            {
                fileCount = arc.Files.Count;
                if (arc.Packages.Count != ars.Packages.Count || fileCount != ars.Files.Count)
                    throw new InvalidDataException(L10n.T("复验失败：pkg 或 file record 数量变化"));
                for (int i = 0; i < fileCount; i++)
                {
                    Check(ct);
                    if (!arc.Files[i].Sha.AsSpan().SequenceEqual(ars.Files[i].Sha))
                        throw new InvalidDataException(L10n.T("复验失败：file record {0} 的 SHA 变化", (i)));
                }
            }

            // All bytes from 0x80+toc_size through toc_off (gap + entire payload) must be identical.
            long start = (long)StandardTocOffset + plan.TocSize;
            long len = plan.TocOffset - start;
            using var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess);
            using var dst = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, IoBuf, FileOptions.RandomAccess);
            byte[] a = ShaRange(src, start, len, buf, ct);
            byte[] b = ShaRange(dst, start, len, buf, ct);
            if (!a.AsSpan().SequenceEqual(b))
                throw new InvalidDataException(L10n.T("复验失败：payload 全量 SHA-256 不一致"));
            progress?.Report(L10n.T("复验通过：TOC @0x80 / TOC SHA-256 / UUID / {0} 条 file record SHA / ", L10n.Fmt((fileCount), "N0")) +
                L10n.T("{0} B 全量 payload SHA-256 ({1}) 均一致", L10n.Fmt((len), "N0"), (Convert.ToHexString(b).ToLowerInvariant())));
        }
    }
}
