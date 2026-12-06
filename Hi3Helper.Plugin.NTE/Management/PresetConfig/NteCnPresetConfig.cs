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

namespace Hi3Helper.Plugin.NTE.Management.PresetConfig;

[GeneratedComClass]
public partial class NteCnPresetConfig : PluginPresetConfigBase
{
    // The real game binary (UE5 client) that the plugin actually installs and launches. The vendor's
    // NTELauncher\NTEGame.exe bootstrapper is NOT part of the game resources, so it must never be used for
    // install-detection.
    private const string ExEcutableName = @"Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe";

    // A core packed runtime module: present only after a complete install (it lives inside a manifest Pak, not
    // among the directly-addressed big files), so it distinguishes a finished install from a partial one.
    private const string InstallMarkerName = @"Client\WindowsNoEditor\HT\Binaries\Win64\HTGameBase.dll";

    // The vendor launcher application (Qt5 + CEF): NTEGame.exe hosts the Perfect World account-login UI and drives
    // the game process (anti-cheat init + inherited-env/named-pipe token hand-off), which a bare HTGame.exe launch
    // cannot do. The plugin launches THIS directly rather than the thin NTELauncher\NTELauncher.exe "WmglLauncher"
    // shim, mirroring the P5X plugin (which launches P5XGame.exe directly):
    //   1. The shim only locates the patcher then spawns "NTEGame.exe /launcher /directly" + any forwarded args
    //      (verified in its binary: it hard-codes "/launcher /directly" and appends its own command-line tail; there
    //      is no "/autoplay" string inside it). The plugin already manages game/launcher resources, so the shim's
    //      patcher step is redundant, and NTEGame.exe (the piece that logs in / drives the game) is still used, so
    //      nothing vendor-critical is skipped.
    //   2. Launching NTEGame.exe directly with "/launcher /directly /autoplay" reproduces BYTE-FOR-BYTE the command
    //      line the shim currently produces for a plugin launch — confirmed from NTEGame.log "ARGS :" lines: a plugin
    //      launch (NTELauncher.exe /autoplay) is logged as "NTEGame.exe /launcher /directly /autoplay". This removes
    //      one intermediary process and lets the plugin control the flags directly. Working dir = install root.
    private const string LauncherAppName = @"NTELauncher\NTEGame.exe";

    internal static PerfectWorldGameConfig Config => NteGameConfig;

