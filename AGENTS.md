# AGENTS.md — Hi3Helper.Plugin.PerfectWorld

为 [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) 开发 **完美世界 `pw_sdk` / PatcherSDK** 第三方插件集合，采用 **可复用发行商 Core + 每游戏薄插件** 架构。
当前支持：**《异环 / Neverness To Everness》**（UE5，中国大陆 / Bilibili / 国际服 / 台港澳 4 个 Collapse 原生区服预设）、**《女神异闻录：夜幕魅影 / P5X》**（Unity IL2CPP，中国大陆 / 台港澳 / 韩服 / 东南亚 4 个 Collapse 原生区服预设）与 **《幻塔 / Tower of Fantasy》**（UE4，中国大陆 / 国际服[含欧美·日·韩·东南亚统一客户端] / 台港澳 3 个 Collapse 原生区服预设）。

---

## 仓库结构与模块地图

> 本仓库位于 `Hi3Helper.Plugin.PerfectWorld\`；如本地存在同级宿主目录 `..\Collapse\`（`CollapseLauncher/Collapse`），**默认只读，不修改宿主源码**。

```text
Hi3Helper.Plugin.PerfectWorld/
├── Hi3Helper.Plugin.Core/              # 只读子模块：Collapse Plugin SDK (v0.1.7.0, .NET 11)
├── SharpHDiffPatch.Core/               # 只读子模块：上游 SharpHPatchZ v3 (无 >2 GiB 限制)
├── Hi3Helper.PerfectWorld.Core/        # 发行商 Core (AssemblyName: PerfectWorld.Core, .NET 11)
│   ├── PerfectWorldGameConfig.cs       # 每游戏/区服不可变声明式配置 + CDN/分支 URL 构造
│   ├── Management/
│   │   ├── PerfectWorldGameManager.cs          # 版本/分支探测、安装定位、并发冷启动预热
│   │   ├── PerfectWorldGameInstaller*.cs       # 全量安装 / Dijkstra 多跳 HDIFF13 差分 / 预下载 / 启动器更新 / 语音 pak
│   │   ├── PerfectWorldPerFileProgressTracker.cs # 并发下载单焦点逐文件进度上报（防内圈抽搐）
│   │   ├── PerfectWorldGameLauncher.cs         # 静默/隐身启动调度、50ms 动态日志监控、显形看门狗、DX11/12 传递
│   │   ├── LauncherAutoClickSession.cs         # CREATE_SUSPENDED + x64/WOW64-x86 预注入与 4 路生命周期事件
│   │   ├── PerfectWorldGameSettings.cs         # 原生 GameSettingsPage + 按区服持久化 JSON
│   │   ├── PerfectWorldGameIntegrity.cs        # 独立完整性校验/修复原生导出
│   │   └── Api/                                # 清单、PatcherSDK 状态同步 (AES+ZLib)、各区服媒体与公告接口
│   ├── Localization/PerfectWorldLocalization.cs # 零反射 5 语言动态本地化 (zh-CN/zh-TW/en-US/ja-JP/ko-KR)
│   ├── Native/PwAutoClick/                     # PwAutoClick.cpp + build.ps1 -> 嵌入 ../PwAutoClick.dll & ../PwAutoClick_x86.dll
│   └── Utils/                                  # PatcherXml0 加解密、纯 C# RGBA PNG 合成器、qres 提取、进程探针
├── Hi3Helper.Plugin.NTE/               # 异环薄插件 (AssemblyName: NTE；4 区服配置见 NteRegionConfigs.cs)
├── Hi3Helper.Plugin.P5X/               # P5X 薄插件 (AssemblyName: P5X；4 区服配置见 P5xRegionConfigs.cs)
├── Hi3Helper.Plugin.ToF/               # 幻塔薄插件 (AssemblyName: ToF；3 区服配置见 TofRegionConfigs.cs)
├── Directory.Build.targets             # 隔离传向子模块的 Version* 属性，按 /p:PluginVersion 生成 PluginVersion.g.cs
├── Indexer.exe                         # 官方 Collapse PluginPackerAndIndexer v1.3.0 (.NET 11)
├── CompileAOTAndShip.bat               # 一键 NativeAOT 发布 + 去符号 + Indexer + 门禁
├── scripts/
│   ├── Test-PerfectWorldPackage.ps1    # PE32+ (无 CLR 头) 与包内容门禁
│   └── Test-PerfectWorldNativePlugin.ps1 # 原生 COM vtable 冒烟测试（多预设/设置页/5 语/完整性导出）
└── .github/workflows/                  # build.yml (PR/push 构建+COM 门禁) / release.yml (正式发版+CDN 同步)
```

### 扩展新 `pw_sdk` 游戏 / 区服
- **新增同游戏区服**（如 NTE / P5X）：在 `NteRegionConfigs.cs` / `P5xRegionConfigs.cs` 新增区服描述符（使用 Collapse 宿主 `_GameClientRegions` 内置英文 `ZoneName` 键与独立 `SettingsProfileKey`），加入对应 `All` 列表并在 `Plugin.cs` 注册即可自动作为独立预设加载。
- **新增新 `pw_sdk` 游戏**：参考 `Hi3Helper.Plugin.P5X` 新建薄插件工程，提供 `PerfectWorldGameConfig` 与 `PerfectWorldNewsConfig`，并同步注册到 `.slnx`、`CompileAOTAndShip.bat`、测试脚本与 `.github/workflows/`。

---

## 当前基线与工作流约定（2026-12-14）

- **最新开发基线**：**`v1.4.0`**（线上前一正式版为 `v1.3.0` @ `776dd5b`，新增 P5X 四区服；`v1.4.0` 新增 `Hi3Helper.Plugin.ToF` 三区服与 x64/WOW64-x86 双架构 Ghost Launcher）。
- **已验证能力**：
  - `.NET 11` + `Hi3Helper.Plugin.Core` API `0.1.7.0` + `SharpHPatchZ` v3 多跳无 2 GiB 上限差分 + 预下载复用。
  - **Ghost Launcher 双架构无感隐身启动（`v1.2.0` / `v1.4.0`）**：`CREATE_SUSPENDED` + `QueueUserAPC`（x64）或 `RtlQueueApcWow64Thread`（32 位 WOW64，如幻塔国服 `WmgpMobileGame.exe`）预注入 `PwAutoClick.dll` / `PwAutoClick_x86.dll`，经 `LdrRegisterDllNotification` 挂钩 `qwindows.dll`，以 `DWMWA_CLOAK = 1` + `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` + `/mute /disableVideo` 全程隐身；游戏进程拉起后豁免游戏内 `QGameCoverWnd` 登录/支付浮层；冲突/更新/错误/`MessageBoxW`/超时自动触发 `PWAC_REVEAL_EVENT` 显形；设置页提供 `launch.hide_official_launcher`（默认开）；NTE 与幻塔均通过官方启动器原生 `Config.ini [Setting] Dx11=1/0` 与 `gameCmd=-dx12` 传递图形 API。
  - NTE（4 区服）、P5X（4 区服）与幻塔 ToF（3 区服：中国大陆 `1256` / 国际服 `1000129`［统一覆盖欧美·日·韩·东南亚］/ 台港澳 `2000003`，按 `GameID` + `Branch` 区分同路径的国服与台服 `WmGpLaunch`）均支持共享 4.5s 并发冷启动预热、按需语音保留与同步（NTE）、原生 `GameSettingsPage` + 纯 C# PNG 叠加层合成器、零反射 5 语本地化、`PatcherSDK` 加密 `<RemoteContent>` + 自动备份/原子回滚、并发下载单焦点进度上报。
- **发布与真机习惯**：用户使用安装版 Collapse（当前 `1.84.10`）；**不要直接部署到本地 `_plugins\`**，本地验证通过后推送 `origin/main` 并触发 GitHub Actions `release.yml` 发版，由 Collapse 自更新拉取验证。
- **工具链命令提示**：
  - 沙箱内 `git` 联网走 OpenSSL：`git -c http.sslBackend=openssl fetch`；推送使用 `gh` 凭据助手：`git -c http.sslBackend=openssl -c "credential.helper=" -c "credential.helper=!gh auth git-credential" push origin main`。
  - `gh` CLI 位于 `C:\Program Files\GitHub CLI\gh.exe`（已登录 `Vohrt`，含 `repo`/`workflow` 权限）。

---

## 构建 / 验证 / 发版命令

```powershell
# 1. 快速托管编译检查（三套配置插件工程均应 0 错误 0 警告）
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Debug
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Release
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c ReleaseNoReflection

