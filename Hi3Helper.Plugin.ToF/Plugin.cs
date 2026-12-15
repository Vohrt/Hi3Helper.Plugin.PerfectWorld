using System;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.Update;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.Plugin.ToF.Management.PresetConfig;
using Hi3Helper.Plugin.ToF.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.Plugin.ToF;

[GeneratedComClass]
public partial class TofPlugin : PluginBase
{
    private static readonly object WarmupLock = new();
    private static Task? _sharedWarmupTask;

    private static readonly TofPresetConfig[] TofPresets =
    [
        new TofPresetConfig(TofRegionConfigs.CN, WarmupAllPresetsOnceAsync),
        new TofPresetConfig(TofRegionConfigs.Global, WarmupAllPresetsOnceAsync),
        new TofPresetConfig(TofRegionConfigs.Taiwan, WarmupAllPresetsOnceAsync)
    ];

    private static DateTime _pluginCreationDate = new(2026, 02, 01, 00, 00, 0, DateTimeKind.Utc);

    private static Task WarmupAllPresetsOnceAsync(CancellationToken token)
    {
        Task shared;
        lock (WarmupLock)
        {
            shared = _sharedWarmupTask ??= RunAllWarmupsAsync();
        }

        return shared.WaitAsync(token);

        static async Task RunAllWarmupsAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4.5));
            var tasks = new Task[TofPresets.Length];
            for (int i = 0; i < TofPresets.Length; i++)
            {
                tasks[i] = TofPresets[i].WarmupSelfAsync(cts.Token);
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    public override void GetPluginName(out string result)
    {
        result = PerfectWorldLocalization.Get("Tof.PluginName");
    }

    public override void GetPluginDescription(out string result)
    {
        result = PerfectWorldLocalization.Get("Tof.PluginDesc");
    }

    public override void GetPluginAuthor(out string result)
    {
        result = "Voheart";
    }

    public override unsafe void GetPluginCreationDate(out DateTime* result)
    {
        result = _pluginCreationDate.AsPointer();
    }

    public override void GetPresetConfigCount(out int count)
    {
        count = TofPresets.Length;
    }

    public override void GetPresetConfig(int index, out IPluginPresetConfig presetConfig)
    {
        SharedStatic.InstanceLogger.LogInformation("[ToF] Getting preset config index {Index}...", index);
        if (index < 0 || index >= TofPresets.Length)
        {
            presetConfig = null!;
            return;
        }

        presetConfig = TofPresets[index];
    }

    public override void GetPluginSelfUpdater(out IPluginSelfUpdate selfUpdate)
    {
        selfUpdate = new SelfUpdate();
    }

    public override void GetPluginAppIconUrl(out string result)
    {
        result = Convert.ToBase64String(TofImageData.TofAppIconData);
    }

    public override void GetNotificationPosterUrl(out string result)
    {
        result = Convert.ToBase64String(TofImageData.TofPosterData);
    }
}
