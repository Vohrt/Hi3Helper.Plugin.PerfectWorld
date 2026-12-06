using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Hi3Helper.Plugin.Core;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     Drives the vendor Qt launcher's "开始游戏" (Start Game) button programmatically — and optionally cloaks the
///     official launcher window completely ("Ghost Launcher") — by injecting <c>PwAutoClick.dll</c> into the vendor
///     launcher process before <c>WinMain</c> executes (<c>CREATE_SUSPENDED</c> + <c>QueueUserAPC(LoadLibraryW)</c>,
///     with <c>CreateRemoteThread</c> fallback).
/// </summary>
/// <remarks>
///     <para>
///         Lifecycle: <see cref="TryCreate"/> extracts the embedded DLL and creates four named manual-reset events
///         (ready, loaded, game-started, reveal) → <see cref="PopulateEnvironment"/> passes the config through
///         inherited environment variables → <see cref="TryStartSuspendedAndInject"/> starts the launcher suspended,
///         queues <c>LoadLibraryW</c> on the main thread so hooks install before <c>WinMain</c>, resumes the thread,
///         and verifies load → <see cref="SignalReady"/> triggers the Qt button slot once the launcher log reaches the
///         ready marker → <see cref="SignalGameStarted"/> exempts post-launch in-game <c>QGameCoverWnd</c> overlays
///         once the real game client appears → <see cref="SignalReveal"/> immediately uncloaks and foregrounds the
///         launcher if a conflict/download/error dialog or timeout occurs → <see cref="Dispose"/> closes all event
///         handles.
///     </para>
///     <para>
///         Injection requires the host (Collapse) to be elevated, which it already must be to start the
///         force-elevated vendor launcher without UAC elevation fallback. If anything here fails the launch still
///         proceeds cleanly.
///     </para>
/// </remarks>
internal sealed partial class LauncherAutoClickSession : IDisposable
{
    private const string ResourceName = "PwAutoClick.dll";

    private readonly string _dllPath;
    private readonly string _eventName;
    private readonly string _loadedEventName;
    private readonly string _gameStartedEventName;
    private readonly string _revealEventName;
    private readonly string _logPath;
    private readonly PerfectWorldGameConfig _config;

    private nint _eventHandle;
    private nint _loadedEventHandle;
    private nint _gameStartedEventHandle;
    private nint _revealEventHandle;

    private int _readySignalled;
    private int _gameStartedSignalled;
    private int _revealSignalled;
    private bool _disposed;

    private LauncherAutoClickSession(
        string dllPath,
        string eventName,
        string loadedEventName,
        string gameStartedEventName,
        string revealEventName,
        string logPath,
        nint eventHandle,
        nint loadedEventHandle,
        nint gameStartedEventHandle,
        nint revealEventHandle,
        bool cloakLauncher,
        PerfectWorldGameConfig config)
    {
        _dllPath = dllPath;
        _eventName = eventName;
        _loadedEventName = loadedEventName;
        _gameStartedEventName = gameStartedEventName;
        _revealEventName = revealEventName;
        _logPath = logPath;
        _eventHandle = eventHandle;
        _loadedEventHandle = loadedEventHandle;
        _gameStartedEventHandle = gameStartedEventHandle;
        _revealEventHandle = revealEventHandle;
        CloakLauncher = cloakLauncher;
        _config = config;
    }

    /// <summary>Diagnostic log written by the injected DLL, surfaced so callers can point the user at it.</summary>
    public string DllLogPath => _logPath;

    /// <summary>Whether Ghost/Cloak mode is enabled for this launch session.</summary>
    public bool CloakLauncher { get; }

    /// <summary>Whether <see cref="SignalReveal"/> has already been triggered.</summary>
    public bool IsRevealSignalled => Volatile.Read(ref _revealSignalled) != 0;

