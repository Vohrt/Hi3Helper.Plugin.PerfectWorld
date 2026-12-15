<div align="center">

# Hi3Helper.Plugin.PerfectWorld

为 [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) 开发的 **完美世界 `pw_sdk` / PatcherSDK** 第三方插件集合。

**《异环 / Neverness To Everness》** *（中国大陆 · Bilibili · 国际服 · 台港澳）* &nbsp;·&nbsp; **《女神异闻录：夜幕魅影 / P5X》** *（中国大陆 · 台港澳 · 韩服 · 东南亚）* &nbsp;·&nbsp; **《幻塔 / Tower of Fantasy》** *（中国大陆 · 国际服［欧美/日/韩/东南亚］· 台港澳）*

[English](README.md) &nbsp;|&nbsp; 简体中文 &nbsp;·&nbsp; [下载插件](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) &nbsp;·&nbsp; [CI / 发版](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/actions/workflows/release.yml) &nbsp;·&nbsp; [反馈问题](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/issues)

</div>

> [!IMPORTANT]
> 本仓库由社区维护，并非 Collapse Launcher、完美世界、Hotta Studio、艾玩天地或 ATLUS 官方插件。使用中遇到的问题请在本仓库提交 Issue。

---

## 核心优势与亮点

同类完美世界第三方启动方案往往要在“每次弹出臃肿的官方启动器窗口”与“逆向登录协议（更新即失效、渠道/风控维护重）”之间二选一。**本插件兼得无感启动体验与官方原厂安全性：**

* **全程 0 闪烁无感启动（Ghost Launcher）+ 官方原厂登录零风控**
  * 通过 `CREATE_SUSPENDED` + `QueueUserAPC`（x64）或 `RtlQueueApcWow64Thread`（32 位 WOW64 x86）在官方 Qt 启动器首帧绘制前完成 `PwAutoClick.dll` / `PwAutoClick_x86.dll` 隐身接管（`DWMWA_CLOAK` + `/mute /disableVideo`），做到 **不弹窗、无任务栏/Alt+Tab/托盘残影、不抢焦点、无背景视频 GPU 与音频开销**。
  * 账号登录、扫码/短信/2FA、Bilibili/国际服/台服 SDK 与反作弊完全走官方原厂通道（**绝不触碰游戏主进程或反作弊，无逆向登录协议与封号隐患**）。游戏内 `QGameCoverWnd` 登录/支付浮层 100% 原生可用；内置 **智能按需显形安全网**，遇到 RTSS/Afterburner 冲突、更新或报错弹窗时会自动显形，绝不静默卡死。
* **一套可复用 `pw_sdk` 发行商 Core，多游戏多区服原生支持**
  * 同时覆盖 **《异环》4 个 Collapse 原生区服预设**（`Mainland China`、`Bilibili`、`Global`、`TW/HK/MO`）、**《女神异闻录：夜幕魅影 / P5X》4 个独立 `pw_sdk` PC 区服预设**（`Mainland China`、`TW/HK/MO`、`Korea`、`Southeast Asia`）与 **《幻塔 / Tower of Fantasy》3 个独立 `pw_sdk` PC 区服预设**（`Mainland China`、统一 `Global`［欧美/日/韩/东南亚］、`TW/HK/MO`）——每个区服均拥有独立安装目录、独立设置、独立媒体与公告。
* **工业级下载与多跳 HDiffPatch 增量更新**
  * 基于上游 `SharpHPatchZ` v3 的最短字节多跳 `HDIFF13` 差分更新（**突破 2 GiB 单文件限制**）、分支变更自适应、版本预下载复用、MD5 强校验、`.tmp.identity` 断点续传与 HTTP 206 严格校验、进程占用保护、单焦点防抽搐进度上报，以及官方 `PatcherSDK` 记账同步（含加密 `<RemoteContent>` 与写入前自动备份/原子回滚），确保 Collapse 与官方启动器状态始终一致。
* **异环按需语音管理（零冗余下载）**
  * 全新安装只下基础客户端（省去多余多语语音体积）；更新时自动保留并增量同步磁盘上已有语音，同时支持在游戏设置页按语种（中 / 日 / 英 / 韩）按需预装。
* **深度融入 Collapse 的原生体验与五语界面**
  * 原生 `GameSettingsPage` 支持 DirectX 11/12（异环与幻塔）、动态视频背景、纯 C# 零依赖 **RGBA PNG 叠加层合成器**（自由微调官方版本标语与自定义 Logo 的画布、坐标、尺寸与不透明度）、各区服实时媒体与公告流、零反射 5 语动态本地化（`zh-CN` / `zh-TW` / `en-US` / `ja-JP` / `ko-KR`），以及双镜像自动更新。

