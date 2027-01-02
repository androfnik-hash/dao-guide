[Setup]
AppId=DaoGuide
AppName=DAO Guide
AppVersion=0.3.2
VersionInfoVersion=0.3.2.0
VersionInfoCopyright=© 2027 DAO Guide
AppCopyright=© 2027 DAO Guide
LicenseFile=RuntimeTerms.txt
DefaultDirName={localappdata}\Programs\DaoGuide
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\0.3.2
OutputBaseFilename=DaoGuide-Setup
SetupIconFile=..\src\DaoGuide\Assets\DaoGuide.ico
UninstallDisplayIcon={app}\DaoGuide.exe
Compression=lzma2
SolidCompression=yes
UsePreviousTasks=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "wizard_dlc"; Description: "Восстановление купленных DLC"; GroupDescription: "Шаги мастера подготовки игры:"; Flags: unchecked
Name: "wizard_fixes"; Description: "Фиксы и интерфейс"; GroupDescription: "Шаги мастера подготовки игры:"; Flags: unchecked
Name: "wizard_bonus"; Description: "Дополнительные DLC (подготовить DAZIP)"; GroupDescription: "Подготовить свои законно полученные файлы (папка Packages рядом с установщиком):"; Flags: unchecked; Check: HasPromo
Name: "wizard_base"; Description: "Русский текст и озвучка игры"; GroupDescription: "Подготовить свои законно полученные файлы (папка Packages рядом с установщиком):"; Flags: unchecked; Check: HasBaseRu
Name: "wizard_dlc_ru"; Description: "Русский перевод DLC"; GroupDescription: "Подготовить свои законно полученные файлы (папка Packages рядом с установщиком):"; Flags: unchecked; Check: HasRuDlc
Name: "wizard_tale"; Description: "A Tale of Orzammar"; GroupDescription: "Подготовить свои законно полученные файлы (папка Packages рядом с установщиком):"; Flags: unchecked; Check: HasTale

[Files]
Source: "..\artifacts\0.3.2\portable\DaoGuide.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\0.3.2\portable\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "RuntimeTerms.txt"; DestDir: "{app}"; DestName: "RUNTIME-TERMS.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\DAO Guide"; Filename: "{app}\DaoGuide.exe"

[Run]
Filename: "{app}\DaoGuide.exe"; Parameters: "--create-app-shortcut"; Description: "Создать ярлык на рабочем столе"; Flags: postinstall skipifsilent unchecked waituntilterminated
Filename: "{app}\DaoGuide.exe"; Description: "Запустить DAO Guide после установки"; Flags: postinstall skipifsilent unchecked nowait

[UninstallRun]
Filename: "{app}\DaoGuide.exe"; Parameters: "--remove-app-shortcut"; Flags: waituntilterminated; RunOnceId: "RemoveOwnDesktopShortcut"

[Code]
function HasPromo(): Boolean;
begin Result := DirExists(ExpandConstant('{src}\Packages\promo-dlc')); end;
function HasBaseRu(): Boolean;
begin Result := DirExists(ExpandConstant('{src}\Packages\base-ru')); end;
function HasRuDlc(): Boolean;
begin Result := DirExists(ExpandConstant('{src}\Packages\ru-dlc')); end;
function HasTale(): Boolean;
begin Result := DirExists(ExpandConstant('{src}\Packages\tale-orzammar')); end;

function InitializeSetup(): Boolean;
begin
  Result := not WizardSilent() or (ExpandConstant('{param:AcceptDaoRuntimeTerms|}') = '1');
  if not Result then
    Log('Silent setup refused: read RuntimeTerms.txt and explicitly acknowledge /AcceptDaoRuntimeTerms=1 before using silent mode.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Prefs, PrefDir, Packs: String;
  Code: Integer;
begin
  if (CurStep <> ssPostInstall) or WizardSilent() then Exit;
  Prefs := '';
  if WizardIsTaskSelected('wizard_dlc') then Prefs := Prefs + 'dlc' + #13#10;
  if WizardIsTaskSelected('wizard_bonus') then Prefs := Prefs + 'bonus' + #13#10;
  if WizardIsTaskSelected('wizard_base') then Prefs := Prefs + 'base-ru' + #13#10;
  if WizardIsTaskSelected('wizard_dlc_ru') then Prefs := Prefs + 'dlc-ru' + #13#10;
  if WizardIsTaskSelected('wizard_tale') then Prefs := Prefs + 'tale' + #13#10;
  if WizardIsTaskSelected('wizard_fixes') then Prefs := Prefs + 'fixes' + #13#10;
  Packs := '';
  if WizardIsTaskSelected('wizard_bonus') then Packs := Packs + 'promo-dlc,';
  if WizardIsTaskSelected('wizard_base') then Packs := Packs + 'base-ru,';
  if WizardIsTaskSelected('wizard_dlc_ru') then Packs := Packs + 'ru-dlc,';
  if WizardIsTaskSelected('wizard_tale') then Packs := Packs + 'tale-orzammar,';
  if Packs <> '' then begin
      WizardForm.StatusLabel.Caption := 'Проверяем и подготавливаем выбранные комплекты...';
      if not Exec(ExpandConstant('{app}\DaoGuide.exe'), '--prepare-packages "' + ExpandConstant('{src}\Packages') + '" ' + Packs,
        ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or ((Code <> 0) and (Code <> 2)) then
        MsgBox('Не все выбранные комплекты готовы. DAO Guide установлен. Недостающие файлы можно указать в мастере подготовки.', mbInformation, MB_OK);
  end;
  PrefDir := ExpandConstant('{localappdata}\DaoGuide');
  { The app reads these only as hints. Never overwrite wizard progress. }
  if ForceDirectories(PrefDir) then
    if not SaveStringToFile(PrefDir + '\setup-preferences.txt', AnsiString(Prefs), False) then
      Log('Could not save optional wizard reminders.');
end;
