using System;
using System.Globalization;
using System.IO;

namespace Hi3Helper.PerfectWorld.Core;

/// <summary>
///     Immutable per-game configuration for a Perfect World <c>pw_sdk</c> title. A thin plugin
///     supplies one of these to describe its game; everything CDN/URL related is derived from it so the
///     core stays game-agnostic and reusable across pw_sdk titles.
/// </summary>
public sealed class PerfectWorldGameConfig
{
    /// <summary>Numeric application id used to derive the manifest AES key (NTE / 异环 = <c>1289</c>).</summary>
    public required string AppId { get; init; }

    /// <summary>
    ///     Seed (default) game-resource branch, e.g. <c>publish_PC</c>.
    /// </summary>
    /// <remarks>
    ///     This is only the <em>entry</em> branch. A <c>pw_sdk</c> title may move its live resources to a different
    ///     branch at a major version bump while leaving the old one frozen on its last manifest (异环/NTE 1.4:
    ///     <c>publish_PC</c> → <c>PC_140</c>). The branch actually in use is therefore resolved at runtime — from the
    ///     vendor's on-disk <c>PatcherConfig.json</c> and from the branch advertised in <c>config.xml</c>'s
    ///     <c>&lt;ResConfig&gt;</c> blob — and exposed as <c>PerfectWorldGameManager.EffectiveGameResBranch</c>. Always
    ///     build resource URLs with that effective branch, not with this property directly.
    /// </remarks>
    public required string GameResBranch { get; init; }

    /// <summary>
    ///     Install-relative path of the vendor patcher configuration that declares the resource branch currently in
    ///     use, e.g. <c>NTELauncher\ResFilesM\1289\PatcherConfig\PatcherConfig.json</c> for 异环/NTE or
    ///     <c>P5XLaunch\ResFilesM\1264\PatcherConfig\PatcherConfig.json</c> for P5X. The vendor rewrites this file
    ///     (as part of its launcher tree) when it moves to a new resource branch, so it is the local, authoritative
    ///     hint for which branch to read first. Empty disables the local probe; the branch advertised inside
    ///     <c>config.xml</c> is still honoured.
    /// </summary>
    public string LauncherPatcherConfigRelativePath { get; init; } = string.Empty;

    /// <summary>Platform path segment used in the resource URLs, e.g. <c>Windows</c>.</summary>
    public string Platform { get; init; } = "Windows";

    /// <summary>
    ///     Ordered list of game-resource CDN roots (primary first, backups after), each ending at
    ///     <c>/clientRes</c>, e.g. <c>https://yhcdn1.wmupd.com/clientRes</c>.
    /// </summary>
    public required string[] GameResCdnUrls { get; init; }

    /// <summary>Launcher self-update branch, e.g. <c>publish_ob</c>.</summary>
    public required string LauncherBranch { get; init; }

    /// <summary>
    ///     Ordered list of launcher-distribution CDN roots, each ending at <c>/hd</c>,
    ///     e.g. <c>https://yhcdn1.wmupd.com/hd</c>.
    /// </summary>
    public required string[] LauncherCdnUrls { get; init; }

    /// <summary>
    ///     Path (relative to the install root) of the executable Collapse should launch and use to detect an
    ///     installation, e.g. <c>Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe</c>.
    /// </summary>
    public required string GameExecutableRelativePath { get; init; }

    /// <summary>
    ///     Additional files (relative to the install root) that must also exist for the install to be considered
    ///     complete. This guards against a partially-downloaded install (e.g. the main executable present but the
    ///     packed runtime files missing) being mistaken for a finished one. Optional; empty by default.
    /// </summary>
    public string[] InstallMarkerRelativePaths { get; init; } = [];

    /// <summary>
    ///     Optional path (relative to the install root) of the vendor bootstrapper that wraps the real game
    ///     executable, e.g. <c>NTELauncher\NTEGame.exe</c>. When present on disk it is preferred for launching
    ///     (with <see cref="LaunchArguments"/>) so vendor start-up steps such as anti-cheat set-up still run;
    ///     otherwise <see cref="GameExecutableRelativePath"/> is launched directly.
    /// </summary>
    public string LauncherBootstrapperRelativePath { get; init; } = string.Empty;

