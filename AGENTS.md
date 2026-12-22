# Daybreak release history

- Describe app changes in `CHANGELOG.md` in the same change. Use a short user-facing bullet under `## Unreleased` and an appropriate category. Documentation, tests and CI alone need no entry.
- For a version change, move the applicable notes into a dated section matching `Daybreak.csproj`. Keep earlier versions intact. Include anything users need to know about permissions, data compatibility or undo.
- Increasing the version on main triggers [automatic publication](CONTRIBUTING.md#automatic-releases). Use one release version per push and let the workflow create the tag and GitHub Release. Verify the run and published files. For a preview use the manual Windows checks workflow.
- Run `./scripts/Test-Changelog.ps1` before committing. For a branch spanning several commits, also check against its merge base. See [Contributing](CONTRIBUTING.md#release-history) for the release process.
- Keep fixtures and screenshots fictional. Exclude local profiles, queues and session records from source and downloads.
