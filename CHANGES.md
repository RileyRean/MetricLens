# Changes

What changed in each version, newest first. The text of a version can be copied into its GitHub release.

## Unreleased

### Results at a glance
- **Home** page, the first one shown: what the collector records now (live CPU and GPU temperature, power and load), this PC's CPU, GPU, memory and drives, the **latest benchmark** with big numbers (average over the benchmark, peak, and the difference to the previous run of the same benchmark) and **Compare with previous run**, and the recent results.
- **Recordings** as result cards: each benchmark run shows its name, time, length and average CPU and GPU temperature and power; sessions are slim rows with their time, length and size. Filters Benchmarks / Sessions / Kept / All, click to choose runs, Compare in the header; the list refreshes by itself.
- **Compare** starts with a result column per run: benchmark, date, length and the averages of its main sensors, the peak for A and the difference to A for B to D. Alignment and remove are spelled out in that column; the time ranges sit directly above the graphs, and each graph lane names its run ("A · Cinebench R23 · 16 Dec 19:30").
- Marker labels at the right edge of a graph are no longer cut off.
- The main action of a page (Compare, Set up, Save changes) stands out.
- The drive choice in the setup is dark and readable.
- The live values on Home read only the end of the current session file, however long Windows has been running.

### Speed
- **Opening recordings is about twice as fast** and needs far less memory while reading: a day of 150 sensors at one sample a second (81 MB) loads in about 0.5 s instead of 1.1 s, with 66 MB instead of 485 MB allocated on the way (measured by a test). The Recordings cards and Compare benefit, as both read whole files.
- **Zooming, moving and live graphs** do less work per step: each graph works out the positions of a run's samples once for all its lines (about 40% less work for the lines of a day of samples), and side by side the lanes of a graph share one y scale instead of each scanning every run again.
- Home no longer builds its live tiles anew every 2 seconds (only the numbers change), and the title bar and Home read the collector's state on a background thread, so a slow disk or a virus scan cannot stall the window.
- viewer.log notes how long the window, each page's first visit and opening a recording take ("Timing:" lines).

### Tray and startup
- **Start with Windows** (Settings, App, **Startup**): MetricLens starts when you sign in. It needs administrator rights, so Windows starts it through a task in Task Scheduler, as RogControl does, without a UAC prompt. This only works from a folder that only administrators can change (such as `C:\Program Files\MetricLens`); the task is removed when that is no longer so.
- **Start in the tray**: started with Windows, only the tray icon shows (the window comes up anyway when the setup has something to ask).
- **Minimize to the tray** and **Close to the tray** (both off by default).
- A **tray icon** while MetricLens runs: click it to open the window; right-click for **Pause recording** / **Resume recording** (stops or starts the collector service, its files are closed properly) and **Quit**. Starting MetricLens again brings back a window hidden in the tray.
- Quit waits for a move of recordings to finish, like closing the window does.
- The viewer's own settings and log moved from `%APPDATA%\MetricLens` to `%ProgramData%\MetricLens\users\<your account id>` (only administrators can change it, only you can read it). Your choices are taken over once.

### Security
- **Start with Windows** starts `MetricLensStart.exe`, a tiny native program next to MetricLens.exe. It removes the .NET settings from your environment that could load other code into MetricLens or make it write files (which matters because the task starts it with administrator rights and no prompt), then starts MetricLens.
- The startup task is registered directly with Task Scheduler (no file in between), can only be started by your sign-in (not by hand or by other programs), and only SYSTEM and administrators may change it. .NET startup hooks are switched off in both programs, and a per-user `METRICLENS_DATA` is ignored by the viewer (only a machine-wide one counts).
- The viewer checks the data folder before it writes there, and makes it safe as the service does when someone else made it first.
- The PawnIO install only runs `winget.exe` from your user folder when it is App Installer's own app link pointing into `Program Files\WindowsApps`; any other `winget.exe` there is refused (install with `winget install namazso.PawnIO` instead).
- Folders, the collector log, recordings and the release page open through Windows Explorer instead of the file's handler, so the elevated viewer never starts a program set up in your user registry; files are shown selected in their folder. Release page links must point to github.com.
- Recordings with absurd lines (over 4 MB), more than 4096 columns or impossible times can no longer make the viewer use huge amounts of memory or fail; such lines are skipped.
- The collector allows one copy of itself through a lock file in the admin-only data folder instead of a name any user could take (which would have stopped **Resume recording** from working).
- The updater starts `cmd.exe` and every tool by its full path in `System32`, without AutoRun or a user-set ComSpec, and refuses program folders with `%`, `^`, `!` or `"` in their name.
- Starting, stopping or installing the service no longer hangs when `sc.exe` does not answer within 15 seconds.

