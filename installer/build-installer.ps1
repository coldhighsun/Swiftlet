<#
.SYNOPSIS
    Builds the Windows installer (Swiftlet-Setup-v<version>.exe) locally.

.DESCRIPTION
    Publishes the desktop app (win-x64, self-contained) into artifacts\installer-input and compiles
    installer\Swiftlet.iss with Inno Setup 7. The result is written to artifacts\installer.
    Run it from anywhere; paths are resolved relative to the repository root.

.PARAMETER Version
    Version shown by the installer and used in the file name. Defaults to the nearest git tag
    with a "-dev.<timestamp>" suffix, so local builds are never mistaken for releases.

.PARAMETER SkipPublish
    Reuse the existing artifacts\installer-input instead of publishing again (only repackage).

.PARAMETER Configuration
    Build configuration for the publish step. Default: Release.

.PARAMETER Iscc
    Explicit path to ISCC.exe. Default: auto-detect Inno Setup 7.

.EXAMPLE
    .\installer\build-installer.ps1
    .\installer\build-installer.ps1 -Version 1.2.3
    .\installer\build-installer.ps1 -SkipPublish
#>
[CmdletBinding()]
param(
    [string] $Version,
    [switch] $SkipPublish,
    [string] $Configuration = 'Release',
    [string] $Iscc
)

$ErrorActionPreference = 'Stop'

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $root

# Locate ISCC.exe (Inno Setup 7 preferred; the machine may also have version 6 installed).
if (-not $Iscc) {
    $candidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
    )
    $Iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Iscc) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $Iscc = $cmd.Source }
    }
}
if (-not $Iscc -or -not (Test-Path $Iscc)) {
    throw 'ISCC.exe not found. Install Inno Setup 7 (winget install JRSoftware.InnoSetup.7) or pass -Iscc <path>.'
}

if (-not $Version) {
    $tag = (git describe --tags --abbrev=0 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $tag) { $tag = 'v0.0.0' }
    $Version = '{0}-dev.{1:yyyyMMddHHmm}' -f $tag.TrimStart('v'), (Get-Date)
}
$Version = $Version.TrimStart('v')

$inputDir = Join-Path $root 'artifacts\installer-input'

if (-not $SkipPublish) {
    Write-Host "==> Publishing ($Configuration, win-x64, self-contained)" -ForegroundColor Cyan
    if (Test-Path $inputDir) { Remove-Item $inputDir -Recurse -Force }
    dotnet publish src/Swiftlet.Desktop -c $Configuration -r win-x64 --self-contained -o $inputDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
}
elseif (-not (Test-Path (Join-Path $inputDir 'Swiftlet.exe'))) {
    throw "-SkipPublish was given but $inputDir has no Swiftlet.exe."
}

Write-Host "==> Compiling installer $Version with $Iscc" -ForegroundColor Cyan
& $Iscc "/DAppVersion=$Version" 'installer\Swiftlet.iss'
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }

$setup = Join-Path $root "artifacts\installer\Swiftlet-Setup-v$Version.exe"
Write-Host "==> Done: $setup" -ForegroundColor Green
