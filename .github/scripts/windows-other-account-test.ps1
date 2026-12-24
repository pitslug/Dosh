<#
.SYNOPSIS
Checks that the Windows app's server refuses a program of another Windows account (docs/SPEC.md 4.34 "This Windows account
only"), run by CI's Windows job on its throwaway runner only. It makes a local Windows account and deletes it again, so it
refuses to run anywhere else.

.DESCRIPTION
Starts the published server twice on empty databases in a temporary folder: once as the Windows app (INSTALL_KIND=windows)
and once as a server, which answers anyone. A second, ordinary account then asks both with curl. The server's answer to it
shows that the account can reach a port here and read an answer, so the Windows app giving it only the refusal page is the
check's doing. The
runner's own account is answered by both, before and after. Any failure stops with a non-zero exit.

.EXAMPLE
pwsh .github/scripts/windows-other-account-test.ps1 -ServerDir out/server
#>
param(
    [Parameter(Mandatory = $true)][string]$ServerDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -cne 'true') { throw 'This makes a Windows account: it runs on a GitHub Actions runner only, never on a PC of your own.' }

$exe = Join-Path ([System.IO.Path]::GetFullPath($ServerDir)) 'Budgeting.Api.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'The server''s Budgeting.Api.exe is not in the folder given.' }
$curl = Join-Path $env:SystemRoot 'System32\curl.exe'
$whoami = Join-Path $env:SystemRoot 'System32\whoami.exe'
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('other-account-' + [guid]::NewGuid().ToString('N'))
$appPort = 48911
$serverPort = 48912
$user = 'other-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$servers = @()
$made = $false

function Start-Server([string]$Kind, [int]$Port) {
    $data = Join-Path $work $Kind
    New-Item -ItemType Directory -Force (Join-Path $data 'config') | Out-Null
    $start = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = Split-Path $exe
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.Environment['INSTALL_KIND'] = $Kind
    $start.Environment['UPDATE_CHECK'] = 'off'
    $start.Environment['DB_PROVIDER'] = 'sqlite'
    $start.Environment['DB_SQLITE'] = "Data Source=$data\budget.db"
    $start.Environment['DATA_DIR'] = Join-Path $data 'config'
    $start.Environment['ASPNETCORE_URLS'] = "http://127.0.0.1:$Port"
    $start.Environment['AllowedHosts'] = '127.0.0.1'
    $start.Environment['TRUSTED_PROXIES'] = 'none'
    $process = [System.Diagnostics.Process]::Start($start)
    # Read from the start, so a full pipe never holds the server up.
    return [pscustomobject]@{ Process = $process; Log = $process.StandardOutput.ReadToEndAsync() }
}

# The status curl was given, 000 when there was no answer.
function Get-Own([int]$Port) {
    return [string](& $curl --silent --max-time 20 --output NUL --write-out '%{http_code}' "http://127.0.0.1:$Port/api/health")
}

function Invoke-AsOther([string]$Program, [string[]]$Arguments) {
    $out = Join-Path $work ([guid]::NewGuid().ToString('N') + '.txt')
    $options = @{
        FilePath = $Program; Credential = $credential; WorkingDirectory = $env:SystemRoot
        RedirectStandardOutput = $out; PassThru = $true
    }
    if ($Arguments.Count -gt 0) { $options.ArgumentList = $Arguments }
    $process = Start-Process @options
    if (-not $process.WaitForExit(60000)) { $process.Kill(); throw "A program run as the second account did not end: $Program" }
    return ([string](Get-Content -Raw -LiteralPath $out)).Trim()
}

# What the second account is given: the body, and the status on a last line of its own.
function Get-AsOther([int]$Port, [string]$Path) {
    $text = Invoke-AsOther $curl @('--silent', '--max-time', '20', '--write-out', '\n%{http_code}', "http://127.0.0.1:$Port$Path")
    $at = $text.LastIndexOf("`n")
    return [pscustomobject]@{ Status = $text.Substring($at + 1).Trim(); Body = $text.Substring(0, [Math]::Max($at, 0)).Trim() }
}

function Assert-That([bool]$Condition, [string]$Words) {
    if (-not $Condition) { throw "Failed: $Words" }
    Write-Host "ok: $Words"
}

try {
    New-Item -ItemType Directory -Force $work | Out-Null
    $app = Start-Server 'windows' $appPort
    $servers += $app
    $server = Start-Server 'server' $serverPort
    $servers += $server
    foreach ($port in $appPort, $serverPort) {
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Own $port) -ne '200') {
            if ($app.Process.HasExited -or $server.Process.HasExited -or (Get-Date) -gt $deadline) { throw "The server on port $port did not answer this account." }
            Start-Sleep -Milliseconds 500
        }
    }
    Assert-That $true 'the Windows app and the server both answer this account.'

    # In PowerShell 7 itself New-LocalUser makes the account and then throws, for want of a type only Windows PowerShell has.
    Import-Module Microsoft.PowerShell.LocalAccounts -UseWindowsPowerShell

    # Random, for an account that lives for this step; never written anywhere.
    $password = ConvertTo-SecureString ('aA1!' + [guid]::NewGuid().ToString('N')) -AsPlainText -Force
    $made = $true # before the call, which can make the account and still fail
    New-LocalUser -Name $user -Password $password -Description 'Test account, deleted when the test ends' | Out-Null
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    $credential = [pscredential]::new("$env:COMPUTERNAME\$user", $password)

    $name = Invoke-AsOther $whoami @()
    Assert-That ($name -like "*\$user") 'programs run as the second account.'

    $pages = foreach ($path in '/api/health', '/') {
        $control = Get-AsOther $serverPort $path
        Assert-That ($control.Status -eq '200' -and $control.Body) "the second account is answered by a server that asks nobody ($path, $($control.Status))."

        $refused = Get-AsOther $appPort $path
        Assert-That ($refused.Status -eq '403' -and $refused.Body -like '*<h1>* cannot open here</h1>*') "the Windows app refuses the second account ($path, $($refused.Status))."
        Assert-That (-not $refused.Body.Contains($control.Body) -and $refused.Body -notlike '*<script*') 'the refusal holds none of the app.'
        $refused.Body
    }
    Assert-That ($pages[0] -ceq $pages[1]) 'the refusal is the same page whatever is asked for.'

    Assert-That ((Get-Own $appPort) -eq '200') 'the Windows app still answers this account.'

    $app.Process.Kill()
    $app.Process.WaitForExit()
    $log = $app.Log.Result
    Assert-That (([regex]::Matches($log, 'Connection refused')).Count -eq 1) 'the refusal is one line in the log.'
    Assert-That (-not $log.Contains($user)) 'the log does not name the account.'
}
finally {
    foreach ($started in $servers) {
        if (-not $started.Process.HasExited) { $started.Process.Kill(); $started.Process.WaitForExit() }
    }
    if ($made) { Remove-LocalUser -Name $user -ErrorAction SilentlyContinue }
    Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
}
