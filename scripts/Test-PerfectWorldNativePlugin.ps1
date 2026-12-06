[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DllPath,

    [Parameter(Mandatory = $true)]
    [ValidateSet('NTE', 'P5X')]
    [string]$Game,

    [string]$ExpectedPluginVersion = '',

    [string]$ExpectedStandardVersion = '0.1.7.0'
)

$ErrorActionPreference = 'Stop'

$resolvedDll = (Resolve-Path -LiteralPath $DllPath).Path
Write-Host "[AbiSmoke] Probing native COM ABI for $Game at: $resolvedDll"

$expectedProfile = if ($Game -eq 'NTE') { 'NevernessToEverness' } else { 'PersonaFiveThePhantomX' }
$expectedPluginName = if ($Game -eq 'NTE') { 'Neverness To Everness Plugin' } else { 'Persona 5: The Phantom X Plugin' }

$csharp = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class PerfectWorldAbiProbe
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TryGetApiExportDelegate(
        [MarshalAs(UnmanagedType.LPWStr)] string exportName,
        out IntPtr delegateP);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetUnknownPointerDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidCallbackDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GetPluginUpdateCdnListDelegate(out int count, out IntPtr ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetGameSettingsPageDelegate(IntPtr presetConfigP, out PluginDisposableMemoryMarshal pageJson);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IntegrityOperationDelegate(IntPtr installPath, int installPathLen, IntPtr reportPath, int reportPathLen);

    // COM stdcall vtable delegates
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ComQueryInterfaceDelegate(IntPtr thisPtr, ref Guid iid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComAddRefReleaseDelegate(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ComGetStringDelegate(IntPtr thisPtr, out IntPtr lpwstr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ComGetIntDelegate(IntPtr thisPtr, out int value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ComGetPresetConfigDelegate(IntPtr thisPtr, int index, out IntPtr presetConfigP);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct GameVersionNative
    {
        public int Major;
        public int Minor;
        public int Build;
        public int Revision;

        public string FormatFourPart()
        {
            return Major + "." + Minor + "." + Build + "." + Revision;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct PluginDisposableMemoryMarshal
    {
        public IntPtr Handle;
        public int Length;
        public byte IsDisposable;
    }

    private static IntPtr GetVTableSlot(IntPtr comPtr, int slotIndex)
    {
        IntPtr vtable = Marshal.ReadIntPtr(comPtr);
        return Marshal.ReadIntPtr(vtable, slotIndex * IntPtr.Size);
    }

    private static string ReadAndFreeComString(IntPtr strPtr)
    {
        if (strPtr == IntPtr.Zero) return string.Empty;
        string s = Marshal.PtrToStringUni(strPtr) ?? string.Empty;
        Marshal.FreeCoTaskMem(strPtr);
        return s;
    }

    private static IntPtr RequireExport(TryGetApiExportDelegate getter, string name)
    {
        IntPtr fnPtr;
        int rc = getter(name, out fnPtr);
        if (rc != 0 || fnPtr == IntPtr.Zero)
            throw new InvalidOperationException("Required TryGetApiExport symbol missing: " + name + " (rc=" + rc + ")");
        return fnPtr;
    }

    public static string Run(
        string dllPath,
        string game,
        string expectedPluginName,
        string expectedProfileName,
        string expectedPluginVersion,
        string expectedStandardVersion)
    {
        IntPtr hMod = LoadLibraryW(dllPath);
        if (hMod == IntPtr.Zero)
            throw new InvalidOperationException("LoadLibraryW failed with Win32 error " + Marshal.GetLastWin32Error());

        IntPtr tryGetPtr = GetProcAddress(hMod, "TryGetApiExport");
        if (tryGetPtr == IntPtr.Zero)
            throw new InvalidOperationException("Native export TryGetApiExport not found in PE export table.");

        // Verify direct native PE exports for integrity / repair.
        string[] requiredNativeExports = game == "NTE"
            ? new[] { "CheckGameIntegrity", "RepairGame", "CheckNteGameIntegrity", "RepairNteGame" }
            : new[] { "CheckGameIntegrity", "RepairGame" };
        foreach (string exp in requiredNativeExports)
        {
            if (GetProcAddress(hMod, exp) == IntPtr.Zero)
                throw new InvalidOperationException("Missing native PE export: " + exp);
        }

        var tryGet = Marshal.GetDelegateForFunctionPointer<TryGetApiExportDelegate>(tryGetPtr);

        // 1. Standard & Plugin versions.
        var getStdVer = Marshal.GetDelegateForFunctionPointer<GetUnknownPointerDelegate>(RequireExport(tryGet, "GetPluginStandardVersion"));
        var getPlgVer = Marshal.GetDelegateForFunctionPointer<GetUnknownPointerDelegate>(RequireExport(tryGet, "GetPluginVersion"));

        var stdVer = Marshal.PtrToStructure<GameVersionNative>(getStdVer());
        var plgVer = Marshal.PtrToStructure<GameVersionNative>(getPlgVer());

        if (!string.IsNullOrEmpty(expectedStandardVersion) && stdVer.FormatFourPart() != expectedStandardVersion)
            throw new InvalidOperationException("Standard version mismatch: expected " + expectedStandardVersion + ", got " + stdVer.FormatFourPart());

        if (!string.IsNullOrEmpty(expectedPluginVersion) && plgVer.FormatFourPart() != expectedPluginVersion)
            throw new InvalidOperationException("Plugin version mismatch: expected " + expectedPluginVersion + ", got " + plgVer.FormatFourPart());

        // 2. Verify optional Update1-Update7 & Integrity API exports are registered.
        RequireExport(tryGet, "GetPluginUpdateCdnList");
        RequireExport(tryGet, "SetPerFileProgressCallback");
        RequireExport(tryGet, "RegisterSpeedThrottlerService");
        IntPtr getSettingsPtr = RequireExport(tryGet, "GetGameSettingsPage");
        RequireExport(tryGet, "SetGameSettingValue");
        RequireExport(tryGet, "ApplyGameSettings");
        IntPtr checkIntegrityPtr = RequireExport(tryGet, "CheckGameIntegrity");
        RequireExport(tryGet, "RepairGame");
        if (game == "NTE")
        {
            RequireExport(tryGet, "CheckNteGameIntegrity");
            RequireExport(tryGet, "RepairNteGame");
        }

        // 3. Exercise GetPluginUpdateCdnList.
        var getCdnList = Marshal.GetDelegateForFunctionPointer<GetPluginUpdateCdnListDelegate>(RequireExport(tryGet, "GetPluginUpdateCdnList"));
        int cdnCount;
        IntPtr cdnArrayPtr;
        getCdnList(out cdnCount, out cdnArrayPtr);
        if (cdnCount <= 0 || cdnArrayPtr == IntPtr.Zero)
            throw new InvalidOperationException("GetPluginUpdateCdnList returned empty list.");
        IntPtr firstUrlPtr = Marshal.ReadIntPtr(cdnArrayPtr);
        string firstCdnUrl = Marshal.PtrToStringUni(firstUrlPtr) ?? string.Empty;
        if (!firstCdnUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected self-update CDN URL: " + firstCdnUrl);

        // 4. Exercise IPlugin COM vtable: QueryInterface(IID_IPlugin) (required for both standard & MANUALCOM), then GetPluginName, GetPresetConfigCount, GetPresetConfig.
        var getPlugin = Marshal.GetDelegateForFunctionPointer<GetUnknownPointerDelegate>(RequireExport(tryGet, "GetPlugin"));
        IntPtr pluginRawPtr = getPlugin();
        if (pluginRawPtr == IntPtr.Zero)
            throw new InvalidOperationException("GetPlugin returned null.");

        Guid iidPlugin = new Guid(new byte[] { 108, 108, 111, 67, 112, 97, 101, 115, 114, 127, 0, 0, 0, 0, 0, 16 });
        IntPtr pluginPtr;
        var pluginQiFn = Marshal.GetDelegateForFunctionPointer<ComQueryInterfaceDelegate>(GetVTableSlot(pluginRawPtr, 0));
        int hr = pluginQiFn(pluginRawPtr, ref iidPlugin, out pluginPtr);
        if (hr != 0 || pluginPtr == IntPtr.Zero)
            throw new InvalidOperationException("IUnknown.QueryInterface(IID_IPlugin) failed HR=0x" + hr.ToString("X8"));

        // IUnknown: 0=QI, 1=AddRef, 2=Release; IFree: 3=Free; IPlugin: 4=GetPluginName, 8=GetPresetConfigCount, 11=GetPresetConfig
        var getNameFn = Marshal.GetDelegateForFunctionPointer<ComGetStringDelegate>(GetVTableSlot(pluginPtr, 4));
        IntPtr pluginNamePtr;
        hr = getNameFn(pluginPtr, out pluginNamePtr);
        if (hr != 0) throw new InvalidOperationException("IPlugin.GetPluginName failed HR=0x" + hr.ToString("X8"));
        string pluginName = ReadAndFreeComString(pluginNamePtr);
        if (pluginName != expectedPluginName)
            throw new InvalidOperationException("IPlugin.GetPluginName mismatch: expected '" + expectedPluginName + "', got '" + pluginName + "'");

        var getCountFn = Marshal.GetDelegateForFunctionPointer<ComGetIntDelegate>(GetVTableSlot(pluginPtr, 8));
        int presetCount;
        hr = getCountFn(pluginPtr, out presetCount);
        if (hr != 0 || presetCount <= 0)
            throw new InvalidOperationException("IPlugin.GetPresetConfigCount failed: hr=0x" + hr.ToString("X8") + ", count=" + presetCount);

        var getPresetFn = Marshal.GetDelegateForFunctionPointer<ComGetPresetConfigDelegate>(GetVTableSlot(pluginPtr, 11));
        IntPtr presetRawPtr;
        hr = getPresetFn(pluginPtr, 0, out presetRawPtr);
        if (hr != 0 || presetRawPtr == IntPtr.Zero)
            throw new InvalidOperationException("IPlugin.GetPresetConfig(0) failed: hr=0x" + hr.ToString("X8"));

        Guid iidPreset = new Guid("436f6c6c-6170-7365-727f-000000000011");
        IntPtr presetPtr;
        var presetQiFn = Marshal.GetDelegateForFunctionPointer<ComQueryInterfaceDelegate>(GetVTableSlot(presetRawPtr, 0));
        hr = presetQiFn(presetRawPtr, ref iidPreset, out presetPtr);
        if (hr != 0 || presetPtr == IntPtr.Zero)
            throw new InvalidOperationException("IUnknown.QueryInterface(IID_IPluginPresetConfig) failed: hr=0x" + hr.ToString("X8"));

        // IInitializableTask: 3=Free, 4=InitAsync; IPluginPresetConfig: 5=comGet_GameName, 6=comGet_ProfileName
        var getProfileFn = Marshal.GetDelegateForFunctionPointer<ComGetStringDelegate>(GetVTableSlot(presetPtr, 6));
        IntPtr profileNamePtr;
        hr = getProfileFn(presetPtr, out profileNamePtr);
        if (hr != 0) throw new InvalidOperationException("IPluginPresetConfig.comGet_ProfileName failed: hr=0x" + hr.ToString("X8"));
        string profileName = ReadAndFreeComString(profileNamePtr);
        if (profileName != expectedProfileName)
            throw new InvalidOperationException("ProfileName mismatch: expected '" + expectedProfileName + "', got '" + profileName + "'");

        // 5. Exercise v0.1.6 GetGameSettingsPage export (AddRef first because SharedStatic frees the passed pointer on non-MANUALCOM).
        var addRefFn = Marshal.GetDelegateForFunctionPointer<ComAddRefReleaseDelegate>(GetVTableSlot(presetPtr, 1));
        addRefFn(presetPtr);
        var getSettingsFn = Marshal.GetDelegateForFunctionPointer<GetGameSettingsPageDelegate>(getSettingsPtr);
        PluginDisposableMemoryMarshal pageJson;
        hr = getSettingsFn(presetPtr, out pageJson);
        if (hr != 0 || pageJson.Handle == IntPtr.Zero || pageJson.Length <= 0)
            throw new InvalidOperationException("GetGameSettingsPage failed: hr=0x" + hr.ToString("X8") + ", len=" + pageJson.Length);

        byte[] jsonBytes = new byte[pageJson.Length];
        Marshal.Copy(pageJson.Handle, jsonBytes, 0, pageJson.Length);
        string settingsJson = Encoding.UTF8.GetString(jsonBytes).TrimEnd('\0');
        if (!settingsJson.Contains("launch.mode"))
            throw new InvalidOperationException("Settings page JSON missing 'launch.mode': " + settingsJson);
        if (game == "NTE" && (!settingsJson.Contains("media.dynamic_video_background") || !settingsJson.Contains("launch.graphics_api")))
            throw new InvalidOperationException("NTE settings page JSON missing expected NTE keys: " + settingsJson);

        // 6. Exercise CheckGameIntegrity null-argument safety (must return ExitInvalidArguments == 1).
        var checkFn = Marshal.GetDelegateForFunctionPointer<IntegrityOperationDelegate>(checkIntegrityPtr);
        int integrityRc = checkFn(IntPtr.Zero, 0, IntPtr.Zero, 0);
        if (integrityRc != 1)
            throw new InvalidOperationException("CheckGameIntegrity(null) expected exit code 1, got " + integrityRc);

        // Clean up preset & plugin references.
        Marshal.Release(presetPtr);
        Marshal.Release(presetRawPtr);
        Marshal.Release(pluginPtr);

        var freePlugin = Marshal.GetDelegateForFunctionPointer<VoidCallbackDelegate>(RequireExport(tryGet, "FreePlugin"));
        freePlugin();

        return "Std=" + stdVer.FormatFourPart()
             + " | Ver=" + plgVer.FormatFourPart()
             + " | Plugin='" + pluginName + "'"
             + " | Profile='" + profileName + "'"
             + " | CdnCount=" + cdnCount
             + " | SettingsJsonLen=" + settingsJson.Length
             + " | IntegrityNullRc=" + integrityRc;
    }
}
'@

function Normalize-FourPartVersion([string]$VersionText) {
    if ([string]::IsNullOrWhiteSpace($VersionText)) { return '' }
    $clean = ($VersionText.Trim() -split '[-+]')[0]
    $parts = @($clean.Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    return ($parts[0..3] -join '.')
}

$normExpectedPlg = Normalize-FourPartVersion $ExpectedPluginVersion
$normExpectedStd = Normalize-FourPartVersion $ExpectedStandardVersion

Add-Type -TypeDefinition $csharp -Language CSharp
$summary = [PerfectWorldAbiProbe]::Run(
    $resolvedDll,
    $Game,
    $expectedPluginName,
    $expectedProfile,
    $normExpectedPlg,
    $normExpectedStd
)

Write-Host "[AbiSmoke] PASS: $summary"
