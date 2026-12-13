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
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.PerfectWorld.Core.Management;
using Hi3Helper.PerfectWorld.Core.Management.Api;

namespace Hi3Helper.Plugin.P5X.Management.PresetConfig;

[GeneratedComClass]
public partial class P5xCnPresetConfig : PluginPresetConfigBase
{
    private readonly P5xRegionDescriptor _region;
    private readonly Func<CancellationToken, Task>? _sharedWarmup;

    public P5xCnPresetConfig() : this(P5xRegionConfigs.CN, null)
    {
    }

    internal P5xCnPresetConfig(P5xRegionDescriptor region, Func<CancellationToken, Task>? sharedWarmup = null)
    {
        _region       = region;
        _sharedWarmup = sharedWarmup;
    }

    internal static PerfectWorldGameConfig Config => P5xRegionConfigs.CN.GameConfig;

    [field: AllowNull] [field: MaybeNull] public override string GameName => field ??= "Persona 5: The Phantom X";
    [field: AllowNull] [field: MaybeNull] public override string GameExecutableName => field ??= P5xRegionConfigs.ExecutableRelativePath;

    public override string GameAppDataPath
    {
        get
        {
            // Unity persistent data / logs live under %USERPROFILE%\AppData\LocalLow\perfect\<product>.
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(userProfile))
                return string.Empty;
            return Path.Combine(userProfile, "AppData", "LocalLow", "perfect", _region.AppDataProductFolderName);
        }
    }

    [field: AllowNull] [field: MaybeNull] public override string GameLogFileName => field ??= null!;

    [field: AllowNull] [field: MaybeNull] public override string GameVendorName => field ??= _region.GameVendorName;
    [field: AllowNull] [field: MaybeNull] public override string GameRegistryKeyName => field ??= _region.GameRegistryKeyName;
    [field: AllowNull] [field: MaybeNull] public override string ProfileName => field ??= _region.ProfileName;

    public override string ZoneDescription => PerfectWorldLocalization.Get(_region.ZoneDescriptionKey);

    [field: AllowNull] [field: MaybeNull] public override string ZoneName => field ??= _region.ZoneName;
    public override string ZoneFullName => PerfectWorldLocalization.Get(_region.ZoneFullNameKey);
    [field: AllowNull] [field: MaybeNull] public override string ZoneLogoUrl => field ??= "";
    [field: AllowNull] [field: MaybeNull] public override string ZonePosterUrl => field ??= "";

    [field: AllowNull]
    [field: MaybeNull]
    public override string ZoneHomePageUrl => field ??= _region.ZoneHomePageUrl;

    public override GameReleaseChannel ReleaseChannel => GameReleaseChannel.Public;

    [field: AllowNull] [field: MaybeNull] public override string GameMainLanguage => field ??= _region.GameMainLanguage;

    [field: AllowNull]
    [field: MaybeNull]
    public override string LauncherGameDirectoryName => field ??= _region.LauncherGameDirectoryName;

    [field: AllowNull] [field: MaybeNull] public override List<string> SupportedLanguages => field ??= new List<string>(_region.SupportedLanguages);

    public override ILauncherApiMedia? LauncherApiMedia
    {
        // Share the game manager so the media provider can locate the install directory and extract P5X's
        // home background from the local vendor resource pack (no dynamic bgimgs on the launcher CDN).
        get => field ??= new PerfectWorldLauncherApiMedia(_region.GameConfig, gameManager: GameManager);
        set;
    }

    public override ILauncherApiNews? LauncherApiNews
    {
        get => field ??= new PerfectWorldLauncherApiNews(_region.NewsConfig);
        set;
    }

    public override IGameManager? GameManager
    {
        get => field ??= new PerfectWorldGameManager(_region.GameConfig);
        set;
    }

    public override IGameInstaller? GameInstaller
    {
        get => field ??= new PerfectWorldGameInstaller(GameManager!);
        set;
    }

    internal async Task WarmupSelfAsync(CancellationToken token)
    {
        if (GameManager is not PerfectWorldGameManager manager)
        {
            return;
        }

        try
        {
            await manager.EnsureInitializedAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Caller timeout or shutdown cancellation — best-effort warmup.
        }
        catch (Exception)
        {
            // Best effort only; the state is re-resolved on game selection.
        }
    }

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        // Collapse awaits InitAsync sequentially across all presets at plugin load. When registered in P5xPlugin,
        // _sharedWarmup fires all regional managers in parallel under a single shared 4.5s budget so an unreachable
        // overseas CDN never multiplies startup latency across regions.
        if (_sharedWarmup != null)
        {
            try
            {
                await _sharedWarmup(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Best effort only.
            }

            return 0;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        await WarmupSelfAsync(cts.Token).ConfigureAwait(false);
        return 0;
    }
}
