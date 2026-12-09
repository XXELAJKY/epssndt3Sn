; Via.Imagia Teleradiology Gateway (ePACS / mDEX / T3C) – inštalátor pre Windows Server
; © 2026 VIAIMAGIA.COM & Claude
; Zostavenie: build\Build-Installer.ps1 (pripraví publish a spustí ISCC)

#define AppName "Via.Imagia Teleradiology Gateway"
#define AppVersion "0.5.13"
#define AppExe "StudySender.exe"
#ifndef PublishDir
  #define PublishDir "..\build\publish"
#endif

[Setup]
AppId={{7B2C5E1A-3D44-4F0B-9A1E-5C6D2E8F4A10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=VIAIMAGIA.COM
AppPublisherURL=https://www.viaimagia.com
VersionInfoVersion={#AppVersion}
VersionInfoCompany=VIAIMAGIA.COM
VersionInfoDescription={#AppName} – inštalátor
VersionInfoCopyright=© 2026 VIAIMAGIA.COM & Claude
DefaultDirName={autopf}\StudySender
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\build\installer
OutputBaseFilename=StudySender-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardImageFile=assets\wizard-164.bmp,assets\wizard-246.bmp,assets\wizard-328.bmp
WizardSmallImageFile=assets\small-55.bmp,assets\small-83.bmp,assets\small-110.bmp
SetupIconFile=assets\studysender.ico
UninstallDisplayIcon={app}\StudySender.exe
UninstallDisplayName={#AppName}
InfoBeforeFile=pred-instalaciou.txt
CloseApplications=no
ShowLanguageDialog=no

[Languages]
Name: "slovak"; MessagesFile: "compiler:Languages\Slovak.isl"

[Messages]
slovak.WelcomeLabel1=Víta vás inštalátor aplikácie {#AppName}
slovak.WelcomeLabel2=Inštalátor nainštaluje na tento počítač webovú službu na odosielanie DICOM štúdií do sietí ePACS, mDEX a T3C.%n%nPred pokračovaním zatvorte ostatné aplikácie.

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "scripts\Install-Service.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "scripts\Uninstall-Service.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion

[INI]
Filename: "{app}\Administracia.url"; Section: "InternetShortcut"; Key: "URL"; String: "{code:AdminUrl}"

[Icons]
Name: "{group}\Administrácia (prehliadač)"; Filename: "{app}\Administracia.url"; IconFilename: "{app}\StudySender.exe"
Name: "{group}\Odinštalovať {#AppName}"; Filename: "{uninstallexe}"
Name: "{commondesktop}\Via.Imagia Teleradiology Gateway"; Filename: "{app}\Administracia.url"; IconFilename: "{app}\StudySender.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Vytvoriť odkaz na pracovnej ploche"; GroupDescription: "Odkazy:"; Flags: unchecked

[Registry]
Root: HKLM; Subkey: "Software\VIAIMAGIA\StudySender"; ValueType: string; ValueName: "DataDir"; ValueData: "{code:DataDirValue}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\VIAIMAGIA\StudySender"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"

[Run]
Filename: "{app}\Administracia.url"; Description: "Otvoriť administráciu v prehliadači"; Flags: postinstall shellexec skipifsilent nowait

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\Uninstall-Service.ps1"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[Code]
var
  PageServer, PagePfxPwd, PageAdmin: TInputQueryWizardPage;
  PageCertMode, PageOptions: TInputOptionWizardPage;
  PagePfxFile: TInputFileWizardPage;
  Upgrade: Boolean;
  PrevData: String;
  UninstallDataDir: String;

function CertModeName: String;
begin
  case PageCertMode.SelectedValueIndex of
    0: Result := 'pfx';
    1: Result := 'selfsigned';
  else
    Result := 'none';
  end;
end;

function DataDirValue(Param: String): String;
begin
  Result := Trim(PageServer.Values[2]);
end;

{ Adresa administrácie podľa zadaného servera, portu a (ne)použitia HTTPS. }
function AdminUrl(Param: String): String;
var
  Scheme: String;
begin
  if CertModeName = 'none' then Scheme := 'http' else Scheme := 'https';
  Result := Scheme + '://' + Trim(PageServer.Values[1]) + ':' + Trim(PageServer.Values[0]) + '/';
end;

function PortInUse(Port: Integer): Boolean;
var
  Rc: Integer;
begin
  Result := False;
  if Exec('powershell.exe',
    '-NoProfile -ExecutionPolicy Bypass -Command "if (Get-NetTCPConnection -LocalPort ' + IntToStr(Port) + ' -State Listen -ErrorAction SilentlyContinue) { exit 1 } else { exit 0 }"',
    '', SW_HIDE, ewWaitUntilTerminated, Rc) then
    Result := Rc = 1;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not IsWin64 then
  begin
    MsgBox('Táto aplikácia vyžaduje 64-bitový Windows.', mbError, MB_OK);
    Result := False;
  end;
  Upgrade := RegQueryStringValue(HKLM, 'Software\VIAIMAGIA\StudySender', 'DataDir', PrevData);
end;

procedure InitializeWizard;
var
  Desc: String;
begin
  if Upgrade then
    Desc := 'Zistená existujúca inštalácia. Nastavenia a databáza zostanú zachované, kým nezvolíte inak.'
  else
    Desc := 'Zadajte základné údaje webovej služby. Hodnoty možno neskôr zmeniť v administrácii.';
  PageServer := CreateInputQueryPage(wpSelectDir, 'Nastavenie servera', Desc, '');
  PageServer.Add('Port (HTTPS):', False);
  PageServer.Add('Názov servera (DNS), pod ktorým sa k službe pripájajú používatelia:', False);
  PageServer.Add('Priečinok s údajmi (databáza, certifikáty):', False);
  PageServer.Values[0] := ExpandConstant('{param:PORT|8449}');
  PageServer.Values[1] := ExpandConstant('{param:HOSTNAME|}');
  if PageServer.Values[1] = '' then PageServer.Values[1] := GetComputerNameString;
  PageServer.Values[2] := ExpandConstant('{param:DATADIR|}');
  if PageServer.Values[2] = '' then
  begin
    if Upgrade then PageServer.Values[2] := PrevData
    else PageServer.Values[2] := ExpandConstant('{commonappdata}\StudySender');
  end;

  PageCertMode := CreateInputOptionPage(PageServer.ID, 'SSL certifikát',
    'Aký certifikát použiť pre HTTPS?', 'Certifikát možno neskôr vymeniť v administrácii (Server a SSL).', True, False);
  PageCertMode.Add('Vlastný certifikát (súbor PFX)');
  PageCertMode.Add('Vytvoriť self-signed certifikát (na skúšku, prehliadač zobrazí upozornenie)');
  PageCertMode.Add('Bez HTTPS (len HTTP, neodporúča sa)');
  if CompareText(ExpandConstant('{param:CERTMODE|selfsigned}'), 'pfx') = 0 then PageCertMode.SelectedValueIndex := 0
  else if CompareText(ExpandConstant('{param:CERTMODE|selfsigned}'), 'none') = 0 then PageCertMode.SelectedValueIndex := 2
  else PageCertMode.SelectedValueIndex := 1;

  PagePfxFile := CreateInputFilePage(PageCertMode.ID, 'Certifikát PFX',
    'Vyberte súbor certifikátu.', 'Používa sa len pri vlastnom certifikáte.');
  PagePfxFile.Add('Súbor PFX:', 'Certifikát PFX|*.pfx;*.p12|Všetky súbory|*.*', '.pfx');
  PagePfxFile.Values[0] := ExpandConstant('{param:PFXFILE|}');

  PagePfxPwd := CreateInputQueryPage(PagePfxFile.ID, 'Heslo k certifikátu', 'Zadajte heslo k súboru PFX.', '');
  PagePfxPwd.Add('Heslo:', True);
  PagePfxPwd.Values[0] := ExpandConstant('{param:PFXPASSWORD|}');

  PageOptions := CreateInputOptionPage(PagePfxPwd.ID, 'Možnosti', 'Ďalšie nastavenia', '', False, False);
  PageOptions.Add('Povoliť port vo firewalle Windows');
  PageOptions.Add('Prepísať existujúce nastavenia servera (settings.json)');
  PageOptions.Values[0] := True;
  PageOptions.Values[1] := False;

  PageAdmin := CreateInputQueryPage(PageOptions.ID, 'Prvý správca',
    'Účet správcu webovej služby (voliteľné)',
    'Vyplňte, ak chcete správcu vytvoriť hneď. Ak polia necháte prázdne, pri prvom otvorení webu zadáte kód zo súboru setup-code.txt v priečinku s údajmi (nájdete ho len na serveri).');
  PageAdmin.Add('Meno správcu:', False);
  PageAdmin.Add('Heslo (aspoň 10 znakov):', True);
  PageAdmin.Add('Heslo znova:', True);
  PageAdmin.Values[0] := ExpandConstant('{param:ADMINUSER|}');
  PageAdmin.Values[1] := ExpandConstant('{param:ADMINPASSWORD|}');
  PageAdmin.Values[2] := PageAdmin.Values[1];
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (PageID = PagePfxFile.ID) or (PageID = PagePfxPwd.ID) then
    Result := PageCertMode.SelectedValueIndex <> 0;
  if (PageID = PageAdmin.ID) and Upgrade then Result := True;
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
    end
    else if (not Upgrade) and PortInUse(Port) then
      Result := MsgBox('Port ' + IntToStr(Port) + ' už používa iná aplikácia. Služba sa na ňom nespustí, kým sa neuvoľní.' + #13#10#13#10 + 'Pokračovať aj tak?',
        mbConfirmation, MB_YESNO) = IDYES;
  end
  else if CurPageID = PageAdmin.ID then
  begin
    if (Trim(PageAdmin.Values[0]) <> '') or (PageAdmin.Values[1] <> '') then
    begin
      if Trim(PageAdmin.Values[0]) = '' then
      begin MsgBox('Zadajte meno správcu alebo polia nechajte prázdne.', mbError, MB_OK); Result := False; end
      else if Length(PageAdmin.Values[1]) < 10 then
      begin MsgBox('Heslo musí mať aspoň 10 znakov.', mbError, MB_OK); Result := False; end
      else if PageAdmin.Values[1] <> PageAdmin.Values[2] then
      begin MsgBox('Heslá sa nezhodujú.', mbError, MB_OK); Result := False; end;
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

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  Cert, Fw: String;
begin
  case PageCertMode.SelectedValueIndex of
    0: Cert := 'vlastný súbor PFX';
    1: Cert := 'self-signed (vytvorí sa pri inštalácii)';
  else
    Cert := 'bez HTTPS';
  end;
  if PageOptions.Values[0] then Fw := 'áno' else Fw := 'nie';
  Result := 'Umiestnenie programu:' + NewLine + Space + WizardDirValue + NewLine + NewLine +
    'Nastavenie servera:' + NewLine +
    Space + 'Adresa: ' + AdminUrl('') + NewLine +
    Space + 'Priečinok s údajmi: ' + DataDirValue('') + NewLine +
    Space + 'Certifikát: ' + Cert + NewLine +
    Space + 'Povoliť port vo firewalle: ' + Fw + NewLine;
  if Trim(PageAdmin.Values[0]) <> '' then Result := Result + Space + 'Prvý správca: ' + Trim(PageAdmin.Values[0]) + NewLine
  else if not Upgrade then Result := Result + Space + 'Prvý správca: sa vytvorí pri prvom otvorení webu (kód v súbore setup-code.txt)' + NewLine;
  if Upgrade and not PageOptions.Values[1] then
    Result := Result + NewLine + 'Existujúce nastavenia a databáza zostanú zachované.' + NewLine;
  if MemoTasksInfo <> '' then Result := Result + NewLine + MemoTasksInfo;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Lines: TStringList;
  Fw, Ow, ErrText: String;
  ErrLines: TStringList;
  Rc: Integer;
begin
  if CurStep = ssInstall then
  begin
    { Pred skopírovaním súborov zastaviť bežiacu službu (aktualizácia). }
    Exec('sc.exe', 'stop StudySender', '', SW_HIDE, ewWaitUntilTerminated, Rc);
    Sleep(1500);
  end;
  if CurStep = ssPostInstall then
  begin
    if PageOptions.Values[0] then Fw := '1' else Fw := '0';
    if PageOptions.Values[1] then Ow := '1' else Ow := '0';
    Lines := TStringList.Create;
    try
      Lines.Add('Port=' + Trim(PageServer.Values[0]));
      Lines.Add('Hostname=' + Trim(PageServer.Values[1]));
      Lines.Add('DataDir=' + Trim(PageServer.Values[2]));
      Lines.Add('CertMode=' + CertModeName);
      Lines.Add('PfxFile=' + PagePfxFile.Values[0]);
      Lines.Add('PfxPassword=' + PagePfxPwd.Values[0]);
      Lines.Add('Firewall=' + Fw);
      Lines.Add('Overwrite=' + Ow);
      Lines.Add('SupportUrl=' + ExpandConstant('{param:SUPPORTURL|}'));
      Lines.Add('SupportText=' + ExpandConstant('{param:SUPPORTTEXT|}'));
      if (not Upgrade) and (Trim(PageAdmin.Values[0]) <> '') then
      begin
        Lines.Add('AdminUser=' + Trim(PageAdmin.Values[0]));
        Lines.Add('AdminPassword=' + PageAdmin.Values[1]);
      end;
      Lines.SaveToFile(ExpandConstant('{tmp}\ss-params.txt'));
    finally
      Lines.Free;
    end;
    WizardForm.StatusLabel.Caption := 'Nastavujem a spúšťam službu...';
    if not Exec('powershell.exe',
      ExpandConstant('-NoProfile -ExecutionPolicy Bypass -File "{app}\scripts\Install-Service.ps1" -ParamFile "{tmp}\ss-params.txt" -InstallDir "{app}"'),
      '', SW_HIDE, ewWaitUntilTerminated, Rc) or (Rc <> 0) then
    begin
      ErrText := '';
      ErrLines := TStringList.Create;
      try
        if FileExists(ExpandConstant('{%TEMP}\StudySender-install-error.txt')) then
        begin
          ErrLines.LoadFromFile(ExpandConstant('{%TEMP}\StudySender-install-error.txt'));
          ErrText := ErrLines.Text;
        end;
      finally
        ErrLines.Free;
      end;
      MsgBox('Službu sa nepodarilo nastaviť.' + #13#10#13#10 + Trim(ErrText) + #13#10#13#10 +
        'Podrobnosti: ' + ExpandConstant('{%TEMP}\StudySender-install.log'), mbError, MB_OK);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegQueryStringValue(HKLM, 'Software\VIAIMAGIA\StudySender', 'DataDir', UninstallDataDir);
  if (CurUninstallStep = usPostUninstall) and (UninstallDataDir <> '') and DirExists(UninstallDataDir) then
    if MsgBox('Odstrániť aj údaje služby (databáza, certifikáty, nastavenia) z priečinka' + #13#10 + UninstallDataDir + ' ?' + #13#10#13#10 +
      'Zvoľte Nie, ak plánujete službu znova nainštalovať a chcete údaje zachovať.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(UninstallDataDir, True, True, True);
end;
