using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

public partial class PerfectWorldGameInstaller
{
    private const int HybridPakRangeMaxEntries = 8;
    private const long HybridPakMinSizeBytes = 1024L * 1024;

    /// <summary>
    ///     Describes a pak archive that has missing or mismatched entries, together with whether those entries should
    ///     be fetched directly via HTTP Range requests instead of downloading the whole pak blob.
    /// </summary>
    internal sealed record PakWorkItem(
        PerfectWorldPakEntry Pak,
        List<PerfectWorldPakFile> MissingFiles,
        bool UseRangeFetch)
    {
        public long PlannedTransferBytes => UseRangeFetch
            ? MissingFiles.Sum(f => f.Size)
            : Pak.FileSize;

        public int ReportedFileCount => UseRangeFetch
            ? MissingFiles.Count
            : Pak.Files.Count;
    }

    internal static PakWorkItem CreatePakWorkItem(PerfectWorldPakEntry pak, List<PerfectWorldPakFile> missingFiles)
    {
        long missingBytes = 0;
        bool validBounds = true;
        foreach (PerfectWorldPakFile f in missingFiles)
        {
            if (f.Offset < 0 || f.Size <= 0 || f.Offset + f.Size > pak.FileSize)
            {
                validBounds = false;
                break;
            }
            missingBytes += f.Size;
        }

        bool useRange = validBounds &&
                        missingFiles.Count > 0 &&
                        missingFiles.Count <= HybridPakRangeMaxEntries &&
                        pak.FileSize >= HybridPakMinSizeBytes &&
                        missingBytes > 0 &&
                        missingBytes < pak.FileSize / 4;

        return new PakWorkItem(pak, missingFiles, useRange);
    }

    /// <summary>
    ///     Returns the subset of packed files in <paramref name="pak"/> that are missing or fail size/MD5 validation.
    /// </summary>
    private static async Task<List<PerfectWorldPakFile>> GetMissingPakEntriesAsync(
        PerfectWorldPakEntry pak, string installPath, bool verifyHash, CancellationToken token,
        HashSet<string>? targetFilterPaths = null)
    {
        var missing = new List<PerfectWorldPakFile>();
        foreach (PerfectWorldPakFile file in pak.Files)
        {
            token.ThrowIfCancellationRequested();
            if (targetFilterPaths != null && !targetFilterPaths.Contains(file.Filename))
                continue;

            string destPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, file.Filename);
            bool ok = File.Exists(destPath) &&
                      new FileInfo(destPath).Length == file.Size &&
                      (!verifyHash || await CheckMd5Async(destPath, file.Md5, token).ConfigureAwait(false));

            if (!ok) missing.Add(file);
        }

