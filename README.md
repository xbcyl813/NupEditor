# NUP 管理器（NupEditor）

简体中文 | [English](README.en.md)

面向 Nintendo Switch 2 NUP 格式的 Windows 桌面工具，支持按 SeedSwap 多 pkg 语义读取与回写游戏元数据，以及 NUP 解包与游戏文件夹压制。

窗口标题为「NUP 管理器 v1.0.4  2026-12-29」，程序集与可执行文件名为 `NupEditor.exe`。

## 功能

- **结构感知的元数据编辑**：枚举全部 pkg，按 `base / newest / under / addon` 角色解析元数据与安装身份，默认写入 `newest`；支持原地修改与备份原文件。
- **Title ID 联网查询**：并行查询 US / GB / JP / HK 四个任天堂官方 eShop，获取游戏名、发行商、nsuid、支持语言与图标；更新补丁（`04...`）与 DLC（`05...`）ID 自动回退到对应游戏本体 ID 查询。
- **本地图标副本**：联网下载并预处理为 256×256 JPEG 后，可同步保存到程序目录 `icon/`，文件名取官方英文名（冒号替换为 `-`，其余非法字符删除并防粘连补空格）。
- **独立解包 / 压制**：按 pkg 勾选解包为 `control / exefs / romfs`，或从游戏文件夹压制 NUP；支持 raw / zstd（含多帧）/ LZ4B，逐文件 SHA-256 复验与 `.partial` 原子提交；压制时源文件夹只读，覆盖内容在内存中完成。
- **游戏诊断与修复**：顶层「游戏诊断与修复」页先做只读体检，再按检出结果启用对应修复按钮，全部先 dry-run 预览、另存新文件、原件不动。检查覆盖容器结构与摘要、TOC 位置（尾部 TOC 判为 FAIL 并明确指出会导致 MTP 流式安装失败）、S2E under 命名空间、S2E `merged_romfs` 四标记、NPDM 身份双校验、NSO 段头自洽、版本四处一致性、NACP 完整性（缺 TLV 0002 / 存档与缓存容量等于 HOME 兜底值）与语言掩码/名称一致性；「全量 SHA-256 校验」为默认不勾选的可选项，勾选后逐文件核对实际数据与记录摘要（大包需数分钟），可提前拦下 SeedSwap 安装时的 checksum/damaged 故障。定点修复包括：文件级定点替换（从坏文件列表选目标，用同 title 旧版本 `.nup` 或本地完好文件作 donor，支持共享 extent / codec 0/1/2，提交前全量复验 SHA-256 与非替换区逐字节 0 DIFF）、`pkg.version == 0` 一键补齐、`startup_user_account (0x3025)` 一键设 1、NACP `0x302C` 安全补中文位（拒绝 `0xFFFF`）、**完全补齐 NACP**（缺失 TLV 0002 时从包内 TLV 0005/0006/0004 与 `main.npdm` ACI0 FAC 的 `save_data_owner_ids` 合成 16 KiB control.nacp，存档/缓存大小可填写，默认 512 / 1024 MiB 高于 HOME 兜底值；同步 meta TLV 0002/0004/0006 与包内 `control.nacp` 文件记录，payload 零改动、UUID 不变，输出 `<原名>_nacpfix.nup`）、S2E under 命名空间修复。
- **游戏文件重组（v1.03 引入）**：独立顶层页，只读估算并按 SeedSwap `OrderedSink` 的 HOME 单调顺序重排物理块，使带 DLC / Switch 2 Edition 的 NUP 可零 `romfs.bin.part` 直装、避免主机端重组占用双倍空间；另存与文件夹压制前自动预分析并询问是否重组，支持取消与失败降级告知，原件始终只读。
- **TOC 前置修复（v1.0.4，「游戏诊断与修复」页）**：针对 TOC 被追加到文件尾部导致 SeedSwap MTP 流式安装报 `A code/control range was read before the stream cache was ready` 的布局，在诊断完成后提供独立轻量操作：只把 TOC 搬到 `0x80`、同步 `sb.toc_off` 与 `sb.file_size`，payload 逐字节不动、无需整包重排；默认输出 `<原文件名>_tochdr.nup`，输出后全量复验 TOC SHA-256 / UUID / 结构与 payload SHA-256 并自动复验新文件，原件始终只读。