    /// <summary>
    ///     Prepares an auto-click / Ghost Launcher session: extracts the helper DLL to a per-user temp location and
    ///     creates the named manual-reset lifecycle events.
    /// </summary>
    public static bool TryCreate(PerfectWorldGameConfig config, bool cloakLauncher, out LauncherAutoClickSession? session)
    {
        session = null;
        nint readyHandle = nint.Zero;
        nint loadedHandle = nint.Zero;
        nint gameHandle = nint.Zero;
        nint revealHandle = nint.Zero;
        try
        {
            var baseDir = Path.Combine(Path.GetTempPath(), "CollapsePwPlugin");
            Directory.CreateDirectory(baseDir);

            var dllPath = ExtractDll(baseDir);
            if (dllPath is null) return false;

            var logPath = Path.Combine(baseDir, "PwAutoClick.log");
            var token = Guid.NewGuid().ToString("N");
            var eventName = $"Local\\PwAutoClick_{token}";
            var loadedEventName = $"Local\\PwAutoClickLoaded_{token}";
            var gameEventName = $"Local\\PwAutoClickGame_{token}";
            var revealEventName = $"Local\\PwAutoClickReveal_{token}";

            readyHandle = NativeMethods.CreateEventW(nint.Zero, manualReset: true, initialState: false, eventName);
            loadedHandle = NativeMethods.CreateEventW(nint.Zero, manualReset: true, initialState: false, loadedEventName);
            gameHandle = NativeMethods.CreateEventW(nint.Zero, manualReset: true, initialState: false, gameEventName);
            revealHandle = NativeMethods.CreateEventW(nint.Zero, manualReset: true, initialState: false, revealEventName);

            if (readyHandle == nint.Zero || loadedHandle == nint.Zero ||
                gameHandle == nint.Zero || revealHandle == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] CreateEventW failed (err {Err}); auto-click disabled for this launch.",
                    Marshal.GetLastPInvokeError());
                CloseIfNonZero(readyHandle);
                CloseIfNonZero(loadedHandle);
                CloseIfNonZero(gameHandle);
                CloseIfNonZero(revealHandle);
                return false;
            }

