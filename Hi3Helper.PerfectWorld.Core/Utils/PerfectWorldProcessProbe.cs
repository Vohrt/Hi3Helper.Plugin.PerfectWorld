using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.PerfectWorld.Core.Management;
using Microsoft.Win32.SafeHandles;

namespace Hi3Helper.PerfectWorld.Core.Utils;

/// <summary>
///     Win32 process inspection and limited-access exit waiting helpers. Uses
///     <c>PROCESS_QUERY_LIMITED_INFORMATION</c> + <c>QueryFullProcessImageNameW</c>, which works even when a
///     non-elevated Collapse host inspects an elevated Perfect World launcher or game process (where
///     <see cref="Process.MainModule"/> and <see cref="Process.WaitForExitAsync"/> fail with Access Denied).
/// </summary>
internal static partial class PerfectWorldProcessProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;

    [SupportedOSPlatform("windows")]
    internal static string? TryGetFullImagePath(int processId)
    {
        if (processId <= 0) return null;

        using SafeProcessHandle handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle.IsInvalid) return null;

        return TryGetFullImagePath(handle);
    }

    [SupportedOSPlatform("windows")]
    private static unsafe string? TryGetFullImagePath(SafeProcessHandle process)
    {
        int capacity = 1024;
        while (capacity <= 32768)
        {
            char[] buffer = new char[capacity];
            int length = capacity;
            fixed (char* ptr = buffer)
            {
                if (QueryFullProcessImageNameW(process, 0, ptr, ref length))
                    return new string(buffer, 0, length);
            }

            int err = Marshal.GetLastWin32Error();
            if (err == 122) // ERROR_INSUFFICIENT_BUFFER
            {
                capacity *= 2;
                continue;
            }

            return null;
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    internal static bool MatchesImagePath(int processId, string expectedFullPath)
    {
        if (string.IsNullOrEmpty(expectedFullPath)) return false;
        string? actual = TryGetFullImagePath(processId);
        if (string.IsNullOrEmpty(actual)) return false;

        return string.Equals(
            Path.GetFullPath(actual),
            Path.GetFullPath(expectedFullPath),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Returns <see langword="true"/> if the process image lives under <paramref name="directoryFullPath"/>,
    ///     <see langword="false"/> if it lives elsewhere, or <see langword="null"/> if the image path could not be
    ///     queried at all.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static bool? IsUnderDirectory(int processId, string directoryFullPath)
    {
        if (string.IsNullOrEmpty(directoryFullPath)) return null;
        string? actual = TryGetFullImagePath(processId);
        if (string.IsNullOrEmpty(actual)) return null;

        string normalizedDir = Path.GetFullPath(directoryFullPath).TrimEnd(Path.DirectorySeparatorChar)
                               + Path.DirectorySeparatorChar;
        return Path.GetFullPath(actual).StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Waits for <paramref name="processId"/> to exit when <c>SYNCHRONIZE</c> access is unavailable (e.g. an
    ///     elevated game spawned by a non-elevated host). Holds a <c>PROCESS_QUERY_LIMITED_INFORMATION</c> handle so
    ///     the PID cannot be recycled before exit is observed.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static async Task WaitForExitWithLimitedAccessAsync(
        int processId, string expectedFullPath, CancellationToken token)
    {
        string processName = Path.GetFileNameWithoutExtension(expectedFullPath);
        using SafeProcessHandle handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle.IsInvalid)
        {
            if (!IsProcessListed(processName, processId)) return;
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        string? actual = TryGetFullImagePath(handle);
        if (!string.IsNullOrEmpty(actual) &&
            !string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expectedFullPath), StringComparison.OrdinalIgnoreCase))
        {
            return; // PID was already recycled by an unrelated executable.
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!GetExitCodeProcess(handle, out uint exitCode))
                return;

            if (exitCode != StillActive || !IsProcessListed(processName, processId))
                return;

            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Verifies that neither the real game executable nor any vendor launcher process from
    ///     <paramref name="installRoot"/> is currently running before mutating game files.
    /// </summary>
    internal static void EnsureNoGameOrLauncherRunning(string installRoot, PerfectWorldGameConfig config)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(installRoot)) return;
        EnsureNoGameOrLauncherRunningWindows(installRoot, config);
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureNoGameOrLauncherRunningWindows(string installRoot, PerfectWorldGameConfig config)
    {
        string normalizedRoot = Path.GetFullPath(installRoot);
        string gameExePath = Path.Combine(normalizedRoot, config.GameExecutableRelativePath);
        string gameProcName = Path.GetFileNameWithoutExtension(gameExePath);

        if (IsMatchingProcessRunning(gameProcName, pid => MatchesImagePath(pid, gameExePath)))
        {
            throw new PerfectWorldBusyException(PerfectWorldLocalization.Format(
                "Error.GameRunningFmt", Path.GetFileName(gameExePath), normalizedRoot));
        }

        string launcherDir = Path.Combine(normalizedRoot, config.LauncherRootDirName);
        foreach (string baseName in config.LauncherProcessBaseNames)
        {
            if (string.IsNullOrWhiteSpace(baseName)) continue;
            if (IsMatchingProcessRunning(baseName, pid => IsUnderDirectory(pid, launcherDir) == true))
            {
                throw new PerfectWorldBusyException(PerfectWorldLocalization.Format(
                    "Error.LauncherRunningFmt", baseName, launcherDir));
            }
        }
    }

    private static bool IsMatchingProcessRunning(string processName, Func<int, bool> predicate)
    {
        Process[] procs;
        try { procs = Process.GetProcessesByName(processName); }
        catch { return false; }

        try
        {
            foreach (Process p in procs)
            {
                try
                {
                    if (!p.HasExited && predicate(p.Id))
                        return true;
                }
                catch
                {
                    // Check image via limited access even if HasExited threw AccessDenied.
                    if (predicate(p.Id))
                        return true;
                }
            }

            return false;
        }
        finally
        {
            foreach (Process p in procs) p.Dispose();
        }
    }

    private static bool IsProcessListed(string processName, int processId)
    {
        Process[] procs;
        try { procs = Process.GetProcessesByName(processName); }
        catch { return false; }

        try
        {
            foreach (Process p in procs)
                if (p.Id == processId) return true;
            return false;
        }
        finally
        {
            foreach (Process p in procs) p.Dispose();
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        char* lpExeName,
        ref int lpdwSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);
}
