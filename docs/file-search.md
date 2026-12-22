# How Daybreak searches files

The goal is to find a file when you remember part of a name, a folder, a file type or an approximate spelling. The search scope belongs to the user. Search stays on this machine, with no AI calls or service installation.

## Research and design choices

| Reference | What we took from it | Daybreak’s choice |
| --- | --- | --- |
| [PowerToys Run](https://learn.microsoft.com/en-us/windows/powertoys/run#windows-search-plugin) | Its file plugin depends on what Windows Search has indexed. | Enumerate the folders chosen in Daybreak so Windows Search configuration does not decide which results are available. |
| [Everything folder indexing](https://www.voidtools.com/support/everything/folder_indexing/) | Selected folders can be indexed as an ordinary user. | Default to local Documents, let users untick subtrees, and show limits and inaccessible entries. |
| [Microsoft’s NTFS change journals](https://learn.microsoft.com/en-us/windows/win32/fileio/change-journals) | The journal records changes across a volume. | Use folder-scoped directory enumeration instead of volume-wide access. A cold search has to wait for a scan. |
| [fzf matching implementation](https://github.com/junegunn/fzf/blob/master/src/algo/algo.go) | Word boundaries, nearby letters and consecutive matches are useful ranking signals. | Use an original C# scoring function that rewards filename segments, camel-case initials and compact letter sequences. |
| [Apache Lucene FuzzyQuery](https://lucene.apache.org/core/10_0_0/core/org/apache/lucene/search/FuzzyQuery.html) | A small edit budget with adjacent transpositions handles spelling mistakes without making most terms match. | Test one edit for alphabetic terms of four to seven characters and two for eight to 48. Disable spelling correction for quoted text, filters and short words. |
| [Microsoft FileSystemWatcher](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher) | A full notification buffer can drop changes. | Use notifications to invalidate a snapshot, coalesce bursts and rebuild periodically during searches. **F5** forces a fresh inventory. |

## What happens when you type

1. **Choose the scope.** Start → Files → Choose folders opens an Explorer-style checkbox tree. An included folder covers its descendants except unchecked subtrees. The tree loads children when expanded. It shows up to 1,024 folders per branch. Use **Browse** for additional locations.
2. **Build an inventory.** The first file query reads Windows directory metadata in batches. The scanner takes turns between roots so a large folder cannot consume the whole budget before other roots are visited. The index holds paths, sizes, timestamps, file identifiers and matching data. It never parses document contents.
3. **Prepare names once.** Split names into words and camel-case segments. A small character mask rejects impossible matches before more expensive scoring. A mask collision only leads to another check.
4. **Rank candidates.** Exact names and names without extensions come first. Prefixes, whole words, initials and contiguous fragments compete with spelling corrections and close ordered letters. Positive terms must all match, in any order. A directory match can contribute but is weaker than matching the name. Equally scored files sort by latest modification and then by path. A bounded heap retains the best results.
5. **Refresh safely.** A new keystroke cancels the previous query. Typing waits about 95 ms before running the matcher. A cancelled request cannot replace a newer result list. Changes to the selected folders invalidate the old index. Daybreak releases the index and watchers after five minutes of inactivity with Start closed, on entering Private display, or on exit.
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

In **All**, file matching starts with two characters. Exact Start names and agent aliases keep their priority. Up to eight file hits join the list. **Files** accepts one character and shows up to 100 results. Blank file searches show recently modified files. Query length in Start is limited to 160 characters and the matcher accepts up to 32 terms.

## Limits and privacy

The default is Documents when it is an eligible local folder. **Clear all → Save** turns off file search. There is no drive-wide fallback. Up to 32 roots and 128 exclusions are supported. Hidden, system, offline and reparse entries, dot-prefixed names, cloud placeholders and common build and dependency directories are skipped. See [FileInventory.cs](../Services/FileInventory.cs) for the exact filters.

The inventory stops at 100,000 files, 300,000 directory entries, 50,000 directories, 32 million path characters or 24 nested levels. The Files tab reports a partial inventory. Select narrower roots if you reach a limit. Network drives, volume roots and filesystems without the required Windows identity support are excluded. Notifications can lag, particularly during large batches of changes.

Daybreak stores the selected and excluded paths, a format version and a revision in `%LOCALAPPDATA%\Harten\Daybreak\search.json` after saving. Queries, results and the index are not stored on disk by Daybreak. Opening a document can still affect Windows or the receiving app’s own history. File search settings and Project Centre folder links are independent.

## Measure it

Run the following command from the source directory on Windows.

```powershell
dotnet run --project tests/Checks.csproj -c Release -- --benchmark-search
```

The [benchmark](../tests/FileSearchBenchmark.cs) builds a deterministic set of 100,000 fictional paths, warms each query, then reports the median of nine searches retaining the top 50. It does not enumerate personal folders. Timings exclude storage, the typing delay and window rendering.

One local .NET 9 Release run built the matching index in 108 ms and used about 16.4 MiB of additional memory beyond the generated file records. Median times across seven queries ranged from 2.5 ms for a folder and extension filter to 17.9 ms for a common name. A separate 10,000-file directory fixture took roughly 15–21 ms to enumerate on the development PC. Disk layout, antivirus activity, directory depth and hardware affect these figures. The tests measure Daybreak alone.
