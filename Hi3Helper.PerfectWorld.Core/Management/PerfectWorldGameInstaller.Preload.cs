using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

public partial class PerfectWorldGameInstaller
{
    /// <summary>
    ///     Install-relative content-addressed cache root for pre-downloaded blobs
    ///     (<c>.perfectworld_preload/&lt;AppId&gt;/&lt;md5&gt;.&lt;size&gt;</c>).
    /// </summary>
    internal const string PreloadCacheRootDirName = ".perfectworld_preload";

    private static readonly TimeSpan PreloadPlanCacheTtl = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _preloadPlanLock = new(1, 1);
    private PreloadPlan? _cachedPreloadPlan;
    private string? _cachedPreloadPlanKey;
    private long _cachedPreloadPlanTick;

    internal sealed record PreloadBlobItem(string Md5, long Size, string Label);

    private sealed record PreloadPlan(
        string PreloadBranch,
        string PreloadVersion,
        List<PreloadBlobItem> Items);

    /// <summary>Returns the safe content-addressed preload cache path for a blob.</summary>
    internal string GetPreloadCachePath(string installPath, string md5, long size)
    {
        string normalizedMd5 = md5.ToLowerInvariant();
        string fileName = normalizedMd5 + "." + size.ToString(CultureInfo.InvariantCulture);
        return PerfectWorldDownloadSpace.ResolveSafePath(
            installPath, $"{PreloadCacheRootDirName}/{Manager.Config.AppId}/{fileName}");
    }

    internal bool HasPreloadCacheFileWithSize(string installPath, string md5, long size)
    {
        if (size <= 0 || string.IsNullOrEmpty(md5)) return false;
        try
        {
            string path = GetPreloadCachePath(installPath, md5, size);
            return File.Exists(path) && new FileInfo(path).Length == size;
        }
        catch
        {
            return false;
        }
    }

