; Inno Setup script - compile on Windows with Inno Setup 6 (free)
#define AppName "BD Map Editor"
#define AppVersion "2.18.1"
[Setup]
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=BD Map Studio
DefaultDirName={autopf}\BD Map Editor
DefaultGroupName=BD Map Editor
OutputBaseFilename=BDMapEditor-Setup-2.0.0
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
[Files]
Source: "..\BDMapEditor-Windows\*"; DestDir: "{app}"; Flags: recursesubdirs
[Icons]
Name: "{group}\BD Map Editor"; Filename: "{app}\BDMapEditor.exe"
Name: "{autodesktop}\BD Map Editor"; Filename: "{app}\BDMapEditor.exe"
[Run]
Filename: "{app}\BDMapEditor.exe"; Description: "Launch BD Map Editor"; Flags: nowait postinstall skipifsilent
