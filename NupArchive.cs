// NUP v1 full archive reader / extractor / packer (native C#, streaming).
// Reference: NSP-Box-main/src/nup_format.py + switch-nup-repair/scripts/nup_unpack_dump.py + lz4blk.py.
// Key differences from NSP-Box 4.0.0:
//   * zstd extents are decoded as streaming (possibly multi-frame) zstd, validated by
//     the FILE record's uncompressed SHA-256; NSP-Box's single-frame assertion falsely
//     rejects real multi-frame extents (e.g. AoI CN FILE #3).
//   * codec 2 (LZ4B / raw LZ4 block) is supported for extraction.
// Source .nup is always opened read-only; pack writes to a .partial file and commits
// only after full verification.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using ZstdSharp;

namespace NupEditor
{
    public sealed class ArchiveProgress
    {
        public string Stage;
        public int Percent;
        public string Detail;
    }

    public sealed class ExtractOptions
    {
        public List<int> PackageIndexes;   // null = 全部 pkg
        public bool IncludeControl = true; // 导出 control/control.nacp 与 control/icon.jpg
        public bool SkipExefs = false;
        public bool SkipRomfs = false;
    }

    public sealed class PackOptions
    {
        public int Level = 3;              // 1=Fast 3=Balanced 9=Smaller
        public bool LargeRaw = true;       // >256 MiB 不压缩
        public bool Verify = true;         // 提交前全量复验
        public bool HomeDirectOrder = false; // 直装优先：按 HOME 单调顺序规划并禁止跨 title 共享 extent，避免 SeedSwap 回退

        // 内存态元数据覆盖：由「基础信息」页读取文件夹后传入，源文件夹保持只读不动。
        public List<NupArchive.PkgSpec> PkgSpecsOverride;  // 非 null 时替代 ReadFolderPackages 的结果
        public Dictionary<string, byte[]> FileOverrides;   // 文件绝对路径 -> 内存字节（仅覆盖已存在的树内文件）
    }

    public sealed class ArchiveResult
    {
        public string OutputPath;
        public long Size;
        public long SourceSize;
        public int Packages;
        public int Files;
        public int Duplicates;
        public bool HomeDirectVerified;
        public int HomeDirectExpandedFiles;
        public long HomeDirectExpandedBytes;
        public List<string> Lines = new List<string>();
    }

    public sealed class HomeDirectPreview
    {
        public bool NeedsReorder;
        public bool Monotonic;
        public int Packages;
        public int Files;
        public int SharedFiles;
        public long ExpandBytesUpper;
        public long RomfsBytes;
        public int Backwards;
        public long MaxGap;
        public string Summary;
    }

    public sealed class ArchivePkg
    {
        public int Index;
        public ulong TitleId;
        public uint Version;
        public byte Kind, Flags;
        public uint Root, Exefs, Romfs;
        public ulong MetaOffset;
        public uint MetaSize;
        public List<Tlv> Tlvs = new List<Tlv>();
        public Dictionary<string, int> Files = new Dictionary<string, int>(StringComparer.Ordinal); // posix path -> file index
        public List<string> Directories = new List<string>();

        public string KindName => Kind == 0 ? "base" : Kind == 1 ? "update" : Kind == 2 ? "addon"
                                : Kind == 3 ? "addon_update" : Kind == 4 ? "system" : "other";
        public string FolderPath => Kind == 0 ? "base"
            : Kind == 1 ? "updates/" + Version.ToString(CultureInfo.InvariantCulture)
            : Kind == 2 ? "dlc/" + TitleId.ToString("X16") + "/" + Version.ToString(CultureInfo.InvariantCulture)
            : KindName + "/" + TitleId.ToString("X16") + "/" + Version.ToString(CultureInfo.InvariantCulture);
    }

    public sealed class ArchiveFile
    {
        public int Index;
        public string Name;
        public ulong Size, Offset, Stored;
        public byte[] Sha;
        public byte Codec;                 // 0=raw 1=zstd 2=LZ4B/raw-LZ4
    }

    public sealed class NupArchive : IDisposable
    {
        public const uint None = 0xFFFFFFFF;
        private const int Block = 1 << 20;
        private const long LargeFile = 256L << 20;
        private const long MaxLz4Blob = 1L << 30;
        private const int MaxToc = 256 << 20;
        private const int MaxMeta = 32 << 20;
        private const int FingerprintLen = 64 * 1024;
        private const uint FileFlag = 0x80000000; // 构造期间标记文件子节点，最终映射到 dirs.Count + fileIndex
        private static readonly HashSet<string> WinReserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        private readonly FileStream _fs;
        private bool _disposed;

        public string Path { get; }
        public long Size { get; }
        public byte[] Uuid { get; private set; }
        public ulong BlobOffset { get; private set; }
        public List<ArchivePkg> Packages { get; } = new List<ArchivePkg>();
        public List<ArchiveFile> Files { get; } = new List<ArchiveFile>();
        public long UncompressedTotal { get; private set; }
        // 修复/替换 pkg 后 TOC 中可能残留不再从任何 root 可达的节点，SeedSwap 允许这种冗余。
        public int OrphanDirs { get; private set; }
        public int OrphanFiles { get; private set; }
        public int UnusedSlots { get; private set; }
        // 更新包等合法 NUP 会让多个目录的 child slot 指向同一条文件记录（去重复用）；目录节点仍不可共享。
        public int SharedFileNodes { get; private set; }

        private NupArchive(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            _fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Block, FileOptions.RandomAccess);
            Size = _fs.Length;
        }

        public static NupArchive Open(string path, CancellationToken ct = default)
        {
            var ar = new NupArchive(path);
            try { ar.Parse(ct); return ar; }
            catch { ar.Dispose(); throw; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _fs.Dispose();
        }

        private static void Check(CancellationToken ct)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(Lang.T("err.cancelled_op"));
        }

        private static void Require(bool cond, string msg)
        {
            if (!cond) throw new InvalidDataException(msg);
        }

        private static long Align(long n) => (n + 15) / 16 * 16;
        private static ulong Align(ulong n) => (n + 15) / 16 * 16;

        private static void SafeName(string name, bool root = false)
        {
            if (name == null) throw new InvalidDataException(Lang.T("err.empty_filename"));
            // SeedSwap 允许 root 目录为空名，也允许为 dump 文件夹名（如 "base" / "262144" / "0"）；
            // 非空根名只需满足与其他目录名相同的安全规则。
            if (root && name.Length == 0) return;
            if (name.Length == 0 || name == "." || name == ".." ||
                name.IndexOfAny(new[] { '/', '\\', '\0', '<', '>', '"', ':', '|', '?', '*' }) >= 0)
                throw new InvalidDataException(Lang.T("err.unsafe_filename") + name);
            if (name[name.Length - 1] == '.' || name[name.Length - 1] == ' ')
                throw new InvalidDataException(Lang.T("err.filename_trailing") + name);
            string stem = name.Split('.')[0].ToUpperInvariant();
            if (WinReserved.Contains(stem))
                throw new InvalidDataException(Lang.T("err.windows_reserved") + name);
        }

        private byte[] ReadAt(ulong off, int size)
        {
            Require(off <= (ulong)Size && size <= Size - (long)off, Lang.T("err.read_range"));
            _fs.Position = (long)off;
            var b = new byte[size];
            _fs.ReadExactly(b, 0, size);
            return b;
        }

