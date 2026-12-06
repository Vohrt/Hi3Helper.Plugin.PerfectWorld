<div align="center">

# Hi3Helper.Plugin.PerfectWorld

为 [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) 开发的 **完美世界 `pw_sdk` / PatcherSDK** 第三方插件集合。

**《异环 / Neverness To Everness》** *（中国大陆 · Bilibili · 国际服 · 台港澳）* &nbsp;·&nbsp; **《女神异闻录：夜幕魅影 / P5X》** *（中国大陆）*

[English](README.md) &nbsp;|&nbsp; 简体中文 &nbsp;·&nbsp; [下载插件](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) &nbsp;·&nbsp; [构建与发版](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/actions/workflows/release.yml) &nbsp;·&nbsp; [反馈问题](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/issues)

</div>

> [!IMPORTANT]
> 本仓库由社区维护，并非 Collapse Launcher、完美世界、Hotta Studio、艾玩天地或 ATLUS 官方插件。使用中遇到的问题请在本仓库提交 Issue。

---

## 支持的游戏与区服

| 插件 | 游戏 | 区服预设（Collapse 原生切换） | App ID | 官方启动器 |
| ---- | ---- | ----------------------------- | ------ | ---------- |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **异环**（Neverness To Everness） | `Mainland China`、`Bilibili` | `1289` | `NTELauncher\NTEGame.exe` |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **异环**（Neverness To Everness） | `Global` | `3000001` | `NTEGlobal\NTEGlobalGame.exe` |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **异环**（Neverness To Everness） | `TW/HK/MO` | `2000013` | `NTETW\NTETWGame.exe` |
| `Hi3Helper.Plugin.P5X` (`P5X.dll`) | **女神异闻录：夜幕魅影**（P5X） | `Mainland China` | `1264` | `P5XLaunch\P5XGame.exe` |

《异环》的 4 个区服采用 Collapse 原生多区服预设，各自指向独立的本地安装目录、插件配置与媒体缓存，切换方式与 Collapse 内置游戏保持一致。

## 核心功能

* **无感隐身启动 + 官方原厂登录**：登录认证与反作弊完全走官方通道（无逆向登录协议或封号隐患），默认通过 `CREATE_SUSPENDED` + `PwAutoClick.dll`（`DWMWA_CLOAK` + `/mute /disableVideo`）让官方 Qt 启动器全程在后台隐身完成自检与自动启动——0 闪烁、不抢焦点、无任务栏/托盘残影；进入游戏后的官方登录/扫码浮层（`QGameCoverWnd`）不受影响，遇冲突/更新/报错弹窗或超时时自动显形兜底。
* **MD5 强校验下载与多跳 HDiffPatch 增量更新**：支持全新安装、已有目录自动识别、`.tmp.identity` 断点续传、HTTP 206 严格校验、512 MiB 磁盘预检、进程占用保护，以及基于上游 `SharpHPatchZ` v3 的无 2 GiB 上限多跳 `HDIFF13` 差分（Dijkstra 最短下载字节路径）。
* **版本预下载**：自动识别官方开放的 `PreReleaseStatus / Branch / Version` 预载通道，按内容寻址缓存差分与资源并在正式更新时直接复用。
* **异环按需语音管理**：全新安装不捆绑多余语音包；更新时自动保留并增量同步磁盘上已安装的语音，亦可在游戏设置页按语种（中 / 日 / 英 / 韩）手动开关预装。
* **原生游戏设置页与 PNG 叠加层合成器**：支持调整启动方式、图形 API（DX11 / DX12）、动态视频背景、语音偏好，以及**版本标语（Slogan）与自定义 Logo** 图层的画布分辨率、来源（`builtin` / 本地 PNG / HTTPS PNG）、X/Y 坐标、宽高与不透明度（纯 C# 零依赖 RGBA 合成）。
* **多区服实时主页媒体与五语本地化**：拉取各区服实时背景图/视频、官方公告、轮播 Banner 与社媒入口（支持异环国际服多语言页面及台服 Iwplay 独立接口）；界面文案零反射动态跟随 Collapse 切换 `zh-CN`、`zh-TW`、`en-US`、`ja-JP`、`ko-KR`。
* **官方 `PatcherSDK` 状态同步与完整性导出**：自动维护官方启动器记账（含 ZLib + AES-128-CBC 加密 `<RemoteContent>`、写入前自动备份最新 5 份、失败原子回滚），并提供 `CheckGameIntegrity` / `RepairGame` 原生导出。
* **内置插件自动更新**：导入一次后，Collapse 启动时自动通过 `release` 分支双镜像检查并校验更新 `NTE.dll` / `P5X.dll`。

## 界面预览

| 异环（Neverness To Everness） | 女神异闻录：夜幕魅影（P5X） |
| :---------------------------: | :-------------------------: |
| <img alt="Collapse 中的异环主页" src="https://github.com/user-attachments/assets/c4fa96c9-304a-4eca-bb7f-cfced7cd947a" /> | <img alt="Collapse 中的 P5X 主页" src="https://github.com/user-attachments/assets/051ea68d-bede-4061-bd5f-983ae93a042b" /> |

## 安装与自动更新

需要 Windows 10/11 x64，以及支持 **Plugin Core API `0.1.7.0`** 的 Collapse Launcher。

1. 前往 [Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) 下载最新的 `NTE_*.zip` 和/或 `P5X_*.zip`。
2. 打开 Collapse 的 **设置 → 插件管理**，选择导入插件压缩包 `.zip`。
3. 重启 Collapse，在游戏列表中选择 **Neverness To Everness**（及对应区服）或 **Persona 5: The Phantom X**。
4. 点击 **安装游戏** 或 **定位游戏** 绑定已有的官方客户端目录。