    /// <summary>Command-line arguments passed to the bootstrapper when it is used, e.g. <c>/launcher</c>.</summary>
    public string LaunchArguments { get; init; } = string.Empty;

    /// <summary>
    ///     When <see langword="true"/>, the plugin drives the vendor launcher "silently": it patches the launcher's
    ///     own settings (auto-login / auto-start game / quit-with-game) before launch and tracks the real game
    ///     process instead of the launcher, so the user does not have to click "Start" and the launcher does not
    ///     reappear after the game exits. The launcher runs in its normal window during start-up and minimises itself
    ///     to the tray once the game starts (like the official launcher after a manual click). Requires
    ///     <see cref="LauncherBootstrapperRelativePath"/> to be set.
    /// </summary>
    public bool SilentLaunch { get; init; }

    /// <summary>
    ///     Path (relative to the install root) of the vendor launcher's mutable, user-writable settings INI that
    ///     the plugin patches for silent launch, e.g. <c>NTELauncher\UserData\Config\Config.ini</c>. This file is
    ///     NOT integrity-checked by the launcher self-update, so patching it is safe. Empty disables patching.
    /// </summary>
    public string LauncherSettingsIniRelativePath { get; init; } = string.Empty;

    /// <summary>
    ///     Base names (without extension) of the vendor launcher's process tree, used to detect the launcher tree and
    ///     clean it up after the game exits, e.g. <c>["NTEGame", "NTELauncher", ...]</c>.
    /// </summary>
    public string[] LauncherProcessBaseNames { get; init; } = [];

    /// <summary>
    ///     Install-relative directory that holds the vendor launcher (the self-update target of the launcher
    ///     <c>AllFiles.xml</c> manifest and the location of the official <c>PatcherSDK\config.xml</c>), e.g.
    ///     <c>NTELauncher</c> for 异环 or <c>P5XLaunch</c> for P5X.
    /// </summary>
    public string LauncherRootDirName { get; init; } = "NTELauncher";

    /// <summary>
    ///     Install-relative directory that holds the extracted game content, removed on uninstall, e.g.
    ///     <c>Client</c> for 异环 or <c>client</c> for P5X.
    /// </summary>
    public string ContentRootDirName { get; init; } = "Client";

    /// <summary>
    ///     Path (relative to the vendor launcher directory, i.e. <see cref="LauncherRootDirName"/>) of the launcher
    ///     log that is tailed during an auto-click launch to detect the "ready to start" marker
    ///     (<see cref="LauncherAutoClickReadyLogMarker"/>), e.g. <c>UserData\Log\NTEGame.log</c>.
    /// </summary>
    public string LauncherLogRelativePath { get; init; } = Path.Combine("UserData", "Log", "NTEGame.log");

    /// <summary>
    ///     Path (relative to the vendor launcher directory, i.e. <see cref="LauncherRootDirName"/>) of the launcher's
    ///     own version record. Its <c>[VERSION]</c> section (<c>Version</c>/<c>Build</c>) tracks the currently
    ///     installed launcher build: the plugin downloads this file as part of the launcher self-update manifest and
    ///     the vendor patcher rewrites it after a self-update, so it always reflects what is installed on disk. It is
    ///     compared against the remote <c>Version.ini</c> to decide whether the launcher's self-update should be
    ///     surfaced as "Update available" (and applied through the plugin) instead of letting the outdated vendor
    ///     launcher block the auto-click path with its own self-update prompt. Both 异环/NTE and P5X use
    ///     <c>Config\Config.ini</c> (NOT a top-level <c>Version.ini</c>).
    /// </summary>
    public string LauncherVersionIniRelativePath { get; init; } = Path.Combine("Config", "Config.ini");

