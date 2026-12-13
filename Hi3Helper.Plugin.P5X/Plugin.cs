using System;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.Update;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.Plugin.P5X.Management.PresetConfig;
using Hi3Helper.Plugin.P5X.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.Plugin.P5X;

[GeneratedComClass]
public partial class P5xPlugin : PluginBase
{
    private static readonly object WarmupLock = new();
    private static Task? _sharedWarmupTask;

    private static readonly P5xCnPresetConfig[] P5xPresets =
    [
        new P5xCnPresetConfig(P5xRegionConfigs.CN, WarmupAllPresetsOnceAsync),
        new P5xCnPresetConfig(P5xRegionConfigs.Taiwan, WarmupAllPresetsOnceAsync),
        new P5xCnPresetConfig(P5xRegionConfigs.Korea, WarmupAllPresetsOnceAsync),
        new P5xCnPresetConfig(P5xRegionConfigs.Sea, WarmupAllPresetsOnceAsync)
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
            var tasks = new Task[P5xPresets.Length];
            for (int i = 0; i < P5xPresets.Length; i++)
            {
                tasks[i] = P5xPresets[i].WarmupSelfAsync(cts.Token);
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
        result = PerfectWorldLocalization.Get("P5x.PluginName");
    }

    public override void GetPluginDescription(out string result)
    {
        result = PerfectWorldLocalization.Get("P5x.PluginDesc");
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
        count = P5xPresets.Length;
    }

    public override void GetPresetConfig(int index, out IPluginPresetConfig presetConfig)
    {
        SharedStatic.InstanceLogger.LogInformation("[P5X] Getting preset config index {Index}...", index);
        if (index < 0 || index >= P5xPresets.Length)
        {
            presetConfig = null!;
            return;
        }

        presetConfig = P5xPresets[index];
    }

    public override void GetPluginSelfUpdater(out IPluginSelfUpdate selfUpdate)
    {
        selfUpdate = new SelfUpdate();
    }

    public override void GetPluginAppIconUrl(out string result)
    {
        result = Convert.ToBase64String(P5xImageData.P5xAppIconData);
    }

    public override void GetNotificationPosterUrl(out string result)
    {
        result = Convert.ToBase64String(P5xImageData.P5xPosterData);
    }
}