## 运行要求

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` 为纯托管依赖，无需额外安装原生库或外部工具。

## 构建

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

单文件版产物为 `publish-single\NupEditor.exe`（当前 v1.0.4 覆盖附件为 860,389 B / 约 840 KB，SHA256 `587479205bf9432c2e58988840112c8846b745a816aa0ac73d671904445b99c7`；需已安装 .NET 8 Desktop Runtime x64）。

### GitHub Release 自动构建

`.github/workflows/release.yml` 由 GitHub Actions（Windows）在 **发布 Release**（`release: published`）时自动触发，也可在仓库 **Actions → Build Release → Run workflow** 手动触发（默认编译所选分支，通常为 `main`）：检出对应 tag 或分支源码 → 运行离线核心回归测试 → 按上述参数编译单文件版 → 输出 Actions Artifact `NupEditor-win-x64` 并在构建摘要中记录 SHA256；Release 触发时还会将 `NupEditor.exe` 作为附件上传到该 Release。普通 `push` / `pull request` / 草稿保存均不会触发编译；产物运行仍需 .NET 8 Desktop Runtime x64。

## 测试

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` 包含 UI 布局与四页结构、图标命名、Title ID 派生、GB 商店标题过滤、元数据读写、出版社、归档压制/解包、S2E 包归属校验、完整性诊断与修复、文件夹元数据、长标题 TLV 0004、packed NACP、TLV 0000 NPDM 规范化、尾部 TOC 诊断与轻量前置修复、定点替换 / 版本 0.0.0 / NACP 字段修复 / 完全补齐 NACP（含 NPDM save owner 解析）、B 档只读诊断增强等 19 项核心回归，以及 `test-pack-homedirect-synth`（重组压制与另存串联）、`test-homeorder-estimate` / `test-homeorder-apply`、`test-surgical-file <nup> <目标> <donor> <输出>` 等专项模式；另可用 `test-diagnose-file <nup> [--full-sha]` 对任意文件做只读诊断。

## 文档

- [用户使用说明.md](用户使用说明.md) / [用户使用说明.docx](用户使用说明.docx)：面向最终用户的操作步骤与常见问题。
- [使用说明.md](使用说明.md)：功能变更记录与实现/验证说明。

## 目录结构

| 文件 | 说明 |
|---|---|
| `Form1.cs` | WinForms 主界面、交互逻辑与图标副本保存 |
| `NupCore.cs` | NUP 元数据解析、角色判定、NACP/TLV 构造与回写 |
| `NupArchive.cs` | NUP 容器读取、解包、压制与校验 |
| `NupDiagnostics.cs` | 只读诊断（容器 / TOC / S2E / NPDM / NSO / 版本 / NACP 完整性 / 语言 / 全量 SHA-256）与 S2E under 命名空间修复 |
| `NupSurgicalFix.cs` | 定点修复引擎：文件级定点替换、version 0.0.0、NACP 0x3025/0x302C 安全修复、完全补齐 NACP（TLV 0002 + 存档/缓存容量 + NPDM save owner），统一 dry-run / `.partial` 原子提交 / 全量复验 |
| `NupHomeOrder.cs` | HOME 单调顺序只读估算与 copy-on-write 重组复验 |
| `NupTocRelocate.cs` | 尾部 TOC 前置轻量修复与全量 SHA-256 复验 |
| `TitleIdLookup.cs` | 官方 eShop 查询、候选接口与页面解析 |
| `IconProcessor.cs` | 图标下载与 256×256 JPEG 预处理 |
| `Program.cs` | 程序入口 |
| `NupCoreTest/` | 回归测试项目 |

## 许可与免责

本项目仅供个人学习与合法拥有的游戏文件维护使用，请勿用于绕过版权保护或分发受版权保护的内容。使用本工具修改文件前请自行备份。
