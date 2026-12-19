<#
.SYNOPSIS
The install, write, uninstall test of a packed Windows app (docs/SPEC.md 4.34, 4.35), run by the Windows release workflow
on a fresh CI runner only. It installs into the runner account's real %LOCALAPPDATA%: never run it on a PC that has the
app or its data.

.DESCRIPTION
Runs the setup program silently (which starts nothing), starts the installed tray with update checks off
(DOSH_NO_UPDATE_CHECK=1, so CI never asks GitHub for releases), waits for the server to answer on the port the
tray stored, creates the first user and writes an account through the API, then uninstalls silently with the tray still
running. It asserts the tray and its server have exited, the install folder and the Run entry are gone, and the data
folder and budget.db are kept; then it deletes the data folder. Any failure stops with a non-zero exit.

.EXAMPLE
pwsh .github/scripts/windows-install-test.ps1 -ReleasesDir out/releases
#>
param(
    [Parameter(Mandatory = $true)][string]$ReleasesDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The fixed identities of docs/SPEC.md 4.34 (Tray.Rules' InstallIds).
$install = Join-Path $env:LOCALAPPDATA 'Dosh'
$data = Join-Path $env:LOCALAPPDATA 'DoshData'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'Dosh'
$setups = @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetFullPath($ReleasesDir)) -Filter 'Dosh-*-Setup.exe' -File)
if ($setups.Count -ne 1) { throw "Expected one Dosh-<version>-Setup.exe in the releases folder, found $($setups.Count)." }
$setup = $setups[0].FullName

function Wait-Until([int]$Seconds, [scriptblock]$Condition) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return [bool](& $Condition)
}

function Test-Health([string]$Base) {
    try { return (Invoke-WebRequest -Uri "$Base/api/health" -TimeoutSec 3 -UseBasicParsing).StatusCode -eq 200 }
    catch { return $false }
}

function Get-StoredPort {
    try { return [int](Get-Content -Raw (Join-Path $data 'desktop.json') | ConvertFrom-Json).port }
    catch { return 0 }
}

# A JSON array as a flat PowerShell array whether the read gives it whole or one item at a time.
function Get-List([string]$Uri, $Session) {
    return @(Invoke-RestMethod -Uri $Uri -WebSession $Session | ForEach-Object { $_ })
}

function Test-RunEntry {
    return $null -ne (Get-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue)
}

if (-not (Test-Path $setup)) { throw 'The setup program is not in the releases folder.' }
if (Test-Path $install) { throw 'The install folder already exists; this test runs only on a fresh runner.' }
if (Test-Path $data) { throw 'The data folder already exists; this test runs only on a fresh runner.' }

