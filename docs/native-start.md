# Native Start in Daybreak 3.14

Start in Command Centre and the independent shell shares two Win32 child windows. One draws the categories and the other draws the visible results. The shell also uses the result surface in Installed apps. The menu follows the existing theme, display and taskbar placement. No settings migration or Explorer changes are involved.

## How it works

- [StartSurface](../Views/StartSurface.cs) lays out rows in logical units. It uses the same rectangles for keyboard focus, scrolling, pointer actions and [Windows UI Automation](../Views/StartPeer.cs). A stale automation command cannot launch a replacement result.
- [StartDisplay](../Views/StartDisplay.cs) hosts a non-activating Win32 child. [StartCanvas](../Views/StartCanvas.cs) draws text and icons using GDI. The renderer has a back buffer for each visible surface and a reusable icon bitmap. Hiding or closing a surface releases its DCs, fonts and bitmaps. The shell creates tool menus on demand.
- App icons use the existing bounded local catalogue worker. Leaving the viewport cancels queued reads. High contrast or a failed native draw uses the same layout with WPF drawing.
- WPF still runs the desktop, the Start window or popup, keyboard and pointer routing, text editing, file and workspace controls, dialogs and the conversation reader. Opening Start alone no longer builds that reader. The search providers, private display rules and launch checks are unchanged.

**Task Manager → Resources → Daybreak memory** shows estimated active Start bitmap storage and the peak for the process. This estimate assumes four bytes per pixel. It excludes fonts, driver memory and the shared icon cache. Do not add it to private RAM. Check that it returns to zero after closing all Start windows and the shell app picker. The CLR, WPF and system libraries can retain memory after controls are released.

## 3.14 compared with 3.13

Private RAM in MiB, median of five fresh x64 Release processes per desktop and version, using .NET 9 on the same Windows machine at 125% scale. The order alternated each round. Both builds had the Direct2D taskbar running before the menu opened.

| Desktop | Phase | 3.13 | 3.14 | Reduction |
| --- | --- | ---: | ---: | ---: |
| Command Centre | Start open | 54.18 | 51.35 | 2.83 |
| Command Centre | After closing | 40.47 | 37.51 | 2.96 |
| Independent shell | Start open | 41.25 | 37.55 | 3.70 |
| Independent shell | After closing | 34.63 | 33.01 | 1.62 |

WPF visual counts fell from 435 to 100 in Command Centre and 355 to 45 in the shell. With the menu open, estimated managed heap fell from 3.40 to 2.49 MiB and 3.49 to 2.85 MiB respectively. Cumulative managed allocations fell by about 2.6 MiB in each test. These measures overlap with process memory. The remaining visuals include the search editor, its scrolling and input support, window actions, footers, status panels and the two lightweight native hosts.

These measurements cover synthetic menu hosts. They cannot predict a complete desktop’s working set or isolate the WPF runtime from the CLR, fonts, native libraries and caches. The shell varied more between launches. Open-menu private RAM ranged from 40.9 to 49.1 MiB in 3.13 and from 34.8 to 38.7 MiB in 3.14. A separate 55-cycle opening, resizing and closing test in each host returned to zero live Start buffers after each close and showed stable GDI object counts. A longer session is needed to assess memory stability.

## Reproduce the comparison

Run these commands from the repository root on Windows. Use the same SDK, display scale and environment for both builds.

```powershell
dotnet build Daybreak.csproj -c Release -p:StartBenchmark=true -o obj/start-bench
./obj/start-bench/StartBenchmark.exe command
./obj/start-bench/StartBenchmark.exe shell
```

For 3.13, copy [the benchmark](../scripts/StartBenchmark.cs) and the two `StartBenchmark` project sections to a separate checkout at `v3.13.0`. Omit the `NATIVE_START` constant there. Each run uses a fresh process with the same offscreen Direct2D bar. Command Centre gets 180 fictional apps. The shell uses its windowed tool catalogue. Only the menu content goes into the offscreen test window. Neither desktop starts its normal services, searches real files or launches applications.

The benchmark reports private working set (`ram`), private commit, total working set, managed heap and cumulative allocations in bytes. Each sample allows two seconds for startup work, forces a managed collection in the benchmark only and waits a further 150 ms. The visual count covers the WPF menu subtree, including its hosts. It excludes native handles and pixels. For functional testing, set `START_EXERCISE=1` in the test process. Leave it unset for comparisons so the extra actions do not affect the close sample.
