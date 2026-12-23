# End-to-end test. Builds a TEST copy that blocks a stand-in process instead of Discord,
# then clicks through a real 1-minute session. Takes about 90 seconds.
param([string]$Screenshots)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win {
    public struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
'@
[Win]::SetProcessDPIAware() | Out-Null

$root = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $env:TEMP "discordblock-test-$PID"
New-Item -ItemType Directory -Force $dir | Out-Null
if ($Screenshots) { New-Item -ItemType Directory -Force $Screenshots | Out-Null }
$exe = "$dir\DiscordBlock.exe"; $guardExe = "$dir\DiscordBlockGuard.exe"; $dummy = "$dir\DiscordBlockDummy.exe"
$sessionFile = "$dir\session.txt"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /define:TEST "/out:$exe" "/win32icon:$root\assets\icon.ico" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "$root\src\DiscordBlock.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Copy-Item $exe $guardExe
Set-Content "$dir\dummy.cs" 'class P { static void Main() { System.Threading.Thread.Sleep(120000); } }'
& $csc /nologo /target:winexe "/out:$dummy" "$dir\dummy.cs"
if ($LASTEXITCODE -ne 0) { throw 'Dummy build failed' }

$script:failed = 0
function Check([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name"; $script:failed++ }
}
function Wait-Until([scriptblock]$condition, [int]$seconds = 8) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 200 }
    return $false
}
function Get-Ours([string]$path) {
    @(Get-Process ([IO.Path]::GetFileNameWithoutExtension($path)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $path })
}
function Find-Window([string]$title, [int]$processId) {
    $pidIs = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $processId
    $all = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $pidIs)
    foreach ($w in $all) {
        if ($w.Current.Name -like $title) { return $w }
        foreach ($child in $w.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
            if ($child.Current.Name -like $title) { return $child }
        }
    }
}
function Find-Control($window, [string]$id) {
    $condition = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), $id
    $window.FindFirst('Descendants', $condition)
}
function Click($element) { $element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Save-Window($window, [string]$name) {
    if (-not $Screenshots) { return }
    $h = [IntPtr]$window.Current.NativeWindowHandle
    $r = New-Object Win+Rect; [Win]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = New-Object Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
    $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
    [Win]::PrintWindow($h, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose(); $bmp.Save("$Screenshots\$name.png"); $bmp.Dispose()
}
function Save-Taskbar([string]$name) {
    if (-not $Screenshots) { return }
    $screen = [Windows.Forms.Screen]::PrimaryScreen
    $top = $screen.WorkingArea.Bottom; $height = $screen.Bounds.Bottom - $top
    if ($height -le 0) { return }
    $bmp = New-Object Drawing.Bitmap $screen.Bounds.Width, $height
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen(0, $top, 0, 0, $bmp.Size)
    $g.Dispose(); $bmp.Save("$Screenshots\$name.png"); $bmp.Dispose()
}

try {
    $main = Start-Process $exe -PassThru
    Check 'setup window opens' (Wait-Until { Find-Window 'Discord Block' $main.Id })
    $window = Find-Window 'Discord Block' $main.Id
    Start-Sleep -Milliseconds 500
    Save-Window $window '1-setup'

    (Find-Control $window 'amount').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('1')
    Click (Find-Control $window 'start')
    Check 'asks for confirmation' (Wait-Until { Find-Window 'Lock it in?' $main.Id })
    $confirm = Find-Window 'Lock it in?' $main.Id
    Save-Window $confirm '2-confirm'
    Click (Find-Control $confirm '6')   # Yes
    $started = Get-Date

    Check 'session saved' (Wait-Until { Test-Path $sessionFile })
    Check 'set to restart at sign-in' ([bool](Get-ItemProperty $runKey).DiscordBlockTest)
    Check 'guard process running' (Wait-Until { (Get-Ours $guardExe).Count -eq 1 })

    Start-Sleep -Seconds 5
    $target = Start-Process $dummy -PassThru
    Check 'blocked app is closed' ($target.WaitForExit(3000))
    Check 'shows a blocked message' (Wait-Until { Find-Window 'Discord is blocked' $main.Id })
    $popup = Find-Window 'Discord is blocked' $main.Id
    if ($popup) { Start-Sleep -Milliseconds 400; Save-Window $popup '3-blocked' }
    Check 'counts the attempt' ((Find-Control $window 'attempts').Current.Name -like '*1 attempt*')
    Save-Window $window '4-countdown'
    Save-Taskbar '5-taskbar'

    $main.Refresh()
    [Win]::PostMessage($main.MainWindowHandle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null            # WM_CLOSE
    [Win]::PostMessage($main.MainWindowHandle, 0x112, [IntPtr]0xF060, [IntPtr]::Zero) | Out-Null           # X / Alt+F4
    Start-Sleep -Seconds 1
    $main.Refresh()
    Check 'window cannot be closed' (-not $main.HasExited)

    Start-Process $exe
    Start-Sleep -Seconds 2
    Check 'opening it again keeps one window' ((Get-Ours $exe).Count -eq 1)

    Stop-Process -Id $main.Id -Force
    Check 'comes back after being killed' (Wait-Until { (Get-Ours $exe).Count -eq 1 -and (Get-Ours $exe)[0].Id -ne $main.Id })
    $main = (Get-Ours $exe)[0]
    Check 'resumed countdown window' (Wait-Until { Find-Window '*left - Discord Block' $main.Id })
    $window = Find-Window '*left - Discord Block' $main.Id
    $left = [TimeSpan]::ParseExact((Find-Control $window 'clock').Current.Name, 'mm\:ss', $null).TotalSeconds
    $expected = 60 - ((Get-Date) - $started).TotalSeconds
    Check "countdown kept its place (shows ${left}s, expected about $([int]$expected)s)" ([Math]::Abs($left - $expected) -le 4)

    $oldGuard = (Get-Ours $guardExe)[0].Id
    Stop-Process -Id $oldGuard -Force
    Check 'guard comes back after being killed' (Wait-Until { (Get-Ours $guardExe).Count -eq 1 -and (Get-Ours $guardExe)[0].Id -ne $oldGuard })

    Check 'session ends on time' (Wait-Until { -not (Test-Path $sessionFile) } 75)
    $elapsed = ((Get-Date) - $started).TotalSeconds
    Check "lasted about 60s (was $([int]$elapsed)s)" ($elapsed -ge 58 -and $elapsed -le 66)
    Start-Sleep -Seconds 1
    Check 'sign-in entry removed' (-not (Get-ItemProperty $runKey).DiscordBlockTest)
    Check 'guard exits' (Wait-Until { (Get-Ours $guardExe).Count -eq 0 })
    Check 'says time is up' ((Find-Control $window 'summary').Current.Name -like 'Discord is unblocked*')
    Save-Window $window '6-done'
    Save-Taskbar '7-taskbar-done'

    $target = Start-Process $dummy -PassThru
    Check 'app can be opened again' (-not $target.WaitForExit(2000))
    Stop-Process -Id $target.Id -Force

    Click (Find-Control $window 'close')
    Check 'window closes when done' (Wait-Until { (Get-Ours $exe).Count -eq 0 })

    # After a PC restart the saved boot number no longer matches, so wall-clock time is used.
    # Simulate that: a 60s session saved 20s ago during some other boot.
    $past = [DateTime]::UtcNow.AddSeconds(-20).Ticks
    Set-Content $sessionFile "60000 60000 0 $past 999999" -NoNewline
    $main = Start-Process $exe -ArgumentList '--resume' -PassThru
    Check 'resumes after a restart' (Wait-Until { Find-Window '*left - Discord Block' $main.Id })
    $window = Find-Window '*left - Discord Block' $main.Id
    $left = [TimeSpan]::ParseExact((Find-Control $window 'clock').Current.Name, 'mm\:ss', $null).TotalSeconds
    Check "time spent off counts (shows ${left}s, expected about 39s)" ($left -ge 34 -and $left -le 41)
}
finally {
    # Guard first, so it cannot bring the window back. Only processes started from the test folder.
    Remove-Item $sessionFile -ErrorAction SilentlyContinue
    foreach ($path in $guardExe, $exe, $dummy) { Get-Ours $path | Stop-Process -Force -ErrorAction SilentlyContinue }
    Remove-ItemProperty $runKey -Name DiscordBlockTest -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failed) { Write-Host "$($script:failed) check(s) failed"; exit 1 }
Write-Host 'All checks passed'
