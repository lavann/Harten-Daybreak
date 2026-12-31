# Daybreak 3.13 taskbar

The visible bar is drawn on a Win32 child window using Direct2D for shapes and icons and DirectWrite for text. It runs inside the desktop process. Command Centre and the independent desktop use the [same renderer](../Views/NativeTaskbar.cs) for primary and additional taskbars.

In 3.13 the bar has one input and drawing surface without any visual children. The [surface](../Views/TaskbarSurface.cs) gives each command a rectangle. Drawing, hit tests, keyboard focus, drag insertion points and popup placement all use those same bounds. [UI Automation peers](../Views/BarPeer.cs) expose button names, screen coordinates, focus, scrolling and invocation without creating hidden controls.

WPF still hosts the top-level window and the single input surface. Start, previews and context menus are separate popups. The WPF compatibility renderer draws the same lightweight items directly, including during high contrast or graphics failures. The desktop keeps one copy of its existing window inventory.

Right-click the taskbar and toggle **Use Direct2D taskbars**. The setting affects all Daybreak bars. Command Centre saves the choice locally. It lasts for the current session in the independent shell. Setting `DAYBREAK_TASKBAR=wpf` before starting Daybreak selects the compatibility path for that launch. **Task Manager → Resources → Daybreak memory** shows the renderer and number of cached icons. When auto-hide collapses the bar the native drawing target, icons and text formats are released. The reveal strip still uses the existing Windows placement and recovery checks.

## 3.13 compared with 3.12

Both builds used Direct2D. Each row compares five fresh processes per version, starting with 3.12 and alternating the order of the pair on each round. The same machine ran the 60 samples. The amounts below are medians of process private RAM. Changes use unrounded readings.

| Desktop | App slots | 3.12 (MiB) | 3.13 (MiB) | Saved (MiB) | Reduction in cumulative managed allocations |
| --- | ---: | ---: | ---: | ---: | ---: |
| Command Centre | 4 | 38.20 | 36.82 | 1.39 | 18.5% |
| Command Centre | 16 | 39.18 | 37.16 | 2.02 | 20.7% |
| Command Centre | 64 | 39.95 | 37.29 | 2.66 | 34.8% |
| Independent shell | 4 | 39.77 | 37.80 | 1.96 | 17.3% |
| Independent shell | 16 | 39.90 | 37.52 | 2.39 | 19.6% |
| Independent shell | 64 | 42.31 | 37.52 | 4.79 | 27.2% |

With 16 slots the median private commit also fell, from 79.61 to 77.56 MiB in Command Centre and from 79.24 to 78.03 MiB in the shell. Allocation counts include temporary objects. They cannot be added to the private RAM savings.

Use the benchmark in each tag's own checkout. The 3.13 fixture detaches the new single surface in place of the previous panel. Both create fictional windows with fallback icons, without opening other applications. Results vary across runs, so compare versions within this table.

## Historical 3.12 comparison

The results below are process private RAM in MiB. Each cell is the median of three fresh processes in an offscreen Windows x64 fixture. The columns compare 3.11, the new native path, and 3.12 using the lighter controls and deferred menus with WPF rendering.

| Desktop | Sample apps | 3.11 WPF | 3.12 Direct2D | 3.12 WPF |
| --- | ---: | ---: | ---: | ---: |
| Command Centre | 4 | 33.29 | 38.41 | 33.09 |
| Command Centre | 16 | 33.86 | 38.89 | 32.95 |
| Command Centre | 64 | 39.80 | 41.02 | 34.20 |
| Independent shell | 4 | 34.79 | 39.87 | 33.66 |
| Independent shell | 16 | 36.76 | 41.32 | 34.82 |
| Independent shell | 64 | 42.66 | 42.52 | 35.89 |

Direct2D carries an upfront graphics cost. In these tests the 3.12 WPF option used the least private RAM. With 64 app slots, cumulative managed allocations during startup fell from 7.67 to 6.00 MiB for the Command Centre Direct2D path and from 13.62 to 8.91 MiB in the shell. Allocations include objects later reclaimed. They do not measure resident memory.

### Reproduce

Run from the source checkout on Windows with a .NET SDK. Use a fresh process for each measurement and alternate the order of runs. The fixture never registers a Windows appbar, launches applications or takes over the shell.

```powershell
dotnet build Daybreak.csproj -c Release -p:TaskbarBenchmark=true -o obj/taskbar-bench
./obj/taskbar-bench/TaskbarBenchmark.exe command 16
./obj/taskbar-bench/TaskbarBenchmark.exe shell 16
```

Repeat with `DAYBREAK_TASKBAR=wpf` set for the test process. For the historical 3.11 reference, use a separate checkout at v3.11.0, copy the [3.12 benchmark](https://github.com/lavann/Harten-Daybreak/blob/v3.12.0/scripts/TaskbarBenchmark.cs) and add the same two taskbar benchmark project sections without the `DIRECT_TASKBAR` constant.

The comparison used .NET 9 builds, a 1,440 DIP bar, 125% Windows scaling, the Harten theme, fictional window records and fallback app icons. It samples after initial layout, a warm-up and a test-only garbage collection. The benchmark measures a visible bar outside the monitor area. It excludes normal desktop widgets, Codex, appbar registration, the guard, the costs of real applications, GPU memory and real-world interaction latency. Use the live profiler to inspect your own session.
