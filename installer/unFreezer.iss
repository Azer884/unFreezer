#define AppName "unFreezer"
#define AppVersion "1.1.0"

[Setup]
AppId={{6F1D2B7A-3C54-4E8B-9A21-UNFREEZER0001}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=unFreezer
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=unFreezer-Setup-{#AppVersion}
SetupIconFile=..\Assets\unfreezer.ico
UninstallDisplayIcon={app}\unFreezer.exe
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "startup"; Description: "Start unFreezer when Windows starts"; GroupDescription: "Options:"; Flags: unchecked

[Files]
Source: "..\dist\unFreezer.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\unFreezer.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\unFreezer.exe"; Tasks: desktopicon
Name: "{userstartup}\{#AppName}"; Filename: "{app}\unFreezer.exe"; Tasks: startup

[Run]
Filename: "{app}\unFreezer.exe"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
