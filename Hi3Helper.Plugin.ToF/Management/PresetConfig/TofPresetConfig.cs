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

namespace Hi3Helper.Plugin.ToF.Management.PresetConfig;

[GeneratedComClass]
public partial class TofPresetConfig : PluginPresetConfigBase
{
    private readonly TofRegionDescriptor _region;
    private readonly Func<CancellationToken, Task>? _sharedWarmup;

    public TofPresetConfig() : this(TofRegionConfigs.CN, null)
    {
    }

    internal TofPresetConfig(TofRegionDescriptor region, Func<CancellationToken, Task>? sharedWarmup = null)
    {
        _region       = region;
        _sharedWarmup = sharedWarmup;
    }

    internal static PerfectWorldGameConfig Config => TofRegionConfigs.CN.GameConfig;

    [field: AllowNull] [field: MaybeNull] public override string GameName => field ??= "Tower of Fantasy";
    [field: AllowNull] [field: MaybeNull] public override string GameExecutableName => field ??= TofRegionConfigs.ExecutableRelativePath;

    public override string GameAppDataPath
    {
        get
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                string hottaLogs = Path.Combine(localAppData, "Hotta", "Saved", "Logs");
                if (Directory.Exists(hottaLogs))
                    return hottaLogs;

                string hottaSaved = Path.Combine(localAppData, "Hotta", "Saved");
                if (Directory.Exists(hottaSaved))
                    return hottaSaved;
            }

            string? gamePath = null;
            GameManager?.GetGamePath(out gamePath);
            if (!string.IsNullOrEmpty(gamePath))
            {
                string installLogs = Path.Combine(gamePath, "Client", "WindowsNoEditor", "Hotta", "Saved", "Logs");
                if (Directory.Exists(installLogs))
                    return installLogs;
            }

            return !string.IsNullOrEmpty(localAppData) ? Path.Combine(localAppData, "Hotta", "Saved") : string.Empty;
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
