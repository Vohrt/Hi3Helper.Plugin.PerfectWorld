using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;
using SharpHPatchZ;
using SharpHPatchZ.Header;

namespace Hi3Helper.PerfectWorld.Core.Management;

public partial class PerfectWorldGameInstaller
{
    private List<PerfectWorldPatchEntry>? _cachedPatches;
    private string? _cachedPatchesKey;

    /// <summary>Serialises lastdiff (re)fetches so concurrent callers don't each download+decode the same patch list.</summary>
    private readonly SemaphoreSlim _patchManifestLock = new(1, 1);

    // Serialises HDiffPatch applies so multi-GB paks do not contend on disk/RAM while downloads stay parallel.
    private readonly SemaphoreSlim _patchApplyLock = new(1, 1);

    internal readonly record struct ContentNode(string Md5, long Size);

    internal sealed record PatchRoute(
        ContentNode SourceNode,
        List<PerfectWorldPatchEntry> Steps,
        long NetworkBytes);

    /// <summary>
    ///     Directed HDiffPatch graph supporting Dijkstra minimum-remaining-network-bytes chain search (e.g.
    ///     <c>1.4.18 → 1.5.0 [cached preload] → 1.5.3 [hotfix]</c>).
    /// </summary>
    internal sealed class PerfectWorldPatchGraph
    {
        private readonly Dictionary<ContentNode, List<PerfectWorldPatchEntry>> _incomingByTarget = new();

        public PerfectWorldPatchGraph(IEnumerable<PerfectWorldPatchEntry> patches)
        {
            var dedup = new Dictionary<(ContentNode Old, ContentNode New), PerfectWorldPatchEntry>();
            foreach (PerfectWorldPatchEntry p in patches)
            {
                if (p.PatchSize <= 0 || p.OldSize < 0 || p.NewSize < 0) continue;
                var oldNode = new ContentNode(p.OldMd5.ToLowerInvariant(), p.OldSize);
                var newNode = new ContentNode(p.NewMd5.ToLowerInvariant(), p.NewSize);
                if (oldNode == newNode) continue;

                var key = (oldNode, newNode);
                if (!dedup.TryGetValue(key, out PerfectWorldPatchEntry? existing) || p.PatchSize < existing.PatchSize)
                    dedup[key] = p;
            }

            foreach (PerfectWorldPatchEntry p in dedup.Values)
            {
                var target = new ContentNode(p.NewMd5.ToLowerInvariant(), p.NewSize);
                if (!_incomingByTarget.TryGetValue(target, out List<PerfectWorldPatchEntry>? list))
                    _incomingByTarget[target] = list = [];
                list.Add(p);
            }
        }

        public bool HasIncomingEdges(string md5, long size) =>
            _incomingByTarget.ContainsKey(new ContentNode(md5.ToLowerInvariant(), size));

        /// <summary>
        ///     Runs reverse Dijkstra from (<paramref name="targetMd5"/>, <paramref name="targetSize"/>) to find the
        ///     patch chain starting at any node satisfying <paramref name="isAvailableSource"/> with the smallest
        ///     total <paramref name="edgeCost"/> strictly below <paramref name="maxExclusiveCost"/>.
        /// </summary>
        public PatchRoute? FindRoute(
            string targetMd5,
            long targetSize,
            Func<ContentNode, bool> isAvailableSource,
            Func<PerfectWorldPatchEntry, long> edgeCost,
            long maxExclusiveCost,
            int maxHops = 12)
        {
            var target = new ContentNode(targetMd5.ToLowerInvariant(), targetSize);
            if (!_incomingByTarget.ContainsKey(target)) return null;

            var dist = new Dictionary<ContentNode, long> { [target] = 0 };
            var nextEdge = new Dictionary<ContentNode, PerfectWorldPatchEntry>();
            var queue = new PriorityQueue<(ContentNode Node, int Depth), long>();
            queue.Enqueue((target, 0), 0);

            while (queue.TryDequeue(out var state, out long currentCost))
            {
                ContentNode current = state.Node;
                if (currentCost >= maxExclusiveCost)
                    break;

                if (dist.TryGetValue(current, out long bestKnown) && currentCost > bestKnown)
                    continue;

                if (current != target && isAvailableSource(current))
                {
                    var steps = new List<PerfectWorldPatchEntry>(state.Depth);
                    ContentNode cursor = current;
                    while (cursor != target)
                    {
                        PerfectWorldPatchEntry edge = nextEdge[cursor];
                        steps.Add(edge);
                        cursor = new ContentNode(edge.NewMd5.ToLowerInvariant(), edge.NewSize);
                    }

                    return new PatchRoute(current, steps, currentCost);
                }

                if (state.Depth >= maxHops) continue;
                if (!_incomingByTarget.TryGetValue(current, out List<PerfectWorldPatchEntry>? incoming)) continue;

                foreach (PerfectWorldPatchEntry edge in incoming)
                {
                    var prev = new ContentNode(edge.OldMd5.ToLowerInvariant(), edge.OldSize);
                    long stepCost = Math.Max(0, edgeCost(edge));
                    long candidateCost = currentCost + stepCost;
                    if (candidateCost >= maxExclusiveCost) continue;

                    if (!dist.TryGetValue(prev, out long prevBest) || candidateCost < prevBest)
                    {
                        dist[prev] = candidateCost;
                        nextEdge[prev] = edge;
                        queue.Enqueue((prev, state.Depth + 1), candidateCost);
                    }
                }
            }

            return null;
        }
    }

