using System;
using System.Buffers.Binary;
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
///     official launcher window completely ("Ghost Launcher") — by injecting <c>PwAutoClick.dll</c> (x64) or
///     <c>PwAutoClick_x86.dll</c> (WOW64 x86, e.g. Tower of Fantasy CN <c>WmgpMobileGame.exe</c>) into the vendor
///     launcher process before <c>WinMain</c> executes (<c>CREATE_SUSPENDED</c> + <c>QueueUserAPC</c> /
///     <c>RtlQueueApcWow64Thread</c> with <c>CreateRemoteThread</c> fallback).
/// </summary>
internal sealed partial class LauncherAutoClickSession : IDisposable
{
    private const string ResourceNameX64 = "PwAutoClick.dll";
    private const string ResourceNameX86 = "PwAutoClick_x86.dll";

    private const ushort ImageFileMachineI386  = 0x014C;
    private const ushort ImageFileMachineAmd64 = 0x8664;

    private static uint  s_wow64LoadLibraryWRva;
    private static nuint s_wow64Kernel32Base;

    private readonly string _dllPath;
    private readonly bool _isTargetX86;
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
        bool isTargetX86,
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
        _isTargetX86 = isTargetX86;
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
    ///     Prepares an auto-click / Ghost Launcher session: detects whether <paramref name="targetExecutablePath"/> is
    ///     x64 or WOW64 x86, extracts the matching embedded helper DLL, and creates the named lifecycle events.
    /// </summary>
    public static bool TryCreate(
        PerfectWorldGameConfig config,
        string targetExecutablePath,
        bool cloakLauncher,
        out LauncherAutoClickSession? session)
    {
        session = null;
        nint readyHandle = nint.Zero;
        nint loadedHandle = nint.Zero;
        nint gameHandle = nint.Zero;
        nint revealHandle = nint.Zero;
        try
        {
            if (!TryDetectTargetIsX86(targetExecutablePath, out bool isTargetX86))
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] Unsupported or unreadable PE header for '{Exe}'; auto-click disabled.",
                    targetExecutablePath);
                return false;
            }

            var baseDir = Path.Combine(Path.GetTempPath(), "CollapsePwPlugin");
            Directory.CreateDirectory(baseDir);

            var dllPath = ExtractDll(baseDir, isTargetX86);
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
                isTargetX86,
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
    ///     <c>LoadLibraryW(_dllPath)</c> via <c>QueueUserAPC</c> (x64) or <c>RtlQueueApcWow64Thread</c> (WOW64 x86) on
    ///     the initial thread so hooks install synchronously in <c>NtTestAlert()</c> before <c>WinMain</c> runs,
    ///     resumes the thread, and confirms DLL load (falling back to <c>CreateRemoteThread</c> if needed).
    /// </summary>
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

        // Pre-resolve LoadLibraryW before creating the suspended child (for WOW64 x86 targets this caches the
        // KnownDlls32\kernel32.dll base + LoadLibraryW RVA before the suspended child even starts).
        nint preMainLoadLibrary = ResolveLoadLibraryWForTarget(nint.Zero);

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
            if (preMainLoadLibrary != nint.Zero)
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
                        if (_isTargetX86)
                        {
                            int ntStatus = NativeMethods.RtlQueueApcWow64Thread(
                                pi.hThread, preMainLoadLibrary, remoteMem, nint.Zero, nint.Zero);
                            if (ntStatus >= 0)
                            {
                                apcQueued = true;
                            }
                            else
                            {
                                SharedStatic.InstanceLogger?.LogWarning(
                                    "[PWAutoClick] RtlQueueApcWow64Thread failed for WOW64 pid {Pid} (NTSTATUS 0x{Status:X8}); will fall back to CreateRemoteThread.",
                                    pid, ntStatus);
                                NativeMethods.VirtualFreeEx(pi.hProcess, remoteMem, nuint.Zero, NativeMethods.MEM_RELEASE);
                            }
                        }
                        else
                        {
                            uint qrc = NativeMethods.QueueUserAPC(preMainLoadLibrary, pi.hThread, (nuint)remoteMem);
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
                        "[PWAutoClick] Pre-main {Arch} APC injection confirmed for pid {Pid} (cloak={Cloak}). Log: {Log}",
                        _isTargetX86 ? "WOW64-x86" : "x64", pid, CloakLauncher, _logPath);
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
    ///     Loads the helper DLL into an already-running launcher via <c>CreateRemoteThread(LoadLibraryW)</c>.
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

            var loadLibrary = ResolveLoadLibraryWForTarget(hProc);
            if (loadLibrary == nint.Zero)
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[PWAutoClick] Could not resolve {Arch} LoadLibraryW for pid {Pid}.",
                    _isTargetX86 ? "WOW64-x86" : "x64", processId);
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

    private nint ResolveLoadLibraryWForTarget(nint hRunningTargetProcess)
    {
        if (!_isTargetX86)
        {
            var kernel32 = NativeMethods.GetModuleHandleW("kernel32.dll");
            return kernel32 == nint.Zero ? nint.Zero : NativeMethods.GetProcAddress(kernel32, "LoadLibraryW");
        }

        return ResolveWow64LoadLibraryW(hRunningTargetProcess);
    }

    private static nint ResolveWow64LoadLibraryW(nint hRunningTargetProcess)
    {
        uint rva = Volatile.Read(ref s_wow64LoadLibraryWRva);
        if (rva == 0)
        {
            string sysWow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            if (string.IsNullOrEmpty(sysWow64)) return nint.Zero;

            string wowKernel32Path = Path.Combine(sysWow64, "kernel32.dll");
            if (!TryGetPeExportRva(wowKernel32Path, "LoadLibraryW", out rva) || rva == 0)
                return nint.Zero;

            Volatile.Write(ref s_wow64LoadLibraryWRva, rva);
        }

        // 1. If a running WOW64 target process handle was supplied (post-resume fallback), inspect it directly
        //    (polling briefly in case the 32-bit loader is still finishing early initialization).
        if (hRunningTargetProcess != nint.Zero)
        {
            for (int attempt = 0; attempt < 25; attempt++)
            {
                if (TryFindWow64ModuleBase(hRunningTargetProcess, "kernel32.dll", out nuint targetBase) && targetBase != 0)
                {
                    s_wow64Kernel32Base = targetBase;
                    return (nint)(targetBase + rva);
                }
                Thread.Sleep(10);
            }
        }

        // 2. KnownDlls32\kernel32.dll shares a single session-wide base address across all WOW64 processes.
        if (s_wow64Kernel32Base != 0)
            return (nint)(s_wow64Kernel32Base + rva);

        // 3. Scan existing WOW64 processes on the machine for kernel32.dll's 32-bit base address.
        try
        {
            foreach (Process proc in Process.GetProcesses())
            {
                nint h = nint.Zero;
                try
                {
                    h = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_VM_READ,
                        false,
                        (uint)proc.Id);
                    if (h == nint.Zero) continue;
                    if (!NativeMethods.IsWow64Process(h, out bool isWow64) || !isWow64) continue;
                    if (TryFindWow64ModuleBase(h, "kernel32.dll", out nuint existingBase) && existingBase != 0)
                    {
                        s_wow64Kernel32Base = existingBase;
                        return (nint)(existingBase + rva);
                    }
                }
                catch
                {
                    // Skip inaccessible processes.
                }
                finally
                {
                    CloseIfNonZero(h);
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Fall through to one-shot SysWOW64 probe.
        }

        // 4. If zero 32-bit processes are running on the system, briefly spawn SysWOW64\cmd.exe hidden (once per
        //    host session, ~10 ms) to read KnownDlls32\kernel32.dll's base address cleanly via documented PSAPI.
        if (TryProbeWow64Kernel32BaseFromHiddenHelper(out nuint probedBase) && probedBase != 0)
        {
            s_wow64Kernel32Base = probedBase;
            return (nint)(probedBase + rva);
        }

        return nint.Zero;
    }

    private static unsafe bool TryProbeWow64Kernel32BaseFromHiddenHelper(out nuint kernel32Base)
    {
        kernel32Base = 0;
        string sysWow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        if (string.IsNullOrEmpty(sysWow64)) return false;

        string helperExe = Path.Combine(sysWow64, "cmd.exe");
        if (!File.Exists(helperExe)) return false;

        char[] cmdLine = $"\"{helperExe}\" /k\0".ToCharArray();
        var si = new NativeMethods.STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<NativeMethods.STARTUPINFOW>()
        };
        NativeMethods.PROCESS_INFORMATION pi;
        bool created;
        fixed (char* cmdPtr = cmdLine)
        {
            created = NativeMethods.CreateProcessW(
                helperExe,
                cmdPtr,
                nint.Zero,
                nint.Zero,
                inheritHandles: false,
                NativeMethods.CREATE_NO_WINDOW,
                null,
                sysWow64,
                ref si,
                out pi);
        }

        if (!created) return false;
        try
        {
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(5);
                if (TryFindWow64ModuleBase(pi.hProcess, "kernel32.dll", out kernel32Base) && kernel32Base != 0)
                    return true;
            }
            return false;
        }
        finally
        {
            NativeMethods.TerminateProcess(pi.hProcess, 0);
            NativeMethods.WaitForSingleObject(pi.hProcess, 100);
            CloseIfNonZero(pi.hThread);
            CloseIfNonZero(pi.hProcess);
        }
    }

    private static unsafe bool TryFindWow64ModuleBase(nint hProcess, string targetModuleName, out nuint moduleBase)
    {
        moduleBase = 0;
        Span<nint> modules = stackalloc nint[256];
        uint cb = (uint)(modules.Length * nint.Size);
        fixed (nint* modPtr = modules)
        {
            if (!NativeMethods.K32EnumProcessModulesEx(
                    hProcess, modPtr, cb, out uint cbNeeded, NativeMethods.LIST_MODULES_32BIT) ||
                cbNeeded == 0)
            {
                return false;
            }

            int count = Math.Min(modules.Length, (int)(cbNeeded / (uint)nint.Size));
            Span<char> nameBuf = stackalloc char[128];
            fixed (char* namePtr = nameBuf)
            {
                for (int i = 0; i < count; i++)
                {
                    nint hMod = modules[i];
                    if (hMod == nint.Zero) continue;
                    uint len = NativeMethods.K32GetModuleBaseNameW(hProcess, hMod, namePtr, (uint)nameBuf.Length);
                    if (len == 0 || len >= nameBuf.Length) continue;

                    ReadOnlySpan<char> modName = nameBuf[..(int)len];
                    if (modName.Equals(targetModuleName.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    {
                        moduleBase = (nuint)hMod;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static bool TryDetectTargetIsX86(string exePath, out bool isX86)
    {
        isX86 = false;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;

        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 0x40) return false;

            Span<byte> hdr = stackalloc byte[0x40];
            fs.ReadExactly(hdr);
            if (BinaryPrimitives.ReadUInt16LittleEndian(hdr[..2]) != 0x5A4D) return false;

            int peOffset = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(0x3C, 4));
            if (peOffset < 0x40 || peOffset + 6 > fs.Length) return false;

            fs.Position = peOffset;
            Span<byte> peHdr = stackalloc byte[6];
            fs.ReadExactly(peHdr);
            if (BinaryPrimitives.ReadUInt32LittleEndian(peHdr[..4]) != 0x00004550) return false;

            ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(peHdr.Slice(4, 2));
            if (machine == ImageFileMachineI386)
            {
                isX86 = true;
                return true;
            }
            if (machine == ImageFileMachineAmd64)
            {
                isX86 = false;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryGetPeExportRva(string dllPath, string exportName, out uint exportRva)
    {
        exportRva = 0;
        if (!File.Exists(dllPath)) return false;

        try
        {
            byte[] pe = File.ReadAllBytes(dllPath);
            if (pe.Length < 0x100 || BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(0, 2)) != 0x5A4D)
                return false;

            int ntOff = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(0x3C, 4));
            if (ntOff < 0x40 || ntOff + 24 + 96 + 8 > pe.Length) return false;
            if (BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(ntOff, 4)) != 0x00004550) return false;

            ushort numSections = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(ntOff + 6, 2));
            ushort optSize     = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(ntOff + 20, 2));
            ushort optMagic    = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(ntOff + 24, 2));

            int dataDirOff = optMagic switch
            {
                0x010B => ntOff + 24 + 96,
                0x020B => ntOff + 24 + 112,
                _      => -1
            };
            if (dataDirOff < 0 || dataDirOff + 8 > pe.Length) return false;

            uint expDirRva  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(dataDirOff, 4));
            uint expDirSize = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(dataDirOff + 4, 4));
            if (expDirRva == 0 || expDirSize == 0) return false;

            int secTableOff = ntOff + 24 + optSize;
            if (secTableOff + numSections * 40 > pe.Length) return false;

            int RvaToOffset(uint rva)
            {
                for (int s = 0; s < numSections; s++)
                {
                    int so = secTableOff + s * 40;
                    uint virtSize = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(so + 8, 4));
                    uint virtAddr = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(so + 12, 4));
                    uint rawSize  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(so + 16, 4));
                    uint rawPtr   = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(so + 20, 4));
                    uint span = Math.Max(virtSize, rawSize);
                    if (rva >= virtAddr && rva < virtAddr + span)
                    {
                        uint delta = rva - virtAddr;
                        if (delta >= rawSize) return -1;
                        long fileOff = (long)rawPtr + delta;
                        return fileOff <= pe.Length ? (int)fileOff : -1;
                    }
                }
                return -1;
            }

            int expOff = RvaToOffset(expDirRva);
            if (expOff < 0 || expOff + 40 > pe.Length) return false;

            uint numFuncs  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(expOff + 20, 4));
            uint numNames  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(expOff + 24, 4));
            uint funcsRva  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(expOff + 28, 4));
            uint namesRva  = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(expOff + 32, 4));
            uint ordsRva   = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(expOff + 36, 4));

            int funcsOff = RvaToOffset(funcsRva);
            int namesOff = RvaToOffset(namesRva);
            int ordsOff  = RvaToOffset(ordsRva);
            if (funcsOff < 0 || namesOff < 0 || ordsOff < 0) return false;

            byte[] targetAscii = Encoding.ASCII.GetBytes(exportName);
            for (uint i = 0; i < numNames; i++)
            {
                int nameEntryOff = namesOff + (int)(i * 4);
                if (nameEntryOff + 4 > pe.Length) break;

                uint nameRva = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(nameEntryOff, 4));
                int nameStrOff = RvaToOffset(nameRva);
                if (nameStrOff < 0 || nameStrOff + targetAscii.Length + 1 > pe.Length) continue;

                if (pe.AsSpan(nameStrOff, targetAscii.Length).SequenceEqual(targetAscii) &&
                    pe[nameStrOff + targetAscii.Length] == 0)
                {
                    int ordOff = ordsOff + (int)(i * 2);
                    if (ordOff + 2 > pe.Length) return false;

                    ushort funcIndex = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(ordOff, 2));
                    if (funcIndex >= numFuncs) return false;

                    int fnEntryOff = funcsOff + funcIndex * 4;
                    if (fnEntryOff + 4 > pe.Length) return false;

                    uint fnRva = BinaryPrimitives.ReadUInt32LittleEndian(pe.AsSpan(fnEntryOff, 4));
                    // Reject export forwarders (which point back inside the export directory string table).
                    if (fnRva >= expDirRva && fnRva < expDirRva + expDirSize) return false;

                    exportRva = fnRva;
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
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
    ///     Writes the architecture-matched embedded helper DLL to <paramref name="baseDir"/> under a content-hashed
    ///     name so distinct builds never collide and a copy already loaded by a previous launch is never overwritten.
    /// </summary>
    private static string? ExtractDll(string baseDir, bool isTargetX86)
    {
        string resName = isTargetX86 ? ResourceNameX86 : ResourceNameX64;
        string prefix  = isTargetX86 ? "PwAutoClick_x86_" : "PwAutoClick_";

        var assembly = typeof(LauncherAutoClickSession).Assembly;
        using var resource = assembly.GetManifestResourceStream(resName);
        if (resource is null)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[PWAutoClick] Embedded resource '{Res}' not found; auto-click unavailable (native DLL not built?).",
                resName);
            return null;
        }

        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bytes = buffer.ToArray();

        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
        var dllPath = Path.Combine(baseDir, $"{prefix}{hash}.dll");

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
        internal const uint CREATE_NO_WINDOW = 0x08000000;

        internal const uint PROCESS_VM_READ = 0x0010;
        internal const uint PROCESS_QUERY_INFORMATION = 0x0400;

        // PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ
        internal const uint ProcessInjectAccess = 0x0002 | 0x0400 | 0x0008 | 0x0020 | 0x0010;

        internal const uint LIST_MODULES_32BIT = 0x01;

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

        [LibraryImport("ntdll.dll")]
        internal static partial int RtlQueueApcWow64Thread(
            nint threadHandle,
            nint apcRoutine,
            nint apcRoutineContext,
            nint apcStatusBlock,
            nint apcReserved);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool IsWow64Process(nint hProcess, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe partial bool K32EnumProcessModulesEx(
            nint hProcess,
            nint* lphModule,
            uint cb,
            out uint lpcbNeeded,
            uint dwFilterFlag);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static unsafe partial uint K32GetModuleBaseNameW(
            nint hProcess,
            nint hModule,
            char* lpBaseName,
            uint nSize);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial uint ResumeThread(nint hThread);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        internal static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
            uint processId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool CloseHandle(nint handle);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool TerminateProcess(nint hProcess, uint uExitCode);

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
