# Window updates and search performance in Daybreak 3.5

## Window tracking

[Command Centre](../Views/WindowSwitching.cs) and the [independent desktop](../Views/ShellInstalled.cs) share a [Windows event listener](../Services/WindowSignals.cs) and a [refresh scheduler](../Views/WindowWatch.cs). The scheduler batches changes for 30 ms from the first signal. If something changes during a scan, it schedules one follow-up. An unchanged list keeps the existing taskbar buttons and icons.

A safety check runs every 30 seconds. If any required listener fails to register, the partial subscription is released and the view falls back to one-second polling. A failed inventory also requests an early retry. The current desktop and process identity are still checked before any action. No event can switch or close a window on its own. Hiding the last app list or shutting down removes its listeners. App events do not change the separate taskbar recovery or keyboard heartbeats.

The approach is similar to [WinRust's event batching](https://github.com/HuhDept/WinRust/blob/v0.9.0/plugins/topbar/src/events.rs#L78-L146) and its [periodic safety check](https://github.com/HuhDept/WinRust/blob/v0.9.0/plugins/topbar/src/bar_timer.rs#L210-L250). The timings below measure Daybreak only. A full WinRust desktop was not installed.

## Measurements on Windows 11

The [opt-in benchmark](../scripts/WindowBenchmark.cs) runs both inventory paths side by side on a Windows desktop, with title reads disabled. The independent capture uses the same routines as the replacement shell while Explorer remains active. Both paths use the real event listener, enumeration, grouping and icon cache. A second process shows and hides a non-activating offscreen window 20 times. Timing starts when the harness sends the instruction to the test process and ends when the new window list reflects the change. It includes initial fixture setup on the first show. It excludes final UI layout, painting and screen composition.

### One-minute observation followed by 40 transitions

| Capture path | Scans before fixture | Median | 95th percentile | First and slowest |
| --- | ---: | ---: | ---: | ---: |
| Command Centre | 2 | 36.20 ms | 64.91 ms | 438.67 ms |
| Independent | 2 | 33.94 ms | 55.41 ms | 436.79 ms |

Both paths detected all 40 changes. The first show was slower than the rest. The test cannot isolate the share of this cost attributable to the child window itself. In a separate offscreen Command Centre exercise, 1,000 requests during the initial scan resulted in one follow-up scan and one changed list overall.

### Ten-minute observation followed by 40 transitions

| Capture path | Scans before fixture | Median | 95th percentile | First and slowest |
| --- | ---: | ---: | ---: | ---: |
| Command Centre | 26 | 34.24 ms | 43.35 ms | 375.83 ms |
| Independent | 25 | 32.71 ms | 42.14 ms | 374.06 ms |

Cumulative scan counts at each minute were 5, 10, 12, 14, 16, 18, 20, 22, 24 and 26 for Command Centre, and 5, 9, 11, 13, 15, 17, 19, 21, 23 and 25 for independent capture. Both paths detected all 40 changes. Other desktop activity was allowed during the observation period. We did not run a WinRust shell latency test.

An instrumented copy of the original 3.4.7 Command Centre loop made 18 scans in a separate minute with a fixed sidebar, title reads disabled and no synthetic activity. Comparing that with the ten-minute average of 2.6 scans per minute suggests **86% fewer scans**. This estimate uses different observation windows. The equivalent reduction for independent capture is **96%** relative to the old nominal one-second schedule, which would give 600 opportunities in ten minutes. That second baseline is a schedule calculation, not a measured run of the old shell.

For comparison, [3.4.7 Command Centre](https://github.com/lavann/Harten-Daybreak/blob/v3.4.7/Views/WindowSwitching.cs#L135-L182) checked the foreground every 400 ms and normally scanned after at least three seconds of inactivity. Its [independent shell](https://github.com/lavann/Harten-Daybreak/blob/v3.4.7/Views/ShellInstalled.cs#L24-L70) scheduled a scan every second. Actual activity, visible panels and time spent scanning affect these counts. Fewer scans do not imply a proportionate reduction in total CPU use or RAM.

### Repeat the check

Use a Windows desktop with the .NET desktop SDK and a fresh output folder. The benchmark build has a different entry point and is excluded from normal builds. It does not install a shell or change the Windows taskbar.

```powershell
dotnet build Daybreak.csproj -c Release -p:WindowBenchmark=true --artifacts-path ./artifacts/window-bench
./artifacts/window-bench/bin/Daybreak/release/WindowBenchmark.exe --ten-minutes
```

Omit `--ten-minutes` for a one-minute observation. Avoid interacting with other apps if you want a quiet comparison. To measure your actual session, open **Performance** and compare the window scan and change counters over the same period. The display shows the duration of the last scan and list update, which excludes waiting for the batch.

## Search comparison with WinRust v0.9.0

Three paired runs used 100,000 synthetic paths with the [same comparison procedure](search-comparison.md#reproduce) as the earlier benchmark. We used the local .NET 9 Release build with the Rust matcher required, and the isolated [WinRust v0.9.0 search core](https://github.com/HuhDept/WinRust/tree/b2ee254914cfebaad4c1947e008626592fca28b8/plugins/rust-search). Both engines returned up to 100 ranked results. For each engine, the cells show the median of three per-run medians and the median of three per-run 95th percentiles, in milliseconds. Lower is faster. The last column divides WinRust's median by Daybreak Rust's median.

| Query | Matches | Daybreak standard | Daybreak Rust | WinRust core | Ratio |
| --- | ---: | ---: | ---: | ---: | ---: |
| `budget` | 25,000 | 8.425 / 10.632 | 0.565 / 0.700 | 1.823 / 2.136 | 3.23× |
| `report annual` | 12,500 | 4.194 / 5.131 | 1.024 / 1.329 | 1.825 / 2.055 | 1.78× |
| `checklist` | 12,500 | 6.848 / 7.350 | 0.678 / 0.819 | 1.775 / 1.909 | 2.62× |
| `98765` | 1 | 2.254 / 2.901 | 0.295 / 0.390 | 0.984 / 1.120 | 3.34× |
| `quartz` | 0 | 2.264 / 2.677 | 0.287 / 0.370 | 0.997 / 1.198 | 3.47× |
| PDF extension | 20,000 | 7.533 / 8.118 | 0.798 / 1.237 | 1.679 / 2.024 | 2.10× |

In-memory index preparation took 81.579 ms for Daybreak standard, 16.037 ms for Daybreak Rust and 6.023 ms for WinRust. WinRust prepared the index 2.66× faster. Daybreak's Rust path had the lower median on all six shared queries. Its additional managed index allocation was about 13.70 MiB. This excludes the application, native library and original file records.

The harness also checked three fuzzy queries. Daybreak returned 25,000 hits each for `budegt` and `bdgt`, and 12,500 for `apr`. The tested literal WinRust query returned zero. These have different results and are excluded from speed ratios.

[All 81 measurements](search-measurements-3.5.csv) include five warm-ups and 21 timed queries per case per run. The engines prepare different structures, rank differently and materialise results differently. Neither timing includes disk traversal or typing delay. The search matcher is unchanged in this release. Differences from prior runs should not be attributed to the window changes.
