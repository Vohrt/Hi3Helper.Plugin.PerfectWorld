using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.PerfectWorld.Core.Management.Api;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     Full cryptographic integrity verification and targeted repair service shared by all Perfect World
///     <c>pw_sdk</c> plugins (exposed via unmanaged <c>CheckGameIntegrity</c> / <c>RepairGame</c> exports).
/// </summary>
public static class PerfectWorldGameIntegrity
{
    public const int ExitOk               = 0;
    public const int ExitInvalidArguments = 1;
    public const int ExitIssuesFound      = 2;
    public const int ExitBusyOrRunning    = 3;
    public const int ExitNetworkOrManifest = 4;
    public const int ExitInternalError    = -1;

    /// <summary>
    ///     Runs an end-to-end MD5 integrity check on <paramref name="installPath"/> against the live manifest
    ///     (direct files, packed pak files, and launcher files) and atomically writes an optional JSON report.
    /// </summary>
    public static int RunCheck(PerfectWorldGameConfig config, string? installPath, string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
            return ExitInvalidArguments;

        try
        {
            return RunCheckAsync(config, installPath, reportPath, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (IOException ex) when (ex.Message.Contains("already active", StringComparison.OrdinalIgnoreCase) ||
                                     ex.Message.Contains("currently running", StringComparison.OrdinalIgnoreCase))
        {
            SharedStatic.InstanceLogger?.LogWarning("[PerfectWorldIntegrity] Busy/running: {Msg}", ex.Message);
            return ExitBusyOrRunning;
        }
        catch (IOException ex)
        {
            SharedStatic.InstanceLogger?.LogError("[PerfectWorldIntegrity] Check I/O failure: {Msg}", ex.Message);
            return ExitNetworkOrManifest;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogError("[PerfectWorldIntegrity] Check failed: {Ex}", ex);
            return ExitInternalError;
        }
    }

    /// <summary>
    ///     Checks <paramref name="installPath"/> and repairs only missing or corrupted files using the installer's
    ///     MD5-verified download &amp; hybrid pak range pipeline, then re-verifies and writes an optional JSON report.
    /// </summary>
    public static int RunRepair(PerfectWorldGameConfig config, string? installPath, string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
            return ExitInvalidArguments;

        try
        {
            return RunRepairAsync(config, installPath, reportPath, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (IOException ex) when (ex.Message.Contains("already active", StringComparison.OrdinalIgnoreCase) ||
                                     ex.Message.Contains("currently running", StringComparison.OrdinalIgnoreCase))
        {
            SharedStatic.InstanceLogger?.LogWarning("[PerfectWorldIntegrity] Busy/running: {Msg}", ex.Message);
            return ExitBusyOrRunning;
        }
        catch (IOException ex)
        {
            SharedStatic.InstanceLogger?.LogError("[PerfectWorldIntegrity] Repair I/O failure: {Msg}", ex.Message);
            return ExitNetworkOrManifest;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogError("[PerfectWorldIntegrity] Repair failed: {Ex}", ex);
            return ExitInternalError;
        }
    }

    private static async Task<int> RunCheckAsync(PerfectWorldGameConfig config, string installPath,
        string? reportPath, CancellationToken token)
    {
        using FileStream dirLock = PerfectWorldDownloadSpace.AcquireDirectoryLock(installPath);
        var manager = new PerfectWorldGameManager(config);
        manager.SetGamePathSynchronously(installPath);
        var installer = new PerfectWorldGameInstaller(manager);
        try
        {
            PerfectWorldIntegrityReport report =
                await VerifyAllAsync(manager, installer, installPath, token).ConfigureAwait(false);
            WriteReportIfRequested(report, reportPath);
            return report.Issues.Count == 0 ? ExitOk : ExitIssuesFound;
        }
        finally
        {
            installer.Dispose();
            manager.Dispose();
        }
    }

    private static async Task<int> RunRepairAsync(PerfectWorldGameConfig config, string installPath,
        string? reportPath, CancellationToken token)
    {
        using FileStream dirLock = PerfectWorldDownloadSpace.AcquireDirectoryLock(installPath);
        PerfectWorldProcessProbe.EnsureNoGameOrLauncherRunning(installPath, config);

        var manager = new PerfectWorldGameManager(config);
        manager.SetGamePathSynchronously(installPath);
        var installer = new PerfectWorldGameInstaller(manager);
        try
        {
            PerfectWorldIntegrityReport initial =
                await VerifyAllAsync(manager, installer, installPath, token).ConfigureAwait(false);
            if (initial.Issues.Count == 0)
            {
                WriteReportIfRequested(initial, reportPath);
                return ExitOk;
            }

            var brokenGamePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool repairLauncher = false;
            foreach (PerfectWorldIntegrityIssue issue in initial.Issues)
            {
                if (string.Equals(issue.Category, "launcher", StringComparison.OrdinalIgnoreCase))
                    repairLauncher = true;
                else
                    brokenGamePaths.Add(issue.RelativePath);
            }

            await installer.ReconcileToManifestAsync(
                progressDelegate: null,
                progressStateDelegate: null,
                verifyHash: true,
                token: token,
                lockHeld: true,
                targetFilterPaths: brokenGamePaths,
                includeLauncher: repairLauncher).ConfigureAwait(false);

            PerfectWorldIntegrityReport final =
                await VerifyAllAsync(manager, installer, installPath, token).ConfigureAwait(false);
            final.RepairedAttempted = true;
            WriteReportIfRequested(final, reportPath);
            return final.Issues.Count == 0 ? ExitOk : ExitIssuesFound;
        }
        finally
        {
            installer.Dispose();
            manager.Dispose();
        }
    }

    private static async Task<PerfectWorldIntegrityReport> VerifyAllAsync(
        PerfectWorldGameManager manager, PerfectWorldGameInstaller installer, string installPath,
        CancellationToken token)
    {
        PerfectWorldRemoteConfig? remote = await manager.GetRemoteConfigAsync(true, token).ConfigureAwait(false);
        if (remote == null || string.IsNullOrEmpty(remote.ResVersion))
            throw new IOException("Unable to fetch remote config.xml for integrity verification.");

        PerfectWorldGameInstaller.ManifestBundle bundle =
            await installer.GetManifestBundleAsync(token, forceRefresh: true).ConfigureAwait(false);

        var items = new List<(string Category, string RelativePath, string FullPath, long Size, string Md5)>(
            bundle.Files.Count + bundle.Paks.Sum(p => p.Files.Count) + 64);

        foreach (PerfectWorldResEntry f in bundle.Files)
        {
            items.Add(("res", f.Filename,
                PerfectWorldDownloadSpace.ResolveSafePath(installPath, f.Filename), f.FileSize, f.Md5));
        }

        foreach (PerfectWorldPakEntry pak in bundle.Paks)
        {
            foreach (PerfectWorldPakFile pf in pak.Files)
            {
                items.Add(("pak", pf.Filename,
                    PerfectWorldDownloadSpace.ResolveSafePath(installPath, pf.Filename), pf.Size, pf.Md5));
            }
        }

        if (manager.Config.LauncherCdnUrls.Length > 0)
        {
            try
            {
                PerfectWorldLauncherManifest launcherManifest =
                    await installer.GetLauncherManifestForIntegrityAsync(token).ConfigureAwait(false);
                string launcherRoot = Path.Combine(installPath, manager.Config.LauncherRootDirName);
                foreach (PerfectWorldLauncherFile lf in launcherManifest.Files)
                {
                    items.Add(("launcher", $"{manager.Config.LauncherRootDirName}/{lf.Path.TrimStart('/')}",
                        PerfectWorldDownloadSpace.ResolveSafePath(launcherRoot, lf.Path), lf.Size, lf.Md5));
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PerfectWorldIntegrity] Launcher manifest unavailable during check: {Msg}", ex.Message);
            }
        }

        var issues = new ConcurrentBag<PerfectWorldIntegrityIssue>();
        int verified = 0;

        await Parallel.ForEachAsync(items,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token },
            async (item, ct) =>
            {
                if (!File.Exists(item.FullPath))
                {
                    issues.Add(new PerfectWorldIntegrityIssue
                    {
                        Category     = item.Category,
                        RelativePath = item.RelativePath,
                        Status       = "missing",
                        ExpectedSize = item.Size,
                        ActualSize   = -1,
                        ExpectedMd5  = item.Md5
                    });
                    return;
                }

                long actualSize = new FileInfo(item.FullPath).Length;
                if (actualSize != item.Size)
                {
                    issues.Add(new PerfectWorldIntegrityIssue
                    {
                        Category     = item.Category,
                        RelativePath = item.RelativePath,
                        Status       = "size_mismatch",
                        ExpectedSize = item.Size,
                        ActualSize   = actualSize,
                        ExpectedMd5  = item.Md5
                    });
                    return;
                }

                if (item.Size > 0 && PerfectWorldGameInstaller.IsHexMd5(item.Md5))
                {
                    string actualMd5 = await PerfectWorldGameInstaller.ComputeMd5Async(item.FullPath, ct)
                        .ConfigureAwait(false);
                    if (!actualMd5.Equals(item.Md5, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add(new PerfectWorldIntegrityIssue
                        {
                            Category     = item.Category,
                            RelativePath = item.RelativePath,
                            Status       = "md5_mismatch",
                            ExpectedSize = item.Size,
                            ActualSize   = actualSize,
                            ExpectedMd5  = item.Md5,
                            ActualMd5    = actualMd5
                        });
                        return;
                    }
                }

                Interlocked.Increment(ref verified);
            }).ConfigureAwait(false);

        List<PerfectWorldIntegrityIssue> orderedIssues = issues
            .OrderBy(i => i.Category, StringComparer.Ordinal)
            .ThenBy(i => i.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PerfectWorldIntegrityReport
        {
            AppId          = manager.Config.AppId,
            Profile        = string.IsNullOrEmpty(manager.Config.SettingsProfileKey) ? manager.Config.AppId : manager.Config.SettingsProfileKey,
            Branch         = manager.EffectiveGameResBranch,
            ResVersion     = remote.ResVersion,
            InstallPath    = Path.GetFullPath(installPath),
            CheckedAtUtc   = DateTimeOffset.UtcNow.ToString("O"),
            TotalFiles     = items.Count,
            VerifiedFiles  = verified,
            MissingFiles   = orderedIssues.Count(i => i.Status == "missing"),
            CorruptedFiles = orderedIssues.Count(i => i.Status != "missing"),
            Issues         = orderedIssues
        };
    }

    private static void WriteReportIfRequested(PerfectWorldIntegrityReport report, string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) return;

        string fullPath = Path.GetFullPath(reportPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = fullPath + ".tmp";
        string json = JsonSerializer.Serialize(
            report, PerfectWorldIntegrityJsonContext.Default.PerfectWorldIntegrityReport);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, fullPath, overwrite: true);
    }
}

public sealed class PerfectWorldIntegrityReport
{
    public string AppId { get; set; } = string.Empty;
    public string Profile { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string ResVersion { get; set; } = string.Empty;
    public string InstallPath { get; set; } = string.Empty;
    public string CheckedAtUtc { get; set; } = string.Empty;
    public bool RepairedAttempted { get; set; }
    public int TotalFiles { get; set; }
    public int VerifiedFiles { get; set; }
    public int MissingFiles { get; set; }
    public int CorruptedFiles { get; set; }
    public List<PerfectWorldIntegrityIssue> Issues { get; set; } = [];
}

public sealed class PerfectWorldIntegrityIssue
{
    public string Category { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long ExpectedSize { get; set; }
    public long ActualSize { get; set; }
    public string ExpectedMd5 { get; set; } = string.Empty;
    public string? ActualMd5 { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PerfectWorldIntegrityReport))]
internal sealed partial class PerfectWorldIntegrityJsonContext : JsonSerializerContext;
