[Setup]
AppId=DaoGuide
AppName=DAO Guide
AppVersion=0.2.0
DefaultDirName={localappdata}\Programs\DaoGuide
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\0.2.0
OutputBaseFilename=DaoGuide-Setup
UninstallDisplayIcon={app}\DaoGuide.exe
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\artifacts\0.2.0\portable\DaoGuide.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\DAO Guide"; Filename: "{app}\DaoGuide.exe"
