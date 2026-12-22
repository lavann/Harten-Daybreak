# Daybreak release history

- Describe app changes in `CHANGELOG.md` in the same change. Use a short user-facing bullet under `## Unreleased` and an appropriate category. Documentation, tests and CI alone need no entry.
- For a version change, move the applicable notes into a dated section matching `Daybreak.csproj`. Keep earlier versions intact. Include anything users need to know about permissions, data compatibility or undo.
- Run `./scripts/Test-Changelog.ps1` before committing. For a branch spanning several commits, also check against its merge base. See [Contributing](CONTRIBUTING.md#release-history) for the release process.
- Keep fixtures and screenshots fictional. Exclude local profiles, queues and session records from source and downloads.
