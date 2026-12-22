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

The [checks project](tests/Checks.csproj) links service files directly. [Program.cs](tests/Program.cs) calls each group of checks and counts the results.

## Sharing a change

Fork the repository on GitHub, create a branch in your fork and open a pull request against `lavann/Harten-Daybreak` on `main`. The [Windows checks](.github/workflows/windows.yml) build the app and run the offline suite. The workflow uses a read-only repository token and needs no app credentials or model services.

Explain the user-visible result, how you checked it and what remains untested. For desktop changes, describe how to undo them. For performance changes, include comparable before and after measurements. A sample render checks appearance only.

Review attachments and diffs before posting. Leave out real sessions, feeds, settings files, folder paths, browser profiles and personal screenshots. A small fictional example is usually easier to reproduce.