        return missing;
    }

    private static async Task<bool> IsPakCompleteAsync(PerfectWorldPakEntry pak, string installPath, bool verifyHash,
        CancellationToken token)
    {
        foreach (PerfectWorldPakFile file in pak.Files)
        {
            token.ThrowIfCancellationRequested();

            string destPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, file.Filename);
            if (!File.Exists(destPath)) return false;
            if (new FileInfo(destPath).Length != file.Size) return false;
            if (verifyHash && !await CheckMd5Async(destPath, file.Md5, token).ConfigureAwait(false)) return false;
        }

        return true;
    }

    /// <summary>
    ///     Downloads and extracts a batch of pak work items, using direct HTTP 206 Range fetches when only a small
    ///     subset of entries in a large pak need repair/update, and whole-pak sequential staging otherwise.
    /// </summary>
    private async Task DownloadPaksAsync(IReadOnlyCollection<PakWorkItem> paks, string installPath,
        Action<long> onBytes, Action<int> onFilesDone, CancellationToken token)
    {
        if (paks.Count == 0) return;

        string stagingDir = Path.Combine(installPath, PakStagingDirName);
        try
        {
            await Parallel.ForEachAsync(paks,
                new ParallelOptions { MaxDegreeOfParallelism = PakDownloadParallelism, CancellationToken = token },
                async (work, ct) =>
                {
                    if (work.UseRangeFetch)
                    {
                        bool rangeOk = await TryExtractPakViaRangeAsync(work, installPath, ct, onBytes)
                            .ConfigureAwait(false);
                        if (rangeOk)
                        {
                            onFilesDone(work.ReportedFileCount);
                            return;
                        }

                        SharedStatic.InstanceLogger.LogWarning(
                            "[PerfectWorldInstaller] Direct range fetch failed for pak {Md5}; falling back to whole-pak download.",
                            work.Pak.Md5);
                    }

                    await DownloadAndExtractPakAsync(work.Pak, installPath, stagingDir, ct, onBytes)
                        .ConfigureAwait(false);
                    onFilesDone(work.ReportedFileCount);
                }).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>
    ///     Fetches each missing entry directly from the remote pak blob via HTTP Range requests, MD5-verifies it, and
    ///     atomically moves it into place. Returns <see langword="false"/> if any entry cannot be range-fetched so the
    ///     caller can transparently fall back to whole-pak staging.
    /// </summary>
    private async Task<bool> TryExtractPakViaRangeAsync(PakWorkItem work, string installPath,
        CancellationToken token, Action<long> onBytes)
    {
        string branch = Manager.EffectiveGameResBranch;
        foreach (PerfectWorldPakFile file in work.MissingFiles.OrderBy(f => f.Offset))
        {
            token.ThrowIfCancellationRequested();

            string destPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, file.Filename);
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tempPath = destPath + ".pakrange.tmp";
            try
            {
                await DownloadContentRangeAsync(
                    branch, work.Pak.Md5, work.Pak.FileSize,
                    file.Offset, file.Size, file.Md5, tempPath, token, onBytes).ConfigureAwait(false);

                if (!await CheckMd5Async(tempPath, file.Md5, token).ConfigureAwait(false))
                {
                    DeleteTempFileWithIdentity(tempPath);
                    return false;
                }

                ForceDeleteFile(destPath);
                File.Move(tempPath, destPath);
                ForceDeleteFile(tempPath + TempIdentitySuffix);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                DeleteTempFileWithIdentity(tempPath);
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldInstaller] Pak range entry '{File}' failed: {Msg}", file.Filename, ex.Message);
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Downloads a single pak blob (content-addressed, resumable), verifies its MD5 and extracts every packed
    ///     file. The staged pak blob is always removed afterwards.
    /// </summary>
    private async Task DownloadAndExtractPakAsync(PerfectWorldPakEntry pak, string installPath, string stagingDir,
        CancellationToken token, Action<long> onBytes)
    {
        Directory.CreateDirectory(stagingDir);
        string pakTempPath = Path.Combine(stagingDir, pak.Md5 + ".pak");

        try
        {
            await DownloadContentFileAsync(pak.Md5, pak.FileSize, pakTempPath, token, onBytes).ConfigureAwait(false);

            if (!await CheckMd5Async(pakTempPath, pak.Md5, token).ConfigureAwait(false))
                throw new IOException($"Pak blob MD5 mismatch for {pak.Md5}.");

            await ExtractPakEntriesAsync(pak, pakTempPath, installPath, token).ConfigureAwait(false);
        }
        finally
        {
            DeleteTempFileWithIdentity(pakTempPath);
        }
    }

    private static async Task ExtractPakEntriesAsync(PerfectWorldPakEntry pak, string pakPath, string installPath,
        CancellationToken token)
    {
        await using var pakStream = new FileStream(pakPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

        long pakLength = pakStream.Length;

        foreach (PerfectWorldPakFile file in pak.Files.OrderBy(f => f.Offset))
        {
            token.ThrowIfCancellationRequested();

            if (file.Offset < 0 || file.Size < 0 || file.Offset + file.Size > pakLength)
                throw new IOException(
                    $"Pak entry '{file.Filename}' is out of bounds (offset={file.Offset}, size={file.Size}, pak={pakLength}).");

            string destPath = PerfectWorldDownloadSpace.ResolveSafePath(installPath, file.Filename);

            if (File.Exists(destPath) && new FileInfo(destPath).Length == file.Size &&
                await CheckMd5Async(destPath, file.Md5, token).ConfigureAwait(false))
                continue;

            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tempPath = destPath + ".pak.tmp";
            try
            {
                pakStream.Seek(file.Offset, SeekOrigin.Begin);

                await using (var outStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write,
                                 FileShare.None, BufferSize, FileOptions.Asynchronous))
                {
                    await CopyExactAsync(pakStream, outStream, file.Size, token).ConfigureAwait(false);
                }

                if (!await CheckMd5Async(tempPath, file.Md5, token).ConfigureAwait(false))
                    throw new IOException($"Extracted MD5 mismatch for {file.Filename}.");

                ForceDeleteFile(destPath);
                File.Move(tempPath, destPath);
            }
            finally
            {
                ForceDeleteFile(tempPath);
            }
        }
    }

    private static async Task CopyExactAsync(Stream source, Stream dest, long count, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long remaining = count;

            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = await source.ReadAsync(buffer.AsMemory(0, toRead), token).ConfigureAwait(false);
                if (read <= 0)
                    throw new EndOfStreamException("Unexpected end of pak blob while extracting.");

                await dest.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PerfectWorldInstaller] Could not remove pak staging dir '{Path}': {Msg}", path, ex.Message);
        }
    }
}
