# AutoTask

A lightweight Windows desktop automation app with a macro recorder/player, configurable auto clicker, and built-in AutoHotkey/Python script runner—compiled directly with the C# compiler included with Windows (no external SDK required).

## Features

- **Macro Recorder & Player** — Record and replay mouse/keyboard input with adjustable playback speed presets and loop controls.
- **Auto Clicker** — Configurable click intervals (hours, minutes, seconds, milliseconds), random jitter, mouse button and click type selection, repeat limits, and screen coordinate picking.
- **Scripts** — Built-in script editor and runner with AutoHotkey and Python support.
- **Global Hotkeys** — System-wide hotkeys for Record, Play, Auto clicker, and Run script.

## Building

Run `build.ps1` in PowerShell to compile `dist\AutoTask.exe` and the self-contained installer `dist\AutoTask Setup.exe` using Windows' built-in `.NET Framework` `csc.exe`:

```powershell
.\build.ps1
```

## Testing

Run the test script in `tests\`:

```powershell
.\tests\run-tests.ps1
```