    /// <summary>
    ///     Optional install-relative path to the vendor's proprietary <c>qres</c> resource pack from which the
    ///     home-screen background image is extracted when the launcher CDN publishes no dynamic <c>bgimgs/</c>
    ///     folder, e.g. <c>P5XLaunch\ResData\1264.dat</c> for P5X. Left <see langword="null"/> for games (such as
    ///     异环/NTE) that expose a dynamic background via the launcher self-update tree, so those are unaffected.
    /// </summary>
    public string? LocalBackgroundResPackRelativePath { get; init; }

    /// <summary>
    ///     Optional exact virtual path inside <see cref="LocalBackgroundResPackRelativePath"/> (a Qt <c>qres</c>
    ///     archive) for the background image. When <see langword="null"/>, the <c>qres</c> directory tree is
    ///     enumerated (decompressing zlib entries as needed) and the largest wide-landscape PNG is selected,
    ///     falling back to raw PNG signature scanning if needed.
    /// </summary>
    public string? LocalBackgroundResPackRccPath { get; init; }

    /// <summary>
    ///     Optional install-relative path to a Qt <c>qres</c> pack carrying a decorative game logo / version slogan
    ///     overlay (e.g. <c>NTELauncher\ResData\1289.dat</c> or <c>P5XLaunch\ResData\1264.dat</c>).
    /// </summary>
    public string? LogoOverlayResPackRelativePath { get; init; }

    /// <summary>
    ///     Exact virtual path inside <see cref="LogoOverlayResPackRelativePath"/> (or the remote res pack matched by
    ///     <see cref="RemoteResPackManifestSuffix"/>) of the PNG overlay served through
    ///     <c>GetLogoOverlayEntries</c>, e.g. <c>res/res/1289/main/slogan.png</c>.
    /// </summary>
    public string? LogoOverlayRccPath { get; init; }

    /// <summary>
    ///     Optional locale-aware resolver returning the virtual <c>qres</c> path of the PNG overlay for the active
    ///     host locale (e.g. NTE Global <c>res/res/3000001/image_lang/{lang}/main/slogan.png</c>). When set, takes
    ///     precedence over <see cref="LogoOverlayRccPath"/>.
    /// </summary>
    public Func<string?, string?>? LogoOverlayRccPathResolver { get; init; }

    /// <summary>Resolves the active built-in logo/slogan <c>qres</c> path for <paramref name="locale"/>.</summary>
    public string? ResolveLogoOverlayRccPath(string? locale = null) =>
        LogoOverlayRccPathResolver?.Invoke(locale) ?? LogoOverlayRccPath;

    /// <summary>Returns <see langword="true"/> when this game ships a built-in slogan/logo overlay in its resource pack.</summary>
    public bool HasBuiltInLogoOverlay => LogoOverlayRccPathResolver != null || !string.IsNullOrEmpty(LogoOverlayRccPath);

    /// <summary>Stable storage/cache key for this game/region (<see cref="SettingsProfileKey"/> or <see cref="AppId"/>).</summary>
    public string EffectiveProfileKey => string.IsNullOrWhiteSpace(SettingsProfileKey) ? AppId : SettingsProfileKey.Trim();

    /// <summary>
    ///     Optional path suffix inside the launcher self-update <c>AllFiles.xml</c> manifest that points to the
    ///     vendor's <c>qres</c> resource pack archive (e.g. <c>/ResData/1264.dat</c> or <c>/ResData/1289.dat</c>).
    ///     Used to fetch and cache the pack from the launcher CDN when the game is not installed locally yet (so
    ///     P5X background and NTE/P5X version slogan work even pre-install).
    /// </summary>
    public string? RemoteResPackManifestSuffix { get; init; }

    /// <summary>
    ///     Optional Windows registry locations (<c>SubKey</c>, <c>ValueName</c>) probed under <c>HKLM</c> and
    ///     <c>HKCU</c> by <c>FindExistingInstallPathAsync</c> to auto-locate a pre-existing installation.
    /// </summary>
    public (string SubKey, string ValueName)[] RegistryInstallLocations { get; init; } = [];

    /// <summary>
    ///     Optional display descriptors for on-demand voice/tag packs under <see cref="DeferredContentPathMarkers"/>
    ///     (e.g. <c>("pakchunk101", "中文语音")</c>). Used by the settings page and dynamic installed-voice detection.
    /// </summary>
    public (string Tag, string DisplayName)[] AvailableVoicePacks { get; init; } = [];

