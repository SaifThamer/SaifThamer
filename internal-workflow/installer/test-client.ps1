<#
  Drives the installed client on a real desktop through UI Automation, as a person would: the administration pages, then
  a transaction from creation to acceptance with a colleague, a file, a chat and a signed update.
  Called by test-installation.ps1, whose functions SignIn and Api it uses to act as the colleague.
#>
param([Parameter(Mandatory)] [string] $User, [Parameter(Mandatory)] [string] $Password, [Parameter(Mandatory)] [string] $AdminPassword, [Parameter(Mandatory)] [string] $Screenshots,
    [Parameter(Mandatory)] [scriptblock] $PublishUpdate, [Parameter(Mandatory)] [string] $UpdatedVersion, [Parameter(Mandatory)] [string] $TransactionTitle)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$ui = [Windows.Automation.AutomationElement]
$client = "$env:ProgramFiles\InternalWorkflow\Client\InternalWorkflow.Client.exe"
$errors = "$env:LOCALAPPDATA\InternalWorkflow\Client\errors.log"
New-Item -ItemType Directory -Force $Screenshots | Out-Null

function Check([string] $what, [bool] $ok) { if ($ok) { Write-Host "PASS  $what" } else { throw "FAIL  $what" } }
function Shot([string] $name) {
    $area = [Windows.Forms.SystemInformation]::VirtualScreen
    $image = [Drawing.Bitmap]::new($area.Width, $area.Height)
    $canvas = [Drawing.Graphics]::FromImage($image)
    $canvas.CopyFromScreen($area.Location, [Drawing.Point]::Empty, $area.Size)
    $image.Save("$Screenshots\$name.png"); $canvas.Dispose(); $image.Dispose()
}
# Waits until an element of the client can be used. A text and the button around it can have the same name, so the type matters.
function WaitFor([string] $name, [string] $type = '', [string] $window = '', [int] $seconds = 30) {
    $conditions = @([Windows.Automation.PropertyCondition]::new($ui::NameProperty, $name), [Windows.Automation.PropertyCondition]::new($ui::IsEnabledProperty, $true))
    if ($type) { $conditions += [Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty, [Windows.Automation.ControlType]::$type) }
    $wanted = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]] $conditions)
    $dialog = [Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new($ui::NameProperty, $window), [Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty, [Windows.Automation.ControlType]::Window))
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        try {
            $mine = @(Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue).Id
            foreach ($root in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
                if ($root.Current.ProcessId -notin $mine) { continue }
                if ($window) { $root = $root.FindFirst('Subtree', $dialog); if (-not $root) { continue } }
                $e = $root.FindFirst('Descendants', $wanted)
                if ($e) { return $e }
            }
        }
        catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 300
    }
    throw "FAIL  $type '$name' did not appear"
}
function Press([string] $name, [string] $window = '') { (WaitFor $name Button $window).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function EnterText([string] $box, [string] $text, [string] $window = '') { (WaitFor $box Edit $window).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function OpenTab([string] $name) { (WaitFor $name TabItem).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() }
function Choose([string] $box, [string] $item) {
    $combo = WaitFor $box ComboBox
    $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    # The open list shows each choice twice to automation, and only the one below the box itself can be selected.
    $wanted = [Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new($ui::NameProperty, $item), [Windows.Automation.PropertyCondition]::new($ui::IsSelectionItemPatternAvailableProperty, $true))
    $end = (Get-Date).AddSeconds(15)
    do { Start-Sleep -Milliseconds 300; $choice = $combo.FindFirst('Descendants', $wanted) } until ($choice -or (Get-Date) -gt $end)
    if (-not $choice) { throw "FAIL  '$item' is not offered in '$box'" }
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
}
function SignInOnScreen([string] $user, [string] $secret) {
    EnterText 'اسم المستخدم' $user
    EnterText 'كلمة المرور' $secret
    Press 'تسجيل الدخول'
}
function AnswerFileDialog([string] $path) {
    $end = (Get-Date).AddSeconds(30); $answered = $false
    do { Start-Sleep 2; $open = [NativeUi]::OpenFile((Get-Process InternalWorkflow.Client).Id, $path); $answered = $answered -or $open } while (($open -or -not $answered) -and (Get-Date) -lt $end)
    Check "file dialog accepts $(Split-Path $path -Leaf)" ($answered -and -not $open)
}

# The Windows file dialog is not a WPF window, so it is driven with plain window messages, which need no keyboard focus.
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class NativeUi {
    delegate bool Each(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, Each f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    static string Text(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
    static List<IntPtr> Windows(int pid) { var r = new List<IntPtr>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r; }
    static List<IntPtr> Children(IntPtr w) { var r = new List<IntPtr>(); EnumChildWindows(w, (h, l) => { r.Add(h); return true; }, IntPtr.Zero); return r; }
    public static bool OpenFile(int pid, string path) {
        foreach (var w in Windows(pid)) {
            if (Class(w) != "#32770") continue;
            IntPtr box = IntPtr.Zero, open = IntPtr.Zero;
            foreach (var c in Children(w)) {
                if (Class(c) == "Edit" && GetDlgCtrlID(c) == 1148) box = c; // the address bar has a similar box
                if (Class(c) == "Button" && GetDlgCtrlID(c) == 1) open = c;
            }
            if (box == IntPtr.Zero || open == IntPtr.Zero) continue;
            SendMessage(box, 0x000C, IntPtr.Zero, path);      // WM_SETTEXT
            PostMessage(w, 0x0111, (IntPtr)1, open);          // WM_COMMAND: the Open button
            return true;
        }
        return false;
    }
    public static string Describe(int pid) {
        var s = new StringBuilder();
        foreach (var w in Windows(pid)) { s.AppendLine(Class(w) + " '" + Text(w) + "'"); foreach (var c in Children(w)) s.AppendLine("    " + Class(c) + " " + GetDlgCtrlID(c) + " '" + Text(c) + "'"); }
        return s.ToString();
    }
}
'@

try {
    Start-Process $client '--admin'
    SignInOnScreen 'admin' $AdminPassword
    foreach ($page in 'الخادم', 'المستخدمون', 'الأدوار والصلاحيات', 'قوالب مسارات العمل', 'سجل التدقيق') { Press $page; Start-Sleep 1 }
    Press 'المستخدمون'
    $null = WaitFor 'مدير العمليات'
    Shot '0-admin'
    Press 'الأقسام والشعب'
    Press 'قسم جديد'
    EnterText 'الرمز (أحرف لاتينية، مثل OPS)' 'DSN'
    EnterText 'الاسم' 'الدراسات والتصاميم' 'قسم جديد'
    Press 'حفظ' 'قسم جديد'
    $null = WaitFor 'الدراسات والتصاميم'
    SignIn 'admin' $AdminPassword
    Check 'administration pages open and create a department' ((-not (Test-Path $errors)) -and @(Api GET 'org' | Where-Object code -eq 'DSN').Count -eq 1)
    Get-Process InternalWorkflow.Client | Stop-Process
    Start-Sleep 1

    Start-Process $client
    $null = WaitFor 'تسجيل الدخول' Button
    Shot '1-login'
    SignInOnScreen $User $Password
    $null = WaitFor 'المطلوب منك الآن'
    Start-Sleep 2
    Shot '2-dashboard'
    Check 'client signs in on Windows' $true
    foreach ($page in 'المهام', 'الدردشة', 'الإشعارات', 'المزيد', 'ملفاتي المفتوحة', 'التقارير', 'جهات الاتصال') { Press $page; Start-Sleep -Milliseconds 700 }
    Press 'المعاملات'
    foreach ($list in 'الواردة إلى قسمي', 'الصادرة من قسمي', 'معاملاتي', 'الكل') { (WaitFor $list ListItem).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 700 }
    $null = WaitFor $TransactionTitle
    Shot '3-transactions'
    Check 'pages open and show the transaction' (-not (Test-Path $errors))

    # A transaction from creation to acceptance. The colleague works over the network; the screen must follow by itself.
    Press 'معاملة جديدة'
    EnterText 'عنوان المعاملة' 'تدقيق المخطط' 'معاملة جديدة'
    Choose 'إلى أي قسم؟' 'نظم المعلومات'
    EnterText 'ما المطلوب منه؟' 'تدقيق مخطط شبكة الشوارع' 'معاملة جديدة'
    Shot '4-create'
    Press 'إنشاء المعاملة' 'معاملة جديدة'
    $null = WaitFor 'مرسلة'
    SignIn 'colleague' $Password
    $task = (Api GET 'tasks?scope=Department&openOnly=true&overdueOnly=false&page=1&size=20').items | Where-Object title -eq 'تدقيق المخطط'
    Check 'one form creates the transaction and sends it' ([bool]$task -and $task.instructions -eq 'تدقيق مخطط شبكة الشوارع')
    # A second task through the window for several tasks and steps.
    Press 'إرسال إلى الأقسام'
    EnterText 'المهمة' 'طباعة المخطط'
    Choose 'القسم' 'نظم المعلومات'
    Shot '4-send'
    Press 'إرسال'
    $end = (Get-Date).AddSeconds(20)
    do { Start-Sleep 1; $second = (Api GET 'tasks?scope=Department&openOnly=true&overdueOnly=false&page=1&size=20').items | Where-Object title -eq 'طباعة المخطط' } until ($second -or (Get-Date) -gt $end)
    Check 'further tasks are sent from the transaction page' ([bool]$second)
    $null = Api POST "tasks/$($task.id)/actions" @{ action = 'receive' }
    $null = WaitFor 'مستلمة'
    Check 'screen follows the work of the other department' $true

    $document = "$Screenshots\site.txt"
    Set-Content $document 'النسخة الأولى' -Encoding utf8
    OpenTab 'الملفات'
    Press 'رفع ملفات'
    AnswerFileDialog $document
    Press 'تحرير'
    $end = (Get-Date).AddSeconds(30)
    do { Start-Sleep 1; $copy = Get-ChildItem "$env:LOCALAPPDATA\InternalWorkflow\Client\edits" -Recurse -File -Filter 'site.txt' -ErrorAction SilentlyContinue | Select-Object -First 1 } until ($copy -or (Get-Date) -gt $end)
    Check 'document opens for editing' ([bool]$copy)
    Start-Sleep 3
    Shot '5-editing'
    Set-Content $copy.FullName 'النسخة الثانية بعد التعديل' -Encoding utf8
    Press 'حفظ وإنهاء'
    Press 'حفظ وإنهاء' 'site.txt'
    $end = (Get-Date).AddSeconds(30)
    do { Start-Sleep 1; $file = (Api GET "transactions/$($task.transactionId)/files").files | Where-Object name -eq 'site.txt' } until ($file.currentVersion -eq 2 -or (Get-Date) -gt $end)
    Check 'edited document is saved as version 2 and unlocked' ($file.currentVersion -eq 2 -and -not $file.lock)
    Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process

    OpenTab 'محادثة المعاملة'
    EnterText 'اكتب رسالة...' 'المخطط جاهز للتدقيق'
    Press 'إرسال'
    $null = WaitFor 'المخطط جاهز للتدقيق' Text
    $end = (Get-Date).AddSeconds(20)
    do { Start-Sleep 1; $talk = Api GET 'conversations' | Where-Object transactionId -eq $task.transactionId } until ($talk -or (Get-Date) -gt $end)
    $null = Api POST "conversations/$($talk.id)/messages" @{ id = [guid]::NewGuid(); text = 'وصل، سأبدأ الآن' }
    $null = WaitFor 'وصل، سأبدأ الآن' Text
    Shot '6-chat'
    Check 'chat works in both directions' (-not (Test-Path $errors))

    foreach ($action in 'start', 'submit') { $null = Api POST "tasks/$($task.id)/actions" @{ action = $action; note = 'تم التدقيق' } }
    OpenTab 'المهام'
    Press 'قبول العمل'
    $null = WaitFor 'مقبولة'
    Shot '7-accepted'
    Check 'result is accepted on the screen' (-not (Test-Path $errors))

    # The home page shows what waits for this person, and one button does the next step.
    foreach ($action in 'receive', 'start', 'submit') { $null = Api POST "tasks/$($second.id)/actions" @{ action = $action; note = 'تمت الطباعة' } }
    Press 'الرئيسية'
    $null = WaitFor 'طباعة المخطط' Text
    Shot '7-home'
    Press 'قبول العمل'
    $end = (Get-Date).AddSeconds(20)
    do { Start-Sleep 1; $left = (Api GET 'tasks?scope=Department&openOnly=true&overdueOnly=false&page=1&size=20').items | Where-Object id -eq $second.id } until (-not $left -or (Get-Date) -gt $end)
    Check 'home page finishes the next step with one button' (-not $left -and -not (Test-Path $errors))

    # A picture is chosen through the real Windows file dialog.
    $picture = "$Screenshots\input-picture.png"
    $image = [Drawing.Bitmap]::new(400, 300); $canvas = [Drawing.Graphics]::FromImage($image)
    $canvas.Clear([Drawing.Color]::Teal); $canvas.FillEllipse([Drawing.Brushes]::Gold, 130, 60, 140, 180); $canvas.Dispose(); $image.Save($picture); $image.Dispose()
    Press 'الإعدادات'
    Press 'تغيير الصورة'
    AnswerFileDialog $picture
    $null = WaitFor 'إزالة الصورة'
    Shot '8-picture'
    Check 'picture is cut, sent and shown' (-not (Test-Path $errors))

    & $PublishUpdate
    Press 'البحث عن تحديث'
    $null = WaitFor "يتوفر الإصدار $UpdatedVersion. سيُغلق البرنامج ويبدأ التثبيت. هل تريد التحديث الآن؟"
    Shot '9-update'
    $old = (Get-Process InternalWorkflow.Client).Id
    Press 'نعم'
    $end = (Get-Date).AddMinutes(3)
    do { Start-Sleep 2; $now = Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue } until (($now -and $now.Id -notcontains $old) -or (Get-Date) -gt $end)
    Check 'client reopened after the update' ([bool]$now)
    $null = WaitFor "v$UpdatedVersion"
    Shot '10-updated'
    Check "installed client is now $UpdatedVersion" ((Get-Item $client).VersionInfo.ProductVersion -eq $UpdatedVersion)
    Check 'client recorded no errors' (-not (Test-Path $errors))
}
catch {
    Shot 'failure'
    Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue | ForEach-Object { [NativeUi]::Describe($_.Id) } | Write-Host
    if (Test-Path $errors) { Get-Content $errors | Write-Host }
    throw
}
finally { Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue | Stop-Process }
