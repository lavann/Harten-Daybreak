# How Daybreak searches files

## Native search in 3.2

The Windows x64 release uses the [Rust engine](../native/search.rs) for matching ASCII names and paths. The same cache serves Command Centre Start, the independent shell and folder search in Daybreak Files. Each window keeps its own scope. A mixed index merges Rust results with the standard Unicode matcher. A non-ASCII query goes directly to the standard matcher. Both paths use the same ordering, tie-breaks and file identity checks.

The Rust library receives bounded memory buffers. It never opens a file, requests a volume handle, reads documents or changes Windows Search. Windows directory metadata comes from the existing handle-based scanner. No service or extra permissions are required. On the first eligible search Daybreak verifies and loads the embedded DLL under its SHA-256 name in `%TEMP%\Harten.Daybreak.Native`. If loading fails the standard engine takes over. The directory contains executable code only. Exit Daybreak before clearing this cache.

To use the standard matcher for one session, exit Daybreak and run the app from a PowerShell window with `$env:DAYBREAK_STANDARD_SEARCH='1'` set. Close that PowerShell window afterwards. Normal launches outside it keep the release default.

**Rust**, **Rust + Unicode** or **Standard** identifies the matching path. The displayed milliseconds include dispatch, parsing, matching and ranking of names. Building the index, waiting for typing to stop, reading contents and drawing results are separate. In Both mode the name results can be selected immediately. If a file changes, Daybreak refreshes the names without reading documents again. Press **F5** for fresh snippets.

The goal is to find a file when you remember part of a name, a folder, a file type or an approximate spelling. The search scope belongs to the user. Search stays on this machine, with no AI calls or service installation.

## Research and design choices

