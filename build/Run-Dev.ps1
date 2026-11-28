<#
 Spustenie služby na vývojovom/skúšobnom počítači (bez inštalácie): kontrola prostredia, doplnenie .NET SDK, spustenie na porte 8449 (HTTP).
 Dáta: .\devdata. © 2026 VIAIMAGIA.COM & Claude
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
function Have($c) { [bool](Get-Command $c -ErrorAction SilentlyContinue) }
if (-not ((Have 'dotnet') -and ((& dotnet --list-sdks) -match '^10\.'))) {
  Write-Host '.NET SDK 10 chýba, inštalujem...'
  if (Have 'winget') { winget install --id Microsoft.DotNet.SDK.10 -e --silent --accept-package-agreements --accept-source-agreements }
  else { $s = Join-Path $env:TEMP 'dotnet-install.ps1'; Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $s; & powershell -NoProfile -ExecutionPolicy Bypass -File $s -Channel 10.0 }
  $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
  if (-not (Have 'dotnet')) { throw 'Nepodarilo sa nainštalovať .NET SDK 10.' }
}
$env:STUDYSENDER_DATA = Join-Path $root 'devdata'
New-Item -ItemType Directory -Force -Path $env:STUDYSENDER_DATA | Out-Null
Write-Host "Spúšťam na http://localhost:8449 (dáta: $env:STUDYSENDER_DATA). Ukončenie: Ctrl+C"
dotnet run --project (Join-Path $root 'src\StudySender.Host\StudySender.Host.csproj') --urls http://localhost:8449
