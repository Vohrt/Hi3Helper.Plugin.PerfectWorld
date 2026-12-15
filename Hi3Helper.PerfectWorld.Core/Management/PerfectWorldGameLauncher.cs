using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;
using RunGameFromGameManagerContext =
    Hi3Helper.Plugin.Core.Utility.GameManagerExtension.RunGameFromGameManagerContext;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     Reusable game-launch driver for Perfect World pw_sdk titles. Driven by <see cref="PerfectWorldGameConfig"/>
///     and per-game <see cref="PerfectWorldGameSettingsStore"/> preferences, with UAC elevation fallback and
///     <c>PROCESS_QUERY_LIMITED_INFORMATION</c>-based process tracking so non-elevated Collapse hosts accurately
///     track elevated Perfect World launchers and game clients.
/// </summary>
public sealed partial class PerfectWorldGameLauncher
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorElevationRequired = 740;

    /// <summary>
    ///     True while a plugin-driven silent launch is in flight (from just before the vendor launcher is started
    ///     until the game has exited and the launcher tree has been cleaned up).
    /// </summary>
    private volatile bool _silentLaunchSessionActive;

    /// <summary>Local-time ticks of the most recent silent launch, used as a fallback game start time.</summary>
    private long _silentLaunchStartTicks;

    public (bool IsSupported, Task<bool> Task) LaunchGameFromGameManager(
        RunGameFromGameManagerContext context, string? startArgument, bool isRunBoosted,
        ProcessPriorityClass processPriority, CancellationToken token)
    {
        return (true, Impl());

        async Task<bool> Impl()
        {
            if (!TryGetStartingProcessFromContext(context, startArgument,
                    out var initialProcess, out var gameExecutablePath, out var silentPlan))
                return false;

            Process? activeProcess = initialProcess;
            bool silent = silentPlan is not null;

            if (silent)
            {
                Volatile.Write(ref _silentLaunchStartTicks, DateTime.Now.Ticks);
                _silentLaunchSessionActive = true;
            }

            try
            {
                if (silent && !string.IsNullOrEmpty(silentPlan!.SettingsIniPath))
                {
                    var settings = BuildEffectiveLauncherSettings(silentPlan);
                    PatchLauncherSettings(silentPlan.SettingsIniPath, silentPlan.Config, settings);
                }

                var launchStartUtc = DateTime.UtcNow;
                var launcherLogBaseline = silent
                    ? CaptureLauncherLogBaseline(silentPlan!.LauncherDir, silentPlan.Config)
                    : null;

                var autoClickInjected = false;
                if (silent && silentPlan!.AutoClick is not null)
                {
                    if (silentPlan.AutoClick.TryStartSuspendedAndInject(
                            activeProcess.StartInfo, out var startedProcess, out autoClickInjected))
                    {
                        activeProcess.Dispose();
                        activeProcess = startedProcess;
                    }
                    else
                    {
                        if (!TryStartProcessWithElevationFallback(activeProcess, allowShellRunAs: false))
                            return false;
                        autoClickInjected = silentPlan.AutoClick.Inject(activeProcess.Id);
                    }
                }
                else
                {
                    if (!TryStartProcessWithElevationFallback(activeProcess, allowShellRunAs: true))
                        return false;
                }

                try
                {
                    activeProcess.PriorityBoostEnabled = isRunBoosted;
                    activeProcess.PriorityClass = processPriority;
                }
                catch (Exception e)
                {
                    SharedStatic.InstanceLogger.LogWarning(
                        "[PWLauncher::LaunchGame] Could not set process priority (expected when target is elevated): {Msg}",
                        e.Message);
                }

                _ = ReadGameLog(context, token);

                if (silent)
                    await DriveLauncherSilentlyAsync(silentPlan!, launcherLogBaseline!, launchStartUtc, autoClickInjected, token);
                else
                    await WaitForProcessExitSafeAsync(activeProcess, gameExecutablePath, token);

                return true;
            }
            finally
            {
                activeProcess?.Dispose();
                if (silent)
                {
                    _silentLaunchSessionActive = false;
                    silentPlan!.AutoClick?.Dispose();
                }
            }
        }
    }

    public bool IsGameRunning(RunGameFromGameManagerContext context, out bool isGameRunning, out DateTime gameStartTime)
    {
        isGameRunning = false;
        gameStartTime = default;

        // 1) The real game process is the source of truth whenever it exists.
        if (TryGetGameExecutablePath(context, out var gameExecutablePath))
        {
            using var process = FindExecutableProcess(gameExecutablePath);
            if (process != null)
            {
                isGameRunning = true;
                try { gameStartTime = process.StartTime; }
                catch { gameStartTime = GetSilentLaunchStartTimeOrNow(); }
                return true;
            }
        }

        // 2) While our own silent launch is mid-flight, report "running" through UAC + auto-login.
        if (_silentLaunchSessionActive)
        {
            isGameRunning = true;
            gameStartTime = GetSilentLaunchStartTimeOrNow();
        }

        return true;
    }

    public (bool IsSupported, Task<bool> Task) WaitRunningGame(RunGameFromGameManagerContext context,
        CancellationToken token)
    {
        return (true, Impl());

        async Task<bool> Impl()
        {
            while (!token.IsCancellationRequested && _silentLaunchSessionActive)
            {
                try { await Task.Delay(1000, token); }
                catch { return true; }
            }

            if (!TryGetGameExecutablePath(context, out var gameExecutablePath)) return true;

            using var process = FindExecutableProcess(gameExecutablePath);
            if (process != null)
            {
                await WaitForProcessExitSafeAsync(process, gameExecutablePath, token);
            }

            return true;
        }
    }

    public bool KillRunningGame(RunGameFromGameManagerContext context, out bool wasGameRunning,
        out DateTime gameStartTime)
    {
        wasGameRunning = false;
        gameStartTime = default;

        if (TryGetGameExecutablePath(context, out var gameExecutablePath))
        {
            using var process = FindExecutableProcess(gameExecutablePath);
            if (process != null)
            {
                wasGameRunning = true;
                try { gameStartTime = process.StartTime; }
                catch { gameStartTime = GetSilentLaunchStartTimeOrNow(); }

                try { process.Kill(); }
                catch (Exception e) { SharedStatic.InstanceLogger.LogWarning($"[PWLauncher::KillRunningGame] Could not kill game: {e.Message}"); }
            }
        }

        if (TryGetSilentLaunchInfo(context, out var launcherDir, out var baseNames))
            TerminateLauncherTree(launcherDir, baseNames);

        return true;
    }

    /// <summary>
    ///     Starts <paramref name="process"/>, automatically falling back to ShellExecute <c>runas</c> on Win32 error
    ///     740 (<c>ERROR_ELEVATION_REQUIRED</c>) when <paramref name="allowShellRunAs"/> is <see langword="true"/>
    ///     (i.e. no inherited environment variables are needed for DLL injection).
    /// </summary>
    private static bool TryStartProcessWithElevationFallback(Process process, bool allowShellRunAs)
    {
        try
        {
            process.Start();
            return true;
        }
        catch (Win32Exception ex) when (allowShellRunAs && ex.NativeErrorCode == ErrorElevationRequired)
        {
            SharedStatic.InstanceLogger.LogInformation(
                "[PWLauncher::LaunchGame] Target requires elevation (Win32 740); retrying via ShellExecute runas.");
            try
            {
                process.StartInfo.UseShellExecute = true;
                process.StartInfo.Verb = "runas";
                process.Start();
                return true;
            }
            catch (Exception retryEx)
            {
                SharedStatic.InstanceLogger.LogError(retryEx,
                    "[PWLauncher::LaunchGame] Elevated ShellExecute launch failed (or UAC prompt cancelled).");
                return false;
            }
        }
        catch (Exception e)
        {
            SharedStatic.InstanceLogger.LogError(e,
                "[PWLauncher::LaunchGame] Failed to start the launcher/game process.");
            return false;
        }
    }

    /// <summary>
    ///     Waits for <paramref name="process"/> to exit, falling back to
    ///     <see cref="PerfectWorldProcessProbe.WaitForExitWithLimitedAccessAsync"/> when <c>SYNCHRONIZE</c> access is
    ///     denied (Win32 error 5, e.g. a non-elevated Collapse host tracking an elevated game client).
    /// </summary>
    private static async Task WaitForProcessExitSafeAsync(Process process, string expectedExePath, CancellationToken token)
    {
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorAccessDenied && OperatingSystem.IsWindows())
        {
            SharedStatic.InstanceLogger.LogInformation(
                "[PWLauncher] WaitForExitAsync returned Access Denied for PID {Pid}; switching to limited-access exit polling.",
                process.Id);
            try
            {
                await PerfectWorldProcessProbe.WaitForExitWithLimitedAccessAsync(process.Id, expectedExePath, token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* cancelled */ }
            catch (Exception pollEx)
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PWLauncher] Limited-access exit wait ended for PID {Pid}: {Msg}", process.Id, pollEx.Message);
            }
        }
        catch (OperationCanceledException)
        {
            // Caller cancelled wait.
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning(
                "[PWLauncher] WaitForExitAsync ended for PID {Pid}: {Msg}", process.Id, ex.Message);
        }
    }

    private static Process? FindExecutableProcess(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath)) return null;

        string normalizedTarget = Path.GetFullPath(executablePath);
        string executableName = Path.GetFileNameWithoutExtension(normalizedTarget);

        Process[] processes;
        try { processes = Process.GetProcessesByName(executableName); }
        catch { return null; }

        Process? returnProcess = null;

        foreach (Process process in processes)
        {
            bool match = false;
            if (OperatingSystem.IsWindows())
            {
                // QueryFullProcessImageNameW with PROCESS_QUERY_LIMITED_INFORMATION works across UAC boundaries,
                // preventing collisions such as P5X's root shim P5X.exe vs client\pc\P5X.exe.
                string? actualPath = PerfectWorldProcessProbe.TryGetFullImagePath(process.Id);
                if (!string.IsNullOrEmpty(actualPath))
                {
                    match = string.Equals(Path.GetFullPath(actualPath), normalizedTarget,
                        StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    try
                    {
                        string? mainFile = process.MainModule?.FileName;
                        match = !string.IsNullOrEmpty(mainFile) &&
                                string.Equals(Path.GetFullPath(mainFile), normalizedTarget,
                                    StringComparison.OrdinalIgnoreCase);
                    }
                    catch
                    {
                        match = false;
                    }
                }
            }
            else
            {
                try
                {
                    string? mainFile = process.MainModule?.FileName;
                    match = !string.IsNullOrEmpty(mainFile) &&
                            string.Equals(Path.GetFullPath(mainFile), normalizedTarget,
                                StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    match = true;
                }
            }

            if (match)
            {
                returnProcess = process;
                break;
            }
        }

        foreach (Process process in processes.Where(x => x != returnProcess)) process.Dispose();

        return returnProcess;
    }

    private static bool TryGetGameExecutablePath(RunGameFromGameManagerContext context,
        [NotNullWhen(true)] out string? gameExecutablePath)
    {
        gameExecutablePath = null;
        if (context is not
            {
                GameManager: PerfectWorldGameManager manager, PresetConfig: PluginPresetConfigBase presetConfig
            }) return false;

        manager.GetGamePath(out var gamePath);
        presetConfig.comGet_GameExecutableName(out var executablePath);

        gamePath?.NormalizePathInplace();
        executablePath.NormalizePathInplace();

        if (string.IsNullOrEmpty(gamePath)) return false;

        gameExecutablePath = Path.Combine(gamePath, executablePath);
        return File.Exists(gameExecutablePath);
    }

    private static bool TryGetStartingProcessFromContext(RunGameFromGameManagerContext context,
        string? startArgument, [NotNullWhen(true)] out Process? process,
        [NotNullWhen(true)] out string? gameExecutablePath, out SilentLaunchPlan? silentPlan)
    {
        process = null;
        silentPlan = null;

        if (!TryGetGameExecutablePath(context, out gameExecutablePath)) return false;
        if (context.GameManager is not PerfectWorldGameManager manager) return false;

        manager.GetGamePath(out var gamePath);
        if (string.IsNullOrEmpty(gamePath)) return false;

        var startingExecutablePath = gameExecutablePath;
        var userCustomArgument = startArgument;
        var effectiveArgument = startArgument;
        var workingDirectory = Path.GetDirectoryName(gameExecutablePath);

        var config = manager.Config;
        PerfectWorldSettingsSnapshot settings = PerfectWorldGameSettingsStore.GetFor(config).GetSnapshot();

        var bootstrapperRelativePath = config.LauncherBootstrapperRelativePath;
        var usingBootstrapper = false;
        if (!string.IsNullOrEmpty(bootstrapperRelativePath))
        {
            var bootstrapperPath = Path.Combine(gamePath, bootstrapperRelativePath);
            if (File.Exists(bootstrapperPath))
            {
                usingBootstrapper = true;
                startingExecutablePath = bootstrapperPath;
                workingDirectory = gamePath;
            }
        }

        var silent = usingBootstrapper && config.SilentLaunch;

        // Launch mode selection (from Settings page):
        //   - auto_click (default): inject PwAutoClick.dll when elevated, fallback to /autoplay when not elevated.
        //   - autoplay: skip DLL injection and pass /autoplay directly.
        //   - manual: skip DLL injection and /autoplay; patch autoRun=0 and let the user click "开始游戏".
        bool wantManual    = string.Equals(settings.LaunchMode, PerfectWorldGameSettingsStore.LaunchModeManual, StringComparison.OrdinalIgnoreCase);
        bool wantAutoClick = string.Equals(settings.LaunchMode, PerfectWorldGameSettingsStore.LaunchModeAutoClick, StringComparison.OrdinalIgnoreCase);
        bool wantHideLauncher = silent && !wantManual && settings.HideOfficialLauncher;

        LauncherAutoClickSession? autoClick = null;
        if (silent && wantAutoClick && string.IsNullOrEmpty(userCustomArgument)
            && config.LauncherAutoClickEnabled && !string.IsNullOrEmpty(config.LaunchArgumentsAutoClick)
            && IsProcessElevated()
            && LauncherAutoClickSession.TryCreate(config, startingExecutablePath, wantHideLauncher, out autoClick)
            && autoClick is not null)
        {
            SharedStatic.InstanceLogger.LogInformation(
                "[PWLauncher::LaunchGame] Auto-click launch path active (pre-main DLL injection, cloak={Cloak}); DLL log: {Log}",
                wantHideLauncher, autoClick.DllLogPath);
        }
        else
        {
            autoClick?.Dispose();
            autoClick = null;
        }

        bool useAutoClickSettings = autoClick is not null || wantManual;

        if (usingBootstrapper && string.IsNullOrEmpty(effectiveArgument))
        {
            effectiveArgument = (autoClick is not null || wantManual) && !string.IsNullOrEmpty(config.LaunchArgumentsAutoClick)
                ? config.LaunchArgumentsAutoClick
                : config.LaunchArguments;

            if (wantHideLauncher)
                effectiveArgument = AppendUniqueTokens(effectiveArgument, "/mute", "/disableVideo");
        }

        // Graphics API override:
        //   - Direct game exe launch: append -dx11 / -dx12 directly to the client command line.
        //   - Vendor bootstrapper launch: pass Dx11=1/0 via Config.ini [Setting] (native pw_sdk toggle) and
        //     append gameCmd=-dx12 when explicitly requesting DX12, instead of appending bare -dx11/-dx12 to
        //     NTEGame.exe which ignores raw UE flags.
        string normalizedGraphicsApi = PerfectWorldGameSettingsStore.NormalizeGraphicsApi(settings.GraphicsApi);
        if (config.SupportsGraphicsApiSetting && string.IsNullOrEmpty(userCustomArgument))
        {
            if (usingBootstrapper)
            {
                if (normalizedGraphicsApi == PerfectWorldGameSettingsStore.GraphicsApiDx12)
                    effectiveArgument = AppendUniqueTokens(effectiveArgument, "gameCmd=-dx12");
            }
            else
            {
                effectiveArgument = PerfectWorldGameSettingsStore.ApplyGraphicsApiArguments(
                    effectiveArgument, normalizedGraphicsApi);
            }
        }

        var startInfo = string.IsNullOrEmpty(effectiveArgument)
            ? new ProcessStartInfo(startingExecutablePath)
            : new ProcessStartInfo(startingExecutablePath, effectiveArgument);

        startInfo.WorkingDirectory = workingDirectory;
        startInfo.UseShellExecute = false;

        // Only touch startInfo.Environment when auto-click is active; leaving Environment untouched allows
        // TryStartProcessWithElevationFallback to switch UseShellExecute=true on Win32 740 cleanly.
        autoClick?.PopulateEnvironment(startInfo.Environment);

        process = new Process
        {
            StartInfo = startInfo
        };

        if (silent)
        {
            var launcherDir = Path.GetDirectoryName(Path.Combine(gamePath, bootstrapperRelativePath!)) ?? gamePath;
            var settingsIniPath = string.IsNullOrEmpty(config.LauncherSettingsIniRelativePath)
                ? string.Empty
                : Path.Combine(gamePath, config.LauncherSettingsIniRelativePath);
            silentPlan = new SilentLaunchPlan(launcherDir, gameExecutablePath, settingsIniPath, config, autoClick,
                useAutoClickSettings, wantHideLauncher && autoClick is not null, normalizedGraphicsApi);
        }
        else
        {
            autoClick?.Dispose();
        }

        return true;
    }

    private static async Task ReadGameLog(RunGameFromGameManagerContext context, CancellationToken token)
    {
        if (context is not { PresetConfig: PluginPresetConfigBase presetConfig }) return;

        presetConfig.comGet_GameAppDataPath(out var gameAppDataPath);
        presetConfig.comGet_GameLogFileName(out var gameLogFileName);

        if (string.IsNullOrEmpty(gameAppDataPath) || string.IsNullOrEmpty(gameLogFileName))
            return;

        var gameLogPath = Path.Combine(gameAppDataPath, gameLogFileName);

        var retry = 5;
        while (!File.Exists(gameLogPath) && retry >= 0)
        {
            await Task.Delay(1000, token);
            --retry;
        }

        if (!File.Exists(gameLogPath)) return;

        var printCallback = context.PrintGameLogCallback;

        try
        {
            await using var fileStream =
                File.Open(gameLogPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fileStream);

            fileStream.Position = 0;
            while (!token.IsCancellationRequested)
            {
                while (await reader.ReadLineAsync(token) is { } line) PassStringLineToCallback(printCallback, line);
                await Task.Delay(250, token);
            }
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning($"[PWLauncher::ReadGameLog] Stopped reading log: {ex.Message}");
        }

        return;

        static unsafe void PassStringLineToCallback(GameManagerExtension.PrintGameLog? invoke, string line)
        {
            if (invoke is null) return;
            fixed (char* lineP = line)
            {
                invoke(lineP, line.Length, 0);
            }
        }
    }

    private sealed record SilentLaunchPlan(string LauncherDir, string GameExePath, string SettingsIniPath,
        PerfectWorldGameConfig Config, LauncherAutoClickSession? AutoClick, bool UseAutoClickSettings,
        bool HideOfficialLauncher, string GraphicsApi);

    private static readonly string[] AutoRevealLogMarkers =
    [
        "showLauncherConflictAlert",
        "hostHasFocus:0",
        "show hardware Minimum Requirements WarningDlg",
        "game can not run in the folder",
        "gamePathMaxLen",
        "Initialization error",
        "onBeginDownLoadBadFiles",
        "onBeginUpdateGame",
        "will update, 6",
        "game need update",
        "New version found, please restart to update"
    ];

    private static string AppendUniqueTokens(string? existingArgs, params string[] tokens)
    {
        var parts = string.IsNullOrWhiteSpace(existingArgs)
            ? new List<string>(tokens.Length)
            : new List<string>(existingArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        foreach (var tok in tokens)
        {
            if (string.IsNullOrWhiteSpace(tok)) continue;
            if (!parts.Any(p => p.Equals(tok, StringComparison.OrdinalIgnoreCase)))
                parts.Add(tok);
        }

        return string.Join(' ', parts);
    }

    private static (string Key, string Value)[] BuildEffectiveLauncherSettings(SilentLaunchPlan plan)
    {
        var baseSettings = plan.UseAutoClickSettings && plan.Config.LauncherAutoClickSilentSettings.Length > 0
            ? plan.Config.LauncherAutoClickSilentSettings
            : plan.Config.LauncherSilentSettings;

        if (!plan.Config.SupportsGraphicsApiSetting ||
            plan.GraphicsApi == PerfectWorldGameSettingsStore.GraphicsApiDefault)
            return baseSettings;

        var list = new List<(string Key, string Value)>(baseSettings.Length + 1);
        list.AddRange(baseSettings);
        string dx11Val = plan.GraphicsApi == PerfectWorldGameSettingsStore.GraphicsApiDx11 ? "1" : "0";
        list.Add(("Dx11", dx11Val));
        return list.ToArray();
    }

    private static async Task DriveLauncherSilentlyAsync(SilentLaunchPlan plan,
        Dictionary<string, long> launcherLogBaseline, DateTime launchStartUtc,
        bool autoClickInjected, CancellationToken token)
    {
        var baseNames = plan.Config.LauncherProcessBaseNames ?? [];
        var elevated = IsProcessElevated();

        var autoClickActive = plan.AutoClick is not null && autoClickInjected;

        using var signalCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var signalTask = Task.CompletedTask;
        if (autoClickActive)
            signalTask = Task.Run(
                () => WatchForReadyAndSignalAsync(plan, launcherLogBaseline, launchStartUtc, signalCts.Token),
                CancellationToken.None);

        Process? game = await WaitForGameAppearOrAbortAsync(plan.GameExePath, plan.LauncherDir, baseNames, token);

        if (game is not null && autoClickActive)
            plan.AutoClick!.SignalGameStarted();

        signalCts.Cancel();
        try { await signalTask; } catch { /* best-effort */ }

        if (game is null)
            return;

        using (game)
        {
            await WaitForProcessExitSafeAsync(game, plan.GameExePath, token);
        }

        if (elevated && baseNames.Length > 0)
            TerminateLauncherTree(plan.LauncherDir, baseNames);
    }

    private static async Task<Process?> WaitForGameAppearOrAbortAsync(string gameExePath, string launcherDir,
        string[] baseNames, CancellationToken token)
    {
        var start = DateTime.UtcNow;
        const int fastPollIntervalMs = 100;
        const int slowPollIntervalMs = 1000;
        const double fastPollWindowSeconds = 15.0;
        const double abortAfterTreeDeadSeconds = 10;
        const double hardCapSeconds = 15 * 60;
        double treeDeadForSeconds = 0;

        while (!token.IsCancellationRequested)
        {
            var game = FindExecutableProcess(gameExePath);
            if (game is not null) return game;

            double elapsedSeconds = (DateTime.UtcNow - start).TotalSeconds;
            int intervalMs = elapsedSeconds < fastPollWindowSeconds ? fastPollIntervalMs : slowPollIntervalMs;

            var treeAlive = baseNames.Length > 0 && IsLauncherTreeAlive(launcherDir, baseNames);
            treeDeadForSeconds = treeAlive ? 0 : treeDeadForSeconds + intervalMs / 1000.0;

            if (treeDeadForSeconds >= abortAfterTreeDeadSeconds) return null;
            if (elapsedSeconds >= hardCapSeconds) return null;

            try { await Task.Delay(intervalMs, token); }
            catch { return null; }
        }

        return null;
    }

    private static void ForEachLauncherProcess(string launcherDir, string[] baseNames, Action<Process> action)
    {
        foreach (var name in baseNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var p in procs)
            {
                try
                {
                    bool under;
                    if (OperatingSystem.IsWindows())
                    {
                        bool? limitedCheck = PerfectWorldProcessProbe.IsUnderDirectory(p.Id, launcherDir);
                        if (limitedCheck.HasValue)
                        {
                            under = limitedCheck.Value;
                        }
                        else
                        {
                            try { under = p.MainModule?.FileName?.StartsWith(launcherDir, StringComparison.OrdinalIgnoreCase) ?? false; }
                            catch { under = false; }
                        }
                    }
                    else
                    {
                        try { under = p.MainModule?.FileName?.StartsWith(launcherDir, StringComparison.OrdinalIgnoreCase) ?? false; }
                        catch { under = true; }
                    }

                    if (under) action(p);
                }
                catch { /* best-effort */ }
                finally { p.Dispose(); }
            }
        }
    }

    private static bool IsLauncherTreeAlive(string launcherDir, string[] baseNames)
    {
        var alive = false;
        ForEachLauncherProcess(launcherDir, baseNames, _ => alive = true);
        return alive;
    }

    private static void TerminateLauncherTree(string launcherDir, string[] baseNames)
    {
        ForEachLauncherProcess(launcherDir, baseNames, p =>
        {
            try { if (!p.HasExited) p.Kill(true); }
            catch { /* already gone or access denied */ }
        });
    }

    private static bool IsAuxiliaryLauncherLogFileName(string fileName)
    {
        return fileName.StartsWith("crash", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("installpack", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("QAVSDK", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, long> CaptureLauncherLogBaseline(string launcherDir, PerfectWorldGameConfig config)
    {
        var baseline = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string primaryPath = Path.GetFullPath(Path.Combine(launcherDir, config.LauncherLogRelativePath));
            if (File.Exists(primaryPath))
                baseline[primaryPath] = new FileInfo(primaryPath).Length;

            string? logDir = Path.GetDirectoryName(primaryPath);
            if (!string.IsNullOrEmpty(logDir) && Directory.Exists(logDir))
            {
                foreach (string file in Directory.EnumerateFiles(logDir, "*.log"))
                {
                    if (IsAuxiliaryLauncherLogFileName(Path.GetFileName(file))) continue;
                    string full = Path.GetFullPath(file);
                    baseline[full] = new FileInfo(full).Length;
                }
            }
        }
        catch
        {
            // Best-effort snapshot.
        }

        return baseline;
    }

    private static string ReadSingleLogDelta(string fullPath, Dictionary<string, long> baseline)
    {
        try
        {
            if (!File.Exists(fullPath)) return string.Empty;

            long startOffset = baseline.TryGetValue(fullPath, out long recorded) ? recorded : 0;
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long from = fs.Length < startOffset ? 0 : startOffset;
            if (fs.Length == from) return string.Empty;

            fs.Seek(from, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.Latin1);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadLauncherLogFrom(string launcherDir, Dictionary<string, long> baseline,
        DateTime launchStartUtc, PerfectWorldGameConfig config)
    {
        try
        {
            string primaryPath = Path.GetFullPath(Path.Combine(launcherDir, config.LauncherLogRelativePath));
            string primaryDelta = ReadSingleLogDelta(primaryPath, baseline);

            // Fast path: configured static log path (e.g. NTEGame.log / P5XGame.log) already has new bytes.
            if (!string.IsNullOrEmpty(primaryDelta))
                return primaryDelta;

            // Fallback for pw_sdk launchers using "%1_%2.log" timestamp/PID-suffixed logs under UserData\Log.
            string? logDir = Path.GetDirectoryName(primaryPath);
            if (string.IsNullOrEmpty(logDir) || !Directory.Exists(logDir))
                return string.Empty;

            DateTime thresholdUtc = launchStartUtc.AddSeconds(-3);
            StringBuilder? combined = null;
            foreach (string file in Directory.EnumerateFiles(logDir, "*.log"))
            {
                string fileName = Path.GetFileName(file);
                if (IsAuxiliaryLauncherLogFileName(fileName)) continue;

                string full = Path.GetFullPath(file);
                if (string.Equals(full, primaryPath, StringComparison.OrdinalIgnoreCase)) continue;

                var info = new FileInfo(full);
                bool hasNewBytes = !baseline.TryGetValue(full, out long prevLen) || info.Length != prevLen;
                if (!hasNewBytes && info.LastWriteTimeUtc < thresholdUtc) continue;

                string delta = ReadSingleLogDelta(full, baseline);
                if (string.IsNullOrEmpty(delta)) continue;

                combined ??= new StringBuilder(delta.Length + 128);
                combined.AppendLine(delta);
            }

            return combined?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task WatchForReadyAndSignalAsync(SilentLaunchPlan plan,
        Dictionary<string, long> launcherLogBaseline, DateTime launchStartUtc, CancellationToken token)
    {
        var marker = plan.Config.LauncherAutoClickReadyLogMarker;
        if (plan.AutoClick is null || string.IsNullOrEmpty(marker)) return;

        const int pollIntervalMs = 50;
        const double preReadyRevealTimeoutSeconds = 12.0;
        const double postClickRevealTimeoutSeconds = 6.0;

        var startUtc = DateTime.UtcNow;
        bool readySignalled = false;
        DateTime? readySignalledUtc = null;

        while (!token.IsCancellationRequested)
        {
            var text = ReadLauncherLogFrom(plan.LauncherDir, launcherLogBaseline, launchStartUtc, plan.Config);

            if (!readySignalled && text.Contains(marker, StringComparison.Ordinal))
            {
                readySignalled = true;
                readySignalledUtc = DateTime.UtcNow;
                plan.AutoClick.SignalReady();

                if (!plan.HideOfficialLauncher)
                    return;
            }

            if (plan.HideOfficialLauncher && !plan.AutoClick.IsRevealSignalled)
            {
                foreach (var revealMarker in AutoRevealLogMarkers)
                {
                    if (text.Contains(revealMarker, StringComparison.Ordinal))
                    {
                        plan.AutoClick.SignalReveal($"log marker '{revealMarker}'");
                        return;
                    }
                }

                var nowUtc = DateTime.UtcNow;
                if (!readySignalled && (nowUtc - startUtc).TotalSeconds >= preReadyRevealTimeoutSeconds)
                {
                    plan.AutoClick.SignalReveal($"pre-ready timeout ({preReadyRevealTimeoutSeconds:F0}s)");
                    return;
                }

                if (readySignalled && readySignalledUtc.HasValue &&
                    (nowUtc - readySignalledUtc.Value).TotalSeconds >= postClickRevealTimeoutSeconds)
                {
                    plan.AutoClick.SignalReveal($"post-click game-appear timeout ({postClickRevealTimeoutSeconds:F0}s)");
                    return;
                }
            }

            try { await Task.Delay(pollIntervalMs, token); }
            catch { return; }
        }
    }

    private static void PatchLauncherSettings(string settingsIniPath, PerfectWorldGameConfig config,
        (string Key, string Value)[] settings)
    {
        try
        {
            var desired = settings;
            if (desired.Length == 0) return;

            var sectionName = config.LauncherSettingsSectionName;

            var lines = new List<string>();
            if (File.Exists(settingsIniPath))
                lines.AddRange(File.ReadAllLines(settingsIniPath, Encoding.Latin1));
            else
                Directory.CreateDirectory(Path.GetDirectoryName(settingsIniPath)!);

            var sectionStart = -1;
            var sectionEnd = lines.Count;
            for (var i = 0; i < lines.Count; i++)
            {
                var trimmed = lines[i].Trim();
                if (sectionStart < 0)
                {
                    if (trimmed.Equals(sectionName, StringComparison.OrdinalIgnoreCase)) sectionStart = i;
                }
                else if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                {
                    sectionEnd = i;
                    break;
                }
            }

            if (sectionStart < 0)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length != 0) lines.Add(string.Empty);
                lines.Add(sectionName);
                foreach (var (key, value) in desired) lines.Add($"{key}={value}");
            }
            else
            {
                foreach (var (key, value) in desired)
                {
                    var replaced = false;
                    for (var i = sectionStart + 1; i < sectionEnd; i++)
                    {
                        var trimmed = lines[i].TrimStart();
                        var eq = trimmed.IndexOf('=');
                        if (eq <= 0) continue;

                        var existingKey = trimmed[..eq].Trim();
                        if (!existingKey.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

                        lines[i] = $"{key}={value}";
                        replaced = true;
                        break;
                    }

                    if (!replaced)
                    {
                        lines.Insert(sectionEnd, $"{key}={value}");
                        sectionEnd++;
                    }
                }
            }

            File.WriteAllLines(settingsIniPath, lines, Encoding.Latin1);
        }
        catch (Exception e)
        {
            SharedStatic.InstanceLogger.LogWarning($"[PWLauncher::PatchLauncherSettings] Could not patch launcher settings '{settingsIniPath}': {e.Message}");
        }
    }

    private DateTime GetSilentLaunchStartTimeOrNow()
    {
        var ticks = Volatile.Read(ref _silentLaunchStartTicks);
        return ticks == 0 ? DateTime.Now : new DateTime(ticks, DateTimeKind.Local);
    }

    private static bool TryGetSilentLaunchInfo(RunGameFromGameManagerContext context, out string launcherDir,
        out string[] baseNames)
    {
        launcherDir = string.Empty;
        baseNames = [];

        if (context.GameManager is not PerfectWorldGameManager manager) return false;

        var config = manager.Config;
        if (!config.SilentLaunch || string.IsNullOrEmpty(config.LauncherBootstrapperRelativePath)) return false;

        manager.GetGamePath(out var gamePath);
        if (string.IsNullOrEmpty(gamePath)) return false;

        launcherDir = Path.GetDirectoryName(Path.Combine(gamePath, config.LauncherBootstrapperRelativePath)) ?? gamePath;
        baseNames = config.LauncherProcessBaseNames ?? [];
        return baseNames.Length > 0;
    }

    private static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
