using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.UI.Settings;
using Hi3Helper.PerfectWorld.Core.Localization;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     NativeAOT-safe, localized, per-game/per-region persistent settings store and declarative
///     <see cref="GameSettingsPage"/> provider shared by all Perfect World <c>pw_sdk</c> titles.
/// </summary>
public sealed class PerfectWorldGameSettingsStore
{
    public const string KeyDynamicVideoBackground = "media.dynamic_video_background";
    public const string KeyLogoOverlayEnabled     = "media.logo_overlay_enabled";
    public const string KeyOverlayCanvasWidth     = "media.overlay_canvas_width";
    public const string KeyOverlayCanvasHeight    = "media.overlay_canvas_height";

    public const string KeySloganPrefix           = "media.slogan.";
    public const string KeyLogoPrefix             = "media.logo.";

    public const string KeyLaunchMode             = "launch.mode";
    public const string KeyHideOfficialLauncher   = "launch.hide_official_launcher";
    public const string KeyGraphicsApi            = "launch.graphics_api";
    public const string KeyVoicePrefix            = "voice.";

    public const string BuiltInSourceToken        = "builtin";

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
        string profileKey = config.EffectiveProfileKey;
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CollapseLauncher", "Plugins", "PerfectWorld", profileKey);
        _settingsFilePath = Path.Combine(baseDir, "settings.json");
        _committed = LoadFromDiskUnsafe(out _lastWriteUtcTicks);
    }

    public static PerfectWorldGameSettingsStore GetFor(PerfectWorldGameConfig config)
        => Stores.GetOrAdd(config.EffectiveProfileKey, _ => new PerfectWorldGameSettingsStore(config));

    public PerfectWorldSettingsSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            return _committed.ToSnapshot();
        }
    }

    /// <summary>Builds the localized Collapse <see cref="GameSettingsPage"/> tailored to this game/region.</summary>
    public GameSettingsPage BuildSettingsPage()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            PerfectWorldSettingsModel view = _staged ?? _committed;
            string L(string key) => PerfectWorldLocalization.Get(key);

            var sections = new List<GameSettingsSection>(5);

            // Section 1: Launch behaviour & graphics API (primary controls first).
            var launchEntries = new List<GameSettingEntry>(3)
            {
                GameSettingEntry.Choice(
                    KeyLaunchMode,
                    L("Settings.LaunchModeTitle"),
                    NormalizeLaunchMode(view.LaunchMode),
                    [
                        new GameSettingChoice(LaunchModeAutoClick, L("Settings.LaunchModeAutoClick")),
                        new GameSettingChoice(LaunchModeAutoplay, L("Settings.LaunchModeAutoplay")),
                        new GameSettingChoice(LaunchModeManual, L("Settings.LaunchModeManual"))
                    ],
                    L("Settings.LaunchModeDesc")),
                GameSettingEntry.Toggle(
                    KeyHideOfficialLauncher,
                    L("Settings.HideLauncherTitle"),
                    view.HideOfficialLauncher,
                    L("Settings.HideLauncherDesc"))
            };

            if (_config.SupportsGraphicsApiSetting)
            {
                launchEntries.Add(GameSettingEntry.Choice(
                    KeyGraphicsApi,
                    L("Settings.GraphicsApiTitle"),
                    NormalizeGraphicsApi(view.GraphicsApi),
                    [
                        new GameSettingChoice(GraphicsApiDefault, L("Settings.GraphicsApiDefault")),
                        new GameSettingChoice(GraphicsApiDx11, "DirectX 11 (-dx11)"),
                        new GameSettingChoice(GraphicsApiDx12, "DirectX 12 (-dx12)")
                    ],
                    L("Settings.GraphicsApiDesc")));
            }

            sections.Add(new GameSettingsSection(L("Settings.LaunchSection"), launchEntries)
            {
                Description = L("Settings.LaunchDesc")
            });

            // Section 2: Appearance & Background master controls.
            var mediaEntries = new List<GameSettingEntry>(4);
            if (string.IsNullOrEmpty(_config.LocalBackgroundResPackRelativePath))
            {
                mediaEntries.Add(GameSettingEntry.Toggle(
                    KeyDynamicVideoBackground,
                    L("Settings.DynamicVideoTitle"),
                    view.DynamicVideoBackground,
                    L("Settings.DynamicVideoDesc")));
            }

            mediaEntries.Add(GameSettingEntry.Toggle(
                KeyLogoOverlayEnabled,
                L("Settings.OverlayEnabledTitle"),
                view.LogoOverlayEnabled,
                L("Settings.OverlayEnabledDesc")));
            mediaEntries.Add(GameSettingEntry.Number(
                KeyOverlayCanvasWidth,
                L("Settings.CanvasWidthTitle"),
                view.OverlayCanvasWidth, 64, 4096, 1));
            mediaEntries.Add(GameSettingEntry.Number(
                KeyOverlayCanvasHeight,
                L("Settings.CanvasHeightTitle"),
                view.OverlayCanvasHeight, 64, 4096, 1));

            sections.Add(new GameSettingsSection(L("Settings.AppearanceSection"), mediaEntries)
            {
                Description = L("Settings.AppearanceDesc")
            });

            // Section 3: Version Slogan overlay layer (for titles shipping a built-in slogan in qres, e.g. NTE).
            if (_config.HasBuiltInLogoOverlay)
            {
                sections.Add(BuildOverlayLayerSection(
                    L("Settings.SloganSection"),
                    L("Settings.SloganSectionDesc"),
                    KeySloganPrefix,
                    view.Slogan));
            }

            // Section 4: Optional custom Logo overlay layer (available for both NTE and P5X).
            sections.Add(BuildOverlayLayerSection(
                L("Settings.LogoSection"),
                L("Settings.LogoSectionDesc"),
                KeyLogoPrefix,
                view.Logo));

            // Section 5: On-demand voice pack preferences (e.g. NTE CN/JP/EN/KR).
            if (_config.AvailableVoicePacks.Length > 0)
            {
                var voiceEntries = new List<GameSettingEntry>(_config.AvailableVoicePacks.Length);
                var selected = new HashSet<string>(view.KeepVoiceTags, StringComparer.OrdinalIgnoreCase);

                foreach ((string tag, string fallbackName) in _config.AvailableVoicePacks)
                {
                    string displayName = PerfectWorldLocalization.GetVoiceDisplayName(tag, fallbackName);
                    voiceEntries.Add(GameSettingEntry.Toggle(
                        KeyVoicePrefix + tag,
                        PerfectWorldLocalization.Format("Settings.VoiceEntryTitleFmt", displayName),
                        selected.Contains(tag),
                        PerfectWorldLocalization.Format("Settings.VoiceEntryDescFmt", tag)));
                }

                sections.Add(new GameSettingsSection(L("Settings.VoiceSection"), voiceEntries)
                {
                    Description = L("Settings.VoiceDesc")
                });
            }

            return new GameSettingsPage(sections)
            {
                Title = L("Settings.PageTitle")
            };
        }
    }

    private static GameSettingsSection BuildOverlayLayerSection(string title, string description,
        string keyPrefix, PerfectWorldOverlayLayerModel layer)
    {
        string L(string key) => PerfectWorldLocalization.Get(key);
        return new GameSettingsSection(title,
        [
            GameSettingEntry.Toggle(keyPrefix + "enabled", L("Settings.ElementEnabled"), layer.Enabled),
            GameSettingEntry.Text(keyPrefix + "source", L("Settings.ElementSource"), layer.Source,
                L("Settings.ElementSourceDesc"), placeholder: BuiltInSourceToken),
            GameSettingEntry.Number(keyPrefix + "x", L("Settings.ElementX"), layer.X, -4096, 4096, 1),
            GameSettingEntry.Number(keyPrefix + "y", L("Settings.ElementY"), layer.Y, -4096, 4096, 1),
            GameSettingEntry.Number(keyPrefix + "width", L("Settings.ElementWidth"), layer.Width, 1, 4096, 1),
            GameSettingEntry.Number(keyPrefix + "height", L("Settings.ElementHeight"), layer.Height, 1, 4096, 1),
            GameSettingEntry.Slider(keyPrefix + "opacity", L("Settings.ElementOpacity"), layer.Opacity, 0, 1, 0.05)
        ])
        {
            Description = description
        };
    }

    public void SetValue(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            _staged ??= _committed.Clone();

            if (key.Equals(KeyDynamicVideoBackground, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag)) _staged.DynamicVideoBackground = flag;
                return;
            }

            if (key.Equals(KeyLogoOverlayEnabled, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag)) _staged.LogoOverlayEnabled = flag;
                return;
            }

            if (key.Equals(KeyOverlayCanvasWidth, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDouble(value, out double v))
                    _staged.OverlayCanvasWidth = Math.Clamp((int)Math.Round(v), 64, 4096);
                return;
            }

            if (key.Equals(KeyOverlayCanvasHeight, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDouble(value, out double v))
                    _staged.OverlayCanvasHeight = Math.Clamp((int)Math.Round(v), 64, 4096);
                return;
            }

            if (key.StartsWith(KeySloganPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ApplyOverlayLayerValue(_staged.Slogan, key[KeySloganPrefix.Length..], value);
                return;
            }

            if (key.StartsWith(KeyLogoPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ApplyOverlayLayerValue(_staged.Logo, key[KeyLogoPrefix.Length..], value);
                return;
            }

            if (key.Equals(KeyLaunchMode, StringComparison.OrdinalIgnoreCase))
            {
                _staged.LaunchMode = NormalizeLaunchMode(value);
                return;
            }

            if (key.Equals(KeyHideOfficialLauncher, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag)) _staged.HideOfficialLauncher = flag;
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

    private static void ApplyOverlayLayerValue(PerfectWorldOverlayLayerModel layer, string field, string value)
    {
        if (field.Equals("enabled", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseBool(value, out bool flag)) layer.Enabled = flag;
        }
        else if (field.Equals("source", StringComparison.OrdinalIgnoreCase))
        {
            layer.Source = (value ?? string.Empty).Trim();
        }
        else if (field.Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDouble(value, out double v)) layer.X = Math.Clamp(v, -4096, 4096);
        }
        else if (field.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDouble(value, out double v)) layer.Y = Math.Clamp(v, -4096, 4096);
        }
        else if (field.Equals("width", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDouble(value, out double v)) layer.Width = Math.Clamp(v, 1, 4096);
        }
        else if (field.Equals("height", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDouble(value, out double v)) layer.Height = Math.Clamp(v, 1, 4096);
        }
        else if (field.Equals("opacity", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDouble(value, out double v)) layer.Opacity = Math.Clamp(v, 0, 1);
        }
    }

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
                return PerfectWorldSettingsModel.CreateDefault();

            lastWriteTicks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
            string json = File.ReadAllText(_settingsFilePath);
            PerfectWorldSettingsModel? parsed = JsonSerializer.Deserialize(
                json, PerfectWorldSettingsJsonContext.Default.PerfectWorldSettingsModel);
            if (parsed == null)
                return PerfectWorldSettingsModel.CreateDefault();

            parsed.Normalize();
            return parsed;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[PerfectWorldSettings] Failed to read settings '{Path}', using defaults: {Msg}",
                _settingsFilePath, ex.Message);
            return PerfectWorldSettingsModel.CreateDefault();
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

    internal static string NormalizeLaunchMode(string? value)
    {
        if (string.Equals(value, LaunchModeAutoplay, StringComparison.OrdinalIgnoreCase))
            return LaunchModeAutoplay;
        if (string.Equals(value, LaunchModeManual, StringComparison.OrdinalIgnoreCase))
            return LaunchModeManual;
        return LaunchModeAutoClick;
    }

    internal static string NormalizeGraphicsApi(string? value)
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

    private static bool TryParseDouble(string? value, out double result)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
            double.IsFinite(result))
            return true;
        result = 0;
        return false;
    }
}

