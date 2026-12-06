using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

public partial class PerfectWorldGameInstaller
{
    private const int ProgressThrottleMs = 500;
    private static readonly TimeSpan ManifestRequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Sub-directory (under the install root) used to stage downloaded pak blobs before extraction.</summary>
    private const string PakStagingDirName = ".perfectworld_pak_cache";

    /// <summary>UTF-8 without a BOM, matching the vendor's plaintext <c>config.xml</c> byte format exactly.</summary>
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Concurrency for pak downloads; kept lower than file downloads because pak blobs are large.</summary>
    private const int PakDownloadParallelism = 2;

    /// <summary>Decrypted manifest split into directly content-addressed files and packed pak archives.</summary>
    internal sealed record ManifestBundle(List<PerfectWorldResEntry> Files, List<PerfectWorldPakEntry> Paks);

    private ManifestBundle? _cachedManifest;
    private string? _cachedManifestKey;

    // The raw decoded catalog XML (ResList.bin) and optional bundled lastdiff.bin for the cached manifest version.
    private string? _cachedCatalogXml;
    private string? _cachedCatalogKey;
    private byte[]? _cachedBundledLastDiffBin;
    private string? _cachedBundledLastDiffKey;

    /// <summary>Serialises manifest (re)fetches so concurrent callers don't each download+decode the same bundle.</summary>
    private readonly SemaphoreSlim _manifestLock = new(1, 1);

    private readonly Lock _reportLock = new();
    private InstallProgress _progress;
    private long _lastReportTick;

    private InstallProgressStateDelegate? _activeStateDelegate;
    private InstallProgressState _activeReportState;

