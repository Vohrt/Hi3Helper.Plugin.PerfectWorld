using System;
using System.Collections.Generic;
using System.IO;
using Hi3Helper.PerfectWorld.Core;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.PerfectWorld.Core.Management.Api;

namespace Hi3Helper.Plugin.NTE.Management.PresetConfig;

/// <summary>
///     Static descriptor for one Neverness To Everness regional deployment. Each region is registered as an
///     independent Collapse <c>IPluginPresetConfig</c> sharing <c>GameName = "Neverness To Everness"</c> with a
///     distinct locale-invariant <see cref="ZoneName"/> (matching Collapse's <c>_GameClientRegions</c> table) and
///     <see cref="ProfileName"/>, giving every region its own install directory, settings profile, and media cache.
/// </summary>
internal sealed class NteRegionDescriptor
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
    public string? LocalAppDataFallbackSubPath { get; init; }
    public required PerfectWorldGameConfig GameConfig { get; init; }
    public required PerfectWorldNewsConfig NewsConfig { get; init; }
}

internal static class NteRegionConfigs
{
    // Real game binary (UE5 client) and packed runtime install marker shared by all NTE regions.
    internal const string ExecutableRelativePath = @"Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe";
    internal const string InstallMarkerRelativePath = @"Client\WindowsNoEditor\HT\Binaries\Win64\HTGameBase.dll";

    private const string BilibiliLauncherVersionPath = "/hd/publish_ob_B/launcher/Version.ini";

    private static readonly (string Tag, string DisplayName)[] SharedVoicePacks =
    [
        ("pakchunk101", "中文语音 (CN)"),
        ("pakchunk102", "日语语音 (JP)"),
        ("pakchunk103", "英语语音 (EN)"),
        ("pakchunk104", "韩语语音 (KR)")
    ];

    private static readonly (string Key, string Value)[] SharedAutoClickSilentSettings =
        [("autoLogin", "1"), ("autoRun", "0"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")];

    private static readonly PerfectWorldNewsConfig CnNewsConfig = new()
    {
        NewsPageUrl     = "https://yh.wanmei.com/launcher/launcher_ob.html?expand=1",
        NewsLinkBaseUrl = "https://yh.wanmei.com",
        BannerJsUrl     = "https://static.games.wanmei.com/public/commonData/gamesData/gameSwiper/yh-gameSwiper.js",
        Referer         = "https://yh.wanmei.com/"
    };

    private static readonly PerfectWorldNewsConfig GlobalNewsConfig = new()
    {
        NewsPageUrl                   = "https://nte.perfectworld.com/launcher/launcher_ob2_en.html",
        NewsPageUrlResolver           = locale =>
            $"https://nte.perfectworld.com/launcher/launcher_ob2_{PerfectWorldLocalization.ResolveGlobalNtePageSuffix(locale)}.html",
        NewsLinkBaseUrl               = "https://nte.perfectworld.com",
        BannerJsUrl                   = "https://www.perfectworld.com/public/commonData/gamesData/gameSwiper/nte-gameSwiper.js",
        BannerJsCarouselKey           = "lb1_en",
        DetectBannerCarouselKeyFromHtml = true,
        Referer                       = "https://nte.perfectworld.com/",
        Layout                        = PerfectWorldNewsLayout.NewsContEwmList
    };

    private static readonly PerfectWorldNewsConfig TaiwanNewsConfig = new()
    {
        NewsPageUrl            = "https://nte.iwplay.com.tw/platform/index.html",
        NewsLinkBaseUrl        = "https://nte.iwplay.com.tw",
        Referer                = "https://nte.iwplay.com.tw/",
        Layout                 = PerfectWorldNewsLayout.IwplayTaiwan,
        TaiwanCarouselHtmlUrl  = "https://nte.iwplay.com.tw/CmsBanner/ubanner_A.html",
        TaiwanNewsFragmentUrls =
        [
            "https://nte.iwplay.com.tw/news/indexS_1.html",
            "https://nte.iwplay.com.tw/news/indexS_2.html",
            "https://nte.iwplay.com.tw/news/indexS_3.html"
        ]
    };

    internal static readonly NteRegionDescriptor CN = new()
    {
        ProfileName               = "NevernessToEverness",
        ZoneName                  = "Mainland China",
        ZoneFullNameKey           = "Nte.ZoneFullName.CN",
        ZoneDescriptionKey        = "Nte.ZoneDesc",
        ZoneHomePageUrl           = "https://yh.wanmei.com/",
        GameVendorName            = "Hotta Studio",
        GameRegistryKeyName       = "NevernessToEverness",
        LauncherGameDirectoryName = "Neverness To Everness Game",
        GameMainLanguage          = "zh-CN",
        SupportedLanguages        = ["Chinese"],
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                             = "1289",
            GameResBranch                     = "PC_150",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://yhcdn1.wmupd.com/clientRes", "https://yhcdn2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath = @"NTELauncher\ResFilesM\1289\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "publish_ob",
            LauncherCdnUrls                   = ["https://yhcdn1.wmupd.com/hd", "https://yhcdn2.wmupd.com/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"NTELauncher\NTEGame.exe"],
            LauncherBootstrapperRelativePath  = @"NTELauncher\NTEGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"NTELauncher\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["NTEGame", "NTELauncher", "NTEUpdate", "NTEBrowser", "NTEWebBooster", "NTEErrRep"],
            LauncherRootDirName               = "NTELauncher",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\NTEGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            DeferredContentPathMarkers        = ["/TagPatchPaks/"],
            DeferredContentKeepMarkers        = [],
            WritePatcherState                 = true,
            LogoOverlayResPackRelativePath    = @"NTELauncher\ResData\1289.dat",
            LogoOverlayRccPath                = "res/res/1289/main/slogan.png",
            RemoteResPackManifestSuffix       = "/ResData/1289.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\PerfectWorld\NTE", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NevernessToEverness", "InstallLocation")
            ],
            AvailableVoicePacks               = SharedVoicePacks,
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "NTE"
        },
        NewsConfig = CnNewsConfig
    };

    internal static readonly NteRegionDescriptor Bilibili = new()
    {
        ProfileName               = "NevernessToEvernessBilibili",
        ZoneName                  = "Bilibili",
        ZoneFullNameKey           = "Nte.ZoneFullName.Bilibili",
        ZoneDescriptionKey        = "Nte.ZoneDesc",
        ZoneHomePageUrl           = "https://yh.wanmei.com/",
        GameVendorName            = "Hotta Studio",
        GameRegistryKeyName       = "NevernessToEvernessBilibili",
        LauncherGameDirectoryName = "Neverness To Everness (Bilibili)",
        GameMainLanguage          = "zh-CN",
        SupportedLanguages        = ["Chinese"],
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                             = "1289",
            GameResBranch                     = "PC_150",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://yhcdn1.wmupd.com/clientRes", "https://yhcdn2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath = @"NTELauncher\ResFilesM\1289\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "publish_ob_B",
            LauncherCdnUrls                   = ["https://yhcdn1.wmupd.com/hd", "https://yhcdn2.wmupd.com/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"NTELauncher\NTEGame.exe"],
            LauncherBootstrapperRelativePath  = @"NTELauncher\NTEGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"NTELauncher\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["NTEGame", "NTELauncher", "NTEUpdate", "NTEBrowser", "NTEWebBooster", "NTEErrRep"],
            LauncherRootDirName               = "NTELauncher",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\NTEGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            DeferredContentPathMarkers        = ["/TagPatchPaks/"],
            DeferredContentKeepMarkers        = [],
            WritePatcherState                 = true,
            LogoOverlayResPackRelativePath    = @"NTELauncher\ResData\1289.dat",
            LogoOverlayRccPath                = "res/res/1289/main/slogan.png",
            RemoteResPackManifestSuffix       = "/ResData/1289.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\PerfectWorld\NTEBilibili", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NevernessToEvernessBilibili", "InstallLocation")
            ],
            AvailableVoicePacks               = SharedVoicePacks,
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "NTE_Bilibili"
        },
        NewsConfig = CnNewsConfig
    };

