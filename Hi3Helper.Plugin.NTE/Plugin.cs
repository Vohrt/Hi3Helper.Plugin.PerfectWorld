using System;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.Update;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.Plugin.NTE.Management.PresetConfig;
using Hi3Helper.Plugin.NTE.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.Plugin.NTE;

[GeneratedComClass]
public partial class NtePlugin : PluginBase
{
    private static readonly object WarmupLock = new();
    private static Task? _sharedWarmupTask;

    private static readonly NteCnPresetConfig[] NtePresets =
    [
        new NteCnPresetConfig(NteRegionConfigs.CN, WarmupAllPresetsOnceAsync),
        new NteCnPresetConfig(NteRegionConfigs.Bilibili, WarmupAllPresetsOnceAsync),
        new NteCnPresetConfig(NteRegionConfigs.Global, WarmupAllPresetsOnceAsync),
        new NteCnPresetConfig(NteRegionConfigs.Taiwan, WarmupAllPresetsOnceAsync)
    ];

    private static DateTime _pluginCreationDate = new(2026, 07, 25, 18, 00, 0, DateTimeKind.Utc);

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
            var tasks = new Task[NtePresets.Length];
            for (int i = 0; i < NtePresets.Length; i++)
            {
                tasks[i] = NtePresets[i].WarmupSelfAsync(cts.Token);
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
        result = PerfectWorldLocalization.Get("Nte.PluginName");
    }

    public override void GetPluginDescription(out string result)
    {
        result = PerfectWorldLocalization.Get("Nte.PluginDesc");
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
        count = NtePresets.Length;
    }

    public override void GetPresetConfig(int index, out IPluginPresetConfig presetConfig)
    {
        SharedStatic.InstanceLogger.LogInformation("[NTE] Getting preset config index {Index}...", index);
        if (index < 0 || index >= NtePresets.Length)
        {
            presetConfig = null!;
            return;
        }

        presetConfig = NtePresets[index];
    }

    public override void GetPluginSelfUpdater(out IPluginSelfUpdate selfUpdate)
    {
        selfUpdate = new SelfUpdate();
    }

    public override void GetPluginAppIconUrl(out string result)
    {
        result = Convert.ToBase64String(NteImageData.NteAppIconData);
    }

    public override void GetNotificationPosterUrl(out string result)
    {
        result = Convert.ToBase64String(NteImageData.NtePosterData);
    }
}
