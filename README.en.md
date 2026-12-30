# NUP Manager (NupEditor)

English | [简体中文](README.md)

A Windows desktop tool for the Nintendo Switch 2 NUP format. It reads and rewrites game metadata according to SeedSwap's multi-pkg semantics, and supports extracting and packing NUP archives.

The window title is `NUP 管理器 v1.0.5  2026-12-30`; the assembly and executable are named `NupEditor.exe`.

**Bilingual UI**: On startup the interface language is resolved from the operating system UI language (Chinese system -> Chinese, other systems -> English) before any UI is built; an explicit user choice in `%APPDATA%\NupEditor\lang.txt` takes precedence. A "中文 / English / Auto" dropdown at the top-right of the window switches the interface and diagnostic/repair reports instantly; choosing "Auto" removes the saved override and restores OS-language detection. The window title always keeps the Chinese version string above, and already displayed logs are not retroactively translated (re-run diagnostics to get a report in the new language). Hovering over the Save / Cache size boxes on the diagnostics tab shows a tooltip with the corresponding NACP fields, valid range and recommended values (tooltips also follow the selected language).

## Features

- **Structure-aware metadata editing**: Enumerates all pkgs, resolves metadata and install identity by `base / newest / under / addon` roles, and writes to `newest` by default. Supports in-place editing and backing up the original file.
- **Online Title ID lookup**: Queries the four official Nintendo eShop regions (US / GB / JP / HK) in parallel for game titles, publishers, nsuid, supported languages and icons. Update (`04...`) and DLC (`05...`) IDs automatically fall back to the corresponding base game ID.
- **Local icon copies**: After downloading and preprocessing icons to 256×256 JPEG, optionally saves a copy under `icon/` in the program directory, named after the official English title (colons replaced with `-`, other illegal characters removed and spaces inserted to prevent words from running together).
- **Standalone extract / pack**: Extract selected pkgs into `control / exefs / romfs`, or pack a game folder back into a NUP. Supports raw / zstd (including multi-frame) / LZ4B, per-file SHA-256 verification and `.partial` atomic commits. Source folders are read-only while packing; override content is handled in memory.
- **Game diagnostics and repair**: The top-level "游戏诊断与修复" (Game Diagnostics & Repair) tab runs read-only checks first, then enables only the repair actions matching the detected issues. Every repair shows a dry-run plan, writes a NEW file, and never modifies the source. Checks cover container structure and digests, TOC placement (a tail TOC is FAIL because it breaks MTP streaming installs), S2E `under` namespace, S2E `merged_romfs` four markers, NPDM identity cross-checks, NSO segment header sanity, four-place version consistency, NACP completeness (missing TLV 0002 or save/cache capacities left at the HOME fallback values), and language mask / title consistency. **Full SHA-256 verification** is an opt-in checkbox (unchecked by default); when enabled, every file's actual data is hashed against its record digest (large archives take several minutes), catching damaged-file checksum errors before SeedSwap installation. Available surgical repairs: file-level targeted replacement (pick a bad file from the full-SHA report and a donor from an older `.nup` of the same title or a local intact file; handles shared extents and codec 0/1/2 with full SHA-256 verification and byte-for-byte 0 DIFF outside the patched extent), `pkg.version == 0` one-click repair, `startup_user_account (0x3025)` set to 1, safe NACP `0x302C` Chinese language bits (never `0xFFFF`), **complete NACP reconstruction** (when TLV 0002 is missing, synthesize a 16 KiB control.nacp from the package's own TLV 0005/0006/0004 and `main.npdm` ACI0 FAC `save_data_owner_ids`; save/cache sizes are user-editable with safe defaults of 512 / 1024 MiB above the HOME fallback; syncs meta TLV 0002/0004/0006 and any internal `control.nacp` record, leaving payload untouched and UUID unchanged, writing `<name>_nacpfix.nup`), and S2E `under` namespace repair.
- **Game file reordering (introduced in v1.03)**: A dedicated top-level tab that estimates read-only and reorders physical blocks into HOME monotonic order as expected by SeedSwap's `OrderedSink`, allowing NUPs with DLC / Switch 2 Edition to install directly without `romfs.bin.part` fallback and avoiding double storage usage on the console. Save-as and folder packing automatically pre-analyze and prompt before reordering, with cancel support and clear degraded-mode notices; source files are always read-only.
- **Lightweight TOC relocation (v1.0.4, Game Diagnostics & Repair tab)**: For dumps whose TOC was appended to the end of the file, causing SeedSwap MTP streaming installs to fail with `A code/control range was read before the stream cache was ready`, the Game Diagnostics & Repair tab enables a separate lightweight action once diagnostics finish: move only the TOC to `0x80` and update `sb.toc_off` / `sb.file_size`, leaving every payload byte untouched with no full reordering. It defaults to `<name>_tochdr.nup`, verifies the TOC SHA-256, UUID, structure and full payload SHA-256 afterwards, and re-diagnoses the new file automatically; source files are always read-only. When there is not enough headroom to relocate the TOC (`0x80 + toc_size > blob_off`), the diagnostic detail points to the "Game File Reordering" tab for standard-layout reordering (moving the TOC to `0x80` without modifying payload).
- **v1.0.5 bilingual UI and diagnostic severity calibration**: On startup the OS UI language is resolved before any UI is built (manual choice takes precedence, with an "Auto" option), and a floating top-right dropdown switches the interface and diagnostic/repair reports instantly; Save/Cache hover tooltips follow the selected language. Conclusion lines use three colors: green for no faults, orange for non-blocking warnings, and red for faults affecting installation or launching; the `▶ Repairs available on this tab` line is shown in orange only when a repair action actually exists, decoupled from the conclusion color. Severity calibration against real dumps: missing `TLV 0002 (control.nacp)` is WARN (orange, non-blocking; HOME `control_fix()` covers most games, and only titles requesting more than the fallback may hit save/runtime errors), `pkg.version == 0` with no display version is downgraded to WARN, and two-part versions (`0.1`), five-digit build numbers (`1.0.30000`), four-part versions, and display versions read from `exefs/control.nacp` or root `control.nacp` `0x3060` are all recognized. A non-standard packer's UUID mismatch no longer aborts read-only diagnostics, so the full file tree and checks are still emitted. On the "Game File Reordering" tab, conclusions recommending action are highlighted in orange and "no action needed" in green, with independent detection of standard-layout reordering needed to move a tail TOC to `0x80`.

