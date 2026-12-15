using System;
using System.Collections.Generic;
using System.IO;
using Hi3Helper.PerfectWorld.Core;
using Hi3Helper.PerfectWorld.Core.Management.Api;

namespace Hi3Helper.Plugin.ToF.Management.PresetConfig;

/// <summary>
///     Static descriptor for one Tower of Fantasy (幻塔) regional deployment. Each region is registered as an
///     independent Collapse <c>IPluginPresetConfig</c> sharing <c>GameName = "Tower of Fantasy"</c> with a distinct
///     locale-invariant <see cref="ZoneName"/> (matching Collapse's <c>_GameClientRegions</c> table) and
///     <see cref="ProfileName"/>, giving every region its own install directory, settings profile, and media cache.
/// </summary>
internal sealed class TofRegionDescriptor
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
    public required PerfectWorldGameConfig GameConfig { get; init; }
    public required PerfectWorldNewsConfig NewsConfig { get; init; }
}

internal static class TofRegionConfigs
{
    // Real game binary (64-bit UE4 client) and packed runtime install marker shared by all standalone pw_sdk ToF regions.
    internal const string ExecutableRelativePath = @"Client\WindowsNoEditor\Hotta\Binaries\Win64\QRSL.exe";
    internal const string InstallMarkerRelativePath = @"Client\WindowsNoEditor\Hotta\Plugins\Patcher\Binaries\Win64\PatcherSDK_x64.dll";

    private const string TaiwanAppId = "2000003";
    private const string TaiwanLauncherBranch = "HTTwOB";

