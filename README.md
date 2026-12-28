# NUP 管理器（NupEditor）

面向 Nintendo Switch 2 NUP 格式的 Windows 桌面工具，支持按 SeedSwap 多 pkg 语义读取与回写游戏元数据，以及 NUP 解包与游戏文件夹压制。

窗口标题为「NUP 管理器 v1.0.3  2026-12-27」，程序集与可执行文件名为 `NupEditor.exe`。

## 功能

- **结构感知的元数据编辑**：枚举全部 pkg，按 `base / newest / under / addon` 角色解析元数据与安装身份，默认写入 `newest`；支持原地修改与备份原文件。
- **Title ID 联网查询**：并行查询 US / GB / JP / HK 四个任天堂官方 eShop，获取游戏名、发行商、nsuid、支持语言与图标；更新补丁（`04...`）与 DLC（`05...`）ID 自动回退到对应游戏本体 ID 查询。
- **本地图标副本**：联网下载并预处理为 256×256 JPEG 后，可同步保存到程序目录 `icon/`，文件名取官方英文名（冒号替换为 `-`，其余非法字符删除并防粘连补空格）。
- **独立解包 / 压制**：按 pkg 勾选解包为 `control / exefs / romfs`，或从游戏文件夹压制 NUP；支持 raw / zstd（含多帧）/ LZ4B，逐文件 SHA-256 复验与 `.partial` 原子提交；压制时源文件夹只读，覆盖内容在内存中完成。
- **完整性诊断与一键修复**：只读检查容器结构与摘要、S2E under 命名空间、NPDM 身份双校验、语言掩码与名称一致性，并抽查文件内容摘要；检测到 S2E under 命名空间错误时可一键输出修复后的新文件（原件不动）。
- **游戏文件重组（v1.03 引入）**：独立顶层页，只读估算并按 SeedSwap `OrderedSink` 的 HOME 单调顺序重排物理块，使带 DLC / Switch 2 Edition 的 NUP 可零 `romfs.bin.part` 直装、避免主机端重组占用双倍空间；另存与文件夹压制前自动预分析并询问是否重组，支持取消与失败降级告知，原件始终只读。

## 运行要求

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` 为纯托管依赖，无需额外安装原生库或外部工具。

## 构建

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

单文件版产物为 `publish-single\NupEditor.exe`（v1.0.3 的 GitHub Release 自动编译产物为 790,339 B / 约 772 KB，SHA256 `0772bd04316a200b9a95766bdc47ec04e461ab2e4d370a655432b619c399bded`；需已安装 .NET 8 Desktop Runtime x64）。

### GitHub Release 自动构建

`.github/workflows/release.yml` 由 GitHub Actions（Windows）在 **发布 Release**（`release: published`）时自动触发，也可在仓库 **Actions → Build Release → Run workflow** 手动触发（默认编译所选分支，通常为 `main`）：检出对应 tag 或分支源码 → 运行离线核心回归测试 → 按上述参数编译单文件版 → 输出 Actions Artifact `NupEditor-win-x64` 并在构建摘要中记录 SHA256；Release 触发时还会将 `NupEditor.exe` 作为附件上传到该 Release。普通 `push` / `pull request` / 草稿保存均不会触发编译；产物运行仍需 .NET 8 Desktop Runtime x64。

## 测试

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` 包含 UI 布局与四页结构、图标命名、Title ID 派生、GB 商店标题过滤、元数据读写、出版社、归档压制/解包、S2E 包归属校验、完整性诊断与修复、文件夹元数据、长标题 TLV 0004、packed NACP、TLV 0000 NPDM 规范化等 13 项核心回归，以及 `test-pack-homedirect-synth`（重组压制与另存串联）、`test-homeorder-estimate` / `test-homeorder-apply` 等专项模式；另可用 `test-diagnose-file <nup>` 对任意文件做只读诊断。

## 文档

- [用户使用说明.md](用户使用说明.md) / [用户使用说明.docx](用户使用说明.docx)：面向最终用户的操作步骤与常见问题。
- [使用说明.md](使用说明.md)：功能变更记录与实现/验证说明。

## 目录结构

