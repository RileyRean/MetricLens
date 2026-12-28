# Changes

What changed in each version, newest first. The text of a version can be copied into its GitHub release.

## Unreleased

### Games are noticed more easily
- **Light games are captured too.** A game from a known game folder counts as soon as it draws on the graphics card, however little it uses. Before, the whole GPU had to be at 60 % for a minute. The idea is RogControl's: where a game is installed is enough. Launcher services in those folders draw nothing, so they do not count.
- **More folders are known**: Origin, more of Ubisoft's, Escape from Tarkov (`Battlestate Games`), and the Battle.net games, which are installed straight into Program Files (Diablo, Overwatch, World of Warcraft, Hearthstone, StarCraft and others).
- **Games anywhere else are noticed by their load**: a program that uses 40 % of the GPU or 25 % of the processor for a minute is captured and remembered. From then on it is captured as soon as it runs. **Collector, Captures, Games found by their load** lists them, with a **Not a game** button. The limits can be changed there, or the whole thing switched off.
- Browsers, video players, recording, video and 3D programs, developer tools and Windows itself never count. The processor counts only for a program that also draws, so compilers and archivers do not.
- A game's capture ends when it closes or draws nothing for a minute, no longer when the GPU load drops. Another game or a benchmark started right after it gets a capture of its own, and something light in the background does not hide a game that works hard.
- Your own game folders and exceptions stay; the new defaults are added to them once. The GPU limit now starts at 40 % instead of 60 %, and lower limits set for light games go up to 40 % for a minute, because they now count for every program on the PC.
- Not tried in a real game yet.

### Recommended sensors
- **Compare, Shown sensors** has a choice: **Recommended** or **My own choice**. Recommended shows what most people compare: package temperatures, total loads, power, fans and average clocks, without a line for every core. It is picked again for each run you open, also from another PC. Tick or untick any sensor to make your own choice; it is remembered while Recommended is on. New installations start with Recommended; who already used MetricLens keeps the sensors shown so far until they choose it. It replaces **Essentials**.
- **Collector, Recorded sensors** has **Use recommended**, which goes back to the sensors and hardware a new installation records. Every core is still recorded, so nothing is missing when you want to look closer. It counts once you save; until then, Discard brings your own choice back.
- **Fixed**: on Intel CPUs, Essentials also picked every core's temperature and its distance to the limit. Recommended leaves them out, together with Windows' virtual memory and a second average core clock that repeats the first.

## 6.0.1

### Compare
- **No more stutter with many cores**: with the graphs of many CPU cores in view, moving the mouse and scrolling stuttered, because every line was painted again for each frame. The lines are now painted once and kept until they change. Every core is still recorded and shown. On the build machine with two runs of 24 cores, a frame while scrolling went from about 700 to 25 ms, and while moving the mouse from about 125 to 25 ms; not measured on a real PC yet.
- **Clear**: a button on Compare's toolbar that takes every run off at once. No recording is deleted, and **Reopen last comparison** brings them back; only an average you did not save is lost.

### An installer
- Releases now have **`MetricLens-Setup.exe`**, made like RogControl's. It installs MetricLens to `C:\Program Files\MetricLens`, with a Start menu entry, an optional desktop icon and an uninstaller. It asks you to quit a running MetricLens first, and the collector service is stopped for the new files and started again. Settings and recordings are kept. The zip stays, and in-app updates still use it.
- Uninstalling removes the collector service and **Start with Windows** too, and asks before it deletes your settings and recordings.
- The messages about an unsafe program folder point to the installer.

## 0.6.0

