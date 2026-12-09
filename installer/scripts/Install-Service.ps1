<#
 Via.Imagia Teleradiology Gateway – nastavenie služby po inštalácii (spúšťa Inno Setup, ako správca).
 © 2026 VIAIMAGIA.COM & Claude
 Vstup: -ParamFile = textový súbor s riadkami kľúč=hodnota (heslo sa tak nedostane do príkazového riadka).
#>
param(
  [Parameter(Mandatory)][string]$ParamFile,
  [Parameter(Mandatory)][string]$InstallDir
)
$ErrorActionPreference = 'Stop'
$log = Join-Path $env:TEMP 'StudySender-install.log'
$errFile = Join-Path $env:TEMP 'StudySender-install-error.txt'
Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue
function Log($m) { "$(Get-Date -Format s) $m" | Tee-Object -FilePath $log -Append | Write-Host }

try {
  $p = @{}
  Get-Content -LiteralPath $ParamFile -Encoding UTF8 | ForEach-Object {
    if ($_ -match '^([^=]+)=(.*)$') { $p[$Matches[1].Trim()] = $Matches[2] }
  }
  $port    = [int]$p['Port']
  $host_   = $p['Hostname']
  $dataDir = $p['DataDir']
  $mode    = $p['CertMode']          # pfx | selfsigned | none
  $svcName = 'StudySender'
  New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
  New-Item -ItemType Directory -Force -Path (Join-Path $dataDir 'certs') | Out-Null
  # [ZMENA 0.5.4 PRÁVA CERTIFIKÁTU] Po predchádzajúcej inštalácii mohol súbor server.pfx ostať bez oprávnení (zlé dedenie) – SYSTEM ho nevedel prečítať a služba nenaštartovala.
  # Pred zápisom prevezmeme vlastníctvo a oprávnenia resetujeme.
  & takeown.exe /F $dataDir /R /D Y 2>&1 | Out-Null
  & icacls.exe $dataDir /reset /T /C 2>&1 | Out-Null
  # [ZMENA 0.4.0 ZABEZPEČENIE] Priečinok s údajmi (databáza, kľúče, kód prvého správcu, log) je prístupný len SYSTEM a správcom.
  & icacls $dataDir /inheritance:r /grant:r 'SYSTEM:(OI)(CI)(F)' 'BUILTIN\Administrators:(OI)(CI)(F)' | Out-Null
  Log "Prístupové práva priečinka $dataDir nastavené (SYSTEM, Administrators)."

  # --- certifikát ---
  $certPath = ''; $certPwd = ''
  if ($mode -eq 'pfx') {
    $certPath = Join-Path $dataDir 'certs\server.pfx'
    Copy-Item -LiteralPath $p['PfxFile'] -Destination $certPath -Force
    $certPwd = $p['PfxPassword']
    Log "Certifikát PFX skopírovaný."
  } elseif ($mode -eq 'selfsigned') {
    $certPath = Join-Path $dataDir 'certs\server.pfx'
    $certPwd = [Guid]::NewGuid().ToString('N')
    $c = New-SelfSignedCertificate -DnsName $host_ -CertStoreLocation Cert:\LocalMachine\My `
         -NotAfter (Get-Date).AddYears(5) -FriendlyName 'StudySender (self-signed)'
    Export-PfxCertificate -Cert $c -FilePath $certPath -Password (ConvertTo-SecureString $certPwd -AsPlainText -Force) | Out-Null
    Remove-Item -LiteralPath ("Cert:\LocalMachine\My\" + $c.Thumbprint) -Force
    Log "Vytvorený self-signed certifikát pre $host_ (platí 5 rokov)."
  }

  # --- settings.json ---
  $server = [ordered]@{ Port = $port; Hostname = $host_; Firewall = ($p['Firewall'] -eq '1') }
  if ($certPath) { $server.CertificatePath = $certPath; $server.CertificatePassword = $certPwd }
  $settings = [ordered]@{ Server = $server }
  $settingsFile = Join-Path $dataDir 'settings.json'
  if (-not (Test-Path $settingsFile) -or $p['Overwrite'] -eq '1') {
    $settings | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFile -Encoding UTF8
    # prístup len SYSTEM a správcovia (obsahuje heslo k certifikátu)
    & icacls $settingsFile /inheritance:r /grant:r 'SYSTEM:(F)' 'BUILTIN\Administrators:(F)' | Out-Null
    & icacls (Join-Path $dataDir 'certs') /inheritance:r /grant:r 'SYSTEM:(OI)(CI)(F)' 'BUILTIN\Administrators:(OI)(CI)(F)' | Out-Null
  } else { Log "settings.json už existuje, ponechaný." }
  # Podpora vývoja (voliteľné, nie je v zdrojových kódoch): inštalátor s parametrom /SUPPORTURL=https://... /SUPPORTTEXT="..." ju zapíše do settings.json (sekcia About).
  if ($p['SupportUrl'] -match '^https://') {
    $cur = Get-Content -LiteralPath $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $about = [ordered]@{ SupportUrl = $p['SupportUrl'] }
    if ($p['SupportText']) { $about.SupportText = $p['SupportText'] }
    if ($cur.PSObject.Properties['About']) { $cur.About = $about } else { $cur | Add-Member -NotePropertyName About -NotePropertyValue $about }
    $cur | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFile -Encoding UTF8
    Log "Nastavená adresa podpory vývoja."
  }

  # --- služba ---
  $exe = Join-Path $InstallDir 'StudySender.exe'
  # [ZMENA 0.5.5 SLUŽBA PREINŠTALOVANIE] Existujúcu službu nemažeme (Windows ju potom drží "označenú na odstránenie", kým sa nezatvorí Správa služieb/Správca úloh).
  # Zastavíme ju, ukončíme proces a len prepíšeme jej nastavenia; vytvárame ju iba ak neexistuje.
  $display = 'Via.Imagia Teleradiology Gateway (ePACS / mDEX / T3C)'
  $desc = 'Webová služba na odosielanie DICOM štúdií. © 2026 VIAIMAGIA.COM'
  $existing = Get-Service -Name $svcName -ErrorAction SilentlyContinue
  if ($existing) {
    if ($existing.Status -ne 'Stopped') { try { Stop-Service $svcName -Force -ErrorAction Stop } catch { Log "Zastavenie služby: $($_.Exception.Message)" } }
    Get-Process -Name 'StudySender' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 30; $i++) { if ((Get-Service -Name $svcName).Status -eq 'Stopped') { break }; Start-Sleep 1 }
    $regSvc = "HKLM:\SYSTEM\CurrentControlSet\Services\$svcName"
    Set-ItemProperty -Path $regSvc -Name ImagePath -Value ('"' + $exe + '"')
    Set-ItemProperty -Path $regSvc -Name DisplayName -Value $display
    Set-ItemProperty -Path $regSvc -Name Description -Value $desc
    Log "Existujúca služba aktualizovaná."
  } else {
    try {
      New-Service -Name $svcName -BinaryPathName "`"$exe`"" -DisplayName $display -Description $desc -StartupType Automatic -ErrorAction Stop | Out-Null
    } catch {
      if ($_.Exception.Message -match 'marked for deletion|označen') { throw "Stará služba StudySender je označená na odstránenie. Zatvorte okno Služby (services.msc) a Správcu úloh a spustite inštaláciu znova; ak to nepomôže, reštartujte počítač a spustite inštalátor ešte raz." }
      throw
    }
  }
  & sc.exe config $svcName start= delayed-auto | Out-Null
  & sc.exe failure $svcName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
  [Environment]::SetEnvironmentVariable('STUDYSENDER_DATA', $dataDir, 'Machine')
  # služba beží ako LocalSystem, premenná prostredia sa pre ňu nastaví v registri služby
  $reg = "HKLM:\SYSTEM\CurrentControlSet\Services\$svcName"
  New-ItemProperty -Path $reg -Name Environment -PropertyType MultiString -Value @("STUDYSENDER_DATA=$dataDir") -Force | Out-Null

  # --- firewall ---
  Get-NetFirewallRule -DisplayName 'StudySender' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
  if ($p['Firewall'] -eq '1') {
    New-NetFirewallRule -DisplayName 'StudySender' -Direction Inbound -Protocol TCP -LocalPort $port -Action Allow | Out-Null
    Log "Pravidlo firewallu pre TCP $port vytvorené."
  }

  # --- prvý správca (voliteľné; inak sa pri prvom otvorení webu zadáva kód zo súboru setup-code.txt) ---
  if ($p['AdminUser'] -and $p['AdminPassword']) {
    @("AdminUser=$($p['AdminUser'])", "AdminPassword=$($p['AdminPassword'])") | Set-Content -LiteralPath (Join-Path $dataDir 'bootstrap.txt') -Encoding UTF8
    Log "Pripravený prvý správca '$($p['AdminUser'])' (vytvorí sa pri štarte služby)."
  }

  try { Start-Service $svcName -ErrorAction Stop }
  catch {
    $tail = ''
    $appLog = Join-Path $dataDir 'logs\app.log'
    if (Test-Path $appLog) { $tail = (Get-Content -LiteralPath $appLog -Tail 8 -ErrorAction SilentlyContinue) -join "`n" }
    throw "Služba sa nespustila: $($_.Exception.Message)`n$tail"
  }
  Log "Služba $svcName spustená na porte $port."
  exit 0
}
catch {
  Log "CHYBA: $($_.Exception.Message)"
  Log "$($_.ScriptStackTrace)"
  try { "$($_.Exception.Message)" | Set-Content -LiteralPath $errFile -Encoding UTF8 } catch {}
  try { if ($dataDir -and (Test-Path $dataDir)) { Copy-Item -LiteralPath $log -Destination (Join-Path $dataDir 'install.log') -Force } } catch {}
  exit 1
}
finally {
  if ($ParamFile -and (Test-Path $ParamFile)) { Remove-Item -LiteralPath $ParamFile -Force -ErrorAction SilentlyContinue }
}
