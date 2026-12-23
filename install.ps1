# Builds Discord Block with the C# compiler that ships with Windows and puts a shortcut on the desktop.
$ErrorActionPreference = 'Stop'

$dest = Join-Path $env:LOCALAPPDATA 'DiscordBlock'
$exe = Join-Path $dest 'DiscordBlock.exe'
$guard = Join-Path $dest 'DiscordBlockGuard.exe'

if (Test-Path (Join-Path $dest 'session.txt')) {
    throw 'A focus session is running. Run the installer again after the timer ends.'
}
if (Get-Process DiscordBlock, DiscordBlockGuard -ErrorAction SilentlyContinue) {
    throw 'Discord Block is open. Close its window, then run the installer again.'
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '.NET Framework 4 compiler (csc.exe) not found.' }

New-Item -ItemType Directory -Force $dest | Out-Null
& $csc /nologo /target:winexe /optimize+ /warn:4 "/out:$exe" "/win32icon:$PSScriptRoot\assets\icon.ico" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "$PSScriptRoot\src\DiscordBlock.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item $exe $guard -Force

# Name shown on the "Time's up" notification.
$appId = 'HKCU:\Software\Classes\AppUserModelId\DiscordBlock.Window'
New-Item $appId -Force | Out-Null
Set-ItemProperty $appId -Name DisplayName -Value 'Discord Block'

$shortcutPath =Join-Path ([Environment]::GetFolderPath('Desktop')) 'Discord Block.lnk'
$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $dest
$shortcut.IconLocation = "$exe,0"
$shortcut.Description = 'Block the Discord app for a while'
$shortcut.Save()

Write-Host "Installed. Double-click 'Discord Block' on your desktop." -ForegroundColor Green
