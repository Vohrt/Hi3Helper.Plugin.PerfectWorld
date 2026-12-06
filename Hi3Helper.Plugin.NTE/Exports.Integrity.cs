using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hi3Helper.PerfectWorld.Core.Management;
using Hi3Helper.Plugin.NTE.Management.PresetConfig;

namespace Hi3Helper.Plugin.NTE;

public partial class Exports
{
    private unsafe delegate int IntegrityOperationDelegate(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength);

    // Rooted static delegates so GC never collects function pointers registered via TryRegisterApiExport.
    private static readonly unsafe IntegrityOperationDelegate CheckIntegrityCallback = CheckGameIntegrityManaged;
    private static readonly unsafe IntegrityOperationDelegate RepairIntegrityCallback = RepairGameManaged;

    private static void RegisterIntegrityExports()
    {
        TryRegisterApiExport("CheckGameIntegrity", CheckIntegrityCallback);
        TryRegisterApiExport("RepairGame", RepairIntegrityCallback);
        TryRegisterApiExport("CheckNteGameIntegrity", CheckIntegrityCallback);
        TryRegisterApiExport("RepairNteGame", RepairIntegrityCallback);
    }

    [UnmanagedCallersOnly(EntryPoint = "CheckGameIntegrity", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int CheckGameIntegrity(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
        => CheckGameIntegrityManaged(installPath, installPathLength, reportPath, reportPathLength);

    [UnmanagedCallersOnly(EntryPoint = "RepairGame", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int RepairGame(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
        => RepairGameManaged(installPath, installPathLength, reportPath, reportPathLength);

    [UnmanagedCallersOnly(EntryPoint = "CheckNteGameIntegrity", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int CheckNteGameIntegrity(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
        => CheckGameIntegrityManaged(installPath, installPathLength, reportPath, reportPathLength);

    [UnmanagedCallersOnly(EntryPoint = "RepairNteGame", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int RepairNteGame(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
        => RepairGameManaged(installPath, installPathLength, reportPath, reportPathLength);

    private static unsafe int CheckGameIntegrityManaged(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
    {
        string? install = ReadUtf16String(installPath, installPathLength);
        string? report = ReadUtf16String(reportPath, reportPathLength);
        return PerfectWorldGameIntegrity.RunCheck(NteRegionConfigs.DetectConfigForInstallPath(install), install, report);
    }

    private static unsafe int RepairGameManaged(
        char* installPath, int installPathLength, char* reportPath, int reportPathLength)
    {
        string? install = ReadUtf16String(installPath, installPathLength);
        string? report = ReadUtf16String(reportPath, reportPathLength);
        return PerfectWorldGameIntegrity.RunRepair(NteRegionConfigs.DetectConfigForInstallPath(install), install, report);
    }

    private static unsafe string? ReadUtf16String(char* ptr, int length)
    {
        if (ptr == null) return null;
        if (length == 0) return string.Empty;
        return length > 0 ? new string(ptr, 0, length) : Marshal.PtrToStringUni((nint)ptr);
    }
}