$tray = $null
try {
    Write-Host '==> Silent setup'
    $setupRun = Start-Process -FilePath $setup -ArgumentList '--silent' -PassThru -Wait
    if ($setupRun.ExitCode -ne 0) { throw "The silent setup exited with code $($setupRun.ExitCode)." }
    $trayExe = Join-Path $install 'current\Budgeting.Tray.exe'
    if (-not (Test-Path $trayExe)) { throw 'The tray is not in the install folder after setup.' }
    if (-not (Test-RunEntry)) { throw 'Setup wrote no start at sign-in entry.' }
    Start-Sleep -Seconds 3
    if (Get-Process -Name 'Budgeting.Tray' -ErrorAction SilentlyContinue) { throw 'The silent setup started the tray.' }

    Write-Host '==> Start the installed tray'
    $env:DOSH_NO_UPDATE_CHECK = '1'
    # --at-sign-in, as the Run entry starts it: no browser is opened on the runner.
    $tray = Start-Process -FilePath $trayExe -ArgumentList '--at-sign-in' -PassThru
    if (-not (Wait-Until 60 { (Get-StoredPort) -gt 0 })) { throw 'The tray stored no port within 60 seconds.' }
    $base = "http://127.0.0.1:$(Get-StoredPort)"
    if (-not (Wait-Until 90 { Test-Health $base })) { throw 'The server did not answer its health check within 90 seconds.' }

    Write-Host '==> Create the first user and write an account'
    $headers = @{ 'X-Requested-With' = 'fetch' }
    $setupBody = @{ username = 'installtest'; displayName = 'Install test'; password = 'install-test-password' } | ConvertTo-Json
    Invoke-WebRequest -Method Post -Uri "$base/api/auth/setup" -Headers $headers -ContentType 'application/json' -Body $setupBody `
        -SessionVariable session -UseBasicParsing | Out-Null
    $budgets = Get-List "$base/api/budgets" $session
    if ($budgets.Count -ne 1) { throw 'The budget list is not the one budget set-up makes.' }
    $budgetId = $budgets[0].id
    $accountBody = @{ name = 'Install test cash'; group = 'cash'; openingCents = 12345; asAt = (Get-Date).ToString('yyyy-MM-dd') } | ConvertTo-Json
    Invoke-WebRequest -Method Post -Uri "$base/api/budgets/$budgetId/accounts" -Headers $headers -ContentType 'application/json' `
        -Body $accountBody -WebSession $session -UseBasicParsing | Out-Null
    $accounts = Get-List "$base/api/budgets/$budgetId/accounts" $session
    if (-not ($accounts | Where-Object { $_.name -eq 'Install test cash' })) { throw 'The account written is not in the account list.' }

    Write-Host '==> Silent uninstall with the tray running'
    $uninstall = Start-Process -FilePath (Join-Path $install 'Update.exe') -ArgumentList '--uninstall', '--silent' -PassThru -Wait
    if ($uninstall.ExitCode -ne 0) { throw "The silent uninstall exited with code $($uninstall.ExitCode)." }
    if (-not (Wait-Until 30 { $tray.HasExited })) { throw 'The tray is still running after the uninstall.' }
    if (-not (Wait-Until 30 { -not (Get-Process -Name 'Budgeting.Api' -ErrorAction SilentlyContinue) })) {
        throw 'The server is still running after the uninstall.'
    }
    if (-not (Wait-Until 60 { -not (Test-Path $install) })) { throw 'The install folder is still there after the uninstall.' }
    if (Test-RunEntry) { throw 'The start at sign-in entry is still there after the uninstall.' }
    if (-not (Test-Path $data)) { throw 'The uninstall removed the data folder.' }
    if (-not (Test-Path (Join-Path $data 'budget.db'))) { throw 'The uninstall removed budget.db.' }
    # What was written is still in the kept file: read it read-only with Python's own sqlite3 (on every Windows runner),
    # so nothing is installed for the check.
    $check = @'
import sqlite3, sys
db = sqlite3.connect('file:' + sys.argv[1] + '?mode=ro', uri=True)
users = db.execute("select count(*) from Users where Username = 'installtest'").fetchone()[0]
accounts = db.execute("select count(*) from Accounts where Name = 'Install test cash'").fetchone()[0]
print(users, accounts)
sys.exit(0 if users == 1 and accounts == 1 else 1)
'@
    $checkFile = Join-Path ([System.IO.Path]::GetTempPath()) 'dosh-install-check.py'
    Set-Content -Path $checkFile -Value $check
    python $checkFile ((Join-Path $data 'budget.db') -replace '\\', '/')
    if ($LASTEXITCODE -ne 0) { throw 'The user or the account written is not in the kept budget.db.' }
    Write-Host 'The install, write, uninstall test passed.'
}
finally {
    if ($null -ne $tray -and -not $tray.HasExited) { Stop-Process -Id $tray.Id -Force -ErrorAction SilentlyContinue }
    Get-Process -Name 'Budgeting.Tray', 'Budgeting.Api' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    if (Test-Path $data) {
        Write-Host 'Server output of the run, from the data folder''s logs:'
        Get-ChildItem -Path (Join-Path $data 'logs') -File -ErrorAction SilentlyContinue |
            ForEach-Object { Get-Content -Path $_.FullName -Tail 50 -ErrorAction SilentlyContinue }
        Remove-Item -Recurse -Force -Path $data -ErrorAction SilentlyContinue
    }
}