    /// <summary>
    ///     Combines static preset keep markers, user-selected voice packs from <see cref="PerfectWorldGameSettingsStore"/>,
    ///     and any voice packs already installed on disk so updates preserve and delta-patch installed voices without
    ///     breaking zero-voice fresh installs.
    /// </summary>
    internal string[] ResolveEffectiveDeferredKeepMarkers(string? installPath)
    {
        PerfectWorldGameConfig config = Manager.Config;
        if (config.DeferredContentPathMarkers.Length == 0)
            return [];

        var markers = new HashSet<string>(config.DeferredContentKeepMarkers, StringComparer.OrdinalIgnoreCase);

        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(config).GetSnapshot();
        foreach (string tag in settings.KeepVoiceTags)
            if (!string.IsNullOrWhiteSpace(tag))
                markers.Add(tag.Trim());

        if (!string.IsNullOrWhiteSpace(installPath))
        {
            foreach (string installedTag in PerfectWorldPatcherState.ReadInstalledVoiceTags(installPath, config))
                markers.Add(installedTag);
        }

        return markers.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    ///     Fetches and decodes the <c>ResList</c> manifest for the current remote resource version (cached),
    ///     validating its decrypted bytes against <c>config.xml</c>'s <c>listHash</c> anchor and dynamically
    ///     preserving installed/configured voice packs.
    /// </summary>
    internal async Task<ManifestBundle> GetManifestBundleAsync(CancellationToken token, bool forceRefresh = false)
    {
        PerfectWorldRemoteConfig? remote = await Manager.GetRemoteConfigAsync(forceRefresh, token).ConfigureAwait(false);
        if (remote == null || string.IsNullOrEmpty(remote.ResVersion))
            throw new IOException("Unable to obtain remote config.xml for manifest.");

        GameManager.GetGamePath(out string? installPath);
        string branch = Manager.EffectiveGameResBranch;
        string[] keepMarkers = ResolveEffectiveDeferredKeepMarkers(installPath);
        string cacheKey = $"{branch}|{remote.ResVersion}|{string.Join(',', keepMarkers)}";

        if (!forceRefresh && _cachedManifest is { } fast && _cachedManifestKey == cacheKey)
            return fast;

        await _manifestLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cachedManifest is { } cached && _cachedManifestKey == cacheKey)
                return cached;

            (ManifestBundle bundle, string xml, byte[]? bundledLastDiff) =
                await FetchAndDecodeManifestForBranchAsync(branch, remote, keepMarkers, token).ConfigureAwait(false);

            string versionKey = $"{branch}|{remote.ResVersion}";
            _cachedManifest = bundle;
            _cachedManifestKey = cacheKey;
            _cachedCatalogXml = xml;
            _cachedCatalogKey = versionKey;
            if (bundledLastDiff != null)
            {
                _cachedBundledLastDiffBin = bundledLastDiff;
                _cachedBundledLastDiffKey = versionKey;
            }

            return bundle;
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    ///     Downloads, decrypts, hash-anchors (<c>listHash</c>), parses, and filters <c>ResList.bin.zip</c> for an
    ///     explicit <paramref name="branch"/> and <paramref name="remote"/> config. Also extracts any bundled
    ///     <c>lastdiff.bin</c> contained in the same zip archive.
    /// </summary>
    internal async Task<(ManifestBundle Bundle, string CatalogXml, byte[]? BundledLastDiffBin)>
        FetchAndDecodeManifestForBranchAsync(string branch, PerfectWorldRemoteConfig remote,
            string[] effectiveKeepMarkers, CancellationToken token)
    {
        PerfectWorldGameConfig config = Manager.Config;
        byte[] zipBytes = await DownloadBytesWithFallbackAsync(
            cdn => config.BuildResListZipUrl(cdn, branch, remote.ResVersion), token).ConfigureAwait(false);

        byte[] resListBin = ExtractZipEntry(zipBytes, "ResList.bin");
        byte[]? bundledLastDiff = TryExtractZipEntry(zipBytes, "lastdiff.bin");

        byte[] xmlBytes = PatcherXml0.DecodeToBytes(resListBin, config.AppId);
        ValidateManifestHash(xmlBytes, remote.ListHash, $"ResList.bin ({branch}/{remote.ResVersion})");
        string xml = Encoding.UTF8.GetString(xmlBytes);

        List<PerfectWorldResEntry> files = PerfectWorldManifest.ParseResList(xml);
        List<PerfectWorldPakEntry> paks = PerfectWorldManifest.ParsePackages(xml);

        ManifestBundle bundle = ApplyDeferredContentFilter(
            files, paks, config.DeferredContentPathMarkers, effectiveKeepMarkers);

        long packedCount = 0;
        foreach (PerfectWorldPakEntry pak in bundle.Paks) packedCount += pak.Files.Count;

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldInstaller] Manifest {Branch}/{Version} (keep=[{Keep}]): {Res} direct files + {Paks} paks ({Packed} packed files) = {Total} total.",
            branch, remote.ResVersion, string.Join(',', effectiveKeepMarkers),
            bundle.Files.Count, bundle.Paks.Count, packedCount, bundle.Files.Count + packedCount);

