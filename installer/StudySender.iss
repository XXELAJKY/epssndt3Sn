; Odosielanie štúdií (ePACS / mDEX / T3C) – inštalátor pre Windows Server
; © 2026 VIAIMAGIA.COM & Claude
; Zostavenie: build\Build-Installer.ps1 (pripraví publish a spustí ISCC)

#define AppName "Odosielanie štúdií"
#define AppVersion "0.1.0"
#define AppExe "StudySender.exe"
#ifndef PublishDir
  #define PublishDir "..\build\publish"
#endif

[Setup]
AppId={{7B2C5E1A-3D44-4F0B-9A1E-5C6D2E8F4A10}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=VIAIMAGIA.COM
DefaultDirName={autopf}\StudySender
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\build\installer
OutputBaseFilename=StudySender-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName}
MinVersion=10.0

[Languages]
Name: "slovak"; MessagesFile: "compiler:Languages\Slovak.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "scripts\Install-Service.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "scripts\Uninstall-Service.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion

[UninstallRun]
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\Uninstall-Service.ps1"""; \
  Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[Code]
var
  PageServer, PagePfxPwd: TInputQueryWizardPage;
  PageCertMode, PageOptions: TInputOptionWizardPage;
  PagePfxFile: TInputFileWizardPage;

procedure InitializeWizard;
begin
  PageServer := CreateInputQueryPage(wpSelectDir, 'Nastavenie servera',
    'Zadajte základné údaje webovej služby.',
    'Hodnoty možno neskôr zmeniť v administrácii (Server).');
  PageServer.Add('Port (HTTPS):', False);
  PageServer.Add('Názov servera (DNS), pod ktorým sa k službe pripájajú používatelia:', False);
  PageServer.Add('Priečinok s údajmi (databáza, certifikáty):', False);
  PageServer.Values[0] := '8449';
  PageServer.Values[1] := GetComputerNameString;
  PageServer.Values[2] := ExpandConstant('{commonappdata}\StudySender');

  PageCertMode := CreateInputOptionPage(PageServer.ID, 'SSL certifikát',
    'Aký certifikát použiť pre HTTPS?', 'Certifikát možno neskôr vymeniť v administrácii.', True, False);
  PageCertMode.Add('Vlastný certifikát (súbor PFX)');
  PageCertMode.Add('Vytvoriť self-signed certifikát (na skúšku, prehliadač zobrazí upozornenie)');
  PageCertMode.Add('Bez HTTPS (len HTTP, neodporúča sa)');
  PageCertMode.SelectedValueIndex := 1;

  PagePfxFile := CreateInputFilePage(PageCertMode.ID, 'Certifikát PFX',
    'Vyberte súbor certifikátu.', 'Používa sa len pri vlastnom certifikáte.');
  PagePfxFile.Add('Súbor PFX:', 'Certifikát PFX|*.pfx;*.p12|Všetky súbory|*.*', '.pfx');

  PagePfxPwd := CreateInputQueryPage(PagePfxFile.ID, 'Heslo k certifikátu',
    'Zadajte heslo k súboru PFX.', '');
  PagePfxPwd.Add('Heslo:', True);

  PageOptions := CreateInputOptionPage(PagePfxPwd.ID, 'Možnosti', 'Ďalšie nastavenia', '', False, False);
  PageOptions.Add('Povoliť port vo firewalle Windows');
  PageOptions.Values[0] := True;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (PageID = PagePfxFile.ID) or (PageID = PagePfxPwd.ID) then
    Result := PageCertMode.SelectedValueIndex <> 0;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Port: Integer;
begin
  Result := True;
  if CurPageID = PageServer.ID then
  begin
    Port := StrToIntDef(PageServer.Values[0], 0);
    if (Port < 1) or (Port > 65535) then
    begin
      MsgBox('Port musí byť číslo v rozsahu 1–65535.', mbError, MB_OK);
      Result := False;
    end
    else if Trim(PageServer.Values[1]) = '' then
    begin
      MsgBox('Zadajte názov servera.', mbError, MB_OK);
      Result := False;
    end
    else if Trim(PageServer.Values[2]) = '' then
    begin
      MsgBox('Zadajte priečinok pre údaje.', mbError, MB_OK);
      Result := False;
    end;
  end
  else if CurPageID = PagePfxFile.ID then
  begin
    if not FileExists(PagePfxFile.Values[0]) then
    begin
      MsgBox('Vybraný súbor certifikátu neexistuje.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

function CertModeName: String;
begin
  case PageCertMode.SelectedValueIndex of
    0: Result := 'pfx';
    1: Result := 'selfsigned';
  else
    Result := 'none';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Lines: TStringList;
  Fw: String;
  Rc: Integer;
begin
  if CurStep = ssInstall then
  begin
    { Pred skopírovaním súborov zastaviť bežiacu službu (aktualizácia). }
    Exec('sc.exe', 'stop StudySender', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  end;
  if CurStep = ssPostInstall then
  begin
    if PageOptions.Values[0] then Fw := '1' else Fw := '0';
    Lines := TStringList.Create;
    try
      Lines.Add('Port=' + PageServer.Values[0]);
      Lines.Add('Hostname=' + Trim(PageServer.Values[1]));
      Lines.Add('DataDir=' + Trim(PageServer.Values[2]));
      Lines.Add('CertMode=' + CertModeName);
      Lines.Add('PfxFile=' + PagePfxFile.Values[0]);
      Lines.Add('PfxPassword=' + PagePfxPwd.Values[0]);
      Lines.Add('Firewall=' + Fw);
      Lines.Add('Overwrite=0');
      Lines.SaveToFile(ExpandConstant('{tmp}\ss-params.txt'));
    finally
      Lines.Free;
    end;
    WizardForm.StatusLabel.Caption := 'Nastavujem a spúšťam službu...';
    if not Exec('powershell.exe',
      ExpandConstant('-NoProfile -ExecutionPolicy Bypass -File "{app}\scripts\Install-Service.ps1" -ParamFile "{tmp}\ss-params.txt" -InstallDir "{app}"'),
      '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
      MsgBox('Službu sa nepodarilo nastaviť. Podrobnosti: %TEMP%\StudySender-install.log', mbError, MB_OK);
  end;
end;