    internal static readonly NteRegionDescriptor Global = new()
    {
        ProfileName                 = "NevernessToEvernessGlobal",
        ZoneName                    = "Global",
        ZoneFullNameKey             = "Nte.ZoneFullName.Global",
        ZoneDescriptionKey          = "Nte.ZoneDesc",
        ZoneHomePageUrl             = "https://nte.perfectworld.com/",
        GameVendorName              = "Hotta Studio",
        GameRegistryKeyName         = "NTEGlobal",
        LauncherGameDirectoryName   = "Neverness To Everness Global",
        GameMainLanguage            = "en-US",
        SupportedLanguages          = ["English", "Chinese", "Traditional Chinese", "Japanese", "Korean"],
        LocalAppDataFallbackSubPath = Path.Combine("HT", "Saved"),
        GameConfig                  = new PerfectWorldGameConfig
        {
            AppId                             = "3000001",
            GameResBranch                     = "PC_140",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://ntecdn1.perfectworld.com/clientRes", "https://ntecdn2.perfectworld.com/clientRes"],
            LauncherPatcherConfigRelativePath = @"NTEGlobal\ResFilesM\3000001\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "publish_PC",
            LauncherCdnUrls                   = ["https://ntecdn1.perfectworld.com/hd", "https://ntecdn2.perfectworld.com/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"NTEGlobal\NTEGlobalGame.exe"],
            LauncherBootstrapperRelativePath  = @"NTEGlobal\NTEGlobalGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"NTEGlobal\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["NTEGlobalGame", "NTEGlobalLauncher", "NTEGlobalUpdate", "NTEGlobalBrowser", "NTEGlobalWebBooster", "NTEGlobalErrRep"],
            LauncherRootDirName               = "NTEGlobal",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\NTEGlobalGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            DeferredContentPathMarkers        = ["/TagPatchPaks/"],
            DeferredContentKeepMarkers        = [],
            WritePatcherState                 = true,
            LogoOverlayResPackRelativePath    = @"NTEGlobal\ResData\3000001.dat",
            LogoOverlayRccPath                = "res/res/3000001/image_lang/en/main/slogan.png",
            LogoOverlayRccPathResolver        = locale =>
                $"res/res/3000001/image_lang/{PerfectWorldLocalization.ResolveGlobalNteLanguageCode(locale)}/main/slogan.png",
            RemoteResPackManifestSuffix       = "/ResData/3000001.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\NTEGlobal", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NTEGlobal", "InstallLocation")
            ],
            AvailableVoicePacks               = SharedVoicePacks,
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "NTE_Global"
        },
        NewsConfig = GlobalNewsConfig
    };

