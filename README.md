# AutoTask

A lightweight Windows desktop automation app with a macro recorder/player, a configurable auto
clicker, and a built-in AutoHotkey and Python script runner. It compiles with the C# compiler that
ships with Windows, so no SDK is needed.

## What it looks like

AutoTask is a small dark window with a status pill at the top (**Ready**, **Recording**, **Playing**)
and four tabs:

| Tab | What is there |
| --- | --- |
| **Macro** | Record and replay mouse and keyboard input, with speed presets, loop controls and a standalone-macro export |
| **Clicker** | Interval in hours, minutes, seconds or milliseconds, random jitter, mouse button, click type, repeat limit and a screen-coordinate picker |
| **Scripts** | A built-in editor that runs AutoHotkey v1, AutoHotkey v2 and Python scripts |
| **Settings** | Global hotkeys for Record, Play, the auto clicker and Run script |

Global hotkeys work from any window, so you can start and stop a macro while the game or app you are
automating has focus.

## Features

- Macro recorder and player with adjustable playback speed and loops
- Auto clicker with sub-second intervals, jitter and repeat limits
- Script runner for AutoHotkey v1, v2 and Python, with version detection
- System-wide hotkeys
- Single self-contained installer and uninstaller
- No runtime to install: it uses the .NET Framework that comes with Windows

## Install

Windows only. Requires Windows 10 or 11 with .NET Framework 4.8 (already included).

```powershell
git clone https://github.com/VROOM-YAY/AutoTask.git
cd AutoTask
.\build.ps1
```

`build.ps1` produces `dist\AutoTask.exe` and the self-contained installer
`dist\AutoTask Setup.exe`. Install it with:

```powershell
.\dist\AutoTask Setup.exe
```

Or run the portable build directly, without installing:

```powershell
.\dist\AutoTask.exe
```

The installer is per-user and does not need administrator rights. It adds shortcuts and an entry in
Windows *Settings → Apps*, and puts `Uninstall AutoTask.exe` next to the app.

## Run from source

```powershell
.\build.ps1
.\dist\AutoTask.exe
```

`update.bat` does the same build in one double-click.

## Test

```powershell
.\tests\run-tests.ps1
```

## Project layout

| Path | What it holds |
| --- | --- |
| `src/MainForm.cs` | The window and the four tabs |
| `src/Recording.cs` | Macro recording and playback |
| `src/InputHook.cs` | Global low-level mouse and keyboard hooks |
| `src/Ahk.cs`, `src/Python.cs` | Script engine detection and launching |
| `src/UiKit.cs` | The dark control set |
| `installer/Setup.cs` | The installer and uninstaller |
| `tests/` | Engine tests |

## Notes

- AutoHotkey and Python are optional. AutoTask detects them when you run a script and tells you if
  one is missing.
- Macro files use the `.rec` extension.
- The app is not code-signed, so SmartScreen may warn the first time; choose **More info**, then
  **Run anyway**.

## Licence

AutoTask is not yet licensed. Choose a licence before distributing it.
