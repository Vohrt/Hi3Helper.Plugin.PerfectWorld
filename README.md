<div align="center">

# Hi3Helper.Plugin.PerfectWorld

Third-party [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) plugins for **Perfect World `pw_sdk` / PatcherSDK** games.

**Neverness To Everness** *(Mainland China · Bilibili · Global · TW/HK/MO)* &nbsp;·&nbsp; **Persona 5: The Phantom X** *(Mainland China · TW/HK/MO · Korea · Southeast Asia)* &nbsp;·&nbsp; **Tower of Fantasy** *(Mainland China · Global [EN/JP/KR/SEA] · TW/HK/MO)*

English &nbsp;|&nbsp; [简体中文](README.zh-CN.md) &nbsp;·&nbsp; [Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) &nbsp;·&nbsp; [CI / Actions](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/actions/workflows/release.yml) &nbsp;·&nbsp; [Issues](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/issues)

</div>

> [!IMPORTANT]
> Unofficial community-maintained plugin collection, not affiliated with Collapse Launcher, Perfect World, Hotta Studio, Iwplay, or ATLUS. Please report plugin issues in this repository.

---

## Why This Plugin?

Most third-party launchers for Perfect World titles force an awkward trade-off: either pop up the heavy official storefront launcher every time you hit Play, or reverse-engineer proprietary login protocols that break on updates and risk account flags. **Hi3Helper.Plugin.PerfectWorld gives you seamless launch UX *and* 100% official authentication:**

* **Zero-Flash Seamless Launch (Ghost Launcher) + Zero Account Risk**
  * Launches the official Qt launcher (both 64-bit x64 and 32-bit WOW64 x86) completely cloaked before its first window frame (`CREATE_SUSPENDED` + `DWMWA_CLOAK` + `/mute /disableVideo`) — **no popup flash, no taskbar/Alt+Tab/tray flicker, no focus steal, no background video GPU/audio load**.
  * Authentication, QR/SMS/2FA, Bilibili/Global/Iwplay SDKs, and anti-cheat stay **100% official** (never touches the game executable or reverse-engineers login protocols). In-game `QGameCoverWnd` login & payment overlays work natively, and a built-in **auto-reveal safety net** immediately surfaces the window if an RTSS/Afterburner conflict, update, or error needs your attention.
* **One Shared `pw_sdk` Core — Multi-Game & Multi-Region**
  * Supports **Neverness To Everness** across all 4 Collapse-native region presets (`Mainland China`, `Bilibili`, `Global`, `TW/HK/MO`), **Persona 5: The Phantom X** across all 4 standalone `pw_sdk` PC region presets (`Mainland China`, `TW/HK/MO`, `Korea`, `Southeast Asia`), and **Tower of Fantasy** across all 3 standalone `pw_sdk` PC region presets (`Mainland China`, unified `Global` [EN/JP/KR/SEA], `TW/HK/MO`) — each with independent folders, settings, media, and news.
* **Fast, Safe Downloads & Multi-Hop Delta Patching**
  * Shortest-cost Dijkstra multi-hop `HDIFF13` delta updates powered by upstream `SharpHPatchZ` v3 (**no 2 GiB file size cap**), automatic live branch migration, pre-download caching & release-day reuse, MD5 verification, resumable `.tmp.identity` HTTP 206 downloads, smooth single-focus progress reporting, and synchronized official `PatcherSDK` state (encrypted `<RemoteContent>` + atomic backup/rollback) so Collapse and the official launcher always stay in sync.
* **Zero-Bloat On-Demand Voices (NTE)**
  * Fresh installs ship only the base client (~5 GB lighter); installed voice packs on disk are automatically preserved and delta-updated, with optional per-language pre-install toggles (`CN / JP / EN / KR`) in Game Settings.
* **Native Collapse Experience & 5-Language UI**
  * Native `GameSettingsPage` with DirectX 11/12 forwarding (NTE & Tower of Fantasy), dynamic video background toggle, zero-dependency pure-C# **RGBA PNG overlay compositor** (version slogan + custom logo position/size/opacity), live regional media/news feeds, zero-reflection localization (`zh-CN`, `zh-TW`, `en-US`, `ja-JP`, `ko-KR`), and built-in dual-mirror self-update.

