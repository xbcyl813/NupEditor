# NUP Manager (NupEditor)

English | [简体中文](README.md)

A Windows desktop tool for the Nintendo Switch 2 NUP format. It reads and rewrites game metadata according to SeedSwap's multi-pkg semantics, and supports extracting and packing NUP archives.

The window title is `NUP 管理器 v1.0.4  2026-12-29`; the assembly and executable are named `NupEditor.exe`.

## Features

- **Structure-aware metadata editing**: Enumerates all pkgs, resolves metadata and install identity by `base / newest / under / addon` roles, and writes to `newest` by default. Supports in-place editing and backing up the original file.
- **Online Title ID lookup**: Queries the four official Nintendo eShop regions (US / GB / JP / HK) in parallel for game titles, publishers, nsuid, supported languages and icons. Update (`04...`) and DLC (`05...`) IDs automatically fall back to the corresponding base game ID.
- **Local icon copies**: After downloading and preprocessing icons to 256×256 JPEG, optionally saves a copy under `icon/` in the program directory, named after the official English title (colons replaced with `-`, other illegal characters removed and spaces inserted to prevent words from running together).
- **Standalone extract / pack**: Extract selected pkgs into `control / exefs / romfs`, or pack a game folder back into a NUP. Supports raw / zstd (including multi-frame) / LZ4B, per-file SHA-256 verification and `.partial` atomic commits. Source folders are read-only while packing; override content is handled in memory.
- **Integrity diagnostics and one-click repair**: Read-only checks of container structure and digests, TOC placement (a tail TOC is reported as FAIL because it causes MTP streaming installs to fail), S2E `under` namespace, NPDM identity cross-checks, language mask and title consistency. **Full SHA-256 verification** is an opt-in checkbox (unchecked by default); when enabled, every file's actual data is hashed and compared against its record digest (large archives take several minutes), catching the damaged-file checksum errors that otherwise only surface during SeedSwap installation. When an S2E `under` namespace error is detected, a repaired copy can be written in one click (the original file is never modified).
- **Game file reordering (introduced in v1.03)**: A dedicated top-level tab that estimates read-only and reorders physical blocks into HOME monotonic order as expected by SeedSwap's `OrderedSink`, allowing NUPs with DLC / Switch 2 Edition to install directly without `romfs.bin.part` fallback and avoiding double storage usage on the console. Save-as and folder packing automatically pre-analyze and prompt before reordering, with cancel support and clear degraded-mode notices; source files are always read-only.
- **Lightweight TOC relocation (v1.0.4, Integrity Diagnostics tab)**: For dumps whose TOC was appended to the end of the file, causing SeedSwap MTP streaming installs to fail with `A code/control range was read before the stream cache was ready`, the Integrity Diagnostics tab enables a separate lightweight action once diagnostics finish: move only the TOC to `0x80` and update `sb.toc_off` / `sb.file_size`, leaving every payload byte untouched with no full reordering. It defaults to `<name>_tochdr.nup`, verifies the TOC SHA-256, UUID, structure and full payload SHA-256 afterwards, and re-diagnoses the new file automatically; source files are always read-only.

## Requirements

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` is a pure managed dependency; no extra native libraries or external tools are required.

## Building

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

The single-file output is `publish-single\NupEditor.exe` (the v1.0.4 GitHub Release asset is 803,045 B / ~784 KB, SHA256 `1633749ab3a8eb5401872f7700f4c81115e247a644bf89c65f4808567cf65c9a`; requires .NET 8 Desktop Runtime x64 to be installed).

### Automated GitHub Release builds

`.github/workflows/release.yml` runs on GitHub Actions (Windows) automatically when a **Release is published** (`release: published`), and can also be triggered manually via **Actions → Build Release → Run workflow** (builds the selected branch, usually `main`). It checks out the corresponding tag or branch source → runs offline core regression tests → builds the single-file executable with the parameters above → uploads the Actions artifact `NupEditor-win-x64` and records its SHA256 in the build summary. On Release events it also attaches `NupEditor.exe` to that Release. Ordinary `push` / `pull request` / draft saves do not trigger a build; the resulting executable still requires .NET 8 Desktop Runtime x64.

## Tests

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` includes 14 core regression suites covering UI layout and the four-tab structure, icon naming, Title ID derivation, GB store title filtering, metadata read/write, publishers, archive packing/extracting, S2E package ownership checks, integrity diagnostics and repair, folder metadata, long TLV 0004 titles, packed NACP, TLV 0000 NPDM normalization, and tail-TOC diagnostics / lightweight relocation, plus specialized modes such as `test-pack-homedirect-synth` (chained reorder packing and save-as), `test-homeorder-estimate` / `test-homeorder-apply`, and `test-diagnose-file <nup>` for read-only diagnostics of any NUP.

## Documentation

- [用户使用说明.md](用户使用说明.md) / [用户使用说明.docx](用户使用说明.docx) (Chinese): end-user guide and FAQ.
- [使用说明.md](使用说明.md) (Chinese): feature changelog with implementation and verification notes.

## Project layout

| File | Description |
|---|---|
| `Form1.cs` | WinForms main UI, interaction logic and icon copy saving |
| `NupCore.cs` | NUP metadata parsing, role resolution, NACP/TLV construction and write-back |
| `NupArchive.cs` | NUP container reading, extraction, packing and verification |
| `NupDiagnostics.cs` | Read-only integrity diagnostics, TOC placement warning and S2E `under` namespace repair |
| `NupHomeOrder.cs` | Read-only HOME monotonic-order estimation and copy-on-write reordering with verification |
| `NupTocRelocate.cs` | Lightweight tail-TOC relocation with full SHA-256 verification |
| `TitleIdLookup.cs` | Official eShop queries, candidate endpoints and page parsing |
| `IconProcessor.cs` | Icon downloading and 256×256 JPEG preprocessing |
| `Program.cs` | Application entry point |
| `NupCoreTest/` | Regression test project |

## License & disclaimer

This project is intended solely for personal study and maintenance of legally owned game files. Do not use it to bypass copyright protection or to distribute copyrighted content. Always back up your files before modifying them with this tool.
