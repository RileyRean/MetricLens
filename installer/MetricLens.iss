; MetricLens-Setup.exe (Inno Setup 6.4 or newer). Built by .github/workflows/build.yml from the publish folder:
;   ISCC.exe installer\MetricLens.iss            (or /DPublishDir=<folder with the published files>)
; Made after RogControl's Installer/RogControl.iss; new here is the collector service.
;
; Rules this script keeps, because the in-app updater (Core/Update/UpdateRelease.cs) and the service check the program folder:
; - MetricLens is always installed to C:\Program Files\MetricLens, which only administrators can change.
; - Nothing but MetricLens's own files goes into that folder. The uninstaller has its own folder next to it: the updater
;   mirrors a release into the program folder (it would delete unins000.exe) and refuses a folder with a foreign .exe.
; - The PawnIO driver and the collector service are not set up here; the viewer's own setup window does that at the first
;   start, where the recordings folder is chosen too. A service that is already there is stopped while its files are
;   replaced, made to run this copy, and started again if it was running.
; - Start with Windows stays a setting of the app. The app points an existing task to this folder at its first start.
; The viewer (InstalledVersion.cs) keeps DisplayVersion right after an in-app update; it uses AppId.

#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#define AppVer GetVersionNumbersString(AddBackslash(PublishDir) + "MetricLens.exe")
#if AppVer == ""
  #error MetricLens.exe was not found in PublishDir, or it has no version
#endif

