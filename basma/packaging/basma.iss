; Inno Setup script for Basma Pro — builds BasmaPro-Setup-<version>.exe
; Build first:  pyinstaller ... (see build_windows.bat), then:  iscc packaging\basma.iss
#define AppVer GetEnv("BASMA_VERSION")
#if AppVer == ""
  #define AppVer "1.0.0"
#endif
#define AppName "بصمة برو"

[Setup]
AppId={{8C2F6B1E-3D4A-4F7B-9E21-5A0C1B2D3E4F}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher=Basma Pro
VersionInfoVersion={#AppVer}
VersionInfoProductName=Basma Pro
DefaultDirName={autopf}\BasmaPro
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\BasmaPro.exe
SetupIconFile=basma.ico
OutputDir=..\dist\installer
OutputBaseFilename=BasmaPro-Setup-{#AppVer}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes

[Languages]
#ifexist "Arabic.isl"
Name: "arabic"; MessagesFile: "Arabic.isl"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\BasmaPro\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\BasmaPro.exe"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\BasmaPro.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\BasmaPro.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
