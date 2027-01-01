# Contributing to Harten Daybreak

You can [fork Daybreak](https://github.com/lavann/Harten-Daybreak/fork), report a reproducible issue or send a pull request. See the [roadmap](ROADMAP.md) for the design principles and the [MIT licence](LICENSE) for reuse.

## Build and check privately

On Windows 11, open your copy of the repository in PowerShell. Use the .NET 10 SDK or an existing .NET 9 SDK. You can work from a source ZIP or a Git checkout. Codex, an AI account and a paid service are all optional.

```powershell
dotnet build Daybreak.csproj -c Release
dotnet run --project tests/Checks.csproj -c Release
```

The offline checks use synthetic data and temporary files. To inspect the desktop with fictional activity, render a fresh PNG after building.

```powershell
$sample = Join-Path $env:TEMP ("daybreak-" + [guid]::NewGuid().ToString("N") + ".png")
dotnet run --project Daybreak.csproj -c Release --no-build -- --render $sample Harten
Write-Output $sample
```

Replace `Harten` with `Daybreak`, `Light` or `Dark` to compare themes. The render path bypasses the saved profile. Normal [Preview](README.md#try-it) can load real notes, settings and selected threads.

## Optional Pulse benchmark

```powershell
dotnet run --project tests/Checks.csproj -c Release -- --benchmark
```

After the offline checks, the benchmark compares 20 and 100 fictional Codex threads. Each row reports mean wall time and approximate managed bytes allocated on the calling thread per read. A cold scan uses a fresh reader after warm-up. Windows may still cache the files. The other rows reuse the reader with unchanged files or one updated thread.

Compare runs on the same machine. The samples exclude setup, file writes and the UI. They cannot predict whole-app memory use or performance on long sessions.

## Where to start

- **Agent activity** — Try the [provider guide](docs/agent-providers.md) with invented names and IDs. Exercise missing data and Private display.
- **Desktop and Start** — Look in [Views](Views/) for controls and themes. For a layout issue, share the display size, Windows scale and a sample render.
- **Workspaces** — [WorkspaceLayout](Services/WorkspaceLayout.cs) handles geometry and matching. Add synthetic cases to [its checks](tests/WorkspaceLayoutChecks.cs) without moving real windows.
- **Independent desktop** — Read the [VM setup and recovery guide](docs/replacement.md). The portable ZIP includes a Rust launcher. Keep preview, timed trial and actual shell capabilities separate. The hosted Windows 11 job checks the same package that the workflow publishes. Never run the guest desktop handoff on a personal machine.
- **Recovery and memory** — Run `./scripts/Build-Recovery.ps1` with the same Windows x64 Rust toolchain as native search. Set `-p:NativeGuardPath=<absolute path to Daybreak.Guard.exe>` to embed the taskbar helper in a development build. Without it, development builds use managed taskbar recovery. Keep the Rust shared-memory layout in sync with `TaskbarGuardLink.cs` and the sign-in contract in sync with `ReplacementRules.cs`. The guest-only comparison builds the previous shell supervisor as a separate test artifact.

The [checks project](tests/Checks.csproj) links service files directly. [Program.cs](tests/Program.cs) calls each group of checks and counts the results.

## Release history

For app changes, update [CHANGELOG.md](CHANGELOG.md) in the same pull request. Write one short bullet about what a user can do or what was fixed. Include any migration or privacy implications. Use **Added**, **Changed**, **Fixed**, **Deprecated**, **Removed** or **Security** as the category. Documentation, tests and CI alone need no entry.

Until the version changes, put the bullet under **Unreleased**. For example,

```markdown
## Unreleased

### Fixed

- The calendar remembers its position when a second display reconnects.
```

When changing `<Version>` in `Daybreak.csproj`, move the relevant bullets into a new section immediately below Unreleased. Use the actual version and UTC date in the form `## 1.2.3 - 2027-01-15`. Leave previous versions in descending order. The section body becomes the public GitHub release notes. Use absolute links or links to the new tag so they work on the release page.

Run these checks from the repository root in PowerShell 7.3 or later.

```powershell
# Check uncommitted edits, including staged files.
./scripts/Test-Changelog.ps1
# For a branch, use the merge base with the target branch.
./scripts/Test-Changelog.ps1 -BaseRevision (git merge-base origin/main HEAD)
```

The **Changelog** job checks the whole pull request or push before the Windows build. It rejects missing, empty or duplicate version entries and checks version tags against the project. A main-branch push is checked after GitHub receives it.

### Automatic releases

**Increasing the project version on main publishes a release.** Include the version bump and its dated changelog entry in the same push or pull request. Ship one version per push. For a push containing several commits the workflow compares the previous main version with the final version and releases that final commit.

1. The [Windows workflow](.github/workflows/windows.yml) validates the changelog and runs the offline checks. For a version bump it builds the exact commit with the .NET 10 SDK, renders a sample desktop, and verifies the executable, ZIP and SHA-256 checksums.
2. On a normal push to `main`, a separate job checks the downloaded files and notes against that commit. It creates the annotated `vX.Y.Z` tag, uploads all four files to a draft and checks their GitHub digests before publication. The newest version becomes Latest.
3. Check the [workflow run](https://github.com/lavann/Harten-Daybreak/actions/workflows/windows.yml) and [published release](https://github.com/lavann/Harten-Daybreak/releases). No manual tag, personal token or second workflow is required. Only the publishing job requests `contents: write` for the current repository.

Pull requests, tags, unchanged versions, branch creation, force pushes and manual runs cannot publish. For a preview, choose **Actions → Windows checks → Run workflow** on a branch with this workflow. Download the run’s `daybreak-v…` artifact to inspect `notes.md` and the four files in `assets`. Preview artifacts are retained for 14 days.

If a release is interrupted, inspect the failure and use **Re-run failed jobs** on the original push. Matching drafts can resume missing uploads. Published releases are left alone. Conflicting tags, notes or asset hashes stop publication. Investigate the conflict before retrying. Use a new version for corrections to a published build.

### Prepare a local preview

Use a clean checkout of the approved release commit on Windows x64 with the .NET 10 SDK and [the native search toolchain](docs/file-search.md#building-the-native-engine). The following commands validate the version, export its notes and build from committed source in an isolated directory. They do not create tags or publish anything.

```powershell
$version = ([xml](Get-Content -Raw Daybreak.csproj)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$tag = "v$version"
$commit = git rev-parse HEAD
New-Item -ItemType Directory -Force -Path artifacts | Out-Null
./scripts/Test-Changelog.ps1 -ReleaseTag $tag -NotesPath "artifacts/$tag.md"
./scripts/Build-Release.ps1 -Revision $commit
```

Review the notes and the rendered preview under `artifacts/releases/<tag>`. The `assets` directory contains the unsigned EXE, a per-user MSI, a ZIP with the same binary and licence, and SHA-256 checksums. Setup uses WiX 5.0.2 from NuGet. The disposable Windows runner exercises installation, upgrade from a lower version fixture, blocked downgrade, removal and rollback. The fixture uses the same executable in an older MSI version. The script stops if the output folder already exists. Use a fresh `-OutputRoot` for another run.

Run `./scripts/Test-ReleaseAutomation.ps1` to exercise version detection, note extraction, retry behaviour and publication against a simulated GitHub repository. This test uses no credentials.

## Sharing a change

Fork the repository on GitHub, create a branch in your fork and open a pull request against `lavann/Harten-Daybreak` on `main`. Pull request checks use a read-only repository token and need no app credentials or model services. Leave the version unchanged for ordinary contributions.

Explain the user-visible result, how you checked it and what remains untested. For desktop changes, describe how to undo them. For performance changes, include comparable before and after measurements. A sample render checks appearance only.

Review attachments and diffs before posting. Leave out real sessions, feeds, settings files, folder paths, browser profiles and personal screenshots. A small fictional example is usually easier to reproduce.