    private static readonly (string Key, string Value)[] SharedAutoClickSilentSettings =
        [("autoLogin", "1"), ("autoRun", "0"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")];

    private static readonly PerfectWorldNewsConfig CnNewsConfig = new()
    {
        NewsPageUrl         = "https://ht.wanmei.com/launcher/index.html",
        NewsLinkBaseUrl     = "https://ht.wanmei.com",
        BannerJsUrl         = "https://static.games.wanmei.com/public/commonData/gamesData/gameSwiper/ht-gameSwiper.js",
        BannerJsCarouselKey = "lb1",
        Referer             = "https://ht.wanmei.com/",
        Layout              = PerfectWorldNewsLayout.NewsContEwmList
    };

    private static readonly PerfectWorldNewsConfig GlobalNewsConfig = new()
    {
        NewsPageUrl     = "https://tof.perfectworld.com/include/indexGamenewsJson.js",
        NewsLinkBaseUrl = "https://tof.perfectworld.com",
        BannerJsUrl     = "https://tof.perfectworld.com/include/indexNewspicJson.js",
        SocialJsUrl     = "https://tof.perfectworld.com/js/publicDown.js",
        Referer         = "https://tof.perfectworld.com/",
        Layout          = PerfectWorldNewsLayout.TofGlobalJs
    };

    private static readonly PerfectWorldNewsConfig TaiwanNewsConfig = new()
    {
        NewsPageUrl            = "https://www.hotta.com.tw/platform/index.html",
        NewsLinkBaseUrl        = "https://www.hotta.com.tw",
        Referer                = "https://www.hotta.com.tw/",
        Layout                 = PerfectWorldNewsLayout.IwplayTaiwan,
        TaiwanCarouselHtmlUrl  = "https://www.hotta.com.tw/CmsBanner/ubanner_A.html",
        TaiwanNewsFragmentUrls =
        [
            "https://www.hotta.com.tw/news/indexS_1.html",
            "https://www.hotta.com.tw/news/indexS_2.html",
            "https://www.hotta.com.tw/news/indexS_3.html"
        ]
    };

    /// <summary>
    ///     Mainland China official standalone PC server (<c>AppId = 1256</c>).
    ///     Note: CN's <c>WmgpMobileGame.exe</c> is a 32-bit WOW64 x86 Qt5 launcher (injected via
    ///     <c>PwAutoClick_x86.dll</c>) and accepts <c>/launcher</c> + <c>/autoplay</c> without <c>/directly</c>.
    /// </summary>
    internal static readonly TofRegionDescriptor CN = new()
    {
        ProfileName               = "TowerOfFantasy",
        ZoneName                  = "Mainland China",
        ZoneFullNameKey           = "Tof.ZoneFullName.CN",
        ZoneDescriptionKey        = "Tof.ZoneDesc",
        ZoneHomePageUrl           = "https://ht.wanmei.com/",
        GameVendorName            = "Hotta Studio",
        GameRegistryKeyName       = "TowerOfFantasy",
        LauncherGameDirectoryName = "Tower of Fantasy Game",
        GameMainLanguage          = "zh-CN",
        SupportedLanguages        = ["Chinese"],
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                             = "1256",
            GameResBranch                     = "Windows55",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://htcdn1.wmupd.com/clientRes", "https://htcdn2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath = @"WmGpLaunch\ResFilesM\1256\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "htob",
            LauncherCdnUrls                   = ["https://htcdn1.wmupd.com/hd", "https://htcdn2.wmupd.com/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"WmGpLaunch\WmgpMobileGame.exe"],
            LauncherBootstrapperRelativePath  = @"WmGpLaunch\WmgpMobileGame.exe",
            LaunchArguments                   = "/launcher /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"WmGpLaunch\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["WmgpMobileGame", "WmgpLauncher", "WmgpUpdate", "WmgpBrowser", "WmgpWebBooster", "WmgpErrRep"],
            LauncherRootDirName               = "WmGpLaunch",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\WmgpMobileGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            WritePatcherState                 = true,
            RemoteResPackManifestSuffix       = "/ResData/1256.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\PerfectWorld\HT", "InstallPath"),
                (@"SOFTWARE\gameLauncher", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\gameLauncher", "InstallLocation"),
                (@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\gameLauncher", "InstallLocation")
            ],
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "ToF"
        },
        NewsConfig = CnNewsConfig
    };

    /// <summary>
    ///     Unified Global standalone PC server (<c>AppId = 1000129</c>), covering North America, Europe, Japan,
    ///     Korea (<c>tof.pwrd.co.kr</c> merged into <c>tof.perfectworld.com/kr/</c>), Southeast Asia, and LATAM.
    /// </summary>
    internal static readonly TofRegionDescriptor Global = new()
    {
        ProfileName               = "TowerOfFantasyGlobal",
        ZoneName                  = "Global",
        ZoneFullNameKey           = "Tof.ZoneFullName.Global",
        ZoneDescriptionKey        = "Tof.ZoneDesc",
        ZoneHomePageUrl           = "https://tof.perfectworld.com/",
        GameVendorName            = "Perfect World Games / Hotta Studio",
        GameRegistryKeyName       = "TowerOfFantasy_Global",
        LauncherGameDirectoryName = "Tower of Fantasy Global",
        GameMainLanguage          = "en-US",
        SupportedLanguages        =
        [
            "English", "Japanese", "Korean", "Chinese", "German", "French",
            "Spanish", "Portuguese", "Russian", "Indonesian", "Thai"
        ],
        GameConfig = new PerfectWorldGameConfig
        {
            AppId                             = "1000129",
            GameResBranch                     = "OBPC_2_5",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://htkrydpatch1.wmupd.com/clientRes", "https://htkrydpatch2.wmupd.com/clientRes"],
            LauncherPatcherConfigRelativePath = @"HottaLaunch\ResFilesM\1000129\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = "HTIntlOB",
            LauncherCdnUrls                   = ["https://htkrydpatch1.wmupd.com/hd", "https://htkrydpatch2.wmupd.com/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"HottaLaunch\HottaGame.exe"],
            LauncherBootstrapperRelativePath  = @"HottaLaunch\HottaGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"HottaLaunch\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["HottaGame", "HottaLauncher", "HottaUpdate", "HottaBrowser", "HottaWebBooster", "HottaErrRep", "GlobalLoginHelper"],
            LauncherRootDirName               = "HottaLaunch",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\HottaGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            WritePatcherState                 = true,
            RemoteResPackManifestSuffix       = "/ResData/1000129.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\TowerOfFantasy_Global", "InstallPath"),
                (@"SOFTWARE\HottaLauncher", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TowerOfFantasy_Global", "InstallLocation"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\HottaLauncher", "InstallLocation")
            ],
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "ToF_Global"
        },
        NewsConfig = GlobalNewsConfig
    };

    /// <summary>
    ///     Taiwan / Hong Kong / Macau standalone PC server (<c>AppId = 2000003</c>, published by Iwplay).
    ///     Shares <c>WmGpLaunch\WmgpMobileGame.exe</c> directory naming with CN (isolated via <c>GameID=2000003</c>
    ///     and <c>Branch=HTTwOB</c>), while using a 64-bit x64 launcher binary supporting <c>/directly</c>.
    /// </summary>
    internal static readonly TofRegionDescriptor Taiwan = new()
    {
        ProfileName               = "TowerOfFantasyTaiwan",
        ZoneName                  = "TW/HK/MO",
        ZoneFullNameKey           = "Tof.ZoneFullName.Taiwan",
        ZoneDescriptionKey        = "Tof.ZoneDesc",
        ZoneHomePageUrl           = "https://www.hotta.com.tw/",
        GameVendorName            = "Iwplay / Hotta Studio",
        GameRegistryKeyName       = "TowerOfFantasyTaiwan",
        LauncherGameDirectoryName = "Tower of Fantasy Taiwan",
        GameMainLanguage          = "zh-TW",
        SupportedLanguages        = ["Traditional Chinese"],
        GameConfig                = new PerfectWorldGameConfig
        {
            AppId                             = TaiwanAppId,
            GameResBranch                     = "OBPC_2_5",
            Platform                          = "Windows",
            GameResCdnUrls                    = ["https://patchht1.iwplay.com.tw/clientRes", "https://patchht2.iwplay.com.tw/clientRes"],
            LauncherPatcherConfigRelativePath = @"WmGpLaunch\ResFilesM\2000003\PatcherConfig\PatcherConfig.json",
            LauncherBranch                    = TaiwanLauncherBranch,
            LauncherCdnUrls                   = ["https://patchht1.iwplay.com.tw/hd", "https://patchht2.iwplay.com.tw/hd"],
            GameExecutableRelativePath        = ExecutableRelativePath,
            InstallMarkerRelativePaths        = [InstallMarkerRelativePath, @"WmGpLaunch\WmgpMobileGame.exe"],
            LauncherBootstrapperRelativePath  = @"WmGpLaunch\WmgpMobileGame.exe",
            LaunchArguments                   = "/launcher /directly /autoplay",
            SilentLaunch                      = true,
            LauncherSettingsIniRelativePath   = @"WmGpLaunch\UserData\Config\Config.ini",
            LauncherProcessBaseNames          = ["WmgpMobileGame", "WmgpLauncher", "WmgpUpdate", "WmgpBrowser", "WmgpWebBooster", "WmgpErrRep", "GlobalLoginHelper"],
            LauncherRootDirName               = "WmGpLaunch",
            ContentRootDirName                = "Client",
            LauncherLogRelativePath           = @"UserData\Log\WmgpMobileGame.log",
            LauncherAutoClickEnabled          = true,
            LaunchArgumentsAutoClick          = "/launcher /directly",
            LauncherAutoClickSilentSettings   = SharedAutoClickSilentSettings,
            WritePatcherState                 = true,
            RemoteResPackManifestSuffix       = "/ResData/2000003.dat",
            RegistryInstallLocations          =
            [
                (@"SOFTWARE\Iwplay\HT", "InstallPath"),
                (@"SOFTWARE\gameLauncher", "InstallPath"),
                (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\gameLauncher", "InstallLocation")
            ],
            SupportsGraphicsApiSetting        = true,
            SettingsProfileKey                = "ToF_Taiwan"
        },
        NewsConfig = TaiwanNewsConfig
    };

    internal static readonly TofRegionDescriptor[] All = [CN, Global, Taiwan];

    /// <summary>
    ///     Detects which regional <see cref="PerfectWorldGameConfig"/> matches an existing on-disk ToF installation
    ///     directory (used by standalone unmanaged integrity check/repair exports).
    /// </summary>
    internal static PerfectWorldGameConfig DetectConfigForInstallPath(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return CN.GameConfig;

        try
        {
            if (File.Exists(Path.Combine(installPath, "HottaLaunch", "HottaGame.exe")) ||
                File.Exists(Path.Combine(installPath, "HottaLaunch", "UserData", "Patcher", "PatcherSDK", "config.xml")))
            {
                return Global.GameConfig;
            }

            if (Directory.Exists(Path.Combine(installPath, "WmGpLaunch", "ResFilesM", TaiwanAppId)) ||
                File.Exists(Path.Combine(installPath, "WmGpLaunch", "ResData", TaiwanAppId + ".dat")) ||
                IsTaiwanLauncherIni(Path.Combine(installPath, "WmGpLaunch", "Config", "Config.ini")))
            {
                return Taiwan.GameConfig;
            }
        }
        catch
        {
            // Fall through to default CN config.
        }

        return CN.GameConfig;
    }

    private static bool IsTaiwanLauncherIni(string iniPath)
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
                    val.Equals(TaiwanAppId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if ((key.Equals("Branch", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("VersionInfoFileURL", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("BackupVersionURL", StringComparison.OrdinalIgnoreCase)) &&
                    val.Contains(TaiwanLauncherBranch, StringComparison.OrdinalIgnoreCase))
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
