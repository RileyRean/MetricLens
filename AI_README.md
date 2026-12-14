# AI_README - MetricLens

Notes for AI assistants working on this repo. Read before changing anything.

## What this is
Three projects in `MetricLens.sln`:
- `src/MetricLens.Core` (net10.0, no WPF): recording format, readers and importers, settings, the collector engine, sensors through LibreHardwareMonitor. Platform-neutral so `tests/MetricLens.Tests` runs on Linux too; only `SensorHub` needs Windows at run time.
- `src/MetricLens.Collector` (net10.0-windows): `MetricLens.Collector.exe`, the Windows service "MetricLens" (or a console program when started by hand). Hosts `CollectorEngine` with a fixed-rate loop, one instance at a time (Global\MetricLensCollector mutex), sets the ACL of %ProgramData%\MetricLens.
- `src/MetricLens` (net10.0-windows, WPF): `MetricLens.exe`, the viewer. UI built in code (no XAML except App.xaml's styles, copied from RogControl).

The owner builds and tests on Windows. Assistants can build and run the tests on Linux (`EnableWindowsTargeting` is on in Directory.Build.props) but cannot start the viewer or the service.

## Rules
1. Do not claim the viewer or the service works on Windows unless the owner reported it. `dotnet test` covers Core only.
2. Recordings must stay crash-safe: write through `RecordingWriter` only (flush per sample, `FlushToDiskSeconds`, `# end,<note>` only on a proper close). Never rewrite or truncate a recording; the only change to an existing file is `MarkUnexpectedEnd` appending the end line.
3. The recording format is a contract (README "Recording format"): old files must keep loading. Add metadata as new `# key,value` lines; readers ignore unknown keys. Keep the `sep=,` first line (Excel).
4. The data folder is fixed (%ProgramData%\MetricLens, or METRICLENS_DATA). Never let a settings value choose where the SYSTEM service writes or which program it runs.
5. Series ids are LibreHardwareMonitor identifiers (`/amdcpu/0/temperature/2`) or `/derived/...`; imported files use `rog:<column>`, `hwinfo:<header>` or the header. Runs are compared by id, so never change how ids are made.
6. Charts: one unit per chart (never two y axes), the 8 fixed colour slots in `Ui.Slots` (validated palette; a ninth series is grey, never a generated hue), colour stays with the series id (`ViewerSettings.Colors`). Runs differ by dash style in the overlay, by lane in side by side.
7. Docs are README.md (humans), this file (agents) and CHANGES.md (per version, newest first). Update all three when behaviour changes. CREDITS.md lists every source with its license; RogControl code reuse is fine (same author, GPL-3.0-or-later).
8. Do not commit bin/ or obj/.
9. Versions: a release is made by publishing a GitHub release with a tag like v0.0.2 (or running the workflow with that tag); the tag becomes the assembly version. Keep `<Version>` in Directory.Build.props at the latest release, so local builds compare correctly in the updater.

## File map
- Core/Paths.cs: folders and files. Core/Log.cs: text log (2 MB, then .old). Core/Json.cs: read, and atomic write (tmp + move).
- Core/CollectorSettings.cs: everything the collector does; `IsRecorded`/`SetRecorded` (Include and Exclude lists win over AutoTypes); `HardwareKey`/`ColumnsKey` decide when a new sensor reader or a new session file is needed. BenchmarkRule: process patterns with `*` and `!`.
- Core/Data/Recording.cs: Recording (T in seconds since the first sample, columnar float values with NaN for gaps, markers, end state), SeriesInfo, Marker (start:/end:/note by text prefix).
- Core/Data/RecordingWriter.cs: the format and crash-safety; `Csv` helpers. Core/Data/RecordingReader.cs: incremental reader (ReadMore reads only complete new lines; used for live view), format detection: MetricLens (magic line), RogControl (time+mode+busy), HWiNFO (Date,Time), generic. Encoding: UTF-8, else Latin-1.
- Core/Data/Units.cs: units per LHM type, type from unit for imports, chart order and titles. Core/Data/SeriesStats.cs: min/avg/max over a range. Core/Data/Library.cs: the recordings list (end state from the file's last 4 KB).
- Core/Sensors/PawnIo.cs: PawnIO detection (service key, as in RogControl's PawnIoCheck), version from the uninstall list, winget install (RogControl starter's Winget and Clean). MetricLens never talks to PawnIO itself: LibreHardwareMonitor does. Do not add direct PawnIO module calls (SMU, MSR writes) without a source, the way RogControl's AI_README requires; MetricLens only reads.
- Core/Sensors/SensorHub.cs: ISensorSource and the LHM implementation; updates only hardware with a recorded sensor; derived core clocks. SensorInfo.cs: sensor and catalog (sensors.json).
- Core/Collector/CollectorEngine.cs: Start (marks the last run's open files, opens sensors and the session; message when PawnIO or CPU temperatures are missing), PawnIoArrived (driver installed while running: reopen sensors, new session), Tick (read, write, ring buffer for pre-roll, commands, benchmark scan, capture post-roll, catalog, state, retention), Stop. BenchmarkWatcher.cs, CollectorState.cs (state.json and commands folder), Retention.cs.
- Viewer: Workspace.cs (Run with anchor and offset, view seconds = rec seconds - anchor + offset; selection, groups and colours; window, cursor, pin, highlight; live tail), Controls/Chart.cs (rendering and mouse), Views/ChartsPanel.cs, Views/ReadoutPanel.cs (cursor table and Min/Avg/Max range table; range stats cached by window and run alignment), Views/Fmt.cs (decimals per sensor type, ▲/▼ differences, tabular digits), Views/SidePanel.cs (runs, library, sensors), Views/SettingsWindow.cs (collector, PawnIO, sensors, benchmarks, retention, updates), ServiceControl.cs (sc.exe), MainWindow.cs (toolbar, layout, InputDialog), Ui.cs (card kit from RogControl), ViewerSettings.cs.
- Core/Update/UpdateRelease.cs: release JSON, version compare, InstallFolderProblem and the update cmd script (all from RogControl's UpdateService, plus stopping and restarting the collector service). Viewer/Updater.cs: check timer, download into the admin-only %ProgramData%\MetricLens Update, SHA-256, start the script. Releases must attach MetricLens.zip and MetricLens.zip.sha256 (the workflow does).
- The program was called BenchLens in its first test builds; RecordingWriter.LegacyMagic keeps their files readable. Do not reuse the old names elsewhere.
- .github/workflows/build.yml: tests and publishes both exes into one folder on Windows; with a tag, zips and attaches MetricLens.zip and its SHA-256 to the release.
