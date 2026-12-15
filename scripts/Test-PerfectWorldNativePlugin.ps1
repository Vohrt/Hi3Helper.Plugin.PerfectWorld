[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DllPath,

    [Parameter(Mandatory = $true)]
    [ValidateSet('NTE', 'P5X', 'ToF')]
    [string]$Game,

    [string]$ExpectedPluginVersion = '',

    [string]$ExpectedStandardVersion = '0.1.7.0'
)

$ErrorActionPreference = 'Stop'

$resolvedDll = (Resolve-Path -LiteralPath $DllPath).Path
Write-Host "[AbiSmoke] Probing native COM ABI for $Game at: $resolvedDll"

$expectedProfiles = switch ($Game) {
    'NTE' { @('NevernessToEverness', 'NevernessToEvernessBilibili', 'NevernessToEvernessGlobal', 'NevernessToEvernessTaiwan') }
    'P5X' { @('PersonaFiveThePhantomX', 'PersonaFiveThePhantomXTaiwan', 'PersonaFiveThePhantomXKorea', 'PersonaFiveThePhantomXSea') }
    'ToF' { @('TowerOfFantasy', 'TowerOfFantasyGlobal', 'TowerOfFantasyTaiwan') }
}
$expectedZones = switch ($Game) {
    'NTE' { @('Mainland China', 'Bilibili', 'Global', 'TW/HK/MO') }
    'P5X' { @('Mainland China', 'TW/HK/MO', 'Korea', 'Southeast Asia') }
    'ToF' { @('Mainland China', 'Global', 'TW/HK/MO') }
}
$expectedPluginNameEn = switch ($Game) {
    'NTE' { 'Neverness To Everness Plugin' }
    'P5X' { 'Persona 5: The Phantom X Plugin' }
    'ToF' { 'Tower of Fantasy Plugin' }
}