### Fixes
- Charts no longer break on an empty or impossible time window.
- Home no longer drops a refresh asked for while one runs.
- A live run is not read while the window is hidden in the tray; it catches up when the window comes back.

## 0.1.0

### Looks like RogControl
- RogControl's design: the dotted background, its own title bar with minimize, maximize and close, and a **menu on the left** with group headings and a red bar on the chosen item. **Compare**, **Recordings** and **Sensors** are pages; the settings (Collector, Measuring, Recorded sensors, Benchmarks, Storage, Updates) are sections of one page, as in RogControl, instead of a separate window.
- A **logo**: a lens over two compared graph lines, used for both programs, the window and the title bar.
- The title bar shows what the collector does (green: recording; orange: capturing or needs attention) and the update button.
- Compare has a toolbar in groups (Open, Live | layout, All, zoom | Marker, Capture | Save image), the compared runs on top and a status bar with the mouse controls.

### Everything automatic
- A short **setup** on the first start installs the PawnIO driver and the collector service, and asks where to keep recordings and for how long. It comes back while something is missing, until you choose Not now; **Run setup** (Collector) shows it again.
- The download includes .NET: nothing has to be installed before MetricLens starts.
- **How often to measure**: Light (2 s), Normal (1 s), Detailed (0.5 s) or Custom, with the disk space a day takes.

### Easier graphs and recordings
- Graphs are split by hardware: **CPU · Load**, **GPU · Temperatures**, **Drives · Load** and so on, instead of every "%" sensor in one graph. Legends use short names; eight lines get colours and the rest fold under **+N more**. Click a legend entry to hide its line; click a graph's title to fold it.
- Quick ranges: **Benchmark**, 5 min, 30 min, 2 h, All.
- Network filter layers (Npcap, WFP, QoS, Wi-Fi Direct) are not recorded and are hidden in older recordings.
- **Recordings** page: day headings, kept recordings on top, select several and Compare, and a right-click menu with **Compare with the previous run** of the same benchmark, **Keep**, Rename, Show in folder and Delete.

### Values table and tooltip
- **At the cursor** is a compact table: one line per sensor, a column per run, and a column per run B to D with the difference to A (▲ higher, ▼ lower). Numbers line up, with fixed decimals per kind of sensor.
- A **tooltip next to the cursor** shows the sensors of the graph under the pointer for every run, with the differences to A.
- **Visible range** is a Min / Avg / Max table: per sensor, a row per run and a "B vs A" row of differences (the average also in percent). It is worked out again only when the time shown changes, so long sessions stay smooth.
- The **mouse wheel** over a graph zooms in and out at the pointer (Ctrl is no longer needed), and the visible range follows. Shift + wheel scrolls the page.

### Security
- **Data folder locked from the start**: the collector creates `%ProgramData%\MetricLens` so that only administrators and SYSTEM can change it (users may read), and moves a folder of that name aside (with everything in it) if somebody else made it or other users could change it. Links put into it are removed, and a folder in it that users could change (the commands folder of 0.0.1) is moved aside. If the folder cannot be made safe, the collector does not run and says why in its log.
- The **commands folder** is admin-only too: only the viewer (which runs as administrator) sends markers and captures. Requests are read at most 4 KB at a time.
- Permissions are checked through the folder itself, so a folder swapped for a link during the check is seen as the link. A drive whose root lets other users rename or delete folders (Everyone: Full control) is refused for recordings.
- The collector service is installed only from a folder that only administrators can change, such as `C:\Program Files\MetricLens` (not a user profile, and not a new folder directly on C:).
- The updater always uses the MetricLens repository (a setting can no longer choose another one) and keeps the old version in `%ProgramData%\MetricLens Update\previous`, an admin-only folder, instead of next to the program folder. A failed update check no longer hides an update found earlier, and checking and unpacking the download no longer freeze the window.
- winget is started by its full path, never looked up on PATH.
- **Storage**: captures are also deleted oldest first while they take more than a size you set (2 GB by default, 0 for no limit). Captures kept until you delete them (0 days) are never deleted for their size.

