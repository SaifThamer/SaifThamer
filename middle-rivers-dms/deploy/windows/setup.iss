; يجمع حزمة التثبيت في ملف واحد: DMS-Setup.exe. يفك الملفات إلى مجلد لا يكتب فيه إلا المدير، ويفتح نافذة التثبيت، ثم يحذفها.
;   ISCC /DPackage=<مسار الحزمة> /DVersion=1.0.0 /O<مجلد الناتج> setup.iss
[Setup]
AppName=منظومة المراسلات والإحالات
AppVersion={#Version}
VersionInfoVersion={#Version}
DefaultDirName={commonpf64}\DMS-Setup
OutputBaseFilename=DMS-Setup-{#Version}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.17763
Uninstallable=no
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
Compression=lzma2/normal
LZMANumBlockThreads=4
SolidCompression=no

[Languages]
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Files]
Source: "{#Package}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Run]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File ""{app}\setup\Setup.ps1"" {param:Options|}"; Flags: runhidden hidewizard; StatusMsg: "نافذة التثبيت مفتوحة"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssDone then DelTree(ExpandConstant('{app}'), True, True, True);
end;
