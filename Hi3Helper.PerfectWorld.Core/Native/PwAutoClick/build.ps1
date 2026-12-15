# Builds PwAutoClick.dll (x64) and PwAutoClick_x86.dll (x86), both static CRT, from PwAutoClick.cpp.
#
# Usage:  powershell -ExecutionPolicy Bypass -File .\build.ps1
#
# The compiled DLLs are written to ..\PwAutoClick.dll and ..\PwAutoClick_x86.dll (one level up, next to
# the .csproj's Native folder) where Hi3Helper.PerfectWorld.Core.csproj embeds them as resources.
# Commit the rebuilt DLLs alongside any PwAutoClick.cpp source change, just like Indexer.exe.

$ErrorActionPreference = 'Stop'
$here   = Split-Path -Parent $MyInvocation.MyCommand.Path
$src    = Join-Path $here 'PwAutoClick.cpp'
$parent = Split-Path -Parent $here
$out64  = Join-Path $parent 'PwAutoClick.dll'
$out86  = Join-Path $parent 'PwAutoClick_x86.dll'

# Locate VC\Auxiliary\Build via vswhere (works for any VS 2022/2026 edition), with standard fallbacks.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vcAux = $null
if (Test-Path $vswhere) {
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if ($vsInstall) { $vcAux = Join-Path $vsInstall 'VC\Auxiliary\Build' }
}
if (-not $vcAux -or -not (Test-Path $vcAux)) {
    foreach ($p in @(
        'C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build')) {
        if (Test-Path $p) { $vcAux = $p; break }
    }
}
if (-not $vcAux -or -not (Test-Path $vcAux)) {
    throw "MSVC VC\Auxiliary\Build not found. Install the MSVC 'Desktop development with C++' workload."
}

function Invoke-BuildTarget([string]$Arch, [string]$VcvarsFile, [string]$OutPath) {
    $vcvars = Join-Path $vcAux $VcvarsFile
    if (-not (Test-Path $vcvars)) {
        throw "$VcvarsFile not found under $vcAux."
    }

    $objDir = Join-Path $here "obj\$Arch"
    New-Item -ItemType Directory -Force -Path $objDir | Out-Null

    $cl = "cl /nologo /std:c++17 /utf-8 /O2 /MT /GS /guard:cf /W4 /DNDEBUG /D_UNICODE /DUNICODE /LD " +
          "`"$src`" /Fo:`"$objDir\\`" /Fe:`"$OutPath`" /link /DLL /OPT:REF /OPT:ICF " +
          "kernel32.lib user32.lib advapi32.lib dwmapi.lib shell32.lib"
    $cmd = "call `"$vcvars`" >nul && $cl"

    & $env:ComSpec /c $cmd
    if ($LASTEXITCODE -ne 0) {
        throw "[$Arch] Compilation failed with exit code $LASTEXITCODE"
    }

    if (Test-Path $OutPath) {
        Write-Host "Built [$Arch]: $OutPath" -ForegroundColor Green
        Get-Item $OutPath | Select-Object FullName, Length, LastWriteTime | Format-List
    } else {
        throw "[$Arch] Compilation reported success but $OutPath is missing."
    }
}

Invoke-BuildTarget -Arch 'x64' -VcvarsFile 'vcvars64.bat' -OutPath $out64
Invoke-BuildTarget -Arch 'x86' -VcvarsFile 'vcvars32.bat' -OutPath $out86
