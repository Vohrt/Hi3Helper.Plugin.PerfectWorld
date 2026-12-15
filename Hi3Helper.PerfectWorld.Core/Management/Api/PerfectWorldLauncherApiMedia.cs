using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Management.Api;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management.Api;

/// <summary>
///     Background (image + video) and configurable composite PNG overlay provider for Perfect World <c>pw_sdk</c>
///     launchers. Supports streaming MD5-verified asset downloads, profile-isolated media caches (so regions sharing
///     an AppId such as CN &amp; Bilibili never collide), Qt <c>qres</c> extraction (local + pre-install CDN
///     fallback), and pure-C# canvas compositing for slogan/logo overlays with user-configurable layout &amp; opacity.
/// </summary>
[GeneratedComClass]
public partial class PerfectWorldLauncherApiMedia : LauncherApiMediaBase
{
    private readonly PerfectWorldGameConfig _config;
    private readonly bool                   _enableVideo;
    private readonly IGameManager?          _gameManager;

    private string? _backgroundImagePath;
    private string? _backgroundVideoPath;
    private string? _logoOverlayPath;

    private bool _dynamicBackgroundSet;
    private bool _localBackgroundResolved;

    private const string LocalBackgroundCacheName = "resbg";
    private const string LogoOverlayCacheName     = "slogan";
    private const string InstallPathCacheFileName = "install.path";

    private const int StreamBufferSize = 128 * 1024;
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(12);

    public PerfectWorldLauncherApiMedia(PerfectWorldGameConfig config, bool enableVideoBackground = true,
        IGameManager? gameManager = null)
    {
        _config      = config;
        _enableVideo = enableVideoBackground;
        _gameManager = gameManager;
    }

    [field: AllowNull]
    [field: MaybeNull]
    protected override HttpClient ApiResponseHttpClient { get; set; } = new PluginHttpClientBuilder()
        .SetAllowedDecompression(DecompressionMethods.None)
        .AllowRedirections()
        .AllowUntrustedCert()
        .SetUserAgent("Mozilla/5.0 (Windows NT 10.0; Win64; x64) CollapsePlugin/1.0")
        .Create();

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        string cacheDir = GetMediaCacheDir();
        Directory.CreateDirectory(cacheDir);

        string? remoteBaseUrl = null;
        BgFileEntry? remoteResPackEntry = null;

        try
        {
            (remoteBaseUrl, remoteResPackEntry) =
                await InitFromLauncherManifestAsync(cacheDir, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogError("[PerfectWorldMedia] Failed to init media: {Ex}", ex);
        }

        // Local fallback: games without a dynamic bgimgs folder (P5X) keep their home key-visual inside the
        // installed vendor 'qres' pack. Only attempt this when the dynamic path produced nothing.
        if (!_dynamicBackgroundSet)
        {
            await Task.Run(() => TryResolveLocalBackgroundImage(cacheDir), token).ConfigureAwait(false);

            // Pre-install fallback: fetch the vendor qres pack from AllFiles.xml and extract the key-visual.
            if (string.IsNullOrEmpty(_backgroundImagePath) &&
                !string.IsNullOrEmpty(_config.LocalBackgroundResPackRelativePath) &&
                !string.IsNullOrEmpty(remoteBaseUrl) &&
                remoteResPackEntry.HasValue)
            {
                string? remotePackPath = await EnsureRemoteResPackCachedAsync(
                    remoteBaseUrl, remoteResPackEntry.Value, cacheDir, token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(remotePackPath))
                {
                    string? extracted = await Task.Run(
                        () => PerfectWorldResDataBackground.TryExtractBackground(
                            remotePackPath, cacheDir, LocalBackgroundCacheName, _config.LocalBackgroundResPackRccPath),
                        token).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(extracted))
                    {
                        _backgroundImagePath = extracted;
                        SharedStatic.InstanceLogger.LogInformation(
                            "[PerfectWorldMedia] Using remote resource-pack background: {Path}", extracted);
                    }
                }
            }
        }