        return (bundle, xml, bundledLastDiff);
    }

    private static ManifestBundle ApplyDeferredContentFilter(List<PerfectWorldResEntry> files,
        List<PerfectWorldPakEntry> paks, string[] markers, string[] keepMarkers)
    {
        if (markers.Length == 0)
            return new ManifestBundle(files, paks);

        bool IsDeferred(string path)
        {
            bool matched = false;
            foreach (string marker in markers)
                if (path.Contains(marker, StringComparison.OrdinalIgnoreCase)) { matched = true; break; }
            if (!matched)
                return false;

            foreach (string keep in keepMarkers)
                if (path.Contains(keep, StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        var keptFiles = new List<PerfectWorldResEntry>(files.Count);
        long deferredBytes = 0;
        foreach (PerfectWorldResEntry entry in files)
        {
            if (IsDeferred(entry.Filename)) deferredBytes += entry.FileSize;
            else keptFiles.Add(entry);
        }

        var keptPaks = new List<PerfectWorldPakEntry>(paks.Count);
        foreach (PerfectWorldPakEntry pak in paks)
        {
            if (pak.Files.Count > 0 && pak.Files.All(f => IsDeferred(f.Filename)))
                deferredBytes += pak.FileSize;
            else
                keptPaks.Add(pak);
        }

        int droppedFiles = files.Count - keptFiles.Count;
        int droppedPaks = paks.Count - keptPaks.Count;
        if (droppedFiles > 0 || droppedPaks > 0)
            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldInstaller] Deferred {GB:0.00} GB of on-demand content ({Files} files + {Paks} paks).",
                deferredBytes / (1024.0 * 1024 * 1024), droppedFiles, droppedPaks);

        return new ManifestBundle(keptFiles, keptPaks);
    }

    /// <summary>
    ///     Brings the local install into exact agreement with the newest manifest: missing/mismatched files are
    ///     (re)downloaded from the content-addressed CDN and verified by MD5. Protected by cross-process directory
    ///     locking, running-process checks, and disk-space pre-flight planning.
    /// </summary>
    internal async Task ReconcileToManifestAsync(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, bool verifyHash, CancellationToken token,
        bool lockHeld = false, HashSet<string>? targetFilterPaths = null, bool includeLauncher = true)
    {
        string installPath = EnsureAndGetGamePath();
        using FileStream? dirLock = lockHeld ? null : PerfectWorldDownloadSpace.AcquireDirectoryLock(installPath);
        PerfectWorldProcessProbe.EnsureNoGameOrLauncherRunning(installPath, Manager.Config);

        // --- Preparing: obtain remote config + manifest -------------------------------------------------
        progressStateDelegate?.Invoke(InstallProgressState.Preparing);

        PerfectWorldRemoteConfig? remote = await Manager.GetRemoteConfigAsync(true, token).ConfigureAwait(false);
        if (remote == null || string.IsNullOrEmpty(remote.ResVersion))
            throw new IOException("Unable to obtain remote config.xml.");

        ManifestBundle bundle = await GetManifestBundleAsync(token, forceRefresh: true).ConfigureAwait(false);
        List<PerfectWorldResEntry> manifest = targetFilterPaths == null
            ? bundle.Files
            : bundle.Files.Where(f => targetFilterPaths.Contains(f.Filename)).ToList();
        List<PerfectWorldPakEntry> paks = targetFilterPaths == null
            ? bundle.Paks
            : bundle.Paks.Where(p => p.Files.Any(f => targetFilterPaths.Contains(f.Filename))).ToList();
        if (bundle.Files.Count == 0 && bundle.Paks.Count == 0)
            throw new IOException("Manifest contained no file entries.");

        // --- Verify: decide which files/paks need downloading -------------------------------------------
        PerfectWorldLauncherManifest? launcherManifest = includeLauncher
            ? await GetLauncherManifestAsync(token).ConfigureAwait(false)
            : null;

        int verifyTotalCount = manifest.Count + paks.Sum(p => p.Files.Count) + (launcherManifest?.Files.Count ?? 0);
        BeginVerifyPhase(verifyTotalCount, progressDelegate, progressStateDelegate);

        int verifiedCount = 0;
        void ReportVerified(int delta) =>
            ReportProgress(0, Interlocked.Add(ref verifiedCount, delta), progressDelegate, force: false);

        var toDownload = new ConcurrentBag<PerfectWorldResEntry>();
        var pakWorkItems = new ConcurrentBag<PakWorkItem>();
        long existingBytes = 0;
        int existingCount = 0;

        await Parallel.ForEachAsync(manifest,
            new ParallelOptions { MaxDegreeOfParallelism = VerifyParallelism, CancellationToken = token },
            async (entry, ct) =>
            {
                string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);

                bool ok;
                if (!File.Exists(localPath))
                    ok = false;
                else if (new FileInfo(localPath).Length != entry.FileSize)
                    ok = false;
                else if (verifyHash)
                    ok = await CheckMd5Async(localPath, entry.Md5, ct).ConfigureAwait(false);
                else
                    ok = true;

                if (ok)
                {
                    Interlocked.Add(ref existingBytes, entry.FileSize);
                    Interlocked.Increment(ref existingCount);
                }
                else
                {
                    toDownload.Add(entry);
                }

                ReportVerified(1);
            }).ConfigureAwait(false);

        await Parallel.ForEachAsync(paks,
            new ParallelOptions { MaxDegreeOfParallelism = VerifyParallelism, CancellationToken = token },
            async (pak, ct) =>
            {
                List<PerfectWorldPakFile> missing =
                    await GetMissingPakEntriesAsync(pak, installPath, verifyHash, ct, targetFilterPaths)
                        .ConfigureAwait(false);
                if (missing.Count == 0)
                {
                    Interlocked.Add(ref existingBytes, pak.FileSize);
                    Interlocked.Add(ref existingCount, pak.Files.Count);
                }
                else
                {
                    PakWorkItem work = CreatePakWorkItem(pak, missing);
                    pakWorkItems.Add(work);
                    int alreadyPresentFiles = pak.Files.Count - missing.Count;
                    if (work.UseRangeFetch)
                    {
                        Interlocked.Add(ref existingBytes, Math.Max(0, pak.FileSize - work.PlannedTransferBytes));
                        Interlocked.Add(ref existingCount, alreadyPresentFiles);
                    }
                }

                ReportVerified(pak.Files.Count);
            }).ConfigureAwait(false);

        LauncherPlan? launcherPlan = launcherManifest != null
            ? await PrepareLauncherPlanAsync(installPath, token, launcherManifest, () => ReportVerified(1))
                .ConfigureAwait(false)
            : null;
        if (launcherPlan != null)
        {
            existingBytes += launcherPlan.ExistingZipBytes;
            existingCount += launcherPlan.ExistingCount;
        }

        List<PerfectWorldResEntry> downloadList = toDownload.ToList();
        List<PakWorkItem> pakList = pakWorkItems.ToList();

        // Pre-flight disk-space check before transferring any bytes.
        var spaceReqs = new List<PerfectWorldDownloadSpace.SpaceRequirement>(
            downloadList.Count + pakList.Count + (launcherPlan?.ToDownload.Count ?? 0));
        foreach (PerfectWorldResEntry entry in downloadList)
        {
            string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);
            long existingSize = File.Exists(localPath) ? new FileInfo(localPath).Length : 0;
            long resumable = GetValidTempResumableBytes(localPath + ".tmp", entry.Md5, entry.FileSize);
            spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(
                Math.Max(0, entry.FileSize - resumable), existingSize));
        }

        foreach (PakWorkItem pakWork in pakList)
        {
            long missingBytes = pakWork.MissingFiles.Sum(f => f.Size);
            long additional = pakWork.UseRangeFetch ? missingBytes : pakWork.Pak.FileSize + missingBytes;
            long reclaimed = pakWork.UseRangeFetch ? 0 : pakWork.Pak.FileSize;
            spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(additional, reclaimed));
        }

        if (launcherPlan != null)
        {
            foreach (PerfectWorldLauncherFile lf in launcherPlan.ToDownload)
                spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(lf.ZipSize + lf.Size, lf.ZipSize));
        }

        PerfectWorldDownloadSpace.EnsureSufficientDiskSpace(installPath, spaceReqs);

        long totalBytes = manifest.Sum(e => e.FileSize) + paks.Sum(p => p.FileSize) + (launcherPlan?.TotalZipBytes ?? 0);
        int totalCount = manifest.Count + paks.Sum(p => p.Files.Count) + (launcherPlan?.TotalCount ?? 0);

        ReportProgress(0, verifyTotalCount, progressDelegate, force: true);

        // --- Download -----------------------------------------------------------------------------------
        InstallProgressState downloadState = verifyHash ? InstallProgressState.Updating : InstallProgressState.Download;

        lock (_reportLock)
        {
            _progress = new InstallProgress
            {
                TotalBytesToDownload = totalBytes,
                DownloadedBytes      = existingBytes,
                TotalCountToDownload = totalCount,
                DownloadedCount      = existingCount,
                TotalStateToComplete = totalCount,
                StateCount           = existingCount
            };
            _lastReportTick      = 0;
            _activeStateDelegate = progressStateDelegate;
            _activeReportState   = downloadState;
        }

        ReportProgress(existingBytes, existingCount, progressDelegate, force: true);

        long downloadedBytes = existingBytes;
        int downloadedCount = existingCount;

        await Parallel.ForEachAsync(downloadList,
            new ParallelOptions { MaxDegreeOfParallelism = DownloadParallelism, CancellationToken = token },
            async (entry, ct) =>
            {
                string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);
                string? dir = Path.GetDirectoryName(localPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string tempPath = localPath + ".tmp";
                try
                {
                    await DownloadContentFileAsync(entry.Md5, entry.FileSize, tempPath, ct, delta =>
                    {
                        long nb = Interlocked.Add(ref downloadedBytes, delta);
                        ReportProgress(nb, Volatile.Read(ref downloadedCount), progressDelegate, force: false);
                    }).ConfigureAwait(false);

                    if (!await CheckMd5Async(tempPath, entry.Md5, ct).ConfigureAwait(false))
                    {
                        DeleteTempFileWithIdentity(tempPath);
                        throw new IOException($"MD5 mismatch for {entry.Filename}.");
                    }

                    ForceDeleteFile(localPath);
                    File.Move(tempPath, localPath);
                    ForceDeleteFile(tempPath + TempIdentitySuffix);
                }
                catch
                {
                    if (!File.Exists(tempPath)) ForceDeleteFile(tempPath + TempIdentitySuffix);
                    throw;
                }

                int nc = Interlocked.Increment(ref downloadedCount);
                ReportProgress(Volatile.Read(ref downloadedBytes), nc, progressDelegate, force: true);
            }).ConfigureAwait(false);

        await DownloadPaksAsync(pakList, installPath,
            onBytes: delta =>
            {
                long nb = Interlocked.Add(ref downloadedBytes, delta);
                ReportProgress(nb, Volatile.Read(ref downloadedCount), progressDelegate, force: false);
            },
            onFilesDone: fileCount =>
            {
                int nc = Interlocked.Add(ref downloadedCount, fileCount);
                ReportProgress(Volatile.Read(ref downloadedBytes), nc, progressDelegate, force: true);
            },
            token).ConfigureAwait(false);

        if (launcherPlan != null)
        {
            await DownloadLauncherPlanAsync(launcherPlan, installPath,
                onBytes: delta =>
                {
                    long nb = Interlocked.Add(ref downloadedBytes, delta);
                    ReportProgress(nb, Volatile.Read(ref downloadedCount), progressDelegate, force: false);
                },
                onFileDone: fileCount =>
                {
                    int nc = Interlocked.Add(ref downloadedCount, fileCount);
                    ReportProgress(Volatile.Read(ref downloadedBytes), nc, progressDelegate, force: true);
                },
                token).ConfigureAwait(false);
        }

        // --- Completion ---------------------------------------------------------------------------------
        ReportProgress(totalBytes, totalCount, progressDelegate, force: true);

        await WritePatcherStateAsync(installPath, remote, bundle, token).ConfigureAwait(false);

        Manager.WriteInstalledResVersion(remote.ResVersion);
        if (launcherPlan != null) Manager.ClearLauncherHasUpdate();
        progressStateDelegate?.Invoke(InstallProgressState.Completed);

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldInstaller] Reconciliation to {Version} complete ({Res} files + {Paks} paks + launcher {Launcher} files).",
            remote.ResVersion, manifest.Count, paks.Count, launcherPlan?.TotalCount ?? 0);
    }

    private void BeginVerifyPhase(int verifyTotalCount, InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate)
    {
        _perFileTracker.Reset();

        lock (_reportLock)
        {
            _progress = new InstallProgress
            {
                TotalCountToDownload = verifyTotalCount,
                TotalStateToComplete = verifyTotalCount
            };
            _lastReportTick      = 0;
            _activeStateDelegate = progressStateDelegate;
            _activeReportState   = InstallProgressState.Verify;
        }

        progressStateDelegate?.Invoke(InstallProgressState.Verify);
        ReportProgress(0, 0, progressDelegate, force: true);
    }

    private void ReportProgress(long downloadedBytes, int downloadedCount,
        InstallProgressDelegate? progressDelegate, bool force)
    {
        if (progressDelegate == null) return;

        long now = Environment.TickCount64;
        lock (_reportLock)
        {
            if (!force && now - _lastReportTick < ProgressThrottleMs) return;
            _lastReportTick = now;

            _progress.DownloadedBytes = downloadedBytes;
            _progress.DownloadedCount = downloadedCount;
            _progress.StateCount      = downloadedCount;
            progressDelegate(in _progress);

            _activeStateDelegate?.Invoke(_activeReportState);
        }
    }

    /// <summary>
    ///     Downloads a small metadata/manifest resource fully into memory, trying every effective game-resource CDN
    ///     root with a bounded per-endpoint timeout.
    /// </summary>
    private Task<byte[]> DownloadBytesWithFallbackAsync(Func<string, string> urlBuilder, CancellationToken token)
    {
        return DownloadBytesWithFallbackAsync(Manager.EffectiveGameResCdnUrls, urlBuilder, token);
    }

    private async Task<byte[]> DownloadBytesWithFallbackAsync(string[] cdnRoots, Func<string, string> urlBuilder,
        CancellationToken token)
    {
        Exception? lastError = null;
        foreach (string cdnRoot in cdnRoots)
        {
            string url = urlBuilder(cdnRoot);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(ManifestRequestTimeout);
                return await _downloadHttpClient.GetByteArrayAsync(url, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                lastError = ex;
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldInstaller] Failed to download {Url}: {Msg}", url, ex.Message);
            }
        }

        throw new IOException("All CDNs failed for a manifest download.", lastError);
    }

    private static byte[] ExtractZipEntry(byte[] zipBytes, string entryName)
    {
        return TryExtractZipEntry(zipBytes, entryName)
               ?? throw new InvalidDataException($"Zip does not contain '{entryName}'.");
    }

    private static byte[]? TryExtractZipEntry(byte[] zipBytes, string entryName)
    {
        using var ms = new MemoryStream(zipBytes, false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.Name, entryName, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;

        using Stream entryStream = entry.Open();
        using var output = new MemoryStream();
        entryStream.CopyTo(output);
        return output.ToArray();
    }

    private async Task<string> GetCatalogXmlAsync(PerfectWorldRemoteConfig remote, CancellationToken token)
    {
        string versionKey = $"{Manager.EffectiveGameResBranch}|{remote.ResVersion}";
        if (_cachedCatalogXml is { } cached && _cachedCatalogKey == versionKey)
            return cached;

        PerfectWorldGameConfig config = Manager.Config;
        byte[] zipBytes = await DownloadBytesWithFallbackAsync(
            cdn => config.BuildResListZipUrl(cdn, Manager.EffectiveGameResBranch, remote.ResVersion), token).ConfigureAwait(false);
        byte[] resListBin = ExtractZipEntry(zipBytes, "ResList.bin");
        byte[] xmlBytes = PatcherXml0.DecodeToBytes(resListBin, config.AppId);
        ValidateManifestHash(xmlBytes, remote.ListHash, $"ResList.bin ({versionKey})");
        return Encoding.UTF8.GetString(xmlBytes);
    }

    private async Task WritePatcherStateAsync(string installPath, PerfectWorldRemoteConfig remote,
        ManifestBundle bundle, CancellationToken token)
    {
        PerfectWorldGameConfig config = Manager.Config;
        if (!config.WritePatcherState)
            return;

        try
        {
            string catalogXml = await GetCatalogXmlAsync(remote, token).ConfigureAwait(false);

            string resListXml = PerfectWorldPatcherState.BuildLocalResListXml(
                bundle.Files, bundle.Paks, catalogXml, remote.ResVersion, installPath,
                out int resCount, out string tag, out var voiceSections, out string clientXml);
            string configXml = PerfectWorldPatcherState.BuildLocalConfigXml(
                Manager.EffectiveGameResBranch, remote, tag, resCount, voiceSections, remote.RawXml);

            string stateDir = Path.Combine(installPath, config.LauncherRootDirName, "UserData", "Patcher", "PatcherSDK");
            Directory.CreateDirectory(stateDir);
            string tmpDir = Path.Combine(stateDir, "tmp");
            Directory.CreateDirectory(tmpDir);

            string configPath = Path.Combine(stateDir, "config.xml");
            string resListPath = Path.Combine(stateDir, "ResList.xml");
            string clientPath = Path.Combine(tmpDir, "client.xml");

            byte[] newConfigBytes = Utf8NoBom.GetBytes(configXml);
            byte[] newResListBytes = PatcherXml0.EncodeFromXml(resListXml, config.AppId);
            byte[] newClientBytes = PatcherXml0.EncodeFromXml(clientXml, config.AppId);

            byte[]? oldConfigBytes = TryReadFileBytes(configPath);
            byte[]? oldResListBytes = TryReadFileBytes(resListPath);
            byte[]? oldClientBytes = TryReadFileBytes(clientPath);

            TryWriteStateBackup(config, oldConfigBytes, oldResListBytes, oldClientBytes);

            try
            {
                await WriteAtomicBytesAsync(resListPath, newResListBytes, token).ConfigureAwait(false);
                await WriteAtomicBytesAsync(clientPath, newClientBytes, token).ConfigureAwait(false);
                await WriteAtomicBytesAsync(configPath, newConfigBytes, token).ConfigureAwait(false);
            }
            catch
            {
                // Roll back any already-replaced state files so PatcherSDK is never left half-updated.
                TryRestoreStateFile(resListPath, oldResListBytes);
                TryRestoreStateFile(clientPath, oldClientBytes);
                TryRestoreStateFile(configPath, oldConfigBytes);
                throw;
            }

            ForceDeleteFile(configPath + ".tmp");
            ForceDeleteFile(resListPath + ".tmp");
            ForceDeleteFile(clientPath + ".tmp");

            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldInstaller] Wrote pw_sdk patcher state ({Count} base files, {Voice} installed voice section(s)) to {Dir}.",
                resCount, voiceSections.Count, stateDir);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldInstaller] Failed to write pw_sdk patcher state: {Msg}", ex.Message);
        }
    }

    private static byte[]? TryReadFileBytes(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task WriteAtomicBytesAsync(string targetPath, byte[] bytes, CancellationToken token)
    {
        string tempPath = $"{targetPath}.collapse-{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, token).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            ForceDeleteFile(tempPath);
        }
    }

    private static void TryRestoreStateFile(string targetPath, byte[]? previousBytes)
    {
        if (previousBytes == null) return;
        string tempPath = $"{targetPath}.rollback-{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, previousBytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            // Best-effort rollback only.
        }
        finally
        {
            ForceDeleteFile(tempPath);
        }
    }

    private static void TryWriteStateBackup(
        PerfectWorldGameConfig config,
        byte[]? oldConfigBytes,
        byte[]? oldResListBytes,
        byte[]? oldClientBytes)
    {
        if (oldConfigBytes == null && oldResListBytes == null && oldClientBytes == null)
            return;

        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) return;

            string backupsRoot = Path.Combine(
                localAppData, "CollapseLauncher", "Plugins", "PerfectWorld",
                config.EffectiveProfileKey, "StateBackups");
            string snapshotDir = Path.Combine(
                backupsRoot, $"{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..23]);
            Directory.CreateDirectory(snapshotDir);

            if (oldConfigBytes != null) File.WriteAllBytes(Path.Combine(snapshotDir, "config.xml"), oldConfigBytes);
            if (oldResListBytes != null) File.WriteAllBytes(Path.Combine(snapshotDir, "ResList.xml"), oldResListBytes);
            if (oldClientBytes != null) File.WriteAllBytes(Path.Combine(snapshotDir, "client.xml"), oldClientBytes);

            // Keep at most the latest 5 backup snapshots per profile.
            const int maxBackups = 5;
            string[] dirs = Directory.GetDirectories(backupsRoot);
            if (dirs.Length > maxBackups)
            {
                Array.Sort(dirs, StringComparer.Ordinal);
                for (int i = 0; i < dirs.Length - maxBackups; i++)
                {
                    try { Directory.Delete(dirs[i], recursive: true); } catch { /* ignore */ }
                }
            }
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogDebug(
                "[PerfectWorldInstaller] Could not write PatcherSDK state backup: {Msg}", ex.Message);
        }
    }
}
