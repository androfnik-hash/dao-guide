[Setup]
AppId=DaoGuide
AppName=DAO Guide
AppVersion=0.2.1
VersionInfoVersion=0.2.1.0
VersionInfoCopyright=© 2027 DAO Guide
AppCopyright=© 2027 DAO Guide
LicenseFile=RuntimeTerms.txt
DefaultDirName={localappdata}\Programs\DaoGuide
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\0.2.1
OutputBaseFilename=DaoGuide-Setup
UninstallDisplayIcon={app}\DaoGuide.exe
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\artifacts\0.2.1\portable\DaoGuide.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\0.2.1\portable\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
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