/// <summary>Immutable snapshot of one overlay layer's layout and source settings.</summary>
public sealed record PerfectWorldOverlayLayerSnapshot(
    bool Enabled,
    string Source,
    double X,
    double Y,
    double Width,
    double Height,
    double Opacity);

/// <summary>Immutable snapshot of persisted per-game Perfect World plugin settings.</summary>
public sealed record PerfectWorldSettingsSnapshot(
    bool DynamicVideoBackground,
    bool LogoOverlayEnabled,
    int OverlayCanvasWidth,
    int OverlayCanvasHeight,
    PerfectWorldOverlayLayerSnapshot Slogan,
    PerfectWorldOverlayLayerSnapshot Logo,
    string LaunchMode,
    bool HideOfficialLauncher,
    string GraphicsApi,
    IReadOnlyList<string> KeepVoiceTags);

internal sealed class PerfectWorldOverlayLayerModel
{
    public bool Enabled { get; set; }
    public string Source { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 120;
    public double Opacity { get; set; } = 1.0;

    public PerfectWorldOverlayLayerModel Clone() => new()
    {
        Enabled = Enabled,
        Source  = Source,
        X       = X,
        Y       = Y,
        Width   = Width,
        Height  = Height,
        Opacity = Opacity
    };

    public void Normalize()
    {
        Source ??= string.Empty;
        X       = double.IsFinite(X) ? Math.Clamp(X, -4096, 4096) : 0;
        Y       = double.IsFinite(Y) ? Math.Clamp(Y, -4096, 4096) : 0;
        Width   = double.IsFinite(Width) ? Math.Clamp(Width, 1, 4096) : 400;
        Height  = double.IsFinite(Height) ? Math.Clamp(Height, 1, 4096) : 120;
        Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0, 1) : 1.0;
    }