> **自动更新**：导入后 Collapse 会通过双镜像（`raw.githubusercontent.com` + `github.com/.../raw/...`）读取本仓库 `release` 分支的 `manifest.json`，发现新版本后自动下载并经 MD5 校验替换。

## 启动方式与设置说明

在 Collapse 对应游戏的 **游戏设置 → Perfect World 插件设置** 中可按游戏/区服独立调整：

| 启动方式 | 行为说明 |
| -------- | -------- |
| **自动点击「开始游戏」（推荐）** | 通过 `CREATE_SUSPENDED` + `QueueUserAPC` 在官方 Qt 启动器创建窗口前注入随包内嵌的原生 `PwAutoClick.dll`，待日志就绪后触发真实的「开始游戏」按钮，完整保留异环的进程内语音对账。配合默认开启的 **无感隐身启动（隐藏官方启动器窗口）**，启动器全程隐身静音运行（`DWMWA_CLOAK` + `/mute /disableVideo`），遇冲突/更新/报错或超时自动显形。需要以**管理员权限**运行 Collapse；未提权时自动回退至 `/autoplay`。 |
| **使用 `/autoplay` 快速直启** | 直接携带 `/launcher /directly /autoplay` 启动 `NTEGame.exe` / `P5XGame.exe`，无需注入，但会跳过异环的进程内语音检查。 |
| **仅打开官方启动器** | 正常打开官方启动器，由玩家手动登录与点击开始。 |

* **自定义启动参数**：在 Collapse 中填写自定义启动参数时，会自动优先尊重自定义参数（跳过图形 API 附加项与自动点击）。
* **装饰叠加层**：异环（官方版本标语 + 可选自定义 Logo）与 P5X（可选自定义 Logo）均支持填写 `builtin`、本地 PNG 绝对路径或 `https://` PNG 链接，并自由微调画布尺寸、坐标、宽高与透明度。

## 架构与从源码构建

项目采用 **可复用发行商 Core + 每游戏薄插件** 架构。扩展新的 `pw_sdk` 游戏通常只需新建薄插件工程并提供 `PerfectWorldGameConfig` 与 `PerfectWorldNewsConfig`。

```text
Hi3Helper.Plugin.PerfectWorld/
├── Hi3Helper.Plugin.Core/        # Collapse 插件 SDK 子模块（API 0.1.7.0）
├── SharpHDiffPatch.Core/         # 上游 SharpHPatchZ v3 子模块（无 2 GiB 上限）
├── Hi3Helper.PerfectWorld.Core/  # 发行商 Core（下载、多跳差分、预下载、媒体、PNG 合成、五语本地化、PwAutoClick）
├── Hi3Helper.Plugin.NTE/         # 异环薄插件（国服 / B 站 / 国际服 / 台港澳四预设）
├── Hi3Helper.Plugin.P5X/         # P5X 薄插件（国服预设）
├── scripts/                      # 包内容/PE32+ 门禁与原生 COM ABI 冒烟测试脚本
├── CompileAOTAndShip.bat         # 一键 NativeAOT 编译 + Indexer + 门禁自检
└── Indexer.exe                   # Collapse 官方 PluginPackerAndIndexer（v1.3.0）
```

### 环境要求

* [.NET SDK **11.0**](https://dotnet.microsoft.com/download/dotnet/11.0)
* NativeAOT 发布需安装带 **“使用 C++ 的桌面开发”** 工作负载的 **Visual Studio 2022/2026**（提供 `link.exe` 与 Windows SDK）

### 编译与门禁验证

```powershell
# 递归克隆仓库（含子模块）
git clone --recursive https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld.git

# 快速托管编译检查
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Debug

# 一键 NativeAOT 编译 + 打包索引 + 门禁自检（1=NTE, 2=P5X；1=体积, 2=速度, 3=调试, 4-6=无反射）
.\CompileAOTAndShip.bat 1 2
```

等价手动发布命令（请使用 `/p:PluginVersion=...`，切勿传入全局 `/p:Version=...`，避免覆盖子模块 `Hi3Helper.Plugin.Core` 的 `0.1.7.0` 标准版本）：

```powershell
dotnet publish Hi3Helper.Plugin.NTE/Hi3Helper.Plugin.NTE.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.1.0
.\Indexer.exe Hi3Helper.Plugin.NTE\publish\Release
.\scripts\Test-PerfectWorldPackage.ps1 -PublishDir Hi3Helper.Plugin.NTE\publish\Release -Game NTE -ExpectedPluginVersion 1.1.0
.\scripts\Test-PerfectWorldNativePlugin.ps1 -DllPath Hi3Helper.Plugin.NTE\publish\Release\NTE.dll -Game NTE -ExpectedPluginVersion 1.1.0
```

* `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick.dll` 已预编译并提交，普通构建无需手动编译 C++；仅在修改 C++ 源码后在 *x64 Native Tools* 命令行执行 `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick/build.ps1` 重建即可。
* 正式版本通过 `.github/workflows/release.yml` 自动完成 NativeAOT 发布、去符号、官方索引、PE32+ 与 COM ABI 门禁、GitHub Releases 发布及 `release` 分支自更新 CDN 同步。

## 致谢与许可

* 基于 [Hi3Helper.Plugin.Core](https://github.com/CollapseLauncher/Hi3Helper.Plugin.Core) 与 [SharpHDiffPatch.Core](https://github.com/CollapseLauncher/SharpHDiffPatch.Core) 构建。
* 源代码以 [MIT 许可证](LICENSE) 发布；所有游戏素材与商标归各自权利人所有。