    private readonly struct UpdatePlan
    {
        public required PerfectWorldResEntry Entry { get; init; }
        public PatchRoute? Route { get; init; }
        public long PlannedTransferBytes { get; init; }
        public bool IsDelta => Route != null && Route.Steps.Count > 0;

        public static UpdatePlan Delta(PerfectWorldResEntry entry, PatchRoute route) =>
            new() { Entry = entry, Route = route, PlannedTransferBytes = route.NetworkBytes };

        public static UpdatePlan Full(PerfectWorldResEntry entry, long plannedTransferBytes) =>
            new() { Entry = entry, PlannedTransferBytes = plannedTransferBytes };
    }

    private Dictionary<string, (long Size, string Md5)>? TryLoadLocalResListIndex(string installPath)
        => PerfectWorldPatcherState.TryReadLocalResListIndex(installPath, Manager.Config);

    /// <summary>
    ///     Fetches and decodes the incremental <c>lastdiff</c> manifest for the active branch, preferring any
    ///     <c>lastdiff.bin</c> already extracted from <c>ResList.bin.zip</c> and anchoring its decrypted bytes
    ///     against <c>config.xml</c>'s <c>diffHash</c>.
    /// </summary>
    private Task<List<PerfectWorldPatchEntry>> GetPatchManifestAsync(PerfectWorldRemoteConfig remote,
        CancellationToken token)
        => GetPatchManifestForBranchAsync(remote, Manager.EffectiveGameResBranch, token);

    private async Task<List<PerfectWorldPatchEntry>> GetPatchManifestForBranchAsync(
        PerfectWorldRemoteConfig remote, string branch, CancellationToken token, byte[]? bundledLastDiffBin = null)
    {
        string cacheKey = $"{branch}|{remote.ResVersion}";
        if (_cachedPatches != null && _cachedPatchesKey == cacheKey)
            return _cachedPatches;

        await _patchManifestLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_cachedPatches != null && _cachedPatchesKey == cacheKey)
                return _cachedPatches;

            PerfectWorldGameConfig config = Manager.Config;

            byte[]? bin = bundledLastDiffBin;
            if (bin == null && _cachedBundledLastDiffKey == cacheKey && _cachedBundledLastDiffBin != null)
                bin = _cachedBundledLastDiffBin;

            if (bin == null)
            {
                byte[] raw = await DownloadBytesWithFallbackAsync(
                    cdn => config.BuildLastDiffUrl(cdn, branch, remote.ResVersion), token).ConfigureAwait(false);
                bin = LooksLikeZip(raw) ? ExtractZipEntry(raw, "lastdiff.bin") : raw;
            }

            byte[] xmlBytes = PatcherXml0.DecodeToBytes(bin, config.AppId);
            ValidateManifestHash(xmlBytes, remote.DiffHash, $"lastdiff.bin ({cacheKey})");
            string xml = Encoding.UTF8.GetString(xmlBytes);

