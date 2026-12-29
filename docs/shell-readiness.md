# Independent shell readiness

Daybreak 3.0 adds an [opt-in Explorer replacement for a Windows 11 VM account](replacement.md). This page covers the windowed preview and the separate three-minute trial. Both keep Explorer on the original desktop.

## Start here

Open **Start → Shell settings** in the shell. The settings page brings together personalisation, the optional agent sidebar, previews, keyboard choices, projects and sessions. Choose **Place the agent sidebar on the left** or right-click the sidebar to switch edges. The preview opened inside Command Centre uses the host theme. The standalone preview and independent VM can choose a different theme after you close other built-in tools.

| Shortcut | Action |
| --- | --- |
| Ctrl+Space | Open or dismiss searchable Start |
| Ctrl+, | Open shell settings |
| Ctrl+Shift+Tab | Open the window switcher. Files keeps its own reverse-tab shortcut. |
| Ctrl+Alt+P | Open Agent Pulse |
| Ctrl+Shift+F | Search local files. In Files this searches the current folder tree. |
| Ctrl+Shift+A | Arrange windows |
| Ctrl+Shift+S | Save or restore a shell session |
| Ctrl+0 | Open Agent Activity |
| Ctrl+Shift+F11 | Return to Explorer from the supervised desktop |

Turn on the optional Windows shortcuts only inside the supervised trial. That desktop can handle Win for Start, Win+E for Files, Ctrl+Shift+Esc for Task Manager and Alt+Tab for cycling windows. The windowed preview never installs that handler. Right-click an app to manage its pin or window. Use **Switch windows** for overflow on short taskbars.

## What to try

![Shell preview with a calendar, weather, system meters, My Attention, reminders and notes](shell-212.png)

*The rendered examples use fictional data.*

1. Open **Agent Pulse → Choose agents**. Select local Codex conversations, Claude Code sessions, VS Code feeds or local JSON sources. **My Attention** lets you review, undo or acknowledge an answer for this session. You can draft and copy a reply for a supported question. Send it in the original conversation. Nothing in the shell sends an answer or approves a request.
2. Enable the agent sidebar in **Shell settings**. Selecting an agent highlights its entry in Pulse. **Agent Activity** retains filters, bookmarks and local rules. Private display hides agent details, clears the shell search and disables previews.
3. Open [Project Centre](shell-projects.md) to group folders, notes, reminders and selected agents into a workspace. Switch a work profile to adjust refresh intervals and weather. Attach a named shell session to restore windows after your confirmation.
4. Open **File search → Choose folders**. Select Names for local folders and Contents where appropriate. Test a typo, an extension filter or a phrase. Select **Show in folder** to reveal a verified result in Daybreak Files. These choices last for the shell session.
5. Drag desktop cards to move them. **Personalise → Widgets** controls visibility and resets positions. Save a session with **Shell appearance** to include the layout, sidebar and taskbar pins. Small desktops collapse secondary cards, leaving their tools in Start.
6. **Notes** and **Reminders** share a shell notebook. Choose **Save to this PC** to store both in `%LOCALAPPDATA%\Harten\Daybreak\shell-notebook.json`. Use **Load saved** explicitly in later sessions. Scratchpad remains temporary. Weather is off by default. Enabling it sends the coordinates you enter to Open-Meteo for the session.
7. **On-screen keyboard** edits an ordinary text field you select in a Daybreak tool. It leaves native applications, password fields and other desktops alone. The current layout uses US English.

## Where the supervised shell differs

| Area | Boundary |
| --- | --- |
| App launches | Start offers built-in tools and a small catalogue of Windows utilities supervised by the trial. Full installed-app launch, Chrome profile launch, arbitrary paths and desktop shortcut execution stay in Command Centre. |
| System tray | Shell controls and notifications are local. Native Explorer tray registrations, cross-desktop icons and Windows jump lists remain on the original desktop. |
| System management | Use Task Manager to inspect processes, then **Shell windows** to manage the trial’s own windows. Startup entries, host background process actions and priority changes stay outside the trial. |
| Projects and agents | Project folders expose recent files and branch labels. Git subprocesses, external conversation launches and direct answer delivery stay outside the trial. |
| Sign-in | Command Centre keeps its own sign-in recovery. The independent shell does not register itself as the Windows sign-in shell or load the Command Centre session. |

## Trial verification

The [Windows workflow](../.github/workflows/windows.yml) tests the packaged executable on a disposable hosted Windows runner. Its external UI Automation check locates named, focusable controls, searches Start, opens Calculator and verifies exit. The separate desktop test runs real applications and built-in tools, checks placement, keyboard registration, selection and cancellation, agent privacy, sessions, file content search and application cleanup. Failure exercises cover worker exit, heartbeat loss, simulated supervisor loss and withheld readiness.

A manual **Windows checks** workflow also runs the full 180-second timeout. It keeps a real app open through 36 tool cycles, 12 visits to Start and six sidebar cycles, then verifies the original Explorer window and an empty application job. The hosted tests require their own VM. Do not run the automated desktop-switch tests on your daily PC.

The [Windows 11 replacement checks](replacement.md#verification-boundary) exercise the portable sign-in package independently. Use a VM until sign-in, recovery, accessibility and hardware compatibility are proven on your Windows build.

[Back to the shell guide](../README.md#daybreak-shell)
