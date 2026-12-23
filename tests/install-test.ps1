# Installs an older version, updates it, opens every page, turns the battery saver on, uses the parts of the HDMI sound
# fix that don't need an NVIDIA GPU, then uninstalls and checks that nothing is left. It clicks the real buttons.
#
# It changes the PC it runs on, so it only runs on GitHub's throwaway machines.
param([string]$Bin = (Join-Path (Split-Path $PSScriptRoot) 'bin'))
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This installs and removes things, so it only runs on GitHub Actions.' }

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public class Win {
    public IntPtr H; public string Text, Class; public uint Pid;
    delegate bool Each(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, StringBuilder l, uint f, uint ms, out IntPtr r);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    static Win Make(IntPtr h) {
        Win w = new Win(); w.H = h; GetWindowThreadProcessId(h, out w.Pid);
        StringBuilder s = new StringBuilder(4000), c = new StringBuilder(200); IntPtr r;
        SendMessageTimeout(h, 0x0D, new IntPtr(4000), s, 2, 2000, out r); GetClassName(h, c, 200); // WM_GETTEXT
        w.Text = s.ToString().Replace("&", ""); w.Class = c.ToString(); return w;
    }
    public static Win[] Top(uint pid) { List<Win> l = new List<Win>(); EnumWindows(delegate(IntPtr h, IntPtr p) { uint q; GetWindowThreadProcessId(h, out q); if (q == pid && IsWindowVisible(h)) l.Add(Make(h)); return true; }, IntPtr.Zero); return l.ToArray(); }
    public Win[] Inside() { List<Win> l = new List<Win>(); EnumChildWindows(H, delegate(IntPtr h, IntPtr p) { if (IsWindowVisible(h)) l.Add(Make(h)); return true; }, IntPtr.Zero); return l.ToArray(); }
    public void Click() { PostMessage(H, 0xF5, IntPtr.Zero, IntPtr.Zero); } // BM_CLICK
}
'@

$script:failed = 0
$script:n = 0
function Test-That([bool]$Ok, [string]$What) {
    if ($Ok) { Write-Host "  ok      $What" } else { $script:failed++; Write-Host "  FAILED  $What" }
}
function Wait-For([scriptblock]$What, [int]$Seconds = 20) {
    for ($i = 0; $i -lt $Seconds * 5; $i++) { $r = & $What; if ($r) { return $r }; Start-Sleep -Milliseconds 200 }
    return $null
}
function Save-Screen([string]$Name) {
    $dir = Join-Path $Bin 'screens'; New-Item -ItemType Directory -Force $dir | Out-Null
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
    $g = [Drawing.Graphics]::FromImage($bmp)
    try { $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $script:n++; $bmp.Save((Join-Path $dir ('{0:00}-{1}.png' -f $script:n, $Name))) } catch { Write-Host "  (no picture: $_)" }
    $g.Dispose(); $bmp.Dispose()
}
function Get-App { @(Get-Process GpuSnooze -ErrorAction SilentlyContinue) }
# A window of any running copy, by the start of its title and, optionally, a button it must have.
function Get-Window([string]$Title, [string]$Button) {
    foreach ($p in Get-App) { foreach ($w in [Win]::Top($p.Id)) {
        if ($w.Text -like $Title -and (-not $Button -or @($w.Inside() | Where-Object { $_.Text -eq $Button }).Count)) { return $w }
    } }
}
function Push-Button([string]$Title, [string]$Button, [string]$Says) {
    $w = Wait-For { Get-Window $Title $Button }
    if (-not $w) { Save-Screen 'missing'; throw "No window called '$Title' with a button '$Button'." }
    if ($Says) { $all = ($w.Inside() | ForEach-Object { $_.Text }) -join ' | '; Test-That ($all -like "*$Says*") "it says '$Says'"; if ($all -notlike "*$Says*") { Write-Host "          it said: $all" } }
    @($w.Inside() | Where-Object { $_.Text -eq $Button })[0].Click()
    Start-Sleep -Milliseconds 700
}

$installed = Join-Path $env:LOCALAPPDATA 'Programs\GpuSnooze\GpuSnooze.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'BladeBattery.lnk'
$data = Join-Path $env:LOCALAPPDATA 'GpuSnooze'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GpuSnooze'
$fix = Join-Path $env:ProgramFiles 'GpuSnooze'
$plansBefore = (powercfg /list) -join "`n"
function Get-Startup { (Get-ItemProperty $run -ErrorAction SilentlyContinue).GpuSnooze }

Write-Host 'Installing 0.0.1'
$down = Join-Path $env:RUNNER_TEMP 'downloads'; New-Item -ItemType Directory -Force $down | Out-Null
Copy-Item (Join-Path $Bin 'old\GpuSnooze.exe') "$down\old.exe"; Copy-Item (Join-Path $Bin 'GpuSnooze.exe') "$down\GpuSnooze.exe"
function Get-App { @(Get-Process GpuSnooze, old -ErrorAction SilentlyContinue) }
Start-Process "$down\old.exe"
$null = Wait-For { Get-Window 'BladeBattery 0.0.1' 'Install' }; Save-Screen 'install'
Push-Button 'BladeBattery 0.0.1' 'Install'
Test-That ([bool](Wait-For { (Test-Path $installed) -and (Get-Window 'BladeBattery' 'Check-up') })) 'it installs and opens'
Test-That ((Get-Item $installed).VersionInfo.ProductVersion -eq '0.0.1') 'the old version is in place'
Test-That (Test-Path $shortcut) 'Start menu shortcut'
Test-That ((Get-Startup) -like "*$installed*") "starts with Windows: $(Get-Startup)"
Test-That ((Get-ItemProperty $entry).DisplayVersion -eq '0.0.1') 'listed in Installed apps'

