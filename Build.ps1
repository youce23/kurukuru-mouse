param([string]$OutputName = 'KurukuruMouse.exe')
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$assets = Join-Path $PSScriptRoot 'assets'
$iconOptions = @(
    "/win32icon:$assets\WheelGestures.ico"
    "/resource:$assets\TrayLight.ico,WheelGestures.TrayLight.ico"
    "/resource:$assets\TrayDark.ico,WheelGestures.TrayDark.ico"
)
& $compiler @iconOptions /nologo /warnaserror+ /optimize+ /target:winexe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$PSScriptRoot\$OutputName" "$PSScriptRoot\WheelGestures.cs" "$PSScriptRoot\Taskbar.cs" "$PSScriptRoot\GestureTrail.cs" "$PSScriptRoot\Preferences.cs" "$PSScriptRoot\AppGestures.cs" "$PSScriptRoot\ChromeParent.cs" "$PSScriptRoot\TabSideCloser.cs"
if ($LASTEXITCODE -ne 0) { throw "csc.exe exited with code $LASTEXITCODE" }