### Storage
- **Safer recordings folder**: you choose a drive, not any path. Recordings go to the standard folder or to a `MetricLens` folder at the top of another local NTFS drive, which MetricLens creates locked (only administrators can change it). An existing folder MetricLens did not make is refused, and nothing ever changes the permissions of an existing folder. Recordings left in an earlier folder are still listed, but deleted automatically only if MetricLens made that folder.
- **Recordings folder**: sessions and captures can go to a folder you choose (for example on another drive) instead of `%ProgramData%\MetricLens`. Settings, state and the log stay in `%ProgramData%\MetricLens`. The folder must be a full path on a local drive, not a drive root, not in Windows or Program Files and not a user profile itself. When it changes, the collector closes the session file and starts a new one there. If the folder cannot be used, the collector records to `%ProgramData%\MetricLens` and says why. Recordings already made can be moved to the new folder.
- **Kept recordings**: a recording you keep moves to `kept\` under a name you choose and is never deleted automatically, for comparisons over months. It can be renamed, or put back.
- Captures are now deleted after **90 days** by default (0 keeps them until you delete them). This is the default for new settings; settings saved by 0.0.1 keep their value. Old recordings in `%ProgramData%\MetricLens` are still cleaned up after the folder changed.
- The recordings list names captures by their benchmark, shows kept recordings by their name, and can find earlier runs of the same benchmark.
- Lighter collector: the full sensor list (`sensors.json`) is refreshed every 10 minutes instead of every minute, and when the settings page opens (at most once a minute); the commands folder is checked at most once a second; a poll no longer allocates per value.
- The clean-up and the crash marking at the next start only touch MetricLens recordings: other programs' CSV files in the recordings folder are no longer deleted, and links are never followed.
- Recordings in **earlier recordings folders** stay in the list and are cleaned up, when the folder was changed without moving them.
- Moving recordings to a new folder leaves the files the collector is still writing, and says how many stayed.
- **Compare with the previous run** opens an earlier run, never a newer one.
- A folder written with short names (`C:\PROGRA~1\...`) is recognised as Program Files.
- A folder that could not be used (a link in it) is no longer retried every hour with a new session file each time; the collector moves there once the folder passes the checks.
- A new **session file every day**: a session that is 24 hours old is closed and a new one started (after a running capture), so a PC that runs for weeks no longer writes one huge file the viewer has to load whole.
- Captures are also deleted, oldest first, while they take more than **2 GB** together (`MaxCapturesMB` in settings.json). Kept recordings and the capture being written are never deleted. A capture can be started from the viewer at most once every 30 seconds.

### Fixed
- **Smoother graphs**: moving the mouse redraws only the cursor, its dots and the tooltip, not every graph. The lines and the scale of a graph are worked out again only when the time shown, its size, the data or the hidden lines change, and graphs scrolled out of view are drawn when they come into view. Zooming with the wheel and moving the cursor with the arrow keys draw once instead of twice.
- A drag zoom cut short (Alt+Tab, or the graphs built again) no longer leaves the range drawn.
- After removing the last run, a pinned cursor no longer keeps the next run's graphs from following the mouse.
- **Shift** accepts only numbers up to a million seconds either way; "NaN", "Infinity" or huge numbers blanked the graphs or froze the program.
- **Live** runs keep the runs bar current: the length grows, "live" goes away when the file is closed, and new benchmark starts appear as anchors (and the Benchmark range) without opening the run again. A live file that cannot be read any more (deleted) stops being followed after a few seconds, with a note, instead of a warning in the log every second.
- Opening the collector's current session or capture from **Recordings** (also with Compare with the previous run) follows it live instead of reading it as a finished file with half a line at the end.
- After Keep, Rename or Stop keeping, an open run follows its file: it cannot be opened twice, and deleting the file removes its run.
- The **Recordings** page builds a recording's right-click menu when it opens, so long lists show quickly.
- The **setup** no longer says it is done when the collector service (or PawnIO) could not be installed or started: it stays open with what failed. Set up again starts a service that was created but did not start.
- MetricLens cannot be closed (or updated) while it moves or keeps recordings, which would leave half-copied files on the other drive.
- Starting MetricLens while it runs brings its window to the front instead of opening a second one that overwrote the first one's settings.
- Adding a second run to compare showed "Index was outside the bounds of the array". The values table was drawn before it had a column for the new run. It is now built first, and it rebuilds itself if it is ever asked to draw runs it was not built for.
- An error now shows one message box at a time, at most every 10 seconds, with the path of the log, instead of a pile of boxes. Every error is still written to the log with its details.
- When the clock went back (daylight saving ends, a time sync), the collector stopped looking for benchmarks, writing its state and ending captures for that long, and kept every sample in memory. It now measures its intervals on a steady clock; the files keep the PC clock's time, and the viewer no longer piles the repeated hour onto one point.
- Changing the settings, installing PawnIO or a write error during a benchmark ended its capture for good. The capture now goes on in a new file with the same name.
- If the sensors could not be opened again after a settings change, the collector went on writing the last values it had. It now keeps the sensors it has and tries again a minute later.
- A marker or capture name with line breaks could add rows, or a false end line, to a recording, and one starting with `=` could run as a formula in Excel. Line breaks now become spaces and such text starts with `'`. The end line is only recognised at the start of a line.
- A row cut off by a power cut (`38` of `3800`) was read as a value; it is now left out.
- A UTF-8 file with a `°` at byte 65,536 was read as ANSI text.
- Importing a semicolon CSV with decimal commas (Excel in many European languages) gave empty graphs; a log with only times of day lost its order after midnight; a RogControl header in another case was not recognised.
- A recording whose first lines could not be written (a full disk) is removed instead of left open, and a capture whose first samples could not be written is closed.

