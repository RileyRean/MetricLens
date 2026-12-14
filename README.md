# MetricLens

*Formerly BenchLens (the first test builds). Recordings from those builds still open.*

MetricLens records your PC's sensors from every start of Windows, saves each benchmark run on its own, and lets you open those logs again to **compare runs side by side**. When you point at one graph, the cursor moves to the same moment in every run and the values of all runs at that moment are shown next to each other. It works like NVIDIA ICAT, but for sensor graphs instead of screenshots.

It is written in C# with WPF on .NET 10. The graphs, the recording format and the sensor reading come from [RogControl](https://github.com/RileyRean/RogControl), but MetricLens is not tied to one laptop: it records whatever LibreHardwareMonitor finds (Intel or AMD CPUs, NVIDIA, AMD or Intel GPUs, memory, battery, and optionally motherboard, drives and network).

> This is a new project. It builds and its tests pass, but **it has not been started on Windows yet**. Expect rough edges on the first run, and please report what you see.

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
- Open up to **four runs** at once (A, B, C, D) from the recordings list, with **Open file…**, or by dropping files on the window.
- Each run has an **anchor**, the moment that counts as time 0. A capture starts at its benchmark start, so two Time Spy runs line up even if they were recorded weeks apart. Any event in the file can be the anchor, and **Shift** moves a run by seconds for fine alignment.
- **Side by side**: one graph per run, stacked, on the same scales. **Overlay**: all runs in one graph, told apart by line style (A solid, B dashed, C dotted, D dash-dot).
- **Point at any graph** and the cursor moves in every graph and every run at the same time. A box next to the cursor shows that graph's sensors for every run. The table on the right (**At the cursor**) has one line per sensor: a column per run, and a column per run B to D with its difference to A (▲ higher, ▼ lower). **Click** pins the cursor, the **arrow keys** move it one sample at a time, and **Esc** or a right click frees it.
- **Visible range** switches the table to **Min / Avg / Max** per sensor, with a row per run and a "B vs A" row of differences (the average also in percent). It covers exactly the time shown in the graphs.
- **Mouse wheel** over a graph: up zooms in at the pointer, down zooms out, and the visible range follows. **Shift + wheel** scrolls the page. Dragging over a graph zooms to that range, a **right-button drag** moves in time, and a **double-click** shows everything.
- **Save image…** saves the graphs as a PNG.

### 4. You choose what is collected and what is shown
- **Collected** (Settings window): which hardware to read, which sensor types are recorded automatically (temperatures, load, clocks, power, fans, fan control and levels by default), single sensors on or off, and how often to measure. Changes take effect at the next poll and start a new session file.
- **Shown** (Sensors panel in the viewer): tick any sensor of the open runs. **Essentials** picks package temperatures, total loads, package powers, fans and average clocks. A sensor has the same id in every recording, so it shows in every run that has it, and it keeps its colour when you switch others on or off.
- One graph per sensor type and unit, so a graph never has two y axes.

### Works next to RogControl
Both programs read the hardware through LibreHardwareMonitor and the PawnIO driver. They can run at the same time: they share the driver and take turns through LibreHardwareMonitor's global locks. MetricLens only reads sensors and never writes to the hardware.

### Logs it reads
| Format | Notes |
|---|---|
| MetricLens sessions and captures | Sensor ids, events, crash state. |
| [RogControl](https://github.com/RileyRean/RogControl) statistics recordings | Game and heavy-work changes become start and end markers, so RogControl's automatic game recordings line up too. |
| HWiNFO CSV logs | `Date,Time` columns, `Name [unit]` headers, ANSI text, footer lines skipped, Yes/No as 1/0. |
| Any CSV | The first column is a time (or seconds), with units in headers as `Name [unit]` or `Name (unit)`. |

Recordings are plain CSV and also open in Excel.

## Requirements
- Windows 10 or 11, 64-bit, and the **.NET 10 Desktop Runtime** (`winget install Microsoft.DotNet.DesktopRuntime.10`).
- The **PawnIO** driver, the same one RogControl uses. LibreHardwareMonitor reads the CPU's registers and the motherboard's sensor chip through it, so CPU temperatures, core clocks, CPU power and motherboard fans and voltages need it. GPU, load, battery and drive sensors don't. If PawnIO is missing, MetricLens offers to install it with winget at start and in the Settings window (or run `winget install namazso.PawnIO`). The collector notices a new install within a minute, reopens the sensors and starts a new session file, so no restart is needed. If RogControl is already set up, PawnIO is already there.
- Administrator rights. The service runs as SYSTEM, and the viewer asks for administrator rights so it can control the service and save its settings.

## Install
1. Download `MetricLens.zip` from the Releases page and unzip it to **`C:\Program Files\MetricLens`**. The service runs with full system rights, so keep its program files where only administrators can change them. The viewer warns you when it is in a user folder.
2. Start `MetricLens.exe`. If PawnIO is missing, let it install it. Then press **Settings…** and **Install service**. The collector starts right away and with every start of Windows after that.
3. Use the PC or run a benchmark. Captures appear under **Recordings**, and **Live** follows the current session.

To try the collector without installing the service, run `MetricLens.Collector.exe` in an administrator terminal. It collects until you press Ctrl+C.

## Updates
MetricLens looks for a new release on GitHub once a day (or weekly, or never: **Settings… → Updates**). When one is out, an **Update to v…** button appears in the toolbar. The updater works like RogControl's:
1. It downloads `MetricLens.zip` and checks it against the release's `MetricLens.zip.sha256`. A release without a checksum is refused.
2. It checks that the program folder holds only MetricLens, because the update replaces everything in it.
3. MetricLens closes. A small script stops the collector service, so its session file closes properly, and keeps the old version in `<folder>.previous`. It then copies the new files and starts the service and the viewer again.
4. If copying fails, the old version is put back, and the reason is shown at the next start.

The download is staged in `%ProgramData%\MetricLens Update`, which only administrators can change, because the script runs with administrator rights.

## Where things are
| Path | What |
|---|---|
| `%ProgramData%\MetricLens\sessions\` | One file per collector start. |
| `%ProgramData%\MetricLens\captures\` | Benchmark captures, named after the time and the benchmark. |
| `%ProgramData%\MetricLens\settings.json` | What the collector records (written by the Settings window). |
| `%ProgramData%\MetricLens\sensors.json` | Every sensor the collector found, with its last value. |
| `%ProgramData%\MetricLens\state.json`, `collector.log` | Collector status and log. |
| `%APPDATA%\MetricLens\viewer.json` | The viewer's choices (shown sensors, colours, layout). |

Old sessions are deleted after 30 days, or earlier when all sessions together take more than 4 GB. Captures are kept until you delete them. Both limits can be changed in the Settings window.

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
An empty cell means no reading. The `sep=,` line makes Excel split the columns in every locale.

## Building
```bash
dotnet build MetricLens.sln
```
```bash
dotnet test tests/MetricLens.Tests
```
The Windows projects also build on Linux and macOS (`EnableWindowsTargeting`), and the tests run anywhere. Release builds come from GitHub Actions: publishing a release (or running the workflow with a tag) attaches `MetricLens.zip` and its SHA-256.

## License
GPL-3.0-or-later, like RogControl. See [LICENSE](LICENSE) and [CREDITS.md](CREDITS.md).
