# Desktop recovery memory in Daybreak 3.11

The [Windows preview run](https://github.com/lavann/Harten-Daybreak/actions/runs/52855308630) compared the previously shipped managed recovery code with the Rust helpers. The taskbar runs beside Explorer on the Windows x64 build runner. The sign-in shell runs on a separate Windows 11 Arm64 guest using the x64 package. Compare each pair on its own machine. Only one of these helpers usually runs on a PC.

| Recovery process | Private RAM (MiB) | Private commit (MiB) | Working set (MiB) |
| --- | ---: | ---: | ---: |
| Taskbar guard · managed | 9.72 | 14.25 | 51.04 |
| Taskbar guard · Rust | 0.82 | 1.23 | 7.02 |
| Shell supervisor · managed | 17.15 | 41.09 | 41.89 |
| Shell supervisor · Rust | 8.53 | 11.11 | 18.29 |

The measured reductions in private RAM were **8.91 MiB (92%)** for the taskbar guard and **8.62 MiB (50%)** for the shell supervisor. Values and percentages use unrounded byte counters. The desktop itself and other applications are outside these comparisons.

## How to reproduce

Run the Windows checks workflow in a disposable hosted VM. The [Command Centre exercise](../Views/OnlyTaskbarExercise.cs) starts each guard with the same replacement taskbar, restoring Explorer between runs. The [independent shell exercise](../scripts/Test-Windows11Shell.ps1) uses the managed reference first, restores Explorer and replaces the reference with the packaged Rust launcher. The reference executable is a separate test artifact. It is excluded from the release.

After each helper reports ready, [the sampler](../Services/DaybreakMemory.cs) waits 600 ms, then records nine readings at 160 ms intervals. The workflow logs each metric's median in bytes under MEMORY. This is an early-session comparison on two hosted machines. There is no forced garbage collection or working-set trim. Installed software, session age and machine architecture can change the results.

Windows [process memory counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2) distinguish private resident pages from total working set and private commit. Shared pages can remain in memory when a process exits, and committed pages need not be resident. Daybreak reports the private working set separately when available.

The optional timed shell trial still has its own managed supervisor and a fixed return deadline. That supervisor is labelled separately in the diagnostics.