    private static readonly PerfectWorldGameConfig NteGameConfig = new()
    {
        AppId                            = "1289",
        GameResBranch                    = "PC_150",
        Platform                         = "Windows",
        GameResCdnUrls                   = ["https://yhcdn1.wmupd.com/clientRes", "https://yhcdn2.wmupd.com/clientRes"],
        // The vendor rewrites this file inside the launcher tree whenever it moves the game-resource branch, so it is
        // the local, authoritative "which branch is live" hint (config.xml's <ResConfig> blob and the remote launcher
        // manifest's PatcherConfig.json.zip serve as fallbacks when a fresh branch omits <ResConfig>).
        LauncherPatcherConfigRelativePath = @"NTELauncher\ResFilesM\1289\PatcherConfig\PatcherConfig.json",
        LauncherBranch                   = "publish_ob",
        LauncherCdnUrls                  = ["https://yhcdn1.wmupd.com/hd", "https://yhcdn2.wmupd.com/hd"],
        GameExecutableRelativePath       = ExEcutableName,
        // A finished install requires BOTH the packed game runtime (HTGameBase.dll) and the vendor launcher app
        // (NTEGame.exe); the latter guarantees the account-login path is available before showing "Launch".
        InstallMarkerRelativePaths       = [InstallMarkerName, LauncherAppName],
        LauncherBootstrapperRelativePath = LauncherAppName,
        // "/autoplay" makes NTEGame.exe SKIP its in-process resource updater (GameResUpdaterAgent) and launch the game
        // immediately — this is what gives the plugin a hands-off auto-start (without it the launcher runs the updater
        // and then just waits for a manual "开始游戏" click). "/launcher /directly" reproduces the shim's normal
        // invocation so NTEGame.exe does not self-relaunch through the shim (which would strip the flag); "/autoplay"
        // is the auto-start override. This trio is exactly what the shim produces today (see LauncherAppName note).
        // Skipping the updater matters for voices: that in-process updater is also what reconciles and fetches the
        // per-language voice packs on demand. This "/autoplay" is now the FALLBACK, not the default — the auto-click
        // path below presses "开始游戏" so NTEGame runs that updater. The plugin therefore installs only the base game
        // and DEFERS every voice pack (see DeferredContent* + WritePatcherState below), which the auto-click default
        // reconciles on demand (downloading the system-language voice); on this raw "/autoplay" fallback the updater is
        // skipped, so the deferred voices are not fetched in-game. (P5X likewise REQUIRES /autoplay; see P5xCnPresetConfig.)
        LaunchArguments                  = "/launcher /directly /autoplay",
        // Silent-launch: patch the launcher's own settings so it auto-logs-in, auto-starts the game (no "Start"
        // click) and quits together with the game (no reappear afterwards).
        SilentLaunch                     = true,
        LauncherSettingsIniRelativePath  = @"NTELauncher\UserData\Config\Config.ini",
        LauncherProcessBaseNames         = ["NTEGame", "NTELauncher", "NTEUpdate", "NTEBrowser", "NTEWebBooster", "NTEErrRep"],
        // ---- DLL-injection auto-click launch path (ON by default; see README "异环 auto-click") ----
        // When enabled AND Collapse runs elevated, the plugin injects PwAutoClick.dll into NTEGame.exe and presses the
        // real "开始游戏" button via Qt meta-object invocation once NTEGame logs it is ready — instead of "/autoplay".
        // This makes NTEGame run its normal in-process resource check first (the step "/autoplay" skips) — the step that
        // reconciles and fetches the deferred voices on demand. Set to false to force the raw "/autoplay"
        // fallback (which skips that updater, so the deferred voices are not fetched). Also auto-falls-back to "/autoplay" when
        // it cannot activate (not elevated / DLL missing), or to a visible launcher for a manual click if only the
        // injection failed. The context object ("BackgroudStageScheduler"), method ("gameActionBtnClicked") and ready
        // marker ("all ready, wait for start game") use the shared pw_sdk defaults in PerfectWorldGameConfig.
        LauncherAutoClickEnabled            = true,
        LaunchArgumentsAutoClick            = "/launcher /directly",
        LauncherAutoClickSilentSettings     = [("autoLogin", "1"), ("autoRun", "0"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")],
        // On-demand voice: the auto-click launch path runs NTEGame's normal in-process resource/voice reconciliation
        // (unlike /autoplay, which skips it), so the plugin ships ONLY the base game on fresh install and DEFERS every
        // per-language voice pack (pakchunk101/102/103/104 = CN/JP/EN/KR) under Content/TagPatchPaks/. On subsequent
        // updates, any voice already installed on disk (recorded in PatcherSDK state or present in TagPatchPaks/) is
        // automatically preserved and delta-updated in lockstep with the base build.
        DeferredContentPathMarkers          = ["/TagPatchPaks/"],
        DeferredContentKeepMarkers          = [],
        WritePatcherState                   = true,
        LogoOverlayResPackRelativePath      = @"NTELauncher\ResData\1289.dat",
        LogoOverlayRccPath                  = "res/res/1289/main/slogan.png",
        RemoteResPackManifestSuffix         = "/ResData/1289.dat",
        RegistryInstallLocations            =
        [
            (@"SOFTWARE\PerfectWorld\NTE", "InstallPath"),
            (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NevernessToEverness", "InstallLocation")
        ],
        AvailableVoicePacks                 =
        [
            ("pakchunk101", "中文语音 (CN)"),
            ("pakchunk102", "日语语音 (JP)"),
            ("pakchunk103", "英语语音 (EN)"),
            ("pakchunk104", "韩语语音 (KR)")
        ],
        SupportsGraphicsApiSetting          = true,
        SettingsProfileKey                  = "NTE"
    };

    private static readonly PerfectWorldNewsConfig NteNewsConfig = new()
    {
        NewsPageUrl     = "https://yh.wanmei.com/launcher/launcher_ob.html?expand=1",
        NewsLinkBaseUrl = "https://yh.wanmei.com",
        BannerJsUrl     = "https://static.games.wanmei.com/public/commonData/gamesData/gameSwiper/yh-gameSwiper.js",
        Referer         = "https://yh.wanmei.com/"
    };

    [field: AllowNull] [field: MaybeNull] public override string GameName => field ??= "Neverness To Everness";
    [field: AllowNull] [field: MaybeNull] public override string GameExecutableName => field ??= ExEcutableName;

    public override string GameAppDataPath
    {
        get
        {
            string? gamePath = null;
            GameManager?.GetGamePath(out gamePath);
            if (!string.IsNullOrEmpty(gamePath))
                return Path.Combine(gamePath, "Client", "WindowsNoEditor", "HT", "Saved", "Logs");
            return string.Empty;
        }
    }

    [field: AllowNull] [field: MaybeNull] public override string GameLogFileName => field ??= null!;

    [field: AllowNull] [field: MaybeNull] public override string GameVendorName => field ??= "Hotta Studio";
    [field: AllowNull] [field: MaybeNull] public override string GameRegistryKeyName => field ??= "NevernessToEverness";
    [field: AllowNull] [field: MaybeNull] public override string ProfileName => field ??= "NevernessToEverness";

    [field: AllowNull]
    [field: MaybeNull]
    public override string ZoneDescription =>
        field ??= "《异环》(Neverness To Everness) 是一款由完美世界发行、Hotta Studio 开发的都市奇幻开放世界 RPG。";

    [field: AllowNull] [field: MaybeNull] public override string ZoneName => field ??= "Mainland China";
    [field: AllowNull] [field: MaybeNull] public override string ZoneFullName => field ??= "异环 (中国大陆)";
    [field: AllowNull] [field: MaybeNull] public override string ZoneLogoUrl => field ??= "";
    [field: AllowNull] [field: MaybeNull] public override string ZonePosterUrl => field ??= "";

    [field: AllowNull]
    [field: MaybeNull]
    public override string ZoneHomePageUrl => field ??= "https://yh.wanmei.com/";

    public override GameReleaseChannel ReleaseChannel => GameReleaseChannel.Public;

    [field: AllowNull] [field: MaybeNull] public override string GameMainLanguage => field ??= "zh-CN";

    [field: AllowNull]
    [field: MaybeNull]
    public override string LauncherGameDirectoryName => field ??= "Neverness To Everness Game";

    [field: AllowNull] [field: MaybeNull] public override List<string> SupportedLanguages => field ??= ["Chinese"];

    public override ILauncherApiMedia? LauncherApiMedia
    {
        get => field ??= new PerfectWorldLauncherApiMedia(NteGameConfig, gameManager: GameManager);
        set;
    }

    public override ILauncherApiNews? LauncherApiNews
    {
        get => field ??= new PerfectWorldLauncherApiNews(NteNewsConfig);
        set;
    }

    public override IGameManager? GameManager
    {
        get => field ??= new PerfectWorldGameManager(NteGameConfig);
        set;
    }

    public override IGameInstaller? GameInstaller
    {
        get => field ??= new PerfectWorldGameInstaller(GameManager!);
        set;
    }

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        // The host awaits this exactly once, at plugin load (PluginManager -> PluginInfo.Initialize) — before any game is
        // selected, and before the home page performs its first *synchronous* game-state query. Prime the shared manager
        // here so that query already knows the remote version; otherwise a cold start reports "installed" with no update
        // until the user re-selects the game.
        if (GameManager is not PerfectWorldGameManager manager)
        {
            return 0;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            // A slow or unreachable CDN must never stall launcher startup: the manager re-initializes (and retries) as
            // soon as the host hands the game path over.
            cts.CancelAfter(TimeSpan.FromSeconds(5));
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