        // Resolve & composite decorative slogan/logo overlay according to live appearance settings.
        await ResolveAndCompositeOverlayAsync(cacheDir, remoteBaseUrl, remoteResPackEntry, token)
            .ConfigureAwait(false);

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldMedia] Background ready ({Profile}). Image='{Image}', Video='{Video}', Overlay='{Overlay}'",
            _config.EffectiveProfileKey,
            _backgroundImagePath ?? "<none>",
            _backgroundVideoPath ?? "<none>",
            _logoOverlayPath ?? "<none>");
        return 0;
    }

    private async Task<(string? BaseUrl, BgFileEntry? RemoteResPack)> InitFromLauncherManifestAsync(
        string cacheDir, CancellationToken token)
    {
        string? fileListUrl = null;
        foreach (string cdnRoot in _config.LauncherCdnUrls)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(MetadataTimeout);
                string iniText = await ApiResponseHttpClient
                    .GetStringAsync(_config.BuildLauncherVersionIniUrl(cdnRoot), cts.Token)
                    .ConfigureAwait(false);

                Match m = FileListUrlRegex().Match(iniText);
                if (m.Success)
                {
                    fileListUrl = m.Groups[1].Value.Trim();
                    break;
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldMedia] Version.ini fetch failed for {Cdn}: {Msg}", cdnRoot, ex.Message);
            }
        }

        if (string.IsNullOrEmpty(fileListUrl))
        {
            SharedStatic.InstanceLogger.LogWarning("[PerfectWorldMedia] Could not resolve FileListURL; no remote media.");
            return (null, null);
        }

        int lastSlash = fileListUrl.LastIndexOf('/');
        string baseUrl = lastSlash > 0 ? fileListUrl[..lastSlash] : fileListUrl;

        string allFilesXml;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            cts.CancelAfter(MetadataTimeout);
            allFilesXml = await ApiResponseHttpClient.GetStringAsync(fileListUrl, cts.Token).ConfigureAwait(false);
        }

        (Dictionary<string, BgFileEntry> bgFiles, BgFileEntry? remoteResPack) =
            ParseManifestEntries(allFilesXml, _config.AppId, _config.RemoteResPackManifestSuffix);

        if (bgFiles.Count == 0)
        {
            return (baseUrl, remoteResPack);
        }

        string imageFile  = "bg_0.jpg";
        string staticFile = "bg_0.jpg";
        string videoFile  = "bg.mp4";
        if (bgFiles.TryGetValue("config.json", out BgFileEntry configEntry))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(MetadataTimeout);
                byte[] configZip   = await ApiResponseHttpClient
                    .GetByteArrayAsync(BuildAssetUrl(baseUrl, configEntry.Path), cts.Token).ConfigureAwait(false);
                byte[] configBytes = PerfectWorldZipUtility.ExtractSingleEntry(configZip, "config.json");
                ParseBgConfig(configBytes, ref imageFile, ref staticFile, ref videoFile);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldMedia] config.json parse failed, using defaults: {Msg}", ex.Message);
            }
        }

        if (bgFiles.TryGetValue(imageFile, out BgFileEntry primaryImg))
        {
            _backgroundImagePath = await CacheEntryAsync(baseUrl, primaryImg, imageFile, cacheDir, token)
                .ConfigureAwait(false);
        }
        if (string.IsNullOrEmpty(_backgroundImagePath) && bgFiles.TryGetValue(staticFile, out BgFileEntry fallbackImg))
        {
            _backgroundImagePath = await CacheEntryAsync(baseUrl, fallbackImg, staticFile, cacheDir, token)
                .ConfigureAwait(false);
        }

        _dynamicBackgroundSet = !string.IsNullOrEmpty(_backgroundImagePath);

        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        if (_enableVideo && settings.DynamicVideoBackground &&
            !string.IsNullOrEmpty(videoFile) &&
            bgFiles.TryGetValue(videoFile, out BgFileEntry videoEntry))
        {
            _backgroundVideoPath = await CacheEntryAsync(baseUrl, videoEntry, videoFile, cacheDir, token)
                .ConfigureAwait(false);
        }

        _dynamicBackgroundSet = !string.IsNullOrEmpty(_backgroundImagePath) ||
                                !string.IsNullOrEmpty(_backgroundVideoPath);

        return (baseUrl, remoteResPack);
    }

    /// <summary>
    ///     Loads any active slogan and/or custom logo overlay layers and composites them onto a transparent canvas
    ///     matching the user's configured canvas dimensions, coordinates, scale, and opacity.
    /// </summary>
    private async Task ResolveAndCompositeOverlayAsync(string cacheDir, string? remoteBaseUrl,
        BgFileEntry? remoteResPackEntry, CancellationToken token)
    {
        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        if (!settings.LogoOverlayEnabled)
        {
            _logoOverlayPath = null;
            return;
        }

        var activeLayers = new List<(PerfectWorldOverlayLayerSnapshot Layer, byte[] PngBytes, string? RawFallbackPath)>(2);

        // 1. Slogan layer (only active when enabled & either built-in slogan exists or user gave a custom source).
        if (settings.Slogan.Enabled && settings.Slogan.Opacity > 0)
        {
            (byte[]? pngBytes, string? fallbackPath) = await ResolveLayerPngBytesAsync(
                settings.Slogan.Source, allowBuiltInSlogan: _config.HasBuiltInLogoOverlay,
                cacheDir, remoteBaseUrl, remoteResPackEntry, token).ConfigureAwait(false);
            if (pngBytes is { Length: > 0 })
                activeLayers.Add((settings.Slogan, pngBytes, fallbackPath));
        }

        // 2. Optional custom Logo layer (available for all games, including P5X).
        if (settings.Logo.Enabled && settings.Logo.Opacity > 0 && !string.IsNullOrWhiteSpace(settings.Logo.Source))
        {
            (byte[]? pngBytes, string? fallbackPath) = await ResolveLayerPngBytesAsync(
                settings.Logo.Source, allowBuiltInSlogan: false,
                cacheDir, remoteBaseUrl, remoteResPackEntry, token).ConfigureAwait(false);
            if (pngBytes is { Length: > 0 })
                activeLayers.Add((settings.Logo, pngBytes, fallbackPath));
        }

        if (activeLayers.Count == 0)
        {
            _logoOverlayPath = null;
            return;
        }

        // Compute deterministic cache key from canvas size + every layer's layout + source SHA-256.
        var keyBuilder = new StringBuilder(256);
        keyBuilder.Append("ov2:")
                  .Append(settings.OverlayCanvasWidth).Append('x').Append(settings.OverlayCanvasHeight);
        foreach (var (layer, bytes, _) in activeLayers)
        {
            keyBuilder.Append('|')
                      .Append(layer.X.ToString("G17", CultureInfo.InvariantCulture)).Append(',')
                      .Append(layer.Y.ToString("G17", CultureInfo.InvariantCulture)).Append(',')
                      .Append(layer.Width.ToString("G17", CultureInfo.InvariantCulture)).Append(',')
                      .Append(layer.Height.ToString("G17", CultureInfo.InvariantCulture)).Append(',')
                      .Append(layer.Opacity.ToString("G17", CultureInfo.InvariantCulture)).Append(':')
                      .Append(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        string compositeHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(keyBuilder.ToString())))[..24];
        string overlayDir = Path.Combine(cacheDir, "overlays");
        Directory.CreateDirectory(overlayDir);
        string compositePath = Path.Combine(overlayDir, compositeHash + ".png");

        if (File.Exists(compositePath) && new FileInfo(compositePath).Length > 0)
        {
            _logoOverlayPath = compositePath;
            return;
        }

        try
        {
            bool composed = await Task.Run(() =>
            {
                var canvas = new PerfectWorldPngOverlay.RgbaImage(
                    settings.OverlayCanvasWidth, settings.OverlayCanvasHeight);
                int drawn = 0;

                foreach (var (layer, bytes, _) in activeLayers)
                {
                    if (!PerfectWorldPngOverlay.TryDecodePng(bytes, out PerfectWorldPngOverlay.RgbaImage? decoded) ||
                        decoded == null)
                        continue;

                    PerfectWorldPngOverlay.DrawOnto(
                        canvas, decoded, layer.X, layer.Y, layer.Width, layer.Height, layer.Opacity, token);
                    drawn++;
                }

                if (drawn == 0) return false;

                string tempPath = compositePath + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        PerfectWorldPngOverlay.EncodePng(canvas, fs);
                    File.Move(tempPath, compositePath, overwrite: true);
                    return true;
                }
                finally
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignored */ }
                }
            }, token).ConfigureAwait(false);

            if (composed)
            {
                _logoOverlayPath = compositePath;
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldMedia] Overlay composition failed, falling back to raw slogan if available: {Msg}",
                ex.Message);
        }

        // Fallback: serve the raw built-in PNG if compositing failed.
        _logoOverlayPath = activeLayers.Select(l => l.RawFallbackPath).FirstOrDefault(p => !string.IsNullOrEmpty(p));
    }

    private async Task<(byte[]? Bytes, string? RawPath)> ResolveLayerPngBytesAsync(
        string source, bool allowBuiltInSlogan, string cacheDir,
        string? remoteBaseUrl, BgFileEntry? remoteResPackEntry, CancellationToken token)
    {
        bool isBuiltIn = string.IsNullOrWhiteSpace(source) ||
                         source.Equals(PerfectWorldGameSettingsStore.BuiltInSourceToken, StringComparison.OrdinalIgnoreCase) ||
                         source.Equals("slogan", StringComparison.OrdinalIgnoreCase);

        if (isBuiltIn)
        {
            if (!allowBuiltInSlogan) return (null, null);
            string? rawPath = await ResolveBuiltInSloganPngPathAsync(
                cacheDir, remoteBaseUrl, remoteResPackEntry, token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(rawPath) || !File.Exists(rawPath)) return (null, null);
            return (await File.ReadAllBytesAsync(rawPath, token).ConfigureAwait(false), rawPath);
        }

        // Custom local absolute file path (or file:// URI).
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri))
        {
            if (uri.IsFile)
            {
                string local = uri.LocalPath;
                if (File.Exists(local))
                    return (await File.ReadAllBytesAsync(local, token).ConfigureAwait(false), local);
                return (null, null);
            }

            if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    cts.CancelAfter(MetadataTimeout);
                    byte[] data = await ApiResponseHttpClient.GetByteArrayAsync(uri, cts.Token).ConfigureAwait(false);
                    return (data, null);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
                {
                    SharedStatic.InstanceLogger.LogWarning(
                        "[PerfectWorldMedia] Failed to download custom overlay image '{Url}': {Msg}",
                        source, ex.Message);
                    return (null, null);
                }
            }
        }
        else if (Path.IsPathRooted(source) && File.Exists(source))
        {
            return (await File.ReadAllBytesAsync(source, token).ConfigureAwait(false), source);
        }

        return (null, null);
    }

    private async Task<string?> ResolveBuiltInSloganPngPathAsync(string cacheDir, string? remoteBaseUrl,
        BgFileEntry? remoteResPackEntry, CancellationToken token)
    {
        string? rccPath = _config.ResolveLogoOverlayRccPath(SharedStatic.PluginLocaleCode);
        if (string.IsNullOrEmpty(rccPath)) return null;

        // 1. Prefer local installed qres pack (zero network transfer).
        if (!string.IsNullOrEmpty(_config.LogoOverlayResPackRelativePath) &&
            TryGetInstallPath(out string? installPath))
        {
            string localPack = Path.Combine(installPath!, _config.LogoOverlayResPackRelativePath);
            if (File.Exists(localPack))
            {
                string? extracted = await Task.Run(
                    () => PerfectWorldResDataBackground.TryExtractRccPng(localPack, rccPath, cacheDir, LogoOverlayCacheName),
                    token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(extracted)) return extracted;
            }
        }

        // 2. Fall back to the remote qres pack advertised in AllFiles.xml (pre-install).
        if (!string.IsNullOrEmpty(remoteBaseUrl) && remoteResPackEntry.HasValue)
        {
            string? remotePackPath = await EnsureRemoteResPackCachedAsync(
                remoteBaseUrl, remoteResPackEntry.Value, cacheDir, token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(remotePackPath))
            {
                string? extracted = await Task.Run(
                    () => PerfectWorldResDataBackground.TryExtractRccPng(remotePackPath, rccPath, cacheDir, LogoOverlayCacheName),
                    token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(extracted)) return extracted;
            }
        }

        // 3. Last resort: adopt previously extracted raw slogan PNG if present.
        string cachedPng = Path.Combine(cacheDir, LogoOverlayCacheName + ".png");
        return File.Exists(cachedPng) && new FileInfo(cachedPng).Length > 0 ? cachedPng : null;
    }

    private Task<string?> EnsureRemoteResPackCachedAsync(string baseUrl, BgFileEntry entry,
        string cacheDir, CancellationToken token)
    {
        string fileName = Path.GetFileName(entry.Path.Replace('/', Path.DirectorySeparatorChar));
        return CacheEntryAsync(baseUrl, entry, fileName, cacheDir, token);
    }

    private void TryResolveLocalBackgroundImage(string cacheDir)
    {
        if (_localBackgroundResolved || _dynamicBackgroundSet) return;

        string? relativePackPath = _config.LocalBackgroundResPackRelativePath;
        if (string.IsNullOrEmpty(relativePackPath)) return;

        if (!TryGetInstallPath(out string? installPath))
        {
            TryAdoptExistingCachedBackground(cacheDir);
            return;
        }

        string packPath = Path.Combine(installPath!, relativePackPath);

        try
        {
            string? extracted = PerfectWorldResDataBackground.TryExtractBackground(
                packPath, cacheDir, LocalBackgroundCacheName, _config.LocalBackgroundResPackRccPath);
            if (!string.IsNullOrEmpty(extracted))
            {
                _backgroundImagePath     = extracted;
                _localBackgroundResolved = true;
                SharedStatic.InstanceLogger.LogInformation(
                    "[PerfectWorldMedia] Using local resource-pack background: {Path}", extracted);
            }
            else
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldMedia] No background found in local resource pack '{Pack}'.", packPath);
            }
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldMedia] Local resource-pack background extraction failed: {Msg}", ex.Message);
        }
    }

    private void TryUseCachedLocalBackgroundImage()
    {
        if (_localBackgroundResolved || _dynamicBackgroundSet ||
            string.IsNullOrEmpty(_config.LocalBackgroundResPackRelativePath))
        {
            return;
        }

        string cacheDir = GetMediaCacheDir();

        if (!TryGetInstallPath(out string? installPath))
        {
            TryAdoptExistingCachedBackground(cacheDir);
            return;
        }

        string packPath = Path.Combine(installPath!, _config.LocalBackgroundResPackRelativePath);
        string? cached = PerfectWorldResDataBackground.TryGetValidCachedBackground(
            packPath, cacheDir, LocalBackgroundCacheName);
        if (!string.IsNullOrEmpty(cached))
        {
            _backgroundImagePath     = cached;
            _localBackgroundResolved = true;
        }
    }

    /// <summary>Per-game/per-region media cache directory (isolated by profile so CN &amp; Bilibili never collide).</summary>
    private string GetMediaCacheDir() =>
        Path.Combine(Path.GetTempPath(), "CollapsePerfectWorldMedia", _config.EffectiveProfileKey);

    private bool TryGetInstallPath(out string? installPath)
    {
        installPath = null;

        if (_gameManager is not null)
        {
            _gameManager.GetGamePath(out string? hostPath);
            if (!string.IsNullOrEmpty(hostPath))
            {
                installPath = hostPath;
                PersistInstallPath(hostPath!);
                return true;
            }
        }

        string recorded = Path.Combine(GetMediaCacheDir(), InstallPathCacheFileName);
        try
        {
            if (!File.Exists(recorded)) return false;

            string cached = File.ReadAllText(recorded).Trim();
            if (string.IsNullOrEmpty(cached) || !Directory.Exists(cached)) return false;

            installPath = cached;
            return true;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldMedia] Could not read the recorded install path: {Msg}", ex.Message);
            return false;
        }
    }

    private void PersistInstallPath(string installPath)
    {
        try
        {
            string dir = GetMediaCacheDir();
            Directory.CreateDirectory(dir);

            string file = Path.Combine(dir, InstallPathCacheFileName);
            if (File.Exists(file) &&
                string.Equals(File.ReadAllText(file).Trim(), installPath, StringComparison.Ordinal))
            {
                return;
            }

            File.WriteAllText(file, installPath);
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldMedia] Could not record the install path: {Msg}", ex.Message);
        }
    }

    private void TryAdoptExistingCachedBackground(string cacheDir)
    {
        if (_localBackgroundResolved || _dynamicBackgroundSet || !string.IsNullOrEmpty(_backgroundImagePath))
            return;

        string cached = Path.Combine(cacheDir, LocalBackgroundCacheName + ".png");
        if (!File.Exists(cached) || new FileInfo(cached).Length == 0) return;

        _backgroundImagePath = cached;
        SharedStatic.InstanceLogger.LogWarning(
            "[PerfectWorldMedia] Install path unknown; serving the cached local background unvalidated: {Path}", cached);
    }

    private List<string> CollectActiveBackgroundPaths()
    {
        TryUseCachedLocalBackgroundImage();

        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        bool includeVideo = _enableVideo && settings.DynamicVideoBackground && !string.IsNullOrEmpty(_backgroundVideoPath);

        var paths = new List<string>(2);
        if (includeVideo) paths.Add(_backgroundVideoPath!);
        if (!string.IsNullOrEmpty(_backgroundImagePath)) paths.Add(_backgroundImagePath!);
        return paths;
    }

    public override void GetBackgroundFlag(out LauncherBackgroundFlag result)
    {
        TryUseCachedLocalBackgroundImage();

        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        bool includeVideo = _enableVideo && settings.DynamicVideoBackground && !string.IsNullOrEmpty(_backgroundVideoPath);

        result = LauncherBackgroundFlag.None;
        if (!string.IsNullOrEmpty(_backgroundImagePath)) result |= LauncherBackgroundFlag.TypeIsImage;
        if (includeVideo) result |= LauncherBackgroundFlag.TypeIsVideo;
        if (result != LauncherBackgroundFlag.None) result |= LauncherBackgroundFlag.IsSourceFile;
    }

    public override void GetBackgroundEntries(out nint handle, out int count, out bool isDisposable,
        out bool isAllocated)
    {
        List<string> paths = CollectActiveBackgroundPaths();
        if (paths.Count == 0)
        {
            handle       = nint.Zero;
            count        = 0;
            isDisposable = false;
            isAllocated  = false;
            return;
        }

        PluginDisposableMemory<LauncherPathEntry> memory = PluginDisposableMemory<LauncherPathEntry>.Alloc(paths.Count);
        for (int i = 0; i < paths.Count; i++)
        {
            memory[i].Write(paths[i], Span<byte>.Empty);
        }

        handle       = memory.AsSafePointer();
        count        = paths.Count;
        isDisposable = true;
        isAllocated  = true;
    }

    public override void GetBackgroundSpriteFps(out float result) => result = 60f;

    public override void GetLogoFlag(out LauncherBackgroundFlag result)
    {
        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        if (settings.LogoOverlayEnabled && !string.IsNullOrEmpty(_logoOverlayPath) && File.Exists(_logoOverlayPath))
        {
            result = LauncherBackgroundFlag.TypeIsImage | LauncherBackgroundFlag.IsSourceFile;
            return;
        }

        result = LauncherBackgroundFlag.None;
    }

    public override void GetLogoOverlayEntries(out nint handle, out int count, out bool isDisposable,
        out bool isAllocated)
    {
        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(_config).GetSnapshot();
        List<string> bgPaths = CollectActiveBackgroundPaths();
        if (!settings.LogoOverlayEnabled ||
            string.IsNullOrEmpty(_logoOverlayPath) ||
            !File.Exists(_logoOverlayPath) ||
            bgPaths.Count == 0)
        {
            handle       = nint.Zero;
            count        = 0;
            isDisposable = false;
            isAllocated  = false;
            return;
        }

        PluginDisposableMemory<LauncherPathEntry> memory = PluginDisposableMemory<LauncherPathEntry>.Alloc(bgPaths.Count);
        for (int i = 0; i < bgPaths.Count; i++)
        {
            memory[i].Write(_logoOverlayPath, Span<byte>.Empty);
        }

        handle       = memory.AsSafePointer();
        count        = bgPaths.Count;
        isDisposable = true;
        isAllocated  = true;
    }

    private async Task<string?> CacheEntryAsync(string baseUrl, BgFileEntry entry, string preferredFileName,
        string cacheDir, CancellationToken token)
    {
        string ext       = Path.GetExtension(preferredFileName);
        string localPath = Path.Combine(cacheDir, entry.Md5.ToLowerInvariant() + ext);

        if (File.Exists(localPath))
        {
            try
            {
                long existingLen = new FileInfo(localPath).Length;
                if ((entry.Size <= 0 && existingLen > 0) || existingLen == entry.Size)
                    return localPath;
            }
            catch
            {
                // Fall through to re-download.
            }
        }

        string tempZip = Path.Combine(cacheDir, $"{entry.Md5}.{Guid.NewGuid():N}.zip.tmp");
        string tempOut = localPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            using (HttpResponseMessage response = await ApiResponseHttpClient
                       .GetAsync(BuildAssetUrl(baseUrl, entry.Path), HttpCompletionOption.ResponseHeadersRead, token)
                       .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using Stream netStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var zipFs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None,
                    StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await netStream.CopyToAsync(zipFs, StreamBufferSize, token).ConfigureAwait(false);
            }

            long extractedSize = 0;
            string actualMd5;
            using (ZipArchive archive = ZipFile.OpenRead(tempZip))
            {
                ZipArchiveEntry? zipEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.Name, preferredFileName, StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(e => !string.IsNullOrEmpty(e.Name));
                if (zipEntry == null)
                    throw new InvalidDataException($"Media zip for '{preferredFileName}' contained no file entry.");

                await using Stream entryStream = zipEntry.Open();
                await using var outFs = new FileStream(tempOut, FileMode.Create, FileAccess.Write, FileShare.None,
                    StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

                byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
                try
                {
                    int read;
                    while ((read = await entryStream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await outFs.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        hasher.AppendData(buffer, 0, read);
                        extractedSize += read;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                actualMd5 = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            if (entry.Size > 0 && extractedSize != entry.Size)
            {
                throw new InvalidDataException(
                    $"Media size mismatch for {preferredFileName}: expected {entry.Size}, got {extractedSize}.");
            }

            if (PerfectWorldGameInstaller.IsHexMd5(entry.Md5) &&
                !actualMd5.Equals(entry.Md5, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Media MD5 mismatch for {preferredFileName}: expected {entry.Md5}, got {actualMd5}.");
            }

            File.Move(tempOut, localPath, overwrite: true);
            return localPath;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldMedia] Failed to cache {File}: {Msg}", preferredFileName, ex.Message);
            return null;
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* best effort */ }
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { /* best effort */ }
        }
    }

    private static string BuildAssetUrl(string baseUrl, string path) => $"{baseUrl}{path}.zip";

    private static (Dictionary<string, BgFileEntry> BgFiles, BgFileEntry? RemoteResPack) ParseManifestEntries(
        string xml, string appId, string? remoteResPackSuffix)
    {
        var appBgFiles = new Dictionary<string, BgFileEntry>(StringComparer.OrdinalIgnoreCase);
        var anyBgFiles = new Dictionary<string, BgFileEntry>(StringComparer.OrdinalIgnoreCase);
        string appBgSegment = $"/{appId}/bgimgs/";
        BgFileEntry? remoteResPack = null;

        foreach (Match m in FileEntryRegex().Matches(xml))
        {
            string path = m.Groups["path"].Value;
            long.TryParse(m.Groups["size"].Value, out long size);
            string md5 = m.Groups["md5"].Value;

            if (path.IndexOf("/bgimgs/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string name = path[(path.LastIndexOf('/') + 1)..];
                var entry = new BgFileEntry(path, md5, size);
                anyBgFiles[name] = entry;
                if (path.IndexOf(appBgSegment, StringComparison.OrdinalIgnoreCase) >= 0)
                    appBgFiles[name] = entry;
            }

            if (remoteResPack == null &&
                !string.IsNullOrEmpty(remoteResPackSuffix) &&
                path.EndsWith(remoteResPackSuffix, StringComparison.OrdinalIgnoreCase))
            {
                remoteResPack = new BgFileEntry(path, md5, size);
            }
        }

        // Prefer AppId-scoped bgimgs when present (e.g. NTE Global), else use the general bgimgs folder.
        return (appBgFiles.Count > 0 ? appBgFiles : anyBgFiles, remoteResPack);
    }

    private static void ParseBgConfig(byte[] configBytes, ref string imageFile, ref string staticFile,
        ref string videoFile)
    {
        using var doc = JsonDocument.Parse(configBytes);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("imgs", out JsonElement imgs) &&
            imgs.ValueKind == JsonValueKind.Array &&
            imgs.GetArrayLength() > 0 &&
            imgs[0].TryGetProperty("file", out JsonElement file) &&
            file.ValueKind == JsonValueKind.String)
        {
            imageFile = file.GetString() ?? imageFile;
        }

        if (root.TryGetProperty("noVideoBg", out JsonElement noVideoBg) &&
            noVideoBg.ValueKind == JsonValueKind.String &&
            !string.IsNullOrEmpty(noVideoBg.GetString()))
        {
            staticFile = noVideoBg.GetString()!;
        }
        else
        {
            staticFile = imageFile;
        }

        if (root.TryGetProperty("video", out JsonElement video) &&
            video.ValueKind == JsonValueKind.String)
        {
            videoFile = video.GetString() ?? videoFile;
        }
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        ApiResponseHttpClient?.Dispose();
        base.Dispose();
    }

    private readonly record struct BgFileEntry(string Path, string Md5, long Size);

    [GeneratedRegex(@"FileListURL\s*=\s*(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex FileListUrlRegex();

    [GeneratedRegex(@"<File\s+Checksum=""(?<md5>[0-9A-Fa-f]+)""\s+Path=""(?<path>[^""]+)""\s+Size=""(?<size>\d+)""")]
    private static partial Regex FileEntryRegex();
}
