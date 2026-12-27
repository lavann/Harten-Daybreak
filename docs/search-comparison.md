# Daybreak 3.2 and WinRust 0.9.0 search

On this PC, the Daybreak Rust matcher returned a ranked page faster than WinRust’s query core on all six shared queries. WinRust built its in-memory index faster. These results describe a synthetic filename workload on one machine. They cannot establish which desktop feels faster, or which uses less RAM at idle.

## Warm queries

Each cell is the median of three runs, in milliseconds. Each run had five warm-ups and 21 timed queries. The number after the slash is the median of the three per-run 95th percentiles. Lower is better. The test includes parsing, matching, ranking and returning up to 100 hits.

| Query | Files matched | Daybreak standard | Daybreak Rust | WinRust core |
| --- | ---: | ---: | ---: | ---: |
| budget | 25,000 | 8.690 / 15.875 | 0.690 / 1.272 | 2.404 / 2.908 |
| report annual | 12,500 | 5.949 / 7.842 | 1.284 / 1.556 | 2.428 / 2.729 |
| checklist | 12,500 | 10.060 / 11.649 | 0.895 / 1.449 | 2.161 / 2.384 |
| 98765 | 1 | 2.787 / 3.342 | 0.339 / 0.434 | 1.166 / 1.349 |
| quartz | 0 | 2.972 / 3.896 | 0.351 / 0.546 | 1.167 / 1.378 |
| PDF extension | 20,000 | 6.393 / 7.148 | 1.184 / 1.801 | 1.927 / 2.474 |

[Per-run measurements](search-measurements-3.2.csv) · [Daybreak harness](../tests/SearchComparison.cs) · [WinRust harness](../scripts/winrust-benchmark.rs)

The test generated 100,000 file paths in 37 Team folders. Daybreak used quoted literal terms and `ext:pdf`. WinRust used plain terms and `*.pdf`. Both harnesses checked the complete matching ID sets against the same generation rules before timing, then verified each result page. Each engine keeps its own ranking. The two Daybreak paths must agree on the ranked hits, scores and reasons. The WinRust harness verifies that every returned path is a distinct member of the expected set.

## Index preparation

| Engine | Run 1 | Run 2 | Run 3 | Median |
| --- | ---: | ---: | ---: | ---: |
| Daybreak standard | 99.065 | 136.987 | 61.758 | 99.065 ms |
| Daybreak Rust | 29.482 | 25.115 | 20.875 | 25.115 ms |
| WinRust | 7.546 | 11.578 | 5.852 | 7.546 ms |

Preparation starts with generated metadata in memory. Daybreak prepares paths, word boundaries and masks for fuzzy matching. WinRust inserts file names and 39 parent entries, then compacts its index. Its query function materialises full paths, while Daybreak returns references to the prepared file records. The host thread pool is warm and the library already loaded. Neither timer includes scanning a drive, waiting for a keystroke, reading document contents, process startup, IPC or drawing windows.

Daybreak’s additional managed index footprint was about 13.70 MiB with the Rust matcher and 16.34 MiB with the standard matcher. That excludes the original file records, DLL, runtime and application. A mixed Unicode workload can retain a separate fallback index. We did not measure comparable whole-process memory for WinRust.

## Fuzzy matching

These have different result sets, so speed ratios would be misleading. The Daybreak Rust matcher found 25,000 matches for `budegt` and `bdgt`, and 12,500 for `apr`. The literal WinRust core returned zero for all three. The native and standard Daybreak paths agreed. The test makes no claim about other WinRust interfaces or plug-ins.

## Reproduce

The measured development build used Windows 11 x64 build 26300, 16 logical processors, .NET 9 SDK 9.0.318 in Release mode and Rust 1.101.0 for x86_64-pc-windows-gnu. Release automation uses .NET 10 and MSVC. Both engines used up to eight workers. The PC was in ordinary use. For the three pairs we ran Daybreak first, WinRust first, then Daybreak first, with each executable exiting before the next started. Daybreak measures its standard matcher before Rust within each process. Keep those order effects in mind.

Follow the [native build instructions](file-search.md#building-the-native-engine) and use a fresh working directory for the generated comparison source. The [generator](../scripts/New-WinRustBenchmark.ps1) downloads and checks the SHA-256 of six files at [WinRust v0.9.0](https://github.com/HuhDept/WinRust/tree/b2ee254914cfebaad4c1947e008626592fca28b8). It copies the selected in-memory routines and their MIT notice into a scratch source file. The generator can also read an exact local checkout using `-SourceRoot`. The comparison is optional. No WinRust code is bundled with Daybreak.

```powershell
$sample = [IO.Directory]::CreateTempSubdirectory('SearchComparison-').FullName
./scripts/New-WinRustBenchmark.ps1 -OutputPath "$sample/winrust-core.rs"
rustc --edition=2024 --crate-name winrust_core -O -Ctarget-cpu=x86-64 -Cpanic=abort -Cstrip=symbols -Clto -Ccodegen-units=1 "$sample/winrust-core.rs" -o "$sample/winrust-core.exe"
$dll = (Resolve-Path ./obj/native-search/daybreak_search.dll).Path
dotnet run --project tests/Checks.csproj -c Release "-p:NativeSearchPath=$dll" -- --compare-search
& "$sample/winrust-core.exe"
```

Check the printed engine column before quoting native numbers. WinRust’s [production query](https://github.com/HuhDept/WinRust/blob/v0.9.0/plugins/rust-search/src/search.rs#L113-L146) and [index](https://github.com/HuhDept/WinRust/blob/v0.9.0/plugins/rust-search/src/index.rs#L218-L240) run in isolation. WinRust’s volume indexing, change journal, service and shell are outside this test. Daybreak continues to use the folders you select and ordinary user permissions.
