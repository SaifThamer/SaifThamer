<#
.SYNOPSIS
  نافذة تثبيت الخادم. يشغلها DMS-Setup.exe، وتنفذ Install-Server.ps1 نفسه ثم تعرض بيانات الدخول الأولى.
.PARAMETER Auto
  للاختبار الآلي: يضغط «تثبيت» ويغلق النافذة عند الانتهاء، ويحفظ صوراً لها في PreviewDir.
#>
param([switch]$Auto, [string]$DataDir = "$env:ProgramData\DMS", [string]$BackupDir = '', [string]$Networks = '', [int]$Port = 443, [string]$PreviewDir = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$installDir = "$env:ProgramFiles\DMS"; $config = "$installDir\app\appsettings.Local.json"
$upgrade = Test-Path $config
$ink = [Drawing.Color]::FromArgb(16, 51, 64)

$form = New-Object Windows.Forms.Form -Property @{
  Text = 'تثبيت منظومة المراسلات والإحالات'; ClientSize = New-Object Drawing.Size 640, 520; StartPosition = 'CenterScreen'; FormBorderStyle = 'FixedDialog'; MaximizeBox = $false
  RightToLeft = 'Yes'; RightToLeftLayout = $true; Font = New-Object Drawing.Font 'Segoe UI', 10.5; BackColor = [Drawing.Color]::White
}
$page = New-Object Windows.Forms.TableLayoutPanel -Property @{ Dock = 'Fill'; ColumnCount = 2; Padding = New-Object Windows.Forms.Padding 26, 20, 26, 16; AutoScroll = $true }
[void]$page.ColumnStyles.Add((New-Object Windows.Forms.ColumnStyle 'Percent', 100)); [void]$page.ColumnStyles.Add((New-Object Windows.Forms.ColumnStyle 'AutoSize'))
$form.Controls.Add($page)

function Reset { $page.Controls.Clear(); $page.RowStyles.Clear(); $page.RowCount = 0; $script:row = 0 }
function Add($c, [int]$span = 2, [int]$col = 0) {
  $page.Controls.Add($c, $col, $script:row)
  if ($span -eq 2) { $page.SetColumnSpan($c, 2) }
  if ($span -eq 2 -or $col -eq 1) { $script:row++ }
}
function Label($text, [switch]$title, $color = $null) {
  $l = New-Object Windows.Forms.Label -Property @{ Text = $text; AutoSize = $true; MaximumSize = New-Object Drawing.Size 580, 0; Margin = New-Object Windows.Forms.Padding 0, 4, 0, 4 }
  if ($title) { $l.Font = New-Object Drawing.Font 'Segoe UI Semibold', 16; $l.ForeColor = $ink; $l.Margin = New-Object Windows.Forms.Padding 0, 0, 0, 10 }
  if ($color) { $l.ForeColor = $color }
  Add $l; $l
}
function Button($text, $onClick, [switch]$primary) {
  $b = New-Object Windows.Forms.Button -Property @{ Text = $text; AutoSize = $true; Padding = New-Object Windows.Forms.Padding 10, 3, 10, 3; Margin = New-Object Windows.Forms.Padding 0, 2, 6, 2; FlatStyle = 'System' }
  if ($primary) { $b.FlatStyle = 'Flat'; $b.BackColor = $ink; $b.ForeColor = [Drawing.Color]::White; $b.Margin = New-Object Windows.Forms.Padding 0, 16, 0, 0 }
  $b.Add_Click($onClick); $b
}
function TextRow($text, $value, [switch]$readOnly, $button) {
  [void](Label $text)
  $t = New-Object Windows.Forms.TextBox -Property @{ Text = $value; Dock = 'Fill'; RightToLeft = 'No'; ReadOnly = [bool]$readOnly; Margin = New-Object Windows.Forms.Padding 0, 4, 0, 6 }
  if ($readOnly) { $t.Font = New-Object Drawing.Font 'Consolas', 11 }
  if ($button) { Add $t 1 0; Add $button 1 1; $button.Tag = $t } else { Add $t }
  $t
}
function Browse { Button 'استعراض...' { $d = New-Object Windows.Forms.FolderBrowserDialog; if ($d.ShowDialog() -eq 'OK') { $this.Tag.Text = $d.SelectedPath } } }
function Copy-Button { Button 'نسخ' { [Windows.Forms.Clipboard]::SetText($this.Tag.Text) } }
function Snapshot($name) {
  if (-not $PreviewDir) { return }
  $form.Refresh(); $b = New-Object Drawing.Bitmap $page.Width, $page.Height
  $page.DrawToBitmap($b, (New-Object Drawing.Rectangle 0, 0, $page.Width, $page.Height)); $b.Save("$PreviewDir\$name.png"); $b.Dispose()
}
function Quote($s) { "'" + $s.Replace("'", "''") + "'" }

$script:running = $false; $script:confirmed = $true; $script:code = 1

function Show-Start {
  Reset
  [void](Label $(if ($upgrade) { 'تحديث الخادم' } else { 'تثبيت الخادم' }) -title)
  if ($upgrade) { [void](Label 'المنظومة مثبتة على هذا الجهاز. يأخذ المثبت نسخة أمان من قاعدة البيانات ثم يحدّث البرنامج. تبقى كل البيانات والإعدادات.') }
  else {
    [void](Label 'يُثبت هذا البرنامج على جهاز واحد فقط، وهو الخادم. أجهزة الأقسام تتصل به من المتصفح.')
    $script:tData = TextRow 'مجلد البيانات (الكتب والمرفقات وقاعدة البيانات)' $DataDir -button (Browse)
    $script:tBackup = TextRow 'مجلد النسخة الاحتياطية المنفصلة، على قرص آخر (يمكن تركه الآن)' $BackupDir -button (Browse)
    $script:tNet = TextRow 'شبكة المديرية، مثل 192.168.10.0/24 (فارغ = كل الشبكات الداخلية)' $Networks
  }
  $script:err = Label '' -color ([Drawing.Color]::Firebrick)
  $script:go = Button $(if ($upgrade) { 'تحديث' } else { 'تثبيت' }) { Start-Install } -primary
  Add $script:go; $form.AcceptButton = $script:go
}

function Start-Install {
  $a = @()
  if (-not $upgrade) {
    $data = $script:tData.Text.Trim(); $backup = $script:tBackup.Text.Trim(); $nets = @($script:tNet.Text -split '[,،;\s]+' | Where-Object { $_ })
    foreach ($p in @($data, $backup) | Where-Object { $_ }) {
      # مثبت PostgreSQL لا يقبل المسارات العربية
      if ($p -notmatch '^[A-Za-z]:\\[\x20-\x7E]+$') { $script:err.Text = "اكتبوا مساراً كاملاً بحروف إنجليزية، مثل D:\DmsData"; return }
      if (-not (Test-Path ($p.Substring(0, 3)))) { $script:err.Text = "القرص $($p.Substring(0, 2)) غير موجود"; return }
    }
    if (-not $data) { $script:err.Text = 'حددوا مجلد البيانات'; return }
    foreach ($n in $nets) { if ($n -notmatch '^\d{1,3}(\.\d{1,3}){3}/\d{1,2}$') { $script:err.Text = "صيغة الشبكة غير صحيحة: $n"; return } }
    $a += '-DataDir', (Quote $data), '-Port', $Port
    if ($backup) { $a += '-SecondaryBackupDir', (Quote $backup) }
    if ($nets) { $a += '-Networks', (($nets | ForEach-Object { Quote $_ }) -join ',') }
  }
  Reset
  [void](Label $(if ($upgrade) { 'جارٍ التحديث' } else { 'جارٍ التثبيت' }) -title)
  $script:step = Label 'بدء العمل'
  Add (New-Object Windows.Forms.ProgressBar -Property @{ Style = 'Marquee'; Dock = 'Fill'; Height = 18; Margin = New-Object Windows.Forms.Padding 0, 10, 0, 10 })
  [void](Label 'يستغرق ذلك بضع دقائق. لا تطفئوا الجهاز.' -color ([Drawing.Color]::DimGray))
  $cmd = "try { & $(Quote "$PSScriptRoot\Install-Server.ps1") $($a -join ' ') } catch { Write-Host ('!! ' + `$_.Exception.Message); exit 1 }"
  $i = New-Object Diagnostics.ProcessStartInfo "$PSHOME\powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command `"$cmd`""
  $i.UseShellExecute = $false; $i.CreateNoWindow = $true; $i.RedirectStandardOutput = $true; $i.RedirectStandardError = $true; $i.StandardOutputEncoding = [Text.Encoding]::UTF8
  $script:p = [Diagnostics.Process]::Start($i); $script:running = $true; $script:log = New-Object Collections.Generic.List[string]
  $script:errors = $script:p.StandardError.ReadToEndAsync(); $script:next = $script:p.StandardOutput.ReadLineAsync()
  $timer.Start()
}

$timer = New-Object Windows.Forms.Timer -Property @{ Interval = 200 }
$timer.Add_Tick({
  while ($script:next -and $script:next.IsCompleted) {
    $line = $script:next.Result
    if ($null -eq $line) { $script:next = $null; break }
    $script:log.Add($line)
    if ($line -match '== (.+)$') { $script:step.Text = $Matches[1] }
    $script:next = $script:p.StandardOutput.ReadLineAsync()
  }
  if ($script:next -or -not $script:p.HasExited) { return }
  $timer.Stop(); $script:running = $false; $script:code = $script:p.ExitCode
  if ($script:code -eq 0) { Show-Done } else { Show-Failed }
  if ($Auto) { Snapshot 'end'; $script:confirmed = $true; $form.Close() }
})

function Show-Failed {
  Reset
  [void](Label 'لم يكتمل التثبيت' -title)
  $m = @($script:log | Where-Object { $_ -match '^!! ' } | ForEach-Object { $_.Substring(3) }) -join "`r`n"
  if (-not $m) { $m = $script:errors.Result }
  [void](Label $m -color ([Drawing.Color]::Firebrick))
  [void](Label 'لم تُحذف أي بيانات. عالجوا السبب ثم شغّلوا الملف مجدداً.')
  Add (Button 'نسخ تفاصيل الخطأ' { [Windows.Forms.Clipboard]::SetText((@($script:log) + $script:errors.Result) -join "`r`n") })
  if ($Auto) { @($script:log) + $script:errors.Result | Set-Content "$PreviewDir\error.txt" -Encoding UTF8 }
}

function Show-Done {
  $c = Get-Content $config -Raw -Encoding UTF8 | ConvertFrom-Json
  $script:url = "https://$($c.Install.HostName)$(if ($c.Kestrel.Endpoints.Https.Url -match ':(\d+)$' -and $Matches[1] -ne '443') { ":$($Matches[1])" })"
  Reset
  [void](Label $(if ($upgrade) { 'اكتمل التحديث' } else { 'اكتمل التثبيت' }) -title)
  [void](TextRow 'عنوان المنظومة' $script:url -readOnly -button (Copy-Button))
  if (-not $upgrade) {
    $script:confirmed = $false
    $pw = ((Get-Content (Join-Path $c.Dms.DataDir 'initial-admin.txt') -Encoding UTF8) -match '^كلمة المرور: ')[0].Substring(13)
    [void](TextRow 'كلمة المرور المؤقتة لحساب «مدير النظام»' $pw -readOnly -button (Copy-Button))
    [void](TextRow 'عبارة مرور النسخ الاحتياطية' $c.Dms.BackupPassphrase -readOnly -button (Copy-Button))
    [void](Label 'اكتبوا عبارة النسخ على ورقة واحفظوها خارج هذا الجهاز. بدونها لا تُستعاد أي نسخة احتياطية.' -color ([Drawing.Color]::Firebrick))
    $k = New-Object Windows.Forms.CheckBox -Property @{ Text = 'كتبتُ عبارة مرور النسخ وحفظتها'; AutoSize = $true }
    $k.Add_CheckedChanged({ $script:confirmed = $this.Checked; $script:close.Enabled = $this.Checked }); Add $k
  }
  [void](Label "لإعداد أجهزة الأقسام انسخوا المجلد $installDir\client-setup إلى وحدة USB." -color ([Drawing.Color]::DimGray))
  $bar = New-Object Windows.Forms.FlowLayoutPanel -Property @{ AutoSize = $true; Margin = New-Object Windows.Forms.Padding 0, 4, 0, 0 }
  $bar.Controls.Add((Button 'فتح المنظومة' { Start-Process explorer.exe $script:url }))
  $script:close = Button 'إغلاق' { $form.Close() }; $script:close.Enabled = $script:confirmed; $bar.Controls.Add($script:close)
  Add $bar
}

$form.Add_FormClosing({
  if ($script:running) { $_.Cancel = $true; [void][Windows.Forms.MessageBox]::Show('التثبيت جارٍ. انتظروا حتى يكتمل.', $form.Text) }
  elseif (-not $script:confirmed) { $_.Cancel = $true; [void][Windows.Forms.MessageBox]::Show('احفظوا عبارة مرور النسخ أولاً ثم أكدوا ذلك في المربع.', $form.Text) }
})
$form.Add_Shown({ $form.Activate(); if ($Auto) { Snapshot 'start'; $script:go.PerformClick() } })
try { Show-Start; [void]$form.ShowDialog() }
catch { [void]$(if ($Auto) { "$_ $($_.ScriptStackTrace)" | Set-Content "$PreviewDir\error.txt" -Encoding UTF8 } else { [Windows.Forms.MessageBox]::Show("$_") }); exit 1 }
exit $script:code
