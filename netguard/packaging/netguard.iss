; Inno Setup script for NetGuard — builds a Windows installer (setup.exe).
; Compile AFTER building dist\NetGuard.exe (PyInstaller), with Inno Setup 6:
;   "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" packaging\netguard.iss
; Output: dist\NetGuard-Setup.exe

#define MyAppName "NetGuard"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "NetGuard"
#define MyAppExeName "NetGuard.exe"

[Setup]
AppId={{B7A4D2E1-9C3F-4A6B-8E21-5D0C7F9A1B33}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=..\dist
OutputBaseFilename=NetGuard-Setup
SetupIconFile=..\assets\icon.ico
Compression=lzma2
SolidCompression=yes
; The app needs admin (DNS port 53 + system DNS changes), so install elevated.
PrivilegesRequired=admin
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startupicon"; Description: "Start NetGuard automatically when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "..\dist\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{userstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
