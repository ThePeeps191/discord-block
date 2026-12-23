# Removes Discord Block. Refuses while a focus session is running.
$ErrorActionPreference = 'Stop'

$dest = Join-Path $env:LOCALAPPDATA 'DiscordBlock'
if (Test-Path (Join-Path $dest 'session.txt')) {
    throw 'A focus session is running. Uninstall after the timer ends.'
}
if (Get-Process DiscordBlock, DiscordBlockGuard -ErrorAction SilentlyContinue) {
    throw 'Discord Block is open. Close its window, then run this again.'
}

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name DiscordBlock -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Classes\AppUserModelId\DiscordBlock.Window' -ErrorAction SilentlyContinue
$shortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Discord Block.lnk'
if (Test-Path $shortcut) { Remove-Item $shortcut }
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }

Write-Host 'Discord Block removed.' -ForegroundColor Green
