# Changes

What changed in each version, newest first. The text of a version can be copied into its GitHub release.

## 0.0.2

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

### Storage
- **Safer recordings folder**: you choose a drive, not any path. Recordings go to the standard folder or to a `MetricLens` folder at the top of another local NTFS drive, which MetricLens creates locked (only administrators can change it). An existing folder MetricLens did not make is refused, and nothing ever changes the permissions of an existing folder. Recordings left in an earlier folder are still listed, but deleted automatically only if MetricLens made that folder.
- **Recordings folder**: sessions and captures can go to a folder you choose (for example on another drive) instead of `%ProgramData%\MetricLens`. Settings, state and the log stay in `%ProgramData%\MetricLens`. The folder must be a full path on a local drive, not a drive root, not in Windows or Program Files and not a user profile itself. When it changes, the collector closes the session file and starts a new one there. If the folder cannot be used, the collector records to `%ProgramData%\MetricLens` and says why. Recordings already made can be moved to the new folder.
- **Kept recordings**: a recording you keep moves to `kept\` under a name you choose and is never deleted automatically, for comparisons over months. It can be renamed, or put back.
- Captures are now deleted after **90 days** by default (0 keeps them until you delete them). This is the default for new settings; settings saved by 0.0.1 keep their value. Old recordings in `%ProgramData%\MetricLens` are still cleaned up after the folder changed.
- The recordings list names captures by their benchmark, shows kept recordings by their name, and can find earlier runs of the same benchmark.
- Lighter collector: the full sensor list (`sensors.json`) is refreshed every 10 minutes instead of every minute, and when the settings page opens (at most once a minute); the commands folder is checked at most once a second; a poll no longer allocates per value.
- The service **protects the recordings folder**: it creates it, owned by Administrators, with the same permissions as `%ProgramData%\MetricLens` (users may read). A folder a user created, a folder inside one that users may rename or delete, and anything with a link (junction or symbolic link) on the way is refused, and the collector records to `%ProgramData%\MetricLens` with the reason. Before it creates, appends to or deletes a file there it checks for links again.
- The clean-up and the crash marking at the next start only touch MetricLens recordings: other programs' CSV files in the recordings folder are no longer deleted, and links are never followed.
- Recordings in **earlier recordings folders** stay in the list and are cleaned up, when the folder was changed without moving them.
- Moving recordings to a new folder leaves the files the collector is still writing, and says how many stayed.
- **Compare with the previous run** opens an earlier run, never a newer one.
- A folder written with short names (`C:\PROGRA~1\...`) is recognised as Program Files.
- A folder that could not be used (a link in it) is no longer retried every hour with a new session file each time; the collector moves there once the folder passes the checks.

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
