// NUP v1 container reader/writer for the NupEditor GUI.
// Ported from switch-nup-repair/scripts/nup_inspect.py, nup_meta_set.py,
// nup_pkg_meta.py and nacp_tool.py. Only superblock / TOC / meta TLVs are
// touched; game payload blobs are never read or modified.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NupEditor
{
    public sealed class PkgRecord
    {
        public ulong TitleId;
        public uint Root, Exefs, Romfs, Version;
        public byte Kind, Flags;
        public ulong MetaOffset;
        public uint MetaSize;
        public int Rec; // offset of this record inside TOC
        public PkgRecord Clone() => (PkgRecord)MemberwiseClone();
    }

    public sealed class Tlv
    {
        public ushort Type;
        public byte[] Payload;
        public Tlv(ushort type, byte[] payload) { Type = type; Payload = payload; }
    }

    public sealed class NupInfo
    {
        public string Path;
        public long Size;
        public byte[] Sb;
        public byte[] Toc;
        public ulong TocOffset, TocSize, FileSize;
        public uint PkgCount;
        public byte[] Uuid;
        public List<PkgRecord> Pkgs = new List<PkgRecord>();
        public bool TocShaOk;
        public bool SizeOk;
    }

    public enum FieldKind { U8, U16, U32, U64, Str, Blob }

    public sealed class NacpFieldDef
    {
        public string Key;
        public string Label;
        public int Offset;
        public int Size;
        public FieldKind Kind;
        public string Note;
    }

    public static class NupCore
    {
        // 16 language slots, index matches the bit position in supported_languages.
        // 保留中文原文作为词条 key，按当前界面语言实时翻译，避免静态初始化时冻结语言。
        private static readonly string[] LangNamesZh =
        {
            "en-US 美式英语", "en-GB 英式英语", "ja 日语", "fr 法语",
            "de 德语", "es-419 拉美西语", "es 西语", "it 意大利语",
            "nl 荷兰语", "fr-CA 加拿大法语", "pt 葡萄牙语", "ru 俄语",
            "ko 韩语", "zh-TW 繁体中文", "zh-CN 简体中文", "pt-BR 巴西葡语",
        };
        public static string[] LangNames => Array.ConvertAll(LangNamesZh, s => L10n.T(s));

        // HOME 展示名优先顺序：随界面语言变化（英文界面优先英语槽 0/1，中文界面优先简中 14 / 繁中 13），
        // 其次其余有内容的语言槽。来自社区 PR #1 的改进，按当前 L10n.Lang 实时取值。
        private static readonly int[] LangPrefZh =
        {
            14, 13, 0, 1, 2, 3, 4, 12, 5, 6, 7, 8, 9, 10, 11, 15
        };
        private static readonly int[] LangPrefEn =
        {
            0, 1, 2, 3, 4, 12, 14, 13, 5, 6, 7, 8, 9, 10, 11, 15
        };
        public static int[] LanguagePreference => L10n.Lang == "en" ? LangPrefEn : LangPrefZh;

        // Complete NACP field table (offsets verified in references/nacp.md).
        // Label / Note 保存中文原文作为词条 key，展示与报错时按当前语言实时翻译。
        public static readonly NacpFieldDef[] NacpFields =
        {
            new NacpFieldDef { Key="isbn", Offset=0x3000, Size=0x25, Kind=FieldKind.Str, Label="ISBN", Note="多数真机包全 0" },
            new NacpFieldDef { Key="startup_user_account", Offset=0x3025, Size=1, Kind=FieldKind.U8, Label="启动时选用户", Note="0=None 1=Required（真机恒 1）" },
            new NacpFieldDef { Key="supported_languages", Offset=0x302C, Size=4, Kind=FieldKind.U32, Label="支持语言掩码", Note="16 位；建议用「语言」页勾选" },
            new NacpFieldDef { Key="video_capture", Offset=0x3035, Size=1, Kind=FieldKind.U8, Label="录像权限", Note="0=禁止 1=30s 2=60s" },
            new NacpFieldDef { Key="data_loss_confirmation", Offset=0x3036, Size=1, Kind=FieldKind.U8, Label="数据丢失确认", Note="真机恒 1" },
            new NacpFieldDef { Key="presence_group_id", Offset=0x3038, Size=8, Kind=FieldKind.U64, Label="Presence Group ID", Note="通常 = 自身 title id" },
            new NacpFieldDef { Key="age_ratings", Offset=0x3040, Size=0x20, Kind=FieldKind.Blob, Label="年龄分级(32B)", Note="32 个独立 u8（每地区 1 字节），FF=未分级；勿改，0x3060 起是 display_version" },
            new NacpFieldDef { Key="display_version", Offset=0x3060, Size=0x10, Kind=FieldKind.Str, Label="显示版本号", Note="HOME 显示的版本字符串" },
            new NacpFieldDef { Key="addon_content_base_id", Offset=0x3070, Size=8, Kind=FieldKind.U64, Label="DLC 基准 ID", Note="无 DLC 填 0" },
            new NacpFieldDef { Key="save_data_owner_id", Offset=0x3078, Size=8, Kind=FieldKind.U64, Label="存档所有者 ID", Note="通常 = 自身 title id" },
            new NacpFieldDef { Key="save_user", Offset=0x3080, Size=8, Kind=FieldKind.U64, Label="单用户存档上限", Note="字节数" },
            new NacpFieldDef { Key="save_journal", Offset=0x3088, Size=8, Kind=FieldKind.U64, Label="单用户存档日志", Note="字节数" },
            new NacpFieldDef { Key="device_save", Offset=0x3090, Size=8, Kind=FieldKind.U64, Label="设备存档上限", Note="字节数" },
            new NacpFieldDef { Key="device_journal", Offset=0x3098, Size=8, Kind=FieldKind.U64, Label="设备存档日志", Note="字节数" },
            new NacpFieldDef { Key="bcat", Offset=0x30A0, Size=8, Kind=FieldKind.U64, Label="BCAT 缓存", Note="字节数" },
            new NacpFieldDef { Key="save_user_max", Offset=0x3148, Size=8, Kind=FieldKind.U64, Label="单用户存档上限(max)", Note="字节数" },
            new NacpFieldDef { Key="save_journal_max", Offset=0x3150, Size=8, Kind=FieldKind.U64, Label="单用户存档日志(max)", Note="字节数" },
            new NacpFieldDef { Key="device_save_max", Offset=0x3158, Size=8, Kind=FieldKind.U64, Label="设备存档上限(max)", Note="字节数" },
            new NacpFieldDef { Key="device_journal_max", Offset=0x3160, Size=8, Kind=FieldKind.U64, Label="设备存档日志(max)", Note="字节数" },
            new NacpFieldDef { Key="temporary_storage", Offset=0x3168, Size=8, Kind=FieldKind.U64, Label="临时存储", Note="字节数" },
            new NacpFieldDef { Key="cache_storage", Offset=0x3170, Size=8, Kind=FieldKind.U64, Label="缓存存储", Note="字节数" },
            new NacpFieldDef { Key="cache_journal", Offset=0x3178, Size=8, Kind=FieldKind.U64, Label="缓存日志", Note="字节数" },
            new NacpFieldDef { Key="cache_max", Offset=0x3180, Size=8, Kind=FieldKind.U64, Label="缓存数据+日志(max)", Note="字节数" },
            new NacpFieldDef { Key="cache_index_max", Offset=0x3188, Size=2, Kind=FieldKind.U16, Label="缓存索引上限", Note="真机常见 16" },
        };
        public static string FieldLabel(NacpFieldDef f) => L10n.T(f.Label);
        public static string FieldNote(NacpFieldDef f) => L10n.T(f.Note);

        public static string GetFieldString(byte[] nacp, NacpFieldDef f)
        {
            if (nacp == null || nacp.Length < f.Offset + f.Size) return "";
            switch (f.Kind)
            {
                case FieldKind.U8: return "0x" + nacp[f.Offset].ToString("X2");
                case FieldKind.U16: return "0x" + U16(nacp, f.Offset).ToString("X4");
                case FieldKind.U32: return "0x" + U32(nacp, f.Offset).ToString("X8");
                case FieldKind.U64: return "0x" + U64(nacp, f.Offset).ToString("X16");
                case FieldKind.Str: return CStr(nacp, f.Offset, f.Size);
                case FieldKind.Blob: return BitConverter.ToString(nacp, f.Offset, f.Size).Replace("-", " ");
                default: return "";
            }
        }

        public static void SetFieldString(byte[] nacp, NacpFieldDef f, string val)
        {
            if (nacp == null || nacp.Length < f.Offset + f.Size) throw new InvalidDataException(L10n.T("NACP 缓冲区太短"));
            string v = (val ?? "").Trim();
            switch (f.Kind)
            {
                case FieldKind.U8:
                    nacp[f.Offset] = (byte)ParseNum(v, byte.MaxValue); break;
                case FieldKind.U16:
                    PutU16(nacp, f.Offset, (ushort)ParseNum(v, ushort.MaxValue)); break;
                case FieldKind.U32:
                    PutU32(nacp, f.Offset, (uint)ParseNum(v, uint.MaxValue)); break;
                case FieldKind.U64:
                    PutU64(nacp, f.Offset, ParseNum(v, ulong.MaxValue)); break;
                case FieldKind.Str:
                    byte[] sb = Encoding.UTF8.GetBytes(v);
                    if (sb.Length >= f.Size) throw new InvalidDataException(L10n.T("{0} 过长（上限 {1} 字节）", FieldLabel(f), (f.Size - 1)));
                    Array.Clear(nacp, f.Offset, f.Size);
                    sb.CopyTo(nacp, f.Offset);
                    break;
                case FieldKind.Blob:
                    string hex = v.Replace(" ", "").Replace("-", "");
                    if (hex.Length != f.Size * 2) throw new InvalidDataException(L10n.T("{0} 需要 {1} 位十六进制", FieldLabel(f), (f.Size * 2)));
                    byte[] raw = new byte[f.Size];
                    for (int i = 0; i < f.Size; i++) raw[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                    raw.CopyTo(nacp, f.Offset);
                    break;
            }
        }

        // 带 0x 前缀按十六进制，不带前缀按十进制（与界面提示一致）
        public static ulong ParseNum(string s, ulong max)
        {
            string v = s.Trim();
            ulong n = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToUInt64(v.Substring(2), 16)
                : Convert.ToUInt64(v, 10);
            if (n > max) throw new InvalidDataException(L10n.T("数值超出范围: {0}", (s)));
            return n;
        }

        public static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
        public static void PutU16(byte[] b, int o, ushort v) => BitConverter.GetBytes(v).CopyTo(b, o);
        public static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
        public static ulong U64(byte[] b, int o) => BitConverter.ToUInt64(b, o);
        public static void PutU32(byte[] b, int o, uint v) => BitConverter.GetBytes(v).CopyTo(b, o);
        public static void PutU64(byte[] b, int o, ulong v) => BitConverter.GetBytes(v).CopyTo(b, o);

        public static byte[] Sha256(byte[] data)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(data);
        }

        // Read-only inspection of the container. Never reads payload bytes.
        public static NupInfo Inspect(string path)
        {
            var info = new NupInfo { Path = path };
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            info.Size = fs.Length;
            var sb = new byte[0x80];
            fs.ReadExactly(sb, 0, sb.Length);
            if (!(sb[0] == 'N' && sb[1] == 'U' && sb[2] == 'P' && sb[3] == 1))
                throw new InvalidDataException(L10n.T("不是 NUP v1 文件（缺少 NUP\\x01 头）"));
            info.Sb = sb;
            info.TocOffset = U64(sb, 0x08);
            info.TocSize = U64(sb, 0x10);
            info.FileSize = U64(sb, 0x40);
            info.PkgCount = U32(sb, 0x48);
            info.Uuid = sb.Skip(0x50).Take(0x10).ToArray();
            info.SizeOk = (ulong)info.Size == info.FileSize;

            fs.Position = (long)info.TocOffset;
            var toc = new byte[(int)info.TocSize];
            fs.ReadExactly(toc, 0, toc.Length);
            info.Toc = toc;
            var wantSha = sb.Skip(0x18).Take(0x20).ToArray();
            info.TocShaOk = Sha256(toc).SequenceEqual(wantSha);

            int pkgAt = 0x30;
            for (int i = 0; i < info.PkgCount; i++)
            {
                int r = pkgAt + 0x40 * i;
                info.Pkgs.Add(new PkgRecord
                {
                    TitleId = U64(toc, r),
                    Root = U32(toc, r + 0x08),
                    Exefs = U32(toc, r + 0x0C),
                    Romfs = U32(toc, r + 0x10),
                    Version = U32(toc, r + 0x14),
                    Kind = toc[r + 0x18],
                    Flags = toc[r + 0x19],
                    MetaOffset = U64(toc, r + 0x20),
                    MetaSize = U32(toc, r + 0x28),
                    Rec = r,
                });
            }
            return info;
        }

        public static List<Tlv> ReadTlvs(string path, PkgRecord p)
        {
            var result = new List<Tlv>();
            if (p.MetaSize == 0) return result;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Position = (long)p.MetaOffset;
            var mb = new byte[p.MetaSize];
            fs.ReadExactly(mb, 0, mb.Length);
            int o = 0;
            while (o + 8 <= mb.Length)
            {
                ushort t = BitConverter.ToUInt16(mb, o);
                ushort reserved = BitConverter.ToUInt16(mb, o + 2);
                uint sz = BitConverter.ToUInt32(mb, o + 4);
                if (o + 8 + sz > mb.Length)
                    throw new InvalidDataException(L10n.T("损坏的 TLV @ {0}", (o)));
                if (t == 0 && sz == 0) break; // 原地覆写时的全 0 尾部填充，不是有效 TLV
                result.Add(new Tlv(t, mb.Skip(o + 8).Take((int)sz).ToArray()));
                o += 8 + (int)sz;
            }
            return result;
        }

        public static byte[] PackTlvs(IEnumerable<Tlv> tlvs)
        {
            using var ms = new MemoryStream();
            foreach (var t in tlvs)
            {
                ms.Write(BitConverter.GetBytes(t.Type));
                ms.Write(BitConverter.GetBytes((ushort)0));
                ms.Write(BitConverter.GetBytes((uint)t.Payload.Length));
                ms.Write(t.Payload);
            }
            return ms.ToArray();
        }

        public static void SetTlv(List<Tlv> tlvs, ushort type, byte[] payload)
        {
            foreach (var t in tlvs)
                if (t.Type == type) { t.Payload = payload; return; }
            tlvs.Add(new Tlv(type, payload));
        }

        // uuid = sha256( for each pkg: pack('<QIB', title_id, version, kind) )[:16]
        public static byte[] ComputeUuid(IEnumerable<PkgRecord> pkgs)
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

        public static string CStr(byte[] d, int off, int max)
        {
            int len = 0;
            while (len < max && off + len < d.Length && d[off + len] != 0) len++;
            return Encoding.UTF8.GetString(d, off, len);
        }

        // 逐行返回 NACP 摘要（无前导缩进），供日志按行输出与统一缩进
        public static List<string> DescribeNacpLines(byte[] nacp)
        {
            var lines = new List<string>();
            if (nacp == null || nacp.Length < 0x3070) { lines.Add(L10n.T("(无 NACP)")); return lines; }
            lines.Add(L10n.T("显示版本: {0}", (CStr(nacp, 0x3060, 0x10))));
            var titles = ReadNacpTitles(nacp);
            lines.Add(L10n.T("标题格式: ") + GetNacpTitleState(nacp) switch
            {
                NacpTitleState.Packed => "packed(zlib)",
                NacpTitleState.Plain => nacp[NacpTitlesFormat] == 1 ? "plain(0x3215=1)" : "plain",
                _ => L10n.T("packed 损坏"),
            });
            lines.Add(L10n.T("发行商[0]: {0}", (titles[0, 1])));
            if (nacp.Length >= 0x3080)
            {
                lines.Add(L10n.T("启动选用户={0} 录像={1} 数据确认={2} 语言掩码=0x{3}", (nacp[0x3025]), (nacp[0x3035]), (nacp[0x3036]), L10n.Fmt((U32(nacp, 0x302C)), "X4")));
                lines.Add($"presence=0x{U64(nacp, 0x3038):X16} addon_base=0x{U64(nacp, 0x3070):X16} save_owner=0x{U64(nacp, 0x3078):X16}");
            }
            int shown = 0;
            for (int i = 0; i < NacpPlainTitles && shown < 4; i++)
            {
                string name = titles[i, 0];
                if (!string.IsNullOrEmpty(name)) { lines.Add(L10n.T("名字[{0}]: {1}", (i), (name))); shown++; }
            }
            return lines;
        }

        public static string DescribeNacp(byte[] nacp)
            => "  " + string.Join("\n  ", DescribeNacpLines(nacp));

        public sealed class WriteOptions
        {
            public string NewName;          // game name written into all 16 NACP language slots
            public string NewPublisher;     // optional publisher (kept if null/empty)
            public string DisplayVersion;   // optional; kept from existing NACP if null
            public byte[] IconJpeg;         // TLV 0003 payload, or null to keep existing

            // Extended fields. null / empty means "do not change".
            public Dictionary<string, string> NacpOverrides; // NacpFieldDef.Key -> new value
            public string[] LangNames;                       // 16 entries; null entry = keep
            public string[] LangPublishers;                  // 16 entries; null entry = keep
            public uint? PkgVersion;                         // container version (HOME installed version)
            public ulong? PkgTitleId;
            public byte? PkgKind;
            public byte? PkgFlags;
            public int? TargetPkgIndex;                      // null / -1 = 自动按 SeedSwap 语义选择 newest

            // 语言页约束：勾选「支持」的语言必须有有效游戏名（发行商可留空）
            public bool EnforceSupportedLangNames;
            public uint? SupportedLanguages;                 // 最终生效的 supported_languages 掩码
            public string[] ExistingLangNames;               // 16 个语言槽的原始名字（未填新名字时的回退值）
        }

        public sealed class WriteResult
        {
            public string NewPath;
            public long NewSize;
            public string Summary;
            public List<string> SummaryLines = new List<string>();
        }

        // Build a fresh NACP (0x4000) with the given name in all 16 language slots.
        // Preserves important switches from a donor NACP if one exists (0002 TLV),
        // otherwise fills verified-safe defaults.
        public static byte[] BuildNacp(string name, string publisher, string displayVersion, byte[] donor)
        {
            const int NACP_SIZE = 0x4000;
            var b = new byte[NACP_SIZE];
            if (donor != null && donor.Length == NACP_SIZE)
                Array.Copy(donor, b, NACP_SIZE); // keep ratings / saves / flags from donor

            // 标题表可能是 packed（0x3215=1，raw deflate 压缩 32 槽）或明文（16 槽）。
            // null = 不改动（保留 donor 原有名字/发行商），避免只改图标/版本时把名字抹掉。
            bool packed = IsPackedNacp(donor);
            var titles = ReadNacpTitles(donor);
            int slots = packed ? NacpPackedTitles : NacpPlainTitles;
            if (name != null && Encoding.UTF8.GetByteCount(name) >= 0x200)
                throw new InvalidDataException(L10n.T("游戏名过长（上限 511 字节 UTF-8）"));
            if (publisher != null && Encoding.UTF8.GetByteCount(publisher) >= 0x100)
                throw new InvalidDataException(L10n.T("发行商过长（上限 255 字节 UTF-8）"));
            for (int i = 0; i < slots; i++)
            {
                if (name != null) titles[i, 0] = name;
                if (publisher != null) titles[i, 1] = publisher;
            }

            // verified-safe defaults (from nacp_tool.py synth + real NACP samples)
            if (donor == null || donor.Length != NACP_SIZE)
            {
                b[0x3025] = 1; // startup_user_account = Required
                b[0x3036] = 1; // data_loss_confirmation
                b[0x3035] = 2; // video_capture
                // 无 donor 时不盲开 0xFFFF：只声明实际有 name[i] 的语言位，
                // 避免 16 位全开但多数槽为空（HOME 空白/回退异常，见 skill §2 D / §7 #20）
                uint mask = 0;
                for (int i = 0; i < 16; i++)
                    if (!string.IsNullOrEmpty(titles[i, 0])) mask |= 1u << i;
                PutU32(b, 0x302C, mask);
                // presence / save owner filled by caller via program id below
            }
            if (!string.IsNullOrEmpty(displayVersion))
            {
                byte[] dv = Encoding.UTF8.GetBytes(displayVersion);
                if (dv.Length >= 0x10) throw new InvalidDataException(L10n.T("版本号过长（<16 字节）"));
                Array.Clear(b, 0x3060, 0x10);
                dv.CopyTo(b, 0x3060);
            }
            if (!WriteNacpTitles(b, titles, packed))
                throw new InvalidDataException(L10n.T("NACP 标题表写入失败（名称或发行商过长）"));
            return b;
        }

        // 校验单个 NACP 字段的新值；返回 null 表示合法，否则返回中文错误说明。
        // 只做「能安全写入且不会破坏 NACP 结构」的检查，不确定的字段只做类型/长度检查。
        public static string ValidateFieldValue(NacpFieldDef f, string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            string v = val.Trim();
            switch (f.Kind)
            {
                case FieldKind.U8:
                case FieldKind.U16:
                case FieldKind.U32:
                case FieldKind.U64:
                {
                    ulong max = f.Size == 1 ? byte.MaxValue
                              : f.Size == 2 ? ushort.MaxValue
                              : f.Size == 4 ? uint.MaxValue : ulong.MaxValue;
                    ulong n;
                    try { n = ParseNum(v, max); }
                    catch (Exception)
                    {
                        return L10n.T("{0}：数值格式无效或超出范围（请输入 0~{1} 的十进制，或 0x 前缀十六进制）", FieldLabel(f), (max));
                    }
                    switch (f.Key)
                    {
                        case "startup_user_account":
                            if (n > 1) return L10n.T("启动时选用户只能为 0(None) 或 1(Required)，真机恒为 1");
                            break;
                        case "video_capture":
                            if (n > 2) return L10n.T("录像权限只能为 0(禁止) / 1(30s) / 2(60s)");
                            break;
                        case "data_loss_confirmation":
                            if (n > 1) return L10n.T("数据丢失确认只能为 0 或 1，真机恒为 1");
                            break;
                        case "supported_languages":
                            if (n > 0xFFFF) return L10n.T("支持语言掩码只能 16 位（0x0000~0xFFFF），建议用「语言」页勾选");
                            break;
                    }
                    return null;
                }
                case FieldKind.Str:
                {
                    if (v.Contains('\0')) return L10n.T("{0}：不能包含 NUL 字符", FieldLabel(f));
                    int len = Encoding.UTF8.GetByteCount(v);
                    if (len >= f.Size) return L10n.T("{0}：过长（{1} 字节，上限 {2} 字节）", FieldLabel(f), (len), (f.Size - 1));
                    return null;
                }
                case FieldKind.Blob:
                {
                    string hex = v.Replace(" ", "").Replace("-", "");
                    if (hex.Length != f.Size * 2)
                        return L10n.T("{0}：需要 {1} 位十六进制（当前 {2} 位）", FieldLabel(f), (f.Size * 2), (hex.Length));
                    for (int i = 0; i < hex.Length; i++)
                        if (!Uri.IsHexDigit(hex[i]))
                            return L10n.T("{0}：包含非法十六进制字符 '{1}'", FieldLabel(f), (hex[i]));
                    return null;
                }
            }
            return null;
        }

        private static void CheckTextField(string what, string s, int maxBytes, List<string> errs)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (s.Contains('\0')) { errs.Add(L10n.T("{0}：不能包含 NUL 字符", (what))); return; }
            int len = Encoding.UTF8.GetByteCount(s);
            if (len >= maxBytes) errs.Add(L10n.T("{0}：过长（{1} 字节，上限 {2} 字节）", (what), (len), (maxBytes - 1)));
        }

        // 应用前统一校验所有新值，返回全部错误（空列表 = 通过）
        public static List<string> ValidateOptions(WriteOptions opt)
        {
            var errs = new List<string>();
            CheckTextField(L10n.T("游戏名"), opt.NewName, 0x200, errs);
            CheckTextField(L10n.T("发行商"), opt.NewPublisher, 0x100, errs);
            CheckTextField(L10n.T("显示版本号"), opt.DisplayVersion, 0x10, errs);
            if (opt.LangNames != null)
                for (int i = 0; i < opt.LangNames.Length; i++)
                    if (opt.LangNames[i] != null) CheckTextField(L10n.T("语言[{0}]名字", (i)), opt.LangNames[i], 0x200, errs);
            if (opt.LangPublishers != null)
                for (int i = 0; i < opt.LangPublishers.Length; i++)
                    if (opt.LangPublishers[i] != null) CheckTextField(L10n.T("语言[{0}]发行商", (i)), opt.LangPublishers[i], 0x100, errs);
            if (opt.NacpOverrides != null)
                foreach (var kv in opt.NacpOverrides)
                {
                    var def = NacpFields.FirstOrDefault(x => x.Key == kv.Key);
                    if (def == null) { errs.Add(L10n.T("未知 NACP 字段：{0}", (kv.Key))); continue; }
                    string err = ValidateFieldValue(def, kv.Value);
                    if (err != null) errs.Add(err);
                }
            // 勾选「支持」的语言必须有有效游戏名；发行商不要求
            if (opt.EnforceSupportedLangNames && opt.SupportedLanguages.HasValue)
            {
                uint mask = opt.SupportedLanguages.Value;
                var missing = new List<string>();
                for (int i = 0; i < 16; i++)
                {
                    if ((mask & (1u << i)) == 0) continue;
                    string tag = LangNames[i].Split(' ')[0];
                    string finalName = !string.IsNullOrWhiteSpace(opt.NewName) ? opt.NewName
                        : (opt.LangNames != null && i < opt.LangNames.Length && opt.LangNames[i] != null) ? opt.LangNames[i]
                        : (opt.ExistingLangNames != null && i < opt.ExistingLangNames.Length ? opt.ExistingLangNames[i] : null);
                    if (string.IsNullOrWhiteSpace(finalName) || finalName.Contains('\0'))
                        missing.Add(tag);
                    else if (Encoding.UTF8.GetByteCount(finalName) >= 0x200)
                        missing.Add(tag + L10n.T("(名字过长)"));
                }
                if (missing.Count > 0)
                    errs.Add(L10n.T("已勾选「支持」但缺少有效游戏名的语言：{0}。", (string.Join(L10n.T("、"), missing))) +
                             L10n.T("请填「新名字」（或在基础信息填统一游戏名），或取消这些语言的「支持」勾选；发行商可留空"));
            }
            return errs;
        }

        public sealed class WriteProgress
        {
            public int Percent;
            public string Message;
        }

        // 按 WriteOptions 就地修改目标 pkg 的 TLV 列表，返回最终 NACP。
        // NUP 写入与「解包文件夹压制」共用此函数，保证两种模式写入的游戏信息完全一致。
        public static byte[] ApplyMetaOptions(List<Tlv> tlvs, WriteOptions opt, byte[] donorNacp, string version, ulong pid)
        {
            byte[] nacp = BuildNacp(opt?.NewName, null, version, donorNacp);
            bool packed = IsPackedNacp(donorNacp);
            var titles = ReadNacpTitles(nacp);
            int slots = packed ? NacpPackedTitles : NacpPlainTitles;
            // identity fields when no donor
            if (donorNacp == null)
            {
                PutU64(nacp, 0x3038, pid);  // presence_group_id
                PutU64(nacp, 0x3078, pid);  // save_data_owner_id
                PutU64(nacp, 0x3070, pid + 0x1000); // addon_content_base_id
                PutU64(nacp, 0x3080, 256UL * 1024 * 1024);
                PutU64(nacp, 0x3088, 128UL * 1024 * 1024);
                PutU64(nacp, 0x3148, 256UL * 1024 * 1024);
                PutU64(nacp, 0x3150, 128UL * 1024 * 1024);
                PutU64(nacp, 0x3168, 128UL * 1024 * 1024);
                PutU64(nacp, 0x3170, 64UL * 1024 * 1024);
                PutU64(nacp, 0x3178, 16UL * 1024 * 1024);
                PutU64(nacp, 0x3180, 80UL * 1024 * 1024);
                BitConverter.GetBytes((ushort)16).CopyTo(nacp, 0x3188);
            }

            // Per-language names override the uniform name first.
            if (opt?.LangNames != null)
            {
                for (int i = 0; i < 16 && i < slots && i < opt.LangNames.Length; i++)
                {
                    if (opt.LangNames[i] == null) continue;
                    if (Encoding.UTF8.GetByteCount(opt.LangNames[i]) >= 0x200)
                        throw new InvalidDataException(L10n.T("语言 {0} 名字过长（上限 511 字节）", (i)));
                    titles[i, 0] = opt.LangNames[i];
                }
            }

            // 发行商按语言槽存放：统一发行商只写入「有游戏名」的槽，无名字槽清空发行商，
            // 避免 16 行全填同一个厂商（与「勾选支持的语言必须有名、厂商可留空」一致）。
            if (opt?.NewPublisher != null || opt?.NewName != null || opt?.LangNames != null)
            {
                if (opt?.NewPublisher != null && Encoding.UTF8.GetByteCount(opt.NewPublisher) >= 0x100)
                    throw new InvalidDataException(L10n.T("发行商过长（上限 255 字节 UTF-8）"));
                for (int i = 0; i < slots; i++)
                {
                    if (string.IsNullOrEmpty(titles[i, 0])) { titles[i, 1] = ""; continue; }
                    if (opt?.NewPublisher != null) titles[i, 1] = opt.NewPublisher;
                }
            }

            // Per-language publisher overrides last.
            if (opt?.LangPublishers != null)
            {
                for (int i = 0; i < 16 && i < slots && i < opt.LangPublishers.Length; i++)
                {
                    if (opt.LangPublishers[i] == null) continue;
                    if (Encoding.UTF8.GetByteCount(opt.LangPublishers[i]) >= 0x100)
                        throw new InvalidDataException(L10n.T("语言 {0} 发行商过长（上限 255 字节）", (i)));
                    titles[i, 1] = opt.LangPublishers[i];
                }
            }

            // Arbitrary NACP field overrides (ISBN, switches, IDs, quotas, ratings...)
            if (opt?.NacpOverrides != null)
            {
                foreach (var kv in opt.NacpOverrides)
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    var def = NacpFields.FirstOrDefault(f => f.Key == kv.Key);
                    if (def == null) throw new InvalidDataException(L10n.T("未知 NACP 字段: {0}", (kv.Key)));
                    SetFieldString(nacp, def, kv.Value);
                }
            }

            if (!WriteNacpTitles(nacp, titles, packed))
                throw new InvalidDataException(L10n.T("NACP 标题表写入失败（名称或发行商过长）"));

            SetTlv(tlvs, 0x0002, nacp);
            SetTlv(tlvs, 0x0004, Encoding.UTF8.GetBytes(version));
            if (!string.IsNullOrEmpty(opt?.NewPublisher))
                SetTlv(tlvs, 0x0006, Encoding.UTF8.GetBytes(opt.NewPublisher));
            if (opt?.IconJpeg != null)
                SetTlv(tlvs, 0x0003, opt.IconJpeg);

            // 同步目标 pkg 内的 TLV 0005/0009/0010：SeedSwap 用它们填 NACP 空名称槽与图标，
            // 不同步的话 base 的旧 0005 或目标 pkg 的旧本地化条目会让 HOME 仍显示旧名/旧图。
            bool nameChanged = opt?.NewName != null || opt?.LangNames != null || opt?.LangPublishers != null
                            || opt?.NacpOverrides != null && opt.NacpOverrides.ContainsKey("supported_languages");
            if (nameChanged)
            {
                string uniform = opt?.NewName;
                if (string.IsNullOrEmpty(uniform) && opt?.LangNames != null)
                    foreach (int slot in LanguagePreference)
                        if (slot < opt.LangNames.Length && !string.IsNullOrEmpty(opt.LangNames[slot]))
                        { uniform = opt.LangNames[slot]; break; }
                if (string.IsNullOrEmpty(uniform)) uniform = titles[0, 0].Trim();
                if (!string.IsNullOrEmpty(uniform)) SetTlv(tlvs, 0x0005, Encoding.UTF8.GetBytes(uniform));

                var locNames = tlvs.FirstOrDefault(t => t.Type == 0x0009);
                if (locNames != null)
                {
                    var entries = ParseLocalized(locNames.Payload);
                    bool changed = false;
                    foreach (var e in entries)
                    {
                        int slot = LocalizedSlot(e.Tag);
                        if (slot < 0 || slot >= 16) continue;
                        string n = titles[slot, 0].Trim();
                        if (!string.IsNullOrEmpty(n)) { e.Value = Encoding.UTF8.GetBytes(n); changed = true; }
                    }
                    if (changed) locNames.Payload = PackLocalized(entries);
                }
            }
            if (opt?.IconJpeg != null)
            {
                var locIcons = tlvs.FirstOrDefault(t => t.Type == 0x0010);
                if (locIcons != null)
                {
                    var entries = ParseLocalized(locIcons.Payload);
                    foreach (var e in entries) e.Value = opt.IconJpeg;
                    locIcons.Payload = PackLocalized(entries);
                }
            }
            return nacp;
        }

        // 写入元数据：dstPath != srcPath 时输出新文件（原件只读）；dstPath == srcPath 时原地修改原文件。
        // 原地修改仅重写 meta / TOC / superblock，游戏 payload 不修改；superblock 最后写入作为提交点。
        // pkgIndex < 0 / opt.TargetPkgIndex == null => 自动选择 SeedSwap 语义下的 newest（无 update 则 base）。
        public static WriteResult WriteFile(string srcPath, string dstPath, int pkgIndex, WriteOptions opt,
            IProgress<string> progress, IProgress<WriteProgress> progressPct = null,
            CancellationToken ct = default)
        {
            void Report(int percent, string message) =>
                progressPct?.Report(new WriteProgress { Percent = percent, Message = message });
            bool inPlaceWrite = string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase);

            var errs = ValidateOptions(opt);
            if (errs.Count > 0)
                throw new InvalidDataException(L10n.T("新值校验失败：\n - ") + string.Join("\n - ", errs));

            Report(2, L10n.T("读取 superblock / TOC…"));
            var info = Inspect(srcPath);
            if (!info.SizeOk) throw new InvalidDataException(L10n.T("sb.file_size 与真实文件大小不符，请先修复原包"));
            if (!info.TocShaOk) throw new InvalidDataException(L10n.T("TOC SHA256 校验失败，请先修复原包"));

            progress?.Report(L10n.T("分析 NUP 结构（全部 pkg / 角色 / meta TLV）…"));
            Report(8, L10n.T("分析全部 pkg 结构与角色…"));
            var st = Analyze(info, srcPath);
            int target = opt?.TargetPkgIndex ?? pkgIndex;
            if (target < 0) target = st.PrimaryIndex;
            if (target < 0 || target >= info.Pkgs.Count) throw new ArgumentOutOfRangeException(nameof(pkgIndex));
            var p = info.Pkgs[target];
            var tp = st.Pkgs[target];
            var resolved = Resolve(st);

            // donor NACP 取「有效来源」(newest → base)，而非目标 pkg 自身的 TLV 0002：
            // 这样 newest 没有 NACP 但 base 有时，年龄分级/存档配额/ID 不会丢。
            var tlvs = tp.Tlvs.Select(t => new Tlv(t.Type, (byte[])t.Payload.Clone())).ToList();
            // 部分 kaidumpz 导出把 NPDM（"META" 头）放在 TLV 0000 而非标准的 TLV 0001。
            // SeedSwap 1.13.0 的 field() 见到 TLV 0000 为 "META" 会启用 from_zero 偏移，
            // 把所有字段编号减一读取：HOME 名称读 TLV 0004（版本号）、图标读 TLV 0002（NACP），
            // 表现为「游戏名变成 1.2.1、无图标」。输出时统一规范化为 TLV 0001 即可对齐标准布局。
            int zeroNpdm = tlvs.FindIndex(t => IsNpdmPayload(t.Payload));
            if (zeroNpdm >= 0 && !tlvs.Any(t => t.Type == 0x0001))
            {
                tlvs[zeroNpdm] = new Tlv(0x0001, tlvs[zeroNpdm].Payload);
                progress?.Report(L10n.T("检测到 NPDM 位于 TLV 0000（非标准 0-based 布局），输出时规范化为 TLV 0001…"));
            }
            byte[] donorNacp = resolved.Nacp;
            string donorInfo = resolved.NacpSource;
            string version = opt?.DisplayVersion;
            if (!IsValidDisplayVersion(version)) version = tp.VersionText;
            if (!IsValidDisplayVersion(version)) version = resolved.DisplayVersion;
            if (!IsValidDisplayVersion(version)) version = donorNacp != null ? CStr(donorNacp, 0x3060, 0x10).Trim() : "";
            if (!IsValidDisplayVersion(version)) version = "1.0.0";

            progress?.Report(L10n.T("写入目标 pkg{0}（{1}），donor NACP={2}…", (target), (tp.Role), (donorInfo)));
            ulong pid = opt?.PkgTitleId ?? p.TitleId;
            byte[] nacp = ApplyMetaOptions(tlvs, opt, donorNacp, version, pid);

            byte[] meta = PackTlvs(tlvs);
            bool inplace = meta.Length <= p.MetaSize;
            ulong newOff = inplace ? p.MetaOffset : ((ulong)info.Size + 15) / 16 * 16;
            ulong newFileSize = inplace ? (ulong)info.Size : newOff + (ulong)meta.Length;
            Report(15, inPlaceWrite ? L10n.T("元数据构造完成，准备原地写入…") : L10n.T("元数据构造完成，准备复制原文件…"));

            if (!inPlaceWrite)
            {
                progress?.Report(L10n.T("复制原文件到新文件（{0} GB）…", L10n.Fmt((info.Size / (1024.0 * 1024 * 1024)), "F1")));
                // Copy original file to destination using a large buffer (source untouched),
                // reporting real byte-level progress (15% -> 88%).
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dstPath)));
                using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
                using (var dst = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    long total = src.Length;
                    byte[] buf = new byte[1 << 20];
                    long copied = 0;
                    int lastPct = -1;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = src.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        dst.Write(buf, 0, n);
                        copied += n;
                        int cur = 15 + (int)(73.0 * copied / Math.Max(1, total));
                        if (cur != lastPct)
                        {
                            lastPct = cur;
                            Report(cur, L10n.T("复制原文件 {0} / {1} GB", L10n.Fmt((copied / (1024.0 * 1024 * 1024)), "F1"), L10n.Fmt((total / (1024.0 * 1024 * 1024)), "F1")));
                        }
                    }
                    dst.Flush(true);
                }
            }
            else
            {
                progress?.Report(L10n.T("原地修改模式：跳过整包复制，仅重写 meta / TOC / superblock…"));
                Report(50, L10n.T("原地修改模式，无需复制整包…"));
                Report(80, L10n.T("准备写入 meta / TOC / superblock…"));
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(L10n.T("写入 meta（{0} 字节，{1}）…", (meta.Length), ((inplace ? L10n.T("原地") : L10n.T("文件尾追加")))));
            Report(90, L10n.T("写入 meta / TOC / superblock…"));
            var toc = (byte[])info.Toc.Clone();
            var sb = (byte[])info.Sb.Clone();

            // Container (pkg record) overrides — always recompute UUID from the final values.
            var pkgsForUuid = info.Pkgs.Select(x => x.Clone()).ToList();
            var pp = pkgsForUuid[target];
            if (opt?.PkgTitleId.HasValue == true) pp.TitleId = opt.PkgTitleId.Value;
            if (opt?.PkgVersion.HasValue == true) pp.Version = opt.PkgVersion.Value;
            if (opt?.PkgKind.HasValue == true) pp.Kind = opt.PkgKind.Value;
            if (opt?.PkgFlags.HasValue == true) pp.Flags = opt.PkgFlags.Value;
            PutU64(toc, p.Rec + 0x00, pp.TitleId);
            PutU32(toc, p.Rec + 0x14, pp.Version);
            toc[p.Rec + 0x18] = pp.Kind;
            toc[p.Rec + 0x19] = pp.Flags;
            PutU64(toc, p.Rec + 0x20, newOff);
            PutU32(toc, p.Rec + 0x28, (uint)meta.Length);
            if (!inplace) PutU64(sb, 0x40, newFileSize);
            var newSha = Sha256(toc);
            newSha.CopyTo(sb, 0x18);
            byte[] newUuid = ComputeUuid(pkgsForUuid);
            newUuid.CopyTo(sb, 0x50);

            using (var f = new FileStream(dstPath, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 20))
            {
                if (!inplace && inPlaceWrite && newOff > (ulong)info.Size)
                {
                    f.Position = info.Size;
                    long gap = (long)(newOff - (ulong)info.Size);
                    byte[] zeros = new byte[1 << 16];
                    while (gap > 0)
                    {
                        int n = (int)Math.Min(gap, zeros.Length);
                        f.Write(zeros, 0, n);
                        gap -= n;
                    }
                }
                f.Position = (long)newOff;
                f.Write(meta);
                if (inplace)
                {
                    int pad = (int)p.MetaSize - meta.Length;
                    if (pad > 0) f.Write(new byte[pad]);
                }
                f.Flush(true);
                f.Position = (long)info.TocOffset;
                f.Write(toc);
                f.Flush(true);
                // superblock 最后写入：TOC SHA / file_size / UUID 在此一次性提交
                f.Position = 0;
                f.Write(sb);
                f.Flush(true);
            }

            progress?.Report(L10n.T("重新打开校验…"));
            Report(95, L10n.T("重新打开输出并校验 TOC / UUID / TLV…"));
            var check = Inspect(dstPath);
            if (!check.TocShaOk || !check.SizeOk)
                throw new InvalidDataException(L10n.T("写入后校验失败（TOC SHA 或文件大小不一致）"));
            if (!check.Uuid.SequenceEqual(newUuid))
                throw new InvalidDataException(L10n.T("写入后 UUID 与重算值不一致"));
            // 确认 TOC 中只有目标 pkg 记录发生变化（dir/file/payload 记录未修改）
            for (int i = 0; i < check.Toc.Length; i++)
                if (!(i >= p.Rec && i < p.Rec + 0x40) && check.Toc[i] != info.Toc[i])
                    throw new InvalidDataException(L10n.T("写入后 TOC 出现非预期改动"));
            var checkSt = Analyze(check, dstPath);
            for (int i = 0; i < checkSt.Pkgs.Count; i++)
            {
                if (i == target) continue;
                var a = st.Pkgs[i].Tlvs;
                var b = checkSt.Pkgs[i].Tlvs;
                if (a.Count != b.Count || !a.Zip(b, (x, y) => x.Type == y.Type && x.Payload.SequenceEqual(y.Payload)).All(eq => eq))
                    throw new InvalidDataException(L10n.T("写入后 pkg{0} 的 meta 发生非预期变化", (i)));
            }
            var chkTlvs = checkSt.Pkgs[target].Tlvs;
            bool nacpOk = chkTlvs.Any(t => t.Type == 0x0002 && t.Payload.Length == 0x4000);
            bool iconOk = opt?.IconJpeg == null || chkTlvs.Any(t => t.Type == 0x0003 && t.Payload.SequenceEqual(opt.IconJpeg));
            if (!nacpOk || !iconOk)
                throw new InvalidDataException(L10n.T("写入后 TLV 校验失败"));
            var resolvedAfter = Resolve(checkSt);

            string types = string.Join(", ", chkTlvs.Select(t => $"{t.Type:X4}({t.Payload.Length}B)"));
            var np = check.Pkgs[target];
            string uuid = BitConverter.ToString(check.Uuid).Replace("-", "").ToLowerInvariant();
            var lines = new List<string>
            {
                L10n.T("══ 写入完成 ══"),
                inPlaceWrite ? L10n.T("模式: 原地修改（原文件已直接更新，无备份）") : L10n.T("模式: 备份新文件（原件只读）"),
                L10n.T("{0}: {1}", ((inPlaceWrite ? L10n.T("目标文件") : L10n.T("新文件"))), (dstPath)),
                L10n.T("大小: {0} 字节 ({1} GB)", L10n.Fmt((check.Size), "N0"), L10n.Fmt((check.Size / (1024.0 * 1024 * 1024)), "F2")),
                L10n.T("── 结构与写入目标 ──"),
                L10n.T("  结构: {0}", (st.DescribeRoles())),
                L10n.T("  写入目标: pkg{0} ({1})", (target), (tp.Role)),
                $"  NACP donor: {donorInfo}",
                L10n.T("── 目标 pkg 记录 ──"),
                $"  title=0x{np.TitleId:X16}  ver=0x{np.Version:X}  kind={np.Kind}  flags=0x{np.Flags:X2}",
                $"  UUID: {uuid}",
                $"  meta TLV: {types}",
                L10n.T("── 写入后有效信息 ──"),
                L10n.T("  名称: {0}", (resolvedAfter.Name)),
                L10n.T("  版本: {0}", (resolvedAfter.DisplayVersion)),
            };
            foreach (var l in DescribeNacpLines(chkTlvs.First(t => t.Type == 0x0002).Payload))
                lines.Add("  " + l);
            lines.Add(inPlaceWrite ? L10n.T("OK — 已完成，原文件已原地修改（无备份）") : L10n.T("OK — 已完成，原件未改动"));
            Report(100, L10n.T("完成"));
            return new WriteResult
            {
                NewPath = dstPath,
                NewSize = check.Size,
                SummaryLines = lines,
                Summary = string.Join("\n", lines),
            };
        }

        // 兼容旧调用：始终输出新文件，原件只读
        public static WriteResult WriteNewFile(string srcPath, string dstPath, int pkgIndex, WriteOptions opt,
            IProgress<string> progress, IProgress<WriteProgress> progressPct = null)
        {
            if (string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L10n.T("输出路径不能与源文件相同（必须输出为新文件）"));
            return WriteFile(srcPath, dstPath, pkgIndex, opt, progress, progressPct);
        }

        // ==================== 多 pkg 结构分析与有效信息解析 ====================
        // 与 SeedSwap (nup.c / nupkg.c) 的读取语义保持一致：
        //   base = 主程序；newest = base 对应的最高版本 update；元数据优先 newest → base；
        //   每个 pkg 的 meta_offset/meta_size 独立，pkg0 没有信息不代表整个 NUP 没有信息。

        public const uint DirNone = 0xFFFFFFFF;

        public sealed class LocalizedEntry
        {
            public string Tag;
            public byte[] Value;
        }

        public sealed class NupPkgMeta
        {
            public int Index;
            public PkgRecord Pkg;
            public bool IsBase, IsNewest, IsUnder, IsAddon;
            public List<Tlv> Tlvs = new List<Tlv>();
            public byte[] Nacp;                                   // 有效的 TLV 0002（0x4000 且非全 0）
            public byte[] Icon;                                   // 有效的 TLV 0003 JPEG
            public string VersionText;                            // TLV 0004
            public string NameText;                               // TLV 0005
            public string PublisherText;                          // TLV 0006
            public List<LocalizedEntry> LocalizedNames = new List<LocalizedEntry>();  // TLV 0009
            public List<LocalizedEntry> LocalizedIcons = new List<LocalizedEntry>();  // TLV 0010

            public string Role => IsNewest ? "newest" : IsBase ? "base"
                                : IsUnder ? "under" : IsAddon ? "addon"
                                : Pkg.Kind == 1 ? "update" : Pkg.Kind == 0 ? "base?" : "other";
            public string TlvSummary => Tlvs.Count == 0 ? L10n.T("(无 meta TLV)")
                : string.Join(", ", Tlvs.Select(t => $"{t.Type:X4}({t.Payload.Length}B)"));
        }

        public sealed class NupStructure
        {
            public NupInfo Info;
            public List<NupPkgMeta> Pkgs = new List<NupPkgMeta>();
            public int BaseIndex = -1, NewestIndex = -1, UnderIndex = -1;
            public int PrimaryIndex => NewestIndex >= 0 ? NewestIndex : (BaseIndex >= 0 ? BaseIndex : 0);
            public string DescribeRoles() =>
                $"base=pkg{BaseIndex}, newest=pkg{NewestIndex}, " +
                L10n.T("under={0}, ", ((UnderIndex < 0 ? L10n.T("无") : "pkg" + UnderIndex))) +
                L10n.T("addon={0}", ((Pkgs.Any(p => p.IsAddon) ? string.Join(",", Pkgs.Where(p => p.IsAddon).Select(p => "pkg" + p.Index)) : L10n.T("无"))));
        }

        public sealed class ResolvedMeta
        {
            public NupStructure Structure;
            public byte[] Nacp;                 // 有效 NACP（newest 优先，再 base）
            public int NacpPkgIndex = -1;
            public int NameSlot = -1;
            public string Name = "", Publisher = "", DisplayVersion = "";
            public string NameSource = "", PublisherSource = "", VersionSource = "", IconSource = "", NacpSource = "";
            public byte[] Icon;

            public string Summary() =>
                L10n.T("NACP 来源：{0}\n", (NacpSource)) +
                L10n.T("游戏名：{0}（来源：{1}）\n", (Name), (NameSource)) +
                L10n.T("发行商：{0}（来源：{1}）\n", (Publisher), (PublisherSource)) +
                L10n.T("显示版本：{0}（来源：{1}）\n", (DisplayVersion), (VersionSource)) +
                L10n.T("图标：{0}", (IconSource));
        }

        public static bool IsValidJpeg(byte[] d) =>
            d != null && d.Length >= 16 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF;

        public static bool IsValidNacp(byte[] d)
        {
            if (d == null || d.Length < 0x4000) return false;
            if (IsValidJpeg(d) || (d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47)) return false;
            for (int i = 0; i < d.Length; i++) if (d[i] != 0) return true;
            return false;
        }

        // Switch 2 的 main.npdm 以 "META" 开头，长度 >= 0x80，0x70 是 ACI0 偏移
        public static bool IsNpdmPayload(byte[] d)
        {
            if (d == null || d.Length < 0x80 || d[0] != 'M' || d[1] != 'E' || d[2] != 'T' || d[3] != 'A')
                return false;
            int aci = (int)U32(d, 0x70);
            return aci >= 0 && aci + 4 <= d.Length && d[aci] == 'A' && d[aci + 1] == 'C' &&
                   d[aci + 2] == 'I' && d[aci + 3] == '0';
        }

        // NACP 标题表布局（对照 SeedSwap pkg.h / pkg.c / nupkg.c）：
        // 0x3215 = 0（或 >1）：0x0000 起 16 槽明文，每槽 name(0x200)+publisher(0x100)。
        // 0x3215 = 1：0x0000-1 = raw deflate 压缩长度，0x0002 起为压缩的 32 槽标题表；
        //             压缩区上限 0x3000-2，故 0x3000 起的掩码/版本等固定字段位置不变。
        public const int NacpSize = 0x4000;
        public const int NacpTitlesFormat = 0x3215;
        public const int NacpPlainTitles = 16;
        public const int NacpPackedTitles = 32;
        private const int NacpTitleEntry = 0x300;
        private const int NacpTitleArea = NacpPlainTitles * NacpTitleEntry; // 0x3000

        private static byte[] DecompressTitles(byte[] nacp)
        {
            if (nacp == null || nacp.Length < NacpSize || nacp[NacpTitlesFormat] != 1) return null;
            int clen = nacp[0] | (nacp[1] << 8);
            if (clen <= 0 || clen > NacpTitleArea - 2) return null;
            try
            {
                using var src = new MemoryStream(nacp, 2, clen, false);
                using var z = new DeflateStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                z.CopyTo(dst);
                byte[] raw = dst.ToArray();
                return raw.Length > 0 && raw.Length % NacpTitleEntry == 0 ? raw : null;
            }
            catch { return null; }
        }

        // packed 标题表能否合法解压；合法时应保留 packed 格式写回，否则会被明文覆写毁掉
        public static bool IsPackedNacp(byte[] nacp) => DecompressTitles(nacp) != null;

        public enum NacpTitleState { Packed, Plain, Damaged }

        // 按内容判定标题表形态，而非只看 0x3215：DD2 S2E 等真包 0x3215=1 但 0x0000 起是完整可读的
        // 16 槽明文标题表（真机安装正常），不能仅凭该字节判「压缩流损坏」。
        // 合法 packed 优先；否则只要明文区至少一槽有可读名称/发行商即视为 Plain；全乱码/全空才是 Damaged。
        public static NacpTitleState GetNacpTitleState(byte[] nacp)
        {
            if (nacp == null || nacp.Length < NacpSize) return NacpTitleState.Damaged;
            if (DecompressTitles(nacp) != null) return NacpTitleState.Packed;
            for (int i = 0; i < NacpPlainTitles; i++)
            {
                int e = i * NacpTitleEntry;
                string n = CStr(nacp, e, 0x200).Trim();
                string p = CStr(nacp, e + 0x200, 0x100).Trim();
                if (!string.IsNullOrEmpty(n) && IsReadableText(n)) return NacpTitleState.Plain;
                if (!string.IsNullOrEmpty(p) && IsReadableText(p)) return NacpTitleState.Plain;
            }
            return NacpTitleState.Damaged;
        }

        // 统一按「槽位, 0=名字 / 1=发行商」读出标题表，屏蔽 packed / plain 差异。
        // 若 0x3215=1 但压缩流损坏（曾被按明文误写），退回明文区读取，供规范化修复。
        public static string[,] ReadNacpTitles(byte[] nacp)
        {
            var res = new string[NacpPackedTitles, 2];
            if (nacp == null || nacp.Length < NacpSize) return res;
            byte[] area;
            if (nacp[NacpTitlesFormat] == 1)
                area = DecompressTitles(nacp) ?? nacp.Take(NacpTitleArea).ToArray();
            else
                area = nacp.Take(NacpTitleArea).ToArray();
            int count = Math.Min(NacpPackedTitles, area.Length / NacpTitleEntry);
            for (int i = 0; i < count; i++)
            {
                int e = i * NacpTitleEntry;
                string n = CStr(area, e, 0x200).Trim();
                string p = CStr(area, e + 0x200, 0x100).Trim();
                res[i, 0] = IsReadableText(n) ? n : "";
                res[i, 1] = IsReadableText(p) ? p : "";
            }
            return res;
        }

        // 将标题表写回 NACP，保持原 packed/plain 格式；损坏的 packed 会被降级为 plain（fmt=0）以恢复可读。
        public static bool WriteNacpTitles(byte[] nacp, string[,] titles, bool packed)
        {
            if (nacp == null || nacp.Length < NacpSize || titles == null) return false;
            int slots = packed ? NacpPackedTitles : NacpPlainTitles;
            var raw = new byte[slots * NacpTitleEntry];
            for (int i = 0; i < slots; i++)
            {
                string n = titles[i, 0] ?? "", p = titles[i, 1] ?? "";
                byte[] nb = Encoding.UTF8.GetBytes(n), pb = Encoding.UTF8.GetBytes(p);
                if (nb.Length >= 0x200 || pb.Length >= 0x100) return false;
                int e = i * NacpTitleEntry;
                nb.CopyTo(raw, e);
                pb.CopyTo(raw, e + 0x200);
            }
            Array.Clear(nacp, 0, NacpTitleArea);
            if (!packed)
            {
                raw.CopyTo(nacp, 0);
                nacp[NacpTitlesFormat] = 0;
                return true;
            }
            byte[] comp;
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true))
                    z.Write(raw, 0, raw.Length);
                comp = ms.ToArray();
            }
            if (comp.Length + 2 > NacpTitleArea) return false;
            comp.CopyTo(nacp, 2);
            nacp[0] = (byte)(comp.Length & 0xFF);
            nacp[1] = (byte)((comp.Length >> 8) & 0xFF);
            nacp[NacpTitlesFormat] = 1;
            return true;
        }

        // TLV 0009/0010 的本地化条目流：u8 tag_len + tag + u32 size + value ...
        public static List<LocalizedEntry> ParseLocalized(byte[] d)
        {
            var list = new List<LocalizedEntry>();
            if (d == null) return list;
            int o = 0;
            while (o + 5 <= d.Length)
            {
                int tagLen = d[o];
                if (o + 1 + tagLen + 4 > d.Length) break;
                string tag = Encoding.UTF8.GetString(d, o + 1, tagLen);
                uint sz = BitConverter.ToUInt32(d, o + 1 + tagLen);
                o += 1 + tagLen + 4;
                if (sz > d.Length - o) break;
                list.Add(new LocalizedEntry { Tag = tag, Value = d.Skip(o).Take((int)sz).ToArray() });
                o += (int)sz;
            }
            return list;
        }

        public static byte[] PackLocalized(IEnumerable<LocalizedEntry> entries)
        {
            using var ms = new MemoryStream();
            foreach (var e in entries)
            {
                byte[] tag = Encoding.UTF8.GetBytes(e.Tag ?? "");
                byte[] val = e.Value ?? Array.Empty<byte>();
                ms.WriteByte((byte)Math.Min(255, tag.Length));
                ms.Write(tag, 0, Math.Min(255, tag.Length));
                ms.Write(BitConverter.GetBytes((uint)val.Length));
                ms.Write(val, 0, val.Length);
            }
            return ms.ToArray();
        }

        // 与 SeedSwap pkg_nacp_languages[] 前 16 项的 tag/alias 对齐
        private static readonly string[] LocalizedTags =
        {
            "en-us", "en-gb", "ja|ja-jp", "fr|fr-fr", "de|de-de", "es-419", "es|es-es", "it|it-it",
            "nl|nl-nl", "fr-ca", "pt|pt-pt", "ru|ru-ru", "ko|ko-kr", "zh-hant|zh-tw", "zh-hans|zh-cn", "pt-br"
        };

        public static int LocalizedSlot(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return -1;
            string t = tag.ToLowerInvariant();
            for (int i = 0; i < LocalizedTags.Length; i++)
                foreach (var cand in LocalizedTags[i].Split('|'))
                    if (t == cand) return i;
            return -1;
        }

        private static string FirstText(byte[] b) =>
            b == null ? "" : CStr(b, 0, b.Length).TrimEnd('\0').Trim();

        // NACP 显示版本占 0x3060 起 0x10 字节（以 NUL 结尾），即最多 15 字节 UTF-8。
        // 部分 S2E 包的 TLV 0004 会填整段游戏标题（如 80 字节），不能当作版本号写入 NACP。
        public static bool IsValidDisplayVersion(string s) =>
            !string.IsNullOrWhiteSpace(s) && !s.Contains('\0') && Encoding.UTF8.GetByteCount(s) < 0x10;

        // 压缩流/乱码区按 UTF-8 解码会出现控制字符或 U+FFFD，不能当可读文本展示/沿用。
        public static bool IsReadableText(string s) =>
            !string.IsNullOrWhiteSpace(s) && s.IndexOf('\uFFFD') < 0 && !s.Any(char.IsControl);

        // 只读分析全部 pkg 的结构与角色（对应 SeedSwap nup.c:406-480）
        public static NupStructure Analyze(NupInfo info, string path)
            => AnalyzeMeta(info.Pkgs, info.Pkgs.Select(p => ReadTlvs(path, p)).ToList(), info);

        // 与 Analyze 共用完全相同的角色判定与 TLV 解析，供「解包文件夹」模式复用：
        // 调用方只需提供每个 pkg 的记录与 meta TLV 列表（来自 nup-manifest.json 或 control 文件）。
        public static NupStructure AnalyzeMeta(IEnumerable<PkgRecord> pkgs, IEnumerable<List<Tlv>> tlvSets, NupInfo info = null)
        {
            var st = new NupStructure { Info = info };
            var pkgList = pkgs.ToList();
            var tlvList = tlvSets.ToList();
            for (int i = 0; i < pkgList.Count; i++)
            {
                var p = pkgList[i];
                var tlvs = i < tlvList.Count ? (tlvList[i] ?? new List<Tlv>()) : new List<Tlv>();
                var pm = new NupPkgMeta { Index = i, Pkg = p, IsAddon = p.Kind == 2, Tlvs = tlvs };
                foreach (var t in pm.Tlvs)
                {
                    switch (t.Type)
                    {
                        case 0x0002: if (pm.Nacp == null && IsValidNacp(t.Payload)) pm.Nacp = t.Payload; break;
                        case 0x0003: if (pm.Icon == null && IsValidJpeg(t.Payload)) pm.Icon = t.Payload; break;
                        case 0x0004:
                            if (pm.VersionText == null)
                            {
                                string v = FirstText(t.Payload);
                                if (IsValidDisplayVersion(v)) pm.VersionText = v;
                            }
                            break;
                        case 0x0005: if (pm.NameText == null) pm.NameText = FirstText(t.Payload); break;
                        case 0x0006: if (pm.PublisherText == null) pm.PublisherText = FirstText(t.Payload); break;
                        case 0x0009: if (pm.LocalizedNames.Count == 0) pm.LocalizedNames = ParseLocalized(t.Payload); break;
                        case 0x0010: if (pm.LocalizedIcons.Count == 0) pm.LocalizedIcons = ParseLocalized(t.Payload); break;
                    }
                }
                st.Pkgs.Add(pm);
            }
            int n = st.Pkgs.Count;
            if (n == 0) return st;

            // base：S2 主程序 → classic base → 其他主程序 → 从 update 里挑
            int baseS2 = -1, base0 = -1, baseProg = -1;
            for (int i = 0; i < n; i++)
            {
                var p = st.Pkgs[i].Pkg;
                if (p.Kind == 1 || p.Kind == 2) continue;
                ulong tid = p.TitleId;
                if ((tid >> 56) == 0x04 && p.Exefs != DirNone && (tid & 0xFFF) < 0x800 && baseS2 < 0) baseS2 = i;
                else if ((tid & 0xFFF) == 0 && base0 < 0) base0 = i;
                else if (p.Exefs != DirNone && (tid & 0xFFF) < 0x800 && baseProg < 0) baseProg = i;
            }
            st.BaseIndex = baseS2 >= 0 ? baseS2 : base0 >= 0 ? base0 : baseProg;
            if (st.BaseIndex < 0)
            {
                int best = -1;
                for (int i = 0; i < n; i++)
                {
                    var p = st.Pkgs[i].Pkg;
                    if (p.Kind != 1 || p.Exefs == DirNone) continue;
                    bool s2 = (p.TitleId >> 56) == 0x04;
                    if (!s2 && (p.TitleId & 0x7FF) != 0) continue;
                    if (best < 0) { best = i; continue; }
                    var bp = st.Pkgs[best].Pkg;
                    bool bestS2 = (bp.TitleId >> 56) == 0x04;
                    if (s2 && !bestS2) best = i;
                    else if (s2 == bestS2 && (p.TitleId & ~0x800UL) == (bp.TitleId & ~0x800UL) && p.Version > bp.Version) best = i;
                }
                st.BaseIndex = best;
            }
            if (st.BaseIndex >= 0) st.Pkgs[st.BaseIndex].IsBase = true;

            // newest：base 的最高版本 update（S2 优先）；空 base 时匹配 base title id 的最高版本 update
            st.NewestIndex = st.BaseIndex;
            if (st.BaseIndex >= 0)
            {
                var basePkg = st.Pkgs[st.BaseIndex].Pkg;
                bool emptyBase = basePkg.Romfs == DirNone;
                if (emptyBase)
                {
                    int best = -1;
                    for (int i = 0; i < n; i++)
                    {
                        var p = st.Pkgs[i].Pkg;
                        if (p.Kind == 1 && (p.TitleId & ~0x800UL) == basePkg.TitleId &&
                            (best < 0 || p.Version > st.Pkgs[best].Pkg.Version)) best = i;
                    }
                    if (best >= 0) st.NewestIndex = best;
                }
                else
                {
                    for (int i = 0; i < n; i++)
                    {
                        var p = st.Pkgs[i].Pkg;
                        if (p.Kind != 1 || p.Exefs == DirNone) continue;
                        if ((p.TitleId & 0x00FFFFFFFFFFF000UL) != (basePkg.TitleId & 0x00FFFFFFFFFFF000UL)) continue;
                        var cur = st.Pkgs[st.NewestIndex].Pkg;
                        bool curS2 = (cur.TitleId >> 56) == 0x04, xS2 = (p.TitleId >> 56) == 0x04;
                        if (curS2 && !xS2) continue;
                        if (st.NewestIndex == st.BaseIndex || (xS2 && !curS2) ||
                            (xS2 == curS2 && p.Version > cur.Version)) st.NewestIndex = i;
                    }
                }
            }
            if (st.NewestIndex >= 0) st.Pkgs[st.NewestIndex].IsNewest = true;

            // under：S2 对应的 S1 下层（仅用于角色展示）
            if (st.NewestIndex >= 0)
            {
                ulong tid = st.Pkgs[st.NewestIndex].Pkg.TitleId & ~0x800UL;
                if ((tid >> 56) == 0x04 && (tid & 0xFFF) != 0 && (tid & 0xFFF) < 0x10)
                {
                    ulong s1 = (tid & 0x00FFFFFFFFFFF000UL) | 0x0100000000000000UL;
                    for (int k = 0; k < n; k++)
                    {
                        var p = st.Pkgs[k].Pkg;
                        if (p.Kind == 0 && p.TitleId == s1)
                        {
                            st.UnderIndex = k;
                            if (p.Romfs == DirNone)
                                for (int j = 0; j < n; j++)
                                    if (st.Pkgs[j].Pkg.Kind == 1 && st.Pkgs[j].Pkg.TitleId == (s1 | 0x800) &&
                                        (st.UnderIndex == k || st.Pkgs[j].Pkg.Version > st.Pkgs[st.UnderIndex].Pkg.Version))
                                        st.UnderIndex = j;
                            break;
                        }
                    }
                }
            }
            if (st.UnderIndex >= 0) st.Pkgs[st.UnderIndex].IsUnder = true;
            return st;
        }

        public static NupStructure Analyze(string path) => Analyze(Inspect(path), path);

        private static string PreferredLocalized(List<LocalizedEntry> entries, out byte[] bytes)
        {
            bytes = null;
            if (entries == null || entries.Count == 0) return "";
            var ranked = entries.Where(e => e.Value != null && e.Value.Length > 0)
                .Select(e => (Entry: e, Slot: LocalizedSlot(e.Tag))).ToList();
            if (ranked.Count == 0) return "";
            var best = ranked.OrderBy(x => x.Slot < 0 ? 99 : LanguagePreference.ToList().IndexOf(x.Slot))
                .First().Entry;
            bytes = best.Value;
            return best.Tag;
        }

        // 按 SeedSwap 的优先级解析最终生效的游戏信息与来源
        public static ResolvedMeta Resolve(NupStructure st)
        {
            var r = new ResolvedMeta { Structure = st };
            var order = new List<int>();
            if (st.NewestIndex >= 0) order.Add(st.NewestIndex);
            if (st.BaseIndex >= 0 && !order.Contains(st.BaseIndex)) order.Add(st.BaseIndex);
            for (int i = 0; i < st.Pkgs.Count && !order.Contains(i); i++) order.Add(i);

            foreach (int i in order)
                if (st.Pkgs[i].Nacp != null) { r.Nacp = st.Pkgs[i].Nacp; r.NacpPkgIndex = i; break; }
            r.NacpSource = r.Nacp != null ? $"pkg{r.NacpPkgIndex} TLV0002" : L10n.T("全部 pkg 均无有效 TLV0002");

            // 游戏名：有效 NACP 可读名称优先（按 packed/plain 正确解码，乱码槽跳过）；否则 0009 → 0005
            var nacpTitles = r.Nacp != null ? ReadNacpTitles(r.Nacp) : null;
            if (nacpTitles != null)
            {
                foreach (int slot in LanguagePreference)
                {
                    string s = nacpTitles[slot, 0];
                    if (IsReadableText(s))
                    {
                        r.Name = s; r.NameSlot = slot;
                        r.NameSource = $"pkg{r.NacpPkgIndex} TLV0002 name[{slot}]";
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(r.Name))
            {
                foreach (int i in order)
                {
                    string tag = PreferredLocalized(st.Pkgs[i].LocalizedNames, out var val);
                    string s = FirstText(val);
                    if (IsReadableText(s)) { r.Name = s; r.NameSource = $"pkg{i} TLV0009[{tag}]"; break; }
                    if (IsReadableText(st.Pkgs[i].NameText)) { r.Name = st.Pkgs[i].NameText; r.NameSource = $"pkg{i} TLV0005"; break; }
                }
            }
            // 发行商：NACP 对应槽 → 英文槽 → TLV 0006（同样跳过乱码）
            if (nacpTitles != null)
            {
                int slot = r.NameSlot >= 0 ? r.NameSlot : 0;
                string pub = nacpTitles[slot, 1];
                if (!IsReadableText(pub) && r.NameSlot != 0) pub = nacpTitles[0, 1];
                if (IsReadableText(pub)) { r.Publisher = pub; r.PublisherSource = $"pkg{r.NacpPkgIndex} TLV0002 publisher[{slot}]"; }
            }
            if (string.IsNullOrEmpty(r.Publisher))
                foreach (int i in order)
                    if (IsReadableText(st.Pkgs[i].PublisherText))
                    { r.Publisher = st.Pkgs[i].PublisherText; r.PublisherSource = $"pkg{i} TLV0006"; break; }

            // 显示版本：TLV 0004（仅 ≤15 字节有效，超长通常是误填的游戏标题）→ NACP 0x3060
            foreach (int i in order)
                if (IsValidDisplayVersion(st.Pkgs[i].VersionText))
                { r.DisplayVersion = st.Pkgs[i].VersionText; r.VersionSource = $"pkg{i} TLV0004"; break; }
            if (string.IsNullOrEmpty(r.DisplayVersion) && r.Nacp != null)
            {
                string v = CStr(r.Nacp, 0x3060, 0x10).Trim();
                if (IsValidDisplayVersion(v)) { r.DisplayVersion = v; r.VersionSource = $"pkg{r.NacpPkgIndex} TLV0002 0x3060"; }
            }

            // 图标：TLV 0003 → TLV 0010 本地化图标
            foreach (int i in order)
            {
                if (st.Pkgs[i].Icon != null) { r.Icon = st.Pkgs[i].Icon; r.IconSource = $"pkg{i} TLV0003"; break; }
                string tag = PreferredLocalized(st.Pkgs[i].LocalizedIcons, out var val);
                if (IsValidJpeg(val)) { r.Icon = val; r.IconSource = $"pkg{i} TLV0010[{tag}]"; break; }
            }
            if (string.IsNullOrEmpty(r.IconSource)) r.IconSource = L10n.T("全部 pkg 均无有效图标");
            return r;
        }
    }
}