            List<PerfectWorldPatchEntry> entries = PerfectWorldManifest.ParsePatchList(xml);

            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldInstaller] lastdiff {Key}: {Count} patch entries.", cacheKey, entries.Count);

            _cachedPatches = entries;
            _cachedPatchesKey = cacheKey;
            return entries;
        }
        finally
        {
            _patchManifestLock.Release();
        }
    }

    private async Task<PerfectWorldPatchGraph?> TryBuildPatchGraphAsync(CancellationToken token)
    {
        try
        {
            PerfectWorldRemoteConfig? remote = await Manager.GetRemoteConfigAsync(false, token).ConfigureAwait(false);
            if (remote == null || string.IsNullOrEmpty(remote.ResVersion))
                return null;

            List<PerfectWorldPatchEntry> patches = await GetPatchManifestAsync(remote, token).ConfigureAwait(false);
            return new PerfectWorldPatchGraph(patches);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldInstaller] Patch graph for size estimate unavailable ({Msg}); reporting full transfer sizes.",
                ex.Message);
            return null;
        }
    }

    private long? EstimateBestPatchTransferBytes(string installPath, PerfectWorldResEntry entry,
        long localSize, string? knownOldMd5, PerfectWorldPatchGraph patchGraph)
    {
        if (HasPreloadCacheFileWithSize(installPath, entry.Md5, entry.FileSize))
            return 0;

        PatchRoute? route = patchGraph.FindRoute(
            entry.Md5,
            entry.FileSize,
            isAvailableSource: node =>
            {
                if (HasPreloadCacheFileWithSize(installPath, node.Md5, node.Size))
                    return true;
                if (knownOldMd5 != null)
                    return node.Size == localSize &&
                           node.Md5.Equals(knownOldMd5, StringComparison.OrdinalIgnoreCase);
                return node.Size == localSize;
            },
            edgeCost: p => HasPreloadCacheFileWithSize(installPath, p.PatchMd5, p.PatchSize)
                ? 0
                : p.PatchSize,
            maxExclusiveCost: entry.FileSize);

        return route?.NetworkBytes;
    }

    /// <summary>
    ///     Incremental update path supporting multi-hop HDiffPatch chains (via Dijkstra shortest remaining network
    ///     bytes), verified preload cache reuse, local manifest fast planning, disk-space pre-flight checks, hybrid
    ///     pak range extraction, and full post-download/post-patch MD5 verification.
    /// </summary>
    private async Task DeltaUpdateAsync(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, CancellationToken token)
    {
        string installPath = EnsureAndGetGamePath();
        using FileStream dirLock = PerfectWorldDownloadSpace.AcquireDirectoryLock(installPath);
        PerfectWorldProcessProbe.EnsureNoGameOrLauncherRunning(installPath, Manager.Config);

        // --- Preparing: remote config + target manifest + patch graph -----------------------------------
        progressStateDelegate?.Invoke(InstallProgressState.Preparing);

        PerfectWorldRemoteConfig? remote = await Manager.GetRemoteConfigAsync(true, token).ConfigureAwait(false);
        if (remote == null || string.IsNullOrEmpty(remote.ResVersion))
            throw new IOException("Unable to obtain remote config.xml.");

        ManifestBundle bundle = await GetManifestBundleAsync(token, forceRefresh: true).ConfigureAwait(false);
        List<PerfectWorldResEntry> manifest = bundle.Files;
        List<PerfectWorldPakEntry> paks = bundle.Paks;
        if (manifest.Count == 0 && paks.Count == 0)
            throw new IOException("Manifest contained no file entries.");

        PerfectWorldPatchGraph patchGraph;
        try
        {
            List<PerfectWorldPatchEntry> patches = await GetPatchManifestAsync(remote, token).ConfigureAwait(false);
            patchGraph = new PerfectWorldPatchGraph(patches);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldInstaller] lastdiff unavailable ({Msg}); using full-file reconcile.", ex.Message);
            await ReconcileToManifestAsync(progressDelegate, progressStateDelegate, verifyHash: true, token,
                lockHeld: true).ConfigureAwait(false);
            return;
        }

        Dictionary<string, (long Size, string Md5)>? localIndex = TryLoadLocalResListIndex(installPath);

        // --- Verify: classify each manifest entry (up-to-date / delta route / full) ---------------------
        PerfectWorldLauncherManifest launcherManifest =
            await GetLauncherManifestAsync(token).ConfigureAwait(false);

        int verifyTotalCount = manifest.Count + paks.Sum(p => p.Files.Count) + launcherManifest.Files.Count;
        BeginVerifyPhase(verifyTotalCount, progressDelegate, progressStateDelegate);

        int verifiedCount = 0;
        void ReportVerified(int delta) =>
            ReportProgress(0, Interlocked.Add(ref verifiedCount, delta), progressDelegate, force: false);

        var plans = new ConcurrentBag<UpdatePlan>();
        await Parallel.ForEachAsync(manifest,
            new ParallelOptions { MaxDegreeOfParallelism = VerifyParallelism, CancellationToken = token },
            async (entry, ct) =>
            {
                try
                {
                    string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);

                    bool exists = File.Exists(localPath);
                    long localSize = exists ? new FileInfo(localPath).Length : -1;

                    // Fast path: unchanged file whose size AND local PatcherSDK ResList.xml agree with target.
                    if (exists && localSize == entry.FileSize)
                    {
                        if (localIndex != null &&
                            localIndex.TryGetValue(entry.Filename, out var oldRec) &&
                            oldRec.Size == entry.FileSize &&
                            oldRec.Md5.Equals(entry.Md5, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }

                        if (await CheckMd5Async(localPath, entry.Md5, ct).ConfigureAwait(false))
                        {
                            return; // already at target
                        }
                    }

                    // If the target full file is already cached from preload, skip delta entirely.
                    if (HasPreloadCacheFileWithSize(installPath, entry.Md5, entry.FileSize))
                    {
                        plans.Add(UpdatePlan.Full(entry, plannedTransferBytes: 0));
                        return;
                    }

                    // Search multi-hop patch route when incoming patches exist for this target.
                    if (patchGraph.HasIncomingEdges(entry.Md5, entry.FileSize))
                    {
                        string? verifiedLocalMd5 = null;
                        if (exists)
                        {
                            // If local ResList.xml predicts the old MD5 and a cheaper route exists from it, verify
                            // only when needed (still cryptographically confirming source MD5 before patching).
                            if (localIndex != null &&
                                localIndex.TryGetValue(entry.Filename, out var prior) &&
                                prior.Size == localSize &&
                                await CheckMd5Async(localPath, prior.Md5, ct).ConfigureAwait(false))
                            {
                                verifiedLocalMd5 = prior.Md5.ToLowerInvariant();
                            }
                            else
                            {
                                verifiedLocalMd5 = await ComputeMd5Async(localPath, ct).ConfigureAwait(false);
                            }
                        }

                        PatchRoute? route = patchGraph.FindRoute(
                            entry.Md5,
                            entry.FileSize,
                            isAvailableSource: node =>
                                HasPreloadCacheFileWithSize(installPath, node.Md5, node.Size) ||
                                (verifiedLocalMd5 != null &&
                                 node.Size == localSize &&
                                 node.Md5.Equals(verifiedLocalMd5, StringComparison.OrdinalIgnoreCase)),
                            edgeCost: p => HasPreloadCacheFileWithSize(installPath, p.PatchMd5, p.PatchSize)
                                ? 0
                                : p.PatchSize,
                            maxExclusiveCost: entry.FileSize);

                        if (route != null && route.Steps.Count > 0)
                        {
                            plans.Add(UpdatePlan.Delta(entry, route));
                            return;
                        }
                    }

                    long resumable = GetValidTempResumableBytes(localPath + ".tmp", entry.Md5, entry.FileSize);
                    plans.Add(UpdatePlan.Full(entry, Math.Max(0, entry.FileSize - resumable)));
                }
                finally
                {
                    ReportVerified(1);
                }
            }).ConfigureAwait(false);

        List<UpdatePlan> planList = plans.ToList();
        int upToDate = manifest.Count - planList.Count;
        long totalTransfer = planList.Sum(p => p.PlannedTransferBytes);

        // Classify packed (pak) archives with hybrid range-fetch detection.
        var pakWorkItems = new ConcurrentBag<PakWorkItem>();
        await Parallel.ForEachAsync(paks,
            new ParallelOptions { MaxDegreeOfParallelism = VerifyParallelism, CancellationToken = token },
            async (pak, ct) =>
            {
                List<PerfectWorldPakFile> missing =
                    await GetMissingPakEntriesAsync(pak, installPath, verifyHash: true, ct).ConfigureAwait(false);
                if (missing.Count > 0)
                    pakWorkItems.Add(CreatePakWorkItem(pak, missing));

                ReportVerified(pak.Files.Count);
            }).ConfigureAwait(false);

        List<PakWorkItem> pakList = pakWorkItems.ToList();
        int pakFilesTotal = paks.Sum(p => p.Files.Count);
        int pakFilesToUpdate = pakList.Sum(w => w.ReportedFileCount);
        long pakTransfer = pakList.Sum(w => w.PlannedTransferBytes);

        LauncherPlan launcherPlan =
            await PrepareLauncherPlanAsync(installPath, token,
                launcherManifest, () => ReportVerified(1)).ConfigureAwait(false);

        // Pre-flight disk-space check before transferring or patching any bytes.
        var spaceReqs = new List<PerfectWorldDownloadSpace.SpaceRequirement>(
            planList.Count + pakList.Count + launcherPlan.ToDownload.Count);
        foreach (UpdatePlan plan in planList)
        {
            string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, plan.Entry.Filename);
            long existingSize = File.Exists(localPath) ? new FileInfo(localPath).Length : 0;
            if (plan.IsDelta)
            {
                long maxStepPatch = plan.Route!.Steps.Max(s =>
                    HasPreloadCacheFileWithSize(installPath, s.PatchMd5, s.PatchSize) ? 0 : s.PatchSize);
                long maxStepOutput = plan.Route.Steps.Max(s => s.NewSize);
                // Peak extra disk during HDiffPatch apply: patch blob + output file, then both patch & old file freed.
                long additional = maxStepPatch + maxStepOutput;
                long reclaimed = maxStepPatch + existingSize + (maxStepOutput - plan.Entry.FileSize);
                spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(additional, Math.Max(0, reclaimed)));
            }
            else
            {
                spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(plan.PlannedTransferBytes, existingSize));
            }
        }

        foreach (PakWorkItem pakWork in pakList)
        {
            long missingBytes = pakWork.MissingFiles.Sum(f => f.Size);
            long additional = pakWork.UseRangeFetch ? missingBytes : pakWork.Pak.FileSize + missingBytes;
            long reclaimed = pakWork.UseRangeFetch ? 0 : pakWork.Pak.FileSize;
            spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(additional, reclaimed));
        }

        foreach (PerfectWorldLauncherFile lf in launcherPlan.ToDownload)
            spaceReqs.Add(new PerfectWorldDownloadSpace.SpaceRequirement(lf.ZipSize + lf.Size, lf.ZipSize));

        PerfectWorldDownloadSpace.EnsureSufficientDiskSpace(installPath, spaceReqs);

        totalTransfer += pakTransfer + launcherPlan.ToDownloadZipBytes;
        int totalCount = manifest.Count + pakFilesTotal + launcherPlan.TotalCount;
        int upToDateTotalCount = upToDate + (pakFilesTotal - pakFilesToUpdate) + launcherPlan.ExistingCount;

        int deltaCount = planList.Count(p => p.IsDelta);
        int multiHopCount = planList.Count(p => p.IsDelta && p.Route!.Steps.Count > 1);
        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldInstaller] Update {Version}: {UpToDate} up-to-date, {Delta} delta ({MultiHop} multi-hop), {Full} full, {Paks} paks ({Bytes} bytes).",
            remote.ResVersion, upToDate, deltaCount, multiHopCount, planList.Count - deltaCount, pakList.Count, totalTransfer);

        ReportProgress(0, verifyTotalCount, progressDelegate, force: true);

        // --- Update: download patches/files and apply ---------------------------------------------------
        lock (_reportLock)
        {
            _progress = new InstallProgress
            {
                TotalBytesToDownload = totalTransfer,
                DownloadedBytes      = 0,
                TotalCountToDownload = totalCount,
                DownloadedCount      = upToDateTotalCount,
                TotalStateToComplete = totalCount,
                StateCount           = upToDateTotalCount
            };
            _lastReportTick      = 0;
            _activeStateDelegate = progressStateDelegate;
            _activeReportState   = InstallProgressState.Updating;
        }

        ReportProgress(0, upToDateTotalCount, progressDelegate, force: true);

        long downloadedBytes = 0;
        int downloadedCount = upToDateTotalCount;

        void AddToTotal(long extra)
        {
            if (extra <= 0) return;
            lock (_reportLock) _progress.TotalBytesToDownload += extra;
        }

        await Parallel.ForEachAsync(planList,
            new ParallelOptions { MaxDegreeOfParallelism = DownloadParallelism, CancellationToken = token },
            async (plan, ct) =>
            {
                string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, plan.Entry.Filename);
                string? dir = Path.GetDirectoryName(localPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                void Report(long delta)
                {
                    long nb = Interlocked.Add(ref downloadedBytes, delta);
                    ReportProgress(nb, Volatile.Read(ref downloadedCount), progressDelegate, force: false);
                }

                bool done = false;
                if (plan.IsDelta)
                {
                    try
                    {
                        await ApplyDeltaRouteAsync(installPath, plan.Entry, plan.Route!, localPath, ct, Report)
                            .ConfigureAwait(false);
                        done = true;
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
                    {
                        SharedStatic.InstanceLogger.LogWarning(
                            "[PerfectWorldInstaller] Delta route ({Steps} step(s)) failed for {File} ({Msg}); falling back to full download.",
                            plan.Route!.Steps.Count, plan.Entry.Filename, ex.Message);
                        AddToTotal(plan.Entry.FileSize - plan.PlannedTransferBytes);
                    }
                }

                if (!done)
                    await DownloadFullAsync(installPath, plan.Entry, localPath, ct, Report).ConfigureAwait(false);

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

        // --- Completion ---------------------------------------------------------------------------------
        ReportProgress(Volatile.Read(ref downloadedBytes), totalCount, progressDelegate, force: true);

        await WritePatcherStateAsync(installPath, remote, bundle, token).ConfigureAwait(false);

        Manager.WriteInstalledResVersion(remote.ResVersion);
        Manager.ClearLauncherHasUpdate();

        // Remove consumed preload cache once the update lands (unless a strictly newer preload is already open).
        if (!remote.HasActivePreRelease)
            CleanupPreloadCache(installPath);

        progressStateDelegate?.Invoke(InstallProgressState.Completed);

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldInstaller] Incremental update to {Version} complete ({Count} files, {Delta} via delta, {MultiHop} multi-hop, {Paks} paks, launcher {Launcher} files).",
            remote.ResVersion, totalCount, deltaCount, multiHopCount, pakList.Count, launcherPlan.TotalCount);
    }

    /// <summary>
    ///     Applies a 1-to-N hop HDiffPatch <paramref name="route"/>, reusing verified preload cache blobs when
    ///     available, verifying every patch blob and intermediate/final output MD5, and atomically replacing
    ///     <paramref name="localPath"/> only after the final target passes verification.
    /// </summary>
    private async Task ApplyDeltaRouteAsync(string installPath, PerfectWorldResEntry entry, PatchRoute route,
        string localPath, CancellationToken token, Action<long> onProgress)
    {
        var tempOutputs = new List<string>(route.Steps.Count);
        var tempPatches = new List<string>(route.Steps.Count);

        try
        {
            // Determine initial source file: verified preload intermediate if available, else local file.
            string currentInput = localPath;
            string preloadSource = GetPreloadCachePath(installPath, route.SourceNode.Md5, route.SourceNode.Size);
            if (File.Exists(preloadSource) &&
                new FileInfo(preloadSource).Length == route.SourceNode.Size &&
                await CheckMd5Async(preloadSource, route.SourceNode.Md5, token).ConfigureAwait(false))
            {
                currentInput = preloadSource;
            }
            else if (!File.Exists(localPath) ||
                     new FileInfo(localPath).Length != route.SourceNode.Size ||
                     !await CheckMd5Async(localPath, route.SourceNode.Md5, token).ConfigureAwait(false))
            {
                throw new IOException($"Delta source verification failed for {entry.Filename}.");
            }

            string? previousIntermediate = null;

            for (int stepIdx = 0; stepIdx < route.Steps.Count; stepIdx++)
            {
                token.ThrowIfCancellationRequested();
                PerfectWorldPatchEntry step = route.Steps[stepIdx];

                string patchPath;
                string cachedPatch = GetPreloadCachePath(installPath, step.PatchMd5, step.PatchSize);
                if (File.Exists(cachedPatch) &&
                    new FileInfo(cachedPatch).Length == step.PatchSize &&
                    await CheckMd5Async(cachedPatch, step.PatchMd5, token).ConfigureAwait(false))
                {
                    patchPath = cachedPatch;
                }
                else
                {
                    patchPath = $"{localPath}.hpatch.{stepIdx}";
                    tempPatches.Add(patchPath);

                    await DownloadContentFileAsync(step.PatchMd5, step.PatchSize, patchPath, token, onProgress)
                        .ConfigureAwait(false);

                    if (!await CheckMd5Async(patchPath, step.PatchMd5, token).ConfigureAwait(false))
                        throw new IOException($"Patch blob MD5 mismatch for {entry.Filename} (step {stepIdx + 1}).");
                }

                string outputPath = $"{localPath}.hnew.{stepIdx}";
                tempOutputs.Add(outputPath);
                ForceDeleteFile(outputPath);

                string inputForStep = currentInput;
                await _patchApplyLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await Task.Run(() =>
                    {
                        using HDiffInfo info = HPatch.CreateInstance(patchPath);
                        PatchResult result = HPatch.Patch(info,
                                                          patchPath,
                                                          inputForStep,
                                                          outputPath,
                                                          PatchOptions.Default,
                                                          progressCallback: null,
                                                          token);

                        if (result.Exception is { } patchFailure)
                        {
                            throw new IOException(
                                $"HDiff patch failed for {entry.Filename} (step {stepIdx + 1}/{route.Steps.Count}): {patchFailure.Message}",
                                patchFailure);
                        }
                    }, token).ConfigureAwait(false);
                }
                finally
                {
                    _patchApplyLock.Release();
                }

                if (!File.Exists(outputPath) || new FileInfo(outputPath).Length != step.NewSize)
                    throw new IOException($"Patched size mismatch for {entry.Filename} (step {stepIdx + 1}).");
                if (!await CheckMd5Async(outputPath, step.NewMd5, token).ConfigureAwait(false))
                    throw new IOException($"Patched MD5 mismatch for {entry.Filename} (step {stepIdx + 1}).");

                // Immediately discard previous intermediate & non-cached patch blob to bound peak disk usage.
                if (previousIntermediate != null)
                    ForceDeleteFile(previousIntermediate);
                if (tempPatches.Contains(patchPath))
                    DeleteTempFileWithIdentity(patchPath);

                previousIntermediate = outputPath;
                currentInput = outputPath;
            }

            if (new FileInfo(currentInput).Length != entry.FileSize ||
                !await CheckMd5Async(currentInput, entry.Md5, token).ConfigureAwait(false))
            {
                throw new IOException($"Final patched output verification failed for {entry.Filename}.");
            }

            ForceDeleteFile(localPath);
            File.Move(currentInput, localPath);
        }
        finally
        {
            foreach (string p in tempPatches) DeleteTempFileWithIdentity(p);
            foreach (string o in tempOutputs) ForceDeleteFile(o);
        }
    }

    /// <summary>
    ///     Places the full target file into <paramref name="localPath"/>, reusing a verified preload cache copy when
    ///     present and otherwise downloading from CDN with full MD5 verification.
    /// </summary>
    private async Task DownloadFullAsync(string installPath, PerfectWorldResEntry entry, string localPath,
        CancellationToken token, Action<long> onProgress)
    {
        string cachedFull = GetPreloadCachePath(installPath, entry.Md5, entry.FileSize);
        if (File.Exists(cachedFull) &&
            new FileInfo(cachedFull).Length == entry.FileSize &&
            await CheckMd5Async(cachedFull, entry.Md5, token).ConfigureAwait(false))
        {
            ForceDeleteFile(localPath);
            File.Move(cachedFull, localPath);
            return;
        }

        string tempPath = localPath + ".tmp";
        try
        {
            await DownloadContentFileAsync(entry.Md5, entry.FileSize, tempPath, token, onProgress)
                .ConfigureAwait(false);

            if (!await CheckMd5Async(tempPath, entry.Md5, token).ConfigureAwait(false))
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
    }

    private static bool LooksLikeZip(byte[] data) =>
        data.Length >= 2 && data[0] == (byte)'P' && data[1] == (byte)'K';
}