## 0.0.1

First version.

### Name
- BenchLens is now **MetricLens**: the program files, the service, the data folder (`%ProgramData%\MetricLens`) and the repository. Recordings from the BenchLens test builds still open. Installing the MetricLens service removes a BenchLens test service if there is one.

### Updates
- Updater ported from RogControl: looks for a new GitHub release daily (or weekly, or never), checks the download's SHA-256, refuses a program folder that is not MetricLens's own, stops the collector service during the update, keeps the old version in `<folder>.previous`, restores it if the copy fails, and starts the service and the viewer again.
- The Collector window is now the **Settings** window, with an Updates card.

### Not yet tested on Windows
The solution builds on Windows and the core tests pass there (format, importers, captures, crash marking, updates), but the viewer and the service have not been started on a real PC yet.

### PawnIO
- MetricLens checks for the PawnIO driver, the same one RogControl uses, and offers to install it with winget: at the first start of the viewer and in the Settings window, which also shows its version.
- The collector says when PawnIO is missing. When PawnIO is installed while the collector runs, it reopens the sensors and starts a new session file within a minute, with no restart.

### Collector
- Windows service `MetricLens` that records the chosen sensors from every start of Windows into a session file, crash-safe (every sample handed to Windows at once, forced to disk every 2 s, end line on a clean close, files left open marked as ended unexpectedly at the next start).
- Benchmark captures with 60 s before and after, start and end events, and discard of runs under 10 s. Manual captures and markers from the viewer.
- Choice of hardware, sensor types and single sensors; derived average and fastest core clock.
- Sensor list with last values for the viewer, status file, log, and clean-up of old sessions.

### Viewer
- Opens MetricLens, RogControl, HWiNFO and generic CSV logs; up to four runs.
- Runs line up at an anchor (a benchmark start by default for captures) with a fine shift in seconds.
- Side-by-side and overlay layouts, one graph per sensor type and unit, shared y scale across runs.
- One cursor across all graphs and runs; values of every run at the cursor with differences to run A; or average, minimum and maximum over the visible range.
- Zoom by dragging a range or Ctrl + wheel, pan with the right button, pinned cursor with arrow keys, save as PNG, live view of the current session.
- Settings window: install, start, stop and remove the service; choose what is recorded; edit the benchmark list; retention.