        private void Parse(CancellationToken ct)
        {
            Check(ct);
            byte[] sb = ReadAt(0, 0x80);
            Require(Encoding.ASCII.GetString(sb, 0, 4) == "NUP\u0001", Lang.T("err.not_nup_v1_short"));
            ushort headerSize = BitConverter.ToUInt16(sb, 4);
            ushort version = BitConverter.ToUInt16(sb, 6);
            ulong tocOff = BitConverter.ToUInt64(sb, 0x08);
            ulong tocSize = BitConverter.ToUInt64(sb, 0x10);
            byte[] tocSha = sb.Skip(0x18).Take(0x20).ToArray();
            BlobOffset = BitConverter.ToUInt64(sb, 0x38);
            ulong fileSize = BitConverter.ToUInt64(sb, 0x40);
            uint pkgCount = BitConverter.ToUInt32(sb, 0x48);
            uint sbFlags = BitConverter.ToUInt32(sb, 0x4C);
            Uuid = sb.Skip(0x50).Take(0x10).ToArray();
            // TOC 通常紧跟 superblock（tocOff == headerSize），但也可位于文件末尾（tocOff == fileSize - tocSize），
            // SeedSwap 直接按 sb[0x08] 定位，不要求固定为 128。
            Require(headerSize >= 128 && version >= 1 && sbFlags == 0, Lang.T("err.bad_superblock"));
            for (int i = 0x60; i < 0x80; i++) Require(sb[i] == 0, Lang.T("err.sb_reserved"));
            Require(fileSize == (ulong)Size && tocSize >= 0x30 && tocSize <= MaxToc, Lang.T("err.size_toc_len"));
            Require(tocOff >= headerSize && tocOff <= fileSize - tocSize, Lang.T("err.toc_offset"));
            Require(BlobOffset % 16 == 0 && BlobOffset >= headerSize && BlobOffset <= fileSize, Lang.T("err.blob_offset"));
            Require(pkgCount > 0 && pkgCount <= 4096, Lang.T("err.pkg_count"));

            byte[] toc = ReadAt(tocOff, (int)tocSize);
            Require(Sha256(toc).SequenceEqual(tocSha), Lang.T("err.toc_sha"));
            Require(Encoding.ASCII.GetString(toc, 0, 4) == "TOC\u0001", Lang.T("err.toc_magic"));
            uint readPkgs = BitConverter.ToUInt32(toc, 4);
            uint dirCount = (uint)BitConverter.ToUInt64(toc, 8);
            uint fileCount = (uint)BitConverter.ToUInt64(toc, 16);
            uint poolOff = (uint)BitConverter.ToUInt64(toc, 24);
            uint poolSize = (uint)BitConverter.ToUInt64(toc, 32);
            Require(BitConverter.ToUInt64(toc, 40) == 0 && readPkgs == pkgCount, Lang.T("err.toc_header"));
            long arrays = 0x30L + (long)pkgCount * 0x40 + (long)dirCount * 0x18 + (long)fileCount * 0x50;
            Require(arrays <= poolOff && poolOff <= tocSize && poolSize <= tocSize - poolOff &&
                    (poolOff - arrays) % 4 == 0, Lang.T("err.toc_arrays"));
            int slots = (int)((poolOff - arrays) / 4);
            string pool = Encoding.UTF8.GetString(toc, (int)poolOff, (int)poolSize);
            string Name(uint off, uint len, bool root = false)
            {
                Require(off <= poolSize && len <= poolSize - off, Lang.T("err.name_pool_offset"));
                string s = pool.Substring((int)off, (int)len);
                SafeName(s, root);
                return s;
            }

            var regions = new List<(ulong Start, ulong End, string Tag)>();
            regions.Add((tocOff, tocOff + tocSize, "toc"));
            int at = 0x30;
            for (int i = 0; i < (int)pkgCount; i++)
            {
                Check(ct);
                int r = at + i * 0x40;
                ulong tid = BitConverter.ToUInt64(toc, r);
                uint root = BitConverter.ToUInt32(toc, r + 0x08);
                uint exefs = BitConverter.ToUInt32(toc, r + 0x0C);
                uint romfs = BitConverter.ToUInt32(toc, r + 0x10);
                uint ver = BitConverter.ToUInt32(toc, r + 0x14);
                byte kind = toc[r + 0x18], flags = toc[r + 0x19];
                Require(BitConverter.ToUInt16(toc, r + 0x1A) == 0 && BitConverter.ToUInt32(toc, r + 0x1C) == 0, Lang.T("err.pkg_reserved"));
                ulong metaOff = BitConverter.ToUInt64(toc, r + 0x20);
                uint metaSize = BitConverter.ToUInt32(toc, r + 0x28);
                Require(BitConverter.ToUInt64(toc, r + 0x30) == 0, Lang.T("err.pkg_reserved"));
                for (int k = 0x38; k < 0x40; k++) Require(toc[r + k] == 0, Lang.T("err.pkg_reserved"));
                Require(root < dirCount && (exefs == None || exefs < dirCount) && (romfs == None || romfs < dirCount), Lang.T("err.pkg_dir_index"));
                Require((metaOff == 0) == (metaSize == 0) && metaSize <= MaxMeta, Lang.T("err.pkg_meta_range"));
                if (metaSize > 0)
                {
                    Require(metaOff >= BlobOffset && metaSize <= fileSize - metaOff, Lang.T("err.pkg_meta_oob"));
                    regions.Add((metaOff, metaOff + metaSize, "meta" + i));
                }
                var pkg = new ArchivePkg
                {
                    Index = i, TitleId = tid, Version = ver, Kind = kind, Flags = flags,
                    Root = root, Exefs = exefs, Romfs = romfs, MetaOffset = metaOff, MetaSize = metaSize,
                    Tlvs = metaSize > 0 ? ReadTlvsFrom(metaOff, metaSize) : new List<Tlv>(),
                };
                Packages.Add(pkg);
            }
            ValidatePackages();
            Require(ComputeUuid(Packages).SequenceEqual(Uuid), Lang.T("err.uuid_check"));

            at += (int)pkgCount * 0x40;
            var dirs = new List<(string Name, uint First, uint Count)>();
            for (int i = 0; i < (int)dirCount; i++)
            {
                int r = at + i * 0x18;
                uint no = BitConverter.ToUInt32(toc, r), nl = BitConverter.ToUInt32(toc, r + 4);
                uint first = BitConverter.ToUInt32(toc, r + 8), count = BitConverter.ToUInt32(toc, r + 12);
                Require(BitConverter.ToUInt64(toc, r + 16) == 0, Lang.T("err.dir_reserved"));
                Require(first <= (uint)slots && count <= (uint)slots - first, Lang.T("err.dir_children_range"));
                dirs.Add((Name(no, nl, Packages.Any(p => p.Root == (uint)i)), first, count));
            }
            at += (int)dirCount * 0x18;
            var extentIds = new Dictionary<(ulong, ulong), (ulong Size, byte[] Sha, byte Codec)>();
            for (int i = 0; i < (int)fileCount; i++)
            {
                Check(ct);
                int r = at + i * 0x50;
                uint no = BitConverter.ToUInt32(toc, r), nl = BitConverter.ToUInt32(toc, r + 4);
                ulong size = BitConverter.ToUInt64(toc, r + 8);
                ulong off = BitConverter.ToUInt64(toc, r + 16);
                ulong stored = BitConverter.ToUInt64(toc, r + 24);
                byte[] sha = toc.Skip(r + 32).Take(0x20).ToArray();
                byte codec = toc[r + 64];
                Require(codec <= 2 && toc[r + 65] == 0 && BitConverter.ToUInt16(toc, r + 66) == 0, Lang.T("err.unknown_codec"));
                for (int k = r + 68; k < r + 80; k++) Require(toc[k] == 0, Lang.T("err.file_reserved"));
                if (size == 0)
                    Require(off == 0 && stored == 0 && codec == 0, Lang.T("err.empty_extent"));
                else
                {
                    // SeedSwap 不要求文件 extent 16 字节对齐（真实大包中大量 non-16 对齐的合法记录），
                    // 只要求落在 blob 区内且不越界；实际重叠由 regions 统一检查。
                    Require(off >= BlobOffset && stored > 0 && stored <= fileSize - off,
                        Lang.TF("err.file_extent_oob", i, off, stored, size, BlobOffset, fileSize));
                    Require(codec != 0 || stored == size, Lang.T("err.raw_len_mismatch"));
                    var key = (off, off + stored);
                    var props = (size, sha, codec);
                    Require(!extentIds.TryGetValue(key, out var existing) ||
                            (existing.Size == size && existing.Codec == codec && existing.Sha.AsSpan().SequenceEqual(sha)),
                            Lang.T("err.shared_extent_conflict"));
                    if (!extentIds.ContainsKey(key))
                    {
                        extentIds[key] = props;
                        regions.Add((off, off + stored, "file" + i));
                    }
                }
                Files.Add(new ArchiveFile { Index = i, Name = Name(no, nl), Size = size, Offset = off, Stored = stored, Sha = sha, Codec = codec });
                UncompressedTotal += (long)size;
            }
            at += (int)fileCount * 0x50;
            regions.Sort((a, b) => a.Start.CompareTo(b.Start));
            for (int i = 1; i < regions.Count; i++)
                Require(regions[i - 1].End <= regions[i].Start, Lang.T("err.overlap"));

            var children = new uint[slots];
            for (int i = 0; i < slots; i++) children[i] = BitConverter.ToUInt32(toc, at + i * 4);

            var usedDirs = new HashSet<int>();
            var fileRefs = new Dictionary<int, int>();
            var usedSlots = new HashSet<int>();
            foreach (var pkg in Packages)
            {
                Check(ct);
                var dirPaths = new Dictionary<int, string>();
                void Walk(int node, string prefix, int depth)
                {
                    Require(node < dirCount && usedDirs.Add(node) && depth < 256, Lang.T("err.dir_tree"));
                    string path = prefix.Length == 0 ? "" : prefix;
                    dirPaths[node] = path;
                    if (prefix.Length > 0) pkg.Directories.Add(prefix);
                    var (_, first, count) = dirs[node];
                    // SeedSwap 不要求子项按名称全局排序（真实包常见「先列子目录、再列文件」，
                    // 两组各自有序但合并后无序）；只须保证同一目录内无同名子项，避免解包路径冲突。
                    var seenLabels = new HashSet<string>(StringComparer.Ordinal);
                    for (uint s = first; s < first + count; s++)
                    {
                        Require(usedSlots.Add((int)s), Lang.T("err.children_overlap"));
                        uint child = children[s];
                        Require(child < dirCount + fileCount, Lang.T("err.child_id"));
                        string label = child < dirCount ? dirs[(int)child].Name : Files[(int)(child - dirCount)].Name;
                        SafeName(label);
                        Require(seenLabels.Add(label), Lang.T("err.duplicate_name") + label);
                        string childPath = prefix.Length == 0 ? label : prefix + "/" + label;
                        if (child < dirCount) Walk((int)child, childPath, depth + 1);
                        else
                        {
                            // SeedSwap 的 check_tree 在遍历完一个目录后释放文件节点标记，
                            // 因此同一条文件记录可被多个目录/多个 pkg 合法共享（更新包去重复用）。
                            int fi = (int)(child - dirCount);
                            fileRefs[fi] = fileRefs.TryGetValue(fi, out int n) ? n + 1 : 1;
                            pkg.Files[childPath] = fi;
                        }
                    }
                }
                Walk((int)pkg.Root, "", 0);
                if (pkg.Exefs != None) Require(dirPaths.TryGetValue((int)pkg.Exefs, out string e) && e == "exefs", Lang.T("err.pkg_exefs_mismatch"));
                if (pkg.Romfs != None) Require(dirPaths.TryGetValue((int)pkg.Romfs, out string r) && r == "romfs", Lang.T("err.pkg_romfs_mismatch"));
            }
            // SeedSwap 只从各 pkg 的 root 遍历目录树，不要求 TOC 中所有 dir/file 节点都被引用，
            // 也不要求 children 数组末尾没有预留空槽；修复/替换 pkg 后留下的旧节点属正常冗余。
            OrphanDirs = (int)dirCount - usedDirs.Count;
            OrphanFiles = (int)fileCount - fileRefs.Count;
            UnusedSlots = slots - usedSlots.Count;
            SharedFileNodes = fileRefs.Count(kv => kv.Value > 1);
        }

