# Compiles and runs the engine test. Your mouse moves and clicks inside a small test window for about 20 seconds.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force 'dist\test' | Out-Null
$src = 'src\Native.cs', 'src\InputHook.cs', 'src\Recording.cs', 'src\Engines.cs', 'src\Ahk.cs', 'src\Python.cs', 'tests\EngineTest.cs' | ForEach-Object { (Resolve-Path $_).Path }
& $csc /nologo /target:exe /optimize+ /platform:anycpu /out:dist\test\EngineTest.exe /win32manifest:assets\app.manifest `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll $src
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
& dist\test\EngineTest.exe dist\test\result.txt
exit $LASTEXITCODE
