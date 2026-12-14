# Credits

MetricLens is licensed under the GNU General Public License v3.0 or later (see [LICENSE](LICENSE)).

| Project | Author | License | What MetricLens uses from it |
|---|---|---|---|
| [RogControl](https://github.com/RileyRean/RogControl) | RileyRean | GPL-3.0-or-later | The statistics chart (drawing, gaps, per-pixel min/max for dense data, nice grid steps), the crash-safe CSV recording idea and its `sep=,` line, the CSV splitter, the card UI kit and the dark WPF styles, the default list of benchmark programs, and the format of RogControl recordings, which MetricLens can open. |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | LibreHardwareMonitor contributors | MPL-2.0 | Reads every sensor (NuGet package `LibreHardwareMonitorLib`, shipped as a DLL). |
| [PawnIO](https://pawnio.eu) | namazso | (driver, installed separately) | Gives LibreHardwareMonitor access to the CPU's registers and the motherboard's sensor chip for temperatures, clocks, power, board fans and voltages. Not shipped with MetricLens; installed with winget (`namazso.PawnIO`) the way RogControl does it. |
| [.NET](https://github.com/dotnet/runtime), Microsoft.Extensions.Hosting.WindowsServices | Microsoft | MIT | Runtime, WPF and the Windows service host. |

The series colours are the dark steps of the reference palette from Anthropic's data-visualisation guidance, checked for colour-blind separation on the dark card colour.