### Easier to use, from a review of every page
Checked with the pictures the build takes of each page, not on a real PC yet.
- **Compare's tabs are in two groups**: the comparisons (**Up to 4 runs**, before: Graphs, and **Many runs**), then **Options** for what they show (Shown sensors, Custom sensors, Limits).
- **Many runs** says what it is for and what to do, in three steps. The run all others are compared with is a list above the table, **Compare every run with**, instead of a column of round buttons at the far right, and its row says "baseline". The chart explains its dots and its dashed line. Without runs, the page says so in its middle, not only at its bottom edge.
- **Compare's toolbar shows only what can be used now**: nothing about graphs before a run is open, Combine from two runs on, and Marker and Capture only with a live run (they belong to the recording, and are always on Home). **Manual** is now called **Graphs**, next to **Summary**.
- **Compare without runs** explains itself in three short steps.
- **Recordings**: every recording has a **…** button with what only a right-click offered before: notes and score, keep, rename, show in folder, delete.
- **Limits** and **Alerts** each say what the other one is for, and Shown sensors says where to turn on a sensor that was not recorded.
- **Copy diagnostics** is only in Settings, When something is wrong, no longer in Getting started on Home. The language list is hidden while English is the only language.
- **Fixed**: with no sensor chosen, Compare pointed to a "Sensors tab on the left" that no longer exists. In a small window, Many runs' headings broke "points" in two.

### A README for newcomers
- The README now shows the app in pictures (made-up sample data), says why it exists and how it works, and has first steps, a list of which page does what, and an FAQ. The detailed description of every page, setting and file moved to [docs/GUIDE.md](docs/GUIDE.md).

### Fixed
- **Graphs**: after the window changed its size, a pinned cursor stayed at its old place on some graphs until you moved it. It now stays at its moment.

