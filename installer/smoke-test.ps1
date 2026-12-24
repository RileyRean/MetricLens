# Installs, reinstalls and uninstalls MetricLens-Setup.exe silently and checks the result, with the real collector service.
# For the build machine (.github/workflows/build.yml) only: it changes C:\Program Files, the services and the logon tasks.
# The viewer itself is never started. After RogControl's Installer/smoke-test.ps1.
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$PublishDir)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for the build machine: it installs and removes MetricLens.' }

$app = Join-Path $env:ProgramFiles 'MetricLens'
$un = "$app.uninstall"
$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MetricLens_is1'
$link = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'MetricLens.lnk'
$data = Join-Path $env:ProgramData 'MetricLens'
$update = Join-Path $env:ProgramData 'MetricLens Update'
$collector = "$app\MetricLens.Collector.exe"
$sc = "$env:SystemRoot\System32\sc.exe"

function Check($ok, $what) {
  if (-not $ok) {
    foreach ($log in "$env:RUNNER_TEMP\setup.log", "$env:RUNNER_TEMP\uninstall.log", "$data\collector.log") { if (Test-Path $log) { Write-Host "--- $log"; Get-Content $log | Select-Object -Last 30 | Write-Host } }
    throw "FAILED: $what"
  }
  Write-Host "ok: $what"
}
function Install($extra) { (Start-Process $Setup -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$env:RUNNER_TEMP\setup.log") + $extra) -Wait -PassThru).ExitCode }
function Uninstall {
  # The uninstaller goes on in a copy of itself, so wait for its registry entry and folder to go.
  Start-Process "$un\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$env:RUNNER_TEMP\uninstall.log" -Wait
  for ($i = 0; $i -lt 120 -and ((Test-Path $key) -or (Test-Path $un)); $i++) { Start-Sleep -Milliseconds 500 }
}
function Names($dir) { (Get-ChildItem $dir -Recurse -File | ForEach-Object { $_.FullName.Substring((Resolve-Path $dir).Path.Length) } | Sort-Object) -join "`n" }
function Service { Get-CimInstance Win32_Service -Filter "Name='MetricLens'" }
# Like ServiceControl.Install creates it.
function New-CollectorService($exe) {
  New-Service -Name MetricLens -BinaryPathName "`"$exe`"" -DisplayName 'MetricLens metrics collector' -StartupType Automatic | Out-Null
}
function WaitRunning { for ($i = 0; $i -lt 60 -and (Service).State -ne 'Running'; $i++) { Start-Sleep -Milliseconds 500 }; (Service).State -eq 'Running' }
# A harmless program under a MetricLens name stands in for the real one.
function Start-Fake($name) {
  $fake = Join-Path $env:RUNNER_TEMP $name
  Copy-Item "$env:SystemRoot\System32\ping.exe" $fake -Force
  Start-Process $fake -ArgumentList '-n', '600', '127.0.0.1' -PassThru -WindowStyle Hidden
}
function New-Task($name, $exe) { Register-ScheduledTask -TaskName $name -Action (New-ScheduledTaskAction -Execute $exe) -Trigger (New-ScheduledTaskTrigger -AtLogOn) | Out-Null }
function Has-Task($name) { [bool](Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) }

# Exit code 7: PrepareToInstall refused. Another folder is refused.
Check ((Install @('/DIR=C:\MetricLensElsewhere')) -eq 7 -and -not (Test-Path 'C:\MetricLensElsewhere')) 'another folder is refused'

# Over an older copy unzipped by hand: its left-over build files go, a file of the user stays.
New-Item -ItemType Directory "$app\runtimes\old" -Force | Out-Null
Set-Content "$app\Old.Library.dll" 'x'; Set-Content "$app\runtimes\old\x.dll" 'x'
Set-Content "$app\my-notes.txt" 'x'
Check ((Install @()) -eq 0) 'install'
Check (Test-Path "$app\my-notes.txt") 'a file of the user is kept'
Remove-Item "$app\my-notes.txt"
Check ((Names $app) -eq (Names $PublishDir)) 'the program folder holds exactly the release'
Check (Test-Path "$un\unins000.exe") 'the uninstaller is outside the program folder'
Check (Test-Path $link) 'Start menu shortcut'
Check (-not (Service)) 'no service made: the viewer does that'
$want = (Get-Item "$app\MetricLens.exe").VersionInfo
$r = Get-ItemProperty $key
Check ($r.DisplayVersion -eq ('{0}.{1}.{2}.{3}' -f $want.FileMajorPart, $want.FileMinorPart, $want.FileBuildPart, $want.FilePrivatePart)) "version in Installed apps is $($r.DisplayVersion)"
Check ($r.InstallLocation.TrimEnd('\') -eq $app) 'install location in the registry'
# The viewer installs the service only when all files belong to Administrators, SYSTEM or TrustedInstaller (WinAcl.WhoMayChange).
$trusted = 'S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$foreign = @(Get-Item $app) + @(Get-ChildItem $app -Recurse) | ForEach-Object { (Get-Acl $_.FullName).GetOwner([Security.Principal.SecurityIdentifier]).Value } | Where-Object { $_ -notin $trusted } | Select-Object -Unique
Check (-not $foreign) "the files belong to administrators $foreign"

# With the collector service: it is stopped for the new files and runs again afterwards.
New-CollectorService $collector
Start-Service MetricLens
Check (WaitRunning) 'the collector service runs'
$before = (Service).ProcessId
$p = Start-Fake 'MetricLens.exe'
try { Check ((Install @()) -eq 7) 'refused while the viewer runs' } finally { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }
Check ((Service).ProcessId -eq $before) 'the service was left alone then'
$p = Start-Fake 'MetricLens.Collector.exe'
try { Check ((Install @()) -eq 7) 'refused while a collector runs in a terminal' } finally { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }
Check (WaitRunning) 'the service runs again after that'
$before = (Service).ProcessId
Check ((Install @()) -eq 0) 'install again over a running service'
Check ((WaitRunning) -and (Service).ProcessId -ne $before) 'the service runs the new files'
Start-Sleep -Seconds 3
Check ((Service).State -eq 'Running') 'and goes on running'

# A stopped service stays stopped, and one of a copy in another folder is taken over.
Stop-Service MetricLens
& $sc config MetricLens binPath= '"C:\Old MetricLens\MetricLens.Collector.exe"' | Out-Null
Check ((Service).PathName -like '*Old MetricLens*') 'service of another copy'
Check ((Install @()) -eq 0) 'install over a stopped service of another copy'
Check ((Service).PathName -eq "`"$collector`"") "the service runs this copy: $((Service).PathName)"
Check ((Service).State -eq 'Stopped') 'and stays stopped'

# Uninstall while the service runs, after an in-app update that added a file and kept a backup. The service and this
# copy's tasks go; the settings and another copy's task stay.
Start-Service MetricLens
Check (WaitRunning) 'the taken over service runs'
Set-Content "$app\Added.By.Update.dll" 'x'
New-Item -ItemType Directory "$update\previous" -Force | Out-Null; Set-Content "$update\previous\a.dll" 'x'
New-Task 'MetricLens viewer S-1-5-21-1' "$app\MetricLensStart.exe"
New-Task 'MetricLens viewer S-1-5-21-2' "`"$app\MetricLensStart.exe`""
New-Task 'MetricLens viewer S-1-5-21-3' 'C:\Other\MetricLensStart.exe'
Uninstall
foreach ($x in $app, $un, $update, $link, $key) { Check (-not (Test-Path $x)) "removed: $x" }
Check (-not (Service)) 'service removed'
Check (-not (Has-Task 'MetricLens viewer S-1-5-21-1') -and -not (Has-Task 'MetricLens viewer S-1-5-21-2')) 'Start with Windows tasks removed'
Check (Has-Task 'MetricLens viewer S-1-5-21-3') 'task of another copy kept'
Unregister-ScheduledTask -TaskName 'MetricLens viewer S-1-5-21-3' -Confirm:$false
Check (@(Get-ChildItem "$data\sessions" -Filter *.csv -ErrorAction SilentlyContinue).Count -gt 0) 'recordings kept'
$open = @(Get-ChildItem "$data\sessions" -Filter *.csv | Where-Object { -not (Select-String -Path $_.FullName -Pattern '^# end' -Quiet) })
Check ($open.Count -eq 0) "every recording was closed properly $($open.Name)"

# The service of another copy is left alone.
Check ((Install @()) -eq 0) 'install after uninstall'
New-CollectorService 'C:\Other\MetricLens.Collector.exe'
Uninstall
Check ([bool](Service)) 'service of another copy kept'
& $sc delete MetricLens | Out-Null
Write-Host 'Installer test passed.'
