<div align="center">

<img src="assets/logo-256.png" width="96" alt="MetricLens logo">

# MetricLens

**Record your PC while it runs benchmarks and games, then see exactly what your tweak changed.**

Temperatures, clocks, power, fans and FPS. Recorded by themselves, compared side by side.

[**Download**](https://github.com/RileyRean/MetricLens/releases/latest) · [First steps](#first-steps) · [How it works](#how-it-works) · [FAQ](#faq) · [Full guide](docs/GUIDE.md)

Windows 10 and 11, 64-bit · Intel and AMD CPUs · NVIDIA, AMD and Intel GPUs · GPL-3.0

</div>

![Two Cinebench runs side by side: the same moment in both, with each run's values next to the cursor](docs/images/compare-graphs.png)

<sub>All pictures on this page show made-up sample data. They are taken from the real app by its Windows build.</sub>

> [!NOTE]
> MetricLens is a young project. Its author runs it all day on their own PC, where everything works, including the recording service, the sensor driver and the frame times. Other PCs have other hardware, so if something looks wrong on yours, please [open an issue](https://github.com/RileyRean/MetricLens/issues).

## Why MetricLens?

You repaste your laptop, undervolt the GPU or install a new driver. Was it worth it?

A benchmark score alone does not tell you. Maybe the score went up by 2 %, but did the CPU also run 6 °C cooler? Did it hold its clock to the end, or only for the first minute? To find out you would have to start a logging tool before every run, remember which file was which, and line the graphs up by hand.

MetricLens does that part for you:

1. **It is always recording**, so you never forget to press a button.
2. **It notices when a benchmark or game starts** and saves that run on its own.
3. **It lines two runs up** and shows the difference in numbers.

## What it looks like

### Home: what is happening now, and your latest result
The large bar is green while MetricLens is recording. Below it are the live values, your hardware and your latest benchmark.

![Home, with the green Recording bar, live CPU and GPU values, the PC's hardware and the latest benchmark](docs/images/home.png)

### Results: every run, saved for you
Each benchmark or game becomes a card with its score, temperatures and power. **vs previous** compares it with the run before it.

![The Recordings page with a card for each benchmark run](docs/images/recordings.png)

### Compare, Summary: the difference in words
For benchmarks with several tests, such as 3DMark, **Summary** finds each test in both runs and says what changed: *4.4 % faster, GPU 5 °C cooler, GPU draws 13 W less*.

![The summary of two 3DMark runs, test by test](docs/images/compare-summary.png)

### Compare, Many runs: when two are not enough
Tried ten settings? Put all the runs in one table. Every number shows its difference to one run you pick under **Compare every run with**, the **baseline**. Click a heading to sort by it and see it on the chart.

![24 runs of one benchmark in a table, sorted by average FPS, with a chart above](docs/images/many-runs.png)

### History: one benchmark over time
See whether your PC got faster, or slowly hotter, over the months.

![The score and score per watt of three Cinebench runs over time](docs/images/history.png)

### And there is more

| | |
|---|---|
| <img src="docs/images/stress-test.png" alt="The stress test page while y-cruncher runs"> | **Stress test**<br>Load the CPU for 5 to 60 minutes and record it, to check cooling and stability. |
| <img src="docs/images/light.png" alt="Home in the light theme"> | **Light and dark**<br>Choose one, or let it follow Windows. |
| <img src="docs/images/tray-panel.png" width="300" alt="The tray panel with live values and buttons"> | **Tray panel**<br>Click the tray icon for the live values and to start a capture. |

Also inside: alerts when something gets too hot, hardware errors marked on the graphs, an in-game overlay, averages of several runs, notes and tags, and reports you can send to a friend. The [full guide](docs/GUIDE.md) covers all of it.

## First steps

### Install
1. Download `MetricLens-Setup.exe` from the [latest release](https://github.com/RileyRean/MetricLens/releases/latest) and run it. Windows may warn about it ([why?](#windows-warns-me-about-the-download-is-that-normal)).
2. It installs MetricLens to `C:\Program Files\MetricLens` ([why there?](#why-does-it-have-to-be-in-program-files)), with a Start menu entry and, if you want, a desktop icon.
3. MetricLens starts. Press **Set up**: it installs the sensor driver (PawnIO) and the recording service, and asks where to keep the recordings and for how long.

Home should now show a green **Recording** bar. .NET is included, so there is nothing else to install.

### Your first comparison
1. **Run a benchmark**, for example Cinebench or 3DMark. You do not have to press anything in MetricLens.
2. **Change one thing**: the fan profile, an undervolt, the thermal paste, a driver.
3. **Run the same benchmark again.**
4. Wait a minute after it ends (MetricLens records the cool-down too), then open **Home** and press **Compare with previous run**.
5. The older run is **A** on the left, the new one is **B** on the right. The small numbers next to B are its difference to A: ▲ is higher, ▼ is lower.
6. Scroll down and **point at any graph**. Every graph shows its values at that same moment, in both runs.

> [!TIP]
> Give each run a name while you still remember what you changed: **Notes and score…** on Home, or right-click the run in Results. "Undervolt -75 mV" says more than a date.

### Which page do I need?

| I want to... | Go to |
|---|---|
| see what my last tweak did | **Home**, Compare with previous run |
| compare any two to four runs | **Results**: click the runs, then **Compare** |
| get a short answer instead of graphs | **Compare**, then **Summary** at the top |
| see which of many settings was best | **Compare**, **Many runs** |
| see one benchmark over months | **Results**, **History** |
| record something MetricLens does not notice | **Home**, **Start capture** (or F9) |
| keep a run forever | **Results**: its **…** button, **Keep…** |
| find a setting | press **Ctrl+F** |

## How it works

MetricLens has two parts. The **collector** is a small Windows service that does the recording. The **window** is what you see; it only reads the recordings and can be closed at any time.

```mermaid
flowchart LR
    S["Sensors<br>CPU, GPU, fans, power"] --> C["Collector<br>starts with Windows"]
    F["Frame times<br>PresentMon, optional"] --> C
    C -->|all the time| E["Session<br>everyday recording"]
    C -->|benchmark or game starts| K["Capture<br>one run, with the minute<br>before and after"]
    E --> W["MetricLens window<br>Results, Compare, History"]
    K --> W
```

- **Why a service?** It starts before you sign in and does not need the window. So a run is recorded even if you forgot about MetricLens.
- **Why the minute before and after?** You see how warm the PC was at the start and how fast it cools down. That often explains why two runs differ.
- **Why do the runs line up?** Each capture marks the moment the benchmark started, and Compare uses it as time 0. Runs from different months still start together.
- **What if the PC crashes?** Readings are written as they happen and forced to the disk every 2 seconds. A blue screen loses about the last 2 seconds, so you can see what the PC was doing right before it.
- **What are the files?** Plain CSV. They open in Excel, and no other program is needed to read them.

### Words you will meet

| Word | Meaning |
|---|---|
| **Session** | The everyday recording, from one start of Windows. Deleted after 30 days unless you change that. |
| **Capture** or **run** | One benchmark or game, saved on its own. Deleted after 90 days unless you change that. |
| **Kept** | A run you chose to keep. Never deleted automatically. |
| **A, B, C, D** | The runs open on Compare. The others are compared with A. |
| **Baseline** | The same idea in Many runs: the run all others are compared with. |
| **1% low** | The FPS of the slowest 1 % of frames. A low number means stutter, even when the average is high. |

## FAQ

**Getting started:**
[Keep the window open?](#do-i-have-to-keep-the-window-open) · [Why Program Files?](#why-does-it-have-to-be-in-program-files) · [Why administrator?](#why-does-it-ask-for-administrator-rights) · [Windows warns me](#windows-warns-me-about-the-download-is-that-normal)
**Something is missing:**
[My run](#my-benchmark-or-game-was-not-saved-why) · [CPU temperature](#why-is-there-no-cpu-temperature) · [FPS](#why-is-there-no-fps) · [Score](#why-is-there-no-score)
**Comparing:**
[Pick A and B](#how-do-i-choose-which-run-is-a-and-which-is-b) · [Is it real?](#how-do-i-know-a-difference-is-real) · [Test by test](#summary-does-not-find-the-tests-why)
**Safety and space:**
[Does it change my PC?](#does-metriclens-change-anything-on-my-hardware) · [Privacy](#does-it-send-my-data-anywhere) · [Anti-cheat](#is-it-safe-with-anti-cheat) · [Disk space](#how-much-disk-space-does-it-take) · [Remove it](#how-do-i-remove-it)

#### Do I have to keep the window open?
No. The collector records on its own from every start of Windows. The in-game overlay, notifications and the tray icon do need MetricLens to run, but it can stay hidden in the tray.

#### Why does it have to be in Program Files?
The recording service runs with full system rights. If its files were in Downloads, any program could replace them and get those rights too. Only administrators can change Program Files, so MetricLens refuses to install the service from a folder that others can change.

#### Why does it ask for administrator rights?
To control the service and save its settings.

#### Windows warns me about the download. Is that normal?
It can happen: MetricLens is not signed with a paid certificate, so Windows does not know its publisher. Choose **More info**, **Run anyway**. Download it only from [this page's releases](https://github.com/RileyRean/MetricLens/releases). Each one comes with a SHA-256 file to check the download against, and the source is all here.

#### My benchmark or game was not saved. Why?
- **It is still finishing.** A capture ends one minute after the benchmark does.
- **It was very short.** Runs under 10 seconds are left out.
- **MetricLens does not know the program.** It knows 3DMark, PCMark, Cinebench, Geekbench, Unigine, FurMark, OCCT, Prime95, y-cruncher and Corona. Add others under **Collector**, **Captures**.
- **MetricLens does not know the game yet.** Games in the usual Steam, Epic, GOG, Xbox, Riot, Ubisoft, EA, Origin, Battle.net, Rockstar and Tarkov folders are captured however light they are. A game anywhere else is noticed once it uses 40 % of the GPU or 25 % of the processor for a minute, and remembered from then on. A light game in an unusual folder has to be added by name or folder on the same page.

**Start capture** (F9) records anything, until you stop it.

#### Why is there no CPU temperature?
The PawnIO driver is missing. Home shows an **Install PawnIO** button then. GPU values and loads work without it.

#### Why is there no FPS?
Frame times come from Intel's PresentMon, which is a separate download. Press **Get PresentMon** once under **Collector**, **Captures**. Runs recorded before that have no FPS.

#### Why is there no score?
3DMark's score is read from the result it saves in your Documents folder. Cinebench saves none, so type it in under **Notes and score…**.

#### How do I choose which run is A and which is B?
Click the name on top of a side and pick a run from the list. Picking the run that is on the other side swaps the two.

#### How do I know a difference is real?
Two runs of the same benchmark are never exactly equal, so a difference of 1 % may mean nothing. Change one thing at a time, start with the PC about equally warm, and do three runs of each. Then select the three in Results, right-click and choose **Combine runs…**: it averages them and points out a run that does not fit.

#### Summary does not find the tests. Why?
Benchmarks do not tell other programs when a test starts, so MetricLens works it out from the CPU and GPU load. A test that loads the PC only a little is not found, for example 3DMark CPU Profile with few threads. This part has only been checked with made-up runs so far. **Graphs**, next to Summary, always shows the full graphs.

#### Does MetricLens change anything on my hardware?
No. It only reads sensors. It does not set clocks, voltages, fans or power limits.

#### Does it send my data anywhere?
No. Recordings stay on your PC, and there is no account. MetricLens contacts GitHub to look for updates, which you can turn off under **Settings**, **Updates**. It also goes online when you let it download PawnIO, PresentMon or y-cruncher.

#### Is it safe with anti-cheat?
MetricLens does not put any code into games. PresentMon reads frame times from Windows, and the overlay is drawn by RivaTuner Statistics Server, not by MetricLens. Every anti-cheat has its own rules though, and it has not been tested with them, so check your game's rules if you are unsure.

#### How much disk space does it take?
Usually tens of megabytes a day. **Collector**, **Recorded sensors** shows an estimate for your PC. Old recordings are deleted by themselves: sessions after 30 days or above 4 GB, captures after 90 days or above 2 GB. You can change all of these under **Collector**, **Storage**.

#### Can it open logs from other programs?
Yes: HWiNFO logs, [RogControl](https://github.com/RileyRean/RogControl) recordings and most CSV files that have a time column. Drop the file on the window.

#### Do I need RogControl or an ASUS laptop?
No. MetricLens works on its own. If you do use RogControl, its profile and power settings are saved with each capture, once RogControl publishes them.

#### How do I send a comparison to a friend?
On Compare, choose **Export**, then **Report…**, and save it as a picture, a web page or CSV. It is one file, and nothing is uploaded.

#### How do I remove it?
1. Quit MetricLens from the tray icon.
2. In Windows, open **Settings**, **Apps**, **Installed apps** and uninstall **MetricLens**. The recording service goes too.
3. It asks whether to delete your settings and recordings as well. Recordings on another drive you chose always stay: delete that folder yourself if you do not want them.

If MetricLens is not in that list, you unzipped it yourself: run `MetricLens-Setup.exe` once, then uninstall it.

PawnIO stays installed because other tools may use it. You can remove it in Windows' list of installed apps.

#### Something is wrong. How do I report it?
Under **Settings**, **When something is wrong**, press **Copy diagnostics** and paste it into a [new issue](https://github.com/RileyRean/MetricLens/issues). It contains folder paths, which may include your Windows user name, so read it first.

## More

- [**Full guide**](docs/GUIDE.md): every page and setting, the file format, and how updates work
- [**Changes**](CHANGES.md): what is new in each version
- [**Building and translating**](docs/GUIDE.md#building): `dotnet build MetricLens.sln`, with .NET 10
- [**Credits**](CREDITS.md): the projects MetricLens is built on, first of all [RogControl](https://github.com/RileyRean/RogControl) and [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)

MetricLens was called BenchLens in its first test builds. Recordings from those builds still open.

## License
GPL-3.0-or-later. See [LICENSE](LICENSE).
