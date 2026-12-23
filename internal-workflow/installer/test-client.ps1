<#
  Drives the installed client on a real desktop through UI Automation, as a person would: signs in, opens every page,
  sees a change made by someone else, then accepts a signed update. Called by test-installation.ps1.
#>
param([Parameter(Mandatory)] [string] $User, [Parameter(Mandatory)] [string] $Password, [Parameter(Mandatory)] [string] $Screenshots,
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
function Find([string] $name, [bool] $enabled = $true) {
    $mine = @(Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue).Id
    $byName = [Windows.Automation.PropertyCondition]::new($ui::NameProperty, $name)
    foreach ($window in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($window.Current.ProcessId -notin $mine) { continue }
        foreach ($e in $window.FindAll('Descendants', $byName)) { if (-not $enabled -or $e.Current.IsEnabled) { return $e } }
    }
}
function WaitFor([string] $name, [int] $seconds = 30) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        try { $e = Find $name; if ($e) { return $e } } catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 300
    }
    throw "FAIL  '$name' did not appear"
}
function Press([string] $name) {
    # A text and the button around it can have the same name: press the one that can be pressed.
    $end = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $end) {
        $mine = @(Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue).Id
        $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new($ui::NameProperty, $name), [Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty, [Windows.Automation.ControlType]::Button), [Windows.Automation.PropertyCondition]::new($ui::IsEnabledProperty, $true))
        foreach ($window in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
            if ($window.Current.ProcessId -notin $mine) { continue }
            $b = $window.FindFirst('Descendants', $condition)
            if ($b) { $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); return }
        }
        Start-Sleep -Milliseconds 300
    }
    throw "FAIL  button '$name' did not appear"
}
function EnterText([string] $box, [string] $text) {
    $end = (Get-Date).AddSeconds(30)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new($ui::NameProperty, $box), [Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))
    while ((Get-Date) -lt $end) {
        $mine = @(Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue).Id
        foreach ($window in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
            if ($window.Current.ProcessId -notin $mine) { continue }
            $e = $window.FindFirst('Descendants', $condition)
            if ($e) { $e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text); return }
        }
        Start-Sleep -Milliseconds 300
    }
    throw "FAIL  box '$box' did not appear"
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
    Start-Process $client
    EnterText 'اسم المستخدم' $User
    EnterText 'كلمة المرور' $Password
    Shot '1-login'
    Press 'تسجيل الدخول'
    $null = WaitFor 'لوحة التحكم'
    Start-Sleep 2
    Shot '2-dashboard'
    Check 'client signs in on Windows' $true
    foreach ($page in 'معاملاتي', 'الوارد', 'الصادر', 'المهام', 'مساحة العمل', 'الدردشة', 'الإشعارات', 'البحث', 'التقارير', 'جهات الاتصال الداخلية') { Press $page; Start-Sleep -Milliseconds 700 }
    Press 'معاملاتي'
    $null = WaitFor $TransactionTitle
    Shot '3-transactions'
    Check 'pages open and show the transaction' (-not (Test-Path $errors))

    # A picture is chosen through the real Windows file dialog.
    $picture = "$Screenshots\input-picture.png"
    $image = [Drawing.Bitmap]::new(400, 300); $canvas = [Drawing.Graphics]::FromImage($image)
    $canvas.Clear([Drawing.Color]::Teal); $canvas.FillEllipse([Drawing.Brushes]::Gold, 130, 60, 140, 180); $canvas.Dispose(); $image.Save($picture); $image.Dispose()
    Press 'الإعدادات'
    Press 'تغيير الصورة'
    $end = (Get-Date).AddSeconds(30)
    $answered = $false
    do { Start-Sleep 2; $open = [NativeUi]::OpenFile((Get-Process InternalWorkflow.Client).Id, $picture); $answered = $answered -or $open } while (($open -or -not $answered) -and (Get-Date) -lt $end)
    Check 'file dialog opens and accepts a file' ($answered -and -not $open)
    $null = WaitFor 'إزالة الصورة'
    Shot '4-picture'
    Check 'picture is cut, sent and shown' (-not (Test-Path $errors))

    & $PublishUpdate
    Press 'البحث عن تحديث'
    $null = WaitFor "يتوفر الإصدار $UpdatedVersion. سيُغلق البرنامج ويبدأ التثبيت. هل تريد التحديث الآن؟"
    Shot '5-update'
    $old = (Get-Process InternalWorkflow.Client).Id
    Press 'نعم'
    $end = (Get-Date).AddMinutes(3)
    do { Start-Sleep 2; $now = Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue } until (($now -and $now.Id -notcontains $old) -or (Get-Date) -gt $end)
    Check 'client reopened after the update' ([bool]$now)
    $null = WaitFor "v$UpdatedVersion"
    Shot '6-updated'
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
