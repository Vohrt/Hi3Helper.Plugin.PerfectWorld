using System;
using System.Collections.Generic;
using System.IO;
using Hi3Helper.PerfectWorld.Core;
using Hi3Helper.PerfectWorld.Core.Management.Api;

namespace Hi3Helper.Plugin.P5X.Management.PresetConfig;

/// <summary>
///     Static descriptor for one Persona 5: The Phantom X regional deployment. Each region is registered as an
///     independent Collapse <c>IPluginPresetConfig</c> sharing <c>GameName = "Persona 5: The Phantom X"</c> with a
///     distinct locale-invariant <see cref="ZoneName"/> (matching Collapse's <c>_GameClientRegions</c> table) and
///     <see cref="ProfileName"/>, giving every region its own install directory, settings profile, and media cache.
/// </summary>
internal sealed class P5xRegionDescriptor
{
    public required string ProfileName { get; init; }
    public required string ZoneName { get; init; }
    public required string ZoneFullNameKey { get; init; }
    public required string ZoneDescriptionKey { get; init; }
    public required string ZoneHomePageUrl { get; init; }
    public required string GameVendorName { get; init; }
    public required string GameRegistryKeyName { get; init; }
    public required string LauncherGameDirectoryName { get; init; }
    public required string GameMainLanguage { get; init; }
    public required List<string> SupportedLanguages { get; init; }
    public required string AppDataProductFolderName { get; init; }
    public required PerfectWorldGameConfig GameConfig { get; init; }
    public required PerfectWorldNewsConfig NewsConfig { get; init; }
}

internal static class P5xRegionConfigs
{
    // The real game binary (Unity IL2CPP client) and core runtime marker shared by all standalone pw_sdk P5X regions.
    internal const string ExecutableRelativePath = @"client\pc\P5X.exe";
    internal const string InstallMarkerRelativePath = @"client\pc\GameAssembly.dll";

    private const string SeaAppId = "2000018";
    private const string SeaLauncherBranch = "P5XSEA_Common";

