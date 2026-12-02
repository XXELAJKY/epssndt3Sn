<#
 Odosielanie štúdií – inštalácia z ZIP balíka (bez grafického sprievodcu). Spustite cez Install.cmd ako správca.
 Skript skontroluje prostredie, opýta sa na port a názov servera, skopíruje program, vytvorí službu a pravidlo firewallu.
 © 2026 VIAIMAGIA.COM & Claude
#>
param([int]$Port = 0, [string]$Hostname = '', [string]$DataDir = '', [string]$InstallDir = "$env:ProgramFiles\StudySender",
      [ValidateSet('selfsigned','pfx','none')][string]$CertMode = 'selfsigned', [string]$PfxFile = '', [string]$PfxPassword = '',
      [string]$AdminUser = '', [string]$AdminPassword = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Spustite inštaláciu ako správca (Install.cmd → Spustiť ako správca).' }
if (-not [Environment]::Is64BitOperatingSystem) { throw 'Vyžaduje sa 64-bitový Windows.' }
if (-not (Test-Path (Join-Path $root 'app\StudySender.exe'))) { throw 'Chýba priečinok app. Rozbaľte celý ZIP.' }
if ($Port -eq 0) { $r = Read-Host 'Port HTTPS [8449]'; $Port = if ($r) { [int]$r } else { 8449 } }
if (-not $Hostname) { $d = [System.Net.Dns]::GetHostName(); $r = Read-Host "Názov servera (DNS) [$d]"; $Hostname = if ($r) { $r } else { $d } }
if (-not $DataDir) { $DataDir = Join-Path $env:ProgramData 'StudySender' }
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Where-Object { (Get-Service StudySender -ErrorAction SilentlyContinue) -eq $null }) {
  Write-Warning "Port $Port už niekto používa."; if ((Read-Host 'Pokračovať? (a/n)') -ne 'a') { exit 1 } }
if ($AdminUser -eq '' -and -not (Test-Path (Join-Path $DataDir 'studysender.db'))) {
  $r = Read-Host 'Meno prvého správcu (Enter = vytvoríte ho na webe pomocou kódu zo súboru setup-code.txt)'
  if ($r) { $AdminUser = $r; $s = Read-Host 'Heslo (aspoň 10 znakov)' -AsSecureString; $AdminPassword = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) } }

$svc = Get-Service StudySender -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped') { Stop-Service StudySender -Force; Start-Sleep 2 }
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path (Join-Path $root 'app\*') -Destination $InstallDir -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $InstallDir 'scripts') | Out-Null
Copy-Item -Path (Join-Path $root 'scripts\*') -Destination (Join-Path $InstallDir 'scripts') -Force

$pf = Join-Path $env:TEMP ('ss-params-' + [Guid]::NewGuid().ToString('N') + '.txt')
$lines = @("Port=$Port","Hostname=$Hostname","DataDir=$DataDir","CertMode=$CertMode","PfxFile=$PfxFile","PfxPassword=$PfxPassword","Firewall=1","Overwrite=0")
if ($AdminUser) { $lines += "AdminUser=$AdminUser"; $lines += "AdminPassword=$AdminPassword" }
$lines | Set-Content -LiteralPath $pf -Encoding UTF8
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $InstallDir 'scripts\Install-Service.ps1') -ParamFile $pf -InstallDir $InstallDir
if ($LASTEXITCODE -ne 0) { throw "Nastavenie služby zlyhalo. Pozrite $env:TEMP\StudySender-install.log" }
$scheme = if ($CertMode -eq 'none') { 'http' } else { 'https' }
Write-Host "`nHotovo. Administrácia: ${scheme}://${Hostname}:${Port}/" -ForegroundColor Green
if (-not $AdminUser) { Write-Host "Kód prvého správcu je v súbore: $DataDir\setup-code.txt" }