---

## 支持的游戏与区服

| 插件                               | 游戏                                 | Collapse 原生区服预设                            | App ID    | 官方启动器                              |
| :--------------------------------- | :---------------------------------- | :----------------------------------------------- | :-------- | :-------------------------------------- |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **异环**（Neverness To Everness）    | `Mainland China`、`Bilibili`                     | `1289`    | `NTELauncher\NTEGame.exe`               |
|                                    |                                     | `Global`                                         | `3000001` | `NTEGlobal\NTEGlobalGame.exe`           |
|                                    |                                     | `TW/HK/MO`                                       | `2000013` | `NTETW\NTETWGame.exe`                   |
| `Hi3Helper.Plugin.P5X` (`P5X.dll`) | **女神异闻录：夜幕魅影**（P5X）       | `Mainland China`                                 | `1264`    | `P5XLaunch\P5XGame.exe`                 |
|                                    |                                     | `TW/HK/MO`                                       | `2000005` | `P5XGAT\P5XGATGame.exe`                 |
|                                    |                                     | `Korea`                                          | `1000150` | `P5XKOR\P5XKORGame.exe`                 |
|                                    |                                     | `Southeast Asia`                                 | `2000018` | `P5XLaunch\P5XGame.exe`                 |
| `Hi3Helper.Plugin.ToF` (`ToF.dll`) | **幻塔**（Tower of Fantasy）         | `Mainland China`                                 | `1256`    | `WmGpLaunch\WmgpMobileGame.exe` *(x86)* |
|                                    |                                     | `Global` *（欧美 / 日 / 韩 / 东南亚统一客户端）*     | `1000129` | `HottaLaunch\HottaGame.exe`            |
|                                    |                                     | `TW/HK/MO`                                       | `2000003` | `WmGpLaunch\WmgpMobileGame.exe`         |

《异环》、P5X 与《幻塔》的所有区服均采用与 Collapse 内置游戏一致的多区服切换设计：每个区服各自维护独立的本地客户端目录、插件配置与主页媒体缓存。

## 界面预览

| 异环（Neverness To Everness） | 女神异闻录：夜幕魅影（P5X） |
| :---------------------------: | :-------------------------: |
| <img alt="Collapse 中的异环主页" src="https://github.com/user-attachments/assets/c4fa96c9-304a-4eca-bb7f-cfced7cd947a" /> | <img alt="Collapse 中的 P5X 主页" src="https://github.com/user-attachments/assets/051ea68d-bede-4061-bd5f-983ae93a042b" /> |

---

## 安装与自动更新

需要 **Windows 10/11 x64**，以及支持 **Plugin Core API `0.1.7.0`** 的 **Collapse Launcher**。

1. 前往 [Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) 下载最新的 `NTE_*.zip`、`P5X_*.zip` 和/或 `ToF_*.zip`。
2. 在 Collapse 中进入 **设置 → 插件管理**，选择导入插件压缩包 `.zip`。
3. 重启 Collapse，在游戏列表中选择 **Neverness To Everness**、**Persona 5: The Phantom X** 或 **Tower of Fantasy**（及目标区服）。
4. 点击 **安装游戏** 全新下载，或点击 **定位游戏** 绑定已有的官方安装目录。

> **自动更新**：导入一次后，Collapse 每次启动会经双镜像（`raw.githubusercontent.com` + `github.com/.../raw/...`）检测 `release/<NTE|P5X|ToF>/manifest.json`，发现新版后自动下载并经 MD5 校验替换。

## 启动方式与设置说明

在 Collapse 对应游戏的 **游戏设置 → Perfect World 插件设置** 中可按游戏/区服独立配置：

| 设置项 | 行为说明 |
| ------ | -------- |
| **自动点击「开始游戏」** *（默认）* | 在官方 Qt 启动器创建窗口前按架构自动注入内嵌的原生 `PwAutoClick.dll`（x64）或 `PwAutoClick_x86.dll`（WOW64 x86），待日志就绪后触发真实的「开始游戏」按钮，完整保留进程内资源与语音对账。需要以**管理员权限**运行 Collapse；未提权时自动回退 `/autoplay`。 |
| **无感隐身启动（隐藏官方启动器窗口）** *（默认开启）* | 在自动点击模式下全程隐身静音运行官方启动器（`DWMWA_CLOAK` + `/mute /disableVideo`，无任务栏/托盘残影、不抢焦点）。游戏内登录浮层（`QGameCoverWnd`）不受影响；遇到 RTSS/Afterburner 冲突、更新、报错或超时时自动显形。排障时可手动关闭。 |
| **使用 `/autoplay` 快速直启** | 直接携带 `/autoplay` 启动官方启动器，无需注入，但会跳过异环的进程内语音核对。 |
| **仅打开官方启动器（手动点击）** | 正常显示官方启动器，由玩家手动操作。 |

