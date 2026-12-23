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
function DialogPart([string] $id, [string] $type) {
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.PropertyCondition]::new($ui::AutomationIdProperty, $id), [Windows.Automation.PropertyCondition]::new($ui::ControlTypeProperty, [Windows.Automation.ControlType]::$type))
    $end = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $end) {
        $mine = @(Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue).Id
        foreach ($window in $ui::RootElement.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
            if ($window.Current.ProcessId -notin $mine) { continue }
            $e = $window.FindFirst('Descendants', $condition)
            if ($e) { return $e }
        }
        Start-Sleep -Milliseconds 300
    }
    throw "FAIL  the file dialog has no $type $id"
}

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
    # 1148 and 1 are the fixed numbers of the name box and the Open button in the Windows file dialog.
    (DialogPart '1148' Edit).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($picture)
    (DialogPart '1' Button).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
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
catch { Shot 'failure'; if (Test-Path $errors) { Get-Content $errors | Write-Host }; throw }
finally { Get-Process InternalWorkflow.Client -ErrorAction SilentlyContinue | Stop-Process }