    public PerfectWorldOverlayLayerSnapshot ToSnapshot() =>
        new(Enabled, Source, X, Y, Width, Height, Opacity);
}

internal sealed class PerfectWorldSettingsModel
{
    public bool DynamicVideoBackground { get; set; } = true;
    public bool LogoOverlayEnabled { get; set; } = true;
    public int OverlayCanvasWidth { get; set; } = 1920;
    public int OverlayCanvasHeight { get; set; } = 1080;
    public PerfectWorldOverlayLayerModel Slogan { get; set; } = CreateDefaultSlogan();
    public PerfectWorldOverlayLayerModel Logo { get; set; } = CreateDefaultLogo();
    public string LaunchMode { get; set; } = PerfectWorldGameSettingsStore.LaunchModeAutoClick;
    public bool HideOfficialLauncher { get; set; } = true;
    public string GraphicsApi { get; set; } = PerfectWorldGameSettingsStore.GraphicsApiDefault;
    public List<string> KeepVoiceTags { get; set; } = [];

    public static PerfectWorldOverlayLayerModel CreateDefaultSlogan() => new()
    {
        Enabled = true,
        Source  = PerfectWorldGameSettingsStore.BuiltInSourceToken,
        X       = 160,
        Y       = 385,
        Width   = 438,
        Height  = 126,
        Opacity = 1.0
    };

