// Surgical repair engine for NUP v1 containers.
// Every repair is planned read-only (dry-run), applied to a <dst>.partial copy,
// verified against the source byte-for-byte outside the patched extents, and
// committed atomically as a NEW file. The source .nup is never modified.
//
// Criteria and pitfalls ported from switch-nup-repair SKILL.md §2 A/C/D, §5, §6, §7 #27,
// scripts/nup_replace_file.py, nup_patch_shared_record.py, nup_pkg_meta.py, nacp_tool.py.
// For zstd records we never leave trailing slack inside the old extent: raw zeros break
// SeedSwap's ZSTD_decompressDCtx (srcSize_wrong) and skippable frames break ZstdSharp's
// DecompressionStream, so a non-exact-fit recompression is appended as a clean single frame.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ZstdSharp;

namespace NupEditor
{
    public enum SurgicalKind { ReplaceFile, FixVersionZero, FixStartupUser, AddChineseLangBits, FixNacp }

    public sealed class SurgicalPlan
    {
        public SurgicalKind Kind;
        public string SourcePath, OutputPath, Title;
        public bool CanExecute;
        public string Reason;
        public List<string> DryRunLines = new List<string>();
        public string Summary => string.Join("\r\n", DryRunLines);

        internal NupInfo Info;
        internal byte[] Toc;
        internal byte[] Sb;
        internal byte[] NewUuid;
        internal long NewFileSize;
        internal List<FilePatch> Patches = new List<FilePatch>();
        internal List<MetaWrite> MetaWrites = new List<MetaWrite>();
        internal HashSet<int> AllPatchedIndices = new HashSet<int>();
    }

    public sealed class FilePatch
    {
        public int Index;
        public string Path;
        public byte Codec;
        public ulong OldOffset, OldStored, OldSize;
        public ulong NewOffset, NewStored, NewSize;
        public byte[] NewSha;
        public List<int> Group = new List<int>();
        public bool InPlace => NewOffset == OldOffset;
        // Exactly one of these is set for execution.
        internal byte[] StoredBytes;      // encoded stream (+ codec=1 skippable padding), or raw payload for codec=0
        internal Func<Stream> StreamSource; // streaming codec=0 payload (large files, no full buffering)
        internal bool StoreAsRawPayload;  // true when StoredBytes is a decoded codec=0 payload
    }

    internal sealed class MetaWrite
    {
        public ulong Offset;
        public byte[] Data;
        public string Note;
    }

    public sealed class SurgicalResult
    {
        public string OutputPath;
        public List<string> Lines = new List<string>();
        public string Summary => string.Join("\r\n", Lines);
    }

    public static class NupSurgicalFix
    {
        private const int CopyBuf = 1 << 20;
        private const int HashBuf = 8 << 20;
        private const long MaxCompressedPatch = 256L << 20; // codec 1/2 in-memory encode cap
        private const ulong Align16Mask = 15UL;

        // ---------- helpers ----------

        private static void Check(CancellationToken ct) => ct.ThrowIfCancellationRequested();

        private static string Hex(byte[] b) => b == null ? "" : BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

        private static ulong Align16(ulong v) => (v + Align16Mask) & ~Align16Mask;