    /// <summary>
    ///     When <see langword="true"/>, the game settings page exposes graphics API overrides (Default / DirectX 11 /
    ///     DirectX 12) appended to launch arguments when applicable (e.g. UE5 titles such as 异环/NTE).
    /// </summary>
    public bool SupportsGraphicsApiSetting { get; init; }

    /// <summary>
    ///     Stable profile identifier used to store per-game plugin settings JSON under
    ///     <c>%LOCALAPPDATA%\CollapseLauncher\Plugins\PerfectWorld\</c>. Falls back to <see cref="AppId"/>.
    /// </summary>
    public string SettingsProfileKey { get; init; } = string.Empty;

    /// <summary>Validates that a dynamically discovered branch name is a safe single URL path segment.</summary>
    public static bool IsValidBranchName(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch is "." or "..") return false;
        foreach (char c in branch)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))
                return false;
        return true;
    }

    /// <summary>
    ///     Install-relative path substrings whose matching manifest content is deferred (NOT fetched at install
    ///     time) because it is optional, on-demand content. For 异环/NTE this is <c>["/TagPatchPaks/"]</c>: the
    ///     per-language voice packs (<c>pakchunk101</c> = Chinese, <c>102/103/104</c> = Japanese/English/Korean)
    ///     live there. NTE defers every voice pack and lets the in-game updater fetch the one matching the current
    ///     system language on demand (see <see cref="DeferredContentKeepMarkers"/> for the optional keep exceptions).
    ///     Matching is a case-insensitive substring test against the forward-slash manifest path. Empty (the
    ///     default) downloads the entire manifest, so games without an on-demand channel (e.g. P5X, whose Zeus asset
    ///     system already ships no voice in the pw_sdk manifest) are unaffected.
    /// </summary>
    public string[] DeferredContentPathMarkers { get; init; } = [];

    /// <summary>
    ///     Exceptions to <see cref="DeferredContentPathMarkers"/>: install-relative path substrings that are kept
    ///     (downloaded) even though they also match a defer marker. Use this to force a specific language to always
    ///     be pre-installed while every other language under the same deferred directory stays deferred. Empty (the
    ///     default) keeps nothing extra, so ALL matched content is deferred — which is what 异环/NTE uses, letting the
    ///     game download the voice matching the current system language at initialization rather than pre-installing
    ///     one. A path is deferred only when it matches a marker in <see cref="DeferredContentPathMarkers"/> AND
    ///     matches none here.
    /// </summary>
    public string[] DeferredContentKeepMarkers { get; init; } = [];

    /// <summary>
    ///     When <see langword="true"/>, the plugin writes a finalized native <c>pw_sdk PatcherSDK</c> state
    ///     (<c>{LauncherRootDirName}\UserData\Patcher\PatcherSDK\config.xml</c> + <c>ResList.xml</c>) after a
    ///     successful install or update. This is REQUIRED for titles whose in-game client hands control back to the
    ///     native patcher (e.g. 异环/NTE): because the plugin downloads game files directly it never runs the vendor
    ///     patcher that would normally author these files, so without them the patcher sees local version 0.0, decides
    ///     the whole build is missing and loops on "更新失败" (update failed). The forged state records the base build
    ///     as installed, plus one installed <c>&lt;BaseVerson&gt;</c> section per voice/tag language actually kept on
    ///     disk (see <see cref="DeferredContentKeepMarkers"/>) — none when every voice is deferred, i.e. an empty
    ///     <c>&lt;BaseVerson&gt;</c> — and treats the deferred languages as NOT installed, so the client fetches the
    ///     language it selects for on-demand download in-game. Left <see langword="false"/> (the default) for titles
    ///     that do not need it (e.g. P5X), leaving their flow unchanged.
    /// </summary>
    public bool WritePatcherState { get; init; }

    /// <summary>
    ///     INI section header (including brackets) inside <see cref="LauncherSettingsIniRelativePath"/> under which
    ///     the silent-launch keys live, e.g. <c>[Setting]</c>.
    /// </summary>
    public string LauncherSettingsSectionName { get; init; } = "[Setting]";

    /// <summary>
    ///     Key/value pairs written into the launcher's <see cref="LauncherSettingsSectionName"/> section to make it
    ///     silence itself (auto-login, auto-start the game, quit together with the game and not reappear afterwards).
    ///     Keys the vendor launcher does not recognise are harmlessly ignored.
    /// </summary>
    public (string Key, string Value)[] LauncherSilentSettings { get; init; } =
        [("autoLogin", "1"), ("autoRun", "1"), ("quitWithGame", "1"), ("showAfterGameQuit", "0")];

    // ---------------------------------------------------------------------------------------------------------------
    // Auto-click (DLL-injection) launch path — an alternative to the vendor "/autoplay" flag.
    //
    //   Background: passing "/autoplay" on the launcher command line makes it SKIP its in-process resource check
    //   (GameClientAgent::beginCheckGameResVersion). For 异环/NTE that skip corrupts the per-language voice state, so
    //   with "/autoplay" the plugin has to bundle every voice language up front (~5 GB extra). Pressing the launcher's
    //   own "开始游戏" button instead runs the normal ready-check first (exactly like a human click), so on-demand voice
    //   works and no voice need be shipped up front (the game downloads the system-language voice itself).
    //
    //   When enabled AND the host is elevated, the plugin injects a tiny helper DLL (PwAutoClick.dll) into the Qt
    //   launcher, waits for the launcher to reach its "ready to start" log marker, then invokes the button's slot via
    //   Qt meta-object reflection. If injection cannot activate (not elevated, DLL missing) the plugin falls back to
    //   the "/autoplay" path below, preserving today's behaviour.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    ///     When <see langword="true"/> and the host runs elevated, the plugin drives the launcher's "开始游戏" button
    ///     programmatically (via injected <c>PwAutoClick.dll</c> + Qt meta-object invocation) instead of relying on the
    ///     vendor "/autoplay" flag. This runs the launcher's normal resource/voice reconciliation before starting the
    ///     game. Requires <see cref="SilentLaunch"/> and <see cref="LauncherBootstrapperRelativePath"/> to point at the
    ///     Qt launcher executable. Falls back to <see cref="LaunchArguments"/> when it cannot activate.
    /// </summary>
    public bool LauncherAutoClickEnabled { get; init; }

    /// <summary>
    ///     Command-line arguments used instead of <see cref="LaunchArguments"/> when the auto-click path is active,
    ///     e.g. <c>/launcher /directly</c> (deliberately WITHOUT <c>/autoplay</c> so the launcher runs its resource
    ///     check and then waits at the "ready to start" state for our injected click).
    /// </summary>
    public string LaunchArgumentsAutoClick { get; init; } = string.Empty;

    /// <summary>
    ///     Substring that, when found in the launcher log during an auto-click launch, means the launcher has finished
    ///     its resource check/login and is parked waiting for the "开始游戏" button — the moment it is safe to fire the
    ///     injected click. Shared pw_sdk marker (<c>GameClientAgent::onGameElementUpdateFinished</c> logs it).
    /// </summary>
    public string LauncherAutoClickReadyLogMarker { get; init; } = "all ready, wait for start game";

    /// <summary>
    ///     Name of the QObject the launcher exposes to its QML UI via <c>QQmlContext::setContextProperty</c> and on
    ///     which the play button's slot lives. The play button QML is <c>onClicked: {obj}.gameActionBtnClicked()</c>.
    ///     Note the vendor's spelling (missing an 'n'): <c>BackgroudStageScheduler</c>.
    /// </summary>
    public string LauncherAutoClickContextObjectName { get; init; } = "BackgroudStageScheduler";

    /// <summary>
    ///     Q_INVOKABLE/slot name on <see cref="LauncherAutoClickContextObjectName"/> that the injected DLL calls to
    ///     press the play button, e.g. <c>gameActionBtnClicked</c>.
    /// </summary>
    public string LauncherAutoClickMethodName { get; init; } = "gameActionBtnClicked";

    /// <summary>
    ///     Launcher settings written for the auto-click path (used instead of <see cref="LauncherSilentSettings"/> when
    ///     auto-click is active). Typically identical except <c>autoRun=0</c>, so ONLY the injected click starts the
    ///     game — deterministic single start, no race with the launcher auto-starting itself. Empty falls back to
    ///     <see cref="LauncherSilentSettings"/>.
    /// </summary>
    public (string Key, string Value)[] LauncherAutoClickSilentSettings { get; init; } = [];

    /// <summary>
    ///     Plaintext resource entry point: <c>.../{branch}/Version/{platform}/config.xml?tValue={ms}</c>.
    /// </summary>
    /// <param name="branch">
    ///     The <em>effective</em> resource branch (<c>PerfectWorldGameManager.EffectiveGameResBranch</c>), which is not
    ///     necessarily <see cref="GameResBranch"/>: a major version bump can move the live resources to a new branch.
    /// </param>
    public string BuildConfigXmlUrl(string cdnRoot, string branch)
    {
        long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return $"{cdnRoot.TrimEnd('/')}/{branch}/Version/{Platform}/config.xml?tValue={ms.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    ///     Encrypted manifest bundle: <c>.../{branch}/Version/{platform}/version/{resVersion}/ResList.bin.zip</c>.
    /// </summary>
    public string BuildResListZipUrl(string cdnRoot, string branch, string resVersion)
    {
        return $"{cdnRoot.TrimEnd('/')}/{branch}/Version/{Platform}/version/{resVersion}/ResList.bin.zip";
    }

    /// <summary>
    ///     Encrypted incremental (delta) manifest: <c>.../{branch}/Version/{platform}/version/{resVersion}/lastdiff.bin</c>.
    ///     Unlike <c>ResList</c> this blob is served raw (not zip-wrapped) but shares the same PatcherXML0 envelope.
    /// </summary>
    public string BuildLastDiffUrl(string cdnRoot, string branch, string resVersion)
    {
        return $"{cdnRoot.TrimEnd('/')}/{branch}/Version/{Platform}/version/{resVersion}/lastdiff.bin";
    }

    /// <summary>
    ///     Content-addressed file URL: <c>.../{branch}/Res/{md5[0]}/{md5}.{size}</c>.
    /// </summary>
    public string BuildContentUrl(string cdnRoot, string branch, string md5, long size)
    {
        return $"{cdnRoot.TrimEnd('/')}/{branch}/Res/{md5[..1]}/{md5}.{size.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Launcher self-update version descriptor: <c>.../{branch}/launcher/Version.ini</c>.</summary>
    public string BuildLauncherVersionIniUrl(string cdnRoot)
    {
        return $"{cdnRoot.TrimEnd('/')}/{LauncherBranch}/launcher/Version.ini";
    }

    /// <summary>
    ///     Launcher file manifest for a resolved versioned directory:
    ///     <c>.../{branch}/launcher/{versionDir}/AllFiles.xml</c> (e.g. <c>versionDir = 1.0.6.0718_2</c>).
    /// </summary>
    public string BuildLauncherAllFilesUrl(string cdnRoot, string versionDir)
    {
        return $"{cdnRoot.TrimEnd('/')}/{LauncherBranch}/launcher/{versionDir}/AllFiles.xml";
    }

    /// <summary>
    ///     Per-file (zip-wrapped) launcher content URL:
    ///     <c>.../{branch}/launcher/{versionDir}/{relativePath}.zip</c>. Each launcher file is stored individually
    ///     zip-compressed on the CDN, so the download is the <c>.zip</c> and must be inflated locally.
    /// </summary>
    public string BuildLauncherFileZipUrl(string cdnRoot, string versionDir, string relativePath)
    {
        string p = relativePath.Replace('\\', '/').TrimStart('/');
        return $"{cdnRoot.TrimEnd('/')}/{LauncherBranch}/launcher/{versionDir}/{p}.zip";
    }
}