        private void ValidatePackages()
        {
            Require(Packages.Count > 0 && Packages.Count <= 4096, Lang.T("err.pkg_count_range"));
            // 不限制 kind=0 只有一个：§8.1 的 S2E 坏包就含有 04...X001 与误标为 04...X000
            // 的两个 kind=0，SeedSwap 按 title_id/exefs 选择 base 与 under；若在此拒绝，
            // 用户连只读诊断和 S2E under 命名空间修复都无法执行。归属仍由下方 AppIdentity 保证。
            var identities = new HashSet<(ulong, uint, byte)>();
            var basePkg = Packages.FirstOrDefault(p => p.Kind == 0);
            foreach (var p in Packages)
            {
                Require(p.TitleId > 0 && p.Kind < 5, Lang.T("err.pkg_identity"));
                Require(identities.Add((p.TitleId, p.Version, p.Kind)), Lang.T("err.pkg_identity_dup"));
                Require(p.Flags <= 1 && (p.Flags == 0 || p.Kind == 1), Lang.T("err.pkg_flags"));
                Require(p.Kind != 1 || p.Flags == (basePkg == null ? 1 : 0), Lang.T("err.update_standalone"));
                if (basePkg != null && (p.Kind == 1 || p.Kind == 2))
                    Require(AppIdentity(p.TitleId) == AppIdentity(basePkg.TitleId), Lang.T("err.update_base_mismatch"));
            }
        }

        // Normalize a pkg Title ID to its S1 application identity (low 13 bits cleared, 0x800 flag cleared).
        // Switch 2 Edition upgrade bases use the 04...X001 namespace while their DLC (and optional S1 under)
        // live in 01...X000 (SeedSwap nup.c / switch-nup-repair SKILL.md §8.1), so comparing raw high bits
        // wrongly rejects healthy S2E archives.
        private static ulong AppIdentity(ulong tid)
        {
            ulong norm = tid & ~0x800UL;
            if ((norm >> 56) == 0x04)
                norm = (norm & 0x00FFFFFFFFFFFFFFUL) | 0x0100000000000000UL;
            return norm & ~0x1FFFUL;
        }

