[Setup]
AppId=DaoGuide
AppName=DAO Guide
AppVersion=0.3.1
VersionInfoVersion=0.3.1.0
VersionInfoCopyright=© 2027 DAO Guide
AppCopyright=© 2027 DAO Guide
LicenseFile=RuntimeTerms.txt
DefaultDirName={localappdata}\Programs\DaoGuide
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\0.3.1
OutputBaseFilename=DaoGuide-Setup
SetupIconFile=..\src\DaoGuide\Assets\DaoGuide.ico
UninstallDisplayIcon={app}\DaoGuide.exe
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "wizard_dlc"; Description: "Восстановление купленных DLC"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked
Name: "wizard_bonus"; Description: "Бонусные дополнения DAZIP"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked
Name: "wizard_base"; Description: "Выбор русского перевода и озвучки"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked
Name: "wizard_dlc_ru"; Description: "Русский перевод DLC"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked
Name: "wizard_tale"; Description: "Необязательное A Tale of Orzammar"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked
Name: "wizard_fixes"; Description: "Исправления и интерфейс"; GroupDescription: "Напоминания для мастера (игра не изменяется):"; Flags: unchecked

[Files]
Source: "..\artifacts\0.3.1\portable\DaoGuide.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\0.3.1\portable\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "RuntimeTerms.txt"; DestDir: "{app}"; DestName: "RUNTIME-TERMS.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\DAO Guide"; Filename: "{app}\DaoGuide.exe"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := not WizardSilent() or (ExpandConstant('{param:AcceptDaoRuntimeTerms|}') = '1');
  if not Result then
    Log('Silent setup refused: read RuntimeTerms.txt and explicitly acknowledge /AcceptDaoRuntimeTerms=1 before using silent mode.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Prefs, PrefDir: String;
begin
  if (CurStep <> ssPostInstall) or WizardSilent() then Exit;
  Prefs := '';
  if WizardIsTaskSelected('wizard_dlc') then Prefs := Prefs + 'dlc' + #13#10;
  if WizardIsTaskSelected('wizard_bonus') then Prefs := Prefs + 'bonus' + #13#10;
  if WizardIsTaskSelected('wizard_base') then Prefs := Prefs + 'base-ru' + #13#10;
  if WizardIsTaskSelected('wizard_dlc_ru') then Prefs := Prefs + 'dlc-ru' + #13#10;
  if WizardIsTaskSelected('wizard_tale') then Prefs := Prefs + 'tale' + #13#10;
  if WizardIsTaskSelected('wizard_fixes') then Prefs := Prefs + 'fixes' + #13#10;
  PrefDir := ExpandConstant('{localappdata}\DaoGuide');
  { The app reads these only as hints. Never overwrite wizard progress. }
  if ForceDirectories(PrefDir) then
    if not SaveStringToFile(PrefDir + '\setup-preferences.txt', AnsiString(Prefs), False) then
      Log('Could not save optional wizard reminders.');
end;
