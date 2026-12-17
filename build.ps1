<#
.SYNOPSIS
    Builds the VLampArray UMDF2 driver without the WDK Visual Studio toolset.

.DESCRIPTION
    Calls cl.exe / link.exe from VS 2026 directly against the WDK headers and
    libraries. Does not install, sign or load anything.

.EXAMPLE
    .\build.ps1                      # ARM64 Release
    .\build.ps1 -Arch x64 -Config Debug
#>
[CmdletBinding()]
param(
    [ValidateSet('arm64', 'x64')] [string] $Arch = 'arm64',
    [ValidateSet('Release', 'Debug')] [string] $Config = 'Release',
    [string] $UmdfVersion = '2.15'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# ---------------------------------------------------------------- toolchain
function Find-VsRoot {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $p = & $vswhere -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.ARM64 -property installationPath
        if ($p) { return $p }
    }
    $fallback = "$env:ProgramFiles\Microsoft Visual Studio\18\Community"
    if (Test-Path $fallback) { return $fallback }
    throw 'Visual Studio with the C++ ARM64 tools was not found.'
}

$vsRoot   = Find-VsRoot
$msvcRoot = Get-ChildItem "$vsRoot\VC\Tools\MSVC" -Directory | Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $msvcRoot) { throw "No MSVC toolset under $vsRoot\VC\Tools\MSVC" }
$msvc = $msvcRoot.FullName

# Prefer a native ARM64 host on ARM64 machines (an emulated x64 shell reports AMD64,
# the real machine shows up in PROCESSOR_ARCHITEW6432), else fall back to any host
# that has a compiler for the requested target.
$machine   = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
$hostOrder = if ($machine -eq 'ARM64') { 'arm64', 'x64', 'x86' } else { 'x64', 'x86' }
$binDir = $hostOrder | ForEach-Object { "$msvc\bin\Host$_\$Arch" } |
          Where-Object { Test-Path "$_\cl.exe" } | Select-Object -First 1
if (-not $binDir) {
    throw ("No MSVC compiler targeting $Arch in $msvc\bin. Install the Visual Studio component " +
           "'MSVC Build Tools for ARM64/ARM64EC' (for arm64) or 'x64/x86' (for x64) with the VS Installer.")
}
if (-not (Test-Path "$msvc\lib\$Arch")) { throw "Missing MSVC runtime libraries: $msvc\lib\$Arch" }
$hostArch = (Split-Path (Split-Path $binDir) -Leaf) -replace '^Host'
$cl   = "$binDir\cl.exe"
$link = "$binDir\link.exe"

$kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
# WDK version = newest Include\<ver> that has a km folder; UCRT may live in an older SDK.
$wdkVer  = Get-ChildItem "$kits\Include" -Directory | Where-Object { Test-Path "$($_.FullName)\km" } |
           Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty Name
$ucrtVer = Get-ChildItem "$kits\Include" -Directory | Where-Object { Test-Path "$($_.FullName)\ucrt" } |
           Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty Name
if (-not $wdkVer)  { throw "WDK not found (no $kits\Include\<ver>\km)." }
if (-not $ucrtVer) { throw "UCRT headers not found under $kits\Include." }
$wdfInc = "$kits\Include\wdf\umdf\$UmdfVersion"
$wdfLib = "$kits\Lib\wdf\umdf\$Arch\$UmdfVersion"
foreach ($d in $wdfInc, $wdfLib) { if (-not (Test-Path $d)) { throw "Missing UMDF $UmdfVersion path: $d" } }

$env:INCLUDE = @(
    "$msvc\include",
    "$kits\Include\$ucrtVer\ucrt",
    "$kits\Include\$wdkVer\um",
    "$kits\Include\$wdkVer\shared",
    $wdfInc
) -join ';'
$env:LIB = @(
    "$msvc\lib\$Arch",
    "$kits\Lib\$ucrtVer\ucrt\$Arch",
    "$kits\Lib\$wdkVer\um\$Arch",
    $wdfLib
) -join ';'

Write-Host "VS      : $vsRoot"
Write-Host "MSVC    : $($msvcRoot.Name) (Host$hostArch -> $Arch)"
Write-Host "WDK     : $wdkVer   UCRT: $ucrtVer   UMDF: $UmdfVersion"

# ---------------------------------------------------------------- driver
$umdfMajor, $umdfMinor = $UmdfVersion.Split('.')
$outDir = "$root\out\$Arch\$Config"
$objDir = "$outDir\obj"
New-Item -ItemType Directory -Force $objDir | Out-Null

$archDefine = if ($Arch -eq 'arm64') { '/D_ARM64_', '/DARM64' } else { '/D_AMD64_', '/DAMD64' }
$cflags = @(
    '/nologo', '/c', '/W4', '/WX', '/wd4324',  # C4324: WDF headers pad aligned structs (also off in WDK projects)
    '/Zi', '/GS', '/guard:cf', '/MT', '/Gy',
    '/DUNICODE', '/D_UNICODE', '/DWIN32_LEAN_AND_MEAN',
    "/DUMDF_VERSION_MAJOR=$umdfMajor", "/DUMDF_VERSION_MINOR=$umdfMinor",
    "/Fd$objDir\VLampArray.pdb", "/Fo$objDir\"
) + $archDefine
$cflags += if ($Config -eq 'Release') { '/O2', '/DNDEBUG' } else { '/Od', '/DDBG=1' }

$sources = @(Get-ChildItem "$root\driver\*.c" | ForEach-Object FullName)
& $cl @cflags @sources
if ($LASTEXITCODE) { throw "cl failed ($LASTEXITCODE)" }

$objs = @(Get-ChildItem "$objDir\*.obj" | ForEach-Object FullName)
$lflags = @(
    '/nologo', '/DLL', '/DEBUG', '/guard:cf', '/DYNAMICBASE', '/NXCOMPAT',
    "/MACHINE:$($Arch.ToUpper())", '/SUBSYSTEM:WINDOWS',
    "/OUT:$outDir\VLampArray.dll", "/PDB:$outDir\VLampArray.pdb",
    'WdfDriverStubUm.lib', 'mincore.lib', 'ntdll.lib'  # ntdll: DbgPrintEx used by the WDF stub
)
& $link @lflags @objs
if ($LASTEXITCODE) { throw "link failed ($LASTEXITCODE)" }

Write-Host "Built   : $outDir\VLampArray.dll" -ForegroundColor Green