    internal void CleanupPreloadCache(string installPath)
    {
        try
        {
            string appCacheDir = PerfectWorldDownloadSpace.ResolveSafePath(
                installPath, $"{PreloadCacheRootDirName}/{Manager.Config.AppId}");
            if (Directory.Exists(appCacheDir))
                Directory.Delete(appCacheDir, recursive: true);

            string rootDir = Path.Combine(installPath, PreloadCacheRootDirName);
            if (Directory.Exists(rootDir) && !Directory.EnumerateFileSystemEntries(rootDir).Any())
                Directory.Delete(rootDir, recursive: false);
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldInstaller] Could not clean up preload cache: {Msg}", ex.Message);
        }
    }

    private async Task<PreloadPlan?> TryBuildPreloadPlanAsync(string installPath, bool forceRefresh,
        CancellationToken token)
    {
        PerfectWorldRemoteConfig? liveRemote =
            await Manager.GetRemoteConfigAsync(forceRefresh, token).ConfigureAwait(false);
        if (liveRemote == null || !liveRemote.HasActivePreRelease)
            return null;

        if (!GameVersion.TryParse(liveRemote.ResVersion, out GameVersion liveVer) ||
            !GameVersion.TryParse(liveRemote.PreReleaseVersion, out GameVersion preVer) ||
            preVer <= liveVer)
        {
            return null;
        }

        string preloadBranch = liveRemote.PreReleaseBranch;
        string[] keepMarkers = ResolveEffectiveDeferredKeepMarkers(installPath);
        string cacheKey = $"{installPath}|{preloadBranch}|{liveRemote.PreReleaseVersion}|{string.Join(',', keepMarkers)}";

        if (!forceRefresh &&
            _cachedPreloadPlan is { } fast &&
            _cachedPreloadPlanKey == cacheKey &&
            Environment.TickCount64 - Volatile.Read(ref _cachedPreloadPlanTick) < PreloadPlanCacheTtl.TotalMilliseconds)
        {
            return fast;
        }

        await _preloadPlanLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                _cachedPreloadPlan is { } cached &&
                _cachedPreloadPlanKey == cacheKey &&
                Environment.TickCount64 - Volatile.Read(ref _cachedPreloadPlanTick) < PreloadPlanCacheTtl.TotalMilliseconds)
            {
                return cached;
            }

            PerfectWorldRemoteConfig? preRemote =
                await Manager.FetchRemoteConfigForBranchAsync(preloadBranch, token).ConfigureAwait(false);
            if (preRemote == null || string.IsNullOrEmpty(preRemote.ResVersion))
                return null;

            (ManifestBundle preBundle, _, byte[]? bundledLastDiff) =
                await FetchAndDecodeManifestForBranchAsync(preloadBranch, preRemote, keepMarkers, token)
                    .ConfigureAwait(false);

            PerfectWorldPatchGraph? patchGraph = null;
            try
            {
                List<PerfectWorldPatchEntry> patches = await GetPatchManifestForBranchAsync(
                    preRemote, preloadBranch, token, bundledLastDiff).ConfigureAwait(false);
                patchGraph = new PerfectWorldPatchGraph(patches);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldInstaller] Preload lastdiff unavailable for {Branch}/{Version} ({Msg}); planning full preload blobs.",
                    preloadBranch, preRemote.ResVersion, ex.Message);
            }

            Dictionary<string, (long Size, string Md5)>? localIndex = TryLoadLocalResListIndex(installPath);

            var uniqueItems = new Dictionary<string, PreloadBlobItem>(StringComparer.OrdinalIgnoreCase);

            void AddItem(string md5, long size, string label)
            {
                if (size <= 0 || string.IsNullOrEmpty(md5)) return;
                string key = $"{md5.ToLowerInvariant()}.{size.ToString(CultureInfo.InvariantCulture)}";
                uniqueItems.TryAdd(key, new PreloadBlobItem(md5.ToLowerInvariant(), size, label));
            }

            foreach (PerfectWorldResEntry entry in preBundle.Files)
            {
                token.ThrowIfCancellationRequested();
                string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);
                bool exists = File.Exists(localPath);
                long localSize = exists ? new FileInfo(localPath).Length : -1;

                // Already identical to preload target (local file + local manifest agree).
                if (exists && localSize == entry.FileSize &&
                    localIndex != null &&
                    localIndex.TryGetValue(entry.Filename, out var oldRec) &&
                    oldRec.Size == entry.FileSize &&
                    oldRec.Md5.Equals(entry.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // If no local manifest exists, still skip when size matches and no incoming patch targets this file.
                if (exists && localSize == entry.FileSize && localIndex == null &&
                    (patchGraph == null || !patchGraph.HasIncomingEdges(entry.Md5, entry.FileSize)))
                {
                    continue;
                }

                if (exists && patchGraph != null)
                {
                    string? knownOldMd5 = localIndex != null &&
                                          localIndex.TryGetValue(entry.Filename, out var prior) &&
                                          prior.Size == localSize
                        ? prior.Md5
                        : null;

                    PatchRoute? route = patchGraph.FindRoute(
                        entry.Md5,
                        entry.FileSize,
                        isAvailableSource: node =>
                            knownOldMd5 != null
                                ? node.Size == localSize &&
                                  node.Md5.Equals(knownOldMd5, StringComparison.OrdinalIgnoreCase)
                                : node.Size == localSize,
                        edgeCost: p => HasPreloadCacheFileWithSize(installPath, p.PatchMd5, p.PatchSize)
                            ? 0
                            : p.PatchSize,
                        maxExclusiveCost: entry.FileSize);

                    if (route != null && route.Steps.Count > 0)
                    {
                        foreach (PerfectWorldPatchEntry step in route.Steps)
                            AddItem(step.PatchMd5, step.PatchSize, $"{entry.Filename} (patch)");
                        continue;
                    }
                }

                AddItem(entry.Md5, entry.FileSize, entry.Filename);
            }

            foreach (PerfectWorldPakEntry pak in preBundle.Paks)
            {
                if (!await IsPakCompleteAsync(pak, installPath, verifyHash: false, token).ConfigureAwait(false))
                    AddItem(pak.Md5, pak.FileSize, $"pak:{pak.Md5}");
            }

            var plan = new PreloadPlan(preloadBranch, preRemote.ResVersion, uniqueItems.Values.ToList());
            _cachedPreloadPlan = plan;
            _cachedPreloadPlanKey = cacheKey;
            Volatile.Write(ref _cachedPreloadPlanTick, Environment.TickCount64);

            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldInstaller] Preload plan {Branch}/{Version}: {Count} blobs ({Bytes} bytes).",
                preloadBranch, preRemote.ResVersion, plan.Items.Count, plan.Items.Sum(i => i.Size));
            return plan;
        }
        finally
        {
            _preloadPlanLock.Release();
        }
    }

    private async Task<long> GetPreloadSizeAsync(bool downloadedOnly, CancellationToken token)
    {
        GameManager.GetGamePath(out string? installPath);
        if (string.IsNullOrEmpty(installPath)) return 0;

        PreloadPlan? plan = await TryBuildPreloadPlanAsync(installPath, forceRefresh: false, token)
            .ConfigureAwait(false);
        if (plan == null || plan.Items.Count == 0) return 0;

        if (!downloadedOnly)
            return plan.Items.Sum(i => i.Size);

        long downloaded = 0;
        foreach (PreloadBlobItem item in plan.Items)
        {
            string cachePath = GetPreloadCachePath(installPath, item.Md5, item.Size);
            if (File.Exists(cachePath) && new FileInfo(cachePath).Length == item.Size)
                downloaded += item.Size;
            else
                downloaded += GetValidTempResumableBytes(cachePath + ".tmp", item.Md5, item.Size);
        }

        return downloaded;
    }

    /// <summary>
    ///     Downloads all required preload blobs into the content-addressed <c>.perfectworld_preload/&lt;AppId&gt;/</c>
    ///     cache with full post-download MD5 verification. Never modifies live installed game files or local
    ///     <c>PatcherSDK</c> state.
    /// </summary>
    private async Task RunPreloadAsync(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, CancellationToken token)
    {
        string installPath = EnsureAndGetGamePath();
        using FileStream dirLock = PerfectWorldDownloadSpace.AcquireDirectoryLock(installPath);

        progressStateDelegate?.Invoke(InstallProgressState.Preparing);

        PreloadPlan? plan = await TryBuildPreloadPlanAsync(installPath, forceRefresh: true, token)
            .ConfigureAwait(false);
        if (plan == null || plan.Items.Count == 0)
        {
            progressStateDelegate?.Invoke(InstallProgressState.Completed);
            return;
        }

        BeginVerifyPhase(plan.Items.Count, progressDelegate, progressStateDelegate);

        int verifiedCount = 0;
        var toDownload = new ConcurrentBag<PreloadBlobItem>();
        long existingBytes = 0;
        int existingCount = 0;

        await Parallel.ForEachAsync(plan.Items,
            new ParallelOptions { MaxDegreeOfParallelism = VerifyParallelism, CancellationToken = token },
            async (item, ct) =>
            {
                string cachePath = GetPreloadCachePath(installPath, item.Md5, item.Size);
                bool ok = File.Exists(cachePath) &&
                          new FileInfo(cachePath).Length == item.Size &&
                          await CheckMd5Async(cachePath, item.Md5, ct).ConfigureAwait(false);
                if (ok)
                {
                    Interlocked.Add(ref existingBytes, item.Size);
                    Interlocked.Increment(ref existingCount);
                }
                else
                {
                    if (File.Exists(cachePath)) ForceDeleteFile(cachePath);
                    toDownload.Add(item);
                }

                ReportProgress(0, Interlocked.Increment(ref verifiedCount), progressDelegate, force: false);
            }).ConfigureAwait(false);

        ReportProgress(0, plan.Items.Count, progressDelegate, force: true);

        List<PreloadBlobItem> missingList = toDownload.ToList();
        var spaceReqs = new List<PerfectWorldDownloadSpace.SpaceRequirement>(missingList.Count);
        foreach (PreloadBlobItem item in missingList)
        {
            string cachePath = GetPreloadCachePath(installPath, item.Md5, item.Size);
            long resumable = GetValidTempResumableBytes(cachePath + ".tmp", item.Md5, item.Size);
            spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(Math.Max(0, item.Size - resumable), 0));
        }

        PerfectWorldDownloadSpace.EnsureSufficientDiskSpace(installPath, spaceReqs);

        long totalBytes = plan.Items.Sum(i => i.Size);
        int totalCount = plan.Items.Count;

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
            _activeReportState   = InstallProgressState.Download;
        }

        ReportProgress(existingBytes, existingCount, progressDelegate, force: true);

        long downloadedBytes = existingBytes;
        int downloadedCount = existingCount;

        await Parallel.ForEachAsync(missingList,
            new ParallelOptions { MaxDegreeOfParallelism = DownloadParallelism, CancellationToken = token },
            async (item, ct) =>
            {
                string cachePath = GetPreloadCachePath(installPath, item.Md5, item.Size);
                string? dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string tempPath = cachePath + ".tmp";
                try
                {
                    await DownloadContentFileFromBranchAsync(plan.PreloadBranch, item.Md5, item.Size, tempPath, ct, delta =>
                    {
                        long nb = Interlocked.Add(ref downloadedBytes, delta);
                        ReportProgress(nb, Volatile.Read(ref downloadedCount), progressDelegate, force: false);
                    }).ConfigureAwait(false);

                    if (!await CheckMd5Async(tempPath, item.Md5, ct).ConfigureAwait(false))
                    {
                        DeleteTempFileWithIdentity(tempPath);
                        throw new IOException($"Preload MD5 mismatch for {item.Label} ({item.Md5}).");
                    }

                    ForceDeleteFile(cachePath);
                    File.Move(tempPath, cachePath);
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

        ReportProgress(totalBytes, totalCount, progressDelegate, force: true);
        progressStateDelegate?.Invoke(InstallProgressState.Completed);

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldInstaller] Preload for {Branch}/{Version} complete ({Count} blobs, {Bytes} bytes).",
            plan.PreloadBranch, plan.PreloadVersion, totalCount, totalBytes);
    }
}