## Requirements

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` is a pure managed dependency; no extra native libraries or external tools are required.

## Building

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

The single-file output is `publish-single\NupEditor.exe` (v1.0.5 local build: 1,011,941 B / ~988 KB, SHA256 `e4946bac1c82f46a6942426dfd6ebe1126c5cb726bf8a72ce6a5b11170b00134`; the Release asset is built by GitHub Actions, so use the downloaded asset's hash as authoritative; requires .NET 8 Desktop Runtime x64 to be installed).

### Automated GitHub Release builds

`.github/workflows/release.yml` runs on GitHub Actions (Windows) automatically when a **Release is published** (`release: published`), and can also be triggered manually via **Actions → Build Release → Run workflow** (builds the selected branch, usually `main`). It checks out the corresponding tag or branch source → runs offline core regression tests → builds the single-file executable with the parameters above → uploads the Actions artifact `NupEditor-win-x64` and records its SHA256 in the build summary. On Release events it also attaches `NupEditor.exe` to that Release. Ordinary `push` / `pull request` / draft saves do not trigger a build; the resulting executable still requires .NET 8 Desktop Runtime x64.

## Tests

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` includes 22 core regression suites covering UI layout and the four-tab structure, icon naming, Title ID derivation, GB store title filtering, metadata read/write, publishers, archive packing/extracting, S2E package ownership checks, integrity diagnostics and repair, folder metadata, long TLV 0004 titles, packed NACP, TLV 0000 NPDM normalization, tail-TOC diagnostics / lightweight relocation, targeted file replacement, version 0.0.0 repair, NACP flag repair, complete NACP reconstruction, extended read-only diagnostics, and bilingual UI / OS-language auto-detection, plus specialized modes such as `test-pack-homedirect-synth` (chained reorder packing and save-as), `test-homeorder-estimate` / `test-homeorder-apply`, `test-diagnose-file <nup> [--full-sha]`, and `test-surgical-file <nup> <target> <donor> <output>`.

## Documentation

- [用户使用说明.md](用户使用说明.md) / [用户使用说明.docx](用户使用说明.docx) (Chinese): end-user guide and FAQ.
- [使用说明.md](使用说明.md) (Chinese): feature changelog with implementation and verification notes.

## Project layout

| File | Description |
|---|---|
| `Form1.cs` | WinForms main UI, interaction logic and icon copy saving |
| `NupCore.cs` | NUP metadata parsing, role resolution, NACP/TLV construction and write-back |
| `NupArchive.cs` | NUP container reading, extraction, packing and verification |
| `NupDiagnostics.cs` | Read-only diagnostics (container / TOC / S2E / NPDM / NSO / version / NACP completeness / language / full SHA-256) and S2E `under` namespace repair |
| `NupSurgicalFix.cs` | Surgical repair engine: targeted file replacement, version 0.0.0, NACP 0x3025 / 0x302C safe fixes, complete NACP reconstruction (TLV 0002 + save/cache capacities + NPDM save owner), unified dry-run / `.partial` atomic commit / full verification |
| `NupHomeOrder.cs` | Read-only HOME monotonic-order estimation and copy-on-write reordering with verification |
| `NupTocRelocate.cs` | Lightweight tail-TOC relocation with full SHA-256 verification |
| `TitleIdLookup.cs` | Official eShop queries, candidate endpoints and page parsing |
| `IconProcessor.cs` | Icon downloading and 256×256 JPEG preprocessing |
| `Program.cs` | Application entry point (initializes language before building the UI) |
| `L10n.cs` / `L10n.Dict.cs` | Chinese/English lookup, OS-language detection and dictionary |
| `NupCoreTest/` | Regression test project |

## License & disclaimer

This project is intended solely for personal study and maintenance of legally owned game files. Do not use it to bypass copyright protection or to distribute copyrighted content. Always back up your files before modifying them with this tool.
