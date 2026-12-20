# Makes the key that signs the Android app (docs/SPEC.md 4.41, docs/DEPLOY.md "Signing the Android app"). The owner runs it, once:
#
#   pwsh .github/scripts/phone-key.ps1 -Folder "D:\somewhere safe"
#
# It asks for a password, writes the key there, stores both as secrets of this repository with gh, and writes the key's public
# fingerprint into src/phone/signing-cert.sha256, which switches the Android app on in releases. The password is never written
# down by this script: keep it, and two copies of the key, in different places. Neither can be made again.
param([Parameter(Mandatory)] [string] $Folder, [string] $KeyTool, [switch] $NoSecrets)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$cert = Join-Path $root 'src\phone\signing-cert.sha256'
if (Test-Path -LiteralPath $cert) { throw "This repository already names a signing key ($cert). A second key would stop every phone updating." }
New-Item -ItemType Directory -Force -Path $Folder | Out-Null
$folderPath = (Resolve-Path -LiteralPath $Folder).Path
if (($folderPath + '\').StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose a folder outside the repository: the key must never be committed.' }
$key = Join-Path $folderPath 'dosh-android-signing-key.p12'
if (Test-Path -LiteralPath $key) { throw "There is already a key at $key. It is left as it is." }
if (-not $KeyTool) {
  $KeyTool = @((Get-Command keytool -ErrorAction SilentlyContinue).Source, "$env:ProgramFiles\Android\Android Studio\jbr\bin\keytool.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $KeyTool) { throw 'keytool was not found. It comes with Android Studio.' }
if (-not $NoSecrets) { gh auth status | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Sign in to GitHub first: gh auth login' } }

function Read-Password([string] $words) { [System.Net.NetworkCredential]::new('', (Read-Host -AsSecureString $words)).Password }
$password = if ($env:PHONE_KEY_TEST_PASSWORD) { $env:PHONE_KEY_TEST_PASSWORD } else { Read-Password 'A password for the key (at least 12 characters)' }
if ($password.Length -lt 12) { throw 'Use at least 12 characters.' }
if (-not $env:PHONE_KEY_TEST_PASSWORD -and $password -cne (Read-Password 'The same password again')) { throw 'The two passwords are different.' }

try {
  $env:PHONE_KEY_PASSWORD = $password
  & $KeyTool -genkeypair -alias dosh -keyalg RSA -keysize 4096 -validity 36500 -storetype PKCS12 -dname 'CN=Dosh' -keystore $key -storepass:env PHONE_KEY_PASSWORD
  if ($LASTEXITCODE -ne 0) { throw 'keytool could not make the key.' }
  $listed = & $KeyTool -list -v -alias dosh -keystore $key -storepass:env PHONE_KEY_PASSWORD | Out-String
  if ($listed -notmatch 'SHA256:\s*([0-9A-F:]{95})') { throw 'The key was made, but its fingerprint could not be read.' }
  $fingerprint = $Matches[1].Replace(':', '').ToLowerInvariant()
  if (-not $NoSecrets) {
    # Through gh's input, never its arguments, which other programs can read.
    Push-Location $root
    try {
      [Convert]::ToBase64String([IO.File]::ReadAllBytes($key)) | gh secret set ANDROID_KEYSTORE_BASE64
      if ($LASTEXITCODE -ne 0) { throw "GitHub did not take the key." }
      $password | gh secret set ANDROID_KEYSTORE_PASSWORD
      if ($LASTEXITCODE -ne 0) { throw "GitHub did not take the password." }
    } finally { Pop-Location }
  }
  Set-Content -LiteralPath $cert -Value $fingerprint -Encoding ascii
} catch {
  # Nothing has used a key made a moment ago, so one that is only half set up goes, and the next run starts clean.
  Remove-Item -LiteralPath $key, $cert -Force -ErrorAction SilentlyContinue
  throw "$($_.Exception.Message) Nothing was kept: run this again."
} finally { Remove-Item Env:PHONE_KEY_PASSWORD -ErrorAction SilentlyContinue }

Write-Output ''
Write-Output "The key is $key"
Write-Output 'Copy it to a second place now, and keep its password with your other passwords.'
Write-Output "Its fingerprint is in $cert, to be committed."
