<div align="center">

# Hi3Helper.Plugin.PerfectWorld

Third-party [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) plugins for games distributed via **Perfect World's `pw_sdk` / PatcherSDK**.

**Neverness To Everness** *(Mainland China · Bilibili · Global · TW/HK/MO)* &nbsp;·&nbsp; **Persona 5: The Phantom X** *(Mainland China)*

English &nbsp;|&nbsp; [简体中文](README.zh-CN.md) &nbsp;·&nbsp; [Download Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases) &nbsp;·&nbsp; [Actions](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/actions/workflows/release.yml) &nbsp;·&nbsp; [Issues](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/issues)

</div>

> [!IMPORTANT]
> This is an unofficial community-maintained plugin collection, not affiliated with Collapse Launcher, Perfect World, Hotta Studio, Iwplay, or ATLUS. Please report plugin issues in this repository.

---

## Supported Games & Regions

| Plugin | Game | Regions (Collapse Presets) | App ID | Official Launcher |
| ------ | ---- | -------------------------- | ------ | ----------------- |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **Neverness To Everness** (异环) | `Mainland China`, `Bilibili` | `1289` | `NTELauncher\NTEGame.exe` |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **Neverness To Everness** (异环) | `Global` | `3000001` | `NTEGlobal\NTEGlobalGame.exe` |
| `Hi3Helper.Plugin.NTE` (`NTE.dll`) | **Neverness To Everness** (异环) | `TW/HK/MO` | `2000013` | `NTETW\NTETWGame.exe` |
| `Hi3Helper.Plugin.P5X` (`P5X.dll`) | **Persona 5: The Phantom X** | `Mainland China` | `1264` | `P5XLaunch\P5XGame.exe` |

Each NTE region is registered as a standard Collapse region preset with its own install folder, settings profile, and media cache—switching regions works just like Collapse's built-in multi-region games.

## Features

* **Seamless Ghost Launcher & official authentication** — Keeps authentication and anti-cheat 100% official (zero login-protocol reverse-engineering or ban risk), while pre-main `PwAutoClick.dll` injection (`CREATE_SUSPENDED` + `DWMWA_CLOAK` + `/mute /disableVideo`) runs the official Qt launcher completely invisibly in the background with zero window/taskbar/tray flash or focus steal. In-game `QGameCoverWnd` login/QR overlays remain unaffected, and an auto-reveal safety net instantly surfaces the launcher if a conflict, update, or error dialog needs attention.
* **Fast, MD5-verified downloads & multi-hop HDiffPatch updates** — Supports full installs, existing-install auto-detection, resumable `.tmp.identity` downloads, strict HTTP 206 checks, 512 MiB disk-space pre-flight, running-process locks, and shortest-cost multi-hop `HDIFF13` delta updates via upstream `SharpHPatchZ` v3 (no 2 GiB file limit).
* **Pre-download support** — Detects official `PreReleaseStatus / Branch / Version` windows, caches content-addressed deltas and resources, and reuses them transparently on release day.
* **On-demand voice management (NTE)** — Fresh installs ship only the base build; installed voices on disk are preserved and delta-updated automatically, with per-language pre-install toggles (`CN / JP / EN / KR`) in Game Settings.
* **Native Game Settings & PNG Overlay Compositor** — Configure launch mode, DirectX 11/12 (NTE), dynamic video background, voice packs, and fine-grained **Slogan / Custom Logo** overlay layers (position, size, opacity, canvas dimensions, local path or HTTPS PNG) using a zero-dependency pure-managed RGBA compositor.
* **Live regional media, news & 5-language UI** — Fetches live backgrounds/videos, official news, banners, and social links per region (including localized NTE Global pages and Iwplay Taiwan CMS feeds), with dynamic zero-reflection UI localization for `zh-CN`, `zh-TW`, `en-US`, `ja-JP`, and `ko-KR`.
* **PatcherSDK state sync & standalone integrity exports** — Keeps official `PatcherSDK` metadata (`config.xml` with encrypted `<RemoteContent>`, `ResList.xml`, `tmp\client.xml`) synchronized with pre-write backups and atomic rollback, and exports `CheckGameIntegrity` / `RepairGame` for scripting.
* **Automatic self-update** — Once imported, Collapse checks the `release` branch CDN automatically and updates `NTE.dll` / `P5X.dll` with MD5 verification.

## Preview

| Neverness To Everness | Persona 5: The Phantom X |
| :-------------------: | :----------------------: |
| <img alt="NTE in Collapse" src="https://github.com/user-attachments/assets/c4fa96c9-304a-4eca-bb7f-cfced7cd947a" /> | <img alt="P5X in Collapse" src="https://github.com/user-attachments/assets/051ea68d-bede-4061-bd5f-983ae93a042b" /> |

## Installation & Auto-Update

Requires Windows 10/11 x64 and **Collapse Launcher** supporting **Plugin Core API `0.1.7.0`**.

1. Download the latest `NTE_*.zip` and/or `P5X_*.zip` from [Releases](https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld/releases).
2. In Collapse, open **Settings → Plugin Management**, click **Import Plugin**, and select the downloaded `.zip`.
3. Restart Collapse, then pick **Neverness To Everness** (and your target region) or **Persona 5: The Phantom X** from the game selector.
4. Click **Install** for a new installation, or **Locate Game** to bind an existing official install directory.

