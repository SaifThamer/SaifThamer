; Client installer. Build with installer\build.ps1.
#ifndef AppVersion
  #error Build with installer\build.ps1
#endif
[Setup]
AppId={{6E0C6E0B-7C58-4B0E-9C0B-3C4B6E8E1A02}
AppName={cm:Product}
AppVersion={#AppVersion}
AppVerName={cm:Product} {#AppVersion}
DefaultDirName={autopf}\InternalWorkflow\Client
DisableProgramGroupPage=yes
DefaultGroupName={cm:Product}
OutputDir={#OutDir}
OutputBaseFilename=ClientSetup
Compression=lzma2/fast
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#if Ver >= EncodeVer(7,0,0)
SetupArchitecture=x64
#endif
PrivilegesRequired=admin
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no
WizardStyle=modern
UninstallDisplayIcon={app}\InternalWorkflow.Client.exe
ShowLanguageDialog=auto

[Languages]
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ar.Product=نظام إدارة المعاملات والمهام
en.Product=Internal Workflow
ar.Admin=إدارة الخادم والنظام
en.Admin=Server administration
ar.AdminTask=إضافة اختصار إدارة الخادم والنظام (لمدير النظام فقط)
en.AdminTask=Add the server administration shortcut (administrators only)
ar.NoTrust=لم يُعثر على ملف server-trust.json بجانب ملف التثبيت.%n%nسيعمل البرنامج، لكن أول اتصال سيطلب التحقق يدوياً من بصمة الخادم. الأفضل نسخ مجلد ClientPackage كاملاً من جهاز الخادم.%n%nهل تريد المتابعة؟
en.NoTrust=server-trust.json was not found next to the installer.%n%nThe program will work, but the first connection will ask you to verify the server fingerprint by hand. It is better to copy the whole ClientPackage folder from the server computer.%n%nContinue?

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
Name: "admin"; Description: "{cm:AdminTask}"; Flags: unchecked

[Files]
Source: "{#ClientDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{src}\server-trust.json"; DestDir: "{commonappdata}\InternalWorkflow"; Flags: external skipifsourcedoesntexist ignoreversion uninsneveruninstall

[Icons]
Name: "{group}\{cm:Product}"; Filename: "{app}\InternalWorkflow.Client.exe"
Name: "{autodesktop}\{cm:Product}"; Filename: "{app}\InternalWorkflow.Client.exe"; Tasks: desktopicon
Name: "{group}\{cm:Admin}"; Filename: "{app}\InternalWorkflow.Client.exe"; Parameters: "--admin"; Tasks: admin

[Run]
; Users may read which server is trusted, but not change it.
Filename: "{sys}\icacls.exe"; Parameters: """{commonappdata}\InternalWorkflow"" /inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F *S-1-5-32-545:(OI)(CI)RX /Q"; Flags: runhidden; Check: TrustFolderExists
Filename: "{app}\InternalWorkflow.Client.exe"; Description: "{cm:LaunchProgram,{cm:Product}}"; Flags: nowait postinstall runasoriginaluser skipifsilent
; After an automatic update started from inside the program, open it again.
Filename: "{app}\InternalWorkflow.Client.exe"; Flags: nowait runasoriginaluser; Check: IsUpdateRun

[Code]
function TrustFolderExists: Boolean;
begin
  Result := DirExists(ExpandConstant('{commonappdata}\InternalWorkflow'));
end;

function IsUpdateRun: Boolean;
begin
  Result := WizardSilent and not (Pos('/VERYSILENT', Uppercase(GetCmdTail)) > 0);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if WizardSilent then exit;
  if FileExists(ExpandConstant('{src}\server-trust.json')) then exit;
  if FileExists(ExpandConstant('{commonappdata}\InternalWorkflow\server-trust.json')) then exit;
  Result := MsgBox(CustomMessage('NoTrust'), mbConfirmation, MB_YESNO) = IDYES;
end;