        private static byte[] Sha256(Stream src, CancellationToken ct = default)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buf = new byte[HashBuf];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                Check(ct);
                sha.AppendData(buf, 0, n);
            }
            return sha.GetHashAndReset();
        }

        private static byte[] Sha256(byte[] data) => SHA256.HashData(data);

        private static int FileRecOffset(NupInfo info, int fileIndex)
        {
            int dirCount = (int)NupCore.U32(info.Toc, 8);
            return 0x30 + (int)info.PkgCount * 0x40 + dirCount * 0x18 + fileIndex * 0x50;
        }

        private static void PutFileRecord(byte[] toc, int rec, ulong size, ulong offset, ulong stored, byte[] sha)
        {
            NupCore.PutU64(toc, rec + 0x08, size);
            NupCore.PutU64(toc, rec + 0x10, offset);
            NupCore.PutU64(toc, rec + 0x18, stored);
            sha.CopyTo(toc, rec + 0x20);
        }

        private static byte[] CompressZstd(byte[] payload)
        {
            using var ms = new MemoryStream();
            using (var cs = new CompressionStream(ms, 3, leaveOpen: true))
                cs.Write(payload, 0, payload.Length);
            return ms.ToArray();
        }

        private static string Gb(long v) => (v / 1e9).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " GB";

        private static bool SameFile(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        private static void RequireSrc(string src, out NupInfo info)
        {
            info = NupCore.Inspect(src);
            if (!info.SizeOk) throw new InvalidDataException(L10n.T("sb.file_size 与真实文件大小不符，请先修复原包"));
            if (!info.TocShaOk) throw new InvalidDataException(L10n.T("TOC SHA-256 不匹配，请先修复原包"));
        }

        private static void FinalizeToc(SurgicalPlan plan, bool recomputeUuid)
        {
            Sha256(plan.Toc).CopyTo(plan.Sb, 0x18);
            if (recomputeUuid)
            {
                var pkgs = new List<PkgRecord>();
                for (int i = 0; i < plan.Info.PkgCount; i++)
                {
                    int r = 0x30 + i * 0x40;
                    pkgs.Add(new PkgRecord
                    {
                        TitleId = NupCore.U64(plan.Toc, r),
                        Version = NupCore.U32(plan.Toc, r + 0x14),
                        Kind = plan.Toc[r + 0x18],
                    });
                }
                plan.NewUuid = NupCore.ComputeUuid(pkgs);
                plan.NewUuid.CopyTo(plan.Sb, 0x50);
            }
            else plan.NewUuid = plan.Info.Uuid.ToArray();
            if (plan.NewFileSize != plan.Info.Size) NupCore.PutU64(plan.Sb, 0x40, (ulong)plan.NewFileSize);
        }

        private static void Fail(SurgicalPlan p, string reason)
        {
            p.CanExecute = false;
            p.Reason = reason;
            p.DryRunLines.Add(L10n.T("【结论】不可执行：") + reason);
        }

        // ---------- DonorSource ----------

        private sealed class DonorSource : IDisposable
        {
            public long Size;
            public byte[] Sha;
            public byte Codec = 0;
            public ulong StoredLen;
            public bool FromNup;
            private NupArchive _ar;
            private int _fi;
            private string _file;

            public static DonorSource Open(string path, string hintPath)
            {
                path = Path.GetFullPath(path);
                if (!File.Exists(path)) throw new FileNotFoundException(L10n.T("找不到来源文件"), path);
                var d = new DonorSource();
                if (path.EndsWith(".nup", StringComparison.OrdinalIgnoreCase))
                {
                    d.FromNup = true;
                    d._ar = NupArchive.Open(path);
                    d._fi = ResolveIndex(d._ar, hintPath, L10n.T("来源包"));
                    var f = d._ar.Files[d._fi];
                    d.Size = (long)f.Size;
                    d.Codec = f.Codec;
                    d.StoredLen = f.Stored;
                    using var s = d._ar.OpenFile(d._fi);
                    d.Sha = Sha256(s);
                }
                else
                {
                    d._file = path;
                    d.Size = new FileInfo(path).Length;
                    using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBuf);
                    d.Sha = Sha256(s);
                }
                return d;
            }

            public Stream OpenDecoded()
            {
                if (FromNup) return _ar.OpenFile(_fi);
                return new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBuf);
            }

            // Returns a factory whose streams own their own resources, so the plan
            // stays valid after the read-only planning DonorSource is disposed.
            public Func<Stream> MakeStreamFactory()
            {
                if (!FromNup)
                {
                    string file = _file;
                    return () => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBuf);
                }
                string nupPath = _ar.Path;
                int fi = _fi;
                return () =>
                {
                    var ar = NupArchive.Open(nupPath);
                    try { return new OwnerStream(ar.OpenFile(fi), ar); }
                    catch { ar.Dispose(); throw; }
                };
            }

            private sealed class OwnerStream : Stream
            {
                private readonly Stream _inner;
                private readonly IDisposable _owner;
                public OwnerStream(Stream inner, IDisposable owner) { _inner = inner; _owner = owner; }
                public override bool CanRead => _inner.CanRead;
                public override bool CanSeek => false;
                public override bool CanWrite => false;
                public override long Length => _inner.Length;
                public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
                public override void Flush() { }
                public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
                public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
                public override void SetLength(long value) => throw new NotSupportedException();
                public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
                protected override void Dispose(bool disposing)
                {
                    if (disposing) { try { _inner.Dispose(); } finally { _owner.Dispose(); } }
                    base.Dispose(disposing);
                }
            }

            public byte[] ReadStored()
            {
                if (!FromNup || StoredLen > MaxCompressedPatch)
                    throw new InvalidDataException(L10n.T("无法读取来源文件的原始数据"));
                byte[] buf = new byte[(int)StoredLen];
                using var fs = new FileStream(_ar.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBuf);
                fs.Position = (long)_ar.Files[_fi].Offset;
                fs.ReadExactly(buf);
                return buf;
            }

            public void Dispose() => _ar?.Dispose();
        }

        private static int ResolveIndex(NupArchive ar, string target, string scope)
        {
            if (string.IsNullOrWhiteSpace(target))
                throw new InvalidDataException(L10n.T("未指定{0}目标文件", (scope)));
            string t = target.Trim();
            // 下拉框条目形如 "#11 re_chunk_000.pak.patch_001.pak"：取 # 后的数字索引，
            // 忽略其后的路径说明，避免整串被当作文件名查找而误报「找不到文件」。
            if (t.StartsWith("#", StringComparison.Ordinal))
            {
                string digits = t.Substring(1);
                int sep = digits.IndexOfAny(new[] { ' ', '\t' });
                if (sep >= 0) digits = digits.Substring(0, sep);
                if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                {
                    if (idx < 0 || idx >= ar.Files.Count)
                        throw new InvalidDataException(L10n.T("文件索引 #{0} 越界（共 {1} 条）", (idx), (ar.Files.Count)));
                    return idx;
                }
            }
            var names = new Dictionary<int, string>();
            foreach (var pkg in ar.Packages)
                foreach (var kv in pkg.Files)
                    names[kv.Value] = kv.Key;
            var exact = names.Where(kv => string.Equals(kv.Value, t, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1) return exact[0].Key;
            if (exact.Count > 1)
            {
                int[] all = exact.Select(kv => kv.Key).Distinct().OrderBy(x => x).ToArray();
                if (all.Length == 1) return all[0];
                throw new InvalidDataException(L10n.T("{0}中路径 {1} 对应多条文件记录：{2}；请改用 #索引 指定", (scope), (t), (string.Join(", ", all.Select(x => "#" + x)))));
            }
            string needle = t.Replace('\\', '/').TrimStart('/');
            var suffix = names.Where(kv => kv.Value.EndsWith("/" + needle, StringComparison.OrdinalIgnoreCase) ||
                                           kv.Value.Equals(needle, StringComparison.OrdinalIgnoreCase)).ToList();
            if (suffix.Count == 1) return suffix[0].Key;
            if (suffix.Count > 1)
            {
                int[] all = suffix.Select(kv => kv.Key).Distinct().OrderBy(x => x).ToArray();
                if (all.Length == 1) return all[0];
                throw new InvalidDataException(L10n.T("{0}中 {1} 命中多个文件：{2}；请写完整路径或 #索引", (scope), (t), (string.Join(", ", suffix.Take(6).Select(kv => "#" + kv.Key + " " + kv.Value)))));
            }
            throw new FileNotFoundException(L10n.T("{0}中找不到文件 {1}", (scope), (t)), t);
        }

        // ---------- A1: file-level replacement ----------

        public static SurgicalPlan PlanReplaceFile(string src, string target, string donorPath, string dst)
        {
            src = Path.GetFullPath(src);
            donorPath = Path.GetFullPath(donorPath);
            dst = Path.GetFullPath(dst);
            if (SameFile(src, dst)) throw new InvalidDataException(L10n.T("修复必须输出为新文件，不能覆盖原件"));
            if (SameFile(src, donorPath))
                throw new InvalidDataException(L10n.T("来源文件不能与目标文件相同：请选择同游戏其它版本的 .nup 或本地完好单文件"));
            RequireSrc(src, out var info);
            var p = new SurgicalPlan
            {
                Kind = SurgicalKind.ReplaceFile,
                SourcePath = src,
                OutputPath = dst,
                Title = L10n.T("文件替换"),
                Info = info,
                Toc = (byte[])info.Toc.Clone(),
                Sb = (byte[])info.Sb.Clone(),
                NewFileSize = info.Size,
            };
            p.DryRunLines.Add(L10n.T("══ 文件替换计划（只读，原件保持不变）══"));
            p.DryRunLines.Add(L10n.T("源包: {0}", (src)));
            p.DryRunLines.Add(L10n.T("输出: {0}", (dst)));
            if (info.TocOffset != 0x80)
            {
                Fail(p, L10n.T("TOC 不在标准 0x80 位置；请先在「游戏诊断与修复」页做「TOC 前置修复」，再执行文件替换"));
                return p;
            }
            using (var ar = NupArchive.Open(src))
            {
                int fi = ResolveIndex(ar, target, L10n.T("源包"));
                var f = ar.Files[fi];
                var paths = new List<string>();
                foreach (var pkg in ar.Packages)
                    foreach (var kv in pkg.Files)
                        if (kv.Value == fi) paths.Add(kv.Key);
                string path = paths.Count > 0 ? paths[0] : f.Name;
                var group = ar.Files.Where(x => x.Offset == f.Offset && x.Stored == f.Stored)
                                    .Select(x => x.Index).OrderBy(x => x).ToList();
                if (group.Any(g => ar.Files[g].Size != f.Size || ar.Files[g].Codec != f.Codec ||
                                  !(ar.Files[g].Sha?.SequenceEqual(f.Sha) ?? false)))
                {
                    Fail(p, L10n.T("物理 extent {0} 上的多条记录属性不一致，拒绝猜测", (f.Offset)));
                    return p;
                }
                p.DryRunLines.Add(L10n.T("目标: #{0} {1}（被 {2} 个 pkg 引用；共享物理记录组：{3}）", (fi), (path), (paths.Count), (string.Join(", ", group.Select(x => "#" + x)))));
                p.DryRunLines.Add(L10n.T("原记录: size={0} stored={1} codec={2} offset={3} sha={4}", L10n.Fmt((f.Size), "N0"), L10n.Fmt((f.Stored), "N0"), (f.Codec), L10n.Fmt((f.Offset), "N0"), (Hex(f.Sha))));

                using var donor = DonorSource.Open(donorPath, path);
                p.DryRunLines.Add(L10n.T("来源文件: {0}", (donorPath)) + $"  size={donor.Size:N0} sha={Hex(donor.Sha)}" +
                                  (donor.FromNup ? L10n.T(" (nup 内 codec={0})", (donor.Codec)) : L10n.T(" (本地文件)")));

                var patch = new FilePatch
                {
                    Index = fi,
                    Path = path,
                    Codec = f.Codec,
                    OldOffset = f.Offset,
                    OldStored = f.Stored,
                    OldSize = f.Size,
                    NewOffset = f.Offset,
                    NewStored = f.Stored,
                    NewSize = f.Size,
                    NewSha = donor.Sha,
                    Group = group,
                };

                ulong appendAt = Align16((ulong)info.Size);
                if (f.Codec == 0)
                {
                    if (donor.Size == (long)f.Size)
                    {
                        patch.StoredBytes = null;
                        patch.StreamSource = donor.MakeStreamFactory();
                        patch.StoreAsRawPayload = true;
                        patch.NewStored = f.Stored;
                        p.DryRunLines.Add(L10n.T("写入方式: 原地覆盖 {0} B（流式，不整包读入内存）", L10n.Fmt((f.Stored), "N0")));
                    }
                    else
                    {
                        patch.NewOffset = appendAt;
                        patch.NewSize = (ulong)donor.Size;
                        patch.NewStored = (ulong)donor.Size;
                        patch.StreamSource = donor.MakeStreamFactory();
                        patch.StoreAsRawPayload = true;
                        p.NewFileSize = (long)(appendAt + patch.NewStored);
                        p.DryRunLines.Add(L10n.T("写入方式: 追加到 {0}（+{1} B，原文件尾部新增 {2}）", L10n.Fmt((appendAt), "N0"), L10n.Fmt((patch.NewStored), "N0"), (Gb(p.NewFileSize - info.Size))));
                    }
                }
                else if (f.Codec == 1)
                {
                    if (donor.Size != (long)f.Size)
                    {
                        Fail(p, L10n.T("zstd 压缩记录只支持等长 payload 替换；尺寸不一致请走「解包 → 压制」"));
                        return p;
                    }
                    if (donor.Size > MaxCompressedPatch)
                    {
                        Fail(p, L10n.T("zstd 压缩记录 {0} 超过 {1} 安全上限，请走「解包 → 压制」", (Gb(donor.Size)), (Gb(MaxCompressedPatch))));
                        return p;
                    }
                    using (var ds = donor.OpenDecoded())
                    {
                        using var ms = new MemoryStream();
                        CopyExact(ds, ms, donor.Size);
                        var payload = ms.ToArray();
                        var comp = CompressZstd(payload);
                        if (comp.Length == (long)f.Stored)
                        {
                            patch.StoredBytes = comp;
                            p.DryRunLines.Add(L10n.T("写入方式: zstd 原地重压 {0} B，与旧 stored 长度恰好吻合", L10n.Fmt((comp.Length), "N0")));
                        }
                        else
                        {
                            // 不在原地留 slack：裸补 0 会被 SeedSwap 的 ZSTD_decompressDCtx 判 srcSize_wrong，
                            // 而 skippable frame 会被 ZstdSharp.DecompressionStream 判 Unknown frame descriptor。
                            // 改为追加一个长度精确的单帧 zstd 记录，并同步 record.offset/stored 与 sb.file_size。
                            patch.NewOffset = appendAt;
                            patch.NewStored = (ulong)comp.Length;
                            patch.StoredBytes = comp;
                            p.NewFileSize = (long)(appendAt + patch.NewStored);
                            p.DryRunLines.Add(L10n.T("写入方式: zstd 重压 {0} B（旧 stored {1} B），追加到 {2}；不留 slack，单帧合法", L10n.Fmt((comp.Length), "N0"), L10n.Fmt((f.Stored), "N0"), L10n.Fmt((appendAt), "N0")));
                        }
                    }
                }
                else if (f.Codec == 2)
                {
                    if (donor.Size != (long)f.Size || !donor.FromNup || donor.StoredLen != f.Stored)
                    {
                        Fail(p, L10n.T("codec=2（LZ4B）无通用编码器：仅支持从另一个 .nup 取同 size、同 stored 长度的完好记录等长替换；否则请走「解包 → 压制」"));
                        return p;
                    }
                    if (donor.Size > MaxCompressedPatch)
                    {
                        Fail(p, L10n.T("codec=2 记录 {0} 超过 {1} 安全上限，请走「解包 → 压制」", (Gb(donor.Size)), (Gb(MaxCompressedPatch))));
                        return p;
                    }
                    patch.StoredBytes = donor.ReadStored();
                    p.DryRunLines.Add(L10n.T("写入方式: LZ4B 原始 stored 字节等长替换（{0} B，无 slack 填充）", L10n.Fmt((f.Stored), "N0")));
                }
                else
                {
                    Fail(p, L10n.T("未知 codec={0}，拒绝修改", (f.Codec)));
                    return p;
                }

                foreach (int gi in group)
                {
                    int rec = FileRecOffset(info, gi);
                    PutFileRecord(p.Toc, rec, patch.NewSize, patch.NewOffset, patch.NewStored, patch.NewSha);
                    p.AllPatchedIndices.Add(gi);
                }
                p.Patches.Add(patch);
                FinalizeToc(p, false);
                p.CanExecute = true;
                p.Reason = null;
                p.DryRunLines.Add("────────────────────────────────────────");
                p.DryRunLines.Add(L10n.T("摘要更新: {0} 条 file record、TOC SHA-256", (group.Count)) +
                                  (p.NewFileSize != info.Size ? L10n.T("、sb.file_size={0}", L10n.Fmt(p.NewFileSize, "N0")) : "") + L10n.T("；UUID 不变"));
                p.DryRunLines.Add(L10n.T("提交前复验: 结构 / TOC SHA / UUID / 全量 SHA-256 / 非替换区与原件逐字节 0 DIFF"));
                return p;
            }
        }

        private static void CopyExact(Stream src, Stream dst, long expected)
        {
            byte[] buf = new byte[CopyBuf];
            long total = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                if (total > expected) throw new InvalidDataException(L10n.T("来源文件 payload 超出声明长度"));
                dst.Write(buf, 0, n);
            }
            if (total != expected) throw new InvalidDataException(L10n.T("来源文件 payload 长度 {0} != {1}", (total), (expected)));
        }

        // ---------- A2: pkg.version == 0 ----------

        // 显示版本常见形态：1.0.17、v1.0.5.1111（DAVE S2E 的 TLV 0004 / NACP 0x3060 实测）。
        // 可选 v/V 前缀，3~4 段纯数字；第四段 build 号仅作校验，pkg.version 仍取前三段 24-bit。
        // 显示版本字符串是否合法（与能否精确映射 24-bit pkg.version 解耦）：
        // 可选 v/V 前缀 + 2~4 段纯数字，每段 <= 65535；允许《丝之歌》"1.0.30000" 这类 5 位 build 号，
        // 也允许《上古卷轴4 重制版》"0.1" 这类两段版本。仅用于诊断判级与修复按钮启用。
        public static bool IsDisplayVersion(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1).Trim();
            var parts = s.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;
            return parts.All(x => x.Length > 0 && x.All(char.IsDigit) &&
                                  int.TryParse(x, out int n) && n <= 65535);
        }

        // 映射到 24-bit pkg.version (a<<16 | b<<8 | c)：
        // 两段按 a.b.0；第三段或第四段 build 号超出 0..255 时按 a.b.0 近似（HOME 仍显示有效版本而非 0.0.0），
        // 主/次版本超出 0..255 则不接受。调用方 PlanFixVersionZero 会在 dry-run 中说明近似映射。
        public static uint? ParseDisplayVersion(string s)
        {
            if (!IsDisplayVersion(s)) return null;
            s = s.Trim();
            if (s.Length > 1 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1).Trim();
            var parts = s.Split('.');
            int a = int.Parse(parts[0]), b = int.Parse(parts[1]);
            if (a > 255 || b > 255) return null;
            int c = parts.Length >= 3 ? int.Parse(parts[2]) : 0;
            if (c > 255) c = 0;
            return (uint)((a << 16) | (b << 8) | c);
        }

        public static SurgicalPlan PlanFixVersionZero(string src, string dst, int excludePkgIndex = -1)
        {
            src = Path.GetFullPath(src); dst = Path.GetFullPath(dst);
            if (SameFile(src, dst)) throw new InvalidDataException(L10n.T("修复必须输出为新文件，不能覆盖原件"));
            RequireSrc(src, out var info);
            var p = new SurgicalPlan
            {
                Kind = SurgicalKind.FixVersionZero,
                SourcePath = src, OutputPath = dst, Title = L10n.T("修复 HOME 版本 0.0.0"),
                Info = info, Toc = (byte[])info.Toc.Clone(), Sb = (byte[])info.Sb.Clone(),
                NewFileSize = info.Size,
            };
            p.DryRunLines.Add(L10n.T("══ 修复 pkg.version == 0（只读计划）══"));
            var st = NupCore.Analyze(info, src);
            int displayPkg = st.NewestIndex >= 0 ? st.NewestIndex : st.BaseIndex;
            var zeroPkgs = info.Pkgs.Where(x => info.Pkgs.IndexOf(x) == displayPkg && x.Version == 0 && x.Kind <= 1 &&
                                                info.Pkgs.IndexOf(x) != excludePkgIndex).ToList();
            if (zeroPkgs.Count == 0)
            {
                Fail(p, L10n.T("HOME 显示版本对应的 pkg 没有 version == 0，无需修复"));
                return p;
            }
            var resolved = NupCore.Resolve(st);
            using var ar = NupArchive.Open(src);
            byte[] nacp = resolved.Nacp;
            string versionText = resolved.DisplayVersion;
            if (!NupCore.IsValidDisplayVersion(versionText)) versionText = nacp != null ? NupCore.CStr(nacp, 0x3060, 0x10).Trim() : "";
            if (!NupCore.IsValidDisplayVersion(versionText))
            {
                foreach (var tp in st.Pkgs)
                {
                    var t = tp.Tlvs.FirstOrDefault(x => x.Type == 0x0004);
                    if (t != null && NupCore.IsValidDisplayVersion(NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim()))
                    {
                        versionText = NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim();
                        break;
                    }
                }
            }
            if (!NupCore.IsValidDisplayVersion(versionText))
                versionText = NupDiagnostics.ReadExefsNacpVersion(ar, displayPkg) ?? "";
            uint? ver = ParseDisplayVersion(versionText);
            if (ver == null)
            {
                Fail(p, L10n.T("无法从包内 NACP 0x3060 / TLV 0004 / exefs/control.nacp 解析出显示版本号（如 1.0.17 / v1.0.5.1111）；请先在「信息修改」页填写显示版本号"));
                return p;
            }
            string publisher = null;
            if (nacp != null)
            {
                var titles = NupCore.ReadNacpTitles(nacp);
                for (int i = 0; i < 16; i++)
                    if (!string.IsNullOrWhiteSpace(titles[i, 1])) { publisher = titles[i, 1]; break; }
            }
            p.DryRunLines.Add(L10n.T("从包自身 NACP 读出版本号: {0} → 0x{1}", (versionText), L10n.Fmt((ver.Value), "X")));
            var vparts = versionText.Trim().TrimStart('v', 'V').Split('.');
            if (vparts.Length >= 3 && int.TryParse(vparts[2], out int build) && build > 255)
                p.DryRunLines.Add(L10n.T("显示版本 {0} 的 build 号超出 24-bit pkg.version 范围（0-255），将按 {1}.{2}.0 近似写入；如需精确显示请在「信息修改」页调整显示版本号",
                    (versionText), (vparts[0]), (vparts[1])));
            p.DryRunLines.Add(donorLine(resolved));

            foreach (var pkg in zeroPkgs)
            {
                int idx = info.Pkgs.IndexOf(pkg);
                NupCore.PutU32(p.Toc, pkg.Rec + 0x14, ver.Value);
                var tlvs = st.Pkgs[idx].Tlvs.Select(t => new NupCoreTlvCopy(t)).ToList();
                bool changed = false;
                if (!tlvs.Any(t => t.Type == 0x0002) && nacp != null) { tlvs.Add(new NupCoreTlvCopy(0x0002, nacp)); changed = true; }
                if (!tlvs.Any(t => t.Type == 0x0004)) { tlvs.Add(new NupCoreTlvCopy(0x0004, Encoding.UTF8.GetBytes(versionText))); changed = true; }
                if (!tlvs.Any(t => t.Type == 0x0006) && !string.IsNullOrEmpty(publisher))
                { tlvs.Add(new NupCoreTlvCopy(0x0006, Encoding.UTF8.GetBytes(publisher))); changed = true; }
                int z = tlvs.FindIndex(t => t.Type == 0x0000 && NupCore.IsNpdmPayload(t.Payload));
                if (z >= 0 && !tlvs.Any(t => t.Type == 0x0001)) { tlvs[z].Type = 0x0001; changed = true; }
                var packed = tlvs.Select(t => new Tlv(t.Type, t.Payload)).ToList();
                p.DryRunLines.Add(L10n.T("pkg{0}: version 0x0 → 0x{1}（meta TLV {2}）", (idx), L10n.Fmt((ver.Value), "X"), ((changed ? L10n.T("补齐 0002/0004/0006 并规范化 TLV 0000") : L10n.T("无需补齐")))));
                if (changed)
                {
                    byte[] meta = NupCore.PackTlvs(packed);
                    bool inplace = meta.Length <= pkg.MetaSize;
                    ulong off = inplace ? pkg.MetaOffset : Align16((ulong)info.Size);
                    if (!inplace) p.NewFileSize = (long)(off + (ulong)meta.Length);
                    NupCore.PutU64(p.Toc, pkg.Rec + 0x20, off);
                    NupCore.PutU32(p.Toc, pkg.Rec + 0x28, (uint)meta.Length);
                    p.MetaWrites.Add(new MetaWrite { Offset = off, Data = meta,
                        Note = L10n.T("pkg{0} meta TLV ({1} B，{2})", (idx), L10n.Fmt((meta.Length), "N0"), ((inplace ? L10n.T("原地") : L10n.T("尾部追加")))) });
                    p.DryRunLines.Add(L10n.T("  meta: {0} → {1} B，{2}", L10n.Fmt((pkg.MetaSize), "N0"), L10n.Fmt((meta.Length), "N0"), ((inplace ? L10n.T("原地写入") : L10n.T("追加到 {0}，sb.file_size={1}", L10n.Fmt((off), "N0"), L10n.Fmt((p.NewFileSize), "N0"))))));
                }
            }
            FinalizeToc(p, true);
            p.CanExecute = true;
            p.DryRunLines.Add("────────────────────────────────────────");
            p.DryRunLines.Add(L10n.T("UUID 随 version 重算: {0} → {1}；TOC SHA-256 同步更新", (Hex(info.Uuid)), (Hex(p.NewUuid))));
            p.DryRunLines.Add(L10n.T("提交前复验: 结构 / TOC SHA / UUID / 全量 SHA-256 / 非替换区与原件逐字节 0 DIFF"));
            return p;
        }

        private static string donorLine(NupCore.ResolvedMeta r) =>
            r?.Nacp != null ? $"donor NACP: {r.NacpSource}" : L10n.T("donor NACP: 无");

        private sealed class NupCoreTlvCopy
        {
            public ushort Type;
            public byte[] Payload;
            public NupCoreTlvCopy(Tlv t) { Type = t.Type; Payload = t.Payload; }
            public NupCoreTlvCopy(ushort type, byte[] payload) { Type = type; Payload = payload; }
        }

        // ---------- A3: NACP flags (0x3025 / 0x302C) ----------

        private static byte[] PatchNacpStartupUser(byte[] nacp)
        {
            if (nacp == null || nacp.Length < NupCore.NacpSize || nacp[0x3025] == 1) return null;
            var res = (byte[])nacp.Clone();
            res[0x3025] = 1;
            return res;
        }

        private static byte[] PatchNacpChineseBits(byte[] nacp)
        {
            if (nacp == null || nacp.Length < NupCore.NacpSize) return null;
            uint mask = NupCore.U32(nacp, 0x302C);
            const uint want = (1u << 13) | (1u << 14);
            if ((mask & want) == want) return null;
            bool packed = NupCore.IsPackedNacp(nacp);
            var titles = NupCore.ReadNacpTitles(nacp);
            string seed = !string.IsNullOrWhiteSpace(titles[0, 0]) ? titles[0, 0]
                        : !string.IsNullOrWhiteSpace(titles[2, 0]) ? titles[2, 0] : "";
            if (string.IsNullOrWhiteSpace(seed))
                throw new InvalidDataException(L10n.T("NACP 没有任何有效游戏名，无法为 13/14 槽填占位标题"));
            var res = (byte[])nacp.Clone();
            for (int i = 13; i <= 14; i++)
                if (string.IsNullOrWhiteSpace(titles[i, 0])) titles[i, 0] = seed;
            if (!NupCore.WriteNacpTitles(res, titles, packed))
                throw new InvalidDataException(L10n.T("NACP 标题表写回失败（标题过长）"));
            NupCore.PutU32(res, 0x302C, mask | want);
            return res;
        }

        public static SurgicalPlan PlanFixNacpFlags(string src, string dst, SurgicalKind kind)
        {
            if (kind != SurgicalKind.FixStartupUser && kind != SurgicalKind.AddChineseLangBits)
                throw new ArgumentOutOfRangeException(nameof(kind));
            src = Path.GetFullPath(src); dst = Path.GetFullPath(dst);
            if (SameFile(src, dst)) throw new InvalidDataException(L10n.T("修复必须输出为新文件，不能覆盖原件"));
            RequireSrc(src, out var info);
            var p = new SurgicalPlan { Kind = kind, SourcePath = src, OutputPath = dst,
                Title = kind == SurgicalKind.FixStartupUser ? L10n.T("修复启动时选用户 (0x3025)") : L10n.T("安全补中文语言位 (0x302C)"),
                Info = info, Toc = (byte[])info.Toc.Clone(), Sb = (byte[])info.Sb.Clone(), NewFileSize = info.Size };
            p.DryRunLines.Add(L10n.T("══ {0}（只读计划）══", (p.Title)));
            p.DryRunLines.Add(L10n.T("源包: {0}\n输出: {1}", (src), (dst)));
            if (info.TocOffset != 0x80)
            {
                Fail(p, L10n.T("TOC 不在标准 0x80 位置；请先做「TOC 前置修复」"));
                return p;
            }
            var st = NupCore.Analyze(info, src);
            int tlvHits = 0, fileHits = 0;
            using var ar = NupArchive.Open(src);
            foreach (var tp in st.Pkgs)
            {
                var t = tp.Tlvs.FirstOrDefault(x => x.Type == 0x0002);
                if (t == null) continue;
                byte[] next = kind == SurgicalKind.FixStartupUser ? PatchNacpStartupUser(t.Payload) : PatchNacpChineseBits(t.Payload);
                if (next == null) continue;
                tlvHits++;
                var tlvs = tp.Tlvs.Select(x => new Tlv(x.Type, x.Type == 0x0002 ? next : x.Payload)).ToList();
                byte[] meta = NupCore.PackTlvs(tlvs);
                var pkg = info.Pkgs[tp.Index];
                bool inplace = meta.Length <= pkg.MetaSize;
                ulong off = inplace ? pkg.MetaOffset : Align16((ulong)info.Size);
                if (!inplace) p.NewFileSize = (long)(off + (ulong)meta.Length);
                NupCore.PutU64(p.Toc, pkg.Rec + 0x20, off);
                NupCore.PutU32(p.Toc, pkg.Rec + 0x28, (uint)meta.Length);
                p.MetaWrites.Add(new MetaWrite { Offset = off, Data = meta,
                    Note = $"pkg{tp.Index} TLV 0002 NACP" });
                p.DryRunLines.Add(L10n.T("pkg{0} meta TLV 0002: 需要修改（{1}）", (tp.Index), ((inplace ? L10n.T("原地") : L10n.T("追加到 {0}", L10n.Fmt((off), "N0"))))));
            }
            // Also patch NACP file records so meta TLV and internal control.nacp stay consistent.
            var seenGroups = new HashSet<(ulong, ulong)>();
            for (int fi = 0; fi < ar.Files.Count; fi++)
            {
                var f = ar.Files[fi];
                if (f.Size != NupCore.NacpSize || !seenGroups.Add((f.Offset, f.Stored))) continue;
                byte[] cur;
                using (var s = ar.OpenFile(fi)) { cur = ReadAll(s, NupCore.NacpSize); }
                if (!NupCore.IsValidNacp(cur)) continue;
                byte[] next = kind == SurgicalKind.FixStartupUser ? PatchNacpStartupUser(cur) : PatchNacpChineseBits(cur);
                if (next == null) continue;
                fileHits++;
                var patch = BuildInlinePatch(info, p.Toc, ar, fi, next, p.DryRunLines);
                if (patch.NewOffset != patch.OldOffset || patch.NewSize != patch.OldSize)
                    p.NewFileSize = Math.Max(p.NewFileSize, (long)(patch.NewOffset + patch.NewStored));
                p.Patches.Add(patch);
                foreach (int gi in patch.Group) p.AllPatchedIndices.Add(gi);
            }
            if (tlvHits == 0 && fileHits == 0)
            {
                Fail(p, kind == SurgicalKind.FixStartupUser
                    ? L10n.T("所有 NACP 的 0x3025 已为 1，无需修复")
                    : L10n.T("NACP 0x302C 已包含 zh-TW(13) 与 zh-CN(14)，无需修复"));
                return p;
            }
            if (kind == SurgicalKind.AddChineseLangBits)
                p.DryRunLines.Add(L10n.T("注意：本修复只补系统语言候选与占位标题；若游戏代码有固定 6 语言槽映射，仍可能不显示中文（需按 skill 逆向 exefs）"));
            FinalizeToc(p, false);
            p.CanExecute = true;
            p.DryRunLines.Add("────────────────────────────────────────");
            p.DryRunLines.Add(L10n.T("共修改 {0} 处 meta TLV 0002、{1} 条 internal NACP 文件记录；TOC SHA-256", (tlvHits), (fileHits)) +
                              (p.NewFileSize != info.Size ? L10n.T("、sb.file_size={0}", L10n.Fmt(p.NewFileSize, "N0")) : "") + L10n.T(" 同步更新"));
            p.DryRunLines.Add(L10n.T("提交前复验: 结构 / TOC SHA / UUID / 全量 SHA-256 / 非替换区与原件逐字节 0 DIFF"));
            return p;
        }

        // ---------- Case O: complete NACP (TLV 0002 + save/cache capacities) ----------

        public const int DefaultSaveMiB = 512;
        public const int DefaultCacheMiB = 1024;
        private const ulong MiB = 1024UL * 1024;

        private static bool NacpCapacityIsFallback(byte[] nacp)
        {
            if (nacp == null || nacp.Length < 0x3188) return false;
            ulong save = NupCore.U64(nacp, 0x3080), saveJ = NupCore.U64(nacp, 0x3088);
            ulong cache = NupCore.U64(nacp, 0x3170), cacheJ = NupCore.U64(nacp, 0x3178);
            return (save == 0 && saveJ == 0 && cache == 0 && cacheJ == 0) ||
                   (save == 256 * MiB && saveJ == 128 * MiB && cache == 64 * MiB && cacheJ == 16 * MiB);
        }

        // ACI0 -> FAC (FsAccessControl) -> SaveDataOwnerIds[0]. See Switchbrew NPDM / FsAccessControl.
        private static bool TryReadNpdmSaveOwner(byte[] npdm, out ulong owner)
        {
            owner = 0;
            if (npdm == null || npdm.Length < 0x80 || !NupCore.IsNpdmPayload(npdm)) return false;
            uint aciOff = NupCore.U32(npdm, 0x70), aciSize = NupCore.U32(npdm, 0x74);
            if (aciOff > (ulong)npdm.Length || aciSize < 0x40 || aciOff + aciSize > (ulong)npdm.Length) return false;
            int aci = (int)aciOff;
            if (Encoding.ASCII.GetString(npdm, aci, 4) != "ACI0") return false;
            uint facOff = NupCore.U32(npdm, aci + 0x20), facSize = NupCore.U32(npdm, aci + 0x24);
            long fac = (long)aci + facOff;
            if (facOff > aciSize || facSize < 0x20 || fac + facSize > npdm.Length || npdm[fac] != 1) return false;
            uint soInfo = NupCore.U32(npdm, (int)fac + 0x14);
            long so = fac + soInfo;
            if (soInfo > facSize || so + 4 > fac + facSize) return false;
            uint count = NupCore.U32(npdm, (int)so);
            if (count == 0 || count > 64) return false;
            long ids = so + 4 + ((count + 3) & ~3u);
            if (ids + count * 8 > fac + facSize) return false;
            for (uint i = 0; i < count; i++)
            {
                ulong v = NupCore.U64(npdm, (int)ids + (int)(i * 8));
                if (v != 0) { owner = v; return true; }
            }
            return false;
        }

        // Build a 16 KiB NACP with complete identity and save/cache capacities.
        // When base is a valid NACP from the same package, only capacity fields are updated.
        private static byte[] BuildCompleteNacp(byte[] baseNacp, string name, string publisher, string version,
            ulong pid, ulong saveOwner, int saveMiB, int cacheMiB, out string formula)
        {
            byte[] b;
            if (baseNacp != null && baseNacp.Length == NupCore.NacpSize && NupCore.IsValidNacp(baseNacp))
            {
                b = (byte[])baseNacp.Clone();
                if (!string.IsNullOrEmpty(version))
                {
                    byte[] dv = Encoding.UTF8.GetBytes(version);
                    if (dv.Length < 0x10)
                    {
                        Array.Clear(b, 0x3060, 0x10);
                        dv.CopyTo(b, 0x3060);
                    }
                }
            }
            else
            {
                b = NupCore.BuildNacp(name, publisher, version, null);
                NupCore.PutU64(b, 0x3038, pid);
                NupCore.PutU64(b, 0x3070, pid + 0x1000);
                NupCore.PutU64(b, 0x3078, saveOwner);
            }
            ulong s = (ulong)saveMiB * MiB;
            ulong c = (ulong)cacheMiB * MiB;
            ulong cj = Math.Max(MiB, c / 4);
            ulong cmax = 2 * (c + cj);
            NupCore.PutU64(b, 0x3080, s);
            NupCore.PutU64(b, 0x3088, s);
            NupCore.PutU64(b, 0x3148, s);
            NupCore.PutU64(b, 0x3150, s);
            NupCore.PutU64(b, 0x3168, 128 * MiB);
            NupCore.PutU64(b, 0x3170, c);
            NupCore.PutU64(b, 0x3178, cj);
            NupCore.PutU64(b, 0x3180, cmax);
            BitConverter.GetBytes((ushort)16).CopyTo(b, 0x3188);
            formula = L10n.T("save 0x3080/0x3088/0x3148/0x3150={0} MiB，temporary 0x3168=128 MiB；", L10n.Fmt(saveMiB, "N0")) +
                      $"cache 0x3170={cacheMiB} MiB / 0x3178={cj / MiB} MiB / 0x3180={cmax / MiB} MiB / 0x3188=16";
            return b;
        }

        public static SurgicalPlan PlanFixNacp(string src, string dst, int saveMiB, int cacheMiB)
        {
            if (saveMiB < 1 || saveMiB > 8192 || cacheMiB < 1 || cacheMiB > 8192)
                throw new ArgumentOutOfRangeException(nameof(saveMiB), L10n.T("存档/缓存容量须在 1..8192 MiB 之间"));
            src = Path.GetFullPath(src); dst = Path.GetFullPath(dst);
            if (SameFile(src, dst)) throw new InvalidDataException(L10n.T("修复必须输出为新文件，不能覆盖原件"));
            RequireSrc(src, out var info);
            var p = new SurgicalPlan { Kind = SurgicalKind.FixNacp, SourcePath = src, OutputPath = dst,
                Title = L10n.T("完全补齐 NACP (TLV 0002 + 存档/缓存容量)"),
                Info = info, Toc = (byte[])info.Toc.Clone(), Sb = (byte[])info.Sb.Clone(), NewFileSize = info.Size };
            p.DryRunLines.Add(L10n.T("══ {0}（只读计划）══", (p.Title)));
            p.DryRunLines.Add(L10n.T("源包: {0}\n输出: {1}", (src), (dst)));
            if (info.TocOffset != 0x80)
            {
                Fail(p, L10n.T("TOC 不在标准 0x80 位置；请先做「TOC 前置修复」"));
                return p;
            }
            var st = NupCore.Analyze(info, src);
            using var ar = NupArchive.Open(src);

            // Collect identity hints from the package's own meta TLVs / any valid NACP.
            string name = null, publisher = null, version = null;
            byte[] anyNacp = null, npdm = null;
            foreach (var tp in st.Pkgs.OrderByDescending(x => x.Index == st.NewestIndex)
                                      .ThenByDescending(x => x.Index == st.BaseIndex))
            {
                foreach (var t in tp.Tlvs)
                {
                    if (t.Type == 0x0005 && name == null) name = NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim();
                    else if (t.Type == 0x0006 && publisher == null) publisher = NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim();
                    else if (t.Type == 0x0004 && version == null)
                    {
                        string v = NupCore.CStr(t.Payload, 0, t.Payload.Length).Trim();
                        if (NupCore.IsValidDisplayVersion(v)) version = v;
                    }
                    else if (t.Type == 0x0002 && anyNacp == null && NupCore.IsValidNacp(t.Payload)) anyNacp = t.Payload;
                    else if ((t.Type == 0x0001 || t.Type == 0x0000) && npdm == null && NupCore.IsNpdmPayload(t.Payload)) npdm = t.Payload;
                }
            }
            if (anyNacp != null)
            {
                var titles = NupCore.ReadNacpTitles(anyNacp);
                if (string.IsNullOrEmpty(name))
                    for (int i = 0; i < 16 && string.IsNullOrEmpty(name); i++) name = titles[i, 0];
                if (string.IsNullOrEmpty(publisher))
                    for (int i = 0; i < 16 && string.IsNullOrEmpty(publisher); i++) publisher = titles[i, 1];
                if (version == null)
                {
                    string v = NupCore.CStr(anyNacp, 0x3060, 0x10).Trim();
                    if (NupCore.IsValidDisplayVersion(v)) version = v;
                }
            }
            if (npdm == null)
            {
                int nfi = ar.Files.FindIndex(f => f.Name.EndsWith("main.npdm", StringComparison.OrdinalIgnoreCase));
                if (nfi >= 0 && (ulong)ar.Files[nfi].Size <= (32u << 20))
                {
                    using var s = ar.OpenFile(nfi);
                    npdm = ReadAll(s, (int)ar.Files[nfi].Size);
                }
            }
            bool npdmOwnerOk = TryReadNpdmSaveOwner(npdm, out ulong npdmOwner);
            p.DryRunLines.Add(L10n.T("身份来源: name={0}, publisher={1}, version={2}", ((name ?? L10n.T("(无)"))), ((publisher ?? L10n.T("(无)"))), ((version ?? L10n.T("(无)")))));
            if (string.IsNullOrEmpty(publisher))
                p.DryRunLines.Add(L10n.T("注意: 包内无发行商（TLV 0006 与 NACP 均为空），TLV 0006 不补；不影响启动与存档容量"));
            p.DryRunLines.Add(L10n.T("save_data_owner_id: {0}", ((npdmOwnerOk ? L10n.T("从 main.npdm ACI0 FAC 解析 0x{0}", L10n.Fmt((npdmOwner), "X16")) : L10n.T("NPDM 未解析到，回退自身 Title ID")))));

            var nextByPkg = new Dictionary<int, byte[]>();
            var targets = st.Pkgs.Where(tp => ar.Packages[tp.Index].Kind <= 1 &&
                (!tp.Tlvs.Any(t => t.Type == 0x0002) ||
                 NacpCapacityIsFallback(tp.Tlvs.First(t => t.Type == 0x0002).Payload))).ToList();
            if (targets.Count == 0)
            {
                Fail(p, L10n.T("未检出缺失 TLV 0002 或存档/缓存容量不足的 base/update pkg，无需修复"));
                return p;
            }
            foreach (var tp in targets)
            {
                int idx = tp.Index;
                ulong pid = ar.Packages[idx].TitleId;
                ulong owner = npdmOwnerOk ? npdmOwner : pid;
                if (string.IsNullOrEmpty(name))
                {
                    Fail(p, L10n.T("pkg{0} 缺少游戏名（TLV 0005 与 NACP 均为空）；请先在「信息修改/压制nup」页填写游戏名再执行", (idx)));
                    return p;
                }
                string ver = version;
                if (ver == null)
                {
                    uint v = ar.Packages[idx].Version;
                    ver = $"{(v >> 16) & 0xFF}.{(v >> 8) & 0xFF}.{v & 0xFF}";
                }
                byte[] existing = tp.Tlvs.FirstOrDefault(t => t.Type == 0x0002)?.Payload;
                string formula;
                byte[] nacp = BuildCompleteNacp(existing, name, publisher, ver, pid, owner, saveMiB, cacheMiB, out formula);
                nextByPkg[idx] = nacp;
                p.DryRunLines.Add(L10n.T("pkg{0} (0x{1}) TLV 0002: {2}", (idx), L10n.Fmt((pid), "X16"), ((existing == null ? L10n.T("缺失 → 新增 16 KiB 完整 control.nacp") : L10n.T("容量不足 → 原地升级容量字段")))));
                p.DryRunLines.Add($"  {formula}");
                if (existing == null)
                {
                    p.DryRunLines.Add($"  0x3025=1, 0x3035=2, 0x3036=1, 0x3038=0x{pid:X16}, 0x3060=\"{ver}\", " +
                                      $"0x3070=0x{pid + 0x1000:X16}, 0x3078=0x{owner:X16}");
                }
                var tlvs = tp.Tlvs.Select(t => new Tlv(t.Type, t.Payload)).ToList();
                int t2 = tlvs.FindIndex(t => t.Type == 0x0002);
                if (t2 >= 0) tlvs[t2] = new Tlv(0x0002, nacp); else tlvs.Add(new Tlv(0x0002, nacp));
                if (!tlvs.Any(t => t.Type == 0x0004)) tlvs.Add(new Tlv(0x0004, Encoding.UTF8.GetBytes(ver)));
                if (!tlvs.Any(t => t.Type == 0x0006) && !string.IsNullOrEmpty(publisher))
                    tlvs.Add(new Tlv(0x0006, Encoding.UTF8.GetBytes(publisher)));
                int z = tlvs.FindIndex(t => t.Type == 0x0000 && NupCore.IsNpdmPayload(t.Payload));
                if (z >= 0 && !tlvs.Any(t => t.Type == 0x0001)) tlvs[z] = new Tlv(0x0001, tlvs[z].Payload);
                byte[] meta = NupCore.PackTlvs(tlvs);
                var pkg = info.Pkgs[idx];
                bool inplace = meta.Length <= pkg.MetaSize;
                ulong off = inplace ? pkg.MetaOffset : Align16((ulong)info.Size);
                if (!inplace) p.NewFileSize = (long)(off + (ulong)meta.Length);
                NupCore.PutU64(p.Toc, pkg.Rec + 0x20, off);
                NupCore.PutU32(p.Toc, pkg.Rec + 0x28, (uint)meta.Length);
                p.MetaWrites.Add(new MetaWrite { Offset = off, Data = meta,
                    Note = $"pkg{idx} meta TLV 0002/0004/0006 ({meta.Length:N0} B)" });
                p.DryRunLines.Add(L10n.T("  meta: {0} → {1} B，{2}", L10n.Fmt((pkg.MetaSize), "N0"), L10n.Fmt((meta.Length), "N0"), ((inplace ? L10n.T("原地写入") : L10n.T("追加到 {0}，sb.file_size={1}", L10n.Fmt((off), "N0"), L10n.Fmt((p.NewFileSize), "N0"))))));
            }
            // Sync internal 16 KiB control.nacp file records so TLV and archive NACP agree.
            var seenGroups = new HashSet<(ulong, ulong)>();
            int fileHits = 0;
            for (int fi = 0; fi < ar.Files.Count; fi++)
            {
                var f = ar.Files[fi];
                if (f.Size != NupCore.NacpSize || !seenGroups.Add((f.Offset, f.Stored))) continue;
                byte[] cur;
                using (var s = ar.OpenFile(fi)) { cur = ReadAll(s, NupCore.NacpSize); }
                if (!NupCore.IsValidNacp(cur) || !NacpCapacityIsFallback(cur)) continue;
                int ownerPkg = nextByPkg.Keys.FirstOrDefault(k => ar.Packages[k].Files.Values.Contains(fi));
                if (!nextByPkg.ContainsKey(ownerPkg)) ownerPkg = nextByPkg.Keys.First();
                byte[] next = nextByPkg[ownerPkg];
                try
                {
                    var patch = BuildInlinePatch(info, p.Toc, ar, fi, next, p.DryRunLines);
                    if (patch.NewOffset != patch.OldOffset || patch.NewSize != patch.OldSize)
                        p.NewFileSize = Math.Max(p.NewFileSize, (long)(patch.NewOffset + patch.NewStored));
                    p.Patches.Add(patch);
                    foreach (int gi in patch.Group) p.AllPatchedIndices.Add(gi);
                    fileHits++;
                }
                catch (InvalidDataException ex)
                {
                    p.DryRunLines.Add(L10n.T("  file #{0} {1}: 跳过同步（{2}）", (fi), (f.Name), (ex.Message)));
                }
            }
            p.DryRunLines.Add("────────────────────────────────────────");
            p.DryRunLines.Add(L10n.T("共补齐 {0} 个 pkg 的 meta TLV、同步 {1} 条 internal NACP 文件记录；", (targets.Count), (fileHits)) +
                              L10n.T("TOC SHA-256{0} 同步更新，UUID 不变", ((p.NewFileSize != info.Size ? L10n.T("、sb.file_size={0}", L10n.Fmt(p.NewFileSize, "N0")) : ""))));
            p.DryRunLines.Add(L10n.T("提交前复验: 结构 / TOC SHA / UUID / 全量 SHA-256 / 非替换区与原件逐字节 0 DIFF"));
            FinalizeToc(p, false);
            p.CanExecute = true;
            return p;
        }

        private static byte[] ReadAll(Stream s, int expected)
        {
            var ms = new MemoryStream(expected);
            s.CopyTo(ms);
            return ms.ToArray();
        }

        private static FilePatch BuildInlinePatch(NupInfo info, byte[] toc, NupArchive ar, int fi, byte[] payload, List<string> lines)
        {
            var f = ar.Files[fi];
            string path = f.Name;
            var group = ar.Files.Where(x => x.Offset == f.Offset && x.Stored == f.Stored)
                                .Select(x => x.Index).OrderBy(x => x).ToList();
            var patch = new FilePatch
            {
                Index = fi, Path = path, Codec = f.Codec,
                OldOffset = f.Offset, OldStored = f.Stored, OldSize = f.Size,
                NewOffset = f.Offset, NewStored = f.Stored, NewSize = (ulong)payload.Length,
                NewSha = Sha256(payload), Group = group,
            };
            ulong appendAt = Align16((ulong)info.Size);
            if (f.Codec == 0)
            {
                patch.StoredBytes = payload;
                patch.StoreAsRawPayload = true;
                if (payload.Length <= (long)f.Stored)
                    patch.NewStored = (ulong)payload.Length;
                else
                {
                    patch.NewOffset = appendAt;
                    patch.NewStored = (ulong)payload.Length;
                }
            }
            else if (f.Codec == 1)
            {
                var comp = CompressZstd(payload);
                if (comp.Length == (long)f.Stored)
                    patch.StoredBytes = comp;
                else
                {
                    patch.NewOffset = appendAt;
                    patch.NewStored = (ulong)comp.Length;
                    patch.StoredBytes = comp;
                }
            }
            else
            {
                throw new InvalidDataException(L10n.T("NACP 文件记录 #{0} 使用 codec={1}，不支持自动同步；请手动处理或用「解包 → 压制」", (fi), (f.Codec)));
            }
            foreach (int gi in group)
                PutFileRecord(toc, FileRecOffset(info, gi), patch.NewSize, patch.NewOffset, patch.NewStored, patch.NewSha);
            lines.Add(L10n.T("  file #{0} {1}: codec={2} {3}，记录 sha 同步", (fi), (path), (f.Codec), ((patch.InPlace ? L10n.T("原地写入") : L10n.T("追加到 {0}", L10n.Fmt((patch.NewOffset), "N0"))))));
            return patch;
        }

        // ---------- Execute & verify ----------

        public static SurgicalResult Execute(SurgicalPlan plan, IProgress<string> log = null,
            IProgress<int> pct = null, CancellationToken ct = default)
        {
            if (plan == null || !plan.CanExecute)
                throw new InvalidDataException(plan?.Reason ?? L10n.T("修复计划不可执行"));
            void Report(int percent, string msg) { pct?.Report(percent); log?.Report(msg); }
            string src = plan.SourcePath, dst = plan.OutputPath;
            if (SameFile(src, dst)) throw new InvalidDataException(L10n.T("不允许覆盖原件"));
            if (File.Exists(dst)) throw new IOException(L10n.T("目标文件已存在，拒绝覆盖：{0}", (dst)));
            long srcSize = new FileInfo(src).Length;
            long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dst))).AvailableFreeSpace;
            if (free < srcSize)
                throw new IOException(L10n.T("目标盘剩余空间 {0} 小于源包 {1}，无法安全复制", (Gb(free)), (Gb(srcSize))));

            string dir = Path.GetDirectoryName(Path.GetFullPath(dst));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string partial = dst + ".partial";
            if (File.Exists(partial)) File.Delete(partial);
            try
            {
                Report(0, L10n.T("复制源包到临时文件（{0}，原件只读）…", (Gb(srcSize))));
                using (var s = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBuf))
                using (var d = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, CopyBuf))
                {
                    byte[] buf = new byte[CopyBuf];
                    long copied = 0;
                    int last = -1;
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        Check(ct);
                        d.Write(buf, 0, n);
                        copied += n;
                        int cur = (int)(65.0 * copied / Math.Max(1, srcSize));
                        if (cur != last) { last = cur; Report(cur, L10n.T("复制 {0} / {1} GB…", L10n.Fmt((copied / 1e9), "F2"), L10n.Fmt((srcSize / 1e9), "F2"))); }
                    }
                    d.Flush(true);
                }

                Report(68, L10n.T("写入定点改动…"));
                using (var f = new FileStream(partial, FileMode.Open, FileAccess.Write, FileShare.None, CopyBuf))
                {
                    foreach (var mw in plan.MetaWrites)
                    {
                        Check(ct);
                        Report(70, L10n.T("写入 ") + mw.Note + "…");
                        f.Position = (long)mw.Offset;
                        f.Write(mw.Data, 0, mw.Data.Length);
                    }
                    foreach (var patch in plan.Patches)
                    {
                        Check(ct);
                        Report(74, L10n.T("写入 {0}（#{1}，{2}）…", (patch.Path), (patch.Index), ((patch.InPlace ? L10n.T("原地") : L10n.T("追加")))));
                        f.Position = (long)patch.NewOffset;
                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        long written = 0;
                        if (patch.StreamSource != null)
                        {
                            using var srcStream = patch.StreamSource();
                            byte[] buf = new byte[CopyBuf];
                            int n;
                            while ((n = srcStream.Read(buf, 0, buf.Length)) > 0)
                            {
                                Check(ct);
                                written += n;
                                if (written > (long)patch.NewSize)
                                    throw new InvalidDataException(L10n.T("来源文件 payload 超出新记录声明大小"));
                                if (patch.InPlace && written > (long)patch.NewStored)
                                    throw new InvalidDataException(L10n.T("来源文件 payload 超出原 extent 容量"));
                                sha.AppendData(buf, 0, n);
                                f.Write(buf, 0, n);
                            }
                            if (written != (long)patch.NewSize) throw new InvalidDataException(L10n.T("来源文件 payload 长度不符"));
                        }
                        else if (patch.StoredBytes != null)
                        {
                            if (patch.StoredBytes.Length != (long)patch.NewStored)
                                throw new InvalidDataException(L10n.T("补丁 #{0} stored 长度与计划不符", (patch.Index)));
                            if (patch.StoreAsRawPayload)
                            {
                                sha.AppendData(patch.StoredBytes, 0, patch.StoredBytes.Length);
                                if (!sha.GetHashAndReset().SequenceEqual(patch.NewSha))
                                    throw new InvalidDataException(L10n.T("写入 {0} 时 payload SHA-256 与计划不符", (patch.Path)));
                            }
                            f.Write(patch.StoredBytes, 0, patch.StoredBytes.Length);
                            written = patch.StoredBytes.Length;
                        }
                        else
                        {
                            throw new InvalidDataException(L10n.T("补丁 #{0} 缺少可执行数据", (patch.Index)));
                        }
                        if (patch.StreamSource != null && !sha.GetHashAndReset().SequenceEqual(patch.NewSha))
                            throw new InvalidDataException(L10n.T("写入 {0} 时 payload SHA-256 与计划不符", (patch.Path)));
                        if (patch.NewStored > (ulong)written && patch.Codec != 1)
                        {
                            long pad = (long)(patch.NewStored - (ulong)written);
                            byte[] zeros = new byte[pad < 1 << 16 ? pad : 1 << 16];
                            while (pad > 0) { int take = (int)Math.Min(pad, zeros.Length); f.Write(zeros, 0, take); pad -= take; }
                        }
                    }
                    Report(80, L10n.T("写入 TOC 与 superblock（提交点）…"));
                    f.Position = (long)plan.Info.TocOffset;
                    f.Write(plan.Toc, 0, plan.Toc.Length);
                    f.Flush(true);
                    f.Position = 0;
                    f.Write(plan.Sb, 0, plan.Sb.Length);
                    f.Flush(true);
                }

                Report(82, L10n.T("重新打开产物并全量复验（含非替换区 0 DIFF）…"));
                VerifyCommitted(src, partial, plan, log, pct, ct);

                Report(99, L10n.T("复验全部通过，原子提交新文件…"));
                File.Move(partial, dst);
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
                throw;
            }

            var res = new SurgicalResult { OutputPath = dst };
            res.Lines.Add(L10n.T("══ 定点修复完成 ══"));
            res.Lines.Add(L10n.T("模式: 另存新文件（原件只读，未做任何修改）"));
            res.Lines.Add(L10n.T("新文件: {0}", (dst)));
            res.Lines.Add(L10n.T("大小: {0} 字节", L10n.Fmt((new FileInfo(dst).Length), "N0")));
            res.Lines.Add(L10n.T("操作: {0}", (plan.Title)));
            foreach (var line in plan.DryRunLines.Where(x => !x.StartsWith("══")))
                res.Lines.Add(line);
            res.Lines.Add(L10n.T("复验: TOC SHA-256 / UUID / 文件大小 / 目录树 / 全量 SHA-256 / 非替换区逐字节 0 DIFF — 全部通过"));
            res.Lines.Add(L10n.T("OK — 静态校验通过；请按 SeedSwap 流程实机验证"));
            Report(100, L10n.T("完成"));
            return res;
        }

        private static void VerifyCommitted(string src, string dst, SurgicalPlan plan,
            IProgress<string> log, IProgress<int> pct, CancellationToken ct)
        {
            var info = NupCore.Inspect(dst);
            if (!info.SizeOk) throw new InvalidDataException(L10n.T("复验失败：sb.file_size 与文件大小不符"));
            if (!info.TocShaOk) throw new InvalidDataException(L10n.T("复验失败：TOC SHA-256 不匹配"));
            if (!info.Uuid.SequenceEqual(plan.NewUuid)) throw new InvalidDataException(L10n.T("复验失败：UUID 与重算值不符"));
            if (!info.Toc.SequenceEqual(plan.Toc)) throw new InvalidDataException(L10n.T("复验失败：TOC 与计划不一致"));

            using var a = NupArchive.Open(src, ct);
            using var b = NupArchive.Open(dst, ct);
            if (a.Packages.Count != b.Packages.Count || a.Files.Count != b.Files.Count)
                throw new InvalidDataException(L10n.T("复验失败：pkg / 文件记录数量变化"));
            var patched = plan.AllPatchedIndices;
            var bufA = new byte[CopyBuf];
            var bufB = new byte[CopyBuf];
            long done = 0;
            long total = Math.Max(1, b.UncompressedTotal);
            int lastPct = 82;
            for (int i = 0; i < a.Files.Count; i++)
            {
                Check(ct);
                var fa = a.Files[i];
                var fb = b.Files[i];
                if (fa.Name != fb.Name || fa.Codec != fb.Codec || (!patched.Contains(i) && fa.Size != fb.Size))
                    throw new InvalidDataException(L10n.T("复验失败：文件 #{0} 名称/大小/codec 变化", (i)));
                if (!patched.Contains(i) && (fa.Offset != fb.Offset || fa.Stored != fb.Stored ||
                                             !(fa.Sha?.SequenceEqual(fb.Sha) ?? false)))
                    throw new InvalidDataException(L10n.T("复验失败：非替换文件 #{0} 的记录发生变化", (i)));
                // 被替换的源文件可能本来就是损坏的（正是修复对象），不要去解码它
                using var sa = patched.Contains(i) ? null : a.OpenFile(i);
                using var sb2 = b.OpenFile(i);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long lenA = 0, lenB = 0;
                while (true)
                {
                    Check(ct);
                    int na = sa == null ? 0 : ReadSome(sa, bufA);
                    int nb = ReadSome(sb2, bufB);
                    if (sa != null && na != nb) throw new InvalidDataException(L10n.T("复验失败：文件 #{0} ({1}) 长度不一致", (i), (fb.Name)));
                    if (nb <= 0) break;
                    sha.AppendData(bufB, 0, nb);
                    if (sa != null && !bufA.AsSpan(0, na).SequenceEqual(bufB.AsSpan(0, nb)))
                        throw new InvalidDataException(L10n.T("复验失败：非替换文件 #{0} ({1}) 与原件逐字节不一致", (i), (fb.Name)));
                    lenA += na; lenB += nb;
                    done += nb;
                    int cur = 82 + (int)(16.0 * done / total);
                    if (cur > lastPct) { lastPct = cur; pct?.Report(Math.Min(98, cur)); }
                }
                if ((sa != null && lenA != (long)fa.Size) || lenB != (long)fb.Size)
                    throw new InvalidDataException(L10n.T("复验失败：文件 #{0} ({1}) 解压长度不符", (i), (fb.Name)));
                if (!sha.GetHashAndReset().SequenceEqual(fb.Sha))
                    throw new InvalidDataException(L10n.T("复验失败：文件 #{0} ({1}) 全量 SHA-256 与记录摘要不符", (i), (fb.Name)));
            }
            log?.Report(L10n.T("复验通过：{0} 条文件记录全量 SHA-256 吻合，非替换区逐字节 0 DIFF", (a.Files.Count)));
        }

        private static int ReadSome(Stream s, byte[] buf)
        {
            int total = 0;
            while (total < buf.Length)
            {
                int n = s.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
    }
}