    private static readonly (string Key, string Value)[] SharedAutoClickSilentSettings =
        [("autoLogin", "1"), ("autoRun", "0"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")];

    private static readonly PerfectWorldNewsConfig CnNewsConfig = new()
    {
        NewsPageUrl         = "https://p5x.wanmei.com/launcher/launcher_platform.html",
        NewsLinkBaseUrl     = "https://p5x.wanmei.com",
        BannerJsUrl         = "https://static.games.wanmei.com/public/commonData/gamesData/gameSwiper/p5x-gameSwiper.js",
        BannerJsCarouselKey = "PC_Launcher",
        Referer             = "https://p5x.wanmei.com/",
        Layout              = PerfectWorldNewsLayout.BdNewsShareBox
    };

    private static readonly PerfectWorldNewsConfig TaiwanNewsConfig = new()
    {
        NewsPageUrl            = "https://www.p5x.com.tw/platform/index.html",
        NewsLinkBaseUrl        = "https://www.p5x.com.tw",
        Referer                = "https://www.p5x.com.tw/",
        Layout                 = PerfectWorldNewsLayout.IwplayTaiwan,
        TaiwanCarouselHtmlUrl  = "https://www.p5x.com.tw/CmsBanner/ubanner_A.html",
        TaiwanNewsFragmentUrls =
        [
            "https://www.p5x.com.tw/news/indexS_1.html",
            "https://www.p5x.com.tw/news/indexS_2.html",
            "https://www.p5x.com.tw/news/indexS_3.html"
        ]
    };

    private static readonly PerfectWorldNewsConfig KoreaNewsConfig = new()
    {
        NewsPageUrl     = "https://p5x.perfectworld.com/kr/launcher/launcher_platform.html",
        NewsLinkBaseUrl = "https://p5x.perfectworld.com",
        BannerJsUrl     = null,
        Referer         = "https://p5x.perfectworld.com/kr/",
        Layout          = PerfectWorldNewsLayout.BdNewsShareBox
    };

    private static readonly PerfectWorldNewsConfig SeaNewsConfig = new()
    {
        NewsPageUrl            = "https://www.p5x-sea.com/platform/index.html",
        NewsLinkBaseUrl        = "https://www.p5x-sea.com",
        Referer                = "https://www.p5x-sea.com/",
        Layout                 = PerfectWorldNewsLayout.IwplayTaiwan,
        TaiwanCarouselHtmlUrl  = "https://www.p5x-sea.com/CmsBanner/ubanner_A.html",
        TaiwanNewsFragmentUrls =
        [
            "https://www.p5x-sea.com/news/en/indexS_1.html",
            "https://www.p5x-sea.com/news/en/indexS_2.html",
            "https://www.p5x-sea.com/news/en/indexS_3.html"
        ]
    };

    internal static readonly P5xRegionDescriptor CN = new()
    {
        ProfileName               = "PersonaFiveThePhantomX",
        ZoneName                  = "Mainland China",
        ZoneFullNameKey           = "P5x.ZoneFullName.CN",
        ZoneDescriptionKey        = "P5x.ZoneDesc",
        ZoneHomePageUrl           = "https://p5x.wanmei.com/",
        GameVendorName            = "Black Wings Game Studio",
        GameRegistryKeyName       = "P5X",
        LauncherGameDirectoryName = "Persona 5 The Phantom X Game",
        GameMainLanguage          = "zh-CN",
        SupportedLanguages        = ["Chinese"],
        AppDataProductFolderName  = "p5x",
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                              = "1264",
            GameResBranch                      = "CN_OB_OFFICIAL",
            Platform                           = "Windows",
            GameResCdnUrls                     = ["https://nsywl-client-dev1.wmupd.com/clientRes", "https://nsywl-client-dev2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath  = @"P5XLaunch\ResFilesM\1264\PatcherConfig\PatcherConfig.json",
            LauncherBranch                     = "P5XOB",
            LauncherCdnUrls                    = ["https://nsywl-client-dev1.wmupd.com/hd", "https://nsywl-client-dev2.wmupd.com/hd"],
            GameExecutableRelativePath         = ExecutableRelativePath,
            InstallMarkerRelativePaths         = [InstallMarkerRelativePath, @"P5XLaunch\P5XGame.exe"],
            LauncherBootstrapperRelativePath   = @"P5XLaunch\P5XGame.exe",
            LaunchArguments                    = "/launcher /directly /autoplay",
            SilentLaunch                       = true,
            LauncherSettingsIniRelativePath    = @"P5XLaunch\UserData\Config\Config.ini",
            LauncherProcessBaseNames           = ["P5XGame", "P5XLauncher", "P5XUpdate", "P5XBrowser", "P5XWebBooster", "P5XErrRep"],
            LauncherRootDirName                = "P5XLaunch",
            ContentRootDirName                 = "client",
            LauncherLogRelativePath            = @"UserData\Log\P5XGame.log",
            WritePatcherState                  = true,
            LocalBackgroundResPackRelativePath = @"P5XLaunch\ResData\1264.dat",
            LocalBackgroundResPackRccPath      = "res/res/1264/main/mainbg.png",
            RemoteResPackManifestSuffix        = "/ResData/1264.dat",
            RegistryInstallLocations           =
            [
                (@"SOFTWARE\PerfectWorld\P5X", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5X", "InstallLocation")
            ],
            SettingsProfileKey                 = "P5X",
            LauncherAutoClickEnabled           = true,
            LaunchArgumentsAutoClick           = "/launcher /directly",
            LauncherAutoClickSilentSettings    = SharedAutoClickSilentSettings
        },
        NewsConfig = CnNewsConfig
    };

    internal static readonly P5xRegionDescriptor Taiwan = new()
    {
        ProfileName               = "PersonaFiveThePhantomXTaiwan",
        ZoneName                  = "TW/HK/MO",
        ZoneFullNameKey           = "P5x.ZoneFullName.Taiwan",
        ZoneDescriptionKey        = "P5x.ZoneDesc",
        ZoneHomePageUrl           = "https://www.p5x.com.tw/",
        GameVendorName            = "Iwplay / Black Wings Game Studio",
        GameRegistryKeyName       = "P5XGATLauncher",
        LauncherGameDirectoryName = "Persona 5 The Phantom X Taiwan",
        GameMainLanguage          = "zh-TW",
        SupportedLanguages        = ["Traditional Chinese"],
        AppDataProductFolderName  = "p5x_tw",
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                              = "2000005",
            GameResBranch                      = "OB_offical_PC",
            Platform                           = "Windows",
            GameResCdnUrls                     = ["https://patchp5x1.iwplay.com.tw/clientRes", "https://patchp5x2.iwplay.com.tw/clientRes"],
            LauncherPatcherConfigRelativePath  = @"P5XGAT\ResFilesM\2000005\PatcherConfig\PatcherConfig.json",
            LauncherBranch                     = "IwplayP5OB",
            LauncherCdnUrls                    = ["https://patchp5x1.iwplay.com.tw/hd", "https://patchp5x2.iwplay.com.tw/hd"],
            GameExecutableRelativePath         = ExecutableRelativePath,
            InstallMarkerRelativePaths         = [InstallMarkerRelativePath, @"P5XGAT\P5XGATGame.exe"],
            LauncherBootstrapperRelativePath   = @"P5XGAT\P5XGATGame.exe",
            LaunchArguments                    = "/launcher /directly /autoplay",
            SilentLaunch                       = true,
            LauncherSettingsIniRelativePath    = @"P5XGAT\UserData\Config\Config.ini",
            LauncherProcessBaseNames           = ["P5XGATGame", "P5XGATLauncher", "P5XGATUpdate", "P5XGATBrowser", "P5XGATWebBooster", "P5XGATErrRep", "GlobalLoginHelper"],
            LauncherRootDirName                = "P5XGAT",
            ContentRootDirName                 = "client",
            LauncherLogRelativePath            = @"UserData\Log\P5XGATGame.log",
            WritePatcherState                  = true,
            LocalBackgroundResPackRelativePath = @"P5XGAT\ResData\2000005.dat",
            LocalBackgroundResPackRccPath      = "res/res/2000005/main/mainbg.png",
            RemoteResPackManifestSuffix        = "/ResData/2000005.dat",
            RegistryInstallLocations           =
            [
                (@"SOFTWARE\P5XGATLauncher", "InstallPath"),
                (@"SOFTWARE\P5XGAT", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5XGATLauncher", "InstallLocation"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5XGAT", "InstallLocation")
            ],
            SettingsProfileKey                 = "P5X_Taiwan",
            LauncherAutoClickEnabled           = true,
            LaunchArgumentsAutoClick           = "/launcher /directly",
            LauncherAutoClickSilentSettings    = SharedAutoClickSilentSettings
        },
        NewsConfig = TaiwanNewsConfig
    };

    internal static readonly P5xRegionDescriptor Korea = new()
    {
        ProfileName               = "PersonaFiveThePhantomXKorea",
        ZoneName                  = "Korea",
        ZoneFullNameKey           = "P5x.ZoneFullName.Korea",
        ZoneDescriptionKey        = "P5x.ZoneDesc",
        ZoneHomePageUrl           = "https://p5x.perfectworld.com/kr/index.html",
        GameVendorName            = "Perfect World Games / Black Wings Game Studio",
        GameRegistryKeyName       = "P5XKORLauncher",
        LauncherGameDirectoryName = "Persona 5 The Phantom X Korea",
        GameMainLanguage          = "ko-KR",
        SupportedLanguages        = ["Korean"],
        AppDataProductFolderName  = "p5x_kr",
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                              = "1000150",
            GameResBranch                      = "KROB_offical_PC",
            Platform                           = "Windows",
            GameResCdnUrls                     = ["https://p5krcdn1.wmupd.com/clientRes", "https://p5krcdn2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath  = @"P5XKOR\ResFilesM\1000150\PatcherConfig\PatcherConfig.json",
            LauncherBranch                     = "PWRDP5OB",
            LauncherCdnUrls                    = ["https://p5krcdn1.wmupd.com/hd", "https://p5krcdn2.wmupd.com/hd"],
            GameExecutableRelativePath         = ExecutableRelativePath,
            InstallMarkerRelativePaths         = [InstallMarkerRelativePath, @"P5XKOR\P5XKORGame.exe"],
            LauncherBootstrapperRelativePath   = @"P5XKOR\P5XKORGame.exe",
            LaunchArguments                    = "/launcher /directly /autoplay",
            SilentLaunch                       = true,
            LauncherSettingsIniRelativePath    = @"P5XKOR\UserData\Config\Config.ini",
            LauncherProcessBaseNames           = ["P5XKORGame", "P5XKORLauncher", "P5XKORUpdate", "P5XKORBrowser", "P5XKORWebBooster", "P5XKORErrRep", "GlobalLoginHelper"],
            LauncherRootDirName                = "P5XKOR",
            ContentRootDirName                 = "client",
            LauncherLogRelativePath            = @"UserData\Log\P5XKORGame.log",
            WritePatcherState                  = true,
            LocalBackgroundResPackRelativePath = @"P5XKOR\ResData\1000150.dat",
            LocalBackgroundResPackRccPath      = "res/res/1000150/main/mainbg.png",
            RemoteResPackManifestSuffix        = "/ResData/1000150.dat",
            RegistryInstallLocations           =
            [
                (@"SOFTWARE\P5XKORLauncher", "InstallPath"),
                (@"SOFTWARE\P5XKOR", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5XKORLauncher", "InstallLocation"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5XKOR", "InstallLocation")
            ],
            SettingsProfileKey                 = "P5X_Korea",
            LauncherAutoClickEnabled           = true,
            LaunchArgumentsAutoClick           = "/launcher /directly",
            LauncherAutoClickSilentSettings    = SharedAutoClickSilentSettings
        },
        NewsConfig = KoreaNewsConfig
    };

    internal static readonly P5xRegionDescriptor Sea = new()
    {
        ProfileName               = "PersonaFiveThePhantomXSea",
        ZoneName                  = "Southeast Asia",
        ZoneFullNameKey           = "P5x.ZoneFullName.SEA",
        ZoneDescriptionKey        = "P5x.ZoneDesc",
        ZoneHomePageUrl           = "https://www.p5x-sea.com/",
        GameVendorName            = "Iwplay / Black Wings Game Studio",
        GameRegistryKeyName       = "P5XSEA",
        LauncherGameDirectoryName = "Persona 5 The Phantom X SEA",
        GameMainLanguage          = "en-US",
        SupportedLanguages        = ["English", "Chinese"],
        AppDataProductFolderName  = "p5x_sea",
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                              = SeaAppId,
            GameResBranch                      = "P5XSEA",
            Platform                           = "Windows",
            GameResCdnUrls                     = ["https://patchp5xsea1.iwplay.com.tw/clientRes", "https://patchp5xsea2.iwplay.com.tw/clientRes"],
            LauncherPatcherConfigRelativePath  = @"P5XLaunch\ResFilesM\2000018\PatcherConfig\PatcherConfig.json",
            LauncherBranch                     = SeaLauncherBranch,
            LauncherCdnUrls                    = ["https://patchp5xsea1.iwplay.com.tw/hd", "https://patchp5xsea2.iwplay.com.tw/hd"],
            GameExecutableRelativePath         = ExecutableRelativePath,
            InstallMarkerRelativePaths         = [InstallMarkerRelativePath, @"P5XLaunch\P5XGame.exe"],
            LauncherBootstrapperRelativePath   = @"P5XLaunch\P5XGame.exe",
            LaunchArguments                    = "/launcher /directly /autoplay",
            SilentLaunch                       = true,
            LauncherSettingsIniRelativePath    = @"P5XLaunch\UserData\Config\Config.ini",
            LauncherProcessBaseNames           = ["P5XGame", "P5XLauncher", "P5XUpdate", "P5XBrowser", "P5XWebBooster", "P5XErrRep", "GlobalLoginHelper"],
            LauncherRootDirName                = "P5XLaunch",
            ContentRootDirName                 = "client",
            LauncherLogRelativePath            = @"UserData\Log\P5XGame.log",
            WritePatcherState                  = true,
            LocalBackgroundResPackRelativePath = @"P5XLaunch\ResData\2000018.dat",
            LocalBackgroundResPackRccPath      = "res/res/2000018/main/mainbg.png",
            RemoteResPackManifestSuffix        = "/ResData/2000018.dat",
            RegistryInstallLocations           =
            [
                (@"SOFTWARE\P5XSEA", "InstallPath"),
                (@"SOFTWARE\PerfectWorld\P5X", "InstallPath"),
                (@"SOFTWARE\P5X", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5XSEA", "InstallLocation"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P5X", "InstallLocation")
            ],
            SettingsProfileKey                 = "P5X_SEA",
            LauncherAutoClickEnabled           = true,
            LaunchArgumentsAutoClick           = "/launcher /directly",
            LauncherAutoClickSilentSettings    = SharedAutoClickSilentSettings
        },
        NewsConfig = SeaNewsConfig
    };

    internal static readonly P5xRegionDescriptor[] All = [CN, Taiwan, Korea, Sea];

    /// <summary>
    ///     Detects which regional <see cref="PerfectWorldGameConfig"/> matches an existing on-disk P5X installation
    ///     directory (used by standalone unmanaged integrity check/repair exports).
    /// </summary>
    internal static PerfectWorldGameConfig DetectConfigForInstallPath(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return CN.GameConfig;

        try
        {
            if (File.Exists(Path.Combine(installPath, "P5XGAT", "P5XGATGame.exe")) ||
                File.Exists(Path.Combine(installPath, "P5XGAT", "UserData", "Patcher", "PatcherSDK", "config.xml")))
            {
                return Taiwan.GameConfig;
            }

            if (File.Exists(Path.Combine(installPath, "P5XKOR", "P5XKORGame.exe")) ||
                File.Exists(Path.Combine(installPath, "P5XKOR", "UserData", "Patcher", "PatcherSDK", "config.xml")))
            {
                return Korea.GameConfig;
            }

            if (Directory.Exists(Path.Combine(installPath, "P5XLaunch", "ResFilesM", SeaAppId)) ||
                File.Exists(Path.Combine(installPath, "P5XLaunch", "ResData", SeaAppId + ".dat")) ||
                IsSeaLauncherIni(Path.Combine(installPath, "P5XLaunch", "Config", "Config.ini")))
            {
                return Sea.GameConfig;
            }
        }
        catch
        {
            // Fall through to default CN config.
        }

        return CN.GameConfig;
    }

    private static bool IsSeaLauncherIni(string iniPath)
    {
        if (!File.Exists(iniPath)) return false;

        try
        {
            foreach (string line in File.ReadLines(iniPath))
            {
                int sep = line.IndexOf('=');
                if (sep <= 0) continue;

                string key = line[..sep].Trim();
                string val = line[(sep + 1)..].Trim().Trim('"');

                if (key.Equals("GameID", StringComparison.OrdinalIgnoreCase) &&
                    val.Equals(SeaAppId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if ((key.Equals("Branch", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("VersionInfoFileURL", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("BackupVersionURL", StringComparison.OrdinalIgnoreCase)) &&
                    val.Contains(SeaLauncherBranch, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore unreadable INI.
        }

        return false;
    }
}
