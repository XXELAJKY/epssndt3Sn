# Odinštalovanie služby (dáta v ProgramData ostávajú). © 2026 VIAIMAGIA.COM & Claude
param([switch]$RemoveData, [string]$DataDir)
$ErrorActionPreference = 'SilentlyContinue'
$svc = Get-Service -Name StudySender
if ($svc) { if ($svc.Status -ne 'Stopped') { Stop-Service StudySender -Force }; & sc.exe delete StudySender | Out-Null }
Get-NetFirewallRule -DisplayName 'StudySender' | Remove-NetFirewallRule
if ($RemoveData -and $DataDir -and (Test-Path $DataDir)) { Remove-Item -LiteralPath $DataDir -Recurse -Force }
exit 0