# 2. 重建原生辅助 DLL（仅修改 PwAutoClick.cpp 后需要）
powershell -ExecutionPolicy Bypass -File .\Hi3Helper.PerfectWorld.Core\Native\PwAutoClick\build.ps1

# 3. 一键 NativeAOT 编译 + 索引 + 门禁（<游戏 1=NTE 2=P5X 3=ToF> <优化 1=Size 2=Speed 3=Debug 4-6=NoReflection>）
.\CompileAOTAndShip.bat 1 2

# 4. 手动 NativeAOT 发布（务必使用 /p:PluginVersion=...，绝不可用全局 /p:Version=...）
$env:PATH = "C:\Program Files (x86)\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish Hi3Helper.Plugin.ToF\Hi3Helper.Plugin.ToF.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.4.0

# 5. 包内容与 COM ABI 门禁（改动脚本后须在 powershell 5.1 与 pwsh 7 双环境实测）
.\scripts\Test-PerfectWorldPackage.ps1 -PublishDir <dir> -Game ToF -ExpectedPluginVersion 1.4.0
.\scripts\Test-PerfectWorldNativePlugin.ps1 -DllPath <dir>\ToF.dll -Game ToF -ExpectedPluginVersion 1.4.0

# 6. 触发 GitHub Actions 统一正式发版（仅支持全游戏一次性发布为单一 `vA.B.C` Release，且版本号须严格大于历史版本，资产仅保留各游戏 `.zip`）
$env:PATH = "C:\Program Files\GitHub CLI;$env:PATH"
gh workflow run release.yml -R Vohrt/Hi3Helper.Plugin.PerfectWorld --ref main -f version=1.5.0 -f publish_profile=ReleasePublish-O2 -f prerelease=false
```

---

## 工程红线与避坑清单

### 构建与发版
1. **禁止全局 `/p:Version=...`**：会覆盖子模块 `Hi3Helper.Plugin.Core` 程序集版本，破坏 `PluginStandardVersion`（`0.1.7.0`）；必须传 `/p:PluginVersion=...`。
2. **NativeAOT 发布勿加 `--no-restore`**：`dotnet restore -r win-x64` 后再 `publish --no-restore` 会静默降级成 ~497 KB 托管 DLL（可被 `Test-PerfectWorldPackage.ps1` 的 CLR 头检查拦住）。
3. **沙箱内执行 `Indexer.exe`**：工作区根 `Indexer.exe` 在低完整性沙箱内直接运行可能报 `0xC0000142`（CI 正常）；本地沙箱自测需先拷贝到可执行临时/scratch 目录再运行。
4. **保持子模块干净**：绝不修改 `Hi3Helper.Plugin.Core` 与 `SharpHDiffPatch.Core` 源码；若本地 `dotnet publish` 触碰了 `Hi3Helper.Plugin.Core/packages.lock.json`，提交前执行 `git -C Hi3Helper.Plugin.Core checkout -- packages.lock.json`。`SharpHPatchZ` v3 的 `HPatch.Patch` 返回 `PatchResult` 不抛异常，必须显式检查 `result.Exception`。

### COM ABI、宿主生命周期与本地化
5. **原生 COM 互操作**：NativeAOT 输出 `NTE.dll` / `P5X.dll`（导出 `TryGetApiExport`）。`MANUALCOM`（`ReleaseNoReflection`）下 `GetPlugin()` 与 `GetPresetConfig()` 返回原始 `IUnknown*`，调用前须经 vtable slot 0 做 `QueryInterface`；PowerShell 7 中 `Marshal.QueryInterface` 传 `ref Guid` 会触发 `CS9191`，探针脚本须走原生 vtable 委托。
6. **同步状态查询 + 多预设并发预热**：`IGameVersion.GetGameState()` 同步无 await；本地版本靠懒读磁盘，远端版本靠 `InitAsync` 预取。Collapse 的 `PluginInfo.Initialize` **串行** `foreach` 等待各预设的 `InitAsync`，多区服插件必须共享单次**并发**预热（统一 4.5s 上限），避免海外 CDN 慢/超时导致启动耗时成倍放大。
7. **区服键不可本地化**：Collapse 以 `launcherMetadataConfig[GameName][ZoneName]` 作持久键并用宿主 `_GameClientRegions` 翻译显示名。`GameName`、`ZoneName`（`Mainland China` / `Bilibili` / `Global` / `TW/HK/MO` / `Korea` / `Southeast Asia`）、`ProfileName` 必须保持语言无关的英文常量，仅对展示文本与设置页做 5 语本地化。
8. **先要背景、后给路径**：宿主先调 `GetBackgroundEntries` 再 `SetGamePath`。媒体侧必须按 `EffectiveProfileKey`（区分同 `AppId` 的 CN 与 Bilibili）持久化 `install.path` 并在首次加载复用。
9. **分支自适应**：`config.GameResBranch` 仅作种子；拼资源 URL 一律使用 `Manager.EffectiveGameResBranch`。

### 下载、PatcherSDK 与 Ghost Launcher
10. **并发下载单槽位进度抽搐**：Collapse 内圈 `ProgressRingPerFile` 只有一个全局单文件进度槽位（`SharedStaticV1Ext.InvokePerFileProgress`）。并发下载时绝不可让多线程直接互相覆盖上报，必须统一经 `PerfectWorldPerFileProgressTracker` 锁定单一焦点文件至完成/中止后再 FIFO 切换，且回调在锁外触发防反向 P/Invoke 死锁。
11. **`PatcherSDK` 记账同步**：安装/更新后须同步写出 `PatcherSDK\config.xml`（含加密 `<RemoteContent>`）、`ResList.xml` 与 `tmp\client.xml`（写入前留存备份、失败原子回滚）；无 `tag` 结构（P5X）省略 `<Tag>`/`<BaseTag>`；NTE 按磁盘已有语音动态维护 `<BaseVerson>` 节。
12. **Ghost Launcher（`PwAutoClick.dll` / `PwAutoClick_x86.dll`）安全不变量**：
    - 绝不注入或触碰游戏本体进程（`HTGame.exe` / `P5X.exe` / `QRSL.exe`）及反作弊，仅作用于官方 Qt 启动器进程。
    - `TryStartSuspendedAndInject` 传 UTF-16 环境块必须带 `CREATE_UNICODE_ENVIRONMENT`，且必须在 `finally` 保证 `ResumeThread` 绝不留挂起进程。
    - `PwAutoClick.dll` 静态链接 `dwmapi.lib` / `shell32.lib`，`DllMain` 与 `LdrRegisterDllNotification` 回调内严禁 `LoadLibrary` 或 `CreateToolhelp32Snapshot`。
    - 窗口隐身采用 `DWMWA_CLOAK = 1` + `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`（勿强加 `WS_EX_LAYERED` 以免干扰 Qt Quick ANGLE/DirectComposition 交换链）；`NTEGame.exe` / `P5XGame.exe` 含 `requireAdministrator` 清单，非提权沙箱内自测请用 `asInvoker` 测试壳加载真实厂商 `Qt5Core.dll`/`Qt5Qml.dll`/`qwindows.dll` 验证，严禁绕过 UAC。

### 已知上游宿主问题（只跟踪，不改宿主）
- Collapse `1.84.10`（`HomePage.GameLauncher.cs` 的 `GameRunningWatcher`）：`ResizableWindowHookToken.Dispose()` 后未置 `null`，同会话二次启动游戏时对已释放 CTS 调 `CancelAsync()` 会引发未捕获 `ObjectDisposedException` 崩溃。本地宿主仓库保持只读不改。
