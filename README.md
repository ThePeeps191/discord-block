# discord-block

A small Windows app that keeps the Discord desktop app closed while you study. Pick a time, start it, and there is no pause or stop until the countdown ends.

## Install

Needs Windows 10 or 11. Nothing to download beyond this repo: it builds with the C# compiler already in Windows.

```
git clone https://github.com/ThePeeps191/discord-block.git
cd discord-block
.\install.cmd
```

This puts a **Discord Block** shortcut on your desktop. The app is installed to `%LOCALAPPDATA%\DiscordBlock`, so you can move or delete the cloned folder afterwards.

## Use

1. Double-click **Discord Block**.
2. Type a number and pick **minutes** or **hours** (decimals work, so `1.5` hours is fine), or press a preset.
3. Press **Start blocking** and confirm.

While it counts down:

- Discord (including PTB and Canary) is closed if it is open, and closed again every time you try to open it, with a "Not right now" message.
- The window can be minimized but not closed. It is not always-on-top.
- The taskbar icon shows the hours left to the nearest tenth (`1.5`, `1.4`, ...) for a quick glance. It never shows `0.0` while time remains.
- If the app is ended in Task Manager, a second process (`DiscordBlockGuard.exe`) brings it back.
- Restarting the PC does not end it: the countdown resumes at sign-in. Time asleep or powered off counts.
- Changing the PC's clock does not skip ahead.

When time is up the window comes to the front, plays a sound, sends a Windows notification, and can be closed again.

The longest session is 24 hours, so a typo cannot lock you out for weeks.

## What it does not stop

This is friction for a distracted moment, not a lock against a determined person.

- Discord in a web browser and on your phone still works.
- Ending both `DiscordBlock.exe` and `DiscordBlockGuard.exe` at the same instant from a terminal will get past it.

**If something goes wrong** and you need out: boot Windows into Safe Mode, delete `%LOCALAPPDATA%\DiscordBlock\session.txt`, and restart.

## Uninstall

After any running session has ended and the window is closed:

```
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

## Development

The whole app is [src/DiscordBlock.cs](src/DiscordBlock.cs). `tests/test.ps1` builds a test copy that blocks a stand-in process instead of Discord and runs a real 1-minute session end to end:

```
powershell -ExecutionPolicy Bypass -File .\tests\test.ps1
```
