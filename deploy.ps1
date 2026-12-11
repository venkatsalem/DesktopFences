#Requires -Version 5.1
<#
.SYNOPSIS
    Builds DesktopFences (NativeAOT, Release) and installs it for the current user.

.DESCRIPTION
    Publishes the app, stops any running instance (a running exe cannot be
    overwritten on Windows), copies the single-file exe to

        %LOCALAPPDATA%\Programs\DesktopFences\

    repairs the "Start with Windows" entry if one exists, and starts the
    installed copy again.

    The install folder deliberately sits outside the repository: cleaning or
    deleting bin/ then cannot break login startup, because the HKCU Run value
    points at the installed copy, not at build output.

.PARAMETER SkipBuild
    Install the exe already present in bin\Release\...\publish without rebuilding.

.PARAMETER NoLaunch
    Stop after installing; do not start the app.

.PARAMETER InstallDir
    Override the install folder. Defaults to %LOCALAPPDATA%\Programs\DesktopFences.

.EXAMPLE
    .\deploy.ps1

.EXAMPLE
    .\deploy.ps1 -SkipBuild

.NOTES
    If the execution policy blocks scripts, run:
        powershell -ExecutionPolicy Bypass -File .\deploy.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$NoLaunch,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\DesktopFences')
)

$ErrorActionPreference = 'Stop'

$publishExe = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\win-x64\publish\DesktopFences.exe'
$targetExe  = Join-Path $InstallDir 'DesktopFences.exe'
$runKey     = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

if (-not $SkipBuild) {
    # The ILCompiler linker needs vswhere.exe, which is not always on PATH.
    $vsInstaller = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer'
    if ((Test-Path $vsInstaller) -and ($env:PATH -notlike "*$vsInstaller*")) {
        $env:PATH = "$env:PATH;$vsInstaller"
    }
    Write-Host 'Publishing (NativeAOT, Release)...'
    dotnet publish -c Release
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)." }
}

if (-not (Test-Path $publishExe)) {
    throw "No published exe at $publishExe. Run without -SkipBuild."
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

$running = @(Get-Process -Name DesktopFences -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Host ("Stopping DesktopFences (PID {0})..." -f (($running.Id) -join ', '))
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

try {
    # Stage next to the target so the swap is a rename, then wait for the old
    # process to release the image. Stop-Process returns before the file is free,
    # so an immediate Copy-Item races and fails with "used by another process".
    $staged = Join-Path $InstallDir 'DesktopFences.exe.new'
    Copy-Item $publishExe $staged -Force

    $swapped = $false
    $lastError = $null
    for ($i = 0; $i -lt 40; $i++) {
        try {
            if (Test-Path $targetExe) {
                [System.IO.File]::Replace($staged, $targetExe, [NullString]::Value)
            }
            else {
                Move-Item -Path $staged -Destination $targetExe
            }
            $swapped = $true
            break
        }
        catch {
            $lastError = $_.Exception.Message
            Start-Sleep -Milliseconds 250
        }
    }
    if (-not $swapped) { throw "Could not replace the installed exe: $lastError" }
}
catch {
    # Never leave the desktop without fences: restart whatever is installed.
    Remove-Item (Join-Path $InstallDir 'DesktopFences.exe.new') -Force -ErrorAction SilentlyContinue
    if ((-not $NoLaunch) -and (Test-Path $targetExe)) { Start-Process $targetExe }
    throw
}

$installed = Get-Item $targetExe
Write-Host ("Installed {0} ({1:N0} bytes, {2:yyyy-MM-dd HH:mm})" -f $targetExe, $installed.Length, $installed.LastWriteTime)

# Keep an existing startup entry pointing at the installed copy. Never create or
# enable it: a missing value means the user turned "Start with Windows" off.
$current = (Get-ItemProperty -Path $runKey -Name DesktopFences -ErrorAction SilentlyContinue).DesktopFences
if ($current) {
    $wanted = '"' + $targetExe + '"'
    if ($current -ne $wanted) {
        Set-ItemProperty -Path $runKey -Name DesktopFences -Value $wanted
        Write-Host ("Updated startup entry: {0}" -f $wanted)
    }
}

if ($NoLaunch) {
    Write-Host 'Installed; not started (-NoLaunch).'
}
else {
    Start-Process $targetExe
    Write-Host 'Started DesktopFences from the installed copy.'
}
