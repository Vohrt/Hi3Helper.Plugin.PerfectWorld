using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.UI.Settings;
using Hi3Helper.PerfectWorld.Core;
using Hi3Helper.PerfectWorld.Core.Management;
using Hi3Helper.Plugin.NTE.Management.PresetConfig;

namespace Hi3Helper.Plugin.NTE;

public partial class Exports
{
    protected override GameSettingsPage? GetGameSettingsPageCore(IPluginPresetConfig presetConfig)
        => PerfectWorldGameSettingsStore.GetFor(ResolveGameConfig(presetConfig)).BuildSettingsPage();

    protected override void SetGameSettingValueCore(IPluginPresetConfig presetConfig, string key, string value)
        => PerfectWorldGameSettingsStore.GetFor(ResolveGameConfig(presetConfig)).SetValue(key, value);

    protected override void ApplyGameSettingsCore(IPluginPresetConfig presetConfig)
        => PerfectWorldGameSettingsStore.GetFor(ResolveGameConfig(presetConfig)).Apply();

    private static PerfectWorldGameConfig ResolveGameConfig(IPluginPresetConfig presetConfig)
    {
        presetConfig.comGet_GameManager(out IGameManager? manager);
        return manager is PerfectWorldGameManager pwManager ? pwManager.Config : NteCnPresetConfig.Config;
    }
}
