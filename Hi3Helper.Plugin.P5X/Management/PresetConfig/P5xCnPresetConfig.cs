using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Management.Api;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.PerfectWorld.Core;
using Hi3Helper.PerfectWorld.Core.Management;
using Hi3Helper.PerfectWorld.Core.Management.Api;

namespace Hi3Helper.Plugin.P5X.Management.PresetConfig;

[GeneratedComClass]
public partial class P5xCnPresetConfig : PluginPresetConfigBase
{
    // The real game binary (Unity IL2CPP client) that the plugin actually installs and launches. The vendor's
    // P5XLaunch bootstrapper is NOT part of the game resources, so it must never be used for install-detection.
    private const string ExEcutableName = @"client\pc\P5X.exe";

    // A core Unity/IL2CPP runtime module: present only after a complete install of the client tree, so it
    // distinguishes a finished install from a partial one (it sits next to the real game executable).
    private const string InstallMarkerName = @"client\pc\GameAssembly.dll";

    // The vendor launcher application (Qt5 + CEF): it hosts the Perfect World account-login UI and drives the game
    // process (anti-cheat init + named-pipe token hand-off), which a bare P5X.exe launch cannot do. The plugin
    // launches THIS directly rather than the thin P5XLaunch\P5XLauncher.exe "WmglLauncher" shim, for two reasons:
    //   1. The shim only locates the patcher then ShellExecutes "P5XGame.exe /launcher /directly" with a HARD-CODED
    //      argument list (verified in its binary) — it silently drops anything extra, so it can never carry the
    //      /autoplay flag P5X needs (see LaunchArguments). The plugin already manages game/launcher resources, so the
    //      shim's patcher step is redundant, and P5XGame.exe (the piece that actually logs in / drives the game) is
    //      still used, so nothing vendor-critical is skipped.
    //   2. Launching P5XGame.exe directly (with the same /launcher /directly the shim would pass) lets us append
    //      /autoplay, which is what makes P5X start silently at all.
    // Working dir = install root (matches the official shortcut). The top-level C:\...\P5X\P5X.exe is only a copy of
    // the shim whose process name ("P5X") collides with the real game's, so it is never used here.
    private const string LauncherAppName = @"P5XLaunch\P5XGame.exe";

    internal static PerfectWorldGameConfig Config => P5xGameConfig;

