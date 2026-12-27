# Local automation

Open **Agent Activity → Rules** in Command Centre or Daybreak Shell. Start with a preset or choose **New rule**. There are no active rules on a new installation.

## Try it

![A sample VS Code completion rule preview in the Harten theme](automation.png)

1. Select **Work completed**. This starts a draft that bookmarks completions.
2. Under **Watch**, choose all selected agents, a provider or an individual agent. A provider rule follows your current selection for that provider.
3. Choose **Test rule**. Daybreak shows the outcome for a fictional change in a separate, temporary session. This leaves your actual activity and notifications untouched.
4. Choose **Save rule**. The next matching completion appears in **Saved** in Agent Activity. You can remove the bookmark there.

## Events

| When | What counts |
| --- | --- |
| Needs input | A selected agent enters the waiting state. |
| New question in Codex | A newly observed pending question, including when a thread continues working. Questions from the same batch share a notification. |
| Error | The provider reports a transition into an error state. |
| Work completed | A provider marks an idle result complete. A newer completed report can also match. Reports older than 24 hours are ignored. |
| Work started | An agent becomes active. Routine progress while already active stays quiet. |
| Updates stopped | An agent becomes stale, including when its last update ages out. |

Rules work with the changes Daybreak actually observes. Availability depends on what the provider reports. The first reading after startup, a selection change, resuming or recovering an unavailable source establishes a baseline. Rules do not replay earlier work. Private display suppresses rules and clears the session timeline.

## Actions

- **Notify me** adds a Daybreak notification. Quiet mode controls banners.
- **Bookmark in Activity** automatically saves the matching update in the current session. The timeline holds up to 100 bookmarks. Remove one to free a slot.
- **Suggest** adds a notification and offers a button in **Suggested**. You choose whether to open Performance, Control Centre, Task Manager or Daybreak Files. No tool opens automatically.

Rules cannot execute scripts, follow URLs, read arbitrary files, change system settings or send a reply. The engine only uses selected status changes, timestamps, agent IDs and question identifiers. It makes no network or model calls.

## Manage and reset

Use **Edit**, **Disable** or **Remove** beside a rule. **Pause all** stops processing without deleting your rules. Tests still work while paused. Removing a rule leaves existing bookmarks intact.

Command Centre saves up to 24 rules and the pause setting in `%LOCALAPPDATA%\Harten\Daybreak\activity-rules.json`. Individual rules store the selected agent ID. Agent titles, transcript text and activity history stay out of the settings file. If the settings are unreadable, Daybreak disables rules and preserves the file. Quit Daybreak, move the file aside and restart to begin again.

The independent shell and its preview keep their own rules in memory for the session. Closing the shell discards them.

[Agent providers](agent-providers.md) · [Back to Daybreak](../README.md)
