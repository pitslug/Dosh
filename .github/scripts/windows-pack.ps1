<#
.SYNOPSIS
Packs the Windows app (docs/SPEC.md 4.35): the web client built, the server published self-contained for win-x64 with
the web client in its wwwroot, the tray published beside it, and both packed by Velopack's vpk into one package with the
package id Dosh.

.DESCRIPTION
Layout: the tray at the package root, the server in server\ (the tray looks for it at <tray folder>\server\). The
package installs to %LOCALAPPDATA%\Dosh, adds a Start menu entry only, and has the version given here, which
both programs carry as their informational version. Any step that fails stops the script with a non-zero exit.

With -PublishOnly it stops after the server's publish: the web client built and the server published, with the web
client in its wwwroot, straight into -OutputDir (the Windows CI job's smoke test runs it from there). No tray, no vpk, and
the version may carry build metadata (a pull request's X.Y.Z-dev.n+commit), since nothing is packed.

.EXAMPLE
pwsh .github/scripts/windows-pack.ps1 -Version 1.0.0 -OutputDir out/releases

.EXAMPLE
pwsh .github/scripts/windows-pack.ps1 -Version 0.11.2-dev.3+abc1234 -OutputDir out/server -PublishOnly
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [string]$AppName = 'Dosh',
    [switch]$PublishOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# A version vpk and Velopack can order: X.Y.Z with an optional pre-release part, never build metadata. A publish only
# packs nothing, so it also takes the build metadata of a pull request's version.
$shape = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?'
$shape += $(if ($PublishOnly) { '(\+[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$' } else { '$' })
if ($Version -notmatch $shape) {
    throw "The version '$Version' is not X.Y.Z or X.Y.Z-<pre-release>."
}
if ([string]::IsNullOrWhiteSpace($AppName)) { throw 'The app name is empty.' }

function Invoke-Step([string]$Name, [scriptblock]$Command) {
    Write-Host "==> $Name"
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)." }
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

# vpk and the tray's Velopack package must be the same version, or the package and the library disagree.
$trayProject = [xml](Get-Content -Raw (Join-Path $repo 'src\Tray\Tray.csproj'))
$libraryNode = $trayProject.SelectSingleNode("/Project/ItemGroup/PackageReference[@Include='Velopack']")
if ($null -eq $libraryNode) { throw 'The tray has no Velopack package reference.' }
$libraryVersion = $libraryNode.GetAttribute('Version')
if (-not $PublishOnly) {
    if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) { throw 'vpk is not installed (dotnet tool install -g vpk, the version the tray uses).' }
    $vpkHelp = (vpk -h 2>&1 | Out-String)
    if ($vpkHelp -notmatch 'Velopack CLI ([0-9][0-9A-Za-z.\-]*)') { throw 'The version of vpk could not be read.' }
    if ($Matches[1] -ne $libraryVersion) { throw "vpk is $($Matches[1]) but the tray uses Velopack $libraryVersion." }
}
$web = Join-Path $repo 'src\web'
$output = [System.IO.Path]::GetFullPath($OutputDir)
$layout = Join-Path ([System.IO.Path]::GetTempPath()) ('dosh-pack-' + [guid]::NewGuid().ToString('N'))
# A publish only writes the server straight into the output folder.
$server = $(if ($PublishOnly) { $output } else { Join-Path $layout 'server' })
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
    $wwwroot = Join-Path $server 'wwwroot'
    Remove-Item -Recurse -Force -Path $wwwroot -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $wwwroot | Out-Null
    Copy-Item -Recurse -Force -Path (Join-Path $web 'dist\*') -Destination $wwwroot
    if (-not (Test-Path (Join-Path $server 'wwwroot\index.html'))) { throw 'The web client is missing from the server''s wwwroot.' }
    if (-not (Test-Path (Join-Path $server 'Budgeting.Api.exe'))) { throw 'The server''s Budgeting.Api.exe is missing from the layout.' }
    if ($PublishOnly) {
        # return leaves the script here; the finally below still removes the unused layout folder.
        Write-Host "Published the server $Version into $output"
        return
    }

    Invoke-Step 'Publish the tray' {
        dotnet publish (Join-Path $repo 'src\Tray\Tray.csproj') -c Release -r win-x64 --self-contained true `
            "-p:InformationalVersion=$Version" -o $layout
    }
    if (-not (Test-Path (Join-Path $layout $trayExe))) { throw "The tray's $trayExe is missing from the layout." }

    # The setup program's icon: the web client's 32 px favicon in an .ico of one PNG image (an ICO header, one directory
    # entry, then the PNG's bytes), written outside the layout so it is not packed.
    $png = [System.IO.File]::ReadAllBytes((Join-Path $wwwroot 'favicon-32.png'))
    $icon = Join-Path ([System.IO.Path]::GetTempPath()) ('dosh-icon-' + [guid]::NewGuid().ToString('N') + '.ico')
    $ico = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($ico)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
    $w.Write([byte]32); $w.Write([byte]32); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22)
    $w.Write($png); $w.Flush()
    [System.IO.File]::WriteAllBytes($icon, $ico.ToArray())

    # --runtime win-x64: without it vpk packs for x86. --shortcuts StartMenuRoot: no desktop shortcut (4.35).
    Invoke-Step 'vpk pack' {
        vpk pack --packId Dosh --packTitle $AppName --packAuthors $AppName --packVersion $Version `
            --packDir $layout --mainExe $trayExe --icon $icon --runtime win-x64 --shortcuts StartMenuRoot --outputDir $output
    }

    # The setup program carries the version in its name (owner, 18 December 2026). vpk names it after the package id
    # only; updates never read it (they read releases.win.json and the .nupkg), so renaming it changes nothing else.
    $vpkSetup = Join-Path $output 'Dosh-win-Setup.exe'
    if (-not (Test-Path -LiteralPath $vpkSetup -PathType Leaf)) { throw 'vpk wrote no Dosh-win-Setup.exe.' }
    Move-Item -LiteralPath $vpkSetup -Destination (Join-Path $output "Dosh-$Version-Setup.exe") -Force
}
finally {
    Remove-Item -Recurse -Force -Path $layout -ErrorAction SilentlyContinue
    if (Get-Variable -Name icon -ErrorAction SilentlyContinue) { Remove-Item -Force -Path $icon -ErrorAction SilentlyContinue }
}

Write-Host "Packed $Version into $output"
