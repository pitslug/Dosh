<#
.SYNOPSIS
Packs the Windows app (docs/SPEC.md 4.35): the web client built, the server published self-contained for win-x64 with
the web client in its wwwroot, the tray published beside it, and both packed by Velopack's vpk into one package with the
package id HouseholdBudget.

.DESCRIPTION
Layout: the tray at the package root, the server in server\ (the tray looks for it at <tray folder>\server\). The
package installs to %LOCALAPPDATA%\HouseholdBudget, adds a Start menu entry only, and has the version given here, which
both programs carry as their informational version. Any step that fails stops the script with a non-zero exit.

.EXAMPLE
pwsh .github/scripts/windows-pack.ps1 -Version 1.0.0 -OutputDir out/releases
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [string]$AppName = 'Dosh'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# A version vpk and Velopack can order: X.Y.Z with an optional pre-release part, never build metadata.
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$') {
    throw "The version '$Version' is not X.Y.Z or X.Y.Z-<pre-release>."
}
if ([string]::IsNullOrWhiteSpace($AppName)) { throw 'The app name is empty.' }

function Invoke-Step([string]$Name, [scriptblock]$Command) {
    Write-Host "==> $Name"
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)." }
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$web = Join-Path $repo 'src\web'
$output = [System.IO.Path]::GetFullPath($OutputDir)
$layout = Join-Path ([System.IO.Path]::GetTempPath()) ('householdbudget-pack-' + [guid]::NewGuid().ToString('N'))
$server = Join-Path $layout 'server'
$trayExe = 'Budgeting.Tray.exe'

New-Item -ItemType Directory -Force -Path $output | Out-Null
New-Item -ItemType Directory -Force -Path $server | Out-Null

try {
    Push-Location $web
    try {
        Invoke-Step 'npm ci' { npm ci --no-audit --no-fund }
        # tsc -b keeps its state here and can pass a tree it did not re-check (AGENTS.md).
        Remove-Item -Recurse -Force (Join-Path $web 'node_modules\.tmp') -ErrorAction SilentlyContinue
        Invoke-Step 'npm run build' { npm run build }
    }
    finally { Pop-Location }

    Invoke-Step 'Publish the server' {
        dotnet publish (Join-Path $repo 'src\Api\Api.csproj') -c Release -r win-x64 --self-contained true `
            "-p:InformationalVersion=$Version" -o $server
    }
    Copy-Item -Recurse -Force -Path (Join-Path $web 'dist\*') -Destination (New-Item -ItemType Directory -Force -Path (Join-Path $server 'wwwroot')).FullName
    if (-not (Test-Path (Join-Path $server 'wwwroot\index.html'))) { throw 'The web client is missing from the server''s wwwroot.' }

    Invoke-Step 'Publish the tray' {
        dotnet publish (Join-Path $repo 'src\Tray\Tray.csproj') -c Release -r win-x64 --self-contained true `
            "-p:InformationalVersion=$Version" -o $layout
    }
    if (-not (Test-Path (Join-Path $layout $trayExe))) { throw "The tray's $trayExe is missing from the layout." }
    if (-not (Test-Path (Join-Path $server 'Budgeting.Api.exe'))) { throw 'The server''s Budgeting.Api.exe is missing from the layout.' }

    # --runtime win-x64: without it vpk packs for x86. --shortcuts StartMenuRoot: no desktop shortcut (4.35).
    Invoke-Step 'vpk pack' {
        vpk pack --packId HouseholdBudget --packTitle $AppName --packVersion $Version --packDir $layout `
            --mainExe $trayExe --runtime win-x64 --shortcuts StartMenuRoot --outputDir $output
    }
}
finally {
    Remove-Item -Recurse -Force -Path $layout -ErrorAction SilentlyContinue
}

Write-Host "Packed $Version into $output"
