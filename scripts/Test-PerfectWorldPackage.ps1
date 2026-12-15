[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PublishDir,

    [Parameter(Mandatory = $true)]
    [ValidateSet('NTE', 'P5X', 'ToF')]
    [string]$Game,

    [string]$ExpectedPluginVersion = '',

    [string]$ExpectedStandardVersion = '0.1.7.0',

    [switch]$AllowSymbols
)

$ErrorActionPreference = 'Stop'

function Fail([string]$Message) {
    Write-Error "[PackageGate] FAIL: $Message"
    exit 1
}

function Normalize-FourPartVersion([string]$VersionText) {
    if ([string]::IsNullOrWhiteSpace($VersionText)) { return '' }
    $clean = ($VersionText.Trim() -split '[-+]')[0]
    $parts = @($clean.Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    return ($parts[0..3] -join '.')
}

$resolvedDir = (Resolve-Path -LiteralPath $PublishDir).Path
Write-Host "[PackageGate] Auditing publish output for $Game at: $resolvedDir"

$dllPath = Join-Path $resolvedDir "$Game.dll"
$manifestPath = Join-Path $resolvedDir 'manifest.json'

if (-not (Test-Path -LiteralPath $dllPath)) {
    Fail "Primary plugin library not found: $dllPath"
}
if (-not (Test-Path -LiteralPath $manifestPath)) {
    Fail "manifest.json not found: $manifestPath"
}

# 1. PE32+ / NativeAOT header check (catches silent fallback to ~497 KB managed IL DLL).
$dllInfo = Get-Item -LiteralPath $dllPath
if ($dllInfo.Length -lt 1MB) {
    Fail "$Game.dll is unexpectedly small ($($dllInfo.Length) bytes) - likely a managed IL fallback instead of NativeAOT."
}

$fs = [System.IO.File]::OpenRead($dllPath)
$br = New-Object System.IO.BinaryReader($fs)
try {
    $dosMagic = $br.ReadUInt16()
    if ($dosMagic -ne 0x5A4D) {
        Fail "$Game.dll does not have a valid MZ DOS header (0x$($dosMagic.ToString('X4')))."
    }

    $fs.Position = 0x3C
    $peOffset = $br.ReadInt32()
    $fs.Position = $peOffset
    $peSig = $br.ReadUInt32()
    if ($peSig -ne 0x00004550) {
        Fail "$Game.dll does not have a valid PE signature."
    }

    $machine = $br.ReadUInt16()
    if ($machine -ne 0x8664) {
        Fail "$Game.dll COFF Machine is 0x$($machine.ToString('X4')), expected 0x8664 (x64)."
    }

    # Skip rest of COFF header (18 bytes after Machine) to reach Optional Header.
    $fs.Position = $peOffset + 24
    $optMagic = $br.ReadUInt16()
    if ($optMagic -ne 0x020B) {
        Fail "$Game.dll Optional Header magic is 0x$($optMagic.ToString('X4')), expected 0x020B (PE32+)."
    }

    # PE32+ NumberOfRvaAndSizes sits at OptionalHeader + 108; DataDirectory[14] (CLR Runtime Header) at +112 + 14*8.
    $fs.Position = $peOffset + 24 + 108
    $numDirs = $br.ReadUInt32()
    if ($numDirs -gt 14) {
        $fs.Position = $peOffset + 24 + 112 + (14 * 8)
        $clrRva = $br.ReadUInt32()
        $clrSize = $br.ReadUInt32()
        if ($clrRva -ne 0 -or $clrSize -ne 0) {
            Fail "$Game.dll contains a non-zero CLR header (RVA=0x$($clrRva.ToString('X')), Size=$clrSize). NativeAOT compilation silently fell back to an IL assembly!"
        }
    }
}
finally {
    $br.Dispose()
    $fs.Dispose()
}
Write-Host "[PackageGate] PE32+ x64 NativeAOT check passed ($Game.dll, $([math]::Round($dllInfo.Length / 1MB, 2)) MB, CLR header = 0)."

# 2. Forbidden file / vendor binary / unintended native bloat gate.
$forbiddenNames = @(
    'NTEGame.exe', 'NTELauncher.exe', 'HTGame.exe',
    'P5XGame.exe', 'P5XLauncher.exe', 'P5X.exe',
    'WmgpMobileGame.exe', 'WmgpLauncher.exe', 'HottaGame.exe', 'HottaLauncher.exe', 'QRSL.exe',
    'WPGameClientSDK_64.dll', 'PatcherSDK_x64.dll', 'PatcherSDK_x86.dll',
    'libzstd.dll', 'libzstd-bmi2.dll', 'libzstd.so'
)
$forbiddenExts = @('.tmp', '.bak', '.log')
if (-not $AllowSymbols) {
    $forbiddenExts += '.pdb'
}

function Assert-FileAllowed([string]$RelativePath) {
    $fileName = [System.IO.Path]::GetFileName($RelativePath)
    $baseName = if ($fileName.EndsWith('.br', [System.StringComparison]::OrdinalIgnoreCase)) {
        $fileName.Substring(0, $fileName.Length - 3)
    } else {
        $fileName
    }

    foreach ($bad in $forbiddenNames) {
        if ($fileName.Equals($bad, [System.StringComparison]::OrdinalIgnoreCase) -or
            $baseName.Equals($bad, [System.StringComparison]::OrdinalIgnoreCase)) {
            Fail "Forbidden vendor/bloat binary found in package: $RelativePath"
        }
    }

    $ext = [System.IO.Path]::GetExtension($baseName)
    foreach ($badExt in $forbiddenExts) {
        if ($ext.Equals($badExt, [System.StringComparison]::OrdinalIgnoreCase)) {
            Fail "Forbidden file extension ($badExt) found in package: $RelativePath"
        }
    }
}

$allDiskFiles = @(Get-ChildItem -LiteralPath $resolvedDir -Recurse -File)
foreach ($file in $allDiskFiles) {
    $rel = $file.FullName.Substring($resolvedDir.Length).TrimStart('\', '/')
    Assert-FileAllowed $rel
}

# 3. Validate manifest.json structure, versions, assets, and MD5 hashes.
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

if (-not [string]::IsNullOrWhiteSpace($ExpectedStandardVersion)) {
    $actualStd = Normalize-FourPartVersion "$($manifest.PluginStandardVersion)"
    $expectStd = Normalize-FourPartVersion $ExpectedStandardVersion
    if ($actualStd -ne $expectStd) {
        Fail "manifest.json PluginStandardVersion mismatch: expected $expectStd, got $actualStd"
    }
}

if (-not [string]::IsNullOrWhiteSpace($ExpectedPluginVersion)) {
    $actualVer = Normalize-FourPartVersion "$($manifest.PluginVersion)"
    $expectVer = Normalize-FourPartVersion $ExpectedPluginVersion
    if ($actualVer -ne $expectVer) {
        Fail "manifest.json PluginVersion mismatch: expected $expectVer, got $actualVer"
    }
}

$assets = @($manifest.Assets)
if ($assets.Count -eq 0) {
    Fail 'manifest.json contains no assets.'
}

$hasMainDllAsset = $false
foreach ($asset in $assets) {
    $rel = "$($asset.FilePath)"
    if ([string]::IsNullOrWhiteSpace($rel)) {
        Fail 'manifest.json contains an asset with empty FilePath.'
    }
    Assert-FileAllowed $rel

    $fullAssetPath = Join-Path $resolvedDir $rel
    if (-not (Test-Path -LiteralPath $fullAssetPath)) {
        Fail "manifest.json references missing asset: $rel"
    }

    $assetInfo = Get-Item -LiteralPath $fullAssetPath
    if ($assetInfo.Length -le 0) {
        Fail "manifest.json asset is empty: $rel"
    }

    if ($rel -ieq "$Game.dll" -or $rel -ieq "$Game.dll.br") {
        $hasMainDllAsset = $true
    }

    if ($asset.PSObject.Properties['FileHash'] -and -not [string]::IsNullOrWhiteSpace("$($asset.FileHash)")) {
        $expectedHashStr = "$($asset.FileHash)".Trim()
        $actualHex = (Get-FileHash -LiteralPath $fullAssetPath -Algorithm MD5).Hash
        if ($expectedHashStr -match '^[0-9A-Fa-f]{32}$') {
            if (-not $actualHex.Equals($expectedHashStr, [System.StringComparison]::OrdinalIgnoreCase)) {
                Fail "Asset hex MD5 mismatch for ${rel}: expected $expectedHashStr, got $actualHex"
            }
        }
        else {
            try {
                $expectedBytes = [Convert]::FromBase64String($expectedHashStr)
                if ($expectedBytes.Length -ne 16) {
                    Fail "Asset FileHash for ${rel} decoded to $($expectedBytes.Length) bytes (expected 16-byte MD5)."
                }
                $expectedHex = -join ($expectedBytes | ForEach-Object { $_.ToString('X2') })
                if (-not $actualHex.Equals($expectedHex, [System.StringComparison]::OrdinalIgnoreCase)) {
                    Fail "Asset base64 MD5 mismatch for ${rel}: expected $expectedHex, got $actualHex"
                }
            }
            catch {
                Fail "Asset FileHash for ${rel} is neither 32-char hex nor valid base64 MD5: $expectedHashStr ($($_.Exception.Message))"
            }
        }
    }
}

if (-not $hasMainDllAsset) {
    Fail "manifest.json does not list $Game.dll (or $Game.dll.br)."
}
Write-Host "[PackageGate] manifest.json validated (PluginVersion=$($manifest.PluginVersion), Standard=$($manifest.PluginStandardVersion), Assets=$($assets.Count))."

# 4. Validate release zip generated by Indexer.exe.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zips = @(Get-ChildItem -LiteralPath $resolvedDir -File -Filter '*.zip')
if ($zips.Count -eq 0) {
    Fail "No release .zip archive found in $resolvedDir (did Indexer.exe run?)."
}

foreach ($zipFile in $zips) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipFile.FullName)
    try {
        $entryNames = @($zip.Entries | ForEach-Object { $_.FullName })
        if ($entryNames.Count -eq 0) {
            Fail "Release zip is empty: $($zipFile.Name)"
        }
        $foundManifestInZip = $false
        foreach ($entry in $zip.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }
            Assert-FileAllowed $entry.FullName
            if ($entry.FullName -ieq 'manifest.json') { $foundManifestInZip = $true }
            if ($entry.Length -le 0) {
                Fail "Release zip contains zero-byte entry: $($entry.FullName)"
            }
        }
        if (-not $foundManifestInZip) {
            Fail "Release zip does not contain manifest.json: $($zipFile.Name)"
        }
        Write-Host "[PackageGate] Release zip validated: $($zipFile.Name) ($($zip.Entries.Count) entries, $([math]::Round($zipFile.Length / 1MB, 2)) MB)."
    }
    finally {
        $zip.Dispose()
    }
}

Write-Host "[PackageGate] PASS: $Game publish package passed all gates."