> **Auto-update**: Installed plugins check `release/<NTE|P5X>/manifest.json` on startup via two GitHub mirrors (`raw.githubusercontent.com` + `github.com/.../raw/...`) and update automatically after verification.

## Launch Modes & Settings Notes

Open **Game Settings → Perfect World Plugin Settings** in Collapse to customize behavior per game/region:

| Launch Mode | Behavior |
| ----------- | -------- |
| **Auto-Click (Recommended)** | Pre-main injects the bundled native `PwAutoClick.dll` into the official Qt launcher (`CREATE_SUSPENDED` + `QueueUserAPC`) and triggers the real Play button once ready, preserving NTE's in-process voice/resource reconciliation. When **Seamless Launch (Hide Official Launcher)** is enabled (default), the launcher runs completely cloaked (`DWMWA_CLOAK` + `/mute /disableVideo`) with no taskbar/tray flash and auto-reveals on conflict/update/error dialogs or timeout. Requires running Collapse as **Administrator**; falls back to `/autoplay` when not elevated. |
| **Fast `/autoplay`** | Launches `NTEGame.exe` / `P5XGame.exe` with `/launcher /directly /autoplay`. Does not require injection, but skips NTE's in-process voice updater. |
| **Open Official Launcher** | Opens the official launcher normally for manual login/start. |

* **Custom start arguments**: Providing custom launch arguments in Collapse overrides the graphics API flag and skips auto-click so your arguments are honoured verbatim.
* **Overlay layers**: Both NTE (built-in version slogan + optional custom logo) and P5X (optional custom logo) support `builtin`, local absolute PNG paths, or `https://` PNG URLs with configurable canvas size, X/Y coordinates, width/height, and opacity.

## Architecture & Building from Source

The repository follows Collapse's **reusable publisher core + thin game plugin** pattern. Adding another `pw_sdk` game generally only requires a new thin project providing `PerfectWorldGameConfig` and `PerfectWorldNewsConfig`.

```text
Hi3Helper.Plugin.PerfectWorld/
├── Hi3Helper.Plugin.Core/        # Collapse Plugin SDK submodule (API 0.1.7.0)
├── SharpHDiffPatch.Core/         # Upstream SharpHPatchZ v3 submodule (>2 GiB safe)
├── Hi3Helper.PerfectWorld.Core/  # Shared pw_sdk core (download, HDiff, preload, media, PNG overlay, i18n, PwAutoClick)
├── Hi3Helper.Plugin.NTE/         # NTE thin plugin (CN / Bilibili / Global / TW/HK/MO presets)
├── Hi3Helper.Plugin.P5X/         # P5X thin plugin (CN preset)
├── scripts/                      # Package PE32+ gate & native COM ABI smoke tests
├── CompileAOTAndShip.bat         # Interactive/CLI NativeAOT build + Indexer + verification gates
└── Indexer.exe                   # Official Collapse PluginPackerAndIndexer (v1.3.0)
```

### Prerequisites

* [.NET SDK **11.0**](https://dotnet.microsoft.com/download/dotnet/11.0)
* For NativeAOT publishing: **Visual Studio 2022/2026** with *Desktop development with C++* (provides `link.exe` & Windows SDK)

### Build & Verify

```powershell
# Clone with submodules
git clone --recursive https://github.com/Vohrt/Hi3Helper.Plugin.PerfectWorld.git

# Fast managed compile check
dotnet build Hi3Helper.Plugin.PerfectWorld.slnx -c Debug

# One-step NativeAOT build + Indexer + PE32+ & COM ABI gates (1=NTE, 2=P5X; 1=Size, 2=Speed, 3=Debug, 4-6=NoReflection)
.\CompileAOTAndShip.bat 1 2
```

Equivalent manual publish (use `/p:PluginVersion=...`—never global `/p:Version=...`—so `Hi3Helper.Plugin.Core`'s `0.1.7.0` standard version is never overwritten):

```powershell
dotnet publish Hi3Helper.Plugin.NTE/Hi3Helper.Plugin.NTE.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.1.0
.\Indexer.exe Hi3Helper.Plugin.NTE\publish\Release
.\scripts\Test-PerfectWorldPackage.ps1 -PublishDir Hi3Helper.Plugin.NTE\publish\Release -Game NTE -ExpectedPluginVersion 1.1.0
.\scripts\Test-PerfectWorldNativePlugin.ps1 -DllPath Hi3Helper.Plugin.NTE\publish\Release\NTE.dll -Game NTE -ExpectedPluginVersion 1.1.0
```

* `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick.dll` is prebuilt and embedded; only rebuild it via `Hi3Helper.PerfectWorld.Core/Native/PwAutoClick/build.ps1` (from an x64 Native Tools shell) if you edit its C++ source.
* Official releases are built, indexed, gate-checked, published to GitHub Releases, and synced to the `release` CDN branch automatically by `.github/workflows/release.yml`.

## Credits & License

* Built on [Hi3Helper.Plugin.Core](https://github.com/CollapseLauncher/Hi3Helper.Plugin.Core) and [SharpHDiffPatch.Core](https://github.com/CollapseLauncher/SharpHDiffPatch.Core).
* Licensed under the [MIT License](LICENSE). All game assets and trademarks belong to their respective owners.
