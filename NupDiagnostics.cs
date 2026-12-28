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
        public List<DiagItem> Items = new List<DiagItem>();

        // Set when the exact §8.1 S2E under-namespace bug is detected and can be repaired.
        public int S2eUnderFixPkg = -1;
        public ulong S2eUnderExpectedId, S2eUnderCurrentId;
        public bool CanFixS2eUnder => S2eUnderFixPkg >= 0;

        // Language-mask auto-fix: set when one or more declared-supported languages have no name.
        public uint LangFixMask; // bits to clear from supported_languages
        public int LangFixCount => System.Numerics.BitOperations.PopCount(LangFixMask);
        public bool CanFixLangMask => LangFixMask != 0;

        public int FailCount => Items.Count(x => x.Level == DiagLevel.Fail);
        public int WarnCount => Items.Count(x => x.Level == DiagLevel.Warn);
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

        private static byte[] Sha256(Stream src)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(src);
        }

        private static string Hex(byte[] b) => b == null ? "" : BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();

        private static string Ascii(byte[] d, int off, int len)
        {
            if (d == null || off < 0 || off + len > d.Length) return "";
            return Encoding.ASCII.GetString(d, off, len);
        }

        // 只读完整性诊断：容器基础 / S2E under / NPDM 身份 / 语言掩码 / 文件记录 SHA 抽查
        public static DiagReport Run(string path, IProgress<string> log = null,
            IProgress<int> pct = null, CancellationToken ct = default)
        {
            var r = new DiagReport { Path = Path.GetFullPath(path) };
            log?.Report(Lang.T("log.read_sb_toc"));
            NupInfo info = NupCore.Inspect(r.Path);
            r.Size = info.Size;
            r.PkgCount = info.Pkgs.Count;

            Add(r, info.SizeOk ? DiagLevel.Ok : DiagLevel.Fail, Lang.T("diag.sec.container"),
                Lang.TF("diag.file_size_i", info.Size.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), info.FileSize.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
                info.SizeOk ? null : Lang.T("diag.file_size_bad"));
            Add(r, info.TocShaOk ? DiagLevel.Ok : DiagLevel.Fail, Lang.T("diag.sec.container"), "TOC SHA-256",
                info.TocShaOk ? $"TOC {info.TocSize:N0} 字节，摘要吻合" : Lang.T("diag.toc_sha_bad"));
            bool uuidOk = NupCore.ComputeUuid(info.Pkgs).SequenceEqual(info.Uuid);
            Add(r, uuidOk ? DiagLevel.Ok : DiagLevel.Fail, Lang.T("diag.sec.container"), Lang.T("diag.uuid"),
                uuidOk ? Hex(info.Uuid) : Lang.TF("diag.uuid_bad", Hex(info.Uuid), Hex(NupCore.ComputeUuid(info.Pkgs))));

            NupArchive ar = null;
            NupCore.NupStructure st = null;
            NupCore.ResolvedMeta resolved = null;
            try
            {
                ar = NupArchive.Open(r.Path, ct);
                r.FileCount = ar.Files.Count;
                Add(r, DiagLevel.Ok, Lang.T("diag.sec.container"), Lang.T("diag.tree_ok"),
                    Lang.TF("diag.tree_detail_i", ar.Packages.Count, ar.Files.Count, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", ar.UncompressedTotal / (1024.0 * 1024 * 1024))) +
                    (ar.SharedFileNodes > 0 ? Lang.TF("diag.shared_nodes", ar.SharedFileNodes) : ""));
                if (ar.OrphanDirs > 0 || ar.OrphanFiles > 0 || ar.UnusedSlots > 0)
                    Add(r, DiagLevel.Warn, Lang.T("diag.sec.container"), Lang.T("diag.orphans"),
                        Lang.TF("diag.orphans_detail", ar.OrphanDirs, ar.OrphanFiles, ar.UnusedSlots) +
                        Lang.T("diag.orphans_fix"));
                st = NupCore.Analyze(info, r.Path);
                resolved = NupCore.Resolve(st);
                Add(r, DiagLevel.Info, Lang.T("diag.sec.container"), Lang.T("diag.sec.seedswap"), st.DescribeRoles());
                foreach (var pm in st.Pkgs)
                {
                    var p = pm.Pkg;
                    Add(r, DiagLevel.Info, Lang.T("diag.sec.pkg_list"),
                        $"pkg{pm.Index} [{pm.Role}] 0x{p.TitleId:X16} kind={p.Kind} ver=0x{p.Version:X} flags=0x{p.Flags:X2}",
                        pm.TlvSummary);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.container"), Lang.T("diag.structure_failed"),
                    ex.Message + Lang.T("diag.structure_failed_detail"));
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
                pct?.Report(35);
                CheckNpdm(r, ar, st, ct);
                pct?.Report(55);
                CheckLanguageMask(r, resolved);
                pct?.Report(70);
                CheckFileShas(r, ar, ct, log);
                pct?.Report(95);
            }

            if (r.FailCount == 0)
                Add(r, DiagLevel.Ok, Lang.T("diag.sec.conclusion"), Lang.T("diag.conclusion_ok"),
                    Lang.T("diag.conclusion_ok_detail"));
            else if (r.CanFixS2eUnder && r.FailCount == 1)
                Add(r, DiagLevel.Info, Lang.T("diag.sec.conclusion"), Lang.T("diag.conclusion_s2e_only"));
            else
                Add(r, DiagLevel.Warn, Lang.T("diag.sec.conclusion"), Lang.T("diag.conclusion_warn"),
                    Lang.T("diag.conclusion_warn_detail"));

            pct?.Report(100);
            BuildLines(r);
            return r;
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
                Add(r, DiagLevel.Ok, "S2E under", Lang.TF("diag.s2e_ok", s1.ToString("X16")),
                    Lang.T("diag.s2e_ok_detail"));
                return;
            }
            if (wrong.Count == 0)
            {
                Add(r, DiagLevel.Info, "S2E under", Lang.T("diag.s2e_none"),
                    Lang.T("diag.s2e_none_detail"));
                return;
            }

            foreach (var w in wrong)
                Add(r, DiagLevel.Fail, "S2E under",
                    Lang.TF("diag.s2e_wrong", w.Index, w.Pkg.TitleId.ToString("X16"), s1.ToString("X16")),
                    Lang.T("diag.s2e_wrong_detail") +
                    Lang.T("diag.s2e_fix_hint"));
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
                Add(r, DiagLevel.Info, "NPDM", Lang.TF("diag.npdm_no_file", st.BaseIndex));
                return;
            }
            var f = ar.Files[fi];
            byte[] npdm;
            try
            {
                using var s = ar.OpenFile(fi);
                if (f.Size > MaxNpdmBytes) throw new InvalidDataException(Lang.T("diag.npdm_too_big"));
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                npdm = ms.ToArray();
            }
            catch (Exception ex)
            {
                Add(r, DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_read_fail"),
                    ex.Message + Lang.T("diag.npdm_restore"));
                return;
            }
            bool shaOk = f.Sha != null && NupCore.Sha256(npdm).SequenceEqual(f.Sha);
            Add(r, shaOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM",
                Lang.TF("diag.npdm_sha", fi),
                $"size={f.Size} stored={f.Stored} codec={f.Codec} sha={Hex(f.Sha).Substring(0, Math.Min(16, Hex(f.Sha).Length))}…" +
                (shaOk ? "" : Lang.T("diag.npdm_sha_bad")));

            if (npdm.Length < 0x80 || Ascii(npdm, 0, 4) != "META")
            {
                Add(r, DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_not_valid"),
                    Lang.T("diag.npdm_restore_short"));
                return;
            }
            int aci = (int)NupCore.U32(npdm, 0x70);
            int acid = (int)NupCore.U32(npdm, 0x78);
            if (aci + 0x40 > npdm.Length || Ascii(npdm, aci, 4) != "ACI0")
            {
                Add(r, DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_aci0_invalid"),
                    Lang.T("diag.npdm_restore_short"));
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
                Add(r, DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_acid_missing"),
                    Lang.TF("diag.npdm_acid_detail_i", pid.ToString("X16")));
                return;
            }
            ulong amin = NupCore.U64(npdm, magicAt + 0x10);
            ulong amax = NupCore.U64(npdm, magicAt + 0x18);
            bool inRange = amin <= pid && pid <= amax;
            bool seedOk = pid == (basePkg.TitleId & ~0x800UL);

            Add(r, DiagLevel.Info, "NPDM", Lang.TF("diag.npdm_sig_line", sig, pid.ToString("X16"), amin.ToString("X16"), amax.ToString("X16")));
            Add(r, seedOk ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_check1"),
                $"ACI0 0x{pid:X16} vs base title_id&~0x800 0x{basePkg.TitleId & ~0x800UL:X16}");
            Add(r, inRange ? DiagLevel.Ok : DiagLevel.Fail, "NPDM", Lang.T("diag.npdm_check2"),
                inRange ? Lang.T("diag.npdm_check2_ok") : Lang.T("diag.npdm_check2_bad"));

            var tlv1 = basePkg.Tlvs.FirstOrDefault(t => t.Type == 0x0001);
            bool npdmAtZero = basePkg.Tlvs.Any(t => t.Type == 0x0000 && NupCore.IsNpdmPayload(t.Payload));
            if (tlv1 == null && npdmAtZero)
                Add(r, DiagLevel.Warn, "NPDM", Lang.T("diag.npdm_tlv_zero"), Lang.T("diag.npdm_tlv_zero_detail"));
            else if (tlv1 == null)
                Add(r, DiagLevel.Warn, "NPDM", Lang.T("diag.npdm_tlv_missing"), Lang.T("diag.npdm_tlv_missing_detail"));
            else
                Add(r, tlv1.Payload.SequenceEqual(npdm) ? DiagLevel.Ok : DiagLevel.Fail, "NPDM",
                    Lang.TF("diag.npdm_tlv_match", tlv1.Payload.Length),
                    tlv1.Payload.SequenceEqual(npdm) ? Lang.T("diag.npdm_byte_identical") : Lang.T("diag.npdm_tlv_diff"));

            if (!inRange)
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.npdm_advice"), Lang.T("diag.npdm_advice_restore"),
                    Lang.T("diag.npdm_advice_restore_detail"));
            else if (!seedOk)
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.npdm_advice"), Lang.T("diag.npdm_advice_migrate"),
                    Lang.TF("diag.npdm_advice_migrate_detail", pid.ToString("X16")));
            else if (tlv1 != null && !tlv1.Payload.SequenceEqual(npdm))
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.npdm_advice"), Lang.T("diag.npdm_advice_sync"),
                    Lang.T("diag.npdm_advice_sync_detail"));
        }

        // §2 D / §3 / §7 #20：每个声明的语言位必须有 name[i]，中文位是 13(zh-TW)/14(zh-CN)
        private static void CheckLanguageMask(DiagReport r, NupCore.ResolvedMeta resolved)
        {
            if (resolved?.Nacp == null || resolved.Nacp.Length < 0x3080)
            {
                Add(r, DiagLevel.Warn, Lang.T("diag.sec.lang"), Lang.T("diag.lang_no_nacp"));
                return;
            }
            byte[] nacp = resolved.Nacp;
            uint mask = NupCore.U32(nacp, 0x302C);
            bool packedBroken = nacp[NupCore.NacpTitlesFormat] == 1 && !NupCore.IsPackedNacp(nacp);
            if (packedBroken)
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.nacp_titles"),
                    Lang.T("diag.nacp_titles_broken"),
                    Lang.T("diag.nacp_titles_broken_detail"));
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
            Add(r, DiagLevel.Info, Lang.T("diag.sec.lang"), Lang.TF("diag.lang_mask_line_i", mask.ToString("X4"),
                (mask & (1u << 13)) != 0 ? Lang.T("diag.lang_on") : Lang.T("diag.lang_off"),
                (mask & (1u << 14)) != 0 ? Lang.T("diag.lang_on") : Lang.T("diag.lang_off")));

            if (declaredNoName.Count == 0 && namedNotDeclared.Count == 0)
                Add(r, DiagLevel.Ok, Lang.T("diag.sec.lang"), Lang.T("diag.lang_ok"));
            if (declaredNoName.Count > 0)
            {
                foreach (int idx in declaredNoName.Select(tag => NupCore.LangNames.ToList().FindIndex(x => x.StartsWith(tag + " "))))
                    if (idx >= 0) r.LangFixMask |= 1u << idx;
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.lang"), Lang.TF("diag.lang_declared_no_name_i", string.Join(Lang.IsZh ? "、" : ", ", declaredNoName)),
                    Lang.T("diag.lang_declared_detail") +
                    Lang.T("diag.lang_declared_detail2"));
            }
            if (namedNotDeclared.Count > 0)
                Add(r, DiagLevel.Warn, Lang.T("diag.sec.lang"), Lang.TF("diag.lang_named_not_declared_i", string.Join(Lang.IsZh ? "、" : ", ", namedNotDeclared)),
                    Lang.T("diag.lang_named_detail"));

            byte startup = nacp[0x3025];
            Add(r, startup == 1 ? DiagLevel.Ok : DiagLevel.Warn, Lang.T("diag.sec.lang"),
                $"startup_user_account (0x3025) = {startup}",
                startup == 1 ? null : Lang.T("diag.startup_bad"));
        }

        // §6 收尾校验第 3 条：抽查 ≥3 条 file 记录的实际解压数据 SHA-256
        private static void CheckFileShas(DiagReport r, NupArchive ar, CancellationToken ct, IProgress<string> log)
        {
            int n = ar.Files.Count;
            if (n == 0) { Add(r, DiagLevel.Info, Lang.T("diag.sec.digest"), Lang.T("diag.digest_none")); return; }
            var picked = new List<int>();
            void Pick(int i) { if (i >= 0 && i < n && !picked.Contains(i)) picked.Add(i); }
            Pick(0); Pick(n / 2); Pick(n - 1);
            if (picked.Count < 3) for (int i = 0; picked.Count < 3 && i < n; i++) Pick(i);
            int bad = 0;
            foreach (int idx in picked)
            {
                ct.ThrowIfCancellationRequested();
                var f = ar.Files[idx];
                log?.Report(Lang.TF("diag.digest_picking_i", idx, f.Size.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), f.Codec));
                bool ok;
                try
                {
                    using var s = ar.OpenFile(idx);
                    byte[] sha = Sha256(s);
                    ok = f.Sha != null && sha.SequenceEqual(f.Sha);
                }
                catch (Exception ex)
                {
                    ok = false;
                    Add(r, DiagLevel.Fail, Lang.T("diag.sec.digest"), Lang.TF("diag.digest_decompress_fail", idx),
                        ex.Message + Lang.T("diag.digest_decompress_detail"));
                    bad++;
                    continue;
                }
                Add(r, ok ? DiagLevel.Ok : DiagLevel.Fail, Lang.T("diag.sec.digest"),
                    Lang.TF("diag.digest_file_line_i", idx, f.Size.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), f.Codec),
                    ok ? Lang.TF("diag.digest_ok", Hex(f.Sha).Substring(0, Math.Min(16, Hex(f.Sha).Length)))
                       : Lang.TF("diag.digest_bad", Hex(f.Sha)));
                if (!ok) bad++;
            }
            if (bad > 0)
                Add(r, DiagLevel.Fail, Lang.T("diag.sec.digest"), Lang.TF("diag.digest_bad_count", bad, picked.Count),
                    Lang.T("diag.digest_bad_detail"));
        }

        private static void BuildLines(DiagReport r)
        {
            var lines = new List<string> { Lang.T("diag.report_header"), Lang.TF("diag.report_file", r.Path), $"大小: {r.Size:N0} 字节  pkg: {r.PkgCount}  文件记录: {r.FileCount}" };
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
                throw new InvalidOperationException(Lang.T("diag.fix_must_new"));
            if (File.Exists(target))
                throw new IOException(Lang.T("diag.fix_exists") + target);

            var info = NupCore.Inspect(source);
            if (!info.SizeOk || !info.TocShaOk)
                throw new InvalidDataException(Lang.T("diag.fix_src_bad"));
            using (var ar = NupArchive.Open(source, ct))
            {
                if (pkgIndex < 0 || pkgIndex >= ar.Packages.Count)
                    throw new ArgumentOutOfRangeException(nameof(pkgIndex));
                var p = ar.Packages[pkgIndex];
                if (p.Kind == 1 || p.Kind == 2 || p.Romfs == NupArchive.None)
                    throw new InvalidDataException(Lang.TF("diag.fix_not_base", pkgIndex));

                ulong oldTid = p.TitleId;
                ulong newTid = (oldTid & Low48Mask) | S1Namespace;
                if (oldTid >> 56 != 0x04)
                    throw new InvalidDataException(Lang.TF("diag.fix_not_ns04", pkgIndex));
                if (newTid == oldTid)
                    throw new InvalidOperationException(Lang.T("diag.fix_same_id"));

                var pkgs = info.Pkgs.Select(x => x.Clone()).ToList();
                pkgs[pkgIndex].TitleId = newTid;
                byte[] newUuid = NupCore.ComputeUuid(pkgs);
                byte[] toc = (byte[])info.Toc.Clone();
                NupCore.PutU64(toc, info.Pkgs[pkgIndex].Rec, newTid);
                byte[] sb = (byte[])info.Sb.Clone();
                NupCore.Sha256(toc).CopyTo(sb, 0x18);
                newUuid.CopyTo(sb, 0x50);

                log?.Report(Lang.TF("diag.fix_copying_i", string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2}", info.Size / (1024.0 * 1024 * 1024))));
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
                    throw new InvalidDataException(Lang.T("diag.fix_check_fail"));
                using (var checkAr = NupArchive.Open(target, ct))
                {
                    if (checkAr.Packages.Count != ar.Packages.Count || checkAr.Files.Count != ar.Files.Count)
                        throw new InvalidDataException(Lang.T("diag.fix_structure_fail"));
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
                        if (!a.SequenceEqual(b)) throw new InvalidDataException(Lang.TF("diag.fix_payload_changed", idx));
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
                        Lang.T("diag.fix_done_header"),
                        Lang.TF("diag.fix_done_line", pkgIndex, oldTid.ToString("X16"), newTid.ToString("X16")),
                        Lang.TF("diag.fix_new_file", target),
                        $"UUID: {Hex(info.Uuid)} → {Hex(newUuid)}",
                        Lang.T("diag.fix_done_detail"),
                    },
                };
                return res;
            }
        }

        // 语言掩码一键修复：把已声明支持但名称为空的语言的「支持」位清掉，写新文件（原件不动）。
        // 通过 WriteNewFile 的 supported_languages 覆盖实现：donor NACP 取自有效来源，名字/发行商原样保留。
        public static FixResult FixLanguageMask(string src, uint clearMask, IProgress<string> log = null, CancellationToken ct = default)
        {
            string source = Path.GetFullPath(src);
            string target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source),
                Path.GetFileNameWithoutExtension(source) + "_langfix.nup"));
            if (File.Exists(target)) throw new IOException(Lang.T("diag.fix_exists") + target);
            if (clearMask == 0) throw new InvalidOperationException(Lang.T("diag.lang_fix_none"));

            var info = NupCore.Inspect(source);
            if (!info.SizeOk || !info.TocShaOk)
                throw new InvalidDataException(Lang.T("diag.fix_src_bad"));
            var st = NupCore.Analyze(info, source);
            var resolved = NupCore.Resolve(st);
            if (resolved.Nacp == null || resolved.Nacp.Length < 0x3080)
                throw new InvalidDataException(Lang.T("diag.lang_no_nacp"));
            uint newMask = NupCore.U32(resolved.Nacp, 0x302C) & ~clearMask;
            var opt = new NupCore.WriteOptions
            {
                NacpOverrides = new Dictionary<string, string> { ["supported_languages"] = "0x" + newMask.ToString("X8") },
            };
            var res = NupCore.WriteNewFile(source, target, -1, opt, log);
            var check = NupCore.Inspect(target);
            if (!check.SizeOk || !check.TocShaOk)
                throw new InvalidDataException(Lang.T("diag.fix_check_fail"));
            return new FixResult
            {
                NewPath = target,
                PkgIndex = -1,
                OldTitleId = 0,
                NewTitleId = 0,
                Lines = new List<string>
                {
                    Lang.T("diag.fix_done_header"),
                    Lang.TF("diag.lang_fix_done", System.Numerics.BitOperations.PopCount(clearMask), target),
                    Lang.T("diag.fix_done_detail"),
                },
            };
        }
    }
}
