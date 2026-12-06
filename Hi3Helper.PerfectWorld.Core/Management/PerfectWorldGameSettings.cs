using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.UI.Settings;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     NativeAOT-safe, per-game persistent settings store and declarative <see cref="GameSettingsPage"/> provider
///     shared by all Perfect World <c>pw_sdk</c> titles (NTE, P5X, …).
/// </summary>
public sealed class PerfectWorldGameSettingsStore
{
    public const string KeyDynamicVideoBackground = "media.dynamic_video_background";
    public const string KeyLogoOverlayEnabled     = "media.logo_overlay_enabled";
    public const string KeyLaunchMode             = "launch.mode";
    public const string KeyGraphicsApi            = "launch.graphics_api";
    public const string KeyVoicePrefix            = "voice.";

    public const string LaunchModeAutoClick = "auto_click";
    public const string LaunchModeAutoplay  = "autoplay";
    public const string LaunchModeManual    = "manual";

    public const string GraphicsApiDefault = "default";
    public const string GraphicsApiDx11    = "dx11";
    public const string GraphicsApiDx12    = "dx12";

    private static readonly ConcurrentDictionary<string, PerfectWorldGameSettingsStore> Stores =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly PerfectWorldGameConfig _config;
    private readonly string _settingsFilePath;
    private readonly object _sync = new();

    private PerfectWorldSettingsModel _committed;
    private PerfectWorldSettingsModel? _staged;
    private long _lastWriteUtcTicks;

    private PerfectWorldGameSettingsStore(PerfectWorldGameConfig config)
    {
        _config = config;
        string profileKey = string.IsNullOrWhiteSpace(config.SettingsProfileKey)
            ? config.AppId
            : config.SettingsProfileKey.Trim();
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CollapseLauncher", "Plugins", "PerfectWorld", profileKey);
        _settingsFilePath = Path.Combine(baseDir, "settings.json");
        _committed = LoadFromDiskUnsafe(out _lastWriteUtcTicks);
    }

    /// <summary>Gets the shared settings store for the supplied <paramref name="config"/>.</summary>
    public static PerfectWorldGameSettingsStore GetFor(PerfectWorldGameConfig config)
    {
        string profileKey = string.IsNullOrWhiteSpace(config.SettingsProfileKey)
            ? config.AppId
            : config.SettingsProfileKey.Trim();
        return Stores.GetOrAdd(profileKey, _ => new PerfectWorldGameSettingsStore(config));
    }