        private static int CompareBytes(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
            }
            return a.Length.CompareTo(b.Length);
        }

        private List<Tlv> ReadTlvsFrom(ulong off, uint size)
        {
            byte[] mb = ReadAt(off, (int)size);
            var list = new List<Tlv>();
            int o = 0;
            while (o + 8 <= mb.Length)
            {
                ushort t = BitConverter.ToUInt16(mb, o);
                ushort res = BitConverter.ToUInt16(mb, o + 2);
                uint sz = BitConverter.ToUInt32(mb, o + 4);
                Require(res == 0 && sz <= mb.Length - o - 8, Lang.T("err.pkg_meta_tlv") + o);
                if (t == 0 && sz == 0) break;
                list.Add(new Tlv(t, mb.Skip(o + 8).Take((int)sz).ToArray()));
                o += 8 + (int)sz;
            }
            return list;
        }

        private static byte[] Sha256(byte[] data)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(data);
        }

        public static byte[] ComputeUuid(IEnumerable<ArchivePkg> pkgs)
        {
            using var ms = new MemoryStream();
            foreach (var p in pkgs)
            {
                ms.Write(BitConverter.GetBytes(p.TitleId));
                ms.Write(BitConverter.GetBytes(p.Version));
                ms.WriteByte(p.Kind);
            }
            return Sha256(ms.ToArray()).Take(0x10).ToArray();
        }

        // 只读打开单个文件的数据流（自动解码 codec 0/1/2；zstd 支持多帧）
        public Stream OpenFile(int index)
        {
            var f = Files[index];
            if (f.Size == 0) return new MemoryStream(Array.Empty<byte>(), false);
            var slice = new SliceStream(_fs, (long)f.Offset, (long)f.Stored);
            if (f.Codec == 0) return slice;
            if (f.Codec == 1)
            {
                try { return new DecompressionStream(slice, leaveOpen: false); }
                catch { slice.Dispose(); throw; }
            }
            slice.Dispose();
            Require(f.Stored <= MaxLz4Blob, Lang.T("err.lz4_extent_cache"));
            byte[] compressed = ReadAt(f.Offset, (int)f.Stored);
            byte[] raw = Lz4Decoder.DecompressRecord(compressed, (int)f.Size);
            return new MemoryStream(raw, false);
        }

        // 流式写出单个文件并逐字节校验解压后大小与 SHA-256
        public long CopyFileTo(int index, Stream destination, CancellationToken ct = default)
        {
            var f = Files[index];
            using var src = OpenFile(index);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buf = new byte[Block];
            long total = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                Check(ct);
                total += n;
                Require(total <= (long)f.Size, Lang.TF("err.decompressed_too_big", f.Name));
                sha.AppendData(buf, 0, n);
                destination.Write(buf, 0, n);
            }
            Require(total == (long)f.Size && sha.GetHashAndReset().SequenceEqual(f.Sha),
                Lang.TF("err.sha_or_size", f.Name));
            return total;
        }

        public void Verify(IProgress<ArchiveProgress> progress = null, CancellationToken ct = default)
        {
            var seen = new HashSet<(ulong, ulong)>();
            long done = 0;
            foreach (var f in Files)
            {
                Check(ct);
                if (f.Size == 0) continue;
                var key = (f.Offset, f.Stored);
                if (!seen.Add(key)) { done += (long)f.Size; continue; }
                CopyFileTo(f.Index, Stream.Null, ct);
                done += (long)f.Size;
                Report(progress, 80 + (int)(19.0 * done / Math.Max(1, UncompressedTotal)), Lang.T("log.full_check"), f.Name);
            }
            Report(progress, 99, Lang.T("log.full_check"), Lang.T("log.check_done"));
        }

        private static void Report(IProgress<ArchiveProgress> progress, int pct, string stage, string detail = null)
        {
            progress?.Report(new ArchiveProgress { Percent = Math.Max(0, Math.Min(100, pct)), Stage = stage, Detail = detail });
        }

        // ==================== 解包 ====================
        public static ArchiveResult Extract(string nupPath, string outDir, ExtractOptions opt = null,
            IProgress<ArchiveProgress> progress = null, CancellationToken ct = default)
        {
            opt ??= new ExtractOptions();
            string fullOut = System.IO.Path.GetFullPath(outDir);
            Require(!Directory.Exists(fullOut), Lang.T("msg.output_exists_unpack2"));
            string parent = System.IO.Path.GetDirectoryName(fullOut);
            Directory.CreateDirectory(parent);
            string stage = System.IO.Path.Combine(parent, "." + System.IO.Path.GetFileName(fullOut) + ".partial-" + Guid.NewGuid().ToString("N").Substring(0, 10));
            try
            {
                Report(progress, 1, Lang.T("log.parse_nup_structure"), nupPath);
                using var ar = Open(nupPath, ct);
                var selected = opt.PackageIndexes ?? Enumerable.Range(0, ar.Packages.Count).ToList();
                Require(selected.Count > 0 && selected.Distinct().Count() == selected.Count &&
                        selected.All(i => i >= 0 && i < ar.Packages.Count), Lang.T("err.pkg_select_invalid"));
                var chosen = selected.Select(i => ar.Packages[i]).ToList();
                Require(chosen.Select(p => p.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == chosen.Count,
                    Lang.T("err.pkg_path_conflict"));

                long total = 0;
                foreach (var p in chosen)
                    foreach (var kv in p.Files)
                    {
                        if (SkipByOption(kv.Key, opt)) continue;
                        total += (long)ar.Files[kv.Value].Size;
                    }
                CheckFreeSpace(parent, total + (32L << 20));

                Directory.CreateDirectory(stage);
                var manifest = new List<object>();
                long done = 0;
                int fileCount = 0;
                foreach (var pkg in chosen)
                {
                    Check(ct);
                    string rel = pkg.FolderPath;
                    string baseDir = System.IO.Path.Combine(stage, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(baseDir);
                    var collisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string item in pkg.Directories.Concat(pkg.Files.Keys))
                    {
                        foreach (string part in item.Split('/')) SafeName(part);
                        Require(collisions.Add(item), Lang.T("err.case_conflict") + item);
                    }
                    foreach (string dir in pkg.Directories.OrderBy(x => x.Length))
                    {
                        Check(ct);
                        Directory.CreateDirectory(System.IO.Path.Combine(baseDir, dir.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                    }
                    foreach (var kv in pkg.Files.OrderBy(x => x.Key, StringComparer.Ordinal))
                    {
                        Check(ct);
                        if (SkipByOption(kv.Key, opt)) continue;
                        string target = System.IO.Path.Combine(baseDir, kv.Key.Replace('/', System.IO.Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                        using (var outFile = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, Block))
                        {
                            long written = ar.CopyFileTo(kv.Value, outFile, ct);
                            outFile.Flush(true);
                            done += written;
                            fileCount++;
                            Report(progress, 2 + (int)(95.0 * done / Math.Max(1, total)), Lang.T("log.unpack_and_check"),
                                $"{rel}/{kv.Key} ({written / (1024.0 * 1024):F1} MiB)");
                        }
                    }
                    if (opt.IncludeControl)
                    {
                        ExportTlv(pkg, baseDir, "control/control.nacp", 0x0002, pkg.Files.Keys);
                        ExportTlv(pkg, baseDir, "control/icon.jpg", 0x0003, pkg.Files.Keys);
                    }
                    manifest.Add(new
                    {
                        path = rel,
                        title_id = pkg.TitleId.ToString("X16"),
                        version = pkg.Version,
                        kind = pkg.Kind,
                        flags = pkg.Flags,
                        metadata = pkg.Tlvs.Select(t => new object[] { t.Type, Convert.ToBase64String(t.Payload) }).ToArray(),
                    });
                }
                string manifestJson = JsonSerializer.Serialize(new { format = "NupEditor NUP extraction v1", packages = manifest },
                    new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(System.IO.Path.Combine(stage, "nup-manifest.json"), manifestJson, new UTF8Encoding(false));
                Directory.Move(stage, fullOut);
                stage = null;
                Report(progress, 100, Lang.T("log.unpack_done"), fullOut);
                return new ArchiveResult
                {
                    OutputPath = fullOut, Size = total, SourceSize = total,
                    Packages = chosen.Count, Files = fileCount,
                    Lines = new List<string>
                    {
                        Lang.T("log.unpack_done_header"),
                        Lang.TF("log.output_folder_line", fullOut),
                        Lang.TF("log.pkg_file_count_i", chosen.Count, fileCount, total.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", total / (1024.0 * 1024 * 1024))),
                        Lang.T("log.unpack_verify_ok"),
                        Lang.T("log.ok_unpack"),
                    },
                };
            }
            finally
            {
                if (stage != null && Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        private static bool SkipByOption(string path, ExtractOptions opt)
        {
            string top = path.Split('/')[0];
            return top == "exefs" && opt.SkipExefs || top == "romfs" && opt.SkipRomfs;
        }

        private static void ExportTlv(ArchivePkg pkg, string baseDir, string name, ushort type, IEnumerable<string> treePaths)
        {
            if (treePaths.Contains(name, StringComparer.Ordinal)) return;
            var t = pkg.Tlvs.FirstOrDefault(x => x.Type == type && x.Payload.Length > 0);
            if (t == null) return;
            string dest = System.IO.Path.Combine(baseDir, name.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
            File.WriteAllBytes(dest, t.Payload);
        }

        // ==================== 压制 ====================
        public static ArchiveResult Pack(string folder, string outputNup, PackOptions opt = null,
            IProgress<ArchiveProgress> progress = null, CancellationToken ct = default)
        {
            opt ??= new PackOptions();
            Require(opt.Level == 1 || opt.Level == 3 || opt.Level == 9, Lang.T("err.compression_level"));
            string fullIn = System.IO.Path.GetFullPath(folder);
            string fullOut = System.IO.Path.GetFullPath(outputNup);
            Require(Directory.Exists(fullIn), Lang.T("err.source_folder_missing") + fullIn);
            Require(fullOut.EndsWith(".nup", StringComparison.OrdinalIgnoreCase), Lang.T("err.output_must_nup"));
            Require(!File.Exists(fullOut), Lang.T("err.output_exists_pack2"));
            string outParent = System.IO.Path.GetDirectoryName(fullOut);
            Directory.CreateDirectory(outParent);
            string temp = System.IO.Path.Combine(outParent, "." + System.IO.Path.GetFileName(fullOut) + ".partial-" + Guid.NewGuid().ToString("N").Substring(0, 10));

            try
            {
                Report(progress, 1, Lang.T("log.scan_folder"), fullIn);
                var pkgSpecs = new List<PkgSpec>(opt.PkgSpecsOverride ?? ReadFolderPackages(fullIn));
                Require(pkgSpecs.Count > 0, Lang.T("err.no_packable_pkg"));
                if (opt.HomeDirectOrder)
                {
                    pkgSpecs = OrderForHomeDirect(pkgSpecs);
                    Report(progress, 1, Lang.T("log.home_direct_plan"), Lang.T("log.home_direct_plan_detail"));
                }

                // 构造目录树与名称池
                var pool = new MemoryStream();
                var nameMap = new Dictionary<string, (uint Off, uint Len)>(StringComparer.Ordinal);
                uint Intern(string name)
                {
                    byte[] b = Encoding.UTF8.GetBytes(name);
                    if (!nameMap.TryGetValue(name, out var v))
                    {
                        v = ((uint)pool.Length, (uint)b.Length);
                        nameMap[name] = v;
                        pool.Write(b, 0, b.Length);
                    }
                    return v.Off;
                }

                var dirs = new List<(uint NameOff, uint NameLen, int First, int Count)>();
                var files = new List<(uint NameOff, uint NameLen, string FullPath, ulong Size, ulong Off, ulong Stored, byte[] Sha, byte Codec, int PkgIndex)>();
                var children = new List<uint>();
                var roots = new List<int>();
                // 内存覆盖的数据源：仅用于「基础信息」页修改后的 control 文件，源文件夹本身不写入
                byte[] MemOf(string fullPath) =>
                    opt.FileOverrides != null && opt.FileOverrides.TryGetValue(fullPath, out var b) ? b : null;

                IEnumerable<(byte[] Buf, int Len)> Chunks(string fullPath, ulong size)
                {
                    var mem = MemOf(fullPath);
                    if (mem != null)
                    {
                        Check(ct);
                        yield return (mem, mem.Length);
                        yield break;
                    }
                    using var inp = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Block);
                    byte[] buf = new byte[Block];
                    long read = 0;
                    int n;
                    while ((n = inp.Read(buf, 0, buf.Length)) > 0)
                    {
                        Check(ct);
                        read += n;
                        Require(read <= (long)size, Lang.T("err.source_grew") + fullPath);
                        yield return (buf, n);
                    }
                    Require(read == (long)size, Lang.T("err.source_shrank") + fullPath);
                }

                for (int pi = 0; pi < pkgSpecs.Count; pi++)
                {
                    Check(ct);
                    var spec = pkgSpecs[pi];
                    string pkgDir = System.IO.Path.Combine(fullIn, spec.Rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    Require(Directory.Exists(pkgDir), Lang.T("err.pkg_folder_missing") + spec.Rel);
                    var tree = new Node { IsDir = true };
                    foreach (string d in Directory.EnumerateDirectories(pkgDir, "*", SearchOption.AllDirectories))
                    {
                        string rel = RelativePosix(pkgDir, d);
                        var node = tree;
                        foreach (string part in rel.Split('/')) { SafeName(part); node = node.GetOrAdd(part, true); }
                    }
                    foreach (string f in Directory.EnumerateFiles(pkgDir, "*", SearchOption.AllDirectories))
                    {
                        string rel = RelativePosix(pkgDir, f);
                        string[] parts = rel.Split('/');
                        foreach (string part in parts) SafeName(part);
                        var node = tree;
                        for (int k = 0; k < parts.Length - 1; k++) node = node.GetOrAdd(parts[k], true);
                        Require(!node.Children.ContainsKey(parts[parts.Length - 1]), Lang.T("err.duplicate_node") + rel);
                        var mem = MemOf(f);
                        node.Children[parts[parts.Length - 1]] = new Node
                        {
                            IsDir = false, FullPath = f,
                            Size = (ulong)(mem != null ? mem.Length : new FileInfo(f).Length),
                        };
                    }
                    roots.Add(Visit(tree, "", Intern, dirs, files, children, pi, ct));
                    spec.MetaBytes = PackTlvs(spec.Tlvs);
                    Require(spec.MetaBytes.Length <= MaxMeta, Lang.T("err.pkg_meta_too_big"));
                }
                // 目录总数为最终值后，再把文件子节点标记映射到 dirs.Count + fileIndex
                for (int k = 0; k < children.Count; k++)
                    if ((children[k] & FileFlag) != 0)
                        children[k] = (uint)dirs.Count + (children[k] & ~FileFlag);
                Require((ulong)(dirs.Count + files.Count) < None, Lang.T("err.node_count"));
                long poolOff = 0x30L + (long)pkgSpecs.Count * 0x40 + (long)dirs.Count * 0x18 + (long)files.Count * 0x50 + (long)children.Count * 4;
                int tocSize = (int)Align(poolOff + pool.Length);
                Require(tocSize <= MaxToc, Lang.T("err.toc_too_big"));
                ulong blobOff = Align(128UL + (ulong)tocSize);
                ulong totalRaw = (ulong)files.Sum(f => (long)f.Size);
                Require(blobOff + totalRaw <= ulong.MaxValue, Lang.T("err.archive_too_big"));
                CheckFreeSpace(outParent, (long)totalRaw + (long)blobOff + (32L << 20));
                int duplicates = 0;
                bool homeDirect = opt.HomeDirectOrder;
                int expandedFiles = 0;
                long expandedBytes = 0;
                if (homeDirect)
                {
                    var dry = CheckHomeDirectPlan(fullIn, pkgSpecs, files);
                    Require(dry.Ok, Lang.TF("err.home_direct_plan_failed", dry.Reason));
                    Report(progress, 2, Lang.T("log.home_direct_plan"), dry.Summary);
                }

                using (var outFile = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, Block))
                {
                    outFile.SetLength((long)blobOff);
                    outFile.Position = (long)blobOff;
                    var seen = new Dictionary<(byte[] Sha, ulong Size), (ulong Off, ulong Stored, byte Codec)>(
                        new TupleComparer());
                    // 直装优先：去重仅限同一 pkg 内，避免跨 title 共享同一物理块导致 HOME 目标倒退
                    var seenPkg = new Dictionary<(int Pkg, byte[] Sha, ulong Size), (ulong Off, ulong Stored, byte Codec)>();
                    var globalSeen = new HashSet<(byte[] Sha, ulong Size)>(new TupleComparer());
                    var prefixes = new HashSet<(ulong Size, string Fp)>();
                    long done = 0;

                    for (int i = 0; i < files.Count; i++)
                    {
                        Check(ct);
                        var entry = files[i];
                        var memEntry = MemOf(entry.FullPath);
                        string fp = Convert.ToHexString(memEntry != null
                            ? SHA256.HashData(memEntry.AsSpan(0, (int)Math.Min(entry.Size, (ulong)FingerprintLen)))
                            : Fingerprint(entry.FullPath, entry.Size));
                        var fkey = (entry.Size, fp);
                        byte[] fullSha = null;
                        if (entry.Size > 0 && prefixes.Contains(fkey))
                        {
                            fullSha = memEntry != null ? SHA256.HashData(memEntry)
                                : FullSha(entry.FullPath, ct, bytes => Report(progress, 3 + (int)(76.0 * (done + bytes) / Math.Max(1, (long)totalRaw)), Lang.T("log.check_duplicates"), entry.FullPath));
                            bool hit = homeDirect
                                ? seenPkg.TryGetValue((entry.PkgIndex, fullSha, entry.Size), out var ext)
                                : seen.TryGetValue((fullSha, entry.Size), out ext);
                            if (hit)
                            {
                                files[i] = (entry.NameOff, entry.NameLen, entry.FullPath, entry.Size, ext.Off, ext.Stored, fullSha, ext.Codec, entry.PkgIndex);
                                duplicates++;
                                done += (long)entry.Size;
                                continue;
                            }
                            if (homeDirect && globalSeen.Contains((fullSha, entry.Size)))
                            {
                                expandedFiles++;
                                expandedBytes += (long)entry.Size;
                            }
                        }
                        prefixes.Add(fkey);
                        if (entry.Size == 0)
                        {
                            files[i] = (entry.NameOff, entry.NameLen, entry.FullPath, 0, 0, 0, SHA256.HashData(Array.Empty<byte>()), 0, entry.PkgIndex);
                            continue;
                        }
                        ulong start = Align((ulong)outFile.Position);
                        long pad = (long)(start - (ulong)outFile.Position);
                        if (pad > 0) outFile.Write(new byte[pad], 0, (int)pad);
                        bool useZstd = !(opt.LargeRaw && entry.Size > LargeFile);
                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        long read = 0;
                        bool failed = false;
                        if (useZstd)
                        {
                            using (var cs = new CompressionStream(outFile, opt.Level, leaveOpen: true))
                            {
                                cs.SetPledgedSrcSize(entry.Size);
                                foreach (var (buf, n) in Chunks(entry.FullPath, entry.Size))
                                {
                                    read += n;
                                    sha.AppendData(buf, 0, n);
                                    try { cs.Write(buf, 0, n); }
                                    catch (ZstdException) { failed = true; }
                                    if (failed) break;
                                    Report(progress, 3 + (int)(76.0 * (done + read) / Math.Max(1, (long)totalRaw)), Lang.T("log.compress_file"), entry.FullPath);
                                    if (outFile.Position - (long)start >= (long)entry.Size) { failed = true; break; }
                                }
                                if (!failed)
                                {
                                    try { cs.Flush(); } catch (ZstdException) { failed = true; }
                                }
                            }
                        }
                        else
                        {
                            foreach (var (buf, n) in Chunks(entry.FullPath, entry.Size))
                            {
                                read += n;
                                sha.AppendData(buf, 0, n);
                                outFile.Write(buf, 0, n);
                                Report(progress, 3 + (int)(76.0 * (done + read) / Math.Max(1, (long)totalRaw)), Lang.T("log.store_file"), entry.FullPath);
                            }
                        }
                        Require(read == (long)entry.Size, Lang.T("err.source_shrank") + entry.FullPath);
                        byte[] digest = sha.GetHashAndReset();
                        if (fullSha != null) Require(digest.SequenceEqual(fullSha), Lang.T("err.source_changed_after_dedupe") + entry.FullPath);
                        ulong stored = (ulong)(outFile.Position - (long)start);
                        byte codec = useZstd && !failed && stored < entry.Size ? (byte)1 : (byte)0;
                        if (codec == 0)
                        {
                            outFile.Position = (long)start;
                            outFile.SetLength((long)start);
                            foreach (var (buf, n) in Chunks(entry.FullPath, entry.Size))
                            {
                                outFile.Write(buf, 0, n);
                                Report(progress, 3 + (int)(76.0 * (done + read) / Math.Max(1, (long)totalRaw)), Lang.T("log.fallback_raw"), entry.FullPath);
                            }
                            stored = entry.Size;
                        }
                        files[i] = (entry.NameOff, entry.NameLen, entry.FullPath, entry.Size, start, stored, digest, codec, entry.PkgIndex);
                        if (homeDirect) seenPkg[(entry.PkgIndex, digest, entry.Size)] = (start, stored, codec);
                        else seen[(digest, entry.Size)] = (start, stored, codec);
                        globalSeen.Add((digest, entry.Size));
                        done += (long)entry.Size;
                    }

                    var metas = new List<(ulong Off, uint Size)>();
                    foreach (var spec in pkgSpecs)
                    {
                        metas.Add(spec.MetaBytes.Length > 0 ? ((ulong)outFile.Position, (uint)spec.MetaBytes.Length) : (0, 0));
                        if (spec.MetaBytes.Length > 0) outFile.Write(spec.MetaBytes, 0, spec.MetaBytes.Length);
                    }
                    ulong end = (ulong)outFile.Position;

                    string poolText = Encoding.UTF8.GetString(pool.ToArray());
                    byte[] toc = BuildToc(pkgSpecs, roots, dirs, files, children, metas, (uint)poolOff, (uint)pool.Length, tocSize, poolText);
                    byte[] sb = BuildSuperBlock(toc, blobOff, end, pkgSpecs);
                    outFile.Position = 0;
                    outFile.Write(sb, 0, sb.Length);
                    outFile.Position = 128;
                    outFile.Write(toc, 0, toc.Length);
                    outFile.Flush(true);
                }

                Report(progress, 80, Lang.T("log.reverify_pack"), temp);
                if (opt.Verify)
                {
                    using var check = Open(temp, ct);
                    check.Verify(progress, ct);
                }
                bool homeDirectVerified = false;
                int homeBackwards = 0;
                long homeMaxGap = 0;
                if (homeDirect)
                {
                    Report(progress, 90, Lang.T("log.home_direct_verify"), Lang.T("log.home_direct_verify_detail"));
                    var est = NupHomeOrder.Estimate(temp, ct);
                    homeBackwards = est.OriginalBackwards;
                    homeMaxGap = est.OriginalMaxGap;
                    Require(est.OriginalMonotonic || est.TitleCount <= 1,
                        Lang.TF("err.home_direct_verify_failed", est.OriginalBackwards, est.OriginalMaxGap));
                    homeDirectVerified = true;
                }
                Check(ct);
                File.Move(temp, fullOut);
                temp = null;
                Report(progress, 100, Lang.T("log.pack_done"), fullOut);
                var lines = new List<string>
                {
                    Lang.T("log.pack_done_header"),
                    Lang.TF("log.output_file_line", fullOut),
                    Lang.TF("log.pack_size_line_i", new FileInfo(fullOut).Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), totalRaw.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
                    Lang.TF("log.pack_counts", pkgSpecs.Count, files.Count, duplicates),
                };
                if (homeDirect)
                {
                    lines.Add(Lang.TF("log.home_direct_lines", expandedFiles, expandedBytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)));
                    lines.Add(Lang.TF("log.home_direct_pass", homeBackwards, homeMaxGap));
                }
                lines.Add(opt.Verify ? Lang.T("log.pack_verify_ok") : Lang.T("log.pack_verify_skipped"));
                lines.Add(Lang.T("log.ok_pack"));
                return new ArchiveResult
                {
                    OutputPath = fullOut, Size = new FileInfo(fullOut).Length, SourceSize = (long)totalRaw,
                    Packages = pkgSpecs.Count, Files = files.Count, Duplicates = duplicates,
                    HomeDirectVerified = homeDirectVerified,
                    HomeDirectExpandedFiles = expandedFiles,
                    HomeDirectExpandedBytes = expandedBytes,
                    Lines = lines,
                };
            }
            finally
            {
                if (temp != null && File.Exists(temp)) File.Delete(temp);
            }
        }

        // 直装优先：按 SeedSwap nup_newest() 的角色与 DLC index 顺序排列 pkg，
        // 使 base 的全部 RomFS 块先于所有 add-on 写入，且 add-on 按 HOME 目标偏移升序。
        private static List<PkgSpec> OrderForHomeDirect(List<PkgSpec> specs)
        {
            var recs = specs.Select(s => new PkgRecord
            {
                TitleId = s.TitleId, Version = s.Version, Kind = s.Kind, Flags = s.Flags,
            }).ToList();
            var st = NupCore.AnalyzeMeta(recs, specs.Select(s => s.Tlvs));
            int baseIdx = st.PrimaryIndex >= 0 ? st.PrimaryIndex : 0;
            return specs.Select((s, i) => (Spec: s, Index: i))
                .OrderBy(x => x.Index == baseIdx ? 0 : x.Spec.Kind == 2 ? 1 : 2)
                .ThenBy(x => x.Spec.Kind == 2 ? (x.Spec.TitleId & 0xFFFUL) : 0UL)
                .ThenBy(x => x.Index)
                .Select(x => x.Spec).ToList();
        }

        // 写前纯规划预检（不读 payload）：按规划的物理写入顺序模拟 SeedSwap OrderedSink
        // 的 HOME 目标偏移单调性检查（4 MiB 分块、空洞 ≤4096）。写后还会用 NupHomeOrder.Estimate 复验真实 TOC。
        private static (bool Ok, string Reason, string Summary) CheckHomeDirectPlan(string folder,
            List<PkgSpec> specs,
            List<(uint NameOff, uint NameLen, string FullPath, ulong Size, ulong Off, ulong Stored, byte[] Sha, byte Codec, int PkgIndex)> files)
        {
            const ulong DataStart = 0x50;
            const long Chunk = 4L << 20;
            const long OrderedGap = 4096;
            ulong titleCursor = 0;
            ulong next = DataStart;
            int backwards = 0;
            long maxGap = 0;
            var rows = new List<string>();
            for (int pi = 0; pi < specs.Count; pi++)
            {
                string pkgDir = System.IO.Path.Combine(folder, specs[pi].Rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                ulong titleStart = titleCursor;
                ulong at = 0;
                foreach (var f in files)
                {
                    if (f.PkgIndex != pi || f.Size == 0) continue;
                    if (!RelativePosix(pkgDir, f.FullPath).StartsWith("romfs/", StringComparison.Ordinal)) continue;
                    at = Align(at);
                    ulong dst = titleStart + DataStart + at;
                    for (ulong p = 0; p < f.Size; p += (ulong)Chunk)
                    {
                        ulong d = dst + p;
                        ulong ln = Math.Min((ulong)Chunk, f.Size - p);
                        if (d < next) { backwards++; maxGap = Math.Max(maxGap, (long)(next - d)); }
                        else maxGap = Math.Max(maxGap, (long)(d - next));
                        next = Math.Max(next, d + ln);
                    }
                    at += f.Size;
                }
                titleCursor = Align(titleStart + at);
                rows.Add($"pkg{pi}[{specs[pi].Kind}] {specs[pi].Rel}");
            }
            bool ok = backwards == 0 && maxGap <= OrderedGap;
            return (ok, Lang.TF("log.home_direct_gap", backwards, maxGap, OrderedGap),
                Lang.TF("log.home_direct_order", string.Join(" → ", rows), backwards, maxGap));
        }

        // 压制前只读预分析：按默认压制规则（pkg 顺序 + 字典序 + 跨 pkg SHA 去重）
        // 在内存里模拟 HOME 目标偏移与 OrderedSink 单调预检，不写出任何文件。
        // 只读取每个文件前 64 KiB 指纹 + 重复候选的完整 SHA-256，秒级给出是否需要重组与增容上界。
        public static HomeDirectPreview PreviewHomeDirect(string folder, PackOptions opt = null,
            CancellationToken ct = default)
        {
            opt ??= new PackOptions();
            string fullIn = System.IO.Path.GetFullPath(folder);
            Require(Directory.Exists(fullIn), Lang.TF("err.source_folder_missing2", folder));
            var specs = new List<PkgSpec>(opt.PkgSpecsOverride ?? ReadFolderPackages(fullIn));
            var homeOrder = OrderForHomeDirect(specs);
            var origIndex = new Dictionary<PkgSpec, int>();
            for (int i = 0; i < specs.Count; i++) origIndex[specs[i]] = i;

            const ulong DataStart = 0x50;
            const long Chunk = 4L << 20;
            const long OrderedGap = 4096;
            var entries = new List<(int Pkg, string FullPath, ulong Size, byte[] Mem)>();
            for (int pi = 0; pi < specs.Count; pi++)
            {
                Check(ct);
                string romfs = System.IO.Path.Combine(fullIn, specs[pi].Rel.Replace('/', System.IO.Path.DirectorySeparatorChar), "romfs");
                if (!Directory.Exists(romfs)) continue;
                foreach (string f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories)
                             .OrderBy(x => x, StringComparer.Ordinal))
                {
                    Check(ct);
                    byte[] mem = opt.FileOverrides != null && opt.FileOverrides.TryGetValue(f, out var b) ? b : null;
                    ulong sz = mem != null ? (ulong)mem.Length : (ulong)new FileInfo(f).Length;
                    entries.Add((pi, f, sz, mem));
                }
            }

            var blockByFp = new Dictionary<(ulong Size, string Fp), int>();
            var blockFullSha = new Dictionary<int, byte[]>();
            var blockFirstEntry = new List<int>();
            var blockSize = new List<ulong>();
            var entryBlock = new int[entries.Count];
            for (int i = 0; i < entries.Count; i++)
            {
                Check(ct);
                var e = entries[i];
                if (e.Size == 0) { entryBlock[i] = -1; continue; }
                byte[] fp = e.Mem != null
                    ? SHA256.HashData(e.Mem.AsSpan(0, (int)Math.Min(e.Size, (ulong)FingerprintLen)))
                    : Fingerprint(e.FullPath, e.Size);
                var fk = (e.Size, Convert.ToHexString(fp));
                if (!blockByFp.TryGetValue(fk, out int bi))
                {
                    bi = blockSize.Count;
                    blockByFp[fk] = bi;
                    blockSize.Add(e.Size);
                    blockFirstEntry.Add(i);
                    entryBlock[i] = bi;
                    continue; // 首次出现：暂不读全量，仅当出现同指纹候选时才补算 SHA
                }
                byte[] fullSha = e.Mem != null ? SHA256.HashData(e.Mem) : FullSha(e.FullPath, ct, null);
                if (!blockFullSha.TryGetValue(bi, out var firstSha))
                {
                    var fe = entries[blockFirstEntry[bi]];
                    firstSha = fe.Mem != null ? SHA256.HashData(fe.Mem) : FullSha(fe.FullPath, ct, null);
                    blockFullSha[bi] = firstSha;
                }
                if (fullSha.AsSpan().SequenceEqual(firstSha)) entryBlock[i] = bi;
                else
                {
                    bi = blockSize.Count;
                    blockByFp[fk] = bi;
                    blockSize.Add(e.Size);
                    blockFirstEntry.Add(i);
                    blockFullSha[bi] = fullSha;
                    entryBlock[i] = bi;
                }
            }

            var foffByEntry = new ulong[entries.Count];
            var dstByEntry = new ulong[entries.Count];
            ulong titleCursor = 0;
            for (int oi = 0; oi < homeOrder.Count; oi++)
            {
                Check(ct);
                int pi = origIndex[homeOrder[oi]];
                var titleEntries = Enumerable.Range(0, entries.Count)
                    .Where(i => entries[i].Pkg == pi && entryBlock[i] >= 0)
                    .OrderBy(i => entryBlock[i]).ToList();
                var seenBlocks = new HashSet<int>();
                ulong at = 0;
                foreach (int i in titleEntries)
                {
                    if (!seenBlocks.Add(entryBlock[i])) continue;
                    at = Align(at);
                    foffByEntry[i] = at;
                    at += entries[i].Size;
                }
                foreach (int i in titleEntries) dstByEntry[i] = titleCursor + DataStart + foffByEntry[i];
                titleCursor = Align(titleCursor + at);
            }

            var uses = new List<(int Block, ulong Dst, ulong Size)>();
            for (int i = 0; i < entries.Count; i++)
                if (entryBlock[i] >= 0) uses.Add((entryBlock[i], dstByEntry[i], entries[i].Size));
            ulong next = DataStart;
            int backwards = 0;
            long maxGap = 0;
            foreach (var u in uses.OrderBy(x => x.Block).ThenBy(x => x.Dst))
            {
                Check(ct);
                for (ulong p = 0; p < u.Size; p += (ulong)Chunk)
                {
                    ulong d = u.Dst + p;
                    ulong ln = Math.Min((ulong)Chunk, u.Size - p);
                    if (d < next) { backwards++; maxGap = Math.Max(maxGap, (long)(next - d)); }
                    else maxGap = Math.Max(maxGap, (long)(d - next));
                    next = Math.Max(next, d + ln);
                }
            }
            int sharedFiles = 0;
            long expandUpper = 0;
            foreach (var g in uses.GroupBy(x => x.Block))
            {
                int distinctDst = g.Select(x => x.Dst).Distinct().Count();
                if (distinctDst <= 1) continue;
                sharedFiles += g.Count() - 1;
                expandUpper += (long)(distinctDst - 1) * (long)blockSize[g.Key];
            }
            bool monotonic = backwards == 0 && maxGap <= OrderedGap;
            bool needsReorder = homeOrder.Count > 1 && !monotonic;
            string summary = needsReorder
                ? Lang.TF("log.home_direct_preview_reorder", expandUpper >= 1_000_000_000 ? $"{expandUpper / 1e9:F2} GB" : $"{expandUpper / 1e6:F1} MB")
                : Lang.T("log.home_direct_preview_ok");
            return new HomeDirectPreview
            {
                NeedsReorder = needsReorder, Monotonic = monotonic, Packages = specs.Count,
                Files = entries.Count, SharedFiles = sharedFiles, ExpandBytesUpper = expandUpper,
                RomfsBytes = (long)entries.Sum(e => (long)e.Size),
                Backwards = backwards, MaxGap = maxGap, Summary = summary,
            };
        }

        private static byte[] PackTlvs(IEnumerable<Tlv> tlvs)
        {
            using var ms = new MemoryStream();
            foreach (var t in tlvs)
            {
                ms.Write(BitConverter.GetBytes(t.Type));
                ms.Write(BitConverter.GetBytes((ushort)0));
                ms.Write(BitConverter.GetBytes((uint)t.Payload.Length));
                ms.Write(t.Payload, 0, t.Payload.Length);
            }
            return ms.ToArray();
        }

        // 解包文件夹中的单个 pkg 描述（供首页读取/修改游戏信息与容器字段）
        public sealed class PkgSpec
        {
            public string Rel;
            public ulong TitleId;
            public uint Version;
            public byte Kind, Flags;
            public List<Tlv> Tlvs = new List<Tlv>();
            public byte[] MetaBytes;
        }

        public static List<PkgSpec> ReadFolderPackages(string root)
        {
            var result = new List<PkgSpec>();
            string manifestPath = System.IO.Path.Combine(root, "nup-manifest.json");
            if (File.Exists(manifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("packages", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        string rel = item.GetProperty("path").GetString();
                        var spec = new PkgSpec
                        {
                            Rel = rel,
                            TitleId = Convert.ToUInt64(item.GetProperty("title_id").GetString(), 16),
                            Version = item.TryGetProperty("version", out var v) ? v.GetUInt32() : 0,
                            Kind = item.TryGetProperty("kind", out var k) ? k.GetByte() : (byte)0,
                            Flags = item.TryGetProperty("flags", out var fl) ? fl.GetByte() : (byte)0,
                        };
                        if (item.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Array)
                            foreach (var m in meta.EnumerateArray())
                                spec.Tlvs.Add(new Tlv((ushort)m[0].GetInt32(), Convert.FromBase64String(m[1].GetString())));
                        result.Add(spec);
                    }
                }
                return result;
            }
            // 无 manifest 时按常见目录布局发现 pkg，并从 control/control.nacp 提取 meta
            string dumpInfo = System.IO.Path.Combine(root, "dump-info.json");
            ulong defTid = 0x0400000000000000UL;
            if (File.Exists(dumpInfo))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(dumpInfo, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("title_id", out var t))
                    if (ulong.TryParse(t.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed)) defTid = parsed;
            }
            foreach (string dir in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.Ordinal))
            {
                string name = System.IO.Path.GetFileName(dir);
                if (name == "control") continue;
                if (name == "base")
                    result.Add(new PkgSpec { Rel = "base", TitleId = defTid, Version = 0, Kind = 0 });
                else if (name == "updates")
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir).OrderBy(x => x, StringComparer.Ordinal))
                        if (uint.TryParse(System.IO.Path.GetFileName(sub), out uint ver))
                            result.Add(new PkgSpec { Rel = "updates/" + ver, TitleId = defTid | 0x800UL, Version = ver, Kind = 1 });
                }
                else if (name == "dlc")
                {
                    foreach (string tidDir in Directory.EnumerateDirectories(dir))
                        foreach (string verDir in Directory.EnumerateDirectories(tidDir))
                            if (ulong.TryParse(System.IO.Path.GetFileName(tidDir), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var tid) &&
                                uint.TryParse(System.IO.Path.GetFileName(verDir), out uint dlcVer))
                                result.Add(new PkgSpec { Rel = "dlc/" + System.IO.Path.GetFileName(tidDir) + "/" + dlcVer, TitleId = tid, Version = dlcVer, Kind = 2 });
                }
            }
            foreach (var spec in result)
            {
                string ctrl = System.IO.Path.Combine(root, spec.Rel.Replace('/', System.IO.Path.DirectorySeparatorChar), "control");
                string nacp = System.IO.Path.Combine(ctrl, "control.nacp");
                string icon = System.IO.Path.Combine(ctrl, "icon.jpg");
                // 兼容 NSP-Box 等把 control 放在文件夹根目录的布局
                if (spec.Rel == "base" && !File.Exists(nacp))
                    nacp = System.IO.Path.Combine(root, "control", "control.nacp");
                if (spec.Rel == "base" && !File.Exists(icon))
                    icon = System.IO.Path.Combine(root, "control", "icon.jpg");
                if (File.Exists(nacp)) spec.Tlvs.Add(new Tlv(0x0002, File.ReadAllBytes(nacp)));
                if (File.Exists(icon)) spec.Tlvs.Add(new Tlv(0x0003, File.ReadAllBytes(icon)));
            }
            return result;
        }

        private sealed class Node
        {
            public bool IsDir;
            public string FullPath;
            public ulong Size;
            public Dictionary<string, Node> Children = new Dictionary<string, Node>(StringComparer.Ordinal);
            public Node GetOrAdd(string name, bool isDir)
            {
                if (!Children.TryGetValue(name, out var n))
                {
                    n = new Node { IsDir = isDir };
                    Children[name] = n;
                }
                Require(n.IsDir == isDir, Lang.T("err.path_conflict") + name);
                return n;
            }
        }

        private static int Visit(Node node, string name, Func<string, uint> intern,
            List<(uint, uint, int, int)> dirs,
            List<(uint, uint, string, ulong, ulong, ulong, byte[], byte, int)> files,
            List<uint> children, int pkgIndex, CancellationToken ct)
        {
            Check(ct);
            int index = dirs.Count;
            dirs.Add((0, 0, 0, 0));
            int first = children.Count;
            var entries = node.Children.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            children.AddRange(new uint[entries.Count]);
            for (int k = 0; k < entries.Count; k++)
            {
                var kv = entries[k];
                if (kv.Value.IsDir)
                {
                    int sub = Visit(kv.Value, kv.Key, intern, dirs, files, children, pkgIndex, ct);
                    children[first + k] = (uint)sub;
                }
                else
                {
                    int fi = files.Count;
                    files.Add((intern(kv.Key), (uint)Encoding.UTF8.GetByteCount(kv.Key), kv.Value.FullPath, kv.Value.Size, 0, 0, null, 0, pkgIndex));
                    children[first + k] = FileFlag | (uint)fi;
                }
            }
            uint no = intern(name);
            dirs[index] = (no, (uint)Encoding.UTF8.GetByteCount(name), first, entries.Count);
            return index;
        }

        private static string RelativePosix(string baseDir, string full)
        {
            string rel = full.Substring(baseDir.Length).TrimStart(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return rel.Replace(System.IO.Path.DirectorySeparatorChar, '/');
        }

        private static byte[] Fingerprint(string path, ulong size)
        {
            int want = (int)Math.Min(size, (ulong)FingerprintLen);
            byte[] buf = new byte[want];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Block);
            fs.ReadExactly(buf, 0, want);
            return SHA256.HashData(buf);
        }

        private static byte[] FullSha(string path, CancellationToken ct, Action<long> onRead)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, Block);
            byte[] buf = new byte[Block];
            long total = 0, n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                Check(ct);
                sha.AppendData(buf, 0, (int)n);
                total += n;
                onRead?.Invoke(total);
            }
            return sha.GetHashAndReset();
        }

        private static void CheckFreeSpace(string dir, long needed)
        {
            try
            {
                var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(dir)));
                if (drive.IsReady && drive.AvailableFreeSpace < needed)
                    throw new InvalidOperationException(Lang.TF("err.disk_space_i", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}", needed / (1024.0 * 1024 * 1024)), string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}", drive.AvailableFreeSpace / (1024.0 * 1024 * 1024))));
            }
            catch (ArgumentException) { }
        }

        private static byte[] BuildToc(List<PkgSpec> specs, List<int> roots,
            List<(uint NameOff, uint NameLen, int First, int Count)> dirs,
            List<(uint NameOff, uint NameLen, string FullPath, ulong Size, ulong Off, ulong Stored, byte[] Sha, byte Codec, int PkgIndex)> files,
            List<uint> children, List<(ulong Off, uint Size)> metas, uint poolOff, uint poolSize, int tocSize, string pool)
        {
            var toc = new byte[tocSize];
            Encoding.ASCII.GetBytes("TOC\u0001").CopyTo(toc, 0);
            BitConverter.GetBytes((uint)specs.Count).CopyTo(toc, 4);
            BitConverter.GetBytes((uint)dirs.Count).CopyTo(toc, 8);
            BitConverter.GetBytes((ulong)files.Count).CopyTo(toc, 16);
            BitConverter.GetBytes((ulong)poolOff).CopyTo(toc, 24);
            BitConverter.GetBytes((ulong)poolSize).CopyTo(toc, 32);
            int at = 0x30;
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                int root = roots[i];
                uint exefs = None, romfs = None;
                var (_, _, first, count) = dirs[root];
                exefs = FindChildDir(dirs, children, pool, first, count, "exefs");
                romfs = FindChildDir(dirs, children, pool, first, count, "romfs");
                int r = at + i * 0x40;
                BitConverter.GetBytes(s.TitleId).CopyTo(toc, r);
                BitConverter.GetBytes((uint)root).CopyTo(toc, r + 0x08);
                BitConverter.GetBytes(exefs).CopyTo(toc, r + 0x0C);
                BitConverter.GetBytes(romfs).CopyTo(toc, r + 0x10);
                BitConverter.GetBytes(s.Version).CopyTo(toc, r + 0x14);
                toc[r + 0x18] = s.Kind;
                toc[r + 0x19] = s.Flags;
                BitConverter.GetBytes(metas[i].Off).CopyTo(toc, r + 0x20);
                BitConverter.GetBytes(metas[i].Size).CopyTo(toc, r + 0x28);
            }
            at += specs.Count * 0x40;
            for (int i = 0; i < dirs.Count; i++)
            {
                var d = dirs[i];
                BitConverter.GetBytes(d.NameOff).CopyTo(toc, at);
                BitConverter.GetBytes(d.NameLen).CopyTo(toc, at + 4);
                BitConverter.GetBytes((uint)d.First).CopyTo(toc, at + 8);
                BitConverter.GetBytes((uint)d.Count).CopyTo(toc, at + 12);
                at += 0x18;
            }
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                BitConverter.GetBytes(f.NameOff).CopyTo(toc, at);
                BitConverter.GetBytes(f.NameLen).CopyTo(toc, at + 4);
                BitConverter.GetBytes(f.Size).CopyTo(toc, at + 8);
                BitConverter.GetBytes(f.Off).CopyTo(toc, at + 16);
                BitConverter.GetBytes(f.Stored).CopyTo(toc, at + 24);
                f.Sha.CopyTo(toc, at + 32);
                toc[at + 64] = f.Codec;
                at += 0x50;
            }
            foreach (uint c in children)
            {
                BitConverter.GetBytes(c).CopyTo(toc, at);
                at += 4;
            }
            Encoding.UTF8.GetBytes(pool).CopyTo(toc, (int)poolOff);
            return toc;
        }

        private static uint FindChildDir(
            List<(uint NameOff, uint NameLen, int First, int Count)> dirs,
            List<uint> children, string pool, int first, int count, string target)
        {
            for (int k = 0; k < count; k++)
            {
                uint child = children[first + k];
                if (child >= dirs.Count) continue;
                var d = dirs[(int)child];
                if (d.NameLen == target.Length && pool.Substring((int)d.NameOff, (int)d.NameLen) == target)
                    return child;
            }
            return None;
        }

        private static byte[] BuildSuperBlock(byte[] toc, ulong blobOff, ulong fileSize, List<PkgSpec> specs)
        {
            var sb = new byte[0x80];
            Encoding.ASCII.GetBytes("NUP\u0001").CopyTo(sb, 0);
            BitConverter.GetBytes((ushort)0x80).CopyTo(sb, 4);
            BitConverter.GetBytes((ushort)1).CopyTo(sb, 6);
            BitConverter.GetBytes(128UL).CopyTo(sb, 0x08);
            BitConverter.GetBytes((ulong)toc.Length).CopyTo(sb, 0x10);
            Sha256(toc).CopyTo(sb, 0x18);
            BitConverter.GetBytes(blobOff).CopyTo(sb, 0x38);
            BitConverter.GetBytes(fileSize).CopyTo(sb, 0x40);
            BitConverter.GetBytes((uint)specs.Count).CopyTo(sb, 0x48);
            using var ms = new MemoryStream();
            foreach (var p in specs)
            {
                ms.Write(BitConverter.GetBytes(p.TitleId));
                ms.Write(BitConverter.GetBytes(p.Version));
                ms.WriteByte(p.Kind);
            }
            Array.Copy(Sha256(ms.ToArray()), 0, sb, 0x50, 0x10);
            return sb;
        }

        // 同一 NUP 常被多个 FILE 记录共享同一个 (offset, stored) extent
        private sealed class TupleComparer : IEqualityComparer<(byte[] Sha, ulong Size)>
        {
            public bool Equals((byte[] Sha, ulong Size) x, (byte[] Sha, ulong Size) y) =>
                x.Size == y.Size && x.Sha.AsSpan().SequenceEqual(y.Sha);
            public int GetHashCode((byte[] Sha, ulong Size) obj)
            {
                var hc = new HashCode();
                hc.Add(obj.Size);
                for (int i = 0; i < Math.Min(8, obj.Sha.Length); i++) hc.Add(obj.Sha[i]);
                return hc.ToHashCode();
            }
        }

        private sealed class SliceStream : Stream
        {
            private readonly Stream _inner;
            private long _left;
            public SliceStream(Stream inner, long offset, long length)
            {
                _inner = inner;
                _inner.Position = offset;
                _left = length;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _left;
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
                _left -= n;
                return n;
            }
            public override int Read(Span<byte> buffer)
            {
                int n = _inner.Read(buffer.Slice(0, (int)Math.Min(buffer.Length, _left)));
                _left -= n;
                return n;
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                // _inner 由 NupArchive 持有，SliceStream 不负责关闭
                base.Dispose(disposing);
            }
        }
    }

    // LZ4 block / Switch 2 LZ4B container decoder (ported from lz4blk.py), no external dependency.
    internal static class Lz4Decoder
    {
        private const int Lz4bBlock = 65536;

        public static byte[] DecompressRecord(byte[] src, int outSize)
        {
            if (src.Length >= 4 && src[0] == 'L' && src[1] == 'Z' && src[2] == '4' && src[3] == 'B')
                return DecompressLz4B(src, outSize);
            return DecompressBlock(src, outSize);
        }

        private static byte[] DecompressLz4B(byte[] blob, int outSize)
        {
            if (blob.Length < 0x18 || BitConverter.ToUInt32(blob, 4) != 0x10)
                throw new InvalidDataException(Lang.T("err.lz4b_header"));
            ulong count = BitConverter.ToUInt64(blob, 8);
            if (count == 0 || 0x10 + 8 * (count + 1) > (ulong)blob.Length)
                throw new InvalidDataException(Lang.T("err.lz4b_block_count") + count);
            var dst = new byte[outSize];
            int written = 0;
            for (ulong i = 0; i < count; i++)
            {
                ulong start = BitConverter.ToUInt64(blob, 0x10 + (int)(i * 8));
                ulong end = BitConverter.ToUInt64(blob, 0x10 + (int)((i + 1) * 8));
                int want = Math.Min(Lz4bBlock, outSize - written);
                if (want <= 0) break;
                if (end < start || end > (ulong)blob.Length) throw new InvalidDataException(Lang.T("err.lz4b_block_offset"));
                int len = (int)(end - start);
                if (len >= want)
                {
                    Array.Copy(blob, (int)start, dst, written, want);
                }
                else
                {
                    byte[] part = new byte[len];
                    Array.Copy(blob, (int)start, part, 0, len);
                    byte[] dec = DecompressBlock(part, want);
                    Array.Copy(dec, 0, dst, written, want);
                }
                written += want;
            }
            if (written != outSize) throw new InvalidDataException(Lang.TF("err.lz4b_decode", written, outSize));
            return dst;
        }

        private static byte[] DecompressBlock(byte[] src, int outSize)
        {
            var dst = new byte[outSize];
            int ip = 0, op = 0;
            while (ip < src.Length && op < outSize)
            {
                byte token = src[ip++];
                int lit = token >> 4;
                if (lit == 15)
                {
                    while (true)
                    {
                        if (ip >= src.Length) throw new InvalidDataException(Lang.T("err.lz4_literal_len"));
                        byte b = src[ip++];
                        lit += b;
                        if (b != 255) break;
                    }
                }
                if (lit > src.Length - ip || lit > outSize - op) throw new InvalidDataException(Lang.T("err.lz4_literal_oob"));
                Array.Copy(src, ip, dst, op, lit);
                ip += lit; op += lit;
                if (ip >= src.Length || op >= outSize) break;
                if (ip + 2 > src.Length) throw new InvalidDataException(Lang.T("err.lz4_match_offset_trunc"));
                int off = src[ip] | (src[ip + 1] << 8);
                ip += 2;
                if (off == 0 || off > op) throw new InvalidDataException(Lang.T("err.lz4_match_offset_invalid") + off);
                int ml = (token & 0x0F) + 4;
                if ((token & 0x0F) == 15)
                {
                    while (true)
                    {
                        if (ip >= src.Length) throw new InvalidDataException(Lang.T("err.lz4_match_len_trunc"));
                        byte b = src[ip++];
                        ml += b;
                        if (b != 255) break;
                    }
                }
                if (ml > outSize - op) throw new InvalidDataException(Lang.T("err.lz4_match_len_oob"));
                int match = op - off;
                for (int k = 0; k < ml; k++) dst[op + k] = dst[match + k];
                op += ml;
            }
            if (op != outSize) throw new InvalidDataException(Lang.TF("err.lz4_block_decode", op, outSize));
            return dst;
        }
    }
}