### Compare two runs test by test
- **Choose the run on each side**: click the name on top of a side of Compare and pick any recording for it. More runs of the same benchmark come first, and there is a search. Picking the run of another side swaps the two, so you decide what is A and what is B. With one run open, the other side offers **Choose run B**.
- **Test by test**: MetricLens finds the tests inside a benchmark run (3DMark's Graphics test 1, Graphics test 2 and CPU test, and the demo or combined test where there is one) and compares the runs test by test: frame rate, clocks, temperatures and power, with a sentence on what changed. It reads the tests from the GPU's and CPU's load and power; checked with made-up runs only, not with a real 3DMark recording yet.
- **Lined up by themselves**: in the summary, runs of the same benchmark start their first test at the same moment, also when one of them took longer to load. Click a test to see it on the graphs with the runs lined up there. A run you lined up yourself stays as it is until you click a test.
- **Manual or Summary**: a choice on Compare's toolbar, remembered. **Manual** (at first) shows the graphs and lines nothing up for you; **Summary** shows the results and the test by test summary without the graphs.
- With **Summary** chosen, the test by test numbers are in the report too, and can be copied or saved from the Export menu.

### Compare many runs
- **Compare, Many runs**: any number of runs in one table, 20 or 200. Each run is a row with its score, frame rate, temperatures, power and clocks, and the difference to one run you pick as the **baseline** (the oldest at first).
- Click a heading to sort by it and see that number of every run on the chart above the table.
- Tick up to four runs and press **Open graphs** to see them on Compare. Graphs stay at four runs, because more do not fit on a screen.
- On Recordings, **Compare** now works with more than four chosen runs too: they open in this table. Copy it as text or Markdown, or save it as CSV, from its Export menu.

### The new window
The window is rebuilt after RogControl's new look: fewer places, plainer words, and every setting where it belongs. Checked with the pictures the build takes of each page, not on a real PC yet.

### New look
- **Six places instead of nineteen menu items**: Home, Results, Compare, Stress test, Collector and Settings, with tabs inside. Everything the recording service does is under Collector, everything about the graphs under Compare, and only the window's own choices under Settings.
- **What moved**: Recordings and History are in Results. Sensors is Compare, Shown sensors; Custom sensors and Analysis (now **Limits**) are in Compare too. Measuring is part of Collector, Recorded sensors. Benchmarks is Collector, Captures. Hardware errors moved to Collector, Alerts. Appearance and Startup are together in Settings, App. The log, the data folder and Copy diagnostics are in Settings, When something is wrong.
- **RogControl's colours, font and controls**: calm greys on which only states have colour, larger text (Barlow, shipped with MetricLens), switches for on and off, and icons in the menu. The light theme has matching colours.
- **Home** says in large letters and one colour what the collector does (green, orange or grey), with the buttons that make sense then: capture, marker, start recording, setup.
- **Find a setting** (Ctrl+F, on top of every page) finds every page and setting, opens it and marks it.
- **Changes bar**: collector settings you changed are listed at the bottom, old value and new, with Save and Discard. It says what is wrong when a value cannot be used. Before, one Save button was always on and nothing showed what it would save. Changes not saved yet now also survive a change of theme or language, and Run setup asks before it drops them.
- **Tray panel**: a click on the tray icon opens a small panel with the state, the live CPU and GPU values, capture, marker, pause and Open MetricLens. The menu on a right-click stays.
- **Record switch** at the end of the menu pauses and resumes recording from the window.
- **Shorter texts**: each card has one short line; the details are under "How it works". The lists of programs and folders are folded until you need them. The service card shows only the buttons that can be used.
- **Compare's toolbar is shorter**: Report, Copy and Save image are one **Export** menu. Buttons that cannot be used now are hidden instead of grey (Start or Stop of the stress test, Install update).
- Shortcuts: Ctrl+1 to Ctrl+6 open the six places.

## 0.5.0

- **Light theme**: the text on blue buttons and chosen options is white again; it was dark on blue and hard to read.
- **Recordings**: on a narrow window the Open button was cut off the result cards. It is now under the button that compares with the previous run (**vs previous**). The search box no longer cuts its hint and keeps its width.
- **Graphs**: marker texts are drawn over the lines on a small plate, so a busy line no longer hides them, and a hardware error is labelled "Hardware error" (point at it for the details). The values boxes let less of the lines through.
- **Compare**: on a narrow window the toolbar wraps group by group, so Play stays next to its speeds. The Frame times card no longer touches the results above it.
- **Reopen last comparison** opens all its runs again after you closed them one by one; before, only the last one was left.
- **Sensors** and **Recorded sensors**: a group with only some sensors ticked shows a dash, and the arrows that open a group can be seen.
- **Keyboard**: buttons, options, tick boxes, lists of choices and the menu show a ring when reached with Tab, and fold-outs can be opened from the keyboard.
- Text boxes have the same height, rounded corners and clearer borders as the other controls. The empty space at the end of some cards is gone, and so is the white square between two scroll bars.
- **Combine runs** says so when it keeps outliers ticked because too few runs would be left.

## 0.4.0

Fixes from a full review of the code. None of them has been tried on a real PC yet.

### Results
- **Combine runs works**: since it was added it always ended with "Not combined: The calling thread cannot access this object", so no average could be opened or saved. The outlier threshold also takes "2.5" where Windows writes "2,5", and saving a long average no longer waits for the disk at every row.
- **The first run you choose is A**: runs opened together (Compare with previous, a last comparison, several files) took their places in the order they finished loading, so a smaller file could become A. They now keep the order you chose.
- **Intel CPUs get their core clocks**: the average and the fastest core clock were only worked out for AMD's sensor names.
- When two benchmarks overlap in one capture, each ends at its own end marker, not at the first one.
- A custom sensor no longer takes the place of the real sensor in a run's results (fan speed, for example).
- Temperatures logged in °F (HWiNFO) are compared with the limits in °F, instead of counting as too hot all the time.
- **History** lists new runs each time you open it; before, a benchmark run while MetricLens was open only showed after a restart.
- The scales of graphs with small changes (a voltage, for example) no longer show the same number on several lines. Copying or saving a picture of very many graphs works.

### Stress test
- **Quit during a stress test** asks whether to stop it, instead of waiting up to an hour for it to end.
- When Cinebench could not be started again, the test never ended: its capture ran on and MetricLens could not be closed. It now ends properly, and a test that fails to start takes its capture with it.

### Collector
- **A hardware error that crashes the PC is recorded even when it is the first one ever**; before, only PCs with an earlier recorded error looked back after a crash.
- state.json and settings.json are on the disk before they replace the old file, so a power cut cannot leave an empty one.
- A mistake in a hand-edited settings.json no longer switches a running collector to the default settings: it keeps the ones in use, says so, and tries again every minute.
- When a drive or another device stops answering, its sensors show a gap instead of repeating their last values.
- The message about a session file that could not be created goes away once one can.
- With "Save a capture whenever one of these programs runs" off, a benchmark that stays open no longer keeps a game's capture running.
- PresentMon's frame start times are understood in seconds and in milliseconds. A capture that starts right after the collector no longer risks losing its frame times to the clean-up of the last run.

### Window and settings
- A theme or language chosen while MetricLens is busy is used once the work has finished, as the message says.
- Searching on Recordings unticks the runs it hides, so Delete and Compare only act on runs you can see.
- Quit waits for the setup to finish moving recordings. **Install PawnIO** can be pressed again after a failure. The tray icon no longer says "recording paused" after recording was resumed in Settings.
- Downloads (updates, PresentMon, y-cruncher) end with an error when the server sends nothing for a minute, instead of hanging. An update installed while the collector was still starting starts it again.
- A closed window's runs no longer stay in memory after a change of theme or language.

## 0.3.0

Released 20 Dec 2026.

### Compare
- **Side by side** now puts the runs next to each other: run A in the left column, run B to its right (then C and D), each with its own lane of every graph, on the same time window and the same scales.
- **Values at the cursor in every graph**: pointing at any graph shows, next to the cursor, the values at that moment in every graph on the page (each row its own sensors), not only in the graph under the mouse. Side by side, each column shows its own run's values; markers' texts still show only in the graph under the mouse.

- **Graphs at full width**: the values table moved from the right side into a drawer under the graphs, opened with the new **Table** button (closed at first; drag its top edge to set the height, which is remembered). Its Visible range columns (Min, P1, Avg, P99, Max) no longer run off to the right.
- Side by side, each lane's values box is compact (colour and value), see-through and kept inside the plot.
- Replay: stopping clears the status line, the speed buttons follow the speed, and the button says Pause while playing.
- Double-click on a graph no longer leaves the cursor pinned; Enter in an unchanged Shift box no longer rounds the shift.
- Play, Report, Copy and Save image wait for a run; Marker waits for the collector; the mouse hints in the status bar show only on Compare.

### Other pages
- A score typed as "12.5" or "12,5" reads as 12.5 in every language; "1.234,5" is refused as unclear. The unit in "Score and unit" can be typed again.
- Changing the theme or language keeps the page you were on instead of jumping to Compare.
- Combine never leaves fewer than two runs ticked, and says so when stability needs two.
- Getting started rows say what to do; Home shows one Run setup button; cut card titles and buttons on Recordings show in full or as a tooltip; History captions no longer cover the axis; disabled check boxes look disabled; icon buttons have names for screen readers.
- Closed windows no longer keep reading live files, a running stress test is kept through a theme change, and deleting recordings checks the folder again at that moment.

### Collector
- The collector polls on a steady clock: a clock set back no longer stalls recording, and sleep or daylight saving no longer counts toward a benchmark's length, alert durations or the post-roll.
- After an error the service exits with a failure, so Windows restarts it; sensors that cannot be opened at the start are tried again every minute instead of stopping the service.
- Hardware errors (WHEA) are still recorded after the System event log was cleared.
- "Collector running" is judged in UTC (no false "running" for an hour after daylight saving ends); a capture that fails to start leaves no frames file behind; PresentMon's checked files stay held while it runs.

### Frame times
- **Input latency** (PresentMon 2.x's AllInputToPhotonLatency, or ClickToPhotonLatency): how long from a keyboard or mouse input until its frame is on the screen. A new **Input latency (average)** graph in the **Frames** group, an **Input latency** row next to **Latency** in Compare, and a fourth column in the frames side file (older side files still load). PresentMon 1.x has no such column.

## 0.2.0

Released 17 Dec 2026 (it also holds what v0.1.1 released: the UI pictures in CI).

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

### Frame times and FPS
- **Frame times** with Intel's PresentMon: captures of a known program (the program a benchmark rule matched, or the program you name when you start a capture by hand) can record every frame. **Frame rate**, average and slowest **frame time** and **display latency** appear as graphs in a new **Frames** group, and the capture gets its average FPS, 1% low, 0.1% low and frame count.
- Settings, Benchmarks: **Record frame times during captures (PresentMon)**, with PresentMon's state and a **Get PresentMon** button. PresentMon is not shipped with MetricLens: the button downloads exactly PresentMon 2.6.0 and checks its size and SHA-256 before it is put in place.
- Every frame is kept next to its capture in `<capture>.csv.frames.csv`. It is kept, renamed, moved and deleted together with its capture.
- Compare: **Avg FPS**, **1% low**, **0.1% low** and **Latency** rows in the runs' results (with the difference to run A), and a **Frame times** card with each run's frame time distribution as a percentile curve or a histogram. The header and the card always show the same numbers.
- The title bar pill shows "frame times of game.exe: N frames" while such a capture runs.

### Why a run went badly: hardware errors, limits, alerts
- **Hardware errors**: the collector watches the Windows System log for WHEA-Logger events (corrected and fatal CPU, cache, memory and PCI Express errors). Each one becomes a red marker in the session and in a running capture ("whea: 19 Corrected hardware error, Processor Core"). Errors logged while the collector was stopped, such as a fatal error logged at the boot after a crash, are added at its next start (at most 50 from the last day). On by default: Settings, Collector, **Watch for hardware errors**. Waiting for the event log no longer holds up the collector.
- The Compare page and the Recordings cards show a red "N hardware errors" count and "N alerts" for each run.
- **Alerts** (new Settings section): rules such as "CPU temperature above 95 °C for 10 s" are checked at every reading. When one fires, the recording gets an orange marker and the tray icon shows a Windows notification, also while the window is hidden. Rules can be added, changed, switched off and removed, and notifications turned off. Default rules: CPU temperature above 95 °C for 10 s (on), GPU hot spot above 105 °C for 10 s (on), GPU temperature above 87 °C for 30 s (off), any hardware error (on, at most one notification a minute). A rule fires again only after its "again after" time (300 s by default).
- **Limit bands**: the graphs shade where a run was held back, red for thermal limits and amber for power, current or other limits. They come from limit flags where the log has them (HWiNFO's Thermal Throttling, Power Limit Exceeded, Performance Limit, PROCHOT ...) and from CPU and GPU temperatures at or above a threshold (CPU 95 °C, GPU 83 °C, GPU hot spot and memory junction 100 °C).
- New Settings section **Analysis** (App): the three temperature thresholds, and switches for limit flags and for temperatures. Saved for you at once.
- Graph markers: hardware errors are solid red lines and alerts dashed amber lines, so they stand apart from start, end and note markers. Pointing at a marker shows its full text in the cursor tooltip.

### Notes, tags and scores
- **Notes and score** for every run: right-click a recording, click the notes line or the Score row on Compare, or use the button on Home's latest benchmark. A label ("CO -20"), tags, a note and the benchmark's score with its unit. They are saved next to the recording in `<recording>.csv.meta.json`; the recording itself is never changed.
- Notes and scores are written only in recordings folders MetricLens can protect (the data folder, or a folder MetricLens made and locked). For recordings in any other folder they are shown read-only, with a hint to move the recordings (Settings, Storage).
- Recordings cards show the label, #tags and the start of the note, and the score in big numbers with its score per watt.
- **Search** on the Recordings page (Ctrl+F): name, benchmark, label, note and tags. Every word must match; `#word` looks only at tags; "quoted words" stay together; Esc clears.
- Scores are imported by themselves: a 3DMark capture gets its score from the result 3DMark saves in Documents\3DMark during the run, and a capture with frame times gets its average FPS. **Import from file…** in the notes window reads a `.3dmark-result`, an exported 3DMark XML or a Cinebench console log (`CB 1234.56`). An imported score never replaces one that is already there.
- **Score per watt** (the score over the average CPU + GPU power during the benchmark) next to every score: cards, Home, Compare (with % against run A) and History.
- Runs show their label (or the name a kept recording was given) next to their letter everywhere on Compare: results, graph lanes, a run legend in the overlay layout, the cursor tooltip, the values tables and saved pictures.

### History, combine and reports
- New page **History** (Analyze): pick a benchmark and see every run over time: score (or the average CPU and GPU clock when no run has a score), score per watt, average CPU and GPU temperature and power, with labels and tags next to the points. Click a point or a row to open that run on Compare.
- **Combine runs**: select several runs of the same benchmark on Recordings, right-click, **Combine runs…** (or **Combine** on Compare for the open runs) and get one averaged run. Runs are lined up at their benchmark start and averaged per sensor; their min and max can open as two more runs.
- **Outliers** are marked (with three runs or more: a benchmark average of CPU or GPU temperature, power or clock, or the score, more than 5 % from the median; the threshold can be changed) and left out of the average until ticked.
- **Stability**: worst run over best run in percent, as in 3DMark's stress test (97 % passes): of the score, the average FPS, or the average CPU and GPU clock.
- The average opens on Compare as "Average of N runs" and can be saved into the kept folder as a recording of its own. Saved averages do not count as runs in History, **Compare with previous run** or automatic scores.
- **Report…** (Compare toolbar): the open runs side by side with the sensors you tick: names, labels, dates, benchmark, score, average and peak, and a small graph of each sensor. Saved as a PNG picture, as one HTML file that opens in any browser (no scripts, nothing loaded from elsewhere), or as a CSV file of its numbers (one column per run) for a spreadsheet. These files are how results are shared: MetricLens uploads nothing.
- **Reopen last comparison** on Home and on the empty Compare page brings back the runs of the last comparison, lined up as they were.

### Analysis in Compare
- New result rows for each run: **At limit** ("1 m 20 s (thermal)", or "none"), **Energy** ("12.4 Wh (CPU 8.1, GPU 4.3)": CPU package and GPU power over the benchmark) and **Heat soak** (first against last minute of the benchmark for clock, power and temperature: "−180 MHz, −12 W, +4 °C"). Tooltips give the details.
- The **Visible range** table adds **P1** and **P99** next to Min / Avg / Max, and an **Above** column: how long each sensor was above a value you type under the graph's title (per unit; 95 °C for temperatures at first).
- **Copy** in the toolbar (next to Save image): copy the graphs as a picture, or the results or the range table as text or a Markdown table, or save them as CSV. Right-click the results or the table for the same.
- Saved and copied pictures of the graphs get a line on top naming the runs.
- **Replay**: a play button and speed 1×, 5×, 20× or 60× on the Compare toolbar. The cursor moves through the runs, the values table follows and the graphs scroll on. Pause, Esc or a right click stops it.
- **Custom sensors** (new Settings section, App): sums, differences, ratios and products of sensors, such as CPU + GPU power or clock per watt. They are computed for every run you open and show like any sensor. Recordings are not changed.
- The Compare toolbar wraps on narrow windows instead of being cut off.

### Games, RogControl and stress tests
- **Game captures**: games are captured like benchmarks (on by default, Settings, Benchmarks, **Game captures**). A game you list by name is captured as soon as it runs. A program from a game folder (Steam, Epic Games, GOG, XboxGames, Riot, Ubisoft, EA, Battle.net, Rockstar) counts when it started shortly before the GPU load stayed at or above 60 % for 60 s, and its capture ends when the GPU load stays below that for 60 s, or when it closes. The capture is named after the game's folder. Launchers, crash reporters, anti-cheat programs, installers and launcher background services are ignored.
- **RogControl settings in each capture**: when RogControl publishes its state file, each capture records the profile, power mode, fan mode, GPU mode, curve optimizer, CPU boost and power limits it was made with. They show as a "RogControl" line on Compare and on the Recordings cards. Can be turned off in Settings, Benchmarks.
- New page **Stress test** (Analyze): run y-cruncher's stress test or your installed Cinebench for 5, 10, 30 or 60 minutes, recorded as a capture named "Stress <tool> <n> min". y-cruncher is downloaded on request (**Get y-cruncher**) and checked like PresentMon. Stop ends the test and everything it started at once; it also ends when the time is up or MetricLens quits.

### Overlay
- New Settings section **Overlay**: show live CPU and GPU temperature, power and load, and the frame rate while frame times are recorded, in games through RivaTuner Statistics Server's on-screen display (RTSS must be running). The line is removed when you switch it off or quit MetricLens. The section says why when RTSS cannot be used.

### Appearance and languages
- New Settings section **Appearance** (App): **Dark**, **Light** or **Follow Windows**. Every page, the graphs, title bar, menu, cards, menus, tooltips and dialogs follow it. In the light theme the series keep their colours in darker steps. Follow Windows switches when Windows changes.
- **Language**: Windows' display language (when MetricLens has it), English, or any built-in language. MetricLens ships in English for now, and every text of the viewer is ready for translation (`lang/template.json`). Numbers, dates and times keep following Windows' regional format.
- A change of theme or language makes the window again at once, with the open runs and their alignment, and a live run follows again.

### Quality of life: diagnostics, checklist, search, shortcuts
- **Copy diagnostics** (Settings, Collector, and Home's checklist) puts versions, Windows, the service and collector state, PawnIO, sensor counts, the folders with their free space and the end of both logs on the clipboard, for a bug report.
- Home shows a **Getting started** checklist while something is missing (service installed and running, PawnIO, CPU temperature, recordings folder, a first capture), each with its next step as a button. It hides itself when all is done, or with Hide.
- **Settings search**: a search bar on top of the settings page (Ctrl+F) finds any setting by its text or tooltip, scrolls to it and highlights it; Enter goes to the next hit.
- **Keyboard shortcuts**: Ctrl+1 to Ctrl+7 for the pages in the menu's order (Home, Compare, Recordings, History, Sensors, Stress test, Settings), F9 starts or stops a capture, M or Ctrl+M adds a marker, Ctrl+F searches, F1 lists them all. Keys without Ctrl are left alone while you type in a box or pick from a list.
- Deleting a recording deletes its notes and frame times too; Keep, Rename, Stop keeping and moving the recordings folder move them along. The clean-up counts them toward the size limits, and the disk estimate in Settings mentions frame times.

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
- **PresentMon and y-cruncher** are pinned: MetricLens downloads only one version of each from its GitHub release, checks size and SHA-256 (for y-cruncher, of every program and DLL in it) before anything is put in place, and checks the files again before every start. They live in `%ProgramData%\MetricLens\tools`, which only administrators can change; an existing tools folder is checked, never changed. The programs are held open while they run and are started in a job that ends them with MetricLens.
- **Cinebench** for the stress test is only started from a folder only administrators can change (such as Program Files); one in Downloads is refused with a message.
- **RogControl's state file** is read only when it is a plain file with one name, at most 64 KB, written in the last 10 minutes, and only administrators, SYSTEM or TrustedInstaller can change it and its folder. Its values end up in recordings every user can read.
- **Notes and frame-time files** are written, moved and deleted only in recordings folders MetricLens protects, never through a link or a second name of a file. A `sessions`, `captures` or `kept` folder that is a link is no longer listed.
- The **RTSS overlay** writes only into RTSS's own shared memory (RTSS running from a folder only administrators can change, or memory owned by administrators or SYSTEM), and only when all of it is usable.
- **Score files** (3DMark results, Cinebench logs) are only read: plain files, size limits for the file and what it unpacks to, and XML without DTDs. They are never opened with another program.
- The **HTML report** has no scripts and loads nothing from elsewhere; every text in it is escaped.
- **Custom sensors** are worked out by MetricLens's own small calculator (sensors, numbers, + - * / and parentheses, with size limits); nothing in them is run as code.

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
