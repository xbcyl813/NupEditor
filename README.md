# NUP 管理器（NupEditor）

简体中文 | [English](README.en.md)

面向 Nintendo Switch 2 NUP 格式的 Windows 桌面工具，支持游戏信息查看与修改、解包与压制、游戏诊断与修复、文件重组等常用操作。

窗口标题为「NUP 管理器 v1.0.5  2026-12-30」，程序集与可执行文件名为 `NupEditor.exe`；界面提供中英双语，启动时自动跟随操作系统语言，也可在右上角随时切换。

## 功能

- **游戏信息查看与修改**：自动识别包内各版本与附加内容，默认修改最新游戏本体信息，并支持联网查询官方名称、发行商、支持语言与图标，可保存本地图标副本；修改前可备份原文件。
- **解包与压制**：按需要解包游戏文件，或从整理好的游戏文件夹压制为 NUP；压制时源文件夹保持不变。
- **游戏诊断与修复**：先只读体检，再按检出问题启用对应修复，所有修复均先预览、另存新文件、原件保持不变。包括：
  - 补齐缺失或不完整的 NACP 字段，含存档、缓存容量与语言选项，容量可按需要填写。
  - 修复版本号显示为 0.0.0 的问题。
  - 修复启动用户与语言选项缺失的问题。
  - 文件损坏时的文件替换，可用同游戏旧版本或本地完好文件替换有问题的部分（来源文件不能是当前诊断包本身）。
  - 修复尾部目录位置问题，改善部分游戏安装报错；头部空间不足时可改用文件重组。
  - 按需开启全量文件校验，逐文件核对包内数据。
- **游戏文件重组**：按标准顺序重新整理包内文件，解决带 DLC / Switch 2 Edition 游戏的安装或识别问题；另存与压制前会提示是否需要重组，原件始终只读。
- **双语显示与结果提示**：界面中英双语、自动跟随系统语言，右上角可随时切换；英文界面优先显示英文游戏名，中文界面优先显示简体中文游戏名；存档、缓存设置提供悬停说明；诊断结果按严重程度用绿、橘、红区分，仅在出现警告或错误时提示可用修复，需要处理的重组结论醒目显示。

## 运行要求

- Windows 10/11 x64
- [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)

`ZstdSharp.Port` 为纯托管依赖，无需额外安装原生库或外部工具。

## 构建

```bash
dotnet build NupEditor.csproj -c Release
dotnet publish NupEditor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-single
```

单文件版产物为 `publish-single\NupEditor.exe`（v1.0.5 Release 附件为 1,011,941 B / 约 988 KB，SHA256 `31121a0991f3ea437f46b5534c8ef00837712d237ffe4acdd5311b06cf50e632`；需已安装 .NET 8 Desktop Runtime x64）。

### GitHub Release 自动构建

`.github/workflows/release.yml` 由 GitHub Actions（Windows）在 **发布 Release**（`release: published`）时自动触发，也可在仓库 **Actions → Build Release → Run workflow** 手动触发（默认编译所选分支，通常为 `main`）：检出对应 tag 或分支源码 → 运行离线核心回归测试 → 按上述参数编译单文件版 → 输出 Actions Artifact `NupEditor-win-x64` 并在构建摘要中记录 SHA256；Release 触发时还会将 `NupEditor.exe` 作为附件上传到该 Release。普通 `push` / `pull request` / 草稿保存均不会触发编译；产物运行仍需 .NET 8 Desktop Runtime x64。

## 测试

```bash
dotnet build NupCoreTest/NupCoreTest.csproj -c Release
dotnet run --project NupCoreTest/NupCoreTest.csproj -c Release --no-build -- test-ui-mode
```

`NupCoreTest` 包含 UI 布局与四页结构、图标命名、Title ID 派生、GB 商店标题过滤、元数据读写、出版社、归档压制/解包、S2E 包归属校验、完整性诊断与修复、文件夹元数据、长标题 TLV 0004、packed NACP、TLV 0000 NPDM 规范化、尾部 TOC 诊断与轻量前置修复、文件替换 / 版本 0.0.0 / NACP 字段修复 / 完全补齐 NACP（含 NPDM save owner 解析）、B 档只读诊断增强、中英双语与系统语言自动判定等 22 项核心回归，以及 `test-pack-homedirect-synth`（重组压制与另存串联）、`test-homeorder-estimate` / `test-homeorder-apply`、`test-surgical-file <nup> <目标> <donor> <输出>` 等专项模式；另可用 `test-diagnose-file <nup> [--full-sha]` 对任意文件做只读诊断。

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
| `NupSurgicalFix.cs` | 定点修复引擎：文件替换、version 0.0.0、NACP 0x3025/0x302C 安全修复、完全补齐 NACP（TLV 0002 + 存档/缓存容量 + NPDM save owner），统一 dry-run / `.partial` 原子提交 / 全量复验 |
| `NupHomeOrder.cs` | HOME 单调顺序只读估算与 copy-on-write 重组复验 |
| `NupTocRelocate.cs` | 尾部 TOC 前置轻量修复与全量 SHA-256 复验 |
| `TitleIdLookup.cs` | 官方 eShop 查询、候选接口与页面解析 |
| `IconProcessor.cs` | 图标下载与 256×256 JPEG 预处理 |
| `Program.cs` | 程序入口（先初始化语言再构建界面） |
| `L10n.cs` / `L10n.Dict.cs` | 中英双语查表、系统语言自动判定与词典 |
| `NupCoreTest/` | 回归测试项目 |

## 许可与免责

本项目仅供个人学习与合法拥有的游戏文件维护使用，请勿用于绕过版权保护或分发受版权保护的内容。使用本工具修改文件前请自行备份。