| 文件 | 说明 |
|---|---|
| `Form1.cs` | WinForms 主界面、交互逻辑与图标副本保存 |
| `NupCore.cs` | NUP 元数据解析、角色判定、NACP/TLV 构造与回写 |
| `NupArchive.cs` | NUP 容器读取、解包、压制与校验 |
| `NupDiagnostics.cs` | 只读完整性诊断与 S2E under 命名空间修复 |
| `NupHomeOrder.cs` | HOME 单调顺序只读估算与 copy-on-write 重组复验 |
| `TitleIdLookup.cs` | 官方 eShop 查询、候选接口与页面解析 |
| `IconProcessor.cs` | 图标下载与 256×256 JPEG 预处理 |
| `Program.cs` | 程序入口 |
| `NupCoreTest/` | 回归测试项目 |

## 许可与免责

本项目仅供个人学习与合法拥有的游戏文件维护使用，请勿用于绕过版权保护或分发受版权保护的内容。使用本工具修改文件前请自行备份。

---

# NUP Manager (NupEditor)

A Windows desktop tool for the Nintendo Switch 2 NUP format: reads and writes game metadata with SeedSwap multi-pkg semantics, plus NUP unpacking and game-folder packing. The UI is bilingual (简体中文 / English), switchable from the top toolbar (first launch follows the system language).

## Features

- **Structure-aware metadata editing**: enumerates all pkgs, resolves metadata and install identity by `base / newest / under / addon` role, writes to `newest` by default; supports in-place edits and backing up the original.
- **Title ID online lookup**: queries the US / GB / JP / HK official Nintendo eShops in parallel for game name, publisher, nsuid, supported languages, and icon; update-patch (`04...`) and DLC (`05...`) IDs automatically fall back to the base game ID.
- **Local icon copies**: after downloading and preprocessing to a 256×256 JPEG, icons can be saved to the program's `icon/` folder, named after the official English title (colons become `-`, other illegal characters removed, with a space added to prevent word-joining).
- **Standalone unpack / pack**: unpack selected pkgs to `control / exefs / romfs`, or pack a NUP from a game folder; supports raw / zstd (multi-frame) / LZ4B, per-file SHA-256 re-verification and atomic `.partial` commit; the source folder stays read-only and overrides are applied in memory.
- **Integrity diagnostics with one-click repair**: read-only checks of container structure and digests, S2E under namespace, NPDM identity double-check, language mask and name consistency, plus file-content digest spot checks; S2E under namespace errors and nameless declared-supported languages get a one-click repair writing a new file (original untouched), and a fix-status line explains per-failure what is auto-fixable and what needs manual handling.

## Requirements

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` is a pure-managed dependency; no native libraries or external tools need installing.

## Build

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

The single-file artifact is `publish-single\NupEditor.exe` (~760 KB; requires the .NET 8 Desktop Runtime x64).

## Tests

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` covers UI layout, icon naming, Title ID derivation, GB store title filtering, metadata read/write, publisher handling, archive pack/unpack, S2E package ownership checks, integrity diagnostics and repair, and folder metadata (12 regression tests); `test-diagnose-file <nup>` also runs a read-only diagnosis on any file.

## Documentation

- [用户使用说明.md](用户使用说明.md): end-user steps and FAQ (bilingual).
- [使用说明.md](使用说明.md): change log and implementation/verification notes (bilingual).

## Layout

| File | Description |
|---|---|
| `Form1.cs` | WinForms main UI, interaction logic, icon-copy saving |
| `NupCore.cs` | NUP metadata parsing, role determination, NACP/TLV build and write-back |
| `NupArchive.cs` | NUP container reading, unpack, pack, and verification |
| `NupDiagnostics.cs` | Read-only integrity diagnostics and S2E under-namespace repair |
| `TitleIdLookup.cs` | Official eShop lookup, candidate APIs, page parsing |
| `IconProcessor.cs` | Icon download and 256×256 JPEG preprocessing |
| `Lang.cs` | Bilingual string tables and language switching |
| `Program.cs` | Entry point |
| `NupCoreTest/` | Regression test project |

## License and Disclaimer

For personal study and maintaining legally owned game files only; do not use it to bypass copyright protection or distribute copyrighted content. Back up files before editing with this tool.