---

## Supported Games & Regions

| Plugin                               | Game                             | Collapse Region Presets                 | App ID    | Official Launcher                       |
| :----------------------------------- | :------------------------------- | :-------------------------------------- | :-------- | :-------------------------------------- |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`)   | **Neverness To Everness**        | `Mainland China`, `Bilibili`            | `1289`    | `NTELauncher\NTEGame.exe`               |
|                                      |                                  | `Global`                                | `3000001` | `NTEGlobal\NTEGlobalGame.exe`           |
|                                      |                                  | `TW/HK/MO`                              | `2000013` | `NTETW\NTETWGame.exe`                   |
| `Hi3Helper.Plugin.P5X` (`P5X.dll`)   | **Persona 5: The Phantom X**     | `Mainland China`                        | `1264`    | `P5XLaunch\P5XGame.exe`                 |
|                                      |                                  | `TW/HK/MO`                              | `2000005` | `P5XGAT\P5XGATGame.exe`                 |
|                                      |                                  | `Korea`                                 | `1000150` | `P5XKOR\P5XKORGame.exe`                 |
|                                      |                                  | `Southeast Asia`                        | `2000018` | `P5XLaunch\P5XGame.exe`                 |
| `Hi3Helper.Plugin.ToF` (`ToF.dll`)   | **Tower of Fantasy**             | `Mainland China`                        | `1256`    | `WmGpLaunch\WmgpMobileGame.exe` *(x86)* |
|                                      |                                  | `Global` *(EN / JP / KR / SEA unified)* | `1000129` | `HottaLaunch\HottaGame.exe`             |
|                                      |                                  | `TW/HK/MO`                              | `2000003` | `WmGpLaunch\WmgpMobileGame.exe`         |

Each region across NTE, P5X, and Tower of Fantasy behaves like Collapse's built-in multi-region games: independent install path, independent settings profile, and independent media/news cache.

## Preview

| Neverness To Everness | Persona 5: The Phantom X |
| :-------------------: | :----------------------: |
| <img alt="NTE in Collapse" src="https://github.com/user-attachments/assets/c4fa96c9-304a-4eca-bb7f-cfced7cd947a" /> | <img alt="P5X in Collapse" src="https://github.com/user-attachments/assets/051ea68d-bede-4061-bd5f-983ae93a042b" /> |

---

## Installation & Auto-Update

Requires **Windows 10/11 x64** and **Collapse Launcher** supporting **Plugin Core API `0.1.7.0`**.

1. Download the latest `NTE_*.zip`, `P5X_*.zip`, and/or `ToF_*.zip` from [Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases).
2. In Collapse, open **Settings → Plugin Management**, click **Import Plugin**, and select the `.zip`.
3. Restart Collapse and select **Neverness To Everness**, **Persona 5: The Phantom X**, or **Tower of Fantasy** (and your region).
4. Click **Install** for a fresh install, or **Locate Game** to bind an existing official install directory.

> **Auto-Update**: Once imported, Collapse checks `release/<NTE|P5X|ToF>/manifest.json` on startup via dual GitHub mirrors (`raw.githubusercontent.com` + `github.com/.../raw/...`) and updates automatically with MD5 verification.

## Launch Modes & Game Settings

Open **Game Settings → Perfect World Plugin Settings** in Collapse to configure each game/region independently:

| Option | Behavior |
| ------ | -------- |
| **Auto-Click Play Button** *(Default)* | Pre-main injects the bundled native `PwAutoClick.dll` (x64) or `PwAutoClick_x86.dll` (WOW64 x86) into the official Qt launcher and triggers the real Play button once ready, preserving in-process resource & voice reconciliation. Requires Collapse to run as **Administrator**; automatically falls back to `/autoplay` when not elevated. |
| **Seamless Launch (Hide Official Launcher)** *(Default: On)* | Runs the official launcher invisibly in Auto-Click mode (`DWMWA_CLOAK` + `/mute /disableVideo`, zero taskbar/tray flash or focus steal). In-game `QGameCoverWnd` login overlays remain visible; automatically uncloaks on conflicts (e.g. RTSS/Afterburner), updates, errors, or timeouts. Turn off for troubleshooting. |
| **Fast `/autoplay`** | Starts the vendor bootstrapper with `/autoplay` without injection (skips NTE's in-process voice check). |
| **Open Official Launcher (Manual)** | Opens the official launcher normally for manual interaction. |

* **Graphics API (NTE & Tower of Fantasy)**: Maps DirectX 11 / DirectX 12 cleanly through the official launcher's native `Config.ini [Setting]` (`Dx11=1/0`) and `gameCmd=-dx12` (custom user start arguments always take precedence).
* **Overlay Layers**: Customize canvas dimensions and **Slogan / Custom Logo** layers (`builtin`, local PNG path, or `https://` PNG URL, with X/Y, width/height, and opacity).