    internal static readonly NteRegionDescriptor Taiwan = new()
    {
        ProfileName                 = "NevernessToEvernessTaiwan",
        ZoneName                    = "TW/HK/MO",
        ZoneFullNameKey             = "Nte.ZoneFullName.Taiwan",
        ZoneDescriptionKey          = "Nte.ZoneDesc",
        ZoneHomePageUrl             = "https://nte.iwplay.com.tw/",
        GameVendorName              = "Iwplay / Hotta Studio",
        GameRegistryKeyName         = "NTETW",
        LauncherGameDirectoryName   = "Neverness To Everness Taiwan",
        GameMainLanguage            = "zh-TW",
        SupportedLanguages          = ["Traditional Chinese"],
        LocalAppDataFallbackSubPath = "HT",
        GameConfig                  = new PerfectWorldGameConfig
        {
            AppId                             = "2000013",
            GameResBranch                     = "PC_140",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://patchnte1.iwplay.com.tw/clientRes", "https://patchnte2.iwplay.com.tw/clientRes"],
            LauncherPatcherConfigRelativePath = @"NTETW\ResFilesM\2000013\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "OBpublish_PC",
            LauncherCdnUrls                   = ["https://patchnte1.iwplay.com.tw/hd", "https://patchnte2.iwplay.com.tw/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"NTETW\NTETWGame.exe"],
            LauncherBootstrapperRelativePath  = @"NTETW\NTETWGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"NTETW\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["NTETWGame", "NTETWLauncher", "NTETWUpdate", "NTETWBrowser", "NTETWWebBooster", "NTETWErrRep"],
            LauncherRootDirName               = "NTETW",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\NTETWGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            DeferredContentPathMarkers        = ["/TagPatchPaks/"],
            DeferredContentKeepMarkers        = [],
            WritePatcherState                 = true,
            LogoOverlayResPackRelativePath    = @"NTETW\ResData\2000013.dat",
            LogoOverlayRccPath                = "res/res/2000013/image_lang/zh-tw/main/slogan.png",
            RemoteResPackManifestSuffix       = "/ResData/2000013.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\NTETW", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NTETW", "InstallLocation")
            ],
            AvailableVoicePacks               = SharedVoicePacks,
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "NTE_Taiwan"
        },
        NewsConfig = TaiwanNewsConfig
    };

    internal static readonly NteRegionDescriptor[] All = [CN, Bilibili, Global, Taiwan];

    /// <summary>
    ///     Detects which regional <see cref="PerfectWorldGameConfig"/> matches an existing on-disk NTE installation
    ///     directory (used by standalone unmanaged integrity check/repair exports).
    /// </summary>
    internal static PerfectWorldGameConfig DetectConfigForInstallPath(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return CN.GameConfig;

        try
        {
            if (File.Exists(Path.Combine(installPath, "NTEGlobal", "NTEGlobalGame.exe")) ||
                File.Exists(Path.Combine(installPath, "NTEGlobal", "UserData", "Patcher", "PatcherSDK", "config.xml")))
            {
                return Global.GameConfig;
            }

            if (File.Exists(Path.Combine(installPath, "NTETW", "NTETWGame.exe")) ||
                File.Exists(Path.Combine(installPath, "NTETW", "UserData", "Patcher", "PatcherSDK", "config.xml")))
            {
                return Taiwan.GameConfig;
            }

            string cnLauncherConfig = Path.Combine(installPath, "NTELauncher", "Config", "Config.ini");
            if (IsBilibiliLauncherIni(cnLauncherConfig))
            {
                return Bilibili.GameConfig;
            }
        }
        catch
        {
            // Fall through to default CN config.
        }

        return CN.GameConfig;
    }

    private static bool IsBilibiliLauncherIni(string iniPath)
    {
        if (!File.Exists(iniPath)) return false;

        try
        {
            foreach (string line in File.ReadLines(iniPath))
            {
                int sep = line.IndexOf('=');
                if (sep < 0) continue;

                string key = line[..sep].Trim();
                if (!key.Equals("VersionInfoFileURL", StringComparison.OrdinalIgnoreCase) &&
                    !key.Equals("BackupVersionURL", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string val = line[(sep + 1)..].Trim().Trim('"');
                if (val.Contains(BilibiliLauncherVersionPath, StringComparison.OrdinalIgnoreCase))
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