[Setup]
AppId=MetricLens
AppName=MetricLens
AppVersion={#AppVer}
AppVerName=MetricLens {#AppVer}
AppPublisher=RileyRean
AppPublisherURL=https://github.com/RileyRean/MetricLens
UninstallDisplayName=MetricLens
UninstallDisplayIcon={app}\MetricLens.exe
VersionInfoVersion={#AppVer}
DefaultDirName={commonpf64}\MetricLens
UninstallFilesDir={commonpf64}\MetricLens.uninstall
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; The viewer has to be closed with Quit (it may be moving recordings); it is never closed from outside (see NotRunning).
CloseApplications=no
RestartApplications=no
SetupMutex=MetricLens_Setup
SetupIconFile=..\assets\MetricLens.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir=..
OutputBaseFilename=MetricLens-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
CloseFirst=MetricLens is running. Right-click its icon next to the clock and choose Quit MetricLens (closing the window may only hide it), then press Retry.
StillRunning=MetricLens is still running, so nothing was changed.
CollectorBusy=The MetricLens collector did not stop, so nothing was changed. If you started MetricLens.Collector.exe in a terminal, stop it with Ctrl+C, then run this setup again.
FixedFolder=MetricLens can only be installed to %1.
DeleteData=Also delete MetricLens's settings, recordings and logs?%n%n%1%n%nChoose No to keep them for a later installation. Recordings you chose to keep on another drive are not deleted.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

; Build files of an older version (a copy unzipped by hand, or files an in-app update added). Only file types MetricLens's
; releases contain, never the whole folder.
[InstallDelete]
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.config"
Type: filesandordirs; Name: "{app}\runtimes"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\MetricLens"; Filename: "{app}\MetricLens.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\MetricLens"; Filename: "{app}\MetricLens.exe"; WorkingDir: "{app}"; Tasks: desktopicon

; Setup is already elevated, and the viewer needs that too.
[Run]
Filename: "{app}\MetricLens.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,MetricLens}"; Flags: nowait postinstall skipifsilent runascurrentuser

; Also what in-app updates added after the installation, and the old version they keep.
[UninstallDelete]
Type: files; Name: "{app}\MetricLens.exe"
Type: files; Name: "{app}\MetricLensStart.exe"
Type: files; Name: "{app}\MetricLens.Collector.exe"
Type: files; Name: "{app}\createdump.exe"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.config"
Type: filesandordirs; Name: "{app}\runtimes"
Type: dirifempty; Name: "{app}"
Type: filesandordirs; Name: "{commonappdata}\MetricLens Update"

[Code]
const
  Service = 'MetricLens';
  Collector = 'MetricLens.Collector.exe';

var
  { The collector service ran before its files were replaced: it is started again, also when the setup ends early. }
  StartAgain: Boolean;

function IsRunning(const Exe: String): Boolean;
var
  Locator, Wmi, Found: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Locator.ConnectServer('.', 'root\cimv2');
    Found := Wmi.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name=''' + Exe + '''');
    Result := Found.Count > 0;
  except
    Log('Could not look for a running ' + Exe + ': ' + GetExceptionMessage);
  end;
end;

{ Asks to quit MetricLens until it is closed or the user gives up. A silent run gives up at once. }
function NotRunning: Boolean;
begin
  Result := True;
  while IsRunning('MetricLens.exe') do
    if SuppressibleMsgBox(CustomMessage('CloseFirst'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;

{ ---------- the collector service ---------- }

function Sc(const Params: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\sc.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then Result := -1;
  Log('sc ' + Params + ': ' + IntToStr(Result));
end;

{ The program the service runs, '' when there is no service. }
function ServiceProgram: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\' + Service, 'ImagePath', Result) then
    StringChangeEx(Result, '"', '', True);
end;

function ServiceIs(const State: String): Boolean;
var
  Output: TExecOutput;
  Code, I: Integer;
begin
  Result := False;
  try
    if not ExecAndCaptureOutput(ExpandConstant('{sys}\sc.exe'), 'query ' + Service, '', SW_HIDE, ewWaitUntilTerminated, Code, Output) or (Code <> 0) then Exit;
    { sc.exe does not translate the names of the states. }
    for I := 0 to GetArrayLength(Output.StdOut) - 1 do
      if Pos(State, Output.StdOut[I]) > 0 then Result := True;
  except
    Log('Service state not read: ' + GetExceptionMessage);
  end;
end;

{ Stops the service, so its recording is closed properly, and waits until its program has ended (the files are free then).
  False when a collector still runs: the service did not stop, or somebody started one in a terminal. }
function StopCollector: Boolean;
var
  I: Integer;
begin
  if (ServiceProgram <> '') and not ServiceIs('STOPPED') then Sc('stop ' + Service);
  for I := 1 to 80 do
  begin
    Result := not IsRunning(Collector);
    if Result then Exit;
    { No service left to wait for: this one was started by hand. }
    if (I > 10) and ((ServiceProgram = '') or ServiceIs('STOPPED')) then Exit;
    Sleep(500);
  end;
end;

procedure StartCollector;
begin
  if StartAgain then Sc('start ' + Service);
  StartAgain := False;
end;

{ ---------- installation ---------- }

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Fixed: String;
begin
  Result := '';
  { /DIR= could still name another folder. }
  Fixed := ExpandConstant('{commonpf64}\MetricLens');
  if CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')), Fixed) <> 0 then
    Result := FmtMessage(CustomMessage('FixedFolder'), [Fixed])
  else if not NotRunning then
    Result := CustomMessage('StillRunning')
  else
  begin
    if ServiceIs('RUNNING') or ServiceIs('START_PENDING') then StartAgain := True;
    if not StopCollector then
    begin
      Result := CustomMessage('CollectorBusy');
      StartCollector;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Runs, Mine: String;
begin
  if CurStep <> ssPostInstall then Exit;
  { A service that runs a copy of MetricLens in another folder would stay at that version. }
  Runs := ServiceProgram;
  Mine := ExpandConstant('{app}\') + Collector;
  if (CompareText(ExtractFileName(Runs), Collector) = 0) and (CompareText(Runs, Mine) <> 0) then
  begin
    Log('The service ran ' + Runs);
    Sc('config ' + Service + ' binPath= "\"' + Mine + '\""');
  end;
  StartCollector;
end;

{ Cancelled or failed after the service was stopped. }
procedure DeinitializeSetup;
begin
  StartCollector;
end;

{ ---------- removal ---------- }

function InitializeUninstall: Boolean;
begin
  Result := NotRunning;
end;

{ Removes the service, but only when it runs this copy. }
procedure DeleteService;
begin
  if CompareText(ServiceProgram, ExpandConstant('{app}\') + Collector) <> 0 then Exit;
  if not StopCollector then Log('The collector still runs');
  Sc('delete ' + Service);
end;

{ Removes the Start with Windows tasks (one for each Windows user, StartupTask.cs), but only those that start this copy. }
procedure DeleteTasks;
var
  Scheduler, Folder, Tasks, Task: Variant;
  I: Integer;
  Name, Starts: String;
begin
  try
    Scheduler := CreateOleObject('Schedule.Service');
    Scheduler.Connect;
    Folder := Scheduler.GetFolder('\');
    Tasks := Folder.GetTasks(1);
    for I := Tasks.Count downto 1 do
    begin
      Task := Tasks.Item(I);
      Name := Task.Name;
      if Pos('MetricLens viewer ', Name) <> 1 then Continue;
      try
        Starts := Task.Definition.Actions.Item(1).Path;
        StringChangeEx(Starts, '"', '', True);
        if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Starts)) = 1 then
        begin
          Folder.DeleteTask(Name, 0);
          Log('Removed the task ' + Name);
        end;
      except
        Log('Task ' + Name + ' not removed: ' + GetExceptionMessage);
      end;
    end;
  except
    Log('Start with Windows tasks not checked: ' + GetExceptionMessage);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteTasks;
    DeleteService;
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    Data := ExpandConstant('{commonappdata}\MetricLens');
    { Another copy's service still records into it. }
    if DirExists(Data) and (ServiceProgram = '') and (SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteData'), [Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Data, True, True, True);
  end;
end;
