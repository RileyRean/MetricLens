# MetricLens

*Formerly BenchLens (the first test builds). Recordings from those builds still open.*

MetricLens records your PC's sensors from every start of Windows, saves each benchmark run on its own, and lets you open those logs again to **compare runs side by side**. When you point at one graph, the cursor moves to the same moment in every run and the values of all runs at that moment are shown next to each other. It works like NVIDIA ICAT, but for sensor graphs instead of screenshots.

It is written in C# with WPF on .NET 10. The graphs, the recording format and the sensor reading come from [RogControl](https://github.com/RileyRean/RogControl), but MetricLens is not tied to one laptop: it records whatever LibreHardwareMonitor finds (Intel or AMD CPUs, NVIDIA, AMD or Intel GPUs, memory, battery, and optionally motherboard, drives and network).

> This is a new project. It builds and its tests pass, but **it has not been started on Windows yet**. Expect rough edges on the first run, and please report what you see.

## The window
MetricLens looks like RogControl: a dark dotted background, its own title bar, and a menu on the left.
- **Analyze**: **Home** (what the PC does now and how the last benchmark went), **Compare** (each run's result on top, then the graphs and the values table), **Recordings** (every benchmark run as a result card, and the everyday sessions) and **Sensors** (what the graphs show).
- **Collector**: Collector (service and PawnIO), Measuring, Recorded sensors, Benchmarks, Storage. **App**: Startup, Updates. These are sections of one settings page; the menu jumps to a section and marks the one you are looking at, as in RogControl.
- **Startup** (under App): start MetricLens when you sign in to Windows, start it in the tray, minimize or close it to the tray. While MetricLens runs, its tray icon opens the window (click), and its menu (right-click) pauses or resumes recording and quits MetricLens. Recording does not need the window or the tray icon: the collector service records on its own from every start of Windows. Start with Windows works only when MetricLens is in a folder only administrators can change, such as `C:\Program Files\MetricLens`.
- The pill in the title bar shows what the collector is doing (green: recording, orange: capturing or needs attention); click it for the collector settings.

## What it does

### 1. Collects from boot, crash-safe
- The **collector** (`MetricLens.Collector.exe`) runs as a Windows service. It starts with Windows, before anyone signs in, and reads the sensors you chose at a fixed interval (default once a second).
- Each start writes a **session** file. Every sample is handed to Windows at once, and every 2 seconds the file is forced to the disk. A crash of the collector loses nothing, and a blue screen or power loss loses at most the last 2 seconds.
- A file closed properly ends with an end line. At the next start the collector marks a file left open as **ended unexpectedly**, and the viewer shows that in orange. A crash log is still readable up to its last sample.

### 2. Catches benchmarks by itself
- When a listed program starts (3DMark, PCMark, Cinebench, Geekbench, Unigine, FurMark, OCCT, Prime95, y-cruncher, Corona, and AIDA64 if you turn it on), the collector saves a **capture**. A capture holds the minute before the start (kept in memory), the whole run and the minute after it ends. Start and end are marked in the file.
- Runs shorter than 10 seconds, like a launcher opened and closed, are discarded.
- **Start capture** in the viewer records a test that no rule catches, until you stop it. **Add marker** writes a note into the recording at that moment, for example "side panel off".
- The list is editable: `Name = process, process`. A `*` matches any text, and a name starting with `!` excludes a process. For example, `3DMark = 3DMark*, !3DMark` skips the launcher and keeps only the workloads.

### 3. Opens logs again and compares them
- Open up to **four runs** at once (A, B, C, D): double-click a recording, select several (Ctrl+click) and press **Compare**, use **Open** in the toolbar, or drop files on the window. Right-click a benchmark capture for **Compare with the previous run** of the same benchmark.
- **Home** shows live CPU and GPU temperature, power and load, your hardware, and the **latest benchmark** in big numbers (average over the benchmark, the peak below, and the difference to the previous run of the same benchmark), with **Compare with previous run**, and the recent results.
- The **Recordings** page shows each benchmark run as a card with its name, time, length and average CPU and GPU temperature and power, under day headings (Today, Yesterday, ...). Filter Benchmarks, Sessions, Kept or All; click cards to choose them and press **Compare** (or Enter); Shift+click picks a range, Delete deletes, Esc clears.
- On **Compare**, each run (A to D) gets a result column on top: its benchmark, date and length, and the average of its main sensors over the benchmark, with the peak for A and the difference to A for the others. The run's alignment (**Aligned at**, **Shift**) and its remove button sit in that column; the time ranges (Benchmark, 5 min, 30 min, 2 h, All) sit right above the graphs.
- Each run has an **anchor**, the moment that counts as time 0. A capture starts at its benchmark start, so two Time Spy runs line up even if they were recorded weeks apart. Any event in the file can be the anchor, and **Shift** moves a run by seconds for fine alignment (up to a million seconds either way).
- **Side by side**: one graph per run, stacked, on the same scales. **Overlay**: all runs in one graph, told apart by line style (A solid, B dashed, C dotted, D dash-dot).
- **Point at any graph** and the cursor moves in every graph and every run at the same time. A box next to the cursor shows that graph's sensors for every run. The table on the right (**At the cursor**) has one line per sensor: a column per run, and a column per run B to D with its difference to A (▲ higher, ▼ lower). **Click** pins the cursor, the **arrow keys** move it one sample at a time, and **Esc** or a right click frees it.
- **Visible range** switches the table to **Min / Avg / Max** per sensor, with a row per run and a "B vs A" row of differences (the average also in percent). It covers exactly the time shown in the graphs.
- **Mouse wheel** over a graph: up zooms in at the pointer, down zooms out, and the visible range follows. **Shift + wheel** scrolls the page. Dragging over a graph zooms to that range, a **right-button drag** moves in time, and a **double-click** shows everything.
- Quick ranges above the graphs: **Benchmark** (from the start to the end of the benchmark in every run), **5 min**, **30 min**, **2 h** and **All**.
- **Click a legend entry** to hide or show its line. Graphs show eight colours; more lines are grey and listed under **+N more**. **Click a graph's title** to fold it.
- **Save image** saves the graphs as a PNG.

### 4. You choose what is collected and what is shown
- **Collected** (Collector, Measuring and Recorded sensors in the menu): which hardware to read, which sensor types are recorded automatically (temperatures, load, clocks, power, fans, fan control and levels by default), single sensors on or off, and how often to measure. Changes take effect at the next poll and start a new session file.
- **Shown** (the Sensors page): tick any sensor of the open runs. **Essentials** picks package temperatures, total loads, package powers, fans and average clocks. A sensor has the same id in every recording, so it shows in every run that has it, and it keeps its colour when you switch others on or off.
- One graph per kind of hardware and sensor type: **CPU · Load**, **GPU · Temperatures**, **Drives · Load** and so on. CPU threads, GPU engines and drive activity are never mixed in one graph, legends use short names, and a graph never has two y axes.
- **How often to measure** (Settings): Light (every 2 s), Normal (1 s), Detailed (0.5 s) or Custom (250 ms to 60 s). Settings shows about how much disk space a day takes with your sensors.
- Network "adapters" that are only filter layers of a real one (Npcap, WFP, QoS, Wi-Fi Direct) are not recorded, and they are hidden in older recordings.

### 5. Where recordings go and how long they stay
- Recordings go to the standard folder or to a `MetricLens` folder at the top of another local drive (for example `D:\MetricLens`), chosen from a list of your drives. MetricLens creates that folder locked, so only administrators can change it: the collector runs with full system rights, and no other program may slip other files into its way. An existing folder that MetricLens did not make is refused.
- On the first start a short **setup** installs what MetricLens needs (the PawnIO driver and the collector service) and asks **where to keep the recordings** and **for how long**. From then on everything is automatic: recording starts with every start of Windows. **Run setup** (Collector in the menu) shows it again. If something cannot be installed, the setup stays open and says what failed.
- Everyday recordings (sessions) are deleted after 30 days, and benchmark captures after 90 days. Both limits can be changed, and the oldest sessions also go once they take more than 4 GB together.
- **Keep** (right-click a recording) moves it into a `kept` folder under a name you choose, for example "Before repaste". Kept recordings are never deleted automatically, so you can compare against them months later. **Rename** and **Stop keeping** are on the same menu.

### Works next to RogControl
Both programs read the hardware through LibreHardwareMonitor and the PawnIO driver. They can run at the same time: they share the driver and take turns through LibreHardwareMonitor's global locks. MetricLens only reads sensors and never writes to the hardware.

### Logs it reads
| Format | Notes |
|---|---|
| MetricLens sessions and captures | Sensor ids, events, crash state. A last line cut off by a crash is left out. |
| [RogControl](https://github.com/RileyRean/RogControl) statistics recordings | Game and heavy-work changes become start and end markers, so RogControl's automatic game recordings line up too. |
| HWiNFO CSV logs | `Date,Time` columns, `Name [unit]` headers, ANSI text, footer lines skipped, Yes/No as 1/0. |
| Any CSV | The first column is a time (or seconds, or a time of day that may pass midnight), with units in headers as `Name [unit]` or `Name (unit)`. Semicolon files (`sep=;` or a semicolon header) may use decimal commas. |

Recordings are plain CSV and also open in Excel.

## Requirements
- Windows 10 or 11, 64-bit. .NET is included in the download, so there is nothing to install first.
- The **PawnIO** driver, the same one RogControl uses. LibreHardwareMonitor reads the CPU's registers and the motherboard's sensor chip through it, so CPU temperatures, core clocks, CPU power and motherboard fans and voltages need it. GPU, load, battery and drive sensors don't. If PawnIO is missing, the setup installs it with winget (or run `winget install namazso.PawnIO`). The collector notices a new install within a minute, reopens the sensors and starts a new session file, so no restart is needed. If RogControl is already set up, PawnIO is already there.
- Administrator rights. The service runs as SYSTEM, and the viewer asks for administrator rights so it can control the service and save its settings.

## Install
1. Download `MetricLens.zip` from the Releases page and unzip it to **`C:\Program Files\MetricLens`**. The service runs with full system rights, so keep its program files where only administrators can change them. The collector service is only installed from such a folder; the viewer tells you when it is somewhere else.
2. Start `MetricLens.exe`. The setup installs PawnIO and the collector service and asks where to keep the recordings. The collector starts right away and with every start of Windows after that.
3. Use the PC or run a benchmark. Captures appear under **Recordings**, and **Live** follows the current session. Starting MetricLens a second time brings the open window to the front.

To try the collector without installing the service, run `MetricLens.Collector.exe` in an administrator terminal. It collects until you press Ctrl+C.

## Updates
MetricLens looks for a new release on GitHub once a day (or weekly, or never: **Updates** in the menu). When one is out, an **Update to v…** button appears in the title bar. The updater works like RogControl's:
1. It downloads `MetricLens.zip` and checks it against the release's `MetricLens.zip.sha256`. A release without a checksum is refused.
2. It checks that the program folder holds only MetricLens, because the update replaces everything in it.
3. MetricLens closes. A small script stops the collector service, so its session file closes properly, and keeps the old version in `%ProgramData%\MetricLens Update\previous`. It then copies the new files and starts the service and the viewer again.
4. If copying fails, the old version is put back, and the reason is shown at the next start.

The download is staged in `%ProgramData%\MetricLens Update`, which only administrators can change, because the script runs with administrator rights.

## Where things are
| Path | What |
|---|---|
| `<recordings folder>\sessions\` | One file per collector start, and a new one each day (the recordings folder is `%ProgramData%\MetricLens` unless you chose another). |
| `<recordings folder>\captures\` | Benchmark captures, named after the time and the benchmark. |
| `<recordings folder>\kept\` | Recordings you keep, under the names you gave them. Never deleted automatically. |
| `%ProgramData%\MetricLens\settings.json` | What the collector records and where (written by the settings pages). |
| `%ProgramData%\MetricLens\sensors.json` | Every sensor the collector found, with its last value. |
| `%ProgramData%\MetricLens\state.json`, `collector.log` | Collector status and log. |
| `%ProgramData%\MetricLens\users\<account id>\viewer.json`, `viewer.log` | The viewer's choices (shown sensors, colours, layout, startup and tray) and its log. Before 0.2 these were in `%APPDATA%\MetricLens`; the choices are taken over once. |
| Task Scheduler, `MetricLens viewer <account id>` | Only with **Start with Windows**: starts `MetricLensStart.exe` at your sign-in, which starts MetricLens. |

Recordings go to the folder chosen in the setup (`%ProgramData%\MetricLens` unless you pick another), in `sessions`, `captures` and `kept`. Sessions are deleted after 30 days (or earlier when they take more than 4 GB together), captures after 90 days (or earlier when they take more than 2 GB together; captures you keep until you delete them never are), and kept recordings never. All of this can be changed under **Storage** in the menu, which can also move the existing recordings to a new folder.

## Recording format
```
sep=,
# MetricLens recording,1
# kind,capture
# started,2026-12-14T13:45:10.123+01:00
# benchmark,3DMark
# series,2,/amdcpu/0/temperature/2,AMD Ryzen 9 9955HX,Temperature,°C,Core (Tctl/Tdie)
time,event,AMD Ryzen 9 9955HX / Core (Tctl/Tdie) [°C]
2026-12-14 13:45:10.123,,45.1
2026-12-14 13:46:10.130,start: 3DMark (3DMarkTimeSpy),
2026-12-14 13:46:10.130,,71.4
# end,clean
```
An empty cell means no reading. The `sep=,` line makes Excel split the columns in every locale. Times are the PC clock's, so they go back when daylight saving ends; the viewer then keeps the samples in order. A file without the `# end` line ended in a crash; the collector adds `# end,unexpected...` at its next start, after `# cut,1` when the crash cut the last line short (that row is then not read). Event and metadata text is one line (line breaks become spaces), and a text Excel would take for a formula (starting with `=`, `+`, `-` or `@`) starts with `'`.

## Building
```bash
dotnet build MetricLens.sln
```
```bash
dotnet test tests/MetricLens.Tests
```
`MetricLensStart.exe`, the small native program that **Start with Windows** runs, is C (`src/MetricLensStart/start.c`) and is built with Visual Studio's C compiler in GitHub Actions: `cl /O1 /MT /DUNICODE /D_UNICODE start.c /link /SUBSYSTEM:WINDOWS`.

The Windows projects also build on Linux and macOS (`EnableWindowsTargeting`), and the tests run anywhere. Release builds come from GitHub Actions: publishing a release (or running the workflow with a tag) attaches `MetricLens.zip` and its SHA-256.

## License
GPL-3.0-or-later, like RogControl. See [LICENSE](LICENSE) and [CREDITS.md](CREDITS.md).
