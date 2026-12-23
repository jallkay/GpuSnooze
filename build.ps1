<#
  Builds GpuSnooze.exe with the C# compiler that comes with Windows. Nothing to install.

    powershell -ExecutionPolicy Bypass -File build.ps1          build and run the tests
    powershell -ExecutionPolicy Bypass -File build.ps1 -NoTests build only
#>
param([switch]$NoTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "The C# compiler wasn't found at $csc. GpuSnooze needs 64-bit Windows 10 or 11." }
$out = if ($env:GPUSNOOZE_OUT) { $env:GPUSNOOZE_OUT } else { Join-Path $root 'bin' }
New-Item -ItemType Directory -Force -Path $out | Out-Null
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.ServiceProcess.dll', 'System.Xml.dll' | ForEach-Object { "/r:$_" }
$common = @('/nologo', '/platform:x64', '/optimize+', '/warn:4', '/warnaserror+', '/codepage:65001', '/utf8output') + $refs
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName }

# The helper that the HDMI sound fix installs is carried inside the exe.
& $csc $common /target:winexe "/out:$out\GpuSnoozeHelper.exe" "$root\helper\Helper.cs" "$root\src\Hdmi.cs" "$root\src\Block.cs" "$root\src\Native.cs"
if ($LASTEXITCODE -ne 0) { throw "The helper didn't build." }
$common += "/resource:$out\GpuSnoozeHelper.exe,GpuSnoozeHelper.exe"

& $csc $common /target:winexe "/win32icon:$root\assets\gpusnooze.ico" "/win32manifest:$root\assets\app.manifest" "/out:$out\GpuSnooze.exe" $src
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$exe = Get-Item (Join-Path $out 'GpuSnooze.exe')
Write-Host ("Built {0} ({1:N0} KB)" -f $exe.FullName, ($exe.Length / 1KB))

if (-not $NoTests) {
    $tests = Get-ChildItem (Join-Path $root 'tests') -Filter *.cs | ForEach-Object { $_.FullName }
    & $csc $common /target:exe /main:GpuSnooze.Tests "/win32manifest:$root\assets\app.manifest" "/out:$out\tests.exe" ($src + $tests)
    if ($LASTEXITCODE -ne 0) { throw "The tests didn't build." }
    & $csc $common /target:winexe "/out:$out\standin.exe" "$root\tests\standin\StandIn.cs"
    if ($LASTEXITCODE -ne 0) { throw "The stand-in app for the tests didn't build." }
    & (Join-Path $out 'tests.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Some tests failed.' }
}
