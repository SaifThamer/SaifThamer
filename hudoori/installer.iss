; مثبّت برنامج حضوري (Inno Setup 6)
#define AppVer GetEnv("HUDOORI_VERSION")
#if AppVer == ""
  #define AppVer "1.0.0"
#endif

[Setup]
AppId={{8C0F5B6E-2B7A-4E7B-9E58-HUDOORI00001}
AppName=Hudoori - حضوري
AppVersion={#AppVer}
AppPublisher=Hudoori
DefaultDirName={autopf}\Hudoori
DefaultGroupName=حضوري
OutputDir=dist
OutputBaseFilename=Hudoori-Setup-{#AppVer}
SetupIconFile=dist\hudoori.ico
UninstallDisplayIcon={app}\Hudoori.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequiredOverridesAllowed=dialog

[Tasks]
Name: "desktopicon"; Description: "إنشاء اختصار على سطح المكتب"; GroupDescription: "اختصارات:"

[Files]
Source: "dist\Hudoori\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\حضوري - إدارة الحضور والانصراف"; Filename: "{app}\Hudoori.exe"
Name: "{autodesktop}\حضوري"; Filename: "{app}\Hudoori.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Hudoori.exe"; Description: "تشغيل حضوري الآن"; Flags: nowait postinstall skipifsilent