| Reference | What we took from it | Daybreak’s choice |
| --- | --- | --- |
| [PowerToys Run](https://learn.microsoft.com/en-us/windows/powertoys/run#windows-search-plugin) | Its file plugin depends on what Windows Search has indexed. | Enumerate the folders chosen in Daybreak so Windows Search configuration does not decide which results are available. |
| [Everything folder indexing](https://www.voidtools.com/support/everything/folder_indexing/) | Selected folders can be indexed as an ordinary user. | Default to local Documents, let users untick subtrees, and show limits and inaccessible entries. |
| [Microsoft’s NTFS change journals](https://learn.microsoft.com/en-us/windows/win32/fileio/change-journals) | The journal records changes across a volume. | Use folder-scoped directory enumeration instead of volume-wide access. A cold search has to wait for a scan. |
| [fzf matching implementation](https://github.com/junegunn/fzf/blob/master/src/algo/algo.go) | Word boundaries, nearby letters and consecutive matches are useful ranking signals. | Use an original C# scoring function that rewards filename segments, camel-case initials and compact letter sequences. |
| [Apache Lucene FuzzyQuery](https://lucene.apache.org/core/10_0_0/core/org/apache/lucene/search/FuzzyQuery.html) | A small edit budget with adjacent transpositions handles spelling mistakes without making most terms match. | Test one edit for alphabetic terms of four to seven characters and two for eight to 48. Disable spelling correction for quoted text, filters and short words. |
| [Microsoft FileSystemWatcher](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher) | A full notification buffer can drop changes. | Coalesce ordinary file changes. Rebuild when a watcher reports an error and periodically during searches. **F5** forces a fresh inventory. |

## Find in subfolders

In **Daybreak Files**, open a folder below the root of a fixed local drive. Press **Ctrl+Shift+F**, use the folder button beside the filter, or choose **Find in subfolders** in the **…** menu. Type a filename, abbreviation or filter. Select **Show in folder**, double-click a result or press **Enter** to highlight the verified file in Files. This action never executes the result.

This names-only search uses the folder you selected. It runs in Command Centre and in the independent shell, has no access to the Start index or content choices, and never enables content scanning. Private display disables it in Command Centre. Closing the search or hiding Files releases this temporary index and its watchers. **Ctrl+F** still filters only the current folder.

## Incremental updates

Start and Find in subfolders each display results from an immutable snapshot. When a local file changes, Daybreak queues up to 128 paths. The next search checks the changed items and their ancestors, then reuses the prepared names for untouched entries. A rename checks both paths. Content searches update only the list of eligible files. Document reads still require the separate opt-in query.

A folder change, uncertain identity, overflow or incomplete inventory can require a fresh scan. The cache rechecks periodically even when notifications appear healthy. **Performance** shows file count, active watchers and the last build or update duration. This measures work on the index and excludes the typing delay, ranking and drawing time.

The native matcher splits an inventory into immutable blocks of up to 1,024 files. Within each block, files can share a directory prefix and its character mask. Daybreak checks the full directory text before sharing, so a hash collision only costs space. Each row retains its own selected root and uses 24 bytes plus name data. Word offsets take two bytes per actual word. Large inventories use at most eight workers, each with its own temporary buffer.

Content edits can replace metadata without changing ASCII name data. Renames and deletions rebuild affected blocks. Very sparse snapshots are compacted. Readers already using an older snapshot finish against that snapshot. A non-ASCII query can still build a managed reference index for exact ranking parity. Only a weak reference is retained, so the runtime can collect that index between queries.

**Packed names** in Performance counts packed rows, directory masks, directory bytes, filenames and word offsets. It excludes the source file objects, managed Unicode entries, temporary buffers, watchers and runtime. See the [3.6 measurements](index-comparison-3.6.md).

## What happens when you type

1. **Choose the scope.** Start → Files → Choose folders opens an Explorer-style checkbox tree. An included folder covers its descendants except unchecked subtrees. The tree loads children when expanded. It shows up to 1,024 folders per branch. Use **Browse** for additional locations.
2. **Build an inventory.** The first file query reads Windows directory metadata in batches. The scanner takes turns between roots so a large folder cannot consume the whole budget before other roots are visited. The index holds paths, sizes, timestamps, file identifiers and matching data. Only the separate opt-in content search reads document text.
3. **Prepare names once.** Split names into words and camel-case segments. A small character mask rejects impossible matches before more expensive scoring. A mask collision only leads to another check.
4. **Rank candidates.** Exact names and names without extensions come first. Prefixes, whole words, initials and contiguous fragments compete with spelling corrections and close ordered letters. Positive terms must all match, in any order. A directory match can contribute but is weaker than matching the name. Equally scored files sort by latest modification and then by path. A bounded heap retains the best results.
5. **Refresh safely.** A new keystroke cancels the previous query. Typing waits about 40 ms on a populated index or 95 ms on a cold one. A cancelled request cannot replace a newer result list. Changes to the selected folders invalidate the old index. Daybreak releases the index and watchers after five minutes of inactivity with Start closed, on entering Private display, or on exit.
6. **Check before acting.** Daybreak checks the current search scope, path, ancestry, file ID, volume, size and last-write time again. A removed, replaced or excluded result triggers a refresh. Common document, image and media formats can open with their registered app. Other extensions, including scripts and programs, are revealed in Explorer. No query is passed to a command interpreter.

## Examples

| Query | Result |
| --- | --- |
| `budegt` | Recover adjacent swapped letters in Budget |
| `bdgt` | Match ordered letters in Budget |
| `apr` | Match initials in Annual Progress Report |
| `report annual` | Match both terms, in either order |
| `"release notes"` | Require a contiguous phrase |
| `budget ext:xlsx -draft` | Require a spreadsheet and exclude a literal term |
| `in:"Project notes" ext:pdf` | Restrict to a folder fragment and extension |
| `invoice -in:archive -ext:zip` | Exclude a folder fragment and a file type |

In **All**, filename matching starts with two characters. Exact Start names and agent aliases keep their priority. Up to eight file hits join the list. **Files** accepts one character for filename searches and shows up to 100 matches from each search mode. Blank name searches show recently modified files. Query length in Start is limited to 160 characters and the matcher accepts up to 32 terms.

## Content search

The **Contents** column grants permission to inspect files below that folder. The folder must already be included for names. The two sets of exclusions are independent. Removing Names also revokes Contents for the branch. Restoring Names alone keeps the branch’s text excluded. **Documents only** and **Clear all** reset content access. Saving content choices upgrades the preferences file to version 2. Clearing all content choices and saving returns to version 1.

The first stage still indexes only metadata. In **Files**, **Both** returns the name results first. **Contents** skips filename ranking. A separate pass begins after about 450 ms without another keystroke. It needs a positive word or quoted phrase with at least three non-space characters. Fuzzy matching stays limited to names. Text terms must all match the same file in any order. Phrases require adjacent text. The matcher prefers exact phrases, then nearby words. Negative terms exclude both path and text. Folder and extension filters reduce the candidates before opening files.

Only one document pass runs at a time. Changing the query cancels the previous pass. The folder selection is checked again before reading and before displaying results. Daybreak verifies the selected path and identity on Windows handles and rejects files with multiple hard links. Watcher events do not keep rereading documents. Refresh with **F5** after editing.

| Limit | Behaviour |
| --- | --- |
| File formats | Strict UTF-8 or BOM-marked UTF-16 for text and source files. See [FileText.cs](../Services/FileText.cs) for extensions and excluded names. |
| Document extraction | Word body paragraphs, slide text, shared and inline Excel strings and OpenDocument paragraphs. No OCR, PDF parsing, formula evaluation, macros or external relationship loading. |
| Per file | 2 MiB input and 524,288 UTF-16 code units. Archives have additional limits including 512 entries, 8 MiB expanded and 2 MiB per XML part. Unsupported packages are skipped. |
| Per query | Up to 1,000 eligible candidates, newest first. At most 32 MiB input and 16,777,216 decoded UTF-16 code units. The 1.5-second time budget is cooperative, so a blocking filesystem call can take longer. |
| Results | Up to 100 content hits, merged with up to 100 name hits. Each path appears once. The counters for names and contents can overlap. |

When a limit is reached, narrow the query with `in:` or `ext:`. An empty result from a partial pass does not prove that no matching file exists. Daybreak suppresses some credential-like names and excerpts but cannot identify all sensitive information. Use small, appropriate folders. Document text stays local and out of the cached index and preference file.

## Limits and privacy

The default is Documents when it is an eligible local folder. **Clear all → Save** turns off file search. There is no drive-wide fallback. Up to 32 roots and 128 exclusions are supported. Hidden, system, offline and reparse entries, dot-prefixed names, cloud placeholders and common build and dependency directories are skipped. See [FileInventory.cs](../Services/FileInventory.cs) for the exact filters.

The inventory stops at 100,000 files, 300,000 directory entries, 50,000 directories, 32 million path characters or 24 nested levels. The Files tab reports a partial inventory. Select narrower roots if you reach a limit. Network drives, volume roots and filesystems without the required Windows identity support are excluded. Notifications can lag, particularly during large batches of changes.

Daybreak stores the selected and excluded paths, a format version and a revision in `%LOCALAPPDATA%\Harten\Daybreak\search.json` after saving. Queries, results and the index are not stored on disk by Daybreak. Opening a document can still affect Windows or the receiving app’s own history. File search settings and Project Centre folder links are independent.

## Building the native engine

For the release path use Windows x64, PowerShell 7.3+, .NET 10 SDK, Rust 1.101.0 with the Windows MSVC target and Visual Studio C++ build tools. The build script also accepts the Windows GNU compiler for local development. The Rust library uses the standard library alone.

```powershell
./scripts/Build-NativeSearch.ps1
$dll = (Resolve-Path ./obj/native-search/daybreak_search.dll).Path
dotnet build Daybreak.csproj -c Release "-p:NativeSearchPath=$dll"
dotnet run --project tests/Checks.csproj -c Release "-p:NativeSearchPath=$dll" -- --compare-search
```

See the [comparison, raw measurements and reproduction instructions](search-comparison.md). Normal builds without this property work with the standard engine alone.

## Measure it

Run the following command from the source directory on Windows.

```powershell
dotnet run --project tests/Checks.csproj -c Release -- --benchmark-search
dotnet run --project tests/Checks.csproj -c Release -- --benchmark-content
```

The [filename benchmark](../tests/FileSearchBenchmark.cs) builds a deterministic set of 100,000 fictional paths, warms each query, then reports the median of nine searches retaining the top 50. It does not enumerate personal folders. Timings exclude storage, the typing delay and window rendering.

The same command then creates 2,500 temporary local files and compares five forced rebuilds with five single-file edits. The reported medians include metadata access and index preparation. A local .NET 9 Release run took 3.76 ms for a fresh build and 2.60 ms for one edit. Actual results depend on folder structure, storage and other activity.

The [content benchmark](../tests/ContentBenchmark.cs) measures five warm searches of 256 temporary 16 KiB text files. It includes identity checks, file reads, decoding and matching. One local .NET 9 Release run read zero documents with Contents off. Median times were 52.9 ms for the 64-file subtree and 162.6 ms for the entire test folder, excluding inventory and typing delays.

One local .NET 9 Release run built the matching index in 108 ms and used about 16.4 MiB of additional memory beyond the generated file records. Median times across seven queries ranged from 2.5 ms for a folder and extension filter to 17.9 ms for a common name. A separate 10,000-file directory fixture took roughly 15–21 ms to enumerate on the development PC. Disk layout, antivirus activity, directory depth and hardware affect these figures. The tests measure Daybreak alone.
