# Agent connections

Daybreak watches the Codex conversations and Claude Code sessions you select. A live permission request is a separate, optional connection. **Every approval needs your explicit choice.** The monitoring, inbox and review window run locally.

## Set up

1. Use the packaged Windows EXE in a stable local folder you control. In **Agent Pulse → Choose agents**, select local Codex conversations or Claude Code sessions. Under **Sources**, Claude Code also offers **Latest session**.
2. Open **Start → Agent connections** or **My Attention → Connections**. Check the update status and select **Connect Codex** or **Connect Claude Code**. Read the target path and confirm only the providers you want.
3. For Codex, run `/hooks` in the Codex CLI under the same account. Review the **user** hook for **PermissionRequest**, check that it points to your Daybreak executable, and trust it only if you recognise the command. Start a new session if needed. [Codex reviews each non-managed hook definition](https://learn.chatgpt.com/docs/hooks#review-and-trust-hooks). Installing the JSON entry does not confer trust.
4. For Claude Code, restart the client and inspect the entry in `/hooks`. Use a version supporting [command hooks with an argument list](https://code.claude.com/docs/en/hooks#exec-form-and-shell-form). The hook only participates when the provider emits the corresponding event.
5. Keep Command Centre or the independent sign-in shell running. The independent shell starts with its own empty selection, so choose sources there too. The windowed preview and temporary trial keep live approvals off and use copy-only question drafts.

**Listening** means the desktop is ready to receive a local request. Only the provider knows whether a hook is trusted, loaded and allowed to run. Check existing user, project, plugin and managed hooks in the provider. A policy, a different hook or an answer in the original client can take precedence.

## When a tool asks for access

Open **My Attention → Review permission**. The card shows the provider, session ID, working directory, tool and complete supported input. Treat the request and its description as untrusted. A command may run outside the sandbox, connect to the network or change files. If the scope is unclear, choose **Leave to provider**.

![Fictional permission request showing the command, requested scope and one-time controls](permission-review.png)

- **Allow once** requires scrolling through the input and a separate **Confirm allow once** action. Only the waiting caller receives that choice. Daybreak never runs the proposed operation itself.
- **Deny** declines this request. It does not create a rule.
- **Leave to provider**, closing the review or allowing the 60-second timer to run out sends no decision. The provider applies its normal flow, which can include a prompt or denial. Check there if a request is no longer visible.

The hook command has a 75-second provider timeout. Daybreak uses a shorter deadline. If Daybreak is absent, the session is unselected, the request is invalid or the local connection fails, the helper returns no decision. There is no replay or automatic retry. Closing My Attention alone leaves a live request pending until it expires. Leaving a review returns it immediately.

| Provider | Supported permission requests |
| --- | --- |
| [Codex](https://learn.chatgpt.com/docs/hooks#permissionrequest) | Supported `Bash` shell requests in default permission mode, including a supplied elevation flag or explanation. The provider can label a Windows command as Bash. |
| [Claude Code](https://code.claude.com/docs/en/hooks#permissionrequest) | Supported `Bash`, `PowerShell` and `Read` requests in recognised interactive modes. A Latest selection must match the actual observed session ID. |

Requests with unsupported input fields, subagent scope, unrecognised IDs, hidden characters, potentially sensitive text or oversized input stay with the provider. The input envelope is limited to 32 KiB and the displayed tool input to 4 KiB. The privacy checks are heuristic. They cannot recognise every secret. Up to eight simultaneous requests can wait. There is no “always allow” option.

## Questions and permissions

Codex asynchronous questions have their own **Answer** action in Command Centre and the independent sign-in shell. Daybreak rechecks the exact conversation and pending question before opening the composer and again before sending. **Send answer** can resume work and use the chat’s model. The shell checks its recent local transcript directly. A question outside that bounded history must be answered in Codex. The two desktops share the local delivery receipts to prevent accidental duplicate replies. See [delivery and privacy](../README.md#answer-from-my-attention).

Ordinary Claude questions, tool edits, MCP requests, plans, unsupported Codex prompts and approvals already handled by policy stay with their original provider. Neither a transcript nor a JSON status feed can create an actionable permission request.

## How updates work

Daybreak watches local session files for selected Codex and Claude Code sessions, plus the optional Claude status export. It coalesces bursts after about 225 ms of quiet, with a one-second limit before requesting another read. A read already under way can finish before the next one starts. The normal profile interval remains a fallback for time-based status changes, missing events and unavailable watches. **Agent Activity** shows the current update mode. A watcher notification is only a request to refresh. The original provider reader verifies the records.

**Private display** stops event subscriptions, releases the permission channel and removes live requests. Scheduled readings can still supply private counts. Decision data stays in memory. The same-user Windows named pipe checks both processes against the running executable and sign-in session. Daybreak does not save hook inputs in the briefing, question journal or notification history. Other processes running under the same Windows account and the original providers are outside this privacy boundary.

## Disconnect or move Daybreak

Choose **Disconnect** in Agent connections before moving or renaming the EXE. Daybreak removes only the matching entry. A previously absent settings file can remain as an empty JSON object. If the executable has already moved, inspect the provider’s hook list and remove only the Daybreak command that points to the old path.

- Codex uses `$CODEX_HOME/hooks.json`, normally `%USERPROFILE%\.codex\hooks.json`.
- Claude Code uses `$CLAUDE_CONFIG_DIR/settings.json`, normally `%USERPROFILE%\.claude\settings.json`.

Daybreak refuses a conflicting PermissionRequest group or a malformed or changed settings file. It leaves inline TOML, project and organisation settings alone. Keep the normal provider interface available. Neither provider is installed by Daybreak.