    private static readonly PerfectWorldGameConfig P5xGameConfig = new()
    {
        AppId                            = "1264",
        GameResBranch                    = "CN_OB_OFFICIAL",
        Platform                         = "Windows",
        GameResCdnUrls                   = ["https://nsywl-client-dev1.wmupd.com/clientRes", "https://nsywl-client-dev2.wmupd.com/clientRes"],
        // Same vendor mechanism as 异环: PatcherConfig.json (inside the launcher tree) declares the live resource
        // branch; config.xml's <ResConfig> blob is the remote fallback. Both are read automatically, so a future
        // branch move needs no plugin change.
        LauncherPatcherConfigRelativePath = @"P5XLaunch\ResFilesM\1264\PatcherConfig\PatcherConfig.json",
        LauncherBranch                   = "P5XOB",
        LauncherCdnUrls                  = ["https://nsywl-client-dev1.wmupd.com/hd", "https://nsywl-client-dev2.wmupd.com/hd"],
        GameExecutableRelativePath       = ExEcutableName,
        // A finished install requires BOTH the packed Unity runtime (GameAssembly.dll) and the vendor launcher app
        // (P5XGame.exe); the latter guarantees the account-login + auto-play path is available before showing "Launch".
        InstallMarkerRelativePaths       = [InstallMarkerName, LauncherAppName],
        LauncherBootstrapperRelativePath = LauncherAppName,
        // Unlike 异环 (whose launcher auto-starts the game on its own), P5X's launcher gates auto-play OFF server-side
        // (appconfig.canAutoPlay=false): patching the INI autoRun=1 is NOT enough and it stops at the "开始游戏" button.
        // Launching P5XGame.exe directly with "/launcher /directly /autoplay" FORCES the silent auto-play flow
        // (onLoginSuccess -> GameClientAgent::launchGame -> GameLifecycleMgr::startGame -> client\pc\p5x.exe), which
        // overrides canAutoPlay. The "/launcher /directly" pair reproduces the shim's normal invocation (so P5XGame.exe
        // does not self-relaunch and strip the flag); "/autoplay" is the override. Verified end-to-end on the live install.
        LaunchArguments                  = "/launcher /directly /autoplay",
        // Silent-launch ENABLED. The core patches the launcher's own settings (autoLogin=1 so a cached session logs in
        // automatically; quitWithGame=1 / showAfterGameQuit=0 so the launcher exits with the game and never reappears).
        // On the "/autoplay" fallback path, auto-START comes from the /autoplay flag above (P5X ignores the INI autoRun).
        SilentLaunch                     = true,
        LauncherSettingsIniRelativePath  = @"P5XLaunch\UserData\Config\Config.ini",
        LauncherProcessBaseNames         = ["P5XGame", "P5XLauncher", "P5XUpdate", "P5XBrowser", "P5XWebBooster", "P5XErrRep"],
        // P5X-specific install layout (differs from 异环's NTELauncher/Client):
        LauncherRootDirName              = "P5XLaunch",
        ContentRootDirName               = "client",
        LauncherLogRelativePath          = @"UserData\Log\P5XGame.log",
        // Forge the native pw_sdk PatcherSDK state after every install/update, exactly like 异环. Without it the vendor
        // launcher keeps its own, never-refreshed bookkeeping (`P5XLaunch\UserData\Patcher\PatcherSDK\config.xml`), so
        // once the plugin performs a resource update the vendor patcher still believes the OLD version is installed and
        // offers a bogus "开始更新" for the delta — while Collapse (which trusts the plugin's own marker) correctly says
        // "up to date". Verified on 1.0.74 → 1.0.75: the vendor reported 13 MB to download even though every file was
        // already updated. The generic writer handles P5X's shape (no paks, no voice sections → empty <BaseVerson>).
        WritePatcherState                   = true,
        // P5X publishes no dynamic bgimgs/ folder (unlike 异环); its home key-visual lives inside the installed
        // vendor 'qres' resource pack (and is also published in AllFiles.xml for pre-install extraction).
        LocalBackgroundResPackRelativePath = @"P5XLaunch\ResData\1264.dat",
        RemoteResPackManifestSuffix        = "/ResData/1264.dat",
        RegistryInstallLocations           =
        [
            (@"SOFTWARE\PerfectWorld\P5X", "InstallPath"),
            (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5X", "InstallLocation")
        ],
        SettingsProfileKey                 = "P5X",
        // ---- DLL-injection auto-click launch path (ON by default; see README "P5X auto-click") ----
        // Symmetric to 异环: when enabled AND elevated, the plugin injects PwAutoClick.dll into P5XGame.exe and invokes
        // the same "gameActionBtnClicked" slot on the shared "BackgroudStageScheduler" context object once P5XGame logs
        // "all ready, wait for start game", instead of "/autoplay". P5X gates auto-play OFF server-side, but a real
        // button press bypasses that gate exactly like a manual click. Set to false to fall back to the older
        // "/autoplay" flow. Also auto-falls-back to "/autoplay" (not elevated / DLL missing) or a visible launcher for a
        // manual click (injection failed).
        LauncherAutoClickEnabled            = true,
        LaunchArgumentsAutoClick            = "/launcher /directly",
        LauncherAutoClickSilentSettings     = [("autoLogin", "1"), ("autoRun", "0"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")]
    };

    private static readonly PerfectWorldNewsConfig P5xNewsConfig = new()
    {
        NewsPageUrl         = "https://p5x.wanmei.com/launcher/launcher_platform.html",
        NewsLinkBaseUrl     = "https://p5x.wanmei.com",
        BannerJsUrl         = "https://static.games.wanmei.com/public/commonData/gamesData/gameSwiper/p5x-gameSwiper.js",
        BannerJsCarouselKey = "PC_Launcher",
        Referer             = "https://p5x.wanmei.com/",
        Layout              = PerfectWorldNewsLayout.BdNewsShareBox
    };

    [field: AllowNull] [field: MaybeNull] public override string GameName => field ??= "Persona 5: The Phantom X";
    [field: AllowNull] [field: MaybeNull] public override string GameExecutableName => field ??= ExEcutableName;

    public override string GameAppDataPath
    {
        get
        {
            // Unity persistent data / logs live under %USERPROFILE%\AppData\LocalLow\<company>\<product>.
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(userProfile))
                return string.Empty;
            return Path.Combine(userProfile, "AppData", "LocalLow", "perfect", "p5x");
        }
    }

    [field: AllowNull] [field: MaybeNull] public override string GameLogFileName => field ??= null!;

    [field: AllowNull] [field: MaybeNull] public override string GameVendorName => field ??= "Black Wings Game Studio";
    [field: AllowNull] [field: MaybeNull] public override string GameRegistryKeyName => field ??= "P5X";
    [field: AllowNull] [field: MaybeNull] public override string ProfileName => field ??= "PersonaFiveThePhantomX";

    [field: AllowNull]
    [field: MaybeNull]
    public override string ZoneDescription =>
        field ??= "《Persona 5: The Phantom X》(P5X) 是一款由 ATLUS 授权、完美世界发行的都市奇幻角色扮演游戏。";

    [field: AllowNull] [field: MaybeNull] public override string ZoneName => field ??= "Mainland China";
    [field: AllowNull] [field: MaybeNull] public override string ZoneFullName => field ??= "Persona 5: The Phantom X (中国大陆)";
    [field: AllowNull] [field: MaybeNull] public override string ZoneLogoUrl => field ??= "";
    [field: AllowNull] [field: MaybeNull] public override string ZonePosterUrl => field ??= "";

    [field: AllowNull]
    [field: MaybeNull]
    public override string ZoneHomePageUrl => field ??= "https://p5x.wanmei.com/";

    public override GameReleaseChannel ReleaseChannel => GameReleaseChannel.Public;

    [field: AllowNull] [field: MaybeNull] public override string GameMainLanguage => field ??= "zh-CN";

    [field: AllowNull]
    [field: MaybeNull]
    public override string LauncherGameDirectoryName => field ??= "Persona 5 The Phantom X Game";

    [field: AllowNull] [field: MaybeNull] public override List<string> SupportedLanguages => field ??= ["Chinese"];

    public override ILauncherApiMedia? LauncherApiMedia
    {
        // Share the game manager so the media provider can locate the install directory and extract P5X's
        // home background from the local vendor resource pack (no dynamic bgimgs on the launcher CDN).
        get => field ??= new PerfectWorldLauncherApiMedia(P5xGameConfig, gameManager: GameManager);
        set;
    }

    public override ILauncherApiNews? LauncherApiNews
    {
        get => field ??= new PerfectWorldLauncherApiNews(P5xNewsConfig);
        set;
    }

    public override IGameManager? GameManager
    {
        get => field ??= new PerfectWorldGameManager(P5xGameConfig);
        set;
    }

    public override IGameInstaller? GameInstaller
    {
        get => field ??= new PerfectWorldGameInstaller(GameManager!);
        set;
    }

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        // Same startup contract as 异环: this is awaited at plugin load, so prime the shared manager before the home
        // page's first synchronous game-state query.
        if (GameManager is not PerfectWorldGameManager manager)
        {
            return 0;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(5)); // never stall launcher startup on a slow/unreachable CDN
            await manager.EnsureInitializedAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Best effort only; the state is re-resolved on game selection.
        }

        return 0;
    }
}