Write-Host 'Updating'
Start-Process "$down\GpuSnooze.exe"
$null = Wait-For { Get-Window 'BladeBattery *' 'Update' }; Save-Screen 'update'
Push-Button 'BladeBattery *' 'Update'
$new = (Get-Item "$down\GpuSnooze.exe").VersionInfo.ProductVersion
Test-That ([bool](Wait-For { ((Get-Item $installed).VersionInfo.ProductVersion -eq $new) -and (Get-Window 'BladeBattery' 'Check-up') })) "updated to $new and opened"
Test-That ((Get-ItemProperty $entry).DisplayVersion -eq $new) 'Installed apps shows the new version'
Test-That ((Get-FileHash $installed).Hash -eq (Get-FileHash "$down\GpuSnooze.exe").Hash) 'the same file as the download'
Test-That ((Get-App).Count -eq 1) "one copy running: $((Get-App).Count)"

Write-Host 'Opening every page'
foreach ($page in 'What wakes it', 'Check-up', 'Battery saver', 'Keyboard', 'Settings', 'Now') {
    if (-not (Get-Window 'BladeBattery' $page)) { Write-Host "  (no '$page' page on this PC)"; continue }
    Push-Button 'BladeBattery' $page; Start-Sleep 1
    Save-Screen ($page -replace ' ', '-')
    Test-That ([bool](Get-Window 'BladeBattery' 'Check-up')) "$page"
}

Write-Host 'Battery saver'
Push-Button 'BladeBattery' 'Battery saver'
Push-Button 'BladeBattery' 'Turn on'
Test-That ([bool](Wait-For { Get-Window 'BladeBattery' 'Turn off' })) 'turns on'
Test-That ((powercfg /list) -join '' -like '*BladeBattery*') 'its power plan exists'

Write-Host 'HDMI sound fix, without the device'
$p = Start-Process $installed '--admin hdmi-battery' -PassThru -Wait
Test-That ($p.ExitCode -eq 3) "says there's no NVIDIA sound device: code $($p.ExitCode)"
Test-That (-not (Test-Path $fix)) 'and changes nothing'
# A folder someone else made first, open to everyone and with a file waiting in it, mustn't be trusted.
New-Item -ItemType Directory $fix | Out-Null; Set-Content "$fix\version.dll" 'planted'; icacls $fix /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
& "$Bin\tests.exe" --admin-install
Test-That ($LASTEXITCODE -eq 0) "goes in: code $LASTEXITCODE"
Test-That (-not (Test-Path "$fix\version.dll")) 'the planted file is gone'
$acl = Get-Acl $fix
Test-That $acl.AreAccessRulesProtected 'the folder inherits nothing'
$who = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -notin 'S-1-5-18', 'S-1-5-32-544' }
Test-That (@($who | Where-Object { $_.FileSystemRights -band [Security.AccessControl.FileSystemRights]'Write, Delete, ChangePermissions, TakeOwnership' }).Count -eq 0) 'only administrators can change it'
$task = Get-ScheduledTask 'GpuSnooze HDMI sound' -ErrorAction SilentlyContinue
Test-That ($task -and $task.Principal.UserId -eq 'SYSTEM' -and @($task.Triggers).Count -eq 4) 'the scheduled task is there, with its four triggers'
Start-ScheduledTask 'GpuSnooze HDMI sound'
$null = Wait-For { $i = Get-ScheduledTaskInfo 'GpuSnooze HDMI sound'; $i.LastRunTime.Year -gt 2000 -and (Get-ScheduledTask 'GpuSnooze HDMI sound').State -eq 'Ready' }
Test-That ((Get-ScheduledTaskInfo 'GpuSnooze HDMI sound').LastTaskResult -eq 0) "the helper runs as SYSTEM: result $((Get-ScheduledTaskInfo 'GpuSnooze HDMI sound').LastTaskResult)"

Write-Host 'Uninstalling'
$u = (Get-ItemProperty $entry).UninstallString
Test-That ($u -eq "`"$installed`" --uninstall") 'the uninstall command'
Start-Process $installed '--uninstall'
$null = Wait-For { Get-Window 'BladeBattery' 'Cancel' }; Save-Screen 'uninstall'
Push-Button 'BladeBattery' 'OK' 'Battery saver'
$null = Wait-For { Get-Window 'BladeBattery' 'Yes' }; Save-Screen 'keep-history'
Push-Button 'BladeBattery' 'Yes' 'settings and history'
$null = Wait-For { Get-Window 'BladeBattery' 'OK' }; Save-Screen 'removed'
Push-Button 'BladeBattery' 'OK' 'has been removed'
Test-That ([bool](Wait-For { -not (Get-App).Count })) 'nothing left running'
Test-That (-not (Test-Path (Split-Path $installed))) 'program folder gone'
Test-That (-not (Test-Path $data)) "history gone$(if (Test-Path $data) { ': ' + ((Get-ChildItem $data).Name -join ', ') })"
Test-That (-not (Test-Path $shortcut)) 'shortcut gone'
Test-That (-not (Get-Startup)) 'no longer starts with Windows'
Test-That (-not (Test-Path $entry)) 'gone from Installed apps'
Test-That (-not (Test-Path $fix)) 'HDMI fix folder gone'
Test-That (-not (Get-ScheduledTask 'GpuSnooze HDMI sound' -ErrorAction SilentlyContinue)) 'scheduled task gone'
Test-That (((powercfg /list) -join "`n") -eq $plansBefore) 'power plans exactly as before'

if ($script:failed) { throw "$script:failed install checks failed." }
Write-Host 'All install checks passed.'