    /// <summary>Returns a thread-safe snapshot of the current committed settings (auto-reloading if edited on disk).</summary>
    public PerfectWorldSettingsSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            return _committed.ToSnapshot();
        }
    }

    /// <summary>Builds the declarative Collapse <see cref="GameSettingsPage"/> tailored to this game's capabilities.</summary>
    public GameSettingsPage BuildSettingsPage()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            PerfectWorldSettingsModel view = _staged ?? _committed;

            var sections = new List<GameSettingsSection>(3);

            // Section 1: Background & visual appearance (only entries supported by this game).
            var mediaEntries = new List<GameSettingEntry>(2);
            if (string.IsNullOrEmpty(_config.LocalBackgroundResPackRelativePath))
            {
                mediaEntries.Add(GameSettingEntry.Toggle(
                    KeyDynamicVideoBackground,
                    "动态视频背景",
                    view.DynamicVideoBackground,
                    "开启后优先展示启动器动态视频背景；关闭后默认显示静态背景图（切换后重新进入游戏页面生效）。"));
            }

            if (!string.IsNullOrEmpty(_config.LogoOverlayRccPath))
            {
                mediaEntries.Add(GameSettingEntry.Toggle(
                    KeyLogoOverlayEnabled,
                    "显示版本标语 / Logo 装饰层",
                    view.LogoOverlayEnabled,
                    "在主页背景上叠加官方启动器当前版本的标语 / Logo 透明图（切换后重新进入游戏页面生效）。"));
            }

            if (mediaEntries.Count > 0)
            {
                sections.Add(new GameSettingsSection("外观与背景", mediaEntries)
                {
                    Description = "控制主页背景视频与官方版本标语叠加层的展示方式。"
                });
            }

            // Section 2: Launch behaviour & graphics API.
            var launchEntries = new List<GameSettingEntry>(2)
            {
                GameSettingEntry.Choice(
                    KeyLaunchMode,
                    "启动方式",
                    NormalizeLaunchMode(view.LaunchMode),
                    [
                        new GameSettingChoice(LaunchModeAutoClick, "自动点击「开始游戏」（推荐）"),
                        new GameSettingChoice(LaunchModeAutoplay, "使用 /autoplay 快速直启（跳过启动器内检查）"),
                        new GameSettingChoice(LaunchModeManual, "仅打开官方启动器（手动点击启动）")
                    ],
                    "「自动点击」在管理员权限下模拟点击官方启动器按钮，可保留语音对账与完整检查；权限不足时自动回退至 /autoplay。")
            };

            if (_config.SupportsGraphicsApiSetting)
            {
                launchEntries.Add(GameSettingEntry.Choice(
                    KeyGraphicsApi,
                    "图形 API",
                    NormalizeGraphicsApi(view.GraphicsApi),
                    [
                        new GameSettingChoice(GraphicsApiDefault, "游戏默认"),
                        new GameSettingChoice(GraphicsApiDx11, "DirectX 11 (-dx11)"),
                        new GameSettingChoice(GraphicsApiDx12, "DirectX 12 (-dx12)")
                    ],
                    "选择客户端启动时附加的 DirectX 渲染参数；若填写了自定义启动参数则优先尊重自定义参数。"));
            }

            sections.Add(new GameSettingsSection("启动与运行", launchEntries)
            {
                Description = "自定义官方启动器驱动模式与客户端渲染参数。"
            });

            // Section 3: On-demand voice pack preferences (e.g. NTE CN/JP/EN/KR).
            if (_config.AvailableVoicePacks.Length > 0)
            {
                var voiceEntries = new List<GameSettingEntry>(_config.AvailableVoicePacks.Length);
                var selected = new HashSet<string>(view.KeepVoiceTags, StringComparer.OrdinalIgnoreCase);

                foreach ((string tag, string displayName) in _config.AvailableVoicePacks)
                {
                    voiceEntries.Add(GameSettingEntry.Toggle(
                        KeyVoicePrefix + tag,
                        $"预装 / 强制同步：{displayName}",
                        selected.Contains(tag),
                        $"开启后在安装和更新时强制下载并维护 {tag} 语音包；关闭时全新安装不预装，但磁盘上已有的该语音包在更新时仍会自动保留并同步更新。"));
                }

                sections.Add(new GameSettingsSection("语音包管理", voiceEntries)
                {
                    Description = "控制安装/更新阶段是否主动拉取可选语音包。"
                });
            }

            return new GameSettingsPage(sections)
            {
                Title = "Perfect World 插件设置"
            };
        }
    }

    /// <summary>Updates a single setting value in the staged edit buffer (persisted on <see cref="Apply"/>).</summary>
    public void SetValue(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            _staged ??= _committed.Clone();

            if (key.Equals(KeyDynamicVideoBackground, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag))
                    _staged.DynamicVideoBackground = flag;
                return;
            }

            if (key.Equals(KeyLogoOverlayEnabled, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag))
                    _staged.LogoOverlayEnabled = flag;
                return;
            }

            if (key.Equals(KeyLaunchMode, StringComparison.OrdinalIgnoreCase))
            {
                _staged.LaunchMode = NormalizeLaunchMode(value);
                return;
            }

            if (key.Equals(KeyGraphicsApi, StringComparison.OrdinalIgnoreCase))
            {
                _staged.GraphicsApi = NormalizeGraphicsApi(value);
                return;
            }

            if (key.StartsWith(KeyVoicePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string tag = key[KeyVoicePrefix.Length..].Trim();
                bool isKnown = _config.AvailableVoicePacks.Any(v =>
                    v.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase));
                if (!isKnown || !TryParseBool(value, out bool keep))
                    return;

                var set = new HashSet<string>(_staged.KeepVoiceTags, StringComparer.OrdinalIgnoreCase);
                if (keep) set.Add(tag);
                else set.Remove(tag);
                _staged.KeepVoiceTags = set.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>Atomically persists staged edits to disk and makes them immediately active.</summary>
    public void Apply()
    {
        lock (_sync)
        {
            if (_staged != null)
            {
                _committed = _staged.Clone();
                _staged = null;
            }

            SaveToDiskUnsafe(_committed, out _lastWriteUtcTicks);
        }
    }

    /// <summary>
    ///     Applies the chosen <paramref name="graphicsApi"/> flag (<c>-dx11</c> or <c>-dx12</c>) to an argument
    ///     string, stripping conflicting DirectX flags first.
    /// </summary>
    public static string? ApplyGraphicsApiArguments(string? existingArgs, string graphicsApi)
    {
        string normalized = NormalizeGraphicsApi(graphicsApi);
        if (normalized == GraphicsApiDefault)
            return existingArgs;

        string targetFlag = normalized == GraphicsApiDx11 ? "-dx11" : "-dx12";
        if (string.IsNullOrWhiteSpace(existingArgs))
            return targetFlag;

        string[] parts = existingArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length + 1);
        foreach (string token in parts)
        {
            if (token.Equals("-dx11", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("-dx12", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("-d3d11", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("-d3d12", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            kept.Add(token);
        }

        kept.Add(targetFlag);
        return string.Join(' ', kept);
    }

    private void ReloadIfChangedOnDiskUnsafe()
    {
        try
        {
            if (!File.Exists(_settingsFilePath)) return;
            long ticks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
            if (ticks == _lastWriteUtcTicks) return;

            _committed = LoadFromDiskUnsafe(out _lastWriteUtcTicks);
        }
        catch
        {
            // Keep existing in-memory copy if file is transiently inaccessible.
        }
    }

    private PerfectWorldSettingsModel LoadFromDiskUnsafe(out long lastWriteTicks)
    {
        lastWriteTicks = 0;
        try
        {
            if (!File.Exists(_settingsFilePath))
                return new PerfectWorldSettingsModel();

            lastWriteTicks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
            string json = File.ReadAllText(_settingsFilePath);
            PerfectWorldSettingsModel? parsed = JsonSerializer.Deserialize(
                json, PerfectWorldSettingsJsonContext.Default.PerfectWorldSettingsModel);
            if (parsed == null)
                return new PerfectWorldSettingsModel();

            parsed.LaunchMode = NormalizeLaunchMode(parsed.LaunchMode);
            parsed.GraphicsApi = NormalizeGraphicsApi(parsed.GraphicsApi);
            parsed.KeepVoiceTags ??= [];
            return parsed;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[PerfectWorldSettings] Failed to read settings '{Path}', using defaults: {Msg}",
                _settingsFilePath, ex.Message);
            return new PerfectWorldSettingsModel();
        }
    }

    private void SaveToDiskUnsafe(PerfectWorldSettingsModel model, out long lastWriteTicks)
    {
        lastWriteTicks = _lastWriteUtcTicks;
        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = _settingsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(
            model, PerfectWorldSettingsJsonContext.Default.PerfectWorldSettingsModel);

        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsFilePath, overwrite: true);
        lastWriteTicks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
    }

    private static string NormalizeLaunchMode(string? value)
    {
        if (string.Equals(value, LaunchModeAutoplay, StringComparison.OrdinalIgnoreCase))
            return LaunchModeAutoplay;
        if (string.Equals(value, LaunchModeManual, StringComparison.OrdinalIgnoreCase))
            return LaunchModeManual;
        return LaunchModeAutoClick;
    }

    private static string NormalizeGraphicsApi(string? value)
    {
        if (string.Equals(value, GraphicsApiDx11, StringComparison.OrdinalIgnoreCase))
            return GraphicsApiDx11;
        if (string.Equals(value, GraphicsApiDx12, StringComparison.OrdinalIgnoreCase))
            return GraphicsApiDx12;
        return GraphicsApiDefault;
    }

    private static bool TryParseBool(string? value, out bool result)
    {
        if (bool.TryParse(value, out result)) return true;
        if (value == "1") { result = true; return true; }
        if (value == "0") { result = false; return true; }
        result = false;
        return false;
    }
}

/// <summary>Immutable snapshot of persisted per-game Perfect World plugin settings.</summary>
public sealed record PerfectWorldSettingsSnapshot(
    bool DynamicVideoBackground,
    bool LogoOverlayEnabled,
    string LaunchMode,
    string GraphicsApi,
    IReadOnlyList<string> KeepVoiceTags);

internal sealed class PerfectWorldSettingsModel
{
    public bool DynamicVideoBackground { get; set; } = true;
    public bool LogoOverlayEnabled { get; set; } = true;
    public string LaunchMode { get; set; } = PerfectWorldGameSettingsStore.LaunchModeAutoClick;
    public string GraphicsApi { get; set; } = PerfectWorldGameSettingsStore.GraphicsApiDefault;
    public List<string> KeepVoiceTags { get; set; } = [];

    public PerfectWorldSettingsModel Clone() => new()
    {
        DynamicVideoBackground = DynamicVideoBackground,
        LogoOverlayEnabled     = LogoOverlayEnabled,
        LaunchMode             = LaunchMode,
        GraphicsApi            = GraphicsApi,
        KeepVoiceTags          = [.. KeepVoiceTags]
    };

    public PerfectWorldSettingsSnapshot ToSnapshot() => new(
        DynamicVideoBackground,
        LogoOverlayEnabled,
        LaunchMode,
        GraphicsApi,
        KeepVoiceTags.ToArray());
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PerfectWorldSettingsModel))]
internal sealed partial class PerfectWorldSettingsJsonContext : JsonSerializerContext;
