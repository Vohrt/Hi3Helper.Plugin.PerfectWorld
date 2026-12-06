using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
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
///     Background (image + video) and logo/slogan overlay provider for Perfect World <c>pw_sdk</c> launchers.
///     <para>
///         The official launcher stores its home background under the self-update tree:
///         <c>Version.ini → FileListURL → AllFiles.xml</c> lists a <c>bgimgs/</c> folder whose files are
///         zip-compressed and are described by a small <c>config.json</c> (which image / video to show).
///         Each asset URL is <c>{dir(FileListURL)}{File.Path}.zip</c>.
///     </para>
///     <para>
///         Assets are stream-downloaded into a temporary zip and inflated directly to disk with incremental MD5
///         and size verification (avoiding buffering multi-MB videos in memory). Titles without a dynamic
///         <c>bgimgs/</c> folder (e.g. P5X) extract their home key-visual from the vendor <c>qres</c> resource pack
///         (local install first, remote <c>AllFiles.xml</c> pack fallback before installation). Decorative version
///         slogans / logos (e.g. NTE <c>slogan.png</c>) are extracted from the same <c>qres</c> pack and exposed via
///         <see cref="GetLogoOverlayEntries"/>.
///     </para>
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

    // Set once the dynamic bgimgs path produced something, so the local resource-pack fallback never overwrites it.
    private bool _dynamicBackgroundSet;

    // Set once the local resource-pack background was resolved AND validated against the installed pack.
    private bool _localBackgroundResolved;

    // Set once the logo overlay was resolved AND validated against a pack.
    private bool _logoOverlayResolved;

    // Cache file base names for assets extracted from the vendor qres resource pack.
    private const string LocalBackgroundCacheName = "resbg";
    private const string LogoOverlayCacheName     = "slogan";

    // Records the last install path the host handed over, so the background still resolves on the very first region
    // load of a process (the host asks for the entries before it sets the path — see TryGetInstallPath).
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

            // Pre-install fallback: if no local install/pack exists yet, fetch the vendor qres pack directly from
            // the launcher CDN manifest (AllFiles.xml) and extract the key-visual from it.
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

        // Resolve decorative logo / version slogan overlay when configured and enabled in settings.
        if (!string.IsNullOrEmpty(_config.LogoOverlayRccPath))
        {
            await ResolveLogoOverlayAsync(cacheDir, remoteBaseUrl, remoteResPackEntry, token).ConfigureAwait(false);
        }

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldMedia] Background ready. Image='{Image}', Video='{Video}', Overlay='{Overlay}'",
            _backgroundImagePath ?? "<none>", _backgroundVideoPath ?? "<none>", _logoOverlayPath ?? "<none>");
        return 0;
    }

    /// <summary>
    ///     Reads <c>Version.ini</c> → <c>AllFiles.xml</c> from the launcher self-update tree, caches any dynamic
    ///     <c>bgimgs/</c> background/video assets, and also returns the remote <c>qres</c> pack descriptor (when
    ///     configured via <see cref="PerfectWorldGameConfig.RemoteResPackManifestSuffix"/>) for pre-install
    ///     background and logo-overlay extraction.
    /// </summary>
    private async Task<(string? BaseUrl, BgFileEntry? RemoteResPack)> InitFromLauncherManifestAsync(
        string cacheDir, CancellationToken token)
    {
        // 1. Launcher Version.ini -> FileListURL (try every configured launcher CDN root with a bounded timeout).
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

        // 2. AllFiles.xml -> map of bgimgs entries + optional remote qres pack entry.
        string allFilesXml;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            cts.CancelAfter(MetadataTimeout);
            allFilesXml = await ApiResponseHttpClient.GetStringAsync(fileListUrl, cts.Token).ConfigureAwait(false);
        }

        (Dictionary<string, BgFileEntry> bgFiles, BgFileEntry? remoteResPack) =
            ParseManifestEntries(allFilesXml, _config.RemoteResPackManifestSuffix);

        if (bgFiles.Count == 0)
        {
            return (baseUrl, remoteResPack);
        }

        // 3. config.json -> which image / video / static-fallback to use.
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

        // 4. Cache the static image. Fall back to the no-video image if the primary is absent.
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

        // 5. Cache the video (streamed + MD5-verified) when enabled by config and settings.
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

    private async Task ResolveLogoOverlayAsync(string cacheDir, string? remoteBaseUrl,
        BgFileEntry? remoteResPackEntry, CancellationToken token)
    {
        if (_logoOverlayResolved || string.IsNullOrEmpty(_config.LogoOverlayRccPath))
            return;

        string rccPath = _config.LogoOverlayRccPath;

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
                if (!string.IsNullOrEmpty(extracted))
                {
                    _logoOverlayPath     = extracted;
                    _logoOverlayResolved = true;
                    return;
                }
            }
        }

        // 2. Fall back to the remote qres pack advertised in AllFiles.xml (pre-install or before local path is set).
        if (!string.IsNullOrEmpty(remoteBaseUrl) && remoteResPackEntry.HasValue)
        {
            string? remotePackPath = await EnsureRemoteResPackCachedAsync(
                remoteBaseUrl, remoteResPackEntry.Value, cacheDir, token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(remotePackPath))
            {
                string? extracted = await Task.Run(
                    () => PerfectWorldResDataBackground.TryExtractRccPng(remotePackPath, rccPath, cacheDir, LogoOverlayCacheName),
                    token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(extracted))
                {
                    _logoOverlayPath     = extracted;
                    _logoOverlayResolved = true;
                    return;
                }
            }
        }

        // 3. Last resort: adopt an already-extracted overlay PNG on disk (unvalidated, stays eligible for refresh).
        string cachedPng = Path.Combine(cacheDir, LogoOverlayCacheName + ".png");
        if (File.Exists(cachedPng) && new FileInfo(cachedPng).Length > 0)
        {
            _logoOverlayPath = cachedPng;
        }
    }

    private Task<string?> EnsureRemoteResPackCachedAsync(string baseUrl, BgFileEntry entry,
        string cacheDir, CancellationToken token)
    {
        string fileName = Path.GetFileName(entry.Path.Replace('/', Path.DirectorySeparatorChar));
        return CacheEntryAsync(baseUrl, entry, fileName, cacheDir, token);
    }

    /// <summary>
    ///     Extracts the home background from the installed vendor <c>qres</c> resource pack (P5X) and serves it
    ///     as the static image.
    /// </summary>
    private void TryResolveLocalBackgroundImage(string cacheDir)
    {
        if (_localBackgroundResolved || _dynamicBackgroundSet)
        {
            return;
        }

        string? relativePackPath = _config.LocalBackgroundResPackRelativePath;
        if (string.IsNullOrEmpty(relativePackPath))
        {
            return;
        }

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

    /// <summary>
    ///     Cache-only fast path used by the synchronous background getters: adopts a previously-extracted local
    ///     background PNG without re-scanning the pack, validating against the installed pack's signature.
    /// </summary>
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

    private void TryUseCachedLogoOverlay()
    {
        if (!string.IsNullOrEmpty(_logoOverlayPath) || string.IsNullOrEmpty(_config.LogoOverlayRccPath))
            return;

        string cachedPng = Path.Combine(GetMediaCacheDir(), LogoOverlayCacheName + ".png");
        if (File.Exists(cachedPng) && new FileInfo(cachedPng).Length > 0)
            _logoOverlayPath = cachedPng;
    }

    /// <summary>Per-game media cache directory (background image/video and the last known install path).</summary>
    private string GetMediaCacheDir() => Path.Combine(Path.GetTempPath(), "CollapsePerfectWorldMedia", _config.AppId);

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
        {
            return;
        }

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
        TryUseCachedLogoOverlay();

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
        TryUseCachedLogoOverlay();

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

        // Collapse pairs overlayEntries[i] 1:1 with backgroundEntries[i], so emit one overlay entry per active
        // background (video + static image) to keep the slogan visible on both.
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

    /// <summary>
    ///     Streams a zip-wrapped launcher media/resource asset directly to disk, inflates the target entry while
    ///     computing its incremental MD5, validates size + MD5 against <paramref name="entry"/>, and atomically moves
    ///     it into the content-addressed cache.
    /// </summary>
    private async Task<string?> CacheEntryAsync(string baseUrl, BgFileEntry entry, string preferredFileName,
        string cacheDir, CancellationToken token)
    {
        string ext       = Path.GetExtension(preferredFileName);
        string localPath = Path.Combine(cacheDir, entry.Md5.ToLowerInvariant() + ext);

        // Content-addressed cache hit: verify expected size (and MD5 for small files or when re-used).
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
            // 1. Stream the .zip straight to a temporary file (never buffer large mp4/dat blobs in RAM).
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

            // 2. Stream-inflate the entry directly to tempOut while hashing with IncrementalHash(MD5).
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

            // 3. Enforce manifest size + MD5 integrity before publishing into cache.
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

    private static string BuildAssetUrl(string baseUrl, string path)
    {
        // File.Path is absolute-rooted (leading '/'); the on-CDN blob is zip-wrapped.
        return $"{baseUrl}{path}.zip";
    }

    private static (Dictionary<string, BgFileEntry> BgFiles, BgFileEntry? RemoteResPack) ParseManifestEntries(
        string xml, string? remoteResPackSuffix)
    {
        var bgFiles = new Dictionary<string, BgFileEntry>(StringComparer.OrdinalIgnoreCase);
        BgFileEntry? remoteResPack = null;

        foreach (Match m in FileEntryRegex().Matches(xml))
        {
            string path = m.Groups["path"].Value;
            long.TryParse(m.Groups["size"].Value, out long size);
            string md5 = m.Groups["md5"].Value;

            if (path.IndexOf("/bgimgs/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string name = path[(path.LastIndexOf('/') + 1)..];
                bgFiles[name] = new BgFileEntry(path, md5, size);
            }

            if (remoteResPack == null &&
                !string.IsNullOrEmpty(remoteResPackSuffix) &&
                path.EndsWith(remoteResPackSuffix, StringComparison.OrdinalIgnoreCase))
            {
                remoteResPack = new BgFileEntry(path, md5, size);
            }
        }

        return (bgFiles, remoteResPack);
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