---

## Architecture & Building from Source

Follows Collapse's **reusable publisher core + thin game plugin** design. Adding another `pw_sdk` game generally only requires a thin plugin project supplying `PerfectWorldGameConfig` and `PerfectWorldNewsConfig`.

```text
Hi3Helper.Plugin.PerfectWorld/
├── Hi3Helper.Plugin.Core/        # Collapse Plugin SDK submodule (API 0.1.7.0)
├── SharpHDiffPatch.Core/         # Upstream SharpHPatchZ v3 submodule (>2 GiB safe)
├── Hi3Helper.PerfectWorld.Core/  # Shared pw_sdk core (installer, HDiff, preload, media, PNG overlay, i18n, Ghost Launcher)
├── Hi3Helper.Plugin.NTE/         # NTE thin plugin (CN / Bilibili / Global / TW/HK/MO presets)
├── Hi3Helper.Plugin.P5X/         # P5X thin plugin (CN / TW/HK/MO / Korea / Southeast Asia presets)
├── Hi3Helper.Plugin.ToF/         # ToF thin plugin (CN / Global [EN·JP·KR·SEA] / TW/HK/MO presets)
├── scripts/                      # PE32+ package gate & native COM ABI smoke tests
├── CompileAOTAndShip.bat         # One-step NativeAOT publish + Indexer + verification gates
└── Indexer.exe                   # Official Collapse PluginPackerAndIndexer (v1.3.0)
```

### Prerequisites & Build

* [.NET SDK **11.0**](https://dotnet.microsoft.com/download/dotnet/11.0)
* For NativeAOT publishing: **Visual Studio 2022/2026** with *Desktop development with C++*

```powershell
# Clone with submodules
git clone --recursive https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld.git

# Fast managed compile check
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Debug

# One-step NativeAOT build + Indexer + PE32+ & COM ABI gates (1=NTE, 2=P5X, 3=ToF; 1=Size, 2=Speed, 3=Debug, 4-6=NoReflection)
.\CompileAOTAndShip.bat 1 2
```

Equivalent manual NativeAOT publish (always pass `/p:PluginVersion=...`, never global `/p:Version=...`, so `Hi3Helper.Plugin.Core`'s `0.1.7.0` standard version stays intact):

```powershell
dotnet publish Hi3Helper.Plugin.ToF/Hi3Helper.Plugin.ToF.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.4.0
.\Indexer.exe Hi3Helper.Plugin.ToF\publish\Release
.\scripts\Test-PerfectWorldPackage.ps1 -PublishDir Hi3Helper.Plugin.ToF\publish\Release -Game ToF -ExpectedPluginVersion 1.4.0
.\scripts\Test-PerfectWorldNativePlugin.ps1 -DllPath Hi3Helper.Plugin.ToF\publish\Release\ToF.dll -Game ToF -ExpectedPluginVersion 1.4.0
```

* `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick.dll` (x64) and `PwAutoClick_x86.dll` (x86) are prebuilt and embedded; only run `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick/build.ps1` if you edit `PwAutoClick.cpp`.
* Official releases are built, indexed, gate-checked, published to GitHub Releases, and synced to the `release` CDN branch automatically via `.github/workflows/release.yml`.

## Credits & License

* Built on [Hi3Helper.Plugin.Core](https://github.com/CollapseLauncher/Hi3Helper.Plugin.Core) and [SharpHDiffPatch.Core](https://github.com/CollapseLauncher/SharpHDiffPatch.Core).
* Licensed under the [MIT License](LICENSE). All game assets and trademarks belong to their respective owners.