$csharp = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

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
    private delegate int ComSetStringDelegate(IntPtr thisPtr, [MarshalAs(UnmanagedType.LPWStr)] string value);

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

    private static string UnescapeJsonUnicode(string raw)
    {
        return Regex.Replace(raw, @"\\u([0-9a-fA-F]{4})", m =>
            ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
    }

    private static IntPtr RequireExport(TryGetApiExportDelegate getter, string name)
    {
        IntPtr fnPtr;
        int rc = getter(name, out fnPtr);
        if (rc != 0 || fnPtr == IntPtr.Zero)
            throw new InvalidOperationException("Required TryGetApiExport symbol missing: " + name + " (rc=" + rc + ")");
        return fnPtr;
    }

    private static string ReadSettingsJson(IntPtr presetPtr, GetGameSettingsPageDelegate getSettingsFn)
    {
        var addRefFn = Marshal.GetDelegateForFunctionPointer<ComAddRefReleaseDelegate>(GetVTableSlot(presetPtr, 1));
        addRefFn(presetPtr);
        PluginDisposableMemoryMarshal pageJson;
        int hr = getSettingsFn(presetPtr, out pageJson);
        if (hr != 0 || pageJson.Handle == IntPtr.Zero || pageJson.Length <= 0)
            throw new InvalidOperationException("GetGameSettingsPage failed: hr=0x" + hr.ToString("X8") + ", len=" + pageJson.Length);

        byte[] jsonBytes = new byte[pageJson.Length];
        Marshal.Copy(pageJson.Handle, jsonBytes, 0, pageJson.Length);
        return UnescapeJsonUnicode(Encoding.UTF8.GetString(jsonBytes).TrimEnd('\0'));
    }

    public static string Run(
        string dllPath,
        string game,
        string expectedPluginNameEn,
        string[] expectedProfiles,
        string[] expectedZones,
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

        // 4. Exercise IPlugin COM vtable: QueryInterface(IID_IPlugin), GetPluginName, GetPresetConfigCount, GetPresetConfig, SetPluginLocaleId.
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

        // IUnknown: 0=QI, 1=AddRef, 2=Release; IFree: 3=Free;
        // IPlugin: 4=GetPluginName, 8=GetPresetConfigCount, 11=GetPresetConfig, 14=SetPluginLocaleId
        var getNameFn = Marshal.GetDelegateForFunctionPointer<ComGetStringDelegate>(GetVTableSlot(pluginPtr, 4));
        var setLocaleFn = Marshal.GetDelegateForFunctionPointer<ComSetStringDelegate>(GetVTableSlot(pluginPtr, 14));

        IntPtr pluginNamePtr;
        hr = getNameFn(pluginPtr, out pluginNamePtr);
        if (hr != 0) throw new InvalidOperationException("IPlugin.GetPluginName failed HR=0x" + hr.ToString("X8"));
        string pluginName = ReadAndFreeComString(pluginNamePtr);
        if (pluginName != expectedPluginNameEn)
            throw new InvalidOperationException("IPlugin.GetPluginName mismatch (default en-us): expected '" + expectedPluginNameEn + "', got '" + pluginName + "'");

        var getCountFn = Marshal.GetDelegateForFunctionPointer<ComGetIntDelegate>(GetVTableSlot(pluginPtr, 8));
        int presetCount;
        hr = getCountFn(pluginPtr, out presetCount);
        if (hr != 0 || presetCount != expectedProfiles.Length)
            throw new InvalidOperationException("IPlugin.GetPresetConfigCount mismatch: hr=0x" + hr.ToString("X8") + ", expected " + expectedProfiles.Length + ", got " + presetCount);

        var getPresetFn = Marshal.GetDelegateForFunctionPointer<ComGetPresetConfigDelegate>(GetVTableSlot(pluginPtr, 11));
        var getSettingsFn = Marshal.GetDelegateForFunctionPointer<GetGameSettingsPageDelegate>(getSettingsPtr);
        Guid iidPreset = new Guid("436f6c6c-6170-7365-727f-000000000011");

        int lastSettingsJsonLen = 0;
        var verifiedProfiles = new List<string>();
        IntPtr firstPresetPtr = IntPtr.Zero;
        IntPtr firstPresetRawPtr = IntPtr.Zero;

        for (int i = 0; i < presetCount; i++)
        {
            IntPtr presetRawPtr;
            hr = getPresetFn(pluginPtr, i, out presetRawPtr);
            if (hr != 0 || presetRawPtr == IntPtr.Zero)
                throw new InvalidOperationException("IPlugin.GetPresetConfig(" + i + ") failed: hr=0x" + hr.ToString("X8"));

            IntPtr presetPtr;
            var presetQiFn = Marshal.GetDelegateForFunctionPointer<ComQueryInterfaceDelegate>(GetVTableSlot(presetRawPtr, 0));
            hr = presetQiFn(presetRawPtr, ref iidPreset, out presetPtr);
            if (hr != 0 || presetPtr == IntPtr.Zero)
                throw new InvalidOperationException("IUnknown.QueryInterface(IID_IPluginPresetConfig)[" + i + "] failed: hr=0x" + hr.ToString("X8"));

            // IInitializableTask: 3=Free, 4=InitAsync; IPluginPresetConfig: 5=GameName, 6=ProfileName, 7=ZoneDesc, 8=ZoneName, 9=ZoneFullName
            var getProfileFn = Marshal.GetDelegateForFunctionPointer<ComGetStringDelegate>(GetVTableSlot(presetPtr, 6));
            var getZoneFn = Marshal.GetDelegateForFunctionPointer<ComGetStringDelegate>(GetVTableSlot(presetPtr, 8));

            IntPtr profileNamePtr;
            hr = getProfileFn(presetPtr, out profileNamePtr);
            if (hr != 0) throw new InvalidOperationException("comGet_ProfileName[" + i + "] failed: hr=0x" + hr.ToString("X8"));
            string profileName = ReadAndFreeComString(profileNamePtr);
            if (profileName != expectedProfiles[i])
                throw new InvalidOperationException("ProfileName[" + i + "] mismatch: expected '" + expectedProfiles[i] + "', got '" + profileName + "'");

            IntPtr zoneNamePtr;
            hr = getZoneFn(presetPtr, out zoneNamePtr);
            if (hr != 0) throw new InvalidOperationException("comGet_ZoneName[" + i + "] failed: hr=0x" + hr.ToString("X8"));
            string zoneName = ReadAndFreeComString(zoneNamePtr);
            if (zoneName != expectedZones[i])
                throw new InvalidOperationException("ZoneName[" + i + "] mismatch: expected '" + expectedZones[i] + "', got '" + zoneName + "'");

            verifiedProfiles.Add(profileName + "(" + zoneName + ")");

            // 5. Verify GetGameSettingsPage exposes launch + overlay compositor keys on every preset.
            string settingsJson = ReadSettingsJson(presetPtr, getSettingsFn);
            lastSettingsJsonLen = settingsJson.Length;
            if (!settingsJson.Contains("launch.mode") ||
                !settingsJson.Contains("launch.hide_official_launcher") ||
                !settingsJson.Contains("media.overlay_canvas_width") ||
                !settingsJson.Contains("media.logo.opacity"))
                throw new InvalidOperationException("Settings page JSON[" + i + "] missing required core keys.");

            if (game == "NTE" && (!settingsJson.Contains("media.dynamic_video_background") ||
                                  !settingsJson.Contains("media.slogan.opacity") ||
                                  !settingsJson.Contains("launch.graphics_api")))
                throw new InvalidOperationException("NTE settings page JSON[" + i + "] missing expected NTE keys.");

            if (game == "ToF" && (!settingsJson.Contains("media.dynamic_video_background") ||
                                  !settingsJson.Contains("launch.graphics_api")))
                throw new InvalidOperationException("ToF settings page JSON[" + i + "] missing expected ToF keys.");

            if (i == 0)
            {
                firstPresetPtr = presetPtr;
                firstPresetRawPtr = presetRawPtr;
            }
            else
            {
                Marshal.Release(presetPtr);
                Marshal.Release(presetRawPtr);
            }
        }

        // 6. Exercise dynamic 5-language localization via IPlugin.SetPluginLocaleId.
        var localeChecks = new[]
        {
            new[] { "zh-CN", "\u5916\u89c2\u4e0e\u80cc\u666f" },
            new[] { "zh-TW", "\u5916\u89c0\u8207\u80cc\u666f" },
            new[] { "ja-JP", "\u5916\u89b3\u3068\u80cc\u666f" },
            new[] { "ko-KR", "\uc678\uad00 \ubc0f \ubc30\uacbd" },
            new[] { "en-US", "Appearance & Background" }
        };
        foreach (string[] check in localeChecks)
        {
            hr = setLocaleFn(pluginPtr, check[0]);
            if (hr != 0) throw new InvalidOperationException("SetPluginLocaleId(" + check[0] + ") failed HR=0x" + hr.ToString("X8"));

            string localizedSettings = ReadSettingsJson(firstPresetPtr, getSettingsFn);
            if (!localizedSettings.Contains(check[1]))
                throw new InvalidOperationException("Localization mismatch for locale '" + check[0] + "': expected appearance title not found.");
        }

        // Verify localized GetPluginName switches dynamically to zh-CN and back to en-US.
        hr = setLocaleFn(pluginPtr, "zh-CN");
        if (hr != 0) throw new InvalidOperationException("SetPluginLocaleId(zh-CN) failed.");
        hr = getNameFn(pluginPtr, out pluginNamePtr);
        string zhName = ReadAndFreeComString(pluginNamePtr);
        string expectedZhPrefix = game == "NTE"
            ? "\u300a\u5f02\u73af\u300b"
            : game == "ToF"
                ? "\u300a\u5e7b\u5854\u300b"
                : "\u300a\u5973\u795e\u5f02\u95fb\u5f55";
        if (!zhName.StartsWith(expectedZhPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Localized zh-CN plugin name mismatch: got '" + zhName + "'");
        setLocaleFn(pluginPtr, "en-US");

        // 7. Exercise CheckGameIntegrity null-argument safety (must return ExitInvalidArguments == 1).
        var checkFn = Marshal.GetDelegateForFunctionPointer<IntegrityOperationDelegate>(checkIntegrityPtr);
        int integrityRc = checkFn(IntPtr.Zero, 0, IntPtr.Zero, 0);
        if (integrityRc != 1)
            throw new InvalidOperationException("CheckGameIntegrity(null) expected exit code 1, got " + integrityRc);

        // Clean up preset & plugin references.
        Marshal.Release(firstPresetPtr);
        Marshal.Release(firstPresetRawPtr);
        Marshal.Release(pluginPtr);

        var freePlugin = Marshal.GetDelegateForFunctionPointer<VoidCallbackDelegate>(RequireExport(tryGet, "FreePlugin"));
        freePlugin();

        return "Std=" + stdVer.FormatFourPart()
             + " | Ver=" + plgVer.FormatFourPart()
             + " | Plugin='" + pluginName + "'"
             + " | Presets=[" + string.Join(", ", verifiedProfiles) + "]"
             + " | Locales=5/5"
             + " | CdnCount=" + cdnCount
             + " | SettingsJsonLen=" + lastSettingsJsonLen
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
    $expectedPluginNameEn,
    $expectedProfiles,
    $expectedZones,
    $normExpectedPlg,
    $normExpectedStd
)

Write-Host "[AbiSmoke] PASS: $summary"
