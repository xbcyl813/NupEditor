# NUP Manager (NupEditor)

English | [简体中文](README.md)

A Windows desktop tool for Nintendo Switch 2 NUP packages, covering game information viewing and editing, extracting and packing, diagnostics and repair, and file reordering.

The window title is `NUP 管理器 v1.0.5  2026-12-30`; the assembly and executable are named `NupEditor.exe`. The interface is bilingual (Chinese / English), follows the operating system language on startup, and can be switched anytime from the top-right corner.

## Features

- **View and edit game information**: Automatically recognizes versions and add-on content in a package, edits the latest base game information by default, and looks up official titles, publishers, supported languages and icons online, with optional local icon copies; the original file can be backed up before editing.
- **Extract and pack**: Extract package contents as needed, or pack a prepared game folder into a NUP; source folders remain unchanged while packing.
- **Game diagnostics and repair**: Runs read-only checks first, then enables only the repairs matching the detected issues. Every repair shows a preview, writes a new file, and leaves the source untouched. Available repairs include:
  - Completing missing or incomplete NACP fields, including save/cache capacities and language options, with user-editable capacities.
  - One-click repair for games displaying version 0.0.0.
  - Safe fixes for missing startup-user and language settings.
  - Replacing damaged files with an intact copy from an older version of the same game or a local file (the source file cannot be the package being diagnosed).
  - Fixing tail-directory layout issues that can cause installation errors; file reordering is suggested when there is not enough room.
  - Opt-in full file verification to check every file in the package when needed.
- **Game file reordering**: Rearranges files in the standard order to fix installation or recognition issues in games with DLC / Switch 2 Edition; prompts before save-as and packing when reordering is needed, and always keeps source files read-only.
- **Bilingual UI and clear results**: Chinese / English interface that follows the system language and can be switched anytime from the top-right corner; prefers the English game title in English mode and the Simplified Chinese title in Chinese mode; hover hints for the Save and Cache settings; diagnostic conclusions highlighted in green, orange and red by severity, with repair hints shown only when warnings or errors are present and reordering advice clearly highlighted.

## Requirements

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` is a pure managed dependency; no extra native libraries or external tools are required.

## Building

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

The single-file output is `publish-single\NupEditor.exe` (v1.0.5 Release asset: 1,011,941 B / ~988 KB, SHA256 `31121a0991f3ea437f46b5534c8ef00837712d237ffe4acdd5311b06cf50e632`; requires .NET 8 Desktop Runtime x64 to be installed).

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