* **图形 API（异环 & 幻塔）**：DirectX 11 / DirectX 12 通过官方启动器原生 `Config.ini [Setting]`（`Dx11=1/0`）与 `gameCmd=-dx12` 正确透传；若在 Collapse 中填写了自定义启动参数则优先尊重自定义参数。
* **装饰叠加层**：自由调整画布分辨率与 **版本标语 / 自定义 Logo** 图层（支持 `builtin`、本地 PNG 绝对路径或 `https://` PNG 链接，以及 X/Y 坐标、宽高、不透明度）。

---

## 架构与从源码构建

遵循 Collapse 的 **可复用发行商 Core + 每游戏薄插件** 架构。扩展新的 `pw_sdk` 游戏通常只需新增薄插件工程并提供 `PerfectWorldGameConfig` 与 `PerfectWorldNewsConfig`。

```text
Hi3Helper.Plugin.PerfectWorld/
├── Hi3Helper.Plugin.Core/        # Collapse 插件 SDK 子模块（API 0.1.7.0）
├── SharpHDiffPatch.Core/         # 上游 SharpHPatchZ v3 子模块（无 2 GiB 上限）
├── Hi3Helper.PerfectWorld.Core/  # 发行商 Core（下载、多跳差分、预下载、媒体、PNG 合成、五语本地化、Ghost Launcher）
├── Hi3Helper.Plugin.NTE/         # 异环薄插件（国服 / B 站 / 国际服 / 台港澳四预设）
├── Hi3Helper.Plugin.P5X/         # P5X 薄插件（国服 / 台港澳 / 韩服 / 东南亚四预设）
├── Hi3Helper.Plugin.ToF/         # 幻塔薄插件（国服 / 国际服［欧美·日·韩·东南亚］/ 台港澳三预设）
├── scripts/                      # PE32+ 包内容门禁与原生 COM ABI 冒烟测试脚本
├── CompileAOTAndShip.bat         # 一键 NativeAOT 编译 + Indexer + 门禁自检
└── Indexer.exe                   # Collapse 官方 PluginPackerAndIndexer（v1.3.0）
```

### 环境要求与构建

* [.NET SDK **11.0**](https://dotnet.microsoft.com/download/dotnet/11.0)
* NativeAOT 发布需安装带 **“使用 C++ 的桌面开发”** 工作负载的 **Visual Studio 2022/2026**

```powershell
# 递归克隆仓库（含子模块）
git clone --recursive https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld.git

# 快速托管编译检查
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Debug

# 一键 NativeAOT 编译 + 打包索引 + 门禁自检（1=NTE, 2=P5X, 3=ToF；1=体积, 2=速度, 3=调试, 4-6=无反射）
.\CompileAOTAndShip.bat 1 2
```

等价手动发布命令（请务必传 `/p:PluginVersion=...`，切勿传全局 `/p:Version=...`，以免覆盖子模块 `Hi3Helper.Plugin.Core` 的 `0.1.7.0` 标准版本）：

```powershell
dotnet publish Hi3Helper.Plugin.ToF/Hi3Helper.Plugin.ToF.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.4.0
.\Indexer.exe Hi3Helper.Plugin.ToF\publish\Release
.\scripts\Test-PerfectWorldPackage.ps1 -PublishDir Hi3Helper.Plugin.ToF\publish\Release -Game ToF -ExpectedPluginVersion 1.4.0
.\scripts\Test-PerfectWorldNativePlugin.ps1 -DllPath Hi3Helper.Plugin.ToF\publish\Release\ToF.dll -Game ToF -ExpectedPluginVersion 1.4.0
```

* `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick.dll`（x64）与 `PwAutoClick_x86.dll`（x86）已预编译并嵌入，仅在修改 `PwAutoClick.cpp` 后需要运行 `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick/build.ps1` 重建。
* 正式版本通过 `.github/workflows/release.yml` 自动完成 NativeAOT 发布、去符号、官方索引、PE32+ 与 COM ABI 门禁、GitHub Releases 发布及 `release` 自更新 CDN 同步。

## 致谢与许可

* 基于 [Hi3Helper.Plugin.Core](https://github.com/CollapseLauncher/Hi3Helper.Plugin.Core) 与 [SharpHDiffPatch.Core](https://github.com/CollapseLauncher/SharpHDiffPatch.Core) 构建。
* 源代码以 [MIT 许可证](LICENSE) 发布；所有游戏素材与商标归各自权利人所有。
