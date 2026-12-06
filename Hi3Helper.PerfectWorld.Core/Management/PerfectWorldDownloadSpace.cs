using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Hi3Helper.PerfectWorld.Core.Localization;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>Thrown when another operation holds the install directory lock or a game/launcher process is running.</summary>
internal sealed class PerfectWorldBusyException(string message, Exception? innerException = null)
    : IOException(message, innerException);

/// <summary>
///     Disk-space pre-flight planner and cross-process directory lock for install, update, preload and repair tasks.
/// </summary>
internal static class PerfectWorldDownloadSpace
{
    /// <summary>Always keep at least 512 MiB of headroom on the destination drive.</summary>
    internal const long ReserveBytes = 512L * 1024 * 1024;

    /// <summary>
    ///     Describes the transient disk-space spike (<see cref="AdditionalBytes"/>) and the bytes released once the
    ///     item completes (<see cref="ReclaimedBytes"/>) for a single download, delta-patch or pak extraction unit.
    /// </summary>
    internal readonly record struct SpaceRequirement(long AdditionalBytes, long ReclaimedBytes);

    /// <summary>
    ///     Computes the minimum free bytes required on the destination drive to complete <paramref name="items"/>
    ///     without exhausting disk space. Space-reclaiming items are scheduled ahead of net-consuming items (ordered
    ///     by ascending peak spike, then descending return) so a feasible update is never falsely rejected.
    /// </summary>
    internal static long CalculateRequiredFreeBytes(IEnumerable<SpaceRequirement> items, long reserve = ReserveBytes)
    {
        long balance = 0;
        long required = 0;

        foreach (SpaceRequirement item in items
                     .OrderByDescending(i => i.ReclaimedBytes >= i.AdditionalBytes)
                     .ThenBy(i => i.ReclaimedBytes >= i.AdditionalBytes ? i.AdditionalBytes : -i.ReclaimedBytes))
        {
            if (item.AdditionalBytes > 0)
            {
                long need = checked(item.AdditionalBytes + reserve - balance);
                if (need > required) required = need;
            }

            balance = checked(balance + item.ReclaimedBytes - item.AdditionalBytes);
        }

        return Math.Max(0, required);
    }

    /// <summary>
    ///     Verifies that the drive hosting <paramref name="installPath"/> has enough available free space for
    ///     <paramref name="items"/> plus <see cref="ReserveBytes"/>. Throws an <see cref="IOException"/> up front
    ///     instead of failing partway through a multi-GB download or delta apply.
    /// </summary>
    internal static void EnsureSufficientDiskSpace(string installPath, IEnumerable<SpaceRequirement> items,
        long reserve = ReserveBytes)
    {
        long required = CalculateRequiredFreeBytes(items, reserve);
        if (required <= 0) return;

        string fullRoot = Path.GetFullPath(installPath);
        string? driveRoot = Path.GetPathRoot(fullRoot);
        if (string.IsNullOrEmpty(driveRoot)) return;

        DriveInfo drive = new(driveRoot);
        long available = drive.AvailableFreeSpace;
        if (available < required)
        {
            throw new IOException(PerfectWorldLocalization.Format(
                "Error.InsufficientDiskSpaceFmt",
                driveRoot,
                required / (1024.0 * 1024.0 * 1024.0),
                reserve / (1024.0 * 1024.0),
                available / (1024.0 * 1024.0 * 1024.0)));
        }
    }

    /// <summary>
    ///     Acquires an exclusive per-directory lock file under <c>%TEMP%\CollapsePwPlugin\Locks\</c> so concurrent
    ///     install, update, preload, or integrity operations cannot mutate the same installation simultaneously.
    /// </summary>
    internal static FileStream AcquireDirectoryLock(string installPath)
    {
        string normalized = Path.GetFullPath(installPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        string lockDir = Path.Combine(Path.GetTempPath(), "CollapsePwPlugin", "Locks");
        Directory.CreateDirectory(lockDir);

        string lockPath = Path.Combine(lockDir, key + ".lock");
        try
        {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new PerfectWorldBusyException(
                PerfectWorldLocalization.Format("Error.DirectoryBusyFmt", installPath), ex);
        }
    }

    /// <summary>
    ///     Resolves a manifest-relative path under <paramref name="installRoot"/> and rejects any path traversal
    ///     attempt that would escape the installation directory.
    /// </summary>
    internal static string ResolveSafePath(string installRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains('\0'))
            throw new InvalidDataException($"Invalid manifest relative path: '{relativePath}'.");

        string root = Path.GetFullPath(installRoot)
                          .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                      + Path.DirectorySeparatorChar;
        string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(root, normalizedRel));

        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Manifest path escapes install directory: '{relativePath}'.");

        return full;
    }
}
