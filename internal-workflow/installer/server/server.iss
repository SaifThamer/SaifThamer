; Server installer. Build with installer\build.ps1.
#ifndef AppVersion
  #error Build with installer\build.ps1
#endif
[Setup]
AppId={{B1C3F2D4-52C7-4B0B-8E7B-7D0E6A3D5F01}
AppName={cm:Product}
AppVersion={#AppVersion}
AppVerName={cm:Product} {#AppVersion}
DefaultDirName={autopf}\InternalWorkflow\Server
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir={#OutDir}
OutputBaseFilename=ServerSetup
Compression=lzma2/fast
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#if Ver >= EncodeVer(7,0,0)
SetupArchitecture=x64
#endif
PrivilegesRequired=admin
MinVersion=10.0.17763
CloseApplications=no
WizardStyle=modern
SetupLogging=yes
ShowLanguageDialog=auto

[Languages]
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ar.Product=خادم نظام إدارة المعاملات والمهام
en.Product=Internal Workflow Server
ar.InfoTitle=بيانات الخادم
en.InfoTitle=Server details
ar.InfoText=يظهر اسم الخادم للموظفين عند الاتصال. هذا هو الحساب الأول، وله كل الصلاحيات.
en.InfoText=Staff see the server name when they connect. This is the first account and it has every permission.
ar.ServerName=اسم الخادم:
en.ServerName=Server name:
ar.ServerDefault=خادم الدائرة
en.ServerDefault=Department server
ar.AdminUser=اسم مستخدم مدير النظام:
en.AdminUser=Administrator user name:
ar.Password=كلمة المرور (10 أحرف على الأقل، حروف وأرقام):
en.Password=Password (at least 10 characters, letters and digits):
ar.Password2=تأكيد كلمة المرور:
en.Password2=Confirm the password:
ar.BadPassword=كلمة المرور يجب أن تتكون من 10 أحرف على الأقل وتحتوي حروفاً إنجليزية وأرقاماً.
en.BadPassword=The password needs at least 10 characters, with English letters and digits.
ar.NoMatch=كلمتا المرور غير متطابقتين.
en.NoMatch=The passwords do not match.
ar.BadName=أدخل اسم الخادم، واسم مستخدم من حروف إنجليزية وأرقام فقط.
en.BadName=Enter the server name, and a user name made of English letters and digits only.
ar.FoldersTitle=أماكن الحفظ
en.FoldersTitle=Where to store data
ar.FoldersText=يُفضّل حفظ النسخ الاحتياطية على قرص منفصل. تلف القرص الواحد يعني فقدان البيانات ونسخها معاً.
en.FoldersText=Keep the backups on a separate disk if you can. If both are on one disk, a disk failure loses both.
ar.DataFolder=مجلد البيانات (قاعدة البيانات والملفات):
en.DataFolder=Data folder (database and files):
ar.BackupFolder=مجلد النسخ الاحتياطية:
en.BackupFolder=Backup folder:
ar.BadFolder=اختر مجلدين مختلفين على أقراص محلية، ولا تضع مجلد البيانات داخل مجلد النسخ.
en.BadFolder=Choose two different folders on local disks, and do not put the data folder inside the backup folder.
ar.NotEmpty=المجلد التالي يحتوي ملفات. اختر مجلداً فارغاً أو جديداً حتى لا تتغير صلاحيات ملفاتك:
en.NotEmpty=This folder contains files. Choose an empty or new folder, so that permissions on your files are not changed:
ar.Working=تجهيز قاعدة البيانات والخدمات. قد يستغرق ذلك دقائق...
en.Working=Preparing the database and services. This can take a few minutes...
ar.Runtime=تثبيت مكتبات Microsoft Visual C++...
en.Runtime=Installing the Microsoft Visual C++ runtime...
ar.Failed=لم يكتمل تجهيز الخادم. لم تُحذف أي بيانات.%n%nالتفاصيل في الملف:%n
en.Failed=The server could not be prepared. No data was deleted.%n%nDetails are in this file:%n
ar.BackupFailed=فشلت النسخة الاحتياطية السابقة للترقية، لذلك أوقفت الترقية قبل تغيير أي ملف. التفاصيل في الملف:%n
en.BackupFailed=The safety backup before the upgrade failed, so the upgrade stopped before changing any file. Details are in this file:%n
ar.ClientTask=تثبيت برنامج الموظفين وشاشة إدارة الخادم على هذا الجهاز
en.ClientTask=Also install the staff program and the server administration screen on this computer
ar.PackageLink=فتح مجلد حزمة أجهزة الموظفين (ClientPackage)
en.PackageLink=Open the package for staff computers (ClientPackage)

[Tasks]
Name: "client"; Description: "{cm:ClientTask}"

[Files]
Source: "{#ServerDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PgDir}\*"; DestDir: "{app}\pgsql"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "install-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "uninstall-server.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "{#VcRedist}"; DestDir: "{tmp}"; DestName: "vc_redist.x64.exe"; Flags: deleteafterinstall
Source: "{#OutDir}\ClientSetup.exe"; DestDir: "{app}\ClientPackage"; Flags: ignoreversion

[Run]
Filename: "{win}\explorer.exe"; Parameters: """{app}\ClientPackage"""; Description: "{cm:PackageLink}"; Flags: postinstall nowait skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall-server.ps1"" -AppDir ""{app}"""; Flags: runhidden; RunOnceId: "RemoveServices"

[UninstallDelete]
Type: files; Name: "{app}\ClientPackage\server-trust.json"

[Registry]
; Remembers where the data is, so that upgrades find it. Kept after uninstalling, like the data.
Root: HKLM; Subkey: "Software\InternalWorkflow\Server"; ValueType: string; ValueName: "DataDir"; ValueData: "{code:DataDir}"

[Code]
var
  Info: TInputQueryWizardPage;
  Folders: TInputDirWizardPage;
  Upgrade: Boolean;
  SavedDataDir: String;
  Failed: Boolean;

function DataDir(Param: String): String;
begin
  if Upgrade then Result := SavedDataDir else Result := RemoveBackslashUnlessRoot(Folders.Values[0]);
end;

function PowerShell(Arguments, LogFile: String): Boolean;
var
  Code: Integer;
  Script: String;
begin
  Script := ExpandConstant('{app}\scripts\install-server.ps1');
  { cmd is only used to send the output to the log file. }
  Result := Exec(ExpandConstant('{cmd}'), '/S /C ""' + ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe') +
    '" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '" -AppDir "' + ExpandConstant('{app}') + '" ' + Arguments + ' > "' + LogFile + '" 2>&1"',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function LogPath: String;
begin
  Result := ExpandConstant('{commonappdata}\InternalWorkflow-setup.log');
end;

procedure InitializeWizard;
begin
  Upgrade := RegQueryStringValue(HKLM, 'Software\InternalWorkflow\Server', 'DataDir', SavedDataDir) and FileExists(AddBackslash(SavedDataDir) + 'server.json');
  Info := CreateInputQueryPage(wpWelcome, CustomMessage('InfoTitle'), '', CustomMessage('InfoText'));
  Info.Add(CustomMessage('ServerName'), False);
  Info.Add(CustomMessage('AdminUser'), False);
  Info.Add(CustomMessage('Password'), True);
  Info.Add(CustomMessage('Password2'), True);
  Info.Values[0] := ExpandConstant('{param:ServerName|' + CustomMessage('ServerDefault') + '}');
  Info.Values[1] := ExpandConstant('{param:AdminUser|admin}');
  if WizardSilent then begin
    { Unattended installation: the password comes from an environment variable, because command lines are visible to other programs. }
    Info.Values[2] := GetEnv('IW_ADMIN_PASSWORD');
    Info.Values[3] := Info.Values[2];
  end;
  Folders := CreateInputDirPage(Info.ID, CustomMessage('FoldersTitle'), '', CustomMessage('FoldersText'), False, '');
  Folders.Add(CustomMessage('DataFolder'));
  Folders.Add(CustomMessage('BackupFolder'));
  Folders.Values[0] := ExpandConstant('{param:DataDir|{commonappdata}\InternalWorkflow\Server}');
  Folders.Values[1] := ExpandConstant('{param:BackupDir|{sd}\InternalWorkflowBackups}');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Upgrade and ((PageID = Info.ID) or (PageID = Folders.ID));
end;

function StrongPassword(S: String): Boolean;
var
  I: Integer;
  Letter, Digit: Boolean;
begin
  Letter := False;
  Digit := False;
  for I := 1 to Length(S) do begin
    if ((S[I] >= 'a') and (S[I] <= 'z')) or ((S[I] >= 'A') and (S[I] <= 'Z')) then Letter := True;
    if (S[I] >= '0') and (S[I] <= '9') then Digit := True;
  end;
  Result := (Length(S) >= 10) and Letter and Digit;
end;

function SimpleName(S: String): Boolean;
var
  I: Integer;
begin
  Result := S <> '';
  for I := 1 to Length(S) do
    if not (((S[I] >= 'a') and (S[I] <= 'z')) or ((S[I] >= 'A') and (S[I] <= 'Z')) or ((S[I] >= '0') and (S[I] <= '9')) or (S[I] = '.') or (S[I] = '_')) then Result := False;
end;

function IsEmptyFolder(Dir: String): Boolean;
var
  R: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', R) then
  try
    repeat
      if (R.Name <> '.') and (R.Name <> '..') then Result := False;
    until not FindNext(R);
  finally
    FindClose(R);
  end;
end;

function LocalFolder(S: String): Boolean;
begin
  { A full path such as D:\Data, not a drive root and not a network share. }
  Result := (Length(S) > 3) and (S[2] = ':') and (S[3] = '\') and (Pos('"', S) = 0) and (Pos('%', S) = 0);
end;

function InfoProblem: String;
begin
  Result := '';
  if (Trim(Info.Values[0]) = '') or (Pos('"', Info.Values[0]) > 0) or (Pos('%', Info.Values[0]) > 0) or not SimpleName(Info.Values[1]) then
    Result := CustomMessage('BadName')
  else if Info.Values[2] <> Info.Values[3] then
    Result := CustomMessage('NoMatch')
  else if not StrongPassword(Info.Values[2]) then
    Result := CustomMessage('BadPassword');
end;

function FolderProblem: String;
var
  D, B: String;
begin
  Result := '';
  D := RemoveBackslashUnlessRoot(Folders.Values[0]);
  B := RemoveBackslashUnlessRoot(Folders.Values[1]);
  if not LocalFolder(D) or not LocalFolder(B) or (Pos(Lowercase(B) + '\', Lowercase(D) + '\') = 1) then
    Result := CustomMessage('BadFolder')
  else if not IsEmptyFolder(D) then
    Result := CustomMessage('NotEmpty') + #13#10 + D
  else if not IsEmptyFolder(B) then
    Result := CustomMessage('NotEmpty') + #13#10 + B;
end;

function NextButtonClick(PageID: Integer): Boolean;
var
  Problem: String;
begin
  Problem := '';
  if not WizardSilent then begin
    if PageID = Info.ID then Problem := InfoProblem;
    if PageID = Folders.ID then Problem := FolderProblem;
  end;
  Result := Problem = '';
  if not Result then MsgBox(Problem, mbError, MB_OK);
end;

{ Before any program file is replaced: back up with the old version and stop the services. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { A silent installation does not stop on the wizard pages, so the answers are checked again here. }
  if not Upgrade then begin
    Result := InfoProblem;
    if Result = '' then Result := FolderProblem;
    if Result <> '' then exit;
  end;
  if Upgrade and FileExists(ExpandConstant('{app}\scripts\install-server.ps1')) then
    if not PowerShell('-Phase PrepareUpgrade -DataDir "' + SavedDataDir + '"', LogPath) then
      Result := CustomMessage('BackupFailed') + LogPath;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Secret, Arguments: String;
  Lines: TArrayOfString;
begin
  if CurStep <> ssPostInstall then exit;
  WizardForm.StatusLabel.Caption := CustomMessage('Runtime');
  Exec(ExpandConstant('{tmp}\vc_redist.x64.exe'), '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, Code);
  WizardForm.StatusLabel.Caption := CustomMessage('Working');
  Arguments := '-Phase Install -DataDir "' + DataDir('') + '"';
  if not Upgrade then begin
    { The temporary folder of an elevated installer is readable by administrators only. The script deletes the file. }
    Secret := ExpandConstant('{tmp}\p.txt');
    SetArrayLength(Lines, 1);
    Lines[0] := Info.Values[2];
    SaveStringsToUTF8FileWithoutBOM(Secret, Lines, False);
    Arguments := Arguments + ' -BackupDir "' + RemoveBackslashUnlessRoot(Folders.Values[1]) + '" -ServerName "' + Trim(Info.Values[0]) + '" -AdminUser "' + Info.Values[1] + '" -AdminPasswordFile "' + Secret + '"';
  end;
  Failed := not PowerShell(Arguments, LogPath);
  if Secret <> '' then DeleteFile(Secret);
  if Failed then begin
    SuppressibleMsgBox(CustomMessage('Failed') + LogPath, mbCriticalError, MB_OK, IDOK);
    exit;
  end;
  FileCopy(AddBackslash(DataDir('')) + 'server-trust.json', ExpandConstant('{app}\ClientPackage\server-trust.json'), False);
  if WizardIsTaskSelected('client') then
    Exec(ExpandConstant('{app}\ClientPackage\ClientSetup.exe'), '/VERYSILENT /NORESTART /TASKS="desktopicon,admin"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function GetCustomSetupExitCode: Integer;
begin
  if Failed then Result := 1 else Result := 0;
end;
