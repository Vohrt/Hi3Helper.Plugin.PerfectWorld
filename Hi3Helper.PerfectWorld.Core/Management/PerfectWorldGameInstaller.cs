using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     <see cref="IGameInstaller"/> implementation for Perfect World pw_sdk titles. Downloads the
///     content-addressed game resources described by the decrypted <c>ResList</c> manifest.
/// </summary>
[GeneratedComClass]
public partial class PerfectWorldGameInstaller : GameInstallerBase
{
    private const int DownloadParallelism = 4;
    private const int VerifyParallelism = 8;
    private const int BufferSize = 1 << 20; // 1 MiB
    private const string TempIdentitySuffix = ".identity";

    private readonly HttpClient _downloadHttpClient;
    private long _lastPerFileReportTick;

    public PerfectWorldGameInstaller(IGameManager? gameManager) : base(gameManager)
    {
        _downloadHttpClient = new PluginHttpClientBuilder()
            .SetAllowedDecompression(DecompressionMethods.None)
            .AllowRedirections()
            .AllowUntrustedCert()
            .AllowCookies()
            .Create();
    }

    private PerfectWorldGameManager Manager =>
        GameManager as PerfectWorldGameManager ??
        throw new InvalidOperationException("GameManager is not a PerfectWorldGameManager.");

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        return await Manager.InitAsyncInner(true, token).ConfigureAwait(false);
    }

    protected override async Task<long> GetGameSizeAsyncInner(GameInstallerKind gameInstallerKind,
        CancellationToken token)
    {
        if (gameInstallerKind == GameInstallerKind.Preload)
            return await GetPreloadSizeAsync(downloadedOnly: false, token).ConfigureAwait(false);

        // Return the manifest total (sum of every content-addressed file plus pak blob). This is the honest
        // installed size and, crucially, is derived from the SAME manifest as GetGameDownloadedSizeAsyncInner so
        // the host's "remaining = total - downloaded" is internally consistent and can never go negative. (The
        // vendor config.xml <ResSize> omits newly added sections such as pakchunk101, which previously skewed it.)
        ManifestBundle bundle = await GetManifestBundleAsync(token).ConfigureAwait(false);

        long total = 0;
        foreach (PerfectWorldResEntry entry in bundle.Files)
            total += entry.FileSize;
        foreach (PerfectWorldPakEntry pak in bundle.Paks)
            total += pak.FileSize;

        return total;
    }

    protected override async Task<long> GetGameDownloadedSizeAsyncInner(GameInstallerKind gameInstallerKind,
        CancellationToken token)
    {
        if (gameInstallerKind == GameInstallerKind.Preload)
            return await GetPreloadSizeAsync(downloadedOnly: true, token).ConfigureAwait(false);

        string installPath = EnsureAndGetGamePath();
        ManifestBundle bundle = await GetManifestBundleAsync(token).ConfigureAwait(false);

        // For an update, the host displays (GetGameSize - GetGameDownloadedSize) as the amount left to transfer.
        // Credit both HDiffPatch deltas (including multi-hop preload chains) and valid resumable .tmp files so the
        // displayed download size accurately reflects what StartUpdateAsync actually transfers.
        PerfectWorldPatchGraph? patchGraph =
            gameInstallerKind == GameInstallerKind.Update
                ? await TryBuildPatchGraphAsync(token).ConfigureAwait(false)
                : null;
        Dictionary<string, (long Size, string Md5)>? localIndex =
            gameInstallerKind == GameInstallerKind.Update
                ? TryLoadLocalResListIndex(installPath)
                : null;

        long downloaded = 0;

        foreach (PerfectWorldResEntry entry in bundle.Files)
        {
            string localPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, entry.Filename);
            if (!File.Exists(localPath))
            {
                downloaded += GetValidTempResumableBytes(localPath + ".tmp", entry.Md5, entry.FileSize);
                continue;
            }

            long localSize = new FileInfo(localPath).Length;
            if (localSize == entry.FileSize &&
                (localIndex == null ||
                 !localIndex.TryGetValue(entry.Filename, out var oldInfo) ||
                 (oldInfo.Size == entry.FileSize &&
                  oldInfo.Md5.Equals(entry.Md5, StringComparison.OrdinalIgnoreCase))))
            {
                // Size already matches the target revision (and local manifest, when present, agrees): treat as present.
                downloaded += entry.FileSize;
                continue;
            }

            if (patchGraph != null)
            {
                string? knownOldMd5 = localIndex != null &&
                                      localIndex.TryGetValue(entry.Filename, out var prior) &&
                                      prior.Size == localSize
                    ? prior.Md5
                    : null;

                long? transferBytes = EstimateBestPatchTransferBytes(
                    installPath, entry, localSize, knownOldMd5, patchGraph);
                if (transferBytes.HasValue && transferBytes.Value < entry.FileSize)
                {
                    downloaded += entry.FileSize - transferBytes.Value;
                    continue;
                }
            }

            // Full-download fallback: credit any verified preload cache or valid resumable .tmp prefix.
            string preloadFull = GetPreloadCachePath(installPath, entry.Md5, entry.FileSize);
            if (File.Exists(preloadFull) && new FileInfo(preloadFull).Length == entry.FileSize)
                downloaded += entry.FileSize;
            else
                downloaded += GetValidTempResumableBytes(localPath + ".tmp", entry.Md5, entry.FileSize);
        }

        foreach (PerfectWorldPakEntry pak in bundle.Paks)
        {
            if (await IsPakCompleteAsync(pak, installPath, verifyHash: false, token).ConfigureAwait(false))
                downloaded += pak.FileSize;
        }

        return downloaded;
    }

    protected override Task StartInstallAsyncInner(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, CancellationToken token)
    {
        return ReconcileToManifestAsync(progressDelegate, progressStateDelegate, verifyHash: false, token);
    }

    protected override Task StartUpdateAsyncInner(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, CancellationToken token)
    {
        // Prefer HDiffPatch block-level deltas (download a small binary patch and apply it locally); any file that
        // has no usable patch — or whose patch fails — transparently falls back to a full content-addressed download.
        return DeltaUpdateAsync(progressDelegate, progressStateDelegate, token);
    }

    protected override Task StartPreloadAsyncInner(InstallProgressDelegate? progressDelegate,
        InstallProgressStateDelegate? progressStateDelegate, CancellationToken token)
    {
        return RunPreloadAsync(progressDelegate, progressStateDelegate, token);
    }

    protected override Task UninstallAsyncInner(CancellationToken token)
    {
        GameManager.GetGamePath(out string? installPath);
        if (string.IsNullOrEmpty(installPath)) return Task.CompletedTask;

        try
        {
            PerfectWorldProcessProbe.EnsureNoGameOrLauncherRunning(installPath, Manager.Config);

            string clientDir = Path.Combine(installPath, Manager.Config.ContentRootDirName);
            if (Directory.Exists(clientDir)) Directory.Delete(clientDir, true);

            string launcherDir = Path.Combine(installPath, LauncherRootDirName);
            if (Directory.Exists(launcherDir)) Directory.Delete(launcherDir, true);

            string pakStagingDir = Path.Combine(installPath, PakStagingDirName);
            if (Directory.Exists(pakStagingDir)) Directory.Delete(pakStagingDir, true);

            string preloadDir = Path.Combine(installPath, PreloadCacheRootDirName);
            if (Directory.Exists(preloadDir)) Directory.Delete(preloadDir, true);

            string stateFile = Path.Combine(installPath, PerfectWorldGameManager.StateFileName);
            if (File.Exists(stateFile)) File.Delete(stateFile);

            string legacyStateFile = Path.Combine(installPath, PerfectWorldGameManager.LegacyStateFileName);
            if (File.Exists(legacyStateFile)) File.Delete(legacyStateFile);
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogError("[PerfectWorldInstaller] Uninstall failed: {Msg}", ex.Message);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    ///     Downloads a content-addressed file, trying every configured CDN root and resuming/retrying per CDN.
    /// </summary>
    private Task DownloadContentFileAsync(string md5, long expectedSize, string tempPath,
        CancellationToken token, Action<long> onProgress)
        => DownloadContentFileFromBranchAsync(Manager.EffectiveGameResBranch, md5, expectedSize, tempPath, token, onProgress);

    /// <summary>
    ///     Downloads a content-addressed file from an explicit resource <paramref name="branch"/> (used by both the
    ///     active branch and preload branch).
    /// </summary>
    private async Task DownloadContentFileFromBranchAsync(string branch, string md5, long expectedSize,
        string tempPath, CancellationToken token, Action<long> onProgress)
    {
        PerfectWorldGameConfig config = Manager.Config;
        string[] cdnRoots = Manager.EffectiveGameResCdnUrls;
        Exception? lastError = null;

        // Bytes already credited to onProgress for THIS temp file, shared across every CDN attempt. The partial
        // temp file is intentionally kept between attempts to allow HTTP-range resume, so the reported-bytes
        // accounting must persist with it.
        StrongBox<long> reported = new(0);

        for (int cdnIndex = 0; cdnIndex < cdnRoots.Length; cdnIndex++)
        {
            string url = config.BuildContentUrl(cdnRoots[cdnIndex], branch, md5, expectedSize);
            try
            {
                await DownloadFileAsync(url, tempPath, expectedSize, md5, token, onProgress, reported)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                lastError = ex;
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldInstaller] CDN #{Index} failed for {Md5}: {Msg}", cdnIndex, md5, ex.Message);
            }
        }

        throw new IOException($"All CDNs failed for content {md5}.", lastError);
    }

    /// <summary>
    ///     Downloads a specific byte slice [<paramref name="rangeStart"/>, <paramref name="rangeStart"/> +
    ///     <paramref name="rangeLength"/> - 1] of a content-addressed Pak blob directly to <paramref name="tempPath"/>
    ///     using HTTP Range requests with strict 206 Content-Range validation, identity-guarded resume and host
    ///     speed limiting.
    /// </summary>
    private async Task DownloadContentRangeAsync(string branch, string pakMd5, long pakSize,
        long rangeStart, long rangeLength, string expectedEntryMd5, string tempPath,
        CancellationToken token, Action<long> onProgress)
    {
        PerfectWorldGameConfig config = Manager.Config;
        string[] cdnRoots = Manager.EffectiveGameResCdnUrls;
        Exception? lastError = null;
        StrongBox<long> reported = new(0);

        for (int cdnIndex = 0; cdnIndex < cdnRoots.Length; cdnIndex++)
        {
            string url = config.BuildContentUrl(cdnRoots[cdnIndex], branch, pakMd5, pakSize);
            try
            {
                await DownloadRangeFileAsync(url, tempPath, rangeStart, rangeLength, expectedEntryMd5,
                    token, onProgress, reported).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                lastError = ex;
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldInstaller] CDN #{Index} range fetch failed for pak {PakMd5}@{Offset}: {Msg}",
                    cdnIndex, pakMd5, rangeStart, ex.Message);
            }
        }

        throw new IOException($"All CDNs failed for pak range {pakMd5}@{rangeStart}+{rangeLength}.", lastError);
    }

    /// <summary>
    ///     Downloads a single URL to <paramref name="tempPath"/> with identity-guarded HTTP Range resume, strict 206
    ///     header validation, host speed limiting, per-file progress reporting and retry.
    /// </summary>
    private async Task DownloadFileAsync(string url, string tempPath, long expectedSize, string expectedIdentityMd5,
        CancellationToken token, Action<long> onProgress, StrongBox<long>? reportedState = null)
    {
        const int maxRetries = 3;
        StrongBox<long> reported = reportedState ?? new StrongBox<long>(0);

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                PrepareTempFileIdentity(tempPath, expectedIdentityMd5, expectedSize);

                long existingLength = 0;
                if (File.Exists(tempPath))
                {
                    existingLength = new FileInfo(tempPath).Length;
                    if (existingLength > expectedSize)
                    {
                        ForceDeleteFile(tempPath);
                        existingLength = 0;
                    }
                }

                long diff = existingLength - reported.Value;
                if (diff != 0)
                {
                    onProgress(diff);
                    reported.Value += diff;
                }

                ReportPerFileProgress(existingLength, expectedSize, force: existingLength == expectedSize);
                if (existingLength == expectedSize) return;

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (existingLength > 0)
                    request.Headers.Range = new RangeHeaderValue(existingLength, expectedSize - 1);

                using HttpResponseMessage response = await _downloadHttpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

                if (existingLength > 0)
                {
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        ValidatePartialRangeResponse(response, existingLength, expectedSize - 1);
                    }
                    else if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        DeleteTempFileWithIdentity(tempPath);
                        if (reported.Value > 0)
                        {
                            onProgress(-reported.Value);
                            reported.Value = 0;
                        }
                        throw new IOException("Server returned 416 Range Not Satisfiable; restarting from byte 0.");
                    }
                    else
                    {
                        // Server ignored Range and returned a full body: reset temp file & progress accounting.
                        response.EnsureSuccessStatusCode();
                        ForceDeleteFile(tempPath);
                        if (reported.Value > 0)
                        {
                            onProgress(-reported.Value);
                            reported.Value = 0;
                        }
                        existingLength = 0;
                    }
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                }

                await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var fs = new FileStream(tempPath,
                    existingLength > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

                byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                nint speedLimiterContext = SpeedLimiterService.CreateServiceContext();
                try
                {
                    long written = existingLength;
                    int read;
                    while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        written += read;
                        onProgress(read);
                        reported.Value += read;
                        ReportPerFileProgress(written, expectedSize, force: written == expectedSize);
                        await SpeedLimiterService.AddBytesOrWaitAsync(speedLimiterContext, read, token)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    SpeedLimiterService.FreeServiceContext(speedLimiterContext);
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                await fs.FlushAsync(token).ConfigureAwait(false);

                if (fs.Length != expectedSize)
                    throw new IOException($"Size mismatch. Expected {expectedSize}, got {fs.Length}.");

                ReportPerFileProgress(expectedSize, expectedSize, force: true);
                return;
            }
            catch (Exception ex) when (attempt < maxRetries && !(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                await Task.Delay(1000 * attempt, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    ///     Downloads an exact sub-range of a remote blob to <paramref name="tempPath"/>. Strictly requires HTTP 206
    ///     with matching <c>Content-Range</c> and <c>Content-Length</c>.
    /// </summary>
    private async Task DownloadRangeFileAsync(string url, string tempPath, long rangeStart, long rangeLength,
        string expectedIdentityMd5, CancellationToken token, Action<long> onProgress, StrongBox<long>? reportedState = null)
    {
        const int maxRetries = 3;
        StrongBox<long> reported = reportedState ?? new StrongBox<long>(0);

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                PrepareTempFileIdentity(tempPath, expectedIdentityMd5, rangeLength);

                long existingLength = 0;
                if (File.Exists(tempPath))
                {
                    existingLength = new FileInfo(tempPath).Length;
                    if (existingLength > rangeLength)
                    {
                        ForceDeleteFile(tempPath);
                        existingLength = 0;
                    }
                }

                long diff = existingLength - reported.Value;
                if (diff != 0)
                {
                    onProgress(diff);
                    reported.Value += diff;
                }

                if (existingLength == rangeLength) return;

                long actualStart = rangeStart + existingLength;
                long actualEnd = rangeStart + rangeLength - 1;

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(actualStart, actualEnd);

                using HttpResponseMessage response = await _downloadHttpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

                ValidatePartialRangeResponse(response, actualStart, actualEnd);

                await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var fs = new FileStream(tempPath,
                    existingLength > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

                byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                nint speedLimiterContext = SpeedLimiterService.CreateServiceContext();
                try
                {
                    long written = existingLength;
                    int read;
                    while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        written += read;
                        onProgress(read);
                        reported.Value += read;
                        ReportPerFileProgress(written, rangeLength, force: written == rangeLength);
                        await SpeedLimiterService.AddBytesOrWaitAsync(speedLimiterContext, read, token)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    SpeedLimiterService.FreeServiceContext(speedLimiterContext);
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                await fs.FlushAsync(token).ConfigureAwait(false);
                if (fs.Length != rangeLength)
                    throw new IOException($"Range size mismatch. Expected {rangeLength}, got {fs.Length}.");

                return;
            }
            catch (Exception ex) when (attempt < maxRetries && !(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                await Task.Delay(1000 * attempt, token).ConfigureAwait(false);
            }
        }
    }

    internal static void ValidatePartialRangeResponse(HttpResponseMessage response, long expectedFrom, long expectedTo)
    {
        response.EnsureSuccessStatusCode();
        ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent ||
            range?.From != expectedFrom ||
            (expectedTo >= expectedFrom && range.To != expectedTo))
        {
            throw new InvalidDataException(
                $"CDN did not return the requested byte range {expectedFrom}-{expectedTo} (status={(int)response.StatusCode}, content-range={range}).");
        }

        if (expectedTo >= expectedFrom &&
            response.Content.Headers.ContentLength is { } contentLength &&
            contentLength != expectedTo - expectedFrom + 1)
        {
            throw new InvalidDataException(
                $"CDN Content-Length ({contentLength}) does not match requested byte range length ({expectedTo - expectedFrom + 1}).");
        }
    }

    internal static string BuildTempIdentity(string expectedMd5, long expectedSize) =>
        expectedMd5.ToLowerInvariant() + ":" + expectedSize.ToString(CultureInfo.InvariantCulture);

    internal static void PrepareTempFileIdentity(string tempPath, string expectedMd5, long expectedSize)
    {
        string? dir = Path.GetDirectoryName(tempPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string idPath = tempPath + TempIdentitySuffix;
        string expected = BuildTempIdentity(expectedMd5, expectedSize);

        if (File.Exists(tempPath))
        {
            bool valid = false;
            try
            {
                valid = File.Exists(idPath) &&
                        string.Equals(File.ReadAllText(idPath).Trim(), expected, StringComparison.Ordinal) &&
                        new FileInfo(tempPath).Length <= expectedSize;
            }
            catch
            {
                valid = false;
            }

            if (!valid) ForceDeleteFile(tempPath);
        }

        File.WriteAllText(idPath, expected);
    }

    internal static long GetValidTempResumableBytes(string tempPath, string expectedMd5, long expectedSize)
    {
        if (expectedSize <= 0 || !File.Exists(tempPath)) return 0;
        string idPath = tempPath + TempIdentitySuffix;
        if (!File.Exists(idPath)) return 0;

        try
        {
            string expected = BuildTempIdentity(expectedMd5, expectedSize);
            if (!string.Equals(File.ReadAllText(idPath).Trim(), expected, StringComparison.Ordinal))
                return 0;

            long len = new FileInfo(tempPath).Length;
            return len <= expectedSize ? len : 0;
        }
        catch
        {
            return 0;
        }
    }

    internal static void DeleteTempFileWithIdentity(string tempPath)
    {
        ForceDeleteFile(tempPath);
        ForceDeleteFile(tempPath + TempIdentitySuffix);
    }

    internal void ReportPerFileProgress(long doneBytes, long totalBytes, bool force = false)
    {
        if (totalBytes <= 0) return;

        long now = Environment.TickCount64;
        long previous = Volatile.Read(ref _lastPerFileReportTick);
        if (!force && now - previous < 100) return;
        Volatile.Write(ref _lastPerFileReportTick, now);

        try
        {
            SharedStaticV1Ext.InvokePerFileProgress(Math.Clamp(doneBytes, 0, totalBytes), totalBytes);
        }
        catch
        {
            // Host might not have registered a per-file progress callback (e.g. older builds or unit harnesses).
        }
    }

    internal static bool IsHexMd5(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 32) return false;
        foreach (char c in value)
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    internal static void ValidateManifestHash(byte[] decryptedXmlBytes, string? expectedMd5, string manifestLabel)
    {
        if (string.IsNullOrWhiteSpace(expectedMd5)) return;
        if (!IsHexMd5(expectedMd5))
            throw new InvalidDataException($"Invalid expected MD5 for {manifestLabel}: '{expectedMd5}'.");

        string actual = Convert.ToHexStringLower(MD5.HashData(decryptedXmlBytes));
        if (!actual.Equals(expectedMd5, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{manifestLabel} MD5 mismatch against config.xml anchor. Expected {expectedMd5}, got {actual}.");
        }
    }

    internal static async Task<bool> CheckMd5Async(string filePath, string expectedMd5, CancellationToken token)
    {
        if (!File.Exists(filePath)) return false;

        using var md5 = MD5.Create();
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await md5.ComputeHashAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash).Equals(expectedMd5, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<string> ComputeMd5Async(string filePath, CancellationToken token)
    {
        using var md5 = MD5.Create();
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await md5.ComputeHashAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    internal static void ForceDeleteFile(string filePath)
    {
        if (!File.Exists(filePath)) return;

        try { File.SetAttributes(filePath, FileAttributes.Normal); }
        catch { /* ignored */ }

        File.Delete(filePath);
    }

    public override void Dispose()
    {
        _downloadHttpClient.Dispose();
        _patchApplyLock.Dispose();
        // _manifestLock / _patchManifestLock are pure async gates that acquire no unmanaged handle (their
        // AvailableWaitHandle is never touched), so they are deliberately left for GC. Disposing them here could
        // race a still-releasing manifest fetch and throw ObjectDisposedException from its finally block.
        GC.SuppressFinalize(this);
    }
}
