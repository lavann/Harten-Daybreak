# Claude Code in Daybreak

Choose **Claude Code · Latest session** to follow whichever local session was written most recently. This option is available before you install Claude Code. It shows **Unknown** until there is a readable session. Choose a specific **Claude Code · …** entry to keep following that session as you switch projects. Its eight-character label is the beginning of the session UUID. Selecting both options can show the same session twice.

Run Claude Code normally. Daybreak discovers top-level [local sessions](https://code.claude.com/docs/en/agent-sdk/sessions) under `%USERPROFILE%\.claude\projects\<encoded-folder>\<session-id>.jsonl`. If you set [CLAUDE_CONFIG_DIR](https://code.claude.com/docs/en/settings), start Daybreak with the same environment variable. Only fixed local drives are supported. Network locations, links, cloud placeholders and nested subagent files are excluded.

## How to read the activity

| Label | Evidence |
| --- | --- |
| Active | Recent input, assistant or tool activity, or a busy process in an exported snapshot |
| Waiting | A recorded question tool call or an explicit request in a status snapshot |
| Idle | An ended turn, an idle process or a stopped session |
| Completed | A recorded end of turn, successful result or an exported task marked done |
| Error | A recorded API or turn failure, or a failed background task in the snapshot |
| Stale | At least ten minutes since the last active or waiting update |
| Unknown | Missing, unsupported, incomplete or unreliable recent data |

Transcript markers are best-effort. A completed turn can leave other work running. A tool request alone never means approval is needed. The transcript format can change and some interactive prompts leave no marker. Answer questions and make permission decisions in Claude Code. Daybreak never launches Claude, changes its settings, sends prompts or approves tools.

## Optional explicit status snapshot

Claude Code documents [`claude agents --json --all`](https://code.claude.com/docs/en/agent-view#list-sessions-as-json) for reading agent state. If your installed CLI supports it, you can export a reduced snapshot from PowerShell 7. This is optional and runs only when you choose. The example keeps names, paths and prompts out of the exported file.

```powershell
$root = if ($env:CLAUDE_CONFIG_DIR) { $env:CLAUDE_CONFIG_DIR } else { Join-Path $HOME '.claude' }
$output = claude agents --json --all
if ($LASTEXITCODE -ne 0) { throw 'Claude Code did not return a status list.' }
$rows = @($output | ConvertFrom-Json | Where-Object sessionId |
    Select-Object sessionId, kind, state, status, waitingFor)
$path = Join-Path $root 'daybreak-agents.json'
ConvertTo-Json -InputObject $rows | Set-Content -LiteralPath $path -Encoding utf8
```

The file is a point-in-time snapshot. Repeat the export to refresh it. The snapshot’s modification time is the observation time, which can differ from the time a background task finished. A newer transcript takes precedence. Rows need a full session UUID. A short background job ID alone cannot identify the same conversation across both sources. To go back to transcript-only readings, remove your `daybreak-agents.json` export. Keep this file private.

## Limits and privacy

Discovery examines up to 256 project entries and 8,192 immediate children. The picker lists up to 512 sessions plus Latest. When selected, the provider checks at most the last 128 KiB and 128 recent lines of a changed transcript. An optional export must be a UTF-8 array of at most 512 entries and 256 KiB. Daybreak uses fixed labels and structural fields, never message bodies as a display name or summary. Private display hides names and summaries. No transcript text is written to Daybreak settings.

[Provider guide](agent-providers.md) · [Daybreak](../README.md)