    public static PerfectWorldOverlayLayerModel CreateDefaultLogo() => new()
    {
        Enabled = false,
        Source  = string.Empty,
        X       = 160,
        Y       = 100,
        Width   = 240,
        Height  = 100,
        Opacity = 1.0
    };

    public static PerfectWorldSettingsModel CreateDefault() => new();

    public void Normalize()
    {
        OverlayCanvasWidth  = Math.Clamp(OverlayCanvasWidth <= 0 ? 1920 : OverlayCanvasWidth, 64, 4096);
        OverlayCanvasHeight = Math.Clamp(OverlayCanvasHeight <= 0 ? 1080 : OverlayCanvasHeight, 64, 4096);
        Slogan ??= CreateDefaultSlogan();
        Logo   ??= CreateDefaultLogo();
        Slogan.Normalize();
        Logo.Normalize();
        LaunchMode = PerfectWorldGameSettingsStore.NormalizeLaunchMode(LaunchMode);
        GraphicsApi = PerfectWorldGameSettingsStore.NormalizeGraphicsApi(GraphicsApi);
        KeepVoiceTags ??= [];
    }

    public PerfectWorldSettingsModel Clone() => new()
    {
        DynamicVideoBackground = DynamicVideoBackground,
        LogoOverlayEnabled     = LogoOverlayEnabled,
        OverlayCanvasWidth     = OverlayCanvasWidth,
        OverlayCanvasHeight    = OverlayCanvasHeight,
        Slogan                 = Slogan.Clone(),
        Logo                   = Logo.Clone(),
        LaunchMode             = LaunchMode,
        HideOfficialLauncher   = HideOfficialLauncher,
        GraphicsApi            = GraphicsApi,
        KeepVoiceTags          = [.. KeepVoiceTags]
    };

    public PerfectWorldSettingsSnapshot ToSnapshot() => new(
        DynamicVideoBackground,
        LogoOverlayEnabled,
        OverlayCanvasWidth,
        OverlayCanvasHeight,
        Slogan.ToSnapshot(),
        Logo.ToSnapshot(),
        LaunchMode,
        HideOfficialLauncher,
        GraphicsApi,
        KeepVoiceTags.ToArray());
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PerfectWorldSettingsModel))]
internal sealed partial class PerfectWorldSettingsJsonContext : JsonSerializerContext;
