# Builds dist\AutoTask.exe and dist\AutoTask Setup.exe with the C# compiler that ships with Windows. No SDK needed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path 'assets\AutoTask.ico')) { & powershell -NoProfile -ExecutionPolicy Bypass -File 'assets\make-assets.ps1' }
New-Item -ItemType Directory -Force 'dist' | Out-Null
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:Microsoft.CSharp.dll'

# The app
$sources = Get-ChildItem 'src\*.cs' | ForEach-Object { $_.FullName }
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /out:dist\AutoTask.exe `
    /win32icon:assets\AutoTask.ico /win32manifest:assets\app.manifest `
    /resource:assets\logo.png,AutoTask.logo.png /resource:assets\autotask.py,AutoTask.autotask.py `
    $refs $sources
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

# The installer, which carries the app inside it and doubles as the uninstaller.
$setupSources = 'src\UiKit.cs', 'src\Native.cs', 'src\InputHook.cs', 'src\Recording.cs', 'src\Engines.cs', 'src\AppInfo.cs', 'installer\Setup.cs' | ForEach-Object { (Resolve-Path $_).Path }
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /nowarn:0649 '/out:dist\AutoTask Setup.exe' `
    /win32icon:assets\AutoTask.ico /win32manifest:assets\app.manifest `
    /resource:assets\logo.png,AutoTask.logo.png /resource:dist\AutoTask.exe,AutoTask.payload.exe `
    $refs $setupSources
if ($LASTEXITCODE -ne 0) { throw "Setup build failed with exit code $LASTEXITCODE" }

Get-Item 'dist\AutoTask.exe', 'dist\AutoTask Setup.exe' | Select-Object Name, Length
