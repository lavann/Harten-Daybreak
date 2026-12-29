# Daybreak 3.6 indexing and search

## The same 100,000 generated paths

In three local Windows x64 rounds, Daybreak 3.6 used **54% less retained managed index memory** than the 3.5 preview. It rebuilt a small part of the index on a rename. Both versions returned the same match sets for the shared cases.

| Measure | Daybreak 3.5 | Daybreak 3.6 | WinRust 0.9.0 core |
| --- | ---: | ---: | ---: |
| Index preparation in the search comparison | 14.670 ms | 4.845 ms | 5.669 ms |
| Additional managed memory retained after preparation | 13.70 MiB | 6.34 MiB | Not measured |
| First preparation in a fresh process with the library loaded | 57.541 ms | 31.904 ms | Not measured |
| Repeated full preparation | 20.359 ms | 9.493 ms | Not measured |
| One rename | 26.928 ms | 2.325 ms | Not measured |
| One metadata edit | 4.957 ms | 1.386 ms | Not measured |
| Managed allocations per rename | 15.223 MiB | 0.208 MiB | Not measured |
| Extra managed memory after a Unicode query and full collection | 16.34 MiB | 0.99 MiB | Not measured |

The first two rows come from [the search comparison](../tests/SearchComparison.cs) after the offline checks, a full collection and the standard matcher. The remaining rows come from [a separate index test](../tests/IndexBenchmark.cs) in fresh processes. First preparation includes cold matcher code. Repeated operations use three warm-ups and 15 timed iterations each, with no forced collection between iterations. The difference between the two build timings reflects different warm-up and garbage collection conditions. All entries aggregate three runs by median.

The comparison measures preparation from in-memory metadata. Disk scanning, typing delays, drawing, startup, content search and installed shell services are outside the timers. The retained-memory measurement excludes original file records, the native library and runtime. A Unicode query can still temporarily allocate the managed fallback. Only the test harness forces collection. Neither memory figure measures the entire desktop or peak usage.

## Warm filename queries

Each cell shows the median time followed by the 95th percentile in milliseconds. Each is the median of three per-run statistics with five warm-ups and 21 timed searches. Lower is faster.

| Query | 3.5 Rust | 3.6 Rust | WinRust core |
| --- | ---: | ---: | ---: |
| `budget` | 0.593 / 0.747 | 0.489 / 0.681 | 1.944 / 2.376 |
| `report annual` | 0.983 / 1.182 | 1.049 / 1.177 | 1.971 / 2.349 |
| `checklist` | 0.666 / 0.807 | 0.655 / 0.799 | 1.616 / 2.082 |
| `98765` | 0.300 / 0.370 | 0.296 / 0.360 | 1.031 / 1.182 |
| `quartz` | 0.291 / 0.377 | 0.309 / 0.396 | 1.001 / 1.180 |
| PDF extension | 0.812 / 1.358 | 0.746 / 1.220 | 1.427 / 1.865 |

Daybreak 3.6 returned a ranked page faster than WinRust in all six shared queries. It was slightly slower than 3.5 on `report annual` and `quartz`. The WinRust and Daybreak cores use different ranking and output structures. Each harness checks expected file identities and returns up to 100 results. Daybreak also checks ranking, match explanations and scores against its managed implementation.

Separate fuzzy cases have different result sets. Both Daybreak versions found 25,000 matches for `budegt` and `bdgt` and 12,500 for `apr`. The [WinRust v0.9.0 literal search core](https://github.com/HuhDept/WinRust/tree/b2ee254914cfebaad4c1947e008626592fca28b8/plugins/rust-search) returned zero in those cases. These timings cannot establish which whole desktop is faster.

## Reproduce

Follow [the native build and WinRust harness instructions](search-comparison.md#reproduce), using a fresh output folder for each version. The original 3.5 preview used the same search files as v3.4.7. For the separate index benchmark on that baseline, use the 3.6 fixture and IndexBenchmark with the previous matcher and native library. The local comparison used .NET SDK 9.0.318 in Release and Rust 1.101.0 for x86_64-pc-windows-gnu. Published Windows builds use .NET 10 and MSVC. Background activity and folder sharing affect the results. The first round overlapped other build activity.

```powershell
./scripts/Build-NativeSearch.ps1
$dll = (Resolve-Path ./obj/native-search/daybreak_search.dll).Path
dotnet run --project tests/Checks.csproj -c Release "-p:NativeSearchPath=$dll" -- --benchmark-index
dotnet run --project tests/Checks.csproj -c Release "-p:NativeSearchPath=$dll" -- --compare-search
```

Run order rotated between 3.6 / 3.5 / WinRust, 3.5 / WinRust / 3.6, and WinRust / 3.6 / 3.5. [Raw query measurements](search-measurements-3.6.csv) · [Raw build and update measurements](index-measurements-3.6.csv) · [Window update benchmarks](window-updates.md)
