# Project Centre in the independent shell

Open **Project Centre** from Daybreak Shell. Projects in the shell are separate from Command Centre workspaces. The same controls work in the windowed preview and the supervised VM.

1. Choose **New project** and give the workspace a name.
2. Choose a work profile and optionally link a layout saved in **Sessions**.
3. Paste local folder paths, one per line, or use **Add current Files folder**. You can link up to eight folders below the root of a fixed local drive.
4. Tick agents already selected in the shell. Choose **Pulse** on the overview to select sources first. Only IDs are linked. Agent previews and conversation contents stay out of saved projects.
5. Add notes and one reminder per line. Choose **Apply** to use the project in this shell.

**Switch** changes projects and applies the linked profile. **Leave project** returns to default refresh settings. Use **Restore linked session** and review the confirmation to reopen tools and tabs. Only the supervised VM can reopen an approved native trial app. Switching projects alone never launches apps.

Use **Refresh** or **F5** to rescan linked folders. The overview shows up to twelve recently modified files and available Git branch labels. Select a row to reveal it in Daybreak Files. Branch inspection reads Git metadata locally. Changes and commit history require Command Centre because the shell does not start Git processes.

## Work profiles

| Profile | Desktop meters | Agent Pulse | Weather |
| --- | --- | --- | --- |
| Default | 1 s | 5 s | Normal |
| Coding | 2 s | 5 s | Normal |
| Gaming | 10 s | 30 s | Paused |
| Deep work | 5 s | 10 s | Paused |

The profile button on the overview makes a temporary change. **Edit project** changes the linked profile. These profiles leave Windows process priorities and startup choices alone.

## Storage and privacy

New projects and edits stay in memory by default. Choose **Save to PC** and confirm to store a plain-text copy of the current project in %LOCALAPPDATA%\Harten\Daybreak\shell-projects.json. Up to 24 projects fit in the library. Saved copies include notes, reminders, folder paths and linked IDs. Keep sensitive information out of notes.

Use **Switch → Open saved projects** to load a saved copy or forget it. **Remove from session** leaves a saved copy on disk. Removing a project never deletes source folders, agent sessions or saved layouts. Private display hides Project Centre and clears any open project draft.

[Back to Daybreak](../README.md)