            session = new LauncherAutoClickSession(
                dllPath,
                eventName,
                loadedEventName,
                gameEventName,
                revealEventName,
                logPath,
                readyHandle,
                loadedHandle,
                gameHandle,
                revealHandle,
                cloakLauncher,
                config);
            return true;
        }
        catch (Exception e)
        {
            CloseIfNonZero(readyHandle);
            CloseIfNonZero(loadedHandle);
            CloseIfNonZero(gameHandle);
            CloseIfNonZero(revealHandle);
            SharedStatic.InstanceLogger?.LogWarning(e, "[PWAutoClick] Could not prepare auto-click session.");
            return false;
        }
    }

    /// <summary>
    ///     Passes the auto-click and Ghost Launcher configuration to the child process through inherited environment
    ///     variables. Must be called on <see cref="ProcessStartInfo.Environment"/> before launching.
    /// </summary>
    public void PopulateEnvironment(IDictionary<string, string?> environment)
    {
        environment["PWAC_OBJ"] = _config.LauncherAutoClickContextObjectName;
        environment["PWAC_METHOD"] = _config.LauncherAutoClickMethodName;
        environment["PWAC_EVENT"] = _eventName;
        environment["PWAC_LOADED_EVENT"] = _loadedEventName;
        environment["PWAC_GAME_STARTED_EVENT"] = _gameStartedEventName;
        environment["PWAC_REVEAL_EVENT"] = _revealEventName;
        environment["PWAC_CLOAK"] = CloakLauncher ? "1" : "0";
        environment["PWAC_LOG"] = _logPath;
    }

    /// <summary>
    ///     Creates the launcher process suspended (<c>CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT</c>), queues
    ///     <c>LoadLibraryW(_dllPath)</c> via <c>QueueUserAPC</c> on the initial thread so hooks install synchronously
    ///     in <c>NtTestAlert()</c> before <c>WinMain</c> runs, resumes the thread, and confirms DLL load (falling back
    ///     to <c>CreateRemoteThread</c> if the APC does not signal within 1500 ms).
    /// </summary>
    /// <returns>
    ///     <see langword="true"/> if the child process was successfully created and resumed (even if DLL injection
    ///     failed, in which case <paramref name="injected"/> is <see langword="false"/>); <see langword="false"/> if
    ///     <c>CreateProcessW</c> itself failed and no process was created.
    /// </returns>
    public unsafe bool TryStartSuspendedAndInject(
        ProcessStartInfo startInfo,
        [NotNullWhen(true)] out Process? process,
        out bool injected)
    {
        process = null;
        injected = false;
        if (_disposed) return false;

        string exePath = startInfo.FileName;
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        string fullCmdLine = string.IsNullOrWhiteSpace(startInfo.Arguments)
            ? $"\"{exePath}\""
            : $"\"{exePath}\" {startInfo.Arguments}";
        char[] cmdLineChars = (fullCmdLine + '\0').ToCharArray();

        char[] envBlockChars = BuildUnicodeEnvironmentBlock(startInfo.Environment);
        string? workingDir = string.IsNullOrWhiteSpace(startInfo.WorkingDirectory)
            ? null
            : startInfo.WorkingDirectory;

        var si = new NativeMethods.STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<NativeMethods.STARTUPINFOW>()
        };
        NativeMethods.PROCESS_INFORMATION pi;

        bool created;
        int createErr = 0;
        fixed (char* cmdPtr = cmdLineChars)
        fixed (char* envPtr = envBlockChars)
        {
            created = NativeMethods.CreateProcessW(
                exePath,
                cmdPtr,
                nint.Zero,
                nint.Zero,
                inheritHandles: false,
                NativeMethods.CREATE_SUSPENDED | NativeMethods.CREATE_UNICODE_ENVIRONMENT,
                envPtr,
                workingDir,
                ref si,
                out pi);
            if (!created)
                createErr = Marshal.GetLastPInvokeError();
        }

        if (!created)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] CreateProcessW(CREATE_SUSPENDED) failed for '{Exe}' (err {Err}).",
                exePath, createErr);
            return false;
        }

        bool resumed = false;
        bool apcQueued = false;
        uint pid = pi.dwProcessId;
        try
        {
            var kernel32 = NativeMethods.GetModuleHandleW("kernel32.dll");
            var loadLibrary = kernel32 == nint.Zero
                ? nint.Zero
                : NativeMethods.GetProcAddress(kernel32, "LoadLibraryW");

            if (loadLibrary != nint.Zero)
            {
                var pathBytes = Encoding.Unicode.GetBytes(_dllPath + '\0');
                var remoteMem = NativeMethods.VirtualAllocEx(
                    pi.hProcess, nint.Zero, (nuint)pathBytes.Length,
                    NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE,
                    NativeMethods.PAGE_READWRITE);

                if (remoteMem != nint.Zero)
                {
                    if (NativeMethods.WriteProcessMemory(pi.hProcess, remoteMem, pathBytes, (nuint)pathBytes.Length, out _))
                    {
                        uint qrc = NativeMethods.QueueUserAPC(loadLibrary, pi.hThread, (nuint)remoteMem);
                        if (qrc != 0)
                        {
                            apcQueued = true;
                        }
                        else
                        {
                            SharedStatic.InstanceLogger?.LogWarning(
                                "[PWAutoClick] QueueUserAPC failed for pid {Pid} (err {Err}); will fall back to CreateRemoteThread.",
                                pid, Marshal.GetLastPInvokeError());
                            NativeMethods.VirtualFreeEx(pi.hProcess, remoteMem, nuint.Zero, NativeMethods.MEM_RELEASE);
                        }
                    }
                    else
                    {
                        SharedStatic.InstanceLogger?.LogWarning(
                            "[PWAutoClick] WriteProcessMemory failed for pid {Pid} (err {Err}).",
                            pid, Marshal.GetLastPInvokeError());
                        NativeMethods.VirtualFreeEx(pi.hProcess, remoteMem, nuint.Zero, NativeMethods.MEM_RELEASE);
                    }
                }
                else
                {
                    SharedStatic.InstanceLogger?.LogWarning(
                        "[PWAutoClick] VirtualAllocEx failed for pid {Pid} (err {Err}).",
                        pid, Marshal.GetLastPInvokeError());
                }
            }

            NativeMethods.ResumeThread(pi.hThread);
            resumed = true;

            if (apcQueued && _loadedEventHandle != nint.Zero)
            {
                uint wr = NativeMethods.WaitForSingleObject(_loadedEventHandle, 1500);
                if (wr == NativeMethods.WAIT_OBJECT_0)
                {
                    injected = true;
                    SharedStatic.InstanceLogger?.LogInformation(
                        "[PWAutoClick] Pre-main APC injection confirmed for pid {Pid} (cloak={Cloak}). Log: {Log}",
                        pid, CloakLauncher, _logPath);
                }
                else
                {
                    SharedStatic.InstanceLogger?.LogWarning(
                        "[PWAutoClick] Pre-main APC loaded-event wait returned {Wait} for pid {Pid}; falling back to CreateRemoteThread.",
                        wr, pid);
                }
            }

            if (!injected)
            {
                injected = Inject((int)pid);
            }

            try
            {
                process = Process.GetProcessById((int)pid);
            }
            catch (ArgumentException)
            {
                // Process already exited instantaneously; still report failure to wrap so caller can handle cleanly.
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] Process pid {Pid} exited immediately after resume.", pid);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogWarning(ex,
                "[PWAutoClick] Exception while driving suspended launcher pid {Pid}.", pid);
            if (process is null)
            {
                try { process = Process.GetProcessById((int)pid); }
                catch { /* exited */ }
            }
            return process is not null;
        }
        finally
        {
            // SAFETY INVARIANT: never leave the vendor launcher stranded suspended in the background.
            if (!resumed && pi.hThread != nint.Zero)
                NativeMethods.ResumeThread(pi.hThread);
            CloseIfNonZero(pi.hThread);
            CloseIfNonZero(pi.hProcess);
        }
    }

    /// <summary>
    ///     Loads <c>PwAutoClick.dll</c> into an already-running launcher via <c>CreateRemoteThread(LoadLibraryW)</c>.
    ///     Used as a fallback if <see cref="TryStartSuspendedAndInject"/> did not confirm APC load.
    /// </summary>
    public bool Inject(int processId)
    {
        if (_disposed) return false;

        nint hProc = nint.Zero;
        nint remoteMem = nint.Zero;
        nint hThread = nint.Zero;
        var remoteThreadDone = false;
        try
        {
            hProc = NativeMethods.OpenProcess(NativeMethods.ProcessInjectAccess, false, (uint)processId);
            if (hProc == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] OpenProcess({Pid}) failed (err {Err}).", processId, Marshal.GetLastPInvokeError());
                return false;
            }

            var kernel32 = NativeMethods.GetModuleHandleW("kernel32.dll");
            var loadLibrary = kernel32 == nint.Zero ? nint.Zero : NativeMethods.GetProcAddress(kernel32, "LoadLibraryW");
            if (loadLibrary == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning("[PWAutoClick] Could not resolve LoadLibraryW.");
                return false;
            }

            var pathBytes = Encoding.Unicode.GetBytes(_dllPath + '\0');
            remoteMem = NativeMethods.VirtualAllocEx(hProc, nint.Zero, (nuint)pathBytes.Length,
                NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE, NativeMethods.PAGE_READWRITE);
            if (remoteMem == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] VirtualAllocEx failed (err {Err}).", Marshal.GetLastPInvokeError());
                return false;
            }

            if (!NativeMethods.WriteProcessMemory(hProc, remoteMem, pathBytes, (nuint)pathBytes.Length, out _))
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] WriteProcessMemory failed (err {Err}).", Marshal.GetLastPInvokeError());
                return false;
            }

            hThread = NativeMethods.CreateRemoteThread(hProc, nint.Zero, nuint.Zero, loadLibrary, remoteMem, 0, out _);
            if (hThread == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] CreateRemoteThread failed (err {Err}).", Marshal.GetLastPInvokeError());
                return false;
            }

            var wait = NativeMethods.WaitForSingleObject(hThread, 30_000);
            uint exitCode = 0;
            if (wait == NativeMethods.WAIT_OBJECT_0)
            {
                NativeMethods.GetExitCodeThread(hThread, out exitCode);
                remoteThreadDone = true;
            }

            SharedStatic.InstanceLogger?.LogInformation(
                "[PWAutoClick] Injected {Dll} into launcher pid {Pid} via CreateRemoteThread (wait={Wait}, handle low32={Code:X8}). Log: {Log}",
                Path.GetFileName(_dllPath), processId, wait, exitCode, _logPath);

            return wait == NativeMethods.WAIT_OBJECT_0 && exitCode != 0;
        }
        catch (Exception e)
        {
            SharedStatic.InstanceLogger?.LogWarning(e, "[PWAutoClick] Injection threw; auto-click unavailable.");
            return false;
        }
        finally
        {
            var remoteBufferStillInUse = hThread != nint.Zero && !remoteThreadDone;
            if (remoteMem != nint.Zero && hProc != nint.Zero && !remoteBufferStillInUse)
                NativeMethods.VirtualFreeEx(hProc, remoteMem, nuint.Zero, NativeMethods.MEM_RELEASE);
            CloseIfNonZero(hThread);
            CloseIfNonZero(hProc);
        }
    }

    /// <summary>Releases the injected DLL to press the Play button. Idempotent and thread-safe.</summary>
    public void SignalReady()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _readySignalled, 1) != 0) return;

        if (_eventHandle != nint.Zero && NativeMethods.SetEvent(_eventHandle))
            SharedStatic.InstanceLogger?.LogInformation("[PWAutoClick] Signalled launcher-ready; firing button click.");
        else
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] SetEvent(ready) failed (err {Err}).", Marshal.GetLastPInvokeError());
    }

    /// <summary>
    ///     Signals that the real game client process has appeared so newly shown <c>QGameCoverWnd</c> in-game overlays
    ///     remain uncloaked while the storefront launcher <c>MainWindow</c> stays hidden. Idempotent and thread-safe.
    /// </summary>
    public void SignalGameStarted()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _gameStartedSignalled, 1) != 0) return;

        if (_gameStartedEventHandle != nint.Zero && NativeMethods.SetEvent(_gameStartedEventHandle))
            SharedStatic.InstanceLogger?.LogInformation("[PWAutoClick] Signalled game-started; post-launch overlays uncloaked.");
        else
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] SetEvent(game-started) failed (err {Err}).", Marshal.GetLastPInvokeError());
    }

    /// <summary>
    ///     Immediately uncloaks and foregrounds the official launcher window (used when a conflict/download/error
    ///     dialog or watchdog timeout needs user attention). Idempotent and thread-safe.
    /// </summary>
    public void SignalReveal(string reason)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _revealSignalled, 1) != 0) return;

        if (_revealEventHandle != nint.Zero && NativeMethods.SetEvent(_revealEventHandle))
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] Auto-revealing cloaked launcher window (reason: {Reason}).", reason);
        else
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] SetEvent(reveal) failed for reason '{Reason}' (err {Err}).",
                reason, Marshal.GetLastPInvokeError());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CloseIfNonZero(Interlocked.Exchange(ref _eventHandle, nint.Zero));
        CloseIfNonZero(Interlocked.Exchange(ref _loadedEventHandle, nint.Zero));
        CloseIfNonZero(Interlocked.Exchange(ref _gameStartedEventHandle, nint.Zero));
        CloseIfNonZero(Interlocked.Exchange(ref _revealEventHandle, nint.Zero));
    }

    private static void CloseIfNonZero(nint handle)
    {
        if (handle != nint.Zero)
            NativeMethods.CloseHandle(handle);
    }

    /// <summary>
    ///     Builds a Win32 Unicode environment block (<c>Key=Value\0...KeyN=ValueN\0\0</c>), sorted case-insensitively
    ///     as required by <c>CreateProcessW(..., CREATE_UNICODE_ENVIRONMENT, ...)</c>.
    /// </summary>
    private static char[] BuildUnicodeEnvironmentBlock(IDictionary<string, string?> environment)
    {
        var entries = new List<KeyValuePair<string, string>>(environment.Count);
        foreach (var kv in environment)
        {
            if (string.IsNullOrEmpty(kv.Key) || kv.Value is null) continue;
            entries.Add(new KeyValuePair<string, string>(kv.Key, kv.Value));
        }

        entries.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key));

        var sb = new StringBuilder(entries.Count * 64 + 2);
        foreach (var kv in entries)
        {
            sb.Append(kv.Key);
            sb.Append('=');
            sb.Append(kv.Value);
            sb.Append('\0');
        }

        if (sb.Length == 0)
            sb.Append('\0');
        sb.Append('\0');
        return sb.ToString().ToCharArray();
    }

    /// <summary>
    ///     Writes the embedded helper DLL to <paramref name="baseDir"/> under a content-hashed name so distinct
    ///     builds never collide and a copy already loaded by a previous launch is never overwritten.
    /// </summary>
    private static string? ExtractDll(string baseDir)
    {
        var assembly = typeof(LauncherAutoClickSession).Assembly;
        using var resource = assembly.GetManifestResourceStream(ResourceName);
        if (resource is null)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] Embedded resource '{Res}' not found; auto-click unavailable (native DLL not built?).",
                ResourceName);
            return null;
        }

        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();

        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        var dllPath = Path.Combine(baseDir, $"PwAutoClick_{hash}.dll");

        if (!File.Exists(dllPath) || new FileInfo(dllPath).Length != bytes.Length)
        {
            var tmp = dllPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                File.Move(tmp, dllPath, overwrite: true);
            }
            catch (IOException)
            {
                try { File.Delete(tmp); } catch { /* best-effort */ }
                if (!File.Exists(dllPath)) throw;
            }
        }

        return dllPath;
    }

    private static partial class NativeMethods
    {
        internal const uint MEM_COMMIT = 0x1000;
        internal const uint MEM_RESERVE = 0x2000;
        internal const uint MEM_RELEASE = 0x8000;
        internal const uint PAGE_READWRITE = 0x04;
        internal const uint WAIT_OBJECT_0 = 0x0;

        internal const uint CREATE_SUSPENDED = 0x00000004;
        internal const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        // PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ
        internal const uint ProcessInjectAccess = 0x0002 | 0x0400 | 0x0008 | 0x0020 | 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        internal struct STARTUPINFOW
        {
            public uint cb;
            public nint lpReserved;
            public nint lpDesktop;
            public nint lpTitle;
            public uint dwX;
            public uint dwY;
            public uint dwXSize;
            public uint dwYSize;
            public uint dwXCountChars;
            public uint dwYCountChars;
            public uint dwFillAttribute;
            public uint dwFlags;
            public ushort wShowWindow;
            public ushort cbReserved2;
            public nint lpReserved2;
            public nint hStdInput;
            public nint hStdOutput;
            public nint hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROCESS_INFORMATION
        {
            public nint hProcess;
            public nint hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe partial bool CreateProcessW(
            string? applicationName,
            char* commandLine,
            nint processAttributes,
            nint threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
            uint creationFlags,
            void* environment,
            string? currentDirectory,
            ref STARTUPINFOW startupInfo,
            out PROCESS_INFORMATION processInformation);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial uint QueueUserAPC(nint pfnAPC, nint hThread, nuint dwData);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial uint ResumeThread(nint hThread);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
            uint processId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CloseHandle(nint handle);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial nint VirtualAllocEx(nint process, nint address, nuint size, uint allocationType,
            uint protect);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool VirtualFreeEx(nint process, nint address, nuint size, uint freeType);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool WriteProcessMemory(nint process, nint baseAddress, ReadOnlySpan<byte> buffer,
            nuint size, out nuint written);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial nint CreateRemoteThread(nint process, nint threadAttributes, nuint stackSize,
            nint startAddress, nint parameter, uint creationFlags, out uint threadId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial uint WaitForSingleObject(nint handle, uint milliseconds);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetExitCodeThread(nint thread, out uint exitCode);

        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        internal static partial nint GetModuleHandleW(string moduleName);

        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint GetProcAddress(nint module, string procName);

        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        internal static partial nint CreateEventW(nint attributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset,
            [MarshalAs(UnmanagedType.Bool)] bool initialState, string? name);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetEvent(nint handle);
    }
}
