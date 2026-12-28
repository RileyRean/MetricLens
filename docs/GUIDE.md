# MetricLens guide

Every page, setting and file of MetricLens in detail. New here? Start with the [README](../README.md): it has pictures, the first steps and an FAQ.

**On this page:** [The window](#the-window) · [What it does](#what-it-does) · [Logs it reads](#logs-it-reads) · [Translating](#translating-metriclens) · [Requirements](#requirements) · [Installing](#installing) · [Updates](#updates) · [Where things are](#where-things-are) · [Recording format](#recording-format) · [Building](#building)

## The window
MetricLens looks like RogControl: calm greys, a menu on the left with six places, and tabs inside a place where it has more than one page.
- **Home**: what the collector does now, large and in its colour (green: recording, orange: capturing a benchmark, grey: not recording), with buttons to start a capture or add a marker. Below it the live values, your hardware, the latest benchmark and the recent results.
- **Results**: **Recordings** (every benchmark run as a result card, and the everyday sessions) and **History** (every run of one benchmark over time).
- **Compare**: **Graphs** (each run's result on top, then the graphs and the values table), and what decides what they show: **Shown sensors**, **Custom sensors** and **Limits**.
- **Stress test**.
- **Collector**, everything the recording service does: **Status** (service and PawnIO driver), **Recorded sensors** (how often, which hardware and sensors), **Captures** (benchmarks, games, frame times, RogControl), **Alerts** (rules, notifications, hardware errors) and **Storage** (drive and clean-up).
- **Settings**, only about the window: **App** (theme, language, startup and tray), **In-game overlay**, **Updates** and **When something is wrong** (setup again, diagnostics, logs).

Around the pages:
- The box on top (**Ctrl+F**) finds any page or setting by its text, opens it and marks it for a moment.
- Changes to the collector's settings are listed in a **bar at the bottom**, old value and new, until you press **Save** or **Discard**. The window's own settings are saved at once.
- At the end of the menu you see what the collector does; the **Record** switch there pauses and resumes recording.
- A click on the **tray icon** opens a small panel with the state, the CPU's and GPU's temperature, power and load, and buttons for capture, marker and pause. A right-click opens the menu. Recording does not need the window or the tray icon: the collector service records on its own from every start of Windows.
- **Start MetricLens when I sign in** (Settings, App) works only when MetricLens is in a folder only administrators can change, such as `C:\Program Files\MetricLens`.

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
- **Games** are captured too (Collector, Captures, **Game captures**, on by default), in one of three ways:
  - **By name**: a game listed under **Games by name** (same format as the benchmark list) is captured as soon as its process runs, until it closes.
  - **By folder**: a program from a game folder is captured as soon as it draws on the GPU (from 0.5 %), however light it is. Known are Steam's `steamapps\common`, Epic Games, GOG, XboxGames, Riot Games, Ubisoft, EA, Origin, Battle.net and its games, Rockstar Games, Escape from Tarkov, and your own such as `D:\Games\` under **Game folders and exceptions**. The capture is named after the game's folder ("Cyberpunk 2077").
  - **By load** (**Notice other games by their load**): any other program that uses at least 40 % of the GPU, or 25 % of the processor while it also draws, for most of a minute. It is remembered and from then on treated like a game from a game folder. **Games found by their load** lists these; **Not a game** puts one on the list of exceptions.

  A game found by folder or load ends when it closes or draws nothing for 60 s (minimised, for example). The use is read about every 10 s, so a start is noticed within about half a minute; the time before it is in the capture. Launchers, anti-cheat programs, browsers, video and 3D programs, chat and meeting apps, developer tools and the programs under **Not games** never count, nor does anything in the Windows folder. If Windows' GPU counters cannot be read, the processor use tells whether a game from a known folder is active, and no other games are found. A game that works hard takes over from a light one, and a benchmark from any game that is not listed by name. The collector is a Windows service: it sees which programs run and what they use, not which window is in front.

### 3. Opens logs again and compares them
- Open up to **four runs** at once (A, B, C, D): double-click a recording, or click several and press **Compare**, use **Open** in the toolbar, or drop files on the window. Right-click a benchmark capture for **Compare with the previous run** of the same benchmark.
- **Home** shows live CPU and GPU temperature, power and load, your hardware, and the **latest benchmark** in big numbers (average over the benchmark, the peak below, and the difference to the previous run of the same benchmark), with **Compare with previous run**, and the recent results.
- The **Recordings** page shows each benchmark run as a card with its name, time, length and average CPU and GPU temperature and power, under day headings (Today, Yesterday, ...). Filter Benchmarks, Sessions, Kept or All; click cards to choose them and press **Compare** (or Enter); Shift+click picks a range, Delete deletes, Esc clears. The **…** button on a recording (or a right-click) has the rest: notes and score, keep, rename, show in folder, delete.
- On **Compare**, each run (A to D) gets a result column on top: its benchmark, date and length, and the average of its main sensors over the benchmark, with the peak for A and the difference to A for the others. The run's alignment (**Aligned at**, **Shift**) and its remove button sit in that column; the time ranges (Benchmark, 5 min, 30 min, 2 h, All) sit right above the graphs.
- **Choose the run on each side**: click the name on top of a side and pick a recording for it from the list (more runs of the same benchmark first, then everything else, with a search). Picking a run that is open on another side swaps the two. With one run open, the other side offers **Choose run B**.
- **Graphs or Summary** (Compare's toolbar, remembered; Graphs at first): how you compare. **Graphs** lets you compare by hand: and every run starts at its own time 0 until you line them up. **Summary** shows the results and the test by test summary without the graphs and their tools; the report has the test by test numbers then too.
- **Test by test** (Compare, **Summary**): the tests inside a benchmark run, compared run by run. For 3DMark these are Graphics test 1, Graphics test 2, the CPU test, and the demo or the combined test where there is one; the stress test shows its loops, and other benchmarks get numbered parts. Each test has its frame rate (when the capture has frame times), clocks, temperatures and power per run, and a sentence such as "3.1 % faster (64.0 against 62.1 FPS), GPU clock 45 MHz higher, GPU 4 °C cooler". Click a test to see it on the graphs with the runs lined up at its start; going back to **Summary** undoes that shift.
  - Benchmarks do not say when their tests start. MetricLens reads it from the sensors: a test keeps the GPU or the CPU at 60 % load or more for at least 8 seconds, and both rest while the next test loads. A test that loads the CPU less than that (3DMark CPU Profile with few threads) is not found.
  - Only runs of the same benchmark program are compared; a run of another one is named and left out. Runs of the same benchmark are lined up at their first test by themselves in the summary, unless you chose the event or the shift yourself.
- Compare's tabs: **Up to 4 runs** and **Many runs** are the comparisons; **Shown sensors**, **Custom sensors** and **Limits**, after **Options**, decide what they show. The toolbar has only what can be used now: **Marker** and **Capture** are there while a live run is open (they are always on Home), **Combine** with two or more runs.
- **Many runs** (Compare, second tab): any number of runs in one table, for more than the four the graphs take. Choose a benchmark for all its runs, or choose runs on Recordings (search, Ctrl+A) and press **Compare**. Each row has the run's score, score per watt, average FPS and 1% low, and average temperature, power and clock of GPU and CPU over the benchmark, with the difference to the **baseline** (the oldest run until you pick another under **Compare every run with**): percent, and °C for temperatures. Click a heading to sort by it and put it on the chart. Tick up to four runs and press **Open graphs** for their graphs. Runs of different benchmarks can be in one table, but their scores and frame rates are not compared. **History** shows one benchmark over time instead.
- Each run has an **anchor**, the moment that counts as time 0. A capture starts at its benchmark start, so two Time Spy runs line up even if they were recorded weeks apart. Any event in the file can be the anchor, and **Shift** moves a run by seconds for fine alignment (up to a million seconds either way).
- **Side by side**: one column per run, run A on the left and B to its right (then C and D), each with its own lane of every graph, on the same time window and scales. **Overlay**: all runs in one graph, told apart by line style (A solid, B dashed, C dotted, D dash-dot).
- **Point at any graph** and the cursor moves in every graph and every run at the same time. Every graph shows a box next to the cursor with its own sensors' values at that moment (side by side, each column for its own run in a compact see-through box: colour and value, the legend names the colours), so all rows can be read at once. The graphs take the whole width; the **Table** button on the toolbar opens the values table in a drawer under them (closed at first, drag its top edge to resize; both remembered). **At the cursor** has one line per sensor: a column per run, and a column per run B to D with its difference to A (▲ higher, ▼ lower). **Click** pins the cursor, the **arrow keys** move it one sample at a time, and **Esc** or a right click frees it.
- **Visible range** switches the table to **Min / Avg / Max** per sensor, with a row per run and a "B vs A" row of differences (the average also in percent). It covers exactly the time shown in the graphs.
- **Mouse wheel** over a graph: up zooms in at the pointer, down zooms out, and the visible range follows. **Shift + wheel** scrolls the page. Dragging over a graph zooms to that range, a **right-button drag** moves in time, and a **double-click** shows everything.
- Quick ranges above the graphs: **Benchmark** (from the start to the end of the benchmark in every run), **5 min**, **30 min**, **2 h** and **All**.
- **Click a legend entry** to hide or show its line. Graphs show eight colours; more lines are grey and listed under **+N more**. **Click a graph's title** to fold it.
- **Export** (toolbar) has it all in one menu: the report (below), the graphs saved as a PNG with a line on top naming the runs or copied as a picture, and the results or the range table copied as plain text or a Markdown table or saved as CSV (UTF-8, Excel-safe). Right-click the results or the table for the same.
- **Run labels**: a run's label (from its notes) or the name it was kept under is shown next to its letter everywhere on Compare: results, graph lanes, the run legend of the overlay layout, the cursor tooltip, the tables and saved pictures.
- **Limits, energy and heat soak**: stretches where a run was held back are shaded on the graphs (red: thermal; amber: power, current or another limit). LibreHardwareMonitor has no throttle flags of its own, so for MetricLens recordings this comes from CPU and GPU temperatures at or above the thresholds in Compare, **Limits** (CPU 95 °C, GPU 83 °C, GPU hot spot and memory junction 100 °C); HWiNFO logs also bring their Yes/No limit flags (Thermal Throttling, Power Limit Exceeded, Performance Limit, PROCHOT). Each run's results add **At limit** (how long, and why), **Energy** (CPU package plus GPU power over the benchmark, in Wh) and **Heat soak** (how clock, power and temperature changed from the first to the last minute of the benchmark).
- **Visible range** also shows **P1** and **P99**, and **Above**: how long each sensor was above a value you type under the graph's title (per unit; 95 °C for temperatures at first; an empty box turns it off).
- **Replay**: the play button on the toolbar moves the cursor through the runs at 1×, 5×, 20× or 60× real time, with the values table following and the graphs scrolling on. Pause, **Esc** or a right click on a graph stops it.
- **Combine runs**: select several runs of one benchmark on the Recordings page, right-click and choose **Combine runs…** (or press **Combine** on Compare for the open runs). MetricLens lines the runs up at their benchmark start, puts them on one time step and averages every sensor over the runs that have a reading at each moment, over the time at least half of the runs cover. With three runs or more, a run whose benchmark average of CPU or GPU temperature, power or clock, or whose score, is more than 5 % from the median is marked as an **outlier** and left out until you tick it. **Stability** is the worst run divided by the best, like 3DMark's stress test (97 % or more passes): of the score when every run has one, else the average FPS, else the average CPU and GPU clock. **Open in Compare** shows the average as a run ("Average of N runs"), optionally with the min and max of the runs as two more runs; **Save to kept…** saves it as a recording in the kept folder. Saved averages are not counted as runs in History or Compare with previous run.
- **Export, Report…** (toolbar): the open runs side by side with the sensors you tick: names and labels, dates, benchmark, score, average and peak over each benchmark, and a small graph per sensor over the time shown. **Save PNG…** saves a picture, **Save HTML…** one web page with everything inside (graphs as SVG, no scripts, nothing loaded from the internet), **Save CSV…** its numbers with one column per run. To share a result, send one of these files: MetricLens uploads nothing.
- **Clear** (Compare's toolbar) takes every run off Compare at once. No recording is deleted.
- **Reopen last comparison** (Home and the empty Compare page) opens the runs of the last comparison again, lined up as they were.

### 4. You choose what is collected and what is shown
- **Collected** (Collector, Recorded sensors): which hardware to read, which sensor types are recorded automatically (temperatures, load, clocks, power, fans, fan control and levels by default), single sensors on or off, and how often to measure. **Use recommended** goes back to what a new installation records (every core included); it counts once you save. Changes take effect at the next poll and start a new session file.
- **Shown** (Compare, Shown sensors): **Recommended** (the default) picks package temperatures, GPU hot spot, total loads, package powers, fans, average clocks, frame rates and your custom sensors for each run you open, without a line for every core. A recording with 12 sensors or fewer is shown whole. Tick or untick any sensor to make it **My own choice**, which is remembered when you switch back to Recommended. This changes only the graphs, never what is recorded. A sensor has the same id in every recording, so it shows in every run that has it, and it keeps its colour when you switch others on or off.
- One graph per kind of hardware and sensor type: **CPU · Load**, **GPU · Temperatures**, **Drives · Load** and so on. CPU threads, GPU engines and drive activity are never mixed in one graph, legends use short names, and a graph never has two y axes.
- **How often to measure** (Collector, Recorded sensors): Light (every 2 s), Normal (1 s), Detailed (0.5 s) or Custom (250 ms to 60 s). The page shows about how much disk space a day takes with your sensors.
- Network "adapters" that are only filter layers of a real one (Npcap, WFP, QoS, Wi-Fi Direct) are not recorded, and they are hidden in older recordings.
- **Custom sensors** (Compare, Custom sensors): a name, a unit and an expression of two or more sensors with `+ - * /` and parentheses, such as `{/intelcpu/0/power/0} + {/gpu-nvidia/0/power/0}` for CPU + GPU power. Pick sensors from the list and press Insert. A custom sensor is computed for every run you open that has its sensors (no reading where one of them has none, or on a division by zero), with the id `/derived/custom/<name>`, so it compares across runs like any sensor. Recordings are not changed.

### 5. Where recordings go and how long they stay
- Recordings go to the standard folder or to a `MetricLens` folder at the top of another local drive (for example `D:\MetricLens`), chosen from a list of your drives. MetricLens creates that folder locked, so only administrators can change it: the collector runs with full system rights, and no other program may slip other files into its way. An existing folder that MetricLens did not make is refused.
- On the first start a short **setup** installs what MetricLens needs (the PawnIO driver and the collector service) and asks **where to keep the recordings** and **for how long**. From then on everything is automatic: recording starts with every start of Windows. **Run setup** (Collector, Status) shows it again. If something cannot be installed, the setup stays open and says what failed.
- Everyday recordings (sessions) are deleted after 30 days, and benchmark captures after 90 days. Both limits can be changed, and the oldest sessions also go once they take more than 4 GB together.
- **Keep** (right-click a recording) moves it into a `kept` folder under a name you choose, for example "Before repaste". Kept recordings are never deleted automatically, so you can compare against them months later. **Rename** and **Stop keeping** are on the same menu.
- A recording's notes and frame times (its side files) go with it: they are kept, renamed, moved and deleted together with it, and count toward the size limits.

### 6. Frame times
MetricLens can record the frame times of a game or benchmark during a capture with Intel's PresentMon (MIT license). PresentMon is not part of MetricLens: in Collector, Captures, press **Get PresentMon** once. MetricLens downloads exactly PresentMon 2.6.0 from its GitHub release into `%ProgramData%\MetricLens\tools\PresentMon-2.6.0\` (only administrators can change that folder), checks its size and SHA-256 against the values built into MetricLens, and only then puts it there. The collector checks the file again before every start and runs nothing else.
With **Record frame times during captures** on, every capture whose program is known gets frame times: benchmark captures (the program the rule matched), game captures, and manual captures (the Capture button then asks for the program, for example `game.exe`). Home and the end of the menu show how many frames were recorded.
- Graphs (group **Frames**): frame rate (FPS), average and slowest frame time per sample, display latency (ms).
- Results: average FPS = frames / seconds; **1% low** = the slowest 1% of the frames, their frame times averaged and turned into FPS (as CapFrameX counts it; at least one frame); **0.1% low** the same with 0.1%. Compare shows them with the difference to run A.
- Every frame is kept next to the capture in `<capture>.csv.frames.csv` (time since the capture start, frame time, display latency).
- The **Frame times** card on Compare shows the distribution of each run's frame times: percentiles (P99 = 99% of the frames were this fast or faster) or a histogram.

### 7. Hardware errors and alerts
- **Hardware errors**: Windows logs hardware errors that the CPU, memory or PCI Express corrected (or could not correct) as WHEA-Logger events in the System event log. An unstable undervolt or curve optimizer, tight memory timings or failing hardware often show up there first, sometimes without any crash. The collector watches for these events and writes each one into the recording at the moment Windows logged it, as `whea: <event id> <what>`. Event 19 means a corrected CPU core or cache error, 47 a corrected memory error, 17 a corrected PCI Express error, and 18 or 20 a fatal error, which Windows logs after the restart; those are added at the collector's next start (at most 50 from the last day). On the graphs they are solid red lines. The Compare page and the Recordings cards show how many a run had. Turn it off under Collector, Alerts.
- **Alerts**: Collector, Alerts lists the conditions the collector checks at every reading, for example CPU temperature above 95 °C for 10 s, GPU hot spot above 105 °C for 10 s, or any hardware error. "CPU temperature", "GPU temperature", "GPU hot spot", "CPU power" and "GPU power" find the right sensor on any PC; any other recorded sensor can be chosen too, with "below" for things like a fan that stops. When a rule fires, the recording gets a dashed amber `alert: ...` marker, and MetricLens's tray icon shows a Windows notification while MetricLens runs, with the window open or hidden in the tray. A rule fires again only after its "again after" time while the condition lasts. Notifications can be turned off on the same page.

### 8. Notes, tags, scores and History
- Right-click a run on Recordings and choose **Notes and score…** (or click the notes line on Compare, or the button on Home's latest benchmark). Give it a label ("CO -20"), tags, a note and its score. They are saved in a small file next to the recording (`<recording>.csv.meta.json`); the recording itself is never changed. MetricLens writes notes only in its own recordings folders (the data folder or a folder it created); for recordings in other folders they are shown read-only: move the recordings to change them.
- **Search** the Recordings page (Ctrl+F) by name, benchmark, label, note or tag. Every word must match, `#word` looks only at tags, and "quoted words" stay together.
- **Scores** are read by themselves where possible: 3DMark's score from the result 3DMark saves in `Documents\3DMark` during the capture, and the average FPS when PresentMon recorded the frames. Cinebench keeps no score file: type the score, or **Import from file…** a console log (`Cinebench.exe g_CinebenchCpuXTest=true > cb.txt`, which has a `CB <score>` line). An imported score never replaces one that is already there. **Score per watt** is the score divided by the average CPU + GPU power during the benchmark.
- **History** shows every run of one benchmark over time with its score (or average clocks when no run has a score), score per watt, temperatures and power, and your labels next to the points. Click a point or a row to open that run on Compare.

### 9. Stress test and in-game overlay
- The **Stress test** page runs a CPU stress test for 5, 10, 30 or 60 minutes and records it as a capture named "Stress <tool> <n> min". **y-cruncher** (Alexander J. Yee, free for non-commercial use): press **Get y-cruncher** once; MetricLens downloads the pinned v0.8.7.9547b zip, checks it and every program in it, and keeps it in `%ProgramData%\MetricLens\tools\`. **Cinebench**: choose your installed `Cinebench.exe`. MetricLens runs as administrator, so it starts Cinebench only from a folder only administrators can change (Program Files); a Cinebench in Downloads is refused with a message. The test program opens its own window. **Stop** ends it (and everything it started) at once; it also ends when the time is up or MetricLens quits. Quitting MetricLens during a test asks whether to stop it.
- **In-game overlay** (Settings, In-game overlay): MetricLens writes one line (for example `MetricLens  CPU 72°C 88 W  GPU 65°C 220 W  144 FPS`) into RivaTuner Statistics Server's on-screen display about once a second. RTSS must be installed and running (it comes with MSI Afterburner). Choose the values; the frame rate is there while a capture records frame times. The line is removed when you switch it off or quit MetricLens. The viewer does this (it runs in your session; the collector service cannot reach RTSS), and it writes only into RTSS's own shared memory; the page says why when it cannot.

### 10. Looks, languages and help
- **Appearance** (Settings, App): **Dark** (the default, like RogControl), **Light**, or **Follow Windows** (Windows' app mode, Settings > Personalization > Colors; MetricLens switches when it changes). Once a version has more languages than English, a language list shows here too. A change applies at once: the window is made again, with the open runs. Numbers, dates and times always use Windows' regional format.
- **Getting started**: Home shows a checklist while something is missing (service installed and running, PawnIO, CPU temperature, recordings folder, a first capture), each with its next step as a button.
- **Copy diagnostics** (Settings, When something is wrong) puts versions, states, folders with their free space and the end of both logs on the clipboard for a bug report. It includes folder paths, which may contain your user name.
- **Keyboard**: Ctrl+1 to Ctrl+6 open the places in the menu's order (Home, Results, Compare, Stress test, Collector, Settings), F9 starts or stops a capture, M or Ctrl+M adds a marker, Ctrl+F finds a setting (on Recordings, a recording), Ctrl+O opens log files, F1 lists all shortcuts. Keys without Ctrl are left alone while you type in a box or pick from a list.

### Works next to RogControl
Both programs read the hardware through LibreHardwareMonitor and the PawnIO driver. They can run at the same time: they share the driver and take turns through LibreHardwareMonitor's global locks. MetricLens only reads sensors and never writes to the hardware.

**RogControl settings in captures.** RogControl can publish its current settings in `%ProgramData%\RogControl\state.json`. When a capture starts and that file was updated in the last 10 minutes, MetricLens writes RogControl's profile, power mode, fan mode, GPU mode, curve optimizer, CPU boost and power limits into the capture as `# rog.<field>,<value>` lines, and Compare and the Recordings cards show them as a "RogControl" line. Turn it off in Collector, Captures. The file format for RogControl:
- Folder `%ProgramData%\RogControl`, created with a protected access list: owner Administrators; SYSTEM and Administrators full control; Users read and execute; nothing inherited from ProgramData. MetricLens refuses the file when anyone but Administrators, SYSTEM or TrustedInstaller may change it or its folder, because its values end up in recordings every user can read.
- RogControl (elevated) writes the whole file to `state.json.tmp` in that folder and moves it over `state.json`. No links or second names (hard links); under 64 KB. Written when a value changes and at least every 5 minutes while RogControl runs. A file older than 10 minutes, or more than 2 minutes in the future, is ignored.
- UTF-8 JSON, one object; names are matched without case and unknown fields are ignored:
```json
{
  "version": 1,
  "updated": "2026-12-17T19:30:00Z",
  "profile": "Performance",
  "powerMode": "Turbo",
  "fanMode": "Turbo",
  "gpuMode": "Ultimate",
  "curveOptimizer": [-20, -20, -15, -15, -10, -10, -10, -10],
  "cpuBoost": true,
  "cpuPowerLimitW": 65,
  "gpuPowerLimitW": 80
}
```
- `updated` (required): ISO 8601 time of the last write, best in UTC with `Z` or an offset (a time without an offset counts as UTC). `version` is reserved (1). `curveOptimizer` is one number for all cores or an array with one number per core (an array with the same value everywhere is shown as that value). `cpuBoost` is written as on or off; the power limits are watts. Values may be strings, numbers, booleans, or an array of numbers (curve optimizer only); anything else leaves the field out. Each value is cut to 64 characters (an array to 64 entries); commas, quotes, semicolons and control characters become spaces; nesting deeper than 4 levels makes the whole file invalid.

### Logs it reads
| Format | Notes |
|---|---|
| MetricLens sessions and captures | Sensor ids, events, crash state. A last line cut off by a crash is left out. |
| [RogControl](https://github.com/RileyRean/RogControl) statistics recordings | Game and heavy-work changes become start and end markers, so RogControl's automatic game recordings line up too. |
| HWiNFO CSV logs | `Date,Time` columns, `Name [unit]` headers, ANSI text, footer lines skipped, Yes/No as 1/0. |
| Any CSV | The first column is a time (or seconds, or a time of day that may pass midnight), with units in headers as `Name [unit]` or `Name (unit)`. Semicolon files (`sep=;` or a semicolon header) may use decimal commas. |

Recordings are plain CSV and also open in Excel.

## Translating MetricLens
Every text of the viewer is in `src/MetricLens/lang/template.json`. To add a language:
1. Copy `template.json` to `src/MetricLens/lang/<code>.json` (`de.json`, `fr.json`, `pt-BR.json`: the code is the Windows culture name or its two-letter language; Windows' display language de-DE or de-AT picks `de`).
2. Put the language's own name in `"@language"` (shown in the list, for example "Deutsch") and the translations in the values. An empty value shows the English text, so a file can be partial. Keep `{0}`, `{1}` ... (the tests check this), `\n` line breaks, and the `|*.csv` parts of file-dialog filters (`"CSV file (*.csv)|*.csv"`: translate only the first part). The `@about` entry may be dropped.
3. Build. The file is embedded by itself (`lang\*.json`), and the tests check that it has no unknown keys and the same placeholders. Nothing else to register.

Some keys are parts of sentences joined with values or other parts; they start with a space, a comma or a semicolon (`" (over the benchmark)"`): keep that. Short keys like `"Benchmark"` or `"All"` appear in several places, and one translation serves all of them. Texts made by the collector or MetricLens's core (recording events, chart group titles, limit reasons, collector notices, the HTML report) and the diagnostics text stay English for now.

## Requirements
- Windows 10 or 11, 64-bit. .NET is included in the download, so there is nothing to install first.
- The **PawnIO** driver, the same one RogControl uses. LibreHardwareMonitor reads the CPU's registers and the motherboard's sensor chip through it, so CPU temperatures, core clocks, CPU power and motherboard fans and voltages need it. GPU, load, battery and drive sensors don't. If PawnIO is missing, the setup installs it with winget (or run `winget install namazso.PawnIO`). The collector notices a new install within a minute, reopens the sensors and starts a new session file, so no restart is needed. If RogControl is already set up, PawnIO is already there.
- Administrator rights. The service runs as SYSTEM, and the viewer asks for administrator rights so it can control the service and save its settings.
- Optional, downloaded only when you ask: **PresentMon 2.6.0** for frame times (**Get PresentMon**) and **y-cruncher v0.8.7.9547b** for the stress test (**Get y-cruncher**). MetricLens accepts only these exact versions: their sizes and SHA-256 are built into MetricLens and checked before they are put in place and again before every start.
- Optional, installed by you: **RivaTuner Statistics Server** (with MSI Afterburner) for the in-game overlay, **Cinebench** in Program Files for the stress test, **3DMark** for automatic scores, **RogControl** for its settings in captures.

## Installing
`MetricLens-Setup.exe` works like RogControl's setup:
- It always installs to `C:\Program Files\MetricLens`, because only administrators can change files there, and adds a Start menu entry, an optional desktop icon and an entry in Windows' Installed apps.
- If MetricLens is open, it asks you to quit it first. A collector service that is already there is stopped so its recording closes properly, and runs again with the new files. A copy you unzipped to that folder is replaced; settings and recordings stay.
- The PawnIO driver and the collector service are set up by MetricLens itself at its first start.
- Uninstalling removes the program, the service and **Start with Windows**, and asks before it deletes `%ProgramData%\MetricLens` (settings, recordings, logs). Recordings on another drive and PawnIO stay.

Later versions come through [Updates](#updates) inside MetricLens; running a newer setup works too. `MetricLens.zip` holds the same files without the setup: unzip it to `C:\Program Files\MetricLens`.

## Run the collector without installing it
To try the collector without installing the service, run `MetricLens.Collector.exe` in an administrator terminal. It collects until you press Ctrl+C.

## Updates
MetricLens looks for a new release on GitHub once a day (or weekly, or never: Settings, **Updates**). When one is out, an **Update to v…** button appears at the top of the window. The updater works like RogControl's:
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
| `<recordings folder>\kept\` | Recordings you keep, under the names you gave them. Never deleted automatically. Saved averages of runs go here too. |
| `<recording>.csv.meta.json` | Notes, label, tags and score of a run, next to its recording. |
| `<capture>.csv.frames.csv` | Every frame of a capture with frame times, next to it. |
| `%ProgramData%\MetricLens\tools\` | PresentMon and y-cruncher, when you downloaded them (`tools\download\` while a download is checked). Only administrators can change it. |
| `%ProgramData%\RogControl\state.json` | Written by RogControl, read by the collector when a capture starts. |
| `%ProgramData%\MetricLens\settings.json` | What the collector records and where (written by the Collector pages), including alert rules, games, frame times and RogControl. |
| `%ProgramData%\MetricLens\sensors.json` | Every sensor the collector found, with its last value. |
| `%ProgramData%\MetricLens\found-games.json` | Games the collector noticed by their load. |
| `%ProgramData%\MetricLens\state.json`, `collector.log` | Collector status (with the latest alerts and hardware errors for notifications) and log. |
| `%ProgramData%\MetricLens\users\<account id>\viewer.json`, `viewer.log` | The viewer's choices (shown sensors, colours, layout, startup and tray, notifications, overlay, analysis thresholds, custom sensors, theme and language, the last comparison) and its log. Before 0.2 these were in `%APPDATA%\MetricLens`; the choices are taken over once. |
| Task Scheduler, `MetricLens viewer <account id>` | Only with **Start with Windows**: starts `MetricLensStart.exe` at your sign-in, which starts MetricLens. |

Recordings go to the folder chosen in the setup (`%ProgramData%\MetricLens` unless you pick another), in `sessions`, `captures` and `kept`. Sessions are deleted after 30 days (or earlier when they take more than 4 GB together), captures after 90 days (or earlier when they take more than 2 GB together; captures you keep until you delete them never are), and kept recordings never. All of this can be changed under **Collector**, **Storage**, which can also move the existing recordings to a new folder.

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

Newer lines, which older versions of MetricLens simply ignore:
- Events `whea: <id> <description>[, <component>][ (logged HH:mm)]` for a hardware error, and `whea: <n> more hardware errors not listed (too many at once)` (counted as n). Events `alert: <rule> (<value> <unit>)` or `alert: Hardware error (WHEA): <whea text>` when an alert fired.
- `# source,game` in a game capture. `# rog.profile`, `# rog.powerMode`, `# rog.fanMode`, `# rog.gpuMode`, `# rog.curveOptimizer`, `# rog.cpuBoost`, `# rog.cpuPowerLimitW`, `# rog.gpuPowerLimitW` with RogControl's settings at the capture start (a value starting with `-` is stored as `'-20`, like any formula-like text).
- `# frames,<file name>` at the start of a capture that records frame times, and at its end, after the samples, `# frames.count`, `# frames.avg_fps`, `# frames.low1`, `# frames.low01`, `# frames.latency_avg_ms` and `# frames.source` (`PresentMon 2.6.0`). Metadata lines may come anywhere in the file.
- The frames side file `<capture>.csv.frames.csv`: the line `# MetricLens frames,1`, the header `t_s,frametime_ms,latency_ms,input_latency_ms`, then one line per frame (seconds since the capture started, frame time, display latency and input latency in ms, the last two empty when unknown; files made before 0.3.0 have no input latency). Its frame series in the recording use ids `/derived/frames/fps`, `/derived/frames/frametime_avg`, `/derived/frames/frametime_max`, `/derived/frames/latency_avg` and `/derived/frames/input_latency_avg`.
- `# kind,aggregate`, `# aggregate,<runs>` and `# sources,<file names separated by ;>` mark an average of runs saved by Combine runs.
- The notes side file `<recording>.csv.meta.json`: JSON with `Label`, `Note`, `Tags`, `Score`, `ScoreUnit` and `ScoreSource` (`manual`, `3dmark`, `cinebench`, `presentmon` or `aggregate`). The recording itself is never changed for notes.

## Building
```bash
dotnet build MetricLens.sln
```
```bash
dotnet test tests/MetricLens.Tests
```
`MetricLensStart.exe`, the small native program that **Start with Windows** runs, is C (`src/MetricLensStart/start.c`) and is built with Visual Studio's C compiler in GitHub Actions: `cl /O1 /MT /DUNICODE /D_UNICODE start.c /link /SUBSYSTEM:WINDOWS`.

The Windows projects also build on Linux and macOS (`EnableWindowsTargeting`), and the tests run anywhere. Release builds come from GitHub Actions: publishing a release (or running the workflow with a tag) attaches `MetricLens-Setup.exe` (Inno Setup, `installer/MetricLens.iss`, installed and uninstalled once on the build machine), `MetricLens.zip` and their SHA-256 files. The in-app updater uses the zip.
