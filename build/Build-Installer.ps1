<#
 Zostaví inštalátor: kontrola prostredia (.NET SDK, Inno Setup), publish, kompilácia ISS.
 Chýbajúce súčasti sa stiahnu a nainštalujú automaticky (winget, inak priame stiahnutie).
 Spustenie: build\Build-Installer.cmd  (obchádza ExecutionPolicy)
 © 2026 VIAIMAGIA.COM & Claude
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Have($cmd) { [bool](Get-Command $cmd -ErrorAction SilentlyContinue) }
function Refresh-Path { $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User') }

# --- .NET SDK 10 ---
$needDotnet = $true
if (Have 'dotnet') { if ((& dotnet --list-sdks) -match '^10\.') { $needDotnet = $false } }
if ($needDotnet) {
  Write-Host '.NET SDK 10 chýba, inštalujem...'
  if (Have 'winget') {
    winget install --id Microsoft.DotNet.SDK.10 -e --silent --accept-package-agreements --accept-source-agreements
  } else {
    $s = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $s
    & powershell -NoProfile -ExecutionPolicy Bypass -File $s -Channel 10.0 -InstallDir "$env:ProgramFiles\dotnet"
  }
  Refresh-Path
  if (-not (Have 'dotnet')) { throw 'Nepodarilo sa nainštalovať .NET SDK 10. Nainštalujte ho ručne z https://dot.net' }
}

# --- Inno Setup (6 alebo novší, napr. 7.x) ---
function Find-Iscc {
  $roots = @("${env:ProgramFiles(x86)}", "$env:ProgramFiles", "$env:LOCALAPPDATA\Programs") | Where-Object { $_ -and (Test-Path $_) }
  $found = foreach ($r in $roots) { Get-ChildItem -Path $r -Directory -Filter 'Inno Setup*' -ErrorAction SilentlyContinue | ForEach-Object { Join-Path $_.FullName 'ISCC.exe' } | Where-Object { Test-Path $_ } }
  return ($found | Sort-Object -Descending | Select-Object -First 1)
}
$iscc = Find-Iscc
if (-not $iscc) {
  Write-Host 'Inno Setup chýba, inštalujem...'
  if (Have 'winget') {
    winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements
  } else {
    $setup = Join-Path $env:TEMP 'innosetup.exe'
    Invoke-WebRequest https://jrsoftware.org/download.php/is.exe -OutFile $setup
    Start-Process $setup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait
  }
  $iscc = Find-Iscc
  if (-not $iscc) { throw 'Nepodarilo sa nainštalovať Inno Setup. Nainštalujte ho z https://jrsoftware.org/isdl.php' }
}

# --- testy + publish ---
Write-Host 'Spúšťam testy...'
dotnet test (Join-Path $root 'StudySender.slnx') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Testy zlyhali, inštalátor sa nezostaví.' }

$pub = Join-Path $root 'build\publish'
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
dotnet publish (Join-Path $root 'src\StudySender.Host\StudySender.Host.csproj') -c Release -r win-x64 --self-contained true -o $pub --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish zlyhal.' }

# --- inštalátor ---
& $iscc (Join-Path $root 'installer\StudySender.iss')
if ($LASTEXITCODE -ne 0) { throw 'Kompilácia inštalátora zlyhala.' }
Write-Host "Hotovo: $root\build\installer"
