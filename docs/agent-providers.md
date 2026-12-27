# Agent Pulse providers

See [Agent Activity](../README.md#agent-activity), [Claude Code](claude-code.md), [VS Code](vs-code.md) and [local automation](automation.md) for the built-in integrations. The registry reserves the prefixes `claude`, `vscode` and `local`. The empty prefix identifies Codex.

Daybreak can display status from your own tools alongside local Codex threads. The simplest integration is a small JSON file. A tool can update it without modifying Daybreak, installing a plugin or running a local server.

## Try the local feed

1. Copy [the example](../examples/agents.json) to `%LOCALAPPDATA%\Harten\Daybreak\agents.json`. Create the directory if needed. If the file already exists, add a new item to its `agents` array instead of replacing the file.
2. Set `updated` to the current time with a UTC or numeric offset. The example uses a fixed time, so it may appear as **Stale** or **Unknown**.
3. In Daybreak, open **Settings → Agent Pulse → Choose agents**, select **Local · Example worker**, then save the selection and settings.
4. Change the status to `Idle`, update the timestamp and save the file. The change should appear on the next Pulse refresh.

To stop following an agent, deselect it and save. Removing a row from the file leaves its saved selection in place and shows **Unknown** until the row returns.

## File format

The file is a UTF-8 snapshot, up to 256 KiB, with a numeric `version` of `1` and an `agents` array of at most 100 records. Each record represents the latest report from one agent.

| Field | Meaning |
| --- | --- |
| `id` | Unique, case-sensitive identifier of 1–64 characters. Start with an ASCII letter or digit. Subsequent characters can also include a dot, hyphen or underscore. Use a stable ID when renaming an agent. |
| `name` | Short display name. Daybreak adds the **Local ·** prefix. |
| `status` | One of `Active`, `Waiting`, `Idle`, `Error`, `Stale` or `Unknown`. |
| `summary` | Optional short update suitable for display on a desktop. |
| `completed` | Optional JSON boolean. Set to `true` for an `Idle` agent with a fresh, meaningful summary to put it in [My Attention](../README.md#my-attention) for review. Keep the timestamp stable until a new report arrives. |
| `updated` | ISO 8601 timestamp with a time zone, such as `2026-10-14T08:21:00Z` or `2026-10-14T09:21:00+01:00`. |

An **Active** or **Waiting** report older than ten minutes becomes **Stale**. Timestamps more than two minutes ahead of the local clock give **Unknown**. Invalid records are skipped. A malformed document, unsupported version, duplicate IDs or exceeded size limit can make the local feed unavailable. Other providers continue independently.

**Waiting** and **Error** appear in My Attention automatically. **Waiting** that becomes stale appears as **Check request**. **Idle** with `completed: true` and a nonempty report is eligible for review for 24 hours from `updated`. A marked report with the same ID, category and timestamp stays hidden. Publish a new status when a request is resolved.

Use a single writer. Write a complete snapshot to a temporary file in the same directory, then replace `agents.json` in one operation. Daybreak reads the file when you open the picker and during refreshes if local agents are selected. The file must be on a fixed local drive. The reader skips paths with symbolic links or junctions.

## Privacy

Keep names and summaries safe for anyone who can see the display. The file is plain text. **Private display** hides names and summaries on the widget, but the picker still shows names. Text filters are best effort. Never put credentials, private prompts or raw logs in the feed.

Daybreak saves a selection such as `local:example-worker`. The feed provides data only. Daybreak does not follow links, run commands, load executable extensions or make network requests from this file. Only existing Codex thread IDs can open a Codex conversation.

## Add a compiled provider

Use a compiled provider if the tool needs a different local data format. Review [the provider interface, registry and built-in adapters](../Services/AgentProviders.cs) and [the Pulse record types](../Services/AgentPulse.cs).

1. Implement `IAgentProvider` in the Daybreak source. Pick a unique `Prefix` of 1–32 lowercase ASCII letters, digits or hyphens, beginning with a letter. The empty prefix belongs to Codex for compatibility with existing profiles.
2. Return discoverable names and update times from `Choices()`. Use bare IDs such as `worker-1`. The registry adds the prefix when exposing IDs to the picker and removes it before calling your provider.
3. Implement `Read(selected, privacy, now)` using the supplied clock. Return one `AgentEntry` per requested ID in a `PulseSnapshot`. Avoid retaining names or summaries in private mode. Keep reads bounded and return an appropriate unavailable state if the source disappears. Exclude private data from errors.
4. Add an explicit constructor call to the registry in `AgentProviders`. Rebuild Daybreak. There is no runtime discovery of third-party code.
5. Add offline tests using a temporary source or inject an `IEnumerable<IAgentProvider>` into `AgentProviders`. Check coexistence with Codex, redaction, missing entries, invalid data and failure isolation. Link any new provider source into [the checks project](../tests/Checks.csproj) as needed.

Run the checks from the repository root with `dotnet run --project tests/Checks.csproj -c Release`.
