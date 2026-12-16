# Countdown to the weekly Claude limit reset (default: every Friday 12:00, PC local time).
# Sits over the free area of the Windows 11 taskbar (bottom). Drag horizontally to reposition; right-click to close.
param(
    [DayOfWeek]$ResetDay = 'Friday',   # weekday of your weekly reset (see "Resets ..." in Claude usage)
    [int]$ResetHour = 12,              # local hour of the reset, 0-23
    [int]$ResetMinute = 0,
    [ValidateSet('auto', 'en', 'uk')][string]$Lang = 'auto'
)
if ($Lang -eq 'auto') {
    $c = [Globalization.CultureInfo]::CurrentCulture.Name + ' ' + [Globalization.CultureInfo]::CurrentUICulture.Name
    $Lang = if ($c -match '(^| )uk') { 'uk' } else { 'en' }
}
$T = if ($Lang -eq 'uk') {
    @{ close = 'Закрити'; title = 'Ліміт Claude'; prompt = 'Витрачено за тиждень, % (з вікна Plan usage limits):'
       day = 'д'; pace = 'норма'; enter = '2x клік: ввести'; reset = 'Обнулення'; hint = 'Подвійний клік - оновити %.'; culture = 'uk-UA'
       hour = 'г'; ago = 'тому'; stale = 'Відсоток застарів, оновлено' }
} else {
    @{ close = 'Close'; title = 'Claude limit'; prompt = 'Used this week, % (from Plan usage limits):'
       day = 'd'; pace = 'pace'; enter = 'double-click: enter'; reset = 'Resets'; hint = 'Double-click to update %.'; culture = 'en-US'
       hour = 'h'; ago = 'ago'; stale = 'Percentage is out of date, updated' }
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace Win -Name Dpi -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[void][Win.Dpi]::SetProcessDPIAware()

function Get-NextReset {
    $now = Get-Date
    $ahead = ([int]$ResetDay - [int]$now.DayOfWeek + 7) % 7
    $t = $now.Date.AddDays($ahead).AddHours($ResetHour).AddMinutes($ResetMinute)
    if ($t -le $now) { $t = $t.AddDays(7) }
    return $t
}

$posFile = Join-Path $env:APPDATA 'claude-limit-timer.pos'
$scr = [System.Windows.Forms.Screen]::PrimaryScreen
$barH = $scr.Bounds.Bottom - $scr.WorkingArea.Bottom
if ($barH -lt 30) { $barH = 48 }
$x = 110
try { if (Test-Path $posFile) { $x = [int](Get-Content $posFile -Raw) } } catch {}

$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = 'None'
$form.ShowInTaskbar = $false
$form.TopMost = $true
$form.StartPosition = 'Manual'
$form.Size = New-Object System.Drawing.Size(215, $barH)
$form.Location = New-Object System.Drawing.Point($x, ($scr.Bounds.Bottom - $barH))
$form.BackColor = [System.Drawing.Color]::FromArgb(32, 32, 32)

$time = New-Object System.Windows.Forms.Label
$time.ForeColor = [System.Drawing.Color]::White
$time.Font = New-Object System.Drawing.Font('Consolas', 13, [System.Drawing.FontStyle]::Bold)
$time.Location = New-Object System.Drawing.Point(4, 3)
$time.AutoSize = $true

$sub = New-Object System.Windows.Forms.Label
$sub.ForeColor = [System.Drawing.Color]::FromArgb(150, 150, 160)
$sub.Font = New-Object System.Drawing.Font('Segoe UI', 7.5)
$sub.Location = New-Object System.Drawing.Point(6, 28)
$sub.AutoSize = $true
$form.Controls.AddRange(@($time, $sub))

$menu = New-Object System.Windows.Forms.ContextMenuStrip
$item = $menu.Items.Add($T.close)
$item.Add_Click({ $form.Close() })
$form.ContextMenuStrip = $menu
$time.ContextMenuStrip = $menu
$sub.ContextMenuStrip = $menu

# Horizontal drag
$script:dragDx = $null
$down = { param($s, $e) if ($e.Button -eq 'Left') { $script:dragDx = [System.Windows.Forms.Cursor]::Position.X - $form.Left } }
$move = {
    param($s, $e)
    if ($script:dragDx -ne $null -and $e.Button -eq 'Left') {
        $form.Left = [System.Windows.Forms.Cursor]::Position.X - $script:dragDx
    }
}
$up = {
    if ($script:dragDx -ne $null) {
        $script:dragDx = $null
        try { Set-Content -Path $posFile -Value $form.Left } catch {}
    }
}
foreach ($c in @($form, $time, $sub)) { $c.Add_MouseDown($down); $c.Add_MouseMove($move); $c.Add_MouseUp($up) }

$culture = [System.Globalization.CultureInfo]::GetCultureInfo($T.culture)
$usageFile = Join-Path $env:APPDATA 'claude-limit-timer.usage'
$tip = New-Object System.Windows.Forms.ToolTip
$colOk = [System.Drawing.Color]::FromArgb(110, 210, 130)
$colBad = [System.Drawing.Color]::FromArgb(255, 120, 110)
$colDim = [System.Drawing.Color]::FromArgb(150, 150, 160)

# Double-click: enter current weekly usage % (from the Claude usage popup)
$ask = {
    Add-Type -AssemblyName Microsoft.VisualBasic
    $v = [Microsoft.VisualBasic.Interaction]::InputBox($T.prompt, $T.title, '')
    $v = $v.Trim().Replace(',', '.').TrimEnd('%')
    $n = 0.0
    if ([double]::TryParse($v, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$n) -and $n -ge 0 -and $n -le 100) {
        Set-Content -Path $usageFile -Value $n.ToString([System.Globalization.CultureInfo]::InvariantCulture)
    }
}
foreach ($c in @($form, $time, $sub)) { $c.Add_DoubleClick($ask) }

$update = {
    $target = Get-NextReset
    $now = Get-Date
    $left = $target - $now
    $time.Text = ('{0}{4} {1:00}:{2:00}:{3:00}' -f $left.Days, $left.Hours, $left.Minutes, $left.Seconds, $T.day)
    # Even pace: 100% spread over the 7 days ending at the reset
    $elapsed = 1 - ($left.TotalSeconds / (7 * 86400))
    $even = [math]::Round(100 * $elapsed, 1)
    $used = $null
    $saved = $null
    $staleTip = ''
    if (Test-Path $usageFile) {
        # Useless if saved before the previous reset
        $saved = (Get-Item $usageFile).LastWriteTime
        if ($saved -ge $target.AddDays(-7)) {
            try { $used = [double]::Parse((Get-Content $usageFile -Raw).Trim(), [System.Globalization.CultureInfo]::InvariantCulture) } catch {}
        }
    }
    if ($used -eq $null) {
        $sub.Text = ('{1} {0}% · {2}' -f $even, $T.pace, $T.enter)
        $sub.ForeColor = $colDim
    } elseif (($now - $saved).TotalHours -ge 2) {
        # Not updated for a while: show the age instead of a difference that may be wrong
        $age = $now - $saved
        $ageText = if ($age.TotalDays -ge 1) { '{0}{1}' -f [math]::Floor($age.TotalDays), $T.day } else { '{0}{1}' -f [math]::Floor($age.TotalHours), $T.hour }
        $sub.Text = ('{0}% ({1} {2}) · {3} {4}%' -f $used, $ageText, $T.ago, $T.pace, $even)
        $sub.ForeColor = $colDim
        $staleTip = $T.stale + ' ' + $saved.ToString('dd.MM HH:mm', $culture) + '. '
    } else {
        $d = [math]::Round($used - $even, 1)
        $sign = if ($d -gt 0) { '+' } else { '' }
        $sub.Text = ('{0}% · {4} {1}% · {2}{3}' -f $used, $even, $sign, $d, $T.pace)
        $sub.ForeColor = if ($d -gt 0) { $colBad } else { $colOk }
    }
    $tip.SetToolTip($sub, $staleTip + $T.reset + ': ' + $target.ToString('ddd dd.MM HH:mm', $culture) + '. ' + $T.hint)
    $form.TopMost = $true   # re-assert above the taskbar
    # Windows may push the form up into the working area (display change, explorer restart): snap back onto the taskbar
    if ($script:dragDx -eq $null) {
        $s = [System.Windows.Forms.Screen]::PrimaryScreen
        $h = $s.Bounds.Bottom - $s.WorkingArea.Bottom
        if ($h -lt 30) { $h = 48 }
        $y = $s.Bounds.Bottom - $h
        if ($form.Top -ne $y -or $form.Height -ne $h) { $form.Height = $h; $form.Top = $y }
    }
}
& $update
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick($update)
$timer.Start()

[void]$form.ShowDialog()
