# Harten Daybreak

[Desktop 4.0 coverage, acceptance checks and Windows differences](docs/desktop-4.md)

A Windows 11 desktop with [application switching](#application-switching), [named workspaces](#workspaces), a [searchable Start menu](#daybreak-start), [four themes](#themes) and optional [Agent Pulse](#agent-pulse-for-codex) for Codex and local status feeds. Classic and [Command Centre](#command-centre) run alongside Explorer. The portable ZIP also includes an [opt-in independent shell](docs/replacement.md) for a separate Windows 11 VM account. Built with C# and WPF.

[Download for Windows](https://github.com/lavann/Harten-Daybreak/releases/latest) · [Changelog](CHANGELOG.md) · [Project Workspaces](#project-workspaces) · [My Attention](#my-attention) · [Roadmap](ROADMAP.md) · [Contribute](CONTRIBUTING.md) · [Connect your own tool](docs/agent-providers.md) · [Fork on GitHub](https://github.com/lavann/Harten-Daybreak/fork)

![Harten Daybreak preview with Agent Pulse, a calendar, weather, four usage meters, reminders, a note and an app dock over a sunrise](docs/preview.png)

*The preview is rendered by the app with fictional activity. Agent Pulse and weather start off. Notes and reminders start empty.*

## Live agent updates and decisions

Daybreak 3.3 watches selected Codex and Claude Code sessions locally. Choose **Start → Agent connections** or **My Attention → Connections** to see live status and connect permission hooks. Monitoring works without hooks and makes no model requests.

**Review permission** shows a single live operation. Read the request and choose **Allow once**, **Deny** or **Leave to provider**. An approval needs a second confirmation. The original provider handles unrecognised, expired and disconnected requests. **Answer** remains separate and sends a verified Codex question reply only when you choose to send.

See [Agent connections](docs/agent-connections.md) for provider setup, supported requests and how to disconnect.

## Daily briefing

Click **Daily briefing** beneath the agent widget, **Brief** on the agent sidebar, or **Start → Tools → Daily briefing**. In the independent shell choose **Start → Agents → Daily briefing**. The desktop shows the number of sources with updates and the number of observed completions. The full window opens when you choose it.

![Daily briefing showing a fictional question, a build error, a report and running work](docs/briefing.png)

1. Select **Sources** to follow local Codex conversations, Claude Code, VS Code or status feeds. All selected sources are included, even while a workspace filters Agent Pulse.
2. Read the oldest unanswered question first. **View question**, **View error** and **Review report** locate the corresponding item in My Attention. An open question stays visible even if its agent keeps working. A queued answer has its own delivery label.
3. Choose **Overnight** for changes since the most recent 18:00 local time, **24 hours** or **7 days**. Decisions, errors, reviews and running work always reflect current status. **Updated** groups progress by source. A source may complete multiple tasks. Stale and incomplete sources show a warning.
4. Use **Resume** to return to the most recently updated active source, or a recent idle source when none is running. Command Centre opens a verified Codex thread or highlights a source in Agent Activity. The independent shell locates the agent in Pulse. Use **Project Centre** or **Sessions** to review a workspace or saved layout before restoring it.
5. **Mark caught up** on the latest Overview saves the displayed reading time. It never answers, reviews or dismisses pending work. **Reset** clears the checkpoint. **F5** refreshes the reading. **Esc** closes the briefing.

The first visit covers the past 24 hours. Classic and Command Centre retain up to 512 observations over seven days in `%LOCALAPPDATA%\Harten\Daybreak\briefing.json`. This file contains source identifiers, states and timestamps, including the checkpoint. Treat it as private. Removing a source drops its history on the next non-private configuration. Private display shows counts, hides links and pauses collection. The preview and independent shell use separate in-memory history. To clear all saved progress, exit Daybreak and remove only `briefing.json`.

The briefing uses local readings and the existing inbox. It makes no model requests. It can pick up a source’s latest update after Daybreak has been closed, but cannot reconstruct every intermediate change. An earlier completion may have a timestamp without a summary because the history stores no message text.

## Sessions

Open **Sessions** in Daybreak Start, the sidebar menu or the system tray. Arrange your apps, open the folders you need in Daybreak Files and select **Save current**. Enter a name, choose which apps and tabs to include and select **Save**. Use the session name to switch between saved layouts. **Restore selected** brings the checked items back. Untick **Reopen missing apps** to arrange only apps that are already running.

![Session checklist with fictional apps and two Files tabs, including a split view](docs/sessions.png)

**After a reboot.** Open **Sessions → Sign-in** in Command Centre, choose an option and select **Apply**. Upgrades default to manual recovery.

| Option | Behaviour |
| --- | --- |
| Manual only | Save named sessions when you choose. Stops automatic checkpoints and removes Daybreak’s own startup entry. Existing saved sessions remain available. |
| Review before restoring | Start Daybreak when you sign in and show the last session as a checklist. Close the checklist to skip the restore. |
| Restore automatically | Start Daybreak, wait seven seconds for other startup apps, then restore eligible apps, layouts and local Files tabs. If Daybreak is recovering from an interruption, it offers a checklist first. |

The two sign-in options use a [Windows startup entry for your account](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys). Keep the executable at the same location. Before moving or uninstalling it, choose **Manual only**. Windows can delay or disable startup. Opening Daybreak yourself does not trigger automatic restoration.

**What gets restored**

- Daybreak reuses matching windows and remaps layouts to available displays. It can reopen a verified Windows app catalogue entry or an exact Chrome Stable profile. A supported installed executable identified by its path and fingerprint can reopen only during a manual restore. Other windows are layout-only. A missing app is launched at most once per identity. Ambiguous matches are skipped.
- Browsers and editors manage their own tabs, documents and unsaved work. Daybreak never saves passwords, command lines, terminal jobs, browser pages or file contents in a session. A restored Chrome profile can open with a blank window.
- Daybreak Files restores up to 16 local tabs, split views, active pane, sorting and thumbnail size. Existing tabs are reused where possible. Active edits or transfers can postpone restoration. Missing folders, network shares and mapped drives are skipped. Reconnect a missing drive and retry. Folder scans have a combined limit of 100,000 entries, 32 million path characters and 15 seconds.
- Use **Win+Tab** to choose a Windows virtual desktop before restoring. Daybreak works on the active desktop. It keeps up to eight earlier desktop layouts when Windows supplies distinct desktop IDs. It does not switch desktops automatically or recreate Windows virtual desktops at sign-in.
- With sign-in recovery on, Daybreak checks for a new snapshot about every 30 seconds and checks for tab changes more frequently. A stable snapshot survives an empty scan. **Before sign-in** preserves a copy from the start of the last recovery. When a previously observed app exits with an error code, Daybreak can preserve a **Before app exit** copy for manual recovery. An error code can also mean cancellation. Daybreak never automatically restarts a crashed app mid-session.

**Workspace links.** Choose a workspace while saving or editing a named session. A successful full workspace restore brings back the linked Files tabs. Its own app and work-profile choices still govern what the workspace launches. Tick **Keep separate taskbar pins and gallery widgets** to start that workspace with a copy of your usual pins and gallery. Subsequent changes stay separate. Switching to an unlinked workspace restores your defaults. **…** lets you edit, replace, copy or forget a session.

**Independent shell.** Choose **Start → Sessions** or press **Ctrl+Shift+S**. Save a named collection of built-in tools and local Files tabs. You can include shell appearance and the supervised VM’s approved apps. The windowed preview skips native apps. Reopen a saved session explicitly the next time you enter the shell. Scratchpad text, agent history, account settings and unsaved documents are excluded. These sessions never register the shell with Windows or change Command Centre’s sign-in behaviour.

**Privacy and storage.** Private display and numbered windows pause desktop session capture and restoration. Daybreak saves up to 32 named sessions per mode under `%LOCALAPPDATA%\Harten\Daybreak`. Treat `sessions.json` and `shell-sessions.json` as private. They can contain local paths, app names, hashed matching keys, window geometry and, when requested, shell wallpaper paths. Workspace-specific copies live under `workspace-<id>`. Forgetting a session never deletes the underlying files or these separate customisations.

## Agent Activity

Click **Activity** on the sidebar or search for **Agent Activity** in Daybreak Start. In the shell preview and independent desktop choose **Start → Agent Activity** or press **Ctrl+0**. You can also open Activity from the tray or assign a custom shortcut in **Personalise**.

![Activity timeline showing a Claude Code approval request, a bookmarked Codex completion and a failed VS Code task with a suggested action](docs/activity.png)

*The examples here use fictional activity. Monitoring uses local data without an API key, subscription or inference call.*

**Choose sources** opens the Agent Pulse picker. Select the sources to follow and press **Save**. Command Centre uses the same selection as Agent Pulse across workspaces. The independent shell starts empty. Its selection and automation rules expire when you close the shell.

| Source | Getting started |
| --- | --- |
| [Codex](#agent-pulse-for-codex) | Choose local conversations under **Threads**, or open **Subagents** or **Reviews**. Command Centre can open a Codex conversation directly. |
| [Claude Code](docs/claude-code.md) | Under **Sources**, choose the latest session or a session identifier. Status comes from local transcript markers or an optional export. Connect the optional hook to review supported permissions. Answer ordinary questions in Claude Code. |
| [VS Code](docs/vs-code.md) | Install **Harten.Daybreak.Code.vsix** from the Windows release ZIP. Choose **VS Code · All windows** or a workspace code under **Sources**. The extension reports task and debugger events. It does not read Copilot chat, source code or terminal output. |
| [Local JSON](docs/agent-providers.md) | Add a status feed to the Daybreak folder and select its entries. |

**Timeline** shows the first reading and changes observed during this session. **Now** shows the current selection. Filter by source, status or text. Use the star to save an event. The last 400 events include up to 100 bookmarks. **Clear history** keeps bookmarks. Disconnecting a source clears its rows. Private display clears all history and suppresses automation. A picker still shows source names when you open it.

**Rules** opens [local automation](docs/automation.md). For example, choose **Work completed**, select **VS Code**, test the rule and save it to bookmark future successful builds. Rules can also send a notification or suggest opening a Daybreak tool. Click the suggestion to open it. No rule sends a reply, approves an action or executes a supplied command.

**Ctrl+K** searches a fixed set of local commands. Type a tool name and press **Enter**. **Ctrl+F** focuses search, **F5** refreshes and **Esc** clears a query or closes the window. The shell keeps external conversations closed.

## Performance

Open **Performance** in Daybreak Start, Control Centre or the [tray](docs/tray-compatibility.md). In the independent shell use **Ctrl+3** for Performance, **Ctrl+8** for Control Centre and **Ctrl+9** for Task Manager and [Resource Intelligence](#resource-intelligence). Use **Ctrl+Tab** in the shell to return to a minimised tool.

![Daybreak Performance with fictional resource readings and index statistics](docs/performance.png)

- The first two graphs cover the last minute of Daybreak activity. They scale independently. The figures include the separate recovery guard when available. CPU is the share of total processor capacity since the preceding reading. A dash means a baseline or counter is missing.
- RAM adds the working sets and can count shared pages twice. Private bytes measure committed memory. The [Windows memory counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex) differ from the managed heap and allocation rate for the app.
- **Whole PC** shows system totals. **Search index** shows the last build time, watcher count and whether the update was incremental. It never lists file names. **Pause**, minimise or close to stop dashboard sampling. Session history stays in memory.
- Desktop CPU and memory gauges follow the [adaptive refresh schedule](#adaptive-refresh). By default, detailed drive and network readings are at least eight seconds apart while visible. An active work profile sets the baseline for both.
- **Windows events** shows how many window changes arrived, how often Daybreak scanned for windows and how many results changed the app list. The latest duration includes discovery and updating the list. It excludes the batching delay and screen composition. These counters reset when window tracking restarts.

Command Centre and the independent desktop batch window notifications for 30 ms and check again every 30 seconds for missed changes. **Polling fallback** means Windows could not register every required notification, so Daybreak checks once a second. Events only request a fresh inventory. Existing checks on identity, privacy and window eligibility still apply. The recovery heartbeat runs independently.

See the [window benchmark](docs/window-updates.md) for the test method, limitations and comparison with WinRust.

### Adaptive refresh

Look for **Live**, **Idle** or **Covered** and the interval beside it. Command Centre and the independent shell use the same rules.

| View | Live | Idle after 60 s without input | Covered |
| --- | ---: | ---: | ---: |
| Performance, process list and Daybreak CPU | 2 s | 6 s | 12 s |
| Resource Intelligence memory | 10 s | 10 s | 30 s |
| Desktop meters | 2 s in Command Centre, 1 s in the shell, or the profile interval | At least 6 s | At least 12 s or three times the baseline, whichever is longer |

Daybreak reads the [time of the last Windows input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo). It records no keys or pointer paths. A single foreground window must cover the whole monitored area for the slower rate. Partial overlaps and uncertain stacking order keep the visible rate. A hidden meter can also use the slower rate.

Activating a slowed diagnostics window requests a fresh reading. Otherwise the next normal timer tick checks for activity and exposure. Minimising or pausing a diagnostics window stops its sampling. The rates leave the clock, keyboard shortcuts, agent notifications and recovery heartbeat on their existing schedules.

Every test run checks warmed-up search and sampler budgets with synthetic data. A median of 250 ms or more or allocations of 4 MiB per query for 10,000 names fail the search check. The sampler check requires a median below 10 ms and fewer than 64 KiB per reading. These checks catch major regressions. Actual usage depends on the machine, open apps and enabled features.

## Desktop and personalisation

Right-click an empty part of the Daybreak desktop and choose **Hide desktop icons**. Use **Show desktop icons** to bring them back. Both actions preserve files, saved icon positions and the weekday and widgets. Command Centre remembers the choice. The independent shell keeps it for this session.

In **Command Centre**, search for **Personalise desktop** in Daybreak Start or open **Settings → Command Centre → Personalise**. Tick **Use the Daybreak desktop** and select **Apply**. The new layer sits behind your apps. Turn it off to reveal Explorer’s desktop again. Upgrades keep the existing layout and the Windows wallpaper stays unchanged.

![The Desktop page of Personalise showing display and workspace choices, sunrise preview and four wallpaper options](docs/personalise.png)

In **Daybreak Shell**, choose **Personalise** in the top bar. The windowed preview and supervised trial start with desktop icons off. Your changes last until the shell closes. A folder you create or a file you change on disk remains on disk after the trial.

| Page | What you can do |
| --- | --- |
| Desktop | Show icons on the main display. Choose Sunrise, Forest, Dusk, Ocean or a local JPG or PNG up to 16 MiB. Choose a display, then set a default or workspace picture. **Use default** clears an override. Missing pictures fall back to Sunrise. |
| Taskbar | Choose **Top** or **Bottom**, then **Compact**, **Standard** or **Large**. Auto-hide leaves a narrow strip at the edge. Hover or tap to reveal it. Windows taskbar and sidebar preferences are separate. |
| Widgets | Show or hide built-in tiles. Open the [widget gallery](docs/widgets.md) to add a focus timer, a UTC clock, a week view or a custom JSON card. Gallery changes save independently. |
| Shortcuts | Assign Ctrl+Alt and a letter or digit to a Daybreak action. Choose **Off** to release a key. Command Centre uses global shortcuts while running. Shell shortcuts work while the shell or one of its tools has focus. Recovery keys stay reserved. |

**Desktop actions.** Right-click a blank area for **New folder**, **Refresh**, **Personalise** and the gallery. Drag icons to move or swap them, or reset their positions from the menu. The main display lists up to 512 eligible local entries from your Desktop and the shared Public Desktop, with personal items taking precedence. New folders go into your own Desktop. Use Daybreak Files to browse additional items. Hidden, system, linked and online-only items can be omitted. The regular desktop and active replacement shell use Windows associations and ask before opening shortcuts. Preview and trial sessions show files in Files. Use Ctrl+C, Ctrl+X and Ctrl+V on personal icons, F2 to rename and Delete to request recycling. Public items can be copied. Only open programs and scripts you trust.

Right-click the desktop to arrange icons by name, type, size or date. In the Daybreak-hosted system tray choose **Organise tray icons** to hide, show or move icons within the current registration session. Reset restores host order. Apps control whether they register icons.

**Taskbar shortcuts.** When Daybreak handles the Windows key, Win+1 through Win+0 address the first ten app slots. Modified combinations pass through. Hold a dragged file over a running app for half a second, then drop into the raised app. Middle-click asks supported apps to open another window. Right-click the clock for a calendar. With keyboard focus on the taskbar, press 1–9 or 0 for the first ten app slots. Command Centre includes Close window and Close all windows in app menus. Windows can still prompt to save work.

**Workspaces.** Command Centre follows the last successful saved workspace restore, including layout undo. Shell offers separate **Default**, **Focus** and **Personal** wallpaper choices for the session. Selecting one and applying it switches the background. Shell never reads your Command Centre workspaces.

**Privacy and reset.** Private display hides desktop icons and gallery widgets in Command Centre. Personalisation saves local picture paths and settings in `desktop.json`, hashed icon positions in `desktop-icons-*.json` and gallery data in `widgets.json` under `%LOCALAPPDATA%\Harten\Daybreak`. You can quit Daybreak and move those files aside to reset personalisation. Built-in desktop widgets retain their existing settings.

## Pin groups and shortcuts

In Pinned, right-click a supported entry to assign a group or move it within the group. Search for the group name to find its members. Ctrl+G and Ctrl+Shift+Up or Down also work on selected pins in Command Centre. Pin groups are local. Independent Start groups are session-only.

When Daybreak handles the Windows key, Win+Z opens Arrange and Win+R opens the Run box. Quote an executable path that includes spaces when passing arguments. Run never saves a command history. Selecting Left or Right in Arrange offers a second window for the opposite half.

## Playback and external displays

In Control Centre, choose **Mixer → Playback devices** to review connected output levels, including non-default devices. Set volume or mute after confirmation. Windows still owns default and per-app routing. Only **Displays → DDC brightness** queries an external monitor. The action requires one physical panel, reported brightness support and a matching device on readback. Some docks and monitors do not expose these controls. Daybreak does not change GPU routing.

## System tools

Search Start for **System tools**, or open **Control Centre → Overview → System tools**. This works on the normal desktop and the active replacement shell. Windows settings and management consoles still depend on the installed Windows components. Screen capture and clipboard history shortcuts are offered on the Explorer desktop.

The **Services** and **Processes** tabs take a snapshot on demand. Press F5 to refresh or Ctrl+F to search. Process rows include the thread count and parent when its start time rules out PID reuse. Service rows sharing a process show its working set once. Shared pages can also appear in other processes, so these figures do not add up to physical RAM used. Stopped services have no live process. Select a host and Manage to inspect a service. Start, Stop, Manual and Automatic require confirmation and existing permissions. Use Processes → Details for a child tree and CPU affinity on eligible apps. Processor selection is temporary and can reduce performance. Daybreak does not change service startup or hardware settings when displaying this view.

Session actions ask before proceeding. Save work and finish transfers and scans before signing out, restarting or shutting down. Daybreak asks Windows to close normally and does not force apps to exit.

## Arrange windows

**Codex quota** is available under **Settings → Application switching → Show Codex quota on the taskbar**. The ring shows the lowest percentage remaining across active limits. It turns amber at 25% and red at 10%. Hover or click to see the individual limits, local reset times and when Codex reported them. A dim diamond means there is no current reading. The setting is off by default. The independent desktop reads it at startup.

Daybreak checks the ends of up to eight recent local Codex session logs every 30 seconds, including sessions outside the Pulse selection. This is a local snapshot, so account changes and usage elsewhere can take until the next Codex report to appear. Daybreak makes no account requests and stores no conversation text for the meter.

In **Command Centre**, click the layout icon on the Daybreak taskbar, right-click the sidebar and choose **Arrange windows**, or search for it in Daybreak Start. You can also highlight a window in **Open windows** and use the layout icon in the header. The running-app setting controls whether external windows are listed.

In **Daybreak Shell**, use the layout icon on the taskbar or choose **Arrange** in Start. Press **Ctrl+Shift+A** while the shell or one of its tools has focus. The windowed preview only arranges its own tools. The VM desktop can also arrange its own launched Windows apps.

![Arrange windows with a landscape primary, a second landscape display and a portrait display](docs/arrange.png)

*The picker above uses simulated displays and fictional windows.*

1. Choose a window. Its current display, state and size appear below the list.
2. Choose a destination. **Move here** transfers the window with proportional sizing and position. Choose a zone instead to place it directly in a half, corner, third, two-thirds, centred region or the full usable area. The taskbar and other reserved areas stay free.
3. Use **Minimise**, **Maximise** or **Restore** for state changes. In the independent trial, **Maximise** fills the available area between the shell controls. Windows with fixed dimensions can be moved or centred when they fit. Some apps enforce minimum sizes or refuse placement.
4. **Undo** restores the last placement for the selected window. Select **Done** to leave the panel. Placements for Undo are held in memory. If a window closes or becomes unavailable, choose a new target.

While the panel has focus, use **Ctrl+Left**, **Ctrl+Right**, **Ctrl+Up** and **Ctrl+Down** to snap, **Ctrl+Z** to undo, **F5** to refresh or **Esc** to close it.

![Windows Notepad left and Daybreak Scratchpad right on the independent desktop](docs/snapped-vm.png)

*Captured during a [disposable VM rehearsal](https://github.com/lavann/Harten-Daybreak/actions/runs/51998382154) on one real display with sample text. The release test checks that both windows are reachable and that Undo restores both placements.*

### Desks and pairs

Choose **Arrange windows → Desks** to save visible eligible windows in one of four session slots. **Recall** restores positions and leaves other windows alone. **Switch** asks first and minimises others only if every saved window returned. Closed apps stay closed. A successful side-by-side placement records the last pair. Daybreak forgets these groups when the arrangement session ends.

Command Centre can request Windows Task View, a new desktop or a desktop switch through Windows shortcuts. The independent shell uses the session groups above. These groups do not isolate processes or create Windows virtual desktops.

### Side by side and edge snapping

In **Arrange windows**, select the window you want on the left. Pick the other window in the dropdown, choose a display and click **Side by side**. Select either window to undo its placement. Both windows must be resizable and able to fit their half. You can arrange **Disk usage** or **Search in folder** beside **Daybreak Files**.

For mouse snapping, tick **Edge snapping** and **Sides without Shift**. Drag a resizable window by its title bar to the left or right edge and release it. Hold **Shift** while dragging to a corner for a quarter, to the top to fill the available area or to the bottom for the lower half. Move away from the edge or press Esc to cancel. Untick **Sides without Shift** to require Shift for every zone.

Both options start off on new installations. Command Centre saves your choices. The independent desktop reads those settings at startup. Changes made in its Arrange panel apply to that session. The windowed preview and trial keep temporary settings.

### Additional displays

In **Settings → Command Centre**, enable the Daybreak taskbar and **Show taskbars on additional displays**. Each extra bar lists windows on its display. The primary bar retains windows from screens without a Daybreak bar. The sidebar menu and **Ctrl+Alt+W** keep the combined list. To remove just the additional bars, untick the option or right-click a secondary bar and select **Hide secondary taskbars**.

The independent VM desktop creates a background and compact controls on each extra display. Its primary display keeps the full taskbar, tray and return control. Keep the emergency shortcut **Ctrl+Shift+F11** available. The windowed preview leaves the existing desktop in place.

## Taskbar and notifications

**Command Centre** keeps your sidebar. In **Settings → Command Centre → Taskbar and notifications**, select a mode and save. Existing installations keep their previous layout.

| Mode | What you see |
| --- | --- |
| **Windows** | The Windows taskbar and your Daybreak sidebar. This is the default for Command Centre. |
| **Companion** | The Daybreak taskbar alongside the Windows taskbar. Windows auto-hide is optional. |
| **Daybreak only** | Daybreak hides the Windows taskbar where it has a replacement. Explorer still runs the desktop. |

![Taskbar choices and recovery shortcut in the Harten theme](docs/taskbar-modes.png)

Right-click the sidebar or empty space on the primary taskbar for **Use Daybreak taskbar only** or **Restore Windows taskbar**. You can also restore Windows from **System tray**. Start, Files, Arrange, grouped app buttons, Open windows, the tray, notifications and clock share the primary display. Extra bars use the same window scan.

Right-click **empty space** on any Daybreak taskbar and select **Auto-hide Daybreak taskbar**. Point at the thin strip on its screen edge to bring it back. Select the checked item again to keep the bar visible. This affects all Daybreak taskbars on that desktop. The sidebar and Windows taskbar have separate settings. Command Centre remembers the same choice as **Personalise desktop**. The independent shell keeps its own session setting.

### Pin to taskbar

With application switching enabled, **right-click a running app → Pin to taskbar**. This also works on a row in **Open windows** while the Daybreak taskbar is on. Use **Shift+F10** on a focused app for the same menu. Pins stay on the bar after the app closes or Daybreak restarts. A click switches to an open instance, minimises the active window, offers a choice of windows or reopens the app. Right-click again for **Unpin from taskbar**. Start favourites are separate.

Daybreak stores up to 40 pins in `%LOCALAPPDATA%\Harten\Daybreak\taskbar-pins.json`. It saves app names and identifiers, including distinct Chrome profile identities when available. For an app outside the Windows catalogue, it can save a local executable path and file hash. A changed executable needs a fresh pin. Pins never replay a command line or capture open documents. Unverifiable targets are declined.

### Organise taskbar apps

Hold the left mouse button on an app icon, drag along the bar and release at the highlighted insertion line. Hover near either end of a crowded row to scroll. Press **Esc** or drop outside the app row to cancel. For a single step, right-click the icon and choose **Move left** or **Move right**, or focus it and press **Ctrl+Shift+Left** or **Ctrl+Shift+Right**. Start and the system controls stay fixed.

In Command Centre, a group moves as one button. Pinned and running apps can sit beside each other in any order. Unpinned positions last while the app is running in the current layout. Pin an app to keep its place among your pins after restarting. Displays share the order and each shows its own running apps. Workspaces with separate pins save their own order.

In Daybreak Shell, drag built-in tools and running windows in the same row. Save a session with **Shell appearance** to keep the order of pinned built-in tools. Installed application pins and their positions last for the current shell session.

### Daybreak shortcuts and previews

Open **Settings → Command Centre → Taskbar and notifications → Daybreak only**. The three keyboard options are independent and start off. Enable the ones you want and save. Application switching needs to be on for Alt+Tab, previews and jump lists.

| Gesture | What happens |
| --- | --- |
| Tap either **Windows key** | Toggle Daybreak Start over the primary taskbar, ready to search. Other shortcuts, such as Win+R, keep their usual actions. |
| **Ctrl+Shift+Esc** | Open Daybreak Task Manager when enabled under **Daybreak only**. You can still open Windows Task Manager from Start or Daybreak Task Manager. |
| **Win+E** | Open or restore [Daybreak Files](#daybreak-files) when its own option is on. Otherwise Windows opens File Explorer. |
| **Alt+Tab** | Switch to the previous window. Hold Alt for the window picker. Tap Tab to move forward, or Shift+Tab to move back. Release Alt to switch or press Esc to cancel. |
| Hover over a running app | Preview its windows. Select a card to switch. Use the wheel or arrows for more than four windows. |
| **Right-click** or **Shift+F10** on an app | Pin or unpin, launch supported apps, choose a specific window or open a recent item. |

**Previews and jump lists** are available on primary and additional Daybreak taskbars, including in Companion. Turn either off under **Application switching**. Private display and numbered windows suppress live thumbnails and document lookups. Minimized, protected or unavailable windows can show a fallback instead of a live image. Windows [composes thumbnails](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmregisterthumbnail) directly. Daybreak saves no screenshots.

![Fictional taskbar jump list in the Harten theme](docs/jump-list.png)

Windows [provides automatic lists](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-iapplicationdocumentlists) for some apps. Daybreak can show up to six verified local documents, media files or folders from Recent or Frequent. They open with the default Windows association. App-specific tasks, pinned destinations and browser history are excluded. The menu still offers **Pin** or **Unpin** when you turn jump lists off.

The keyboard options use a [local Windows shortcut handler](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc) while the guarded taskbar is running. It tracks shortcut gestures and passes actions to Daybreak. It never translates keystrokes into text or records a key history. Elevated apps and secure desktops can restrict shortcuts and switching. Return to **Companion**, quit or press **Ctrl+Alt+Shift+F11** to release the shortcuts to Windows. Existing Start and open-window shortcuts remain available.

### Restore Windows

Press **Ctrl+Alt+Shift+F11** to leave Daybreak only, even if the main interface is stuck. The recovery process must claim this shortcut before it hides anything. A separate instance of Daybreak watches the main process, its UI heartbeat and its replacement bars. On exit, a lost bar or about eight seconds without a heartbeat it brings Explorer’s taskbar back. Normal exit preserves your selected mode for next time. After a crash the next launch uses Companion. Windows auto-hide stays enabled if you already had it on. Move to the usual edge to reveal the restored bar.

This mode uses Windows shell compatibility behaviour that can change across Windows builds. Classic and Preview release the replacement. If Windows cannot reserve a bar or start the guard, Daybreak leaves the Windows taskbar available. If both processes are stopped together, open Task Manager with **Ctrl+Shift+Esc** and restart Windows Explorer. Open Daybreak again to check any outstanding recovery record.

**Daybreak Shell** includes its own taskbar in the windowed preview and the [temporary desktop](#disposable-vm-trial). In the VM it stays above maximised apps. Use the tray’s **Explorer** button to end the trial or press **Ctrl+Shift+F11**. Unsaved work is discarded on return.

| System tray | Notifications |
| --- | --- |
| ![Daybreak tray with sample system readings](docs/daybreak-tray.png) | ![Notification history with sample alerts](docs/daybreak-notifications.png) |

*Illustrative readings and activity in the Harten theme.*

### Codex sidebar

With the **Daybreak taskbar** enabled, the sidebar shows your agents on either edge. Right-click the sidebar and choose **Move to left edge** or **Move to right edge**. The reveal strip moves with the sidebar and your fixed or auto-hide setting stays the same. You can also choose **Settings → Desktop profile → Main display**.

Select **Codex** for Agent Pulse or the bell for My Attention. Waiting and error items come first, followed by active agents. Scroll to see the rest. Hover over a shortcut to see the thread name and status. Click to open its Codex conversation. Status-only entries open Pulse. Private display hides the individual shortcuts.

**Choose** changes your selection and the briefcase opens Project Centre. Right-click the sidebar for workspaces, notes, reminders, settings and other commands. The keyboard button moves down to the taskbar. Hide the Daybreak taskbar and the full sidebar returns automatically.

In the independent shell, right-click the agent sidebar to change sides, or choose **Shell settings → Place the agent sidebar on the left**. Saving a shell session with its appearance also saves the sidebar position.

In Companion with Daybreak at the bottom, when the Windows auto-hide taskbar appears along the bottom of the primary display, Daybreak moves above it. When Windows hides again, Daybreak returns to its normal position. The available space for applications stays the same during this movement.

### System tray

Open the **chevron** on the taskbar or full sidebar. In Command Centre you can also search for **Daybreak tray** in Start. Check network and battery status, adjust volume, mute the default sound device or change supported built-in display brightness. Device changes apply to Windows and stay in effect after Daybreak closes. Unavailable controls are hidden or disabled. Use **F5** to refresh or **Esc** to close.

**Daybreak only** hosts compatible app icons directly in **System tray → Tray apps**. Click or double-click an icon to use its app, or right-click for the app’s menu. The tray requests fresh registrations as it starts and releases them back to Windows on exit. Some apps only register at launch, use a different protocol or run at a different privilege level. Restart that app or choose **Restore Windows taskbar** for access through Explorer. Icon titles and images stay in memory. Private display and private window titles hide the icon list.

In Windows and Companion modes, **Show Windows icons** requests accessible icons from Explorer’s notification area. Use **Windows tray** or **Win+B** to reach the original overflow menu. The independent VM desktop has a separate tray for shell tools and trial apps.

### Notification centre

Filter Daybreak cards by text or unread status. Mark all read and Clear all act on the whole feed. The media buttons send previous, play/pause and next to the active media session. **Windows history** in Command Centre requests the Windows notification panel with Win+N. System notifications are not copied into Daybreak.

Click the **bell** or select **Notifications** in the tray. Daybreak keeps up to 50 notification cards in memory per session. Select a row to mark it read and follow its action if available. Dismiss a single entry, mark everything read or clear the history. Clearing the history leaves My Attention and its outstanding questions intact.

**My Attention** groups new alerts into one card. The taskbar badge counts each unread item on that card plus other unread notifications. A later report from the same agent replaces the old report. Separate unanswered questions still count individually. Opening the full inbox reads its alert. The sidebar keeps counting pending work until you review it, answer it or the agent moves on. Previously unanswered questions stay visible while the agent works.

- **Command Centre** reports workspace restores, file operations, network and low battery transitions, and new My Attention items. Attention alerts use counts, never conversation text. Private display suppresses them.
- **The shell** has its own history for apps, tools, files and system changes. Opening or closing a tool updates the history silently.
- **Quiet mode** pauses banners while unread badges and history keep working. Toggle it with the moon button. The desktop preference is saved locally. The preview and trial have their own temporary preferences.

Daybreak does not read other apps’ Windows notification messages. Third-party notifications remain in Windows.

![Daybreak tray and taskbar in a Windows Server guest](docs/tray-vm.png)

*Captured during the [disposable VM rehearsal](https://github.com/lavann/Harten-Daybreak/actions/runs/51994377018). The VM has no audio device. Capture code was limited to the rehearsal.*

## Daybreak Files

### Folder sizes

Open **… → Show folder sizes** or right-click the **Size** heading. The option is off by default. Command Centre and the independent desktop remember the same per-user choice across restarts. Only the switch is stored in `files-view.json`. The temporary shell trial and preview keep changes in memory.

- The Size column adds up the lengths of local files in a folder and its descendants, including accessible hidden files. Each file name contributes its own length. **Explore disk usage** measures allocated storage and accounts for hard links, so its total can differ.
- **…** means calculating, **≥** marks a lower bound when some entries were skipped, **—** means unavailable and **0 B** is a completed zero total. Hover over a size for details. Network shares remain blank. The scan reads metadata only and skips links and offline items.
- Normal browsing measures visible rows after a short pause. The panes share one background reader. Hidden tabs, a minimised window, file operations and an open disk map pause this work. Navigating away cancels the previous listing’s work. Press **F5** to recalculate or turn the option off to clear totals.
- Sorting by **Size** measures every folder in the filtered list, including offscreen rows, then orders the results with folders first. Large folder trees can take time. A restored Size sort can start this work when the tab becomes visible.

### Drive space and storage maps

**Disk Usage has its own taskbar button.** Minimise it or close Files while a scan runs. Use the taskbar button or choose **Explore disk usage** on the same location to return to your existing map. **Show in Files** leaves the map open. Starting another root asks before stopping an active scan. The inventory lives in memory until you close Disk Usage, replace the map or exit Daybreak.

**Right-click a local folder → Explore disk usage** to scan just that folder and its descendants. This also works on an open folder’s tab, the address breadcrumbs, sidebar locations and favourites. Right-click empty space in either pane to scan its current folder. The map shows allocated storage in the folder. The capacity bar reads the drive’s free space directly from Windows. **Up** and **Alt+Up** stop at your starting folder, and **Top folder** returns there. Network shares and mapped network drives are excluded.

**Drives** shows free space, total capacity and the percentage free for each local drive. The coloured end of the meter is free space. Press **F5** to refresh. Capacity also updates when Files becomes active and about every 30 seconds while the drives or map are visible. Hover for used space and any account quota difference.

**Right-click a drive → Explore disk usage**. The bar at the top always shows Windows volume capacity. In the whole-drive map the striped tile is free space. **Not yet mapped** becomes **Other used** when scanning ends. This can include protected folders, filesystem data, links and online-only content. Turn off **Include free space** to enlarge the measured items.

- Click a folder tile to zoom, or select an item in **Largest items** and press **Enter**. **Alt+Up** returns to its parent. Up to eight completed parent maps are kept in this window. **Rescan** or **F5** reads a fresh snapshot. **Stop** preserves partial results.
- Filter the current subtree by name, wildcard or file length. Try `*.mp4`, `>500mb` or `*.mp4 >500mb <2gb`. A filter starts a fresh scan after a short pause. Units are binary. The map estimates allocated storage, which may differ from file length.
- Select a file or list item and use **Ctrl+1** through **Ctrl+4** to colour-tag it. Press the same shortcut or **Ctrl+0** to clear a tag. **Tagged** lists your picks. **Show in Files** uses normal Files navigation, which can hide hidden or system entries. The map cannot run or delete a file.
- Only opening a map starts the map scan. It reads local directory metadata, including accessible hidden and system storage, under your existing account. It skips links, mapped shares, unavailable folders and offline placeholders. No file contents, elevation, registry changes or extra software are needed. Results update during the scan. Changes afterwards need a rescan.
- Results group small items. Deep or extremely wide trees can reach a bounded queue or depth limit. A bounded file ID table avoids counting hard links twice and warns at its limit. Zoom into a smaller folder for more detail. Closing the map cancels scanning and discards its in-memory snapshots and tags.

### Browsing files

Click the **folder** on your taskbar or sidebar, or choose **Daybreak Files** in Start or the system tray. In **Settings → Command Centre → Taskbar and notifications → Daybreak only**, enable **Open Daybreak Files with Win+E** and save. Win+E now opens or restores your Files window. Turn that option off or return to Companion to give Win+E back to Windows. Right-click the sidebar for **Windows File Explorer** at any time. Folder associations and saved workspace launch targets stay unchanged.

In the shell preview or disposable desktop, choose **Start → Daybreak Files**, click the folder in the dock or press **Ctrl+4** with the shell focused. These actions work on real files. Use disposable data in the timed trial and finish transfers before returning.

![A selection of example documents and a folder copied between panes in Daybreak Files](docs/files-270.png)

### Select, preview and organise

In Command Centre and the active replacement shell, Enter or double-click uses the Windows association for the selected file, including shortcuts, installers and scripts. Only open trusted items. Use Space or Alt+P for a preview pane. Alt+Shift+P follows selection with details. Space opens a separate preview. Drag tabs to reorder or right-click a single-pane tab to move its current folder to another window. Ctrl+Shift+T reopens a closed folder. History and filters stay in the original window. More offers New text document and Create shortcut. Ctrl+wheel changes thumbnail size and View can group by type. The right-click menu offers Open with, program elevation, Windows properties and shell verbs exposed by the item. Custom dynamic submenus may be unavailable.

Ctrl+N opens another Files window. Use More to switch between instances. Additional windows are session-only. Save important tabs in the main window before signing out. The expandable folder tree loads folders on demand. Mouse back and forward follow pane history. Local folders refresh on changes while visible and idle. Use F5 after interruptions or on shares.

| Action | How to use it |
| --- | --- |
| Navigate | **Ctrl+L** edits the address. **Alt+Left**, **Alt+Right** and **Alt+Up** move through folders. **F5** refreshes. |
| Tabs and panes | **Ctrl+T** opens a tab, **Ctrl+Tab** switches and **Ctrl+W** closes. **Ctrl+F6** toggles split view. F6 and Shift+F6 cycle focus. Backspace follows history and Alt+Up opens the parent. Each pane has its own folder history and filter. |
| Select | **Ctrl+click** adds or removes an item. **Shift+click** selects a range. **Ctrl+A** selects all visible matches. |
| Run a Windows app | Double-click an `.exe`, press **Enter** on its row or right-click **Open**. **Space** displays its details. In the filter box, Enter selects the first matching application. Press Enter on the selected row to launch it. The windowed preview and timed trial stay preview-only. |
| Filter | **Ctrl+F** searches the current folder. Use [Start file search](#file-search) to search subfolders or file contents. |
| Properties | **Alt+Enter** shows file details or a selection summary. **Ctrl+Shift+C** copies the selected paths. |
| Thumbnails | Choose **View → Small thumbnails** or **Large thumbnails**. **Ctrl+Shift+2** toggles between Details and the large grid. The grids can read pictures from an open network share. Details keeps network icons. |
| Quick preview | **Space** previews a supported text document up to 2 MiB, a supported image up to 16 MiB or the contents of a supported local archive. |
| New folder | **Ctrl+Shift+N** creates a local folder. |
| Batch rename | Select items and press **F2**. Enter a base name and check every proposed name. Numbering follows display order and preserves file extensions. |
| Copy or move | **Ctrl+C** or **Ctrl+X** places a selection on the Windows clipboard in Command Centre and the active independent shell. **Ctrl+V** offers to paste it into the current folder. **Esc** cancels the selection for transfer. |

Right-click for actions, including **Copy to other pane** and **Move to other pane**. The **…** menu keeps commands accessible when the window is narrow. Use the star beside the address to save up to 32 local favourites. Command Centre saves them in `%LOCALAPPDATA%\Harten\Daybreak\file-favourites.json`. Shell favourites last until the window closes.

### Transfers and recovery

Tick **Check contents on recovery** before confirming to read each local selection first, including hidden descendants. Files stores one SHA-256 digest per selection. On recovery it checks names, attributes and primary file contents again. Stop cancels the check. This is off by default and excludes network sources, reparse points and offline placeholders. It does not verify destination bytes, alternate streams, permissions or edits during a running copy. Missing checkpoints require manual review.

Copy or cut files in Explorer and paste in Files, or go the other way. Daybreak shows the source paths, destination and action before starting a Windows transfer. Choose **Keep both** to have Windows rename incoming conflicts. Otherwise use Windows prompts for merge, replacement or skip. Windows transfers can include hidden children, move originals from writable shares and download cloud files. They are outside Daybreak Undo.

**Pause after item** and **Stop after item** operate between selections. A selected folder counts as one item. Use Windows progress controls for the current item when available. If a selection fails, retry it, skip it or stop. **More → Recover transfer** shows the remaining paths for confirmation after an interruption. Recovery checks top-level identities, locks each job and will not resend an uncertain selection. If the last operation might have finished, check both locations before skipping it. Select it again manually if necessary. Legacy records without identity data cannot resume. This is a selection-level check, not a snapshot of all descendants. Recovery records store paths and progress locally. **Forget transfer** removes the record only.

For the previous transfer behaviour, copy or cut in Files and choose **More → Daybreak verified transfer**. The following verification rules and reconcile names apply to that option. A shell trial keeps its internal clipboard.

- Drag a selection onto a folder, a pane, a tab or a local location to copy. Within Files, hold **Shift** to move local items to another folder or a network share. Check the destination before confirming. Command Centre also accepts local files dropped from Explorer and offers local files to other apps for copying.
- Files copies nested folders and refuses existing destinations. A local copy stops on unsupported items. Network transfers skip entries omitted by the browser and report the count. Cross-drive moves between local drives compare copied contents before recycling originals. Check both locations if an operation stops early.
- Press **Delete** or click the bin icon to review the selection before sending it to the Windows Recycle Bin. Daybreak requires a supported fixed local drive. Choose **Recycle Bin** in the sidebar to select and restore available items. The original parent must exist and the original name must be free.
- **Shift+Delete** or right-click **Delete permanently** removes selected files and folders without the Recycle Bin or Undo. Check the paths before confirming. Deletion starts immediately and includes hidden, system and read-only descendants. This works on local drives including exFAT and inside writable SMB shares. Each removal checks the item identity as it goes. Avoid editing the folder during deletion. Links and cloud placeholders are not followed. A lock, permission error, unavailable entry or cancellation can leave the selection partially deleted. Ordinary Delete never falls back to permanent deletion.
- **Ctrl+Z** and **Ctrl+Y** preview undo and redo for up to 24 operations in the current Files window. Closing the window clears that history. Undoing a new copy, folder or archive uses the Recycle Bin. A changed item or conflicting destination can prevent undo. Recycle Bin entries remain subject to Windows retention settings.

**View → Show hidden and system items** reveals accessible protected files and folders. This setting is independent of the **Include hidden items** transfer option. Daybreak remembers the view and visibility choices on the regular desktop. They do not alter the files or your Windows settings.

Configured OneDrive folders appear under Locations. Files labels online-only entries and skips them when making thumbnails. Double-clicking a supported online document can download it through its default app. Protected and placeholder rows are for browsing. File operations retain their existing checks. Links and junctions remain excluded.

Listings support up to 50,000 items per directory. A recursive local copy checks up to 100,000 items per tree and stops if it cannot account for the entire folder.

On **exFAT, FAT32 and FAT**, Files checks each selected item using its volume, file index and creation time. It rechecks the destination after a rename or move within the drive. Use **Copy** between drives when either uses one of these formats. Daybreak cannot reliably verify Recycle Bin recovery there, so recycling and undo for newly created folders, copies and archive outputs are unavailable. NTFS and ReFS keep their existing file ID checks.

If a folder won’t open, the notice identifies the folder still displayed. If the current folder becomes unavailable during refresh, Files clears the listing. Reconnect the drive and press **F5** to retry.

### Verified moves and Reconcile

When you move an item to a different folder and its name is taken, Files proposes the next available name. For example, **dev** becomes **dev-1-reconcile**, and **Studio.CV.docx** becomes **Studio.CV-1-reconcile.docx**. The next conflict uses **-2-reconcile** if the first number is occupied. The entire incoming folder stays together. Existing contents are never merged or replaced. Files reserves the other incoming names before choosing suffixes. If the proposed names change before confirmation, review the move again. Copy continues to refuse existing destinations.

In the move preview, select a conflict and click **Reconcile…**. **A** is incoming and **B** already exists. Close the comparison to return to the proposed names, then cancel or choose **Move and keep both**. The move confirmation applies to the whole selection. You can also right-click two selected files or folders, select one in each pane, or right-click a numbered version while its original is visible.

- **Folders** list matching names and entries unique to each side. Choose a pair to compare or enter a subfolder. Back returns to the previous pair. Only visible, supported entries in the opened directories are compared. Equal sizes alone never count as an exact match.
- **Files** are compared byte for byte, regardless of name or extension. An exact content match covers the main data streams. File properties and alternate streams may differ. Large files can take time over a network.
- **Word and text** comparisons use the bounded document reader for supported files up to 2 MiB. For DOCX, the comparison shows available save dates from the document properties separately from file modification times. Compare word and character counts, word overlap and examples of different passages. Links are never followed. Formatting, images, headers and tracked changes may not be reflected. Dates alone cannot tell you which content to keep.
- **Pictures and videos** use local Windows decoding where supported. JPEG, PNG and BMP pictures up to 16 MiB are compared using small colour grids. MOV, MPG, MPEG, MP4 and M4V comparisons sample five video frames and check duration. The [Windows Media Foundation reader](https://learn.microsoft.com/en-us/windows/win32/medfound/processing-media-data-with-the-source-reader) needs a compatible decoder. Audio and edits between samples can differ. A similarity score is a review aid, never proof of identity. If a format cannot be decoded the byte comparison still applies.

Reconcile is read-only, runs only when selected and does not upload data to a comparison service or save a content index. Closing the window cancels outstanding work. Verified moves to shares retain the permanent-removal warning described below.

### Archives and network shares

Choose **Zip** or **Compress to ZIP** to create an archive. Select a local archive and press **Space** to inspect up to 150 entry names, or choose **Extract** to unpack into a new folder. ZIP, TAR, TAR.GZ and TGZ are supported in both desktop modes. Command Centre also reads compatible 7z and RAR variants using Windows’ built-in `tar.exe` when available. Encrypted or unsupported archives can fail. Limits are 10,000 entries, 32 path levels, 2 GiB input and 1 GiB of expanded data. Daybreak rejects unsafe paths, links and duplicate output names.

Open **Network → Drives and devices** to refresh storage, map or disconnect a Windows drive, browse portable devices or choose a registered WSL distribution. Choosing Linux can start that distribution. Phones must be unlocked and allow file transfer. Select multiple files and folders with Ctrl or Shift. Send files requests an upload to the current device folder after confirmation. Windows handles progress and some devices refuse writes. Check the destination before removing originals. On writable SMB shares use New folder and F2 for single-item rename. These changes have no Daybreak Undo. Drive actions depend on the installed shell providers. Right-click a cloud file to request offline pinning or online-only storage. The provider controls final availability. Star a shared folder to pin its address. A saved address does not connect at launch.

Open **Network → Open share** or press **Ctrl+L**. Enter a trusted server such as `\\server` or a plain IPv4 address. Open one of its visible disk shares. **Alt+Up** returns to the server. A server may restrict listing. In that case enter `\\server\share` or a deeper path directly. Mapped drives still work. Daybreak uses your existing Windows access, never saves network passwords and keeps network locations outside the background search index.

For **Daybreak verified transfer** on a network share, these additional rules apply.

- Copy files and folders in either direction. By default, hidden and system items, links and offline placeholders excluded from a listing are skipped and reported. Existing names are never overwritten. Incomplete listings, changed files and read errors can still stop a transfer.
- For a local project, tick **Include hidden items** in the network move confirmation to include hidden descendants such as `.git` and move read-only files after verification. The option resets each time. Read-only files must retain that attribute at the destination. System items, links and offline placeholders are still excluded. Git worktrees can refer to repositories outside the selected folder. Those external repositories are never moved or rewritten.
- A selected folder can contain more than 50,000 items. Files reads directory pages as it plans the transfer and spills large plans to temporary local files. These contain names and metadata only, are held exclusively and are deleted on close. The UI still displays at most 50,000 entries per folder. Transfer trees support up to 128 levels subject to Windows path, share and disk limits. Progress includes the planned item count and bytes copied.
- To move local items to a share, use **Ctrl+X**, open the destination and choose **More → Daybreak verified transfer**. Review the destination before confirming. Local FAT and exFAT sources are supported. Remote originals remain copy-only.
- **Network uploads have no Undo.** A move uploads the full plan before removing anything. Each local file is compared byte for byte with the uploaded file before permanent removal. Extra data streams that cannot be verified keep the original in place. Only empty source folders can be removed. Skipped children and their containing folders stay local. If interrupted during verification, some files may already have moved. Check both folders before retrying.

## Daybreak Shell

**Daybreak 3.0** can serve as the Windows desktop on a dedicated VM account. The [setup and recovery guide](docs/replacement.md) explains the opt-in sign-in policy, app compatibility and how to get Explorer back. A regular upgrade keeps your existing shell and session settings.

The independent desktop includes Start, Agent Pulse, My Attention, [Project Centre and work profiles](docs/shell-projects.md), window switching, draggable widgets, file search, [Sessions](#sessions), [Agent Activity](#agent-activity), [Performance](#performance), [Control Centre](docs/devices.md) and [Daybreak Files](#daybreak-files). Replacement mode adds installed applications, native windows, a separate tray and a recovery launcher. The preview and timed trial retain their own limits.

Open **Daybreak Start → Tools → Daybreak Shell preview** or run `Harten.Daybreak.exe --shell-preview Harten` using the name of your executable. This opens a regular window. Normal startup still uses your existing Classic or Command Centre settings. Press **Ctrl+,** inside the preview for shell settings. See the [shell guide, current limits and VM checks](docs/shell-readiness.md).

![Daybreak Shell 2.12 Start menu in the windowed preview with fictional data](docs/start-212.png)

Choose **Start** or press **Ctrl+Space**. Use **Ctrl+1** for Scratchpad, **Ctrl+2** for Calculator, **Ctrl+3** for Performance, **Ctrl+4** for Files, **Ctrl+8** for Control Centre and **Ctrl+9** for Task Manager. **Ctrl+Tab** cycles the open tools while the shell has focus. Dock buttons switch, minimise and restore them. **Esc** dismisses Start and can exit the preview or trial. In replacement mode use **Return to Explorer**. Scratchpad text is discarded on close or recovery.

### Disposable VM trial

Use a disposable Windows x64 virtual machine with an interactive Explorer session and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Keep the VM console and a checkpoint available. In the guest, open PowerShell in the download folder, run the following command and confirm the trial.

```powershell
.\Harten.Daybreak.exe --shell-lab
```

Daybreak supplies its own home, launcher, switching and meters on a separate desktop for up to three minutes. Explorer stays on the original desktop. The two desktops share Windows resources. **Use test data only. Ending the trial closes its applications and discards unsaved work.** Files you save and changes you make inside an app may persist in the VM.

![Classic Notepad with sample text and Character Map running above the Daybreak dock on a temporary Windows desktop](docs/shell-apps.png)

*Captured in a [disposable Windows Server VM rehearsal](https://github.com/lavann/Harten-Daybreak/actions/runs/51984380662) with sample text. Screenshot capture was specific to that rehearsal.*

1. Open **Start → Windows apps**. Choose **Character Map** or **About Windows** where installed. Windows Server guests with classic **Notepad** also offer it. On client Windows the Notepad launcher can redirect to a packaged app outside the trial, so the trial omits it.
2. Open another app from the dock. Click a running app to switch to it or click its active button to minimise it. Click again to restore the same window. **Ctrl+Tab** cycles through tools and apps while Daybreak has focus.
3. Right-click a running app on the taskbar to request a normal close. Use **Minimise all** to return to the desktop. Use the chevron for the tray and the bell for notifications.

- Select **Return to Explorer** or press **Ctrl+Shift+F11**. Use the visible return control on the home screen to leave early.
- A separate supervisor watches for worker exit, missing UI heartbeats and the time limit. The worker also watches its supervisor. Neither path takes over the lock screen or a security prompt. If both processes fail, recover using the VM console and checkpoint.
- This experiment has no permanent shell registration. It does not edit Winlogon, change your startup settings, stop Explorer or start your regular Daybreak profile. Use the windowed preview on a daily PC.

The [Windows workflow](.github/workflows/windows.yml) tests the packaged EXE in a disposable hosted Windows VM. It opens classic Notepad and Character Map, verifies their process and window identities, checks actual foreground and minimised states, closes one app and deliberately leaves the other running. The normal return test also opens and closes About Windows. The workflow checks that the trial job has no remaining processes and the original Explorer window is back after a normal return, a worker exit, a stalled UI and a simulated supervisor disconnect. A fifth check withholds startup readiness and requires zero app launches and no desktop switch.

The trial uses a fixed set of installed Windows utilities. It cannot run arbitrary commands or guarantee compatibility with packaged apps or apps that reuse an existing process. The hosted VM exercises real windows on one screen. Additional display layouts and mixed scales are tested with simulated monitors. Physical hot-plug testing is still needed. The trial leaves the sign-in shell unchanged.

### File manager integration

Use **View → Save view for this folder** to remember the current sort, type grouping and thumbnail mode. The local settings file stores up to 256 hashed folder keys. Use Forget to remove one. Drag the left edge of Modified, Type or Size to change the width in that pane. Double-click that edge to reset it, or press Ctrl+keypad plus to reset all widths.

Programs that let you specify a file manager can call either of these forms with an absolute path. The selection form highlights the item without launching it. Both open a standalone window and leave the Windows default handlers intact.

~~~powershell
& "$env:LOCALAPPDATA\Programs\Harten Daybreak\Harten.Daybreak.exe" --files "$env:USERPROFILE\Documents"
& "$env:LOCALAPPDATA\Programs\Harten Daybreak\Harten.Daybreak.exe" --select "$env:USERPROFILE\Documents\example.txt"
~~~

## Getting started

For an installed desktop on Windows 11 x64, install the .NET 10 Desktop Runtime first and choose **win-x64.msi** from the release. The installer is unsigned. Verify the download against the release checksums. It creates a Start menu shortcut and installs the desktop in the current user's `%LOCALAPPDATA%\Programs\Harten Daybreak` folder. No shell replacement, startup registration or agent hook is enabled by setup.

**Updating.** Close Daybreak after file jobs and scans finish. Run a newer MSI to upgrade the same user installation. For rollback, exit Daybreak, privately back up settings, remove the newer MSI via Installed apps and reinstall the previous package. The MSI leaves user settings and conversations untouched. It does not convert a portable copy. Before moving an existing installation, disable its optional sign-in entry and provider hooks in Daybreak, then enable them again from the new path. Confirm any provider trust prompt yourself. Do the same before uninstalling if these options are enabled. Explorer replacement uses the portable ZIP and its recovery script separately.

On Windows 11 x64, download the **win-x64.exe** from the [latest release](https://github.com/lavann/Harten-Daybreak/releases/latest) and install the [.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0) if needed. The EXE is unsigned and runs without an installer. The **win-x64.zip** includes the same app, the optional VS Code extension, the licence and artwork notes. For a ZIP, extract the files before running the app.

To verify a download, run `Get-FileHash -Algorithm SHA256 .\your-downloaded-file.exe` in PowerShell with the actual filename and compare the result with **SHA256SUMS.txt** from that release. Exit the running version before switching. Back up `%LOCALAPPDATA%\Harten\Daybreak` privately before a downgrade because older versions may discard newer settings.

To build from source, use Windows 11, PowerShell, [Git for Windows](https://git-scm.com/download/win) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The runtime alone cannot build the project. Codex is optional.

[Set up with Codex](#set-up-with-codex) or [run it yourself](#try-it).

## Set up with Codex

Open a local Codex chat on your Windows PC and paste this prompt.

```text
Help me try Harten Daybreak on Windows 11. Check for Git and a compatible
.NET SDK first (prefer .NET 10, or use an existing .NET 9 SDK).
If a prerequisite is missing, tell me before installing anything.

Clone https://github.com/lavann/Harten-Daybreak.git into a new folder in
this workspace. Build Daybreak.csproj in Release and run the offline checks
with dotnet run --project tests/Checks.csproj -c Release.

After the checks pass, check whether %LOCALAPPDATA%\Harten\Daybreak\state.json
exists without opening it. If you can confirm this is a new profile, launch
Daybreak in Preview. If the file exists or you can't tell, run the built EXE
with --render and a new PNG filename and show me the sample image.
Leave my settings and wallpaper alone. Don't read Codex sessions or enable
Agent Pulse or weather. Tell me where the build is and whether checks passed.
```

Preview normally loads existing settings. The prompt uses a sample image if `%LOCALAPPDATA%\Harten\Daybreak\state.json` already exists, so saved notes and selected threads stay private.

## Try it

Run these commands in PowerShell from the folder where you want to keep the project.

```powershell
git clone https://github.com/lavann/Harten-Daybreak.git
Set-Location Harten-Daybreak
dotnet run --project Daybreak.csproj -c Release
```

1. New installations start in **Classic** with a windowed Preview. Select a note or reminder to edit it. Use **Ctrl+Enter** to save and **Esc** to cancel.
2. Open the gear for **Settings**. Choose widget size, light or dark desktop lettering and dock visibility. Save the settings.
3. Select **Desktop mode** to show the widgets in their saved positions. They start on the primary display. Your existing wallpaper stays in place. Double-click the sunrise icon in the system tray to get back. Right-click it to open settings, show the widgets again or quit.
4. For the matching background, choose a static **Picture** in Windows Background settings, then select **Apply sunrise** in Daybreak. That button changes the wallpaper immediately. **Restore previous** uses the original file on disk. Keep that file in place.

The optional wallpaper stays after closing Daybreak. Its [source PNG](Assets/Daybreak.png) is also available separately. Use Windows Background settings for slideshows, Spotlight, spanning displays or a manual reset. Daybreak cannot reliably identify every Spotlight configuration or restore a slideshow. It checks the display and image path before restoring a previous picture.

## Project Centre

Click the **briefcase** below the sidebar work switcher, or open the switcher and choose **Projects**. On short displays the briefcase may be hidden. Project Centre is also available from the sidebar’s right-click menu, the tray and **Daybreak Start → Tools**. Use **… → View in Project Centre** beside a saved workspace to inspect it directly.

![Project Centre showing fictional agents, local repositories, shared application usage, project notes and recent files](docs/project-centre.png)

Select the project name or press **Ctrl+P** to switch between workspaces and project folders saved in Start. Viewing a project leaves your windows, profile and Agent Pulse focus alone. **Restore workspace** uses the usual restore, undo and linked profile rules. A project with launch items still asks you to review them.

- **Agents.** Choose **Link agents** on a workspace to select from your existing Pulse threads. The links also control Agent Pulse focus on restore. Choose a counter to filter the list. **Needs attention** counts each linked agent once and can overlap with **Active**. Select a Codex row to open its conversation. **My Attention** opens the inbox across all selected agents.
- **Applications.** Match saved windows on this virtual desktop and see CPU and working set for their owning processes. The first CPU reading needs two samples. Shared browser hosts count once and can include unrelated work. A dash means a measurement is unavailable or already counted. Project Centre checks for updates every five seconds and stops sampling when minimised or closed.
- **Notes and reminders.** Choose **Edit project** to save a note, manage a checklist or link up to eight local folders without launching them. Project notes are separate from desktop notes. Journals are plain text under `%LOCALAPPDATA%\Harten\Daybreak\journals` for workspaces or `start-projects\journals` for Start projects. They follow the project ID through renames. Removing a project leaves its journal on disk. Clear and save it before removal if you want to discard the contents.
- **Files.** Linked folders, saved workspace folder and terminal locations, and Start project folders supply the roots. Choose a folder or a recent file to open its location in Daybreak Files. Daybreak lists up to 12 modification times and skips hidden, linked, offline and common build folders. The scan is limited to six levels and 4,096 entries per root.
- **Repositories.** Link the root of each local checkout. **Refresh** or **F5** reads the branch, change count including untracked files, and up to three local commits. Git for Windows 2.45+ in Program Files is needed for status and history. Daybreak does not fetch or change the index. Global and system Git settings are ignored, so counts may differ from your terminal. Submodules, unsupported configurations, large or linked trees and timed-out checks can leave results unavailable.

**Private display** hides this view. Data stays local. Browsing uses existing Pulse information, Windows counters and bounded local reads without AI calls.

## Workspaces

Save an arrangement of app windows under a name and bring it back later. [Project Workspaces](#project-workspaces) can also open specific pages, folders and terminals.

1. Arrange your windows, open **Daybreak Start** with **Ctrl+Alt+Space** and select **Save workspace**. You can also press **Ctrl+Shift+S** while Start is open or right-click the toolbar or tray icon and choose **Save current workspace**.
2. Enter a name, tick the windows to include and save. Daybreak records the current virtual desktop’s eligible windows, including minimised ones. Its own widgets and system overlays are excluded.
3. Open **Workspaces** in Start or search by name. Select **Restore** for a layout or **Open…** to review project items. You can also select a row with the arrow keys and press **Enter**. Use the star to pin a frequent workspace.
4. Use **… → Rename or edit** to change the name, remove individual windows or change reopening preferences. **Update from current windows** replaces the layout only after you select **Replace layout**. Removing a workspace does not close apps or delete files.

![Daybreak Start showing a project workspace and an ordinary window layout in Harten colours](docs/workspaces.png)

### Sidebar work switcher

In Command Centre, click the two rows just below **Start** or right-click the sidebar and choose **Switch workspace or work profile**. The upper row abbreviates the current workspace. The lower row shows the active work profile. Hover for full names. A dash means no workspace or the default settings. Very short sidebars use a single workspace icon.

![Work switcher beside the Harten sidebar with fictional workspaces and profiles](docs/work-switcher.png)

- Choose a **workspace** to restore its layout and apply its linked profile after success. Projects still open the review screen. **Undo restore** follows the same one-step undo as Start.
- Choose a **work profile** to change the current session while keeping your windows and workspace in place. **Default** resets profile changes. Neither choice edits the workspace link. The next successful restore uses the saved link again.
- **Manage** opens Daybreak Start at Workspaces. **Esc** dismisses the panel. Private display hides the names and switching lists. You can still reset the profile.

The current workspace is the last successful restore or project launch in this Daybreak session, including workspaces without linked agents. Saving a layout or focusing Agent Pulse alone does not activate it. Daybreak does not infer a workspace from open windows or restore one when it starts.

### Work profiles

Use **Daybreak Start → Workspaces → Work profiles** to create, edit or apply a profile. To automate it, choose **… → Work profile** beside an existing workspace, select a profile and click **Link profile**. You can also choose a profile when saving a new workspace. A link takes effect on the next successful restore. **Remove link** keeps both the workspace and the profile.

![Linking the Coding profile to a fictional product design workspace](docs/work-profiles.png)

| Preset | Desktop and sidebar meters | Agent Pulse | Weather |
| --- | --- | --- | --- |
| Coding | 2 seconds | 5 seconds | As configured |
| Gaming | 10 seconds | 30 seconds | Paused |
| Deep work | 5 seconds | 10 seconds | Paused |

All presets start with no priority rules. Longer Pulse intervals can delay new status and attention updates. The separate live Task Manager keeps its own sampling schedule. Pausing weather stops new requests and leaves the last reading in place.

- **Apply now** changes the current session. **Reset** returns to normal updates. Changes to a shared profile apply to linked workspaces the next time they restore. Deleting a profile removes its links without deleting any workspaces.
- A successful layout restore or a successful launch of selected project items applies the linked profile. An unlinked workspace, cancelled or partial restore, **Restore layout only** or Private display leaves the active profile alone.
- **Undo restore** also returns to the profile that was active before that layout change. Applying or resetting a profile manually takes precedence over an earlier undo. Opening project items without a layout has no window undo. Use **Reset** or apply another profile to switch back.

**Optional background rules.** In the profile editor choose **Find running apps**. Tick only the apps you want to lower to Below normal. Applying the profile checks all eligible background instances at that executable location once. It skips unavailable apps, other priorities and apps with visible or minimised windows. It does not launch or end any process, monitor future launches or edit startup settings.

Switching profiles, resetting or quitting normally asks Windows to reverse priority changes for the same running instances. A process that has exited or changed priority is left alone. If a change is still pending, use **Reset** to retry. After a crash or a denied reset, a process may retain its lower priority until it exits. The active profile is session-only.

The local workspace library stores links by ID. Rules store the executable name and a fingerprint of its location. Linking or customising profiles uses format 3 of `workspaces.json`. Older Daybreak versions cannot edit this format. Keep a private backup before downgrading. **Private display** hides profile names and editing and allows resetting active settings.

### Project Workspaces

1. Press **Ctrl+Alt+Space → Save workspace**. To extend an existing layout, choose **Workspaces → … → Rename or edit**.
2. Name the project and choose its windows. Use **Select none** if you want a project without window positions.
3. Choose **Project items → Add items** or **Edit items**. Add up to 24 items, then select **Done**. You can also [link selected agents](#link-agents-to-a-workspace).
4. Save the workspace. Saving never opens a project item. The next time you choose **Open…**, review the checklist, untick anything to skip this time and select **Open and restore** or **Open selected**.

![Project items editor with two example websites in the same Chrome profile, a folder and a terminal](docs/project-items.png)

| Item | What opens |
| --- | --- |
| Website | Enter an HTTP or HTTPS address and choose the default browser or a detected Chrome Stable profile. Pages for one Chrome profile are requested together. An unavailable profile is skipped. |
| Folder | Browse to a local directory or pick one of your Daybreak Start places. File Explorer opens the saved path. |
| Terminal | Windows PowerShell starts in the selected directory with profiles disabled. Daybreak runs no saved command. |

Directories must be on a fixed local drive. Network locations, junctions and symbolic links are excluded. Selecting a Start place copies its folder path only. Moving the folder later requires updating the workspace.

![Project review with individual checkboxes for websites, a folder, a PowerShell directory, the window layout and a Codex conversation](docs/project-review.png)

**Open just the items** by unticking the window layout. **… → Restore layout only** instead moves existing windows without opening project items, missing apps or conversations. **Private display** hides and disables project items. In that mode, a project with windows restores only its layout, and a project without windows stays closed.

Each request can create a new window or tab, including when you open the workspace again. Daybreak reports requests accepted by Windows separately from verified window positions. It cannot confirm that a website loaded. Missing locations are disabled in the checklist. If an attempted launch or layout fails, Daybreak skips the linked Codex conversation. Undo does not close opened items.

**Storage and compatibility.** Websites and directory paths you add are saved in plain text in `%LOCALAPPDATA%\Harten\Daybreak\workspaces.json`. Keep private tokens and sensitive query strings out of URLs. Without linked or customised work profiles, a library with project items uses format 2 and a layout-only library uses format 1. Removing a project with no windows also removes its item list.

### Window layouts

**What comes back.** Daybreak restores matched windows’ displays, positions, normal sizes and maximised or minimised states. It attempts to restore stacking order and focus. Windows can restrict activation. Positions scale with the available work area, including the taskbar and Command Centre. Windows from disconnected displays fall back to the primary display and may overlap.

**What stays open.** Other windows are left alone. By default Daybreak moves windows that are already open. With **Reopen missing apps when possible** enabled, it can request one launch per absent app with a matching Windows catalogue entry, or one ordinary Chrome window per missing profile as described below. Capturing windows does not capture open documents, tabs or terminal commands. Opening a saved Codex conversation is a separate choice. Daybreak stays on the current virtual desktop.

**Google Chrome profiles.** Open **Workspaces → … → Rename or edit**, tick **Reopen missing apps when possible** and save. This works with existing 0.8.0 layouts. Daybreak matches the saved [Windows browser identity](https://github.com/chromium/chromium/blob/main/chrome/browser/shell_integration_win.cc) to an existing Chrome Stable profile under the standard user data directory. It requests a blank window in each missing profile. An already-open window, including a minimised one, prevents a second launch for that profile. A saved minimised window returns minimised.

Daybreak checks standard installation paths, local profile directory names and the presence of a Preferences file. It does not read that file or Chrome history, cookies or credentials. If you select pages for a specific profile, they take the place of that profile’s blank launch. Chrome can apply its own startup settings. Incognito, guest, custom data directories, other Chrome channels and recreating multiple closed windows of one profile are outside the supported scope. Incognito can share a regular window’s identity, so only enable reopening when a normal window is appropriate. If no profile matches, open it manually and update the layout.

**Verification and undo.** If Daybreak cannot match a window unambiguously or verify its geometry and state, it shows a partial result. Reopen **Workspaces → Undo restore** to move the affected windows back to their previous positions. Undo is one level, lasts until Daybreak quits, and only moves the same window instances. It never closes an app that was reopened.

**Privacy.** Window titles help you choose windows in the save dialog. **Private display** hides those titles and app names in workspace search summaries, but workspace names remain visible. Daybreak stores names, display and window geometry, app labels, optional catalogue identifiers and hashed app, window and title matching keys in `%LOCALAPPDATA%\Harten\Daybreak\workspaces.json`. These hashes are matching hints, not encryption. A window capture excludes raw titles, process arguments, executable paths, browser URLs and screenshots. Only the addresses and paths you add explicitly become project items.

### Link agents to a workspace

For example, you can follow 20 agents in Pulse and see only the two working on a release when you restore your review workspace.

1. Select agents in [Agent Pulse](#agent-pulse-for-codex) first. With **Private display** off, open **Workspaces → … → Rename or edit → Choose agents**. For a workspace with links, choose **Edit links**.
2. Tick the agents you want to see. Keep **Don’t open a conversation** selected, or choose **Open** beside one linked Codex thread. Select **Done** and save the workspace.
3. **Restore** focuses Pulse on the linked selection once Daybreak verifies all the windows. It opens the chosen conversation only if it is still selected and available and Private display is off. A partial restore keeps the current focus and skips the link.
4. **… → Focus Agent Pulse only** changes the view without moving windows or opening Codex. **Show all** in Pulse or **Show all selected agents** in the tray brings back your full selection. Start still searches all selected agents.

![Workspace agent picker with a Codex thread and a local build monitor selected and conversation opening turned off](docs/workspace-agents.png)

Workspace links are saved as IDs in `workspaces.json`. Activity text stays out of the workspace file. Focus lasts for this session, and **Undo restore** brings back the previous filter. Undo leaves any opened apps and conversations open. To unlink everything, use **Edit links → Clear all → Done** and save.

## Daybreak Start

In 3.14, category buttons and result rows in both Start menus use a [shared Win32 renderer](docs/native-start.md). Right-click a result or press **Shift+F10** for available actions. Use **Tab** to move between areas, the arrow keys within an area and **Enter** to open. Search boxes retain Windows text input support. The shell’s Installed apps picker still uses double-click to open.

Press **Ctrl+Alt+Space** from any app or select **Start** on the toolbar. Classic users can use the dock, the tray menu or **Ctrl+K** in Preview. Switch to **Ctrl+Alt+D** or **Off** in Settings. If a shortcut is in use, Daybreak leaves it alone. The Windows key opens Windows Start unless you enable [Daybreak’s Windows key option](#daybreak-shortcuts-and-previews).

- **Files** searches the local folders you choose by name and, optionally, [inside files](#search-inside-files).
- **Apps** includes the Windows AppsFolder catalogue, local Start menu shortcuts and common Windows utilities. Start loads Windows app icons in the background as you browse. Unavailable icons keep their fallback symbol. Press **F5** to refresh. Type part of a name, initials or an approximate spelling, move with **↑** or **↓**, and press **Enter** to open. Use **Esc** to dismiss. Search text is never run as a command.
- **Agents** searches the agents selected in Pulse. Search for **Active** to find running agents. A name like “Reviewer 12” also matches “R12”. A Codex result opens its conversation. A local feed result shows a read-only status report. Private display hides agents and linked projects, even under Pinned or Recent.
- **Projects and folders** are opt-in. Choose **Add place**, browse to a folder on a local drive and give it a display name. A project can also link to one selected Codex conversation. Opening a linked project opens the folder in Explorer and the conversation in Codex. Use the **…** menu to edit or remove a place. This leaves the folder and its contents intact.
- **Pinned** holds starred results. Use the star or **Ctrl+D**. New places start pinned. **Recent** remembers the last 20 distinct items opened from Start. File hits are excluded from pins and history. Select **Clear history** there to remove these entries.
- **Tools** provides quick access to My Attention, Agent Pulse, notes, reminders, Daybreak settings, Daybreak Task Manager, Windows Task Manager, sound and network settings.

### File search

**Daybreak 3.6** uses a compact native Rust filename index in Command Centre, Daybreak Files and the independent shell. Try **Start → Files**, **Ctrl+Shift+F** in a local folder in Files, or **Start → File search** in the shell. Look for **Rust**, **Rust + Unicode** or **Standard** beside the time for names. The shell starts with an empty, session-only selection.

Windows supplies file metadata in batches. The matcher scores those names in memory. It preserves fuzzy spelling, initials, exclusions and recency ranking. **Performance** shows build and lookup times separately. **Packed names** measures the native row and path buffers, excluding original metadata, managed fallback data and application overhead. See the [3.6 index and WinRust comparison](docs/index-comparison-3.6.md) for the measurements and limitations.

Open **Start → Files → Choose folders**. Documents is selected by default when it’s available on a local fixed drive. Expand the tree and tick folders to include them or untick subfolders to exclude them. A dash means the folder is partially included. Use the arrow keys and **Space** or click the checkboxes. Select **Save** to apply your choices. **Clear all → Save** turns the file index off.

| Choose folders | Search by approximate spelling |
| --- | --- |
| ![Folder tree with fictional included and excluded paths](docs/search-folders.png) | ![A search for budegt returning Budget files](docs/file-search.png) |

Search from **All** with two or more characters, or use **Ctrl+Shift+F** while Start is open to keep your query and see the **Files** tab. You can also right-click the sidebar or tray icon and choose **Search files**. A blank search in Files shows recently modified files.

| Try | Finds |
| --- | --- |
| `budegt` or `bdgt` | Budget, using spelling or ordered letters |
| `apr` | Annual Progress Report, using initials |
| `invoice ext:pdf -draft` | PDF invoices excluding drafts |
| `in:"Project notes" "release plan"` | A literal phrase in a particular folder |

Press **Enter** to open common documents, images or media. Other file types, including programs and scripts, are revealed in Daybreak Files. **Ctrl+Enter** or the folder icon always shows the file in its folder. Use **…** to copy the path. **F5** rebuilds the index.

Daybreak searches filenames and paths locally. It saves your folder choices in `search.json` and keeps the index in memory. Private display pauses file searches. Hidden items, links, online-only files, common build folders and network drives are skipped. The index covers up to 100,000 files. Search folders are independent of Project Centre. See [matching research, limits and benchmark instructions](docs/file-search.md).

#### Search inside files

1. Open **Daybreak Start → Files → Choose folders**. Tick **Names** for the folders you want to include. **Contents** starts off for every folder.
2. Tick **Contents** only where you want Daybreak to read text. For example, tick a project’s Notes folder and leave Downloads on Names. Untick a child under Contents to exclude its text. Select **Save**.
3. In **Files**, select **Both** to see filenames first and text matches as they arrive. Use **Contents** for text alone or **Names** to avoid reading documents. **All** never searches inside files.

![Example of a filename and content search with fictional document excerpts](docs/content-search.png)

Enter a word of at least three characters. Text matching ignores case and uses literal words. Try `"launch plan" ext:docx`, `budget in:Finance -draft` or `GetCustomer ext:cs`. A **Name + text** badge means one file matched twice. A short excerpt may be shown, so only enable folders you’re comfortable displaying.

Daybreak searches common text, Markdown, source, CSV, JSON and supported DOCX, PPTX, XLSX, ODT, ODP and ODS text. PDF, images, scanned pages, legacy Office and macro-enabled documents remain searchable by filename. Some documents with external links or unsupported formatting are skipped.

Content search waits about 450 ms after typing and checks recent eligible files first. It skips files above 2 MiB. A query stops after 1,000 candidates, 32 MiB of input, a decoded-text limit or a 1.5-second time budget. If you see **Partial results**, use a narrower folder or extension filter. Use **F5** to check again. No document text or excerpts are saved in the index. [Detailed limits and benchmark instructions](docs/file-search.md#content-search).

## Themes

Open **Settings → Theme** and save to switch the Start menu, desktop widgets, toolbar and Daybreak dialogs together. Daybreak is the original sunrise palette. Harten uses ink, forest and amber. Light uses paper and white. Dark uses graphite and blue. Changing themes leaves your wallpaper and Windows theme alone.

| Daybreak | Harten |
| --- | --- |
| ![Daybreak Start in the original palette](docs/start-daybreak.png) | ![Daybreak Start in Harten](docs/start-harten.png) |
| **Light** | **Dark** |
| ![Light theme](docs/start-light.png) | ![Dark theme](docs/start-dark.png) |

*All preview data is fictional.*

## Command Centre

In **Settings → Desktop profile**, select **Command Centre**, choose the left or right edge of the primary display, then select **Fixed** or **Auto-hide** and save. You can also switch profiles from the sunrise tray icon. Command Centre replaces Daybreak’s horizontal dock with a vertical toolbar and keeps the desktop widgets. The Windows taskbar stays where you put it.

![Command Centre with a running app list, My Attention and a separate bell under the Pulse counters. All activity is fictional.](docs/command-centre.png)

These controls apply to the full sidebar. If you also enable the Daybreak taskbar, see [Codex sidebar](#codex-sidebar).

- **Fixed** reserves a narrow strip using the [Windows appbar API](https://learn.microsoft.com/en-us/windows/win32/shell/application-desktop-toolbars). Maximised windows fit beside it. If the Windows taskbar already uses that side, Daybreak sits next to it.
- **Auto-hide** releases the reservation. Hover over the thin strip at the edge of the work area to reveal the toolbar. It temporarily overlays the app and retracts after you move away. Use the pin or the pin command in **… More** to toggle modes. Right-click the toolbar to change sides or switch back to Classic.
- **Spacing** adapts to the available height, display scaling and running apps. Buttons stay at least 40 logical pixels tall (50 screen pixels at 125%). Extra commands move into **… More** above the clock. Scroll over the running apps to reach more icons, or use the overlapping windows button to see the full list. On exceptionally short displays you can scroll the whole strip.
- **On-Screen Keyboard** opens or restores the Windows accessibility keyboard. Look for the keyboard icon on the Daybreak taskbar beside the tray when the [Codex sidebar](#codex-sidebar) is active, or below the meters on the full sidebar. You can always right-click the sidebar or search for **OSK** in Daybreak Start. Minimise or close the keyboard using its own controls.
- **Start** opens from the sunrise at the top. Click the total and active counters underneath to open **Agent Pulse**. Press **Ctrl+Alt+P** from another app to toggle the Pulse panel when the shortcut is available. If another app owns it, use the toolbar. Type a name and press **Enter** to open the first match if it is a Codex thread. **Esc** closes the panel.
- The **bell** opens [My Attention](#my-attention). It counts decisions, errors and recent reports across all selected agents. It shows **!** if some activity is unavailable and there are no items to show.
- The conversation shortcut opens the most recently updated active thread, falling back to the latest timestamp. **Private display** disables it and hides individual rows. Look in **… More** on short displays. Other controls include notes, reminders, app search, File Explorer, CPU and memory, Task Manager, network, sound, settings and the clock.

Command Centre starts with a copy of your Classic positions. Each profile remembers its own layout. Widget sizes, content, weather, privacy and the thread selection are shared. Resetting positions affects only the selected profile.

Command Centre resumes when you next launch Daybreak. **Open preview** temporarily releases the toolbar and shortcut. **Show desktop widgets** brings them back. Use `Harten.Daybreak.exe --preview` to start in Preview even with Command Centre saved. Selecting **Classic** or quitting also releases the reserved space. Windows startup is optional in [Sessions](#sessions).

### Windows taskbar and system tray

For a full replacement see [Daybreak only and recovery](#taskbar-and-notifications). For Windows or Companion with a fixed sidebar, select **Settings → Command Centre → Fixed**. Tick **Auto-hide the Windows taskbar in Command Centre** and save. The option starts off. You can also right-click the sidebar and toggle **Auto-hide Windows taskbar** directly.

![Command Centre settings in Harten colours with a fixed right sidebar and Windows already managing taskbar auto-hide](docs/taskbar-settings.png)

If you see **Taskbar auto-hide is on in Windows**, the Windows preference is already active. Leave Daybreak’s checkbox unticked. The sidebar can remain fixed on the right while the Windows taskbar hides at the bottom.

Some Windows builds only allow auto-hide at the bottom. If Windows refuses a request, Daybreak explains the problem and leaves your sidebar mode and Windows taskbar position alone. To change the position yourself, open **Windows taskbar settings**. **Auto-hide Daybreak sidebar** affects only Daybreak.

- **Reveal the taskbar** by moving the pointer to its usual edge. Daybreak uses [Windows auto-hide](https://support.microsoft.com/en-us/windows/experience/personalization/customize-the-taskbar-in-windows) across displays. The sidebar’s own Fixed and Auto-hide modes remain independent.
- **Reach the Windows tray** via the [Daybreak tray](#system-tray), the sidebar context menu or [Win+B](https://support.microsoft.com/en-us/accessibility/windows/keyboard-shortcuts-in-windows). Use the arrow keys and Enter to reach icons and the overflow menu.
- **Undo the change** by unticking the option. Leaving Command Centre for Preview or Classic, or quitting normally, also restores a taskbar that Daybreak put into auto-hide. The saved option applies again when Command Centre returns. Auto-hide that was already on stays on. If you turn auto-hide off in Windows while Daybreak is managing it, Daybreak stops managing it.
- **After an interruption**, Windows may retain auto-hide. Daybreak writes a small recovery record to `%LOCALAPPDATA%\Harten\Daybreak\taskbar-restore.json` before changing Windows. If that record remains at startup, Daybreak turns off its option and asks before restoring a visible taskbar. For manual recovery, right-click the sidebar, choose **Windows taskbar settings**, then change **Taskbar behaviors → Automatically hide the taskbar**.

### Control Centre

**Laptop Control → Performance mode** opens the editor for Silent, Balanced or Turbo. A selected matching draft takes priority, then the last saved profile for that mode, then the standard profile. Choose **ASUS defaults** to start with the firmware reference.

Drag a point vertically to change fan duty. Select **CPU** (solid) or **GPU** (dashed) to edit overlapping points. With the graph focused, left and right choose a point, up and down change duty by one percentage point and Shift steps by five. The displayed range respects neighbouring points and the ASUS minimum. Repeated temperatures move together.

Move either power slider to set a 15–30 W pair. Boost stays at least as high as sustained power. **Save** updates the selected profile and remembers it for that mode. Editing ASUS defaults creates a new local draft. **Reset edits** discards unsaved changes. **Apply once** sends the proposed settings without saving. Saving alone never changes hardware or applies anything at startup.

Limits above 30 W require an explicit one-time cap or new slider values. Charging, lighting, XG Mobile and graphics settings are excluded. Daybreak checks the firmware again, then applies the mode, available laptop curves and CPU power pair in sequence. If any step is unconfirmed, earlier changes may remain. Check the result before retrying. Closing the editor sends no commands.

On a laptop, choose **Laptop Control** for battery and cooling diagnostics. **Ctrl+Alt+L** opens this page when available in Command Centre or when the independent desktop has focus. The page refreshes every ten seconds while visible. Battery health estimates the ratio of full-charge capacity to design capacity for one reporting battery. Battery flow measures charge or discharge at the battery. Missing values are marked unavailable. Supported ASUS firmware provides temperature and fan readings directly. An existing local Libre Hardware Monitor or Open Hardware Monitor WMI feed can supplement them. Daybreak starts neither utility.

On ASUS laptops, Daybreak checks the manufacturer, mobile computer type, ASUS ACPI device and ATKACPI interface. Both desktop modes support the page. Developers can add sensor sources through `ILaptopSensors` in `Services/LaptopControl.cs`.

**ROG XG Mobile** shows firmware connection and activation flags independently of USB detection. The experimental switch is restricted to USB product ID `0x1970` on a GV301QH and checks the corresponding RTX 3080 adapter identity. Use AC power and only the built-in laptop display in a local session. Save work and close applications using the GPU or dock before confirming. Daybreak cannot detect every GPU workload and never kills applications. It checks for two consecutive matching Windows and firmware readings. If the operation times out or fails, keep the dock connected. Only release the lock when the connector light is white. Follow the [ASUS disconnection instructions](https://rog.asus.com/support/faq/1045151/) for your model.

**Thermal history** shows CPU and GPU firmware temperatures over the last 30 minutes while the page is visible. Gaps mean no samples. Enable **Keep 24 h of local peaks** to store minute-by-minute temperature peaks in `%LOCALAPPDATA%\Harten\Daybreak\laptop-thermal.json`. **Alt+H** switches views. The rolling window is trimmed when sampled and read. There is no background service. **Clear** erases recorded readings. Turning the option off also removes its file.

**Power profiles and lighting** is available on the Flow X13 GV301QH. Choose **Import G-Helper** to review standard Balanced, Turbo and Silent profiles from `%APPDATA%\GHelper\config.json`. Daybreak imports only recognised settings to its own `laptop-profiles.json`. Startup commands, service configuration and automatic application flags are excluded. Removing a profile leaves G-Helper untouched. The preview and disposable VM do not import personal profiles.

Select a profile or use **Alt+1** through **Alt+9** in Laptop Control. This prepares a draft. Review the mode to apply its saved CPU limits and laptop fan curves together. Charge and lighting requests are separate. CPU and GPU curves are interpolated at the laptop’s firmware temperatures and constrained to the reference minimum. XG fan data is stored for reference only. Sustained and boost values outside 15–30 W remain visible without changing the sliders. Choose **Edit limits** to adjust the draft and give it a unique name to save a copy. Custom profiles inherit the selected profile’s mode or default to Balanced.

The experimental lighting controls detect the built-in ASUS keyboard and original XG Mobile by USB identity and feature report support. Keyboard levels range from off to high. Dock lighting supports off and on. The commands require confirmation and are blocked alongside the other hardware controls when another controller is running. No lighting changes are made on import, launch or profile selection.

**Fan curves and CPU power limits** opens the draft editor on supported hardware. Fan sliders preserve firmware temperatures and cannot go below the reference duty or descend as temperature rises. Repeated breakpoints move together. Reload discards the draft. The two firmware channels do not identify a separate dock fan. The CPU power sliders are drafts in the 15–30 W range, not measured values. Boost must be at least the sustained limit. Applying sends two requests. Review both limits if either fails. Daybreak cannot restore an unknown previous limit automatically. Changes may persist after exit. Physical writes and dock transitions have only been simulated in testing.

**Direct controls are experimental** and limited to the Flow X13 GV301QH with a responding interface. Each change needs confirmation. Silent, Balanced and Turbo select firmware presets. Turbo requires AC power. Charge limits are 60%, 80% or 100%. Use the same buttons to select a different preset or return to 100%. A successful firmware acknowledgement does not verify the resulting behaviour. Some firmware cannot report the current charge limit. Settings may outlast Daybreak and are never automatically reapplied. Monitoring continues while G-Helper or Armoury Crate is running, with changes disabled. Daybreak does not stop either application or install drivers.

See [Mixer, wireless and display controls](docs/devices.md) for details. These controls work in both desktop modes. Wi-Fi and Bluetooth switches require confirmation. Changes can affect remote connections and wireless input devices. Windows still handles pairing, network selection and resolution changes.

Click the **sliders** on the Command Centre sidebar or choose **Control Centre** in its right-click menu, Daybreak Start → Tools or the tray menu. The menu remains available when the display is too short for the sliders button. Use **F5** to refresh or **Esc** to close.

![Control Centre with fictional system readings in the Harten theme](docs/control-centre.png)

- Adjust the default multimedia output’s **Volume** or use **Mute**. A connected output can have its own setting. Daybreak checks that the selected device still matches before applying the change.
- **Built-in brightness** is available when Windows identifies one supported internal panel with a matching brightness controller. Daybreak uses the panel’s supported levels. For an external monitor, use its controls.
- **Mixer** adjusts individual playback sessions. **Displays** shows resolutions, identifies displays and moves Control Centre between them. Command Centre also offers Windows Settings links.

Opening Control Centre never changes your sound, network or display settings. A volume, mute or brightness change you make stays in Windows after Daybreak closes. Move the slider back or toggle mute to reverse it. The controls use ordinary user permissions and do not save device IDs.

For a standalone window, use `Harten.Daybreak.exe --controls Harten` with your executable’s actual filename. The optional theme can be Daybreak, Harten, Light or Dark. This path skips the saved profile, agents, taskbar, tray and desktop widgets.

### Daybreak Task Manager

Under **Settings → Command Centre → Daybreak only**, you can opt into **Ctrl+Shift+Esc** for Daybreak Task Manager. The choice defaults to off. While the taskbar and recovery guard are running, Daybreak handles the shortcut when ready. The shortcut remains with Windows when Daybreak releases its keyboard handler. To switch back, untick the option or press **Ctrl+Alt+Shift+F11** to restore Companion. In the shell, **Ctrl+9** opens Task Manager. The process list stays read-only.

Click the **CPU and memory meters** on the sidebar or the desktop. You can also choose **Daybreak Task Manager** in Daybreak Start → Tools, the sidebar’s right-click menu or the tray menu. Open it again to bring the same window back. In **Settings → Daybreak Task Manager**, you can enable **Ctrl+Alt+T** if it’s free. The tray menu shows the shortcut when registered.

![Daybreak Task Manager with fictional process names and resource readings in the Harten theme](docs/task-manager.png)

- **Grouped** combines processes with the same executable name. Click a group or press **Enter** to see its members. These groups can include unrelated processes with the same name. **Individual** lists each process separately.
- Use **Ctrl+F** to filter by name or an exact process ID. Click a column heading to sort, then click again to reverse. Sorting by PID switches to individual processes. **Esc** clears the search, then closes the window.
- **Pause** freezes the readings while you investigate. The charts show up to one minute of system CPU, physical memory and GPU use. Daybreak [adapts the sample interval](#adaptive-refresh) and stops on pause, minimise or close.
- Process CPU is a share of the machine’s logical processor capacity. The first reading needs two samples. Memory is the working set in MiB, including shared pages that can count towards several processes. A dash means a counter is unavailable. Group CPU and memory totals need readings for all members.
- **GPU** shows the busiest engine across the PC or within a process. A group shows the highest available member reading. Windows may supply a system GPU reading without reporting a counter for an individual process.

**Manage an app.** Expand the group and select a single process. Use **Close app** to request a normal close so the application can offer to save. Use **End task** only if you’re willing to lose unsaved work in the selected process. Daybreak asks for confirmation with the name and PID, with **No** selected by default. Cancelling never escalates a close into an end request.

Both actions require an ordinary desktop app running as the same user in this session, with one eligible visible window on the current desktop. Daybreak checks the process, creation time, executable path, permissions and window again after confirmation, including for paused readings. It skips system, protected and elevated targets and never ends a whole process tree. Use **Windows Task Manager** for unsupported actions. The Windows tool is always available through Daybreak Start.

**Codex activity.** Select **Codex** to filter the list to recognised Codex executable names. The summary covers all matching processes, even when the search field narrows the list. Agent Pulse counts include selected Codex conversations across workspaces. Open **Agent Pulse** for details. Windows processes can be shared, so Daybreak doesn’t assign CPU or GPU use to individual conversations. The figures exclude remote inference, the shared ChatGPT app and unrelated tools such as shells.

Process names, IDs, creation times and counters stay in memory. The process view doesn’t collect command lines or window titles. If Windows denies a request to restore a minimised Windows Task Manager, Daybreak can ask the system copy of Task Manager to show itself. It verifies that the same window returns.

To run this window on its own, use `Harten.Daybreak.exe --tasks Harten` with the actual filename of your download. The theme argument is optional. This mode skips the saved profile, tray, desktop, global shortcuts and Agent Pulse.

#### Resource Intelligence

**3.13 taskbars** use one surface for all commands in Command Centre and the independent shell. The Win32, Direct2D and DirectWrite renderer no longer needs a hidden WPF control for each app. The compatibility drawing path uses the same layout. Right-click a bar and toggle **Use Direct2D taskbars** to compare them. Check **Daybreak memory** for the active renderer. In the [matched 3.12 and 3.13 tests](docs/native-taskbar.md), 16 app slots used 2.02 MiB less private RAM in Command Centre and 2.39 MiB less in the independent shell.

See the [3.11 recovery memory comparison](docs/recovery-memory.md) for the private RAM, commit and working set of each helper.

**Daybreak memory** in Task Manager → Resources profiles the desktop and its attached recovery process in either mode. In Command Centre, `Harten.Daybreak.exe --desktop --memory` opens it at launch. **Measure from now** sets a baseline without forcing garbage collection or trimming working sets. The chart retains up to 60 readings while the window remains open. The duration, change and sampled peak cover the full period since the baseline. It samples every two seconds while visible and less often while idle or covered.

- **Private RAM** combines resident pages exclusive to each process. **Working set** also counts shareable pages, which can overlap between apps. **Commit** includes private pages outside RAM. A dash means a counter is unavailable.
- The desktop breakdown shows estimated managed heap, allocation rate and the results of the last natural garbage collection. The heap is part of the process totals. Allocation counts include objects already reclaimed. Readings are local and never saved to disk.
- The packaged Daybreak-only taskbar extracts its embedded Rust guard under the Daybreak profile's `native` directory and verifies the file before each launch. The managed guard remains the fallback for development builds and when Windows blocks a native launch. If recovery cannot be established, Windows keeps its taskbar. The portable independent shell uses a separate Rust launcher. Timed desktop trials keep their managed supervisor.

Open **Start → Resource Intelligence** or **Daybreak Task Manager → Resources**. In the independent shell, press **Ctrl+9** and choose **Resources**. Opening the tab only reads local counters.

![Resource Intelligence II with fictional RAM and commit readings](docs/resource-memory.png)

- **Memory** ranks app groups and service hosts by private RAM. Choose **Commit** to find the largest commitments. Select a row for changes and peaks. Group totals exclude shared memory and cannot account for everything Windows uses.
- The warning appears at 10% available RAM or 90% of the commit limit. At 5% available or 95% committed it becomes urgent. You can have RAM available and still be close to the commit limit.

- **For Codex** puts optional game launchers, overlays and music apps first. Select a row for advice. Check downloads, sync, recordings and unsaved work yourself. Daybreak recognises executable names and cannot tell whether an app is safe to close. The estimate counts the group's current private RAM. Exiting through the app may free less.
- **Apps** shows the wider process list. **Services** shows the Windows service hosts available to this account. A shared host has a single row for its combined use. Services are read-only. Choose a column heading to sort within each section or use **Ctrl+F** to filter.
- **Available RAM** measures physical headroom. **Commit** shows memory Windows has promised to back. Compare it with the current system limit, which can change. The [Windows process counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2) distinguish private RAM from committed bytes. A dash means a measurement is unavailable.
- **Growth** flags groups whose private RAM or commit has grown by at least 64 MiB over at least a minute with three or more increases. Growth alone cannot diagnose a leak. History requires stable process identities, resets when membership changes and covers up to five minutes. The memory page samples every ten seconds or every thirty seconds when covered. Leaving the page, minimising or closing clears the samples.

Choose **Daybreak CPU** in Resources or scroll down in **Performance**. Select **Measure from now**, try a search or open a folder, then compare the results with an equally long quiet period. Resetting starts a new interval in both views. The recovery helper runs separately.

![Daybreak CPU showing fictional worker calls, processor time and cycle share](docs/daybreak-cpu.png)

- **CPU time** adds up [processor time](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreadtimes) across the main process. **Cycle %** is a share of [Daybreak’s cycles](https://learn.microsoft.com/en-us/windows/win32/api/realtimeapiset/nf-realtimeapiset-querythreadcycletime). It can show brief work below one CPU time tick. A 50% share means half of Daybreak’s cycles, even when the computer is nearly idle.
- **Calls** counts completed sections of worker code. Nested work counts once. The interface thread includes all work on the main dispatcher.
- **WPF rendering** measures CPU on threads whose [entry point](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntqueryinformationthread) belongs to the WPF graphics library. This excludes GPU time and Windows desktop composition. The query is optional and can be unavailable on some builds.
- **.NET maintenance** and **Desktop shortcuts** use a small set of recognised [thread descriptions](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreaddescription). Pool workers can perform several kinds of work and never count as dedicated maintenance threads. Discovery runs on demand and repeats at most every thirty seconds while viewing diagnostics, or on reset.
- When a dedicated thread exits, Daybreak keeps its last confirmed totals until reset. **Other threads** includes unrecognised or unfinished work and the time between a thread’s last reading and exit. A partial reading means some counters were unavailable or sampled at different instants.
- The counters contain no filenames, prompts or call stacks. They accumulate in memory from launch or reset. Pausing Performance stops its refresh while counters continue to accumulate.

**Coding focus** offers temporary CPU priority changes in Command Centre and the supervised replacement shell. Preview and trial stay read-only. Choose the optional background apps you recognise, review the process IDs and confirm **Apply focus**. Nothing is preselected. Daybreak rechecks the same running processes and skips windowed, elevated, service, protected or ineligible instances. It never lowers browsers, developer tools or arbitrary processes from this view.

This change moves eligible Normal processes to Below normal. It does not free RAM, disable startup entries or edit your saved Coding work profile. Use **Undo focus** or close Task Manager normally to request restoration. After a crash or a failed restore, an affected process may keep its lower priority until exit. New instances never inherit an approval from Daybreak.

#### Startup and background controls

Open Daybreak Task Manager from the CPU and memory meters. Choose **Startup** to change what runs at your next sign-in or **Background** to manage something running now. Opening either view makes no changes.

![Startup view with fictional personal and shared entries](docs/startup.png)

**Startup** lists existing desktop registrations from the [Windows Run keys and Startup folders](https://support.microsoft.com/en-us/windows/experience/startup-boot/configure-startup-applications-in-windows). Search by name and select a **This user** row. Choose **Disable** or **Enable** and confirm. To undo, select the same row and choose the opposite action. **Refresh** or **F5** reads any changes made elsewhere. Your choice persists in Windows after Daybreak exits. It leaves running apps, commands and shortcuts alone.

Daybreak compares the registration and current approval again before changing just the user’s Explorer startup approval. This Windows data format is undocumented and can change. Unrecognised formats, shared registrations and unsupported files are read-only. Use **Windows Startup Apps** for other entries, including packaged apps. The list does not cover services, scheduled tasks or every way a program can start. Startup commands are compared locally and are never displayed or saved in a Daybreak profile.

![Background view with fictional processes, resource usage and priority](docs/background.png)

**Background** shows eligible processes in your interactive Windows session with no visible or minimised top-level window. A windowless helper can belong to an open app. Expand a group to select one process by PID.

- **Lower priority** changes Normal to Below normal so other work takes precedence when the CPU is busy. **Restore normal** reverses it. This setting applies to the running process and doesn’t cap CPU or memory use.
- **End task** can interrupt work or lose unsaved data. An app may restart its helper. Ending one process leaves other processes and future sign-ins alone.

Each action needs confirmation. Daybreak rechecks identity, permissions and window state before acting. Elevated, protected, critical and service processes are excluded. Background classification runs only while this tab is sampling. Opening Startup stops the process sampler.

### Application switching

In Command Centre, look for the **overlapping windows** button above the running apps. Its number is the total number of available windows. On displays too short to fit a full row, use this button to switch windows. This works with the sidebar on either side, fixed or set to auto-hide.

- **One window** — click its taskbar icon to bring it forward, click the active icon to minimise it and click again to restore it. This also works with the taskbar’s Files button. Selecting an app from the sidebar or a preview brings it forward.
- **Several windows** — click the numbered app icon and choose the window you want. **All apps** returns to the full list. Windows may group separate browser profiles under different icons.
- **Open windows** — select the overlapping windows button, right-click the sidebar and choose **Switch windows**, or press **Ctrl+Alt+W**. Search by app name or title.
- **Choose a window** — click **↑** or **↓** in the footer to move the highlight. Click **Switch** to bring that window forward or **Close** to dismiss the list. You can also click a row to switch directly. If the highlighted window disappears, select another before switching.
- **Keyboard shortcuts** — use **↑** and **↓** to select, **Enter** to switch, **Ctrl+F** to return to search and **Esc** to close.

![Open windows showing fictional Explorer, Notepad and Calculator windows, including active and minimised windows](docs/open-windows.png)

The long coloured marker follows the active app. A short dim marker means all its windows are minimised. Hover for details or use the mouse wheel over the icons to reach more apps. The list covers the current Windows virtual desktop across displays. Tool windows, hidden or inaccessible windows and Daybreak itself are excluded. Windows can [decline foreground activation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setforegroundwindow). If a window has closed, choose a different one.

**Settings → Command Centre → Application switching** lets you turn off the shortcut, hide window titles or disable the whole feature. **Private display** always substitutes numbered labels for titles. The switcher keeps its list and search in memory, takes no screenshots and saves no window titles. Scanning pauses when neither bar is visible. Switching to Classic or quitting releases the shortcut. [Daybreak Alt+Tab](#daybreak-shortcuts-and-previews) is optional in Daybreak only.

## My Attention

Select agents in [Agent Pulse](#agent-pulse-for-codex). With **Command Centre** enabled, the agent widget shows **My Attention** and stays visible when the list is clear. **Classic** keeps the full Agent Pulse widget. Both profiles have **My Attention** in Daybreak Start and the sunrise tray menu.

Click the **bell** on the toolbar or the widget heading to see the whole list. Workspace focus filters Pulse only. A decision in a different project still appears here.

**An agent can keep working while it waits for you.** If it asks two questions through Codex, both stay in My Attention. Answering the second leaves the first in place. Each **Unanswered question** has its own entry, alongside any new error or report from that agent. The bell counts items, so the total can exceed the number of agents.

| Group | What appears |
| --- | --- |
| Decisions | Answer supported asynchronous Codex questions directly in Daybreak. Handle approvals, blocking prompts and other requests in the source app. Older unconfirmed signals appear as **Check request**. |
| Errors | A failed turn or an error reported by a local feed. |
| Ready to review | A completed turn with a fresh final report from the past 24 hours, or an explicit completion from a local feed. A silent finish, interrupted turn or earlier update does not qualify. |

![My Attention with category filters, search, one fictional question, one build error and one completed report](docs/my-attention.png)

**Open in Codex** takes you to the conversation. Opening it leaves the item on the list. **Mark reviewed** hides that error or report locally across restarts. **Undo review** reverses the most recent mark during this session. A newer report can appear again. Decisions cannot be marked reviewed.

### Filter My Attention

Select **Decisions**, **Errors** or **To review** to narrow the list. **All** searches across categories. The counts at the top, on the bell and in the desktop widget always cover the full inbox. New items appear as the list updates.

Press **Ctrl+F** to search names, questions, status labels and updates. Every word must match the same item. For example, `R12 build` finds a build mentioned by Reviewer 12. Search stays in the current window and is unavailable in **Private display**.

If a decision is outside the results, select **Show 1 hidden decision** (or the displayed count) to see all decisions. Clicking a question on the desktop brings that exact question into view. **Clear filters** or **Esc** restores the full inbox. Press **Esc** again to close the window.

### Answer from My Attention

The desktop tile shows a short preview. Open **My Attention** to read and search questions up to 4,096 characters. The inbox filters sensitive text and wraps longer questions. Scroll to reach the actions on a small screen. Secret and oversized questions stay in Codex.

1. Click a question labelled **Answer** on the desktop, or open the bell and select **Answer** under the question. Check the agent name, thread and question.
2. Choose a suggested answer or type your own. Suggestions fill an editable draft. Enter starts a new line. Cancel discards the draft.
3. Select **Send answer** to queue one message in that conversation. This can resume work with the chat’s permissions and use its model. A busy chat may wait for the next turn, and an unloaded chat may wait until it is reopened.

![An example Daybreak answer dialog with three suggestions, a multiline draft and an explicit Send answer button](docs/answer.png)

**Queued** means Codex accepted the message. The row remains until Daybreak sees the matching reply or cancellation. **Check queue** looks for a pending answer without sending another one. A message can leave the queue before it appears in the conversation. If delivery is uncertain, check the conversation before enabling another attempt. Daybreak never retries automatically.

This feature uses the [Codex app server](https://learn.chatgpt.com/docs/app-server) bundled with the OpenAI Codex Windows app and its [local message queue](https://learn.chatgpt.com/docs/developer-commands). Daybreak verifies the local thread and original question again before sending. The asynchronous reply format is a Codex implementation detail that may change. If verification fails or the app is incompatible, use **Open in Codex**. Daybreak does not answer approvals, permissions, synchronous prompts or local feed entries.

### How Daybreak tracks replies

For selected local Codex conversations, Daybreak follows structured question requests and matches replies by thread, request and question. It also recognises explicit cancellation or delivery failure. Progress updates, other messages, completed work, opening the conversation and restarting Daybreak leave an unanswered question in place. There is no age limit for a tracked question. A later report can still replace an earlier report.

Use **Answer** in My Attention or the Codex question controls. A reply can appear as ordinary chat text without the question identifier. Daybreak leaves the question visible because an unrelated message could otherwise hide a pending decision. Approval status and local JSON feeds still depend on the latest provider update. Missing or stale activity is flagged separately. Monitoring uses no model calls.

If you've confirmed your answer is already in the chat, choose **Already answered** under that question. This clears only that occurrence in Daybreak without sending anything or changing the Codex conversation. **Restore question** brings back the last locally acknowledged question that Codex still lists as pending, even after a restart. You can repeat it to restore earlier ones. These controls are unavailable for approvals, synchronous questions, queued or unconfirmed replies, and in Private display.

Daybreak starts with the last 1 MiB of each selected session, so it can miss questions from before tracking began. It then follows appended records in order, including work done while Daybreak was closed. Catch-up runs in batches of up to 4 MiB per thread per refresh. Individual records over 512 KiB are skipped. Tracking is bounded to 512 open questions across the selection. Keep a conversation selected for continuous tracking.

**Private display** shows counts only and disables direct replies. My Attention uses these files under `%LOCALAPPDATA%\Harten\Daybreak`.

- `questions.json` stores thread IDs, file positions, timestamps, fingerprints and hashed request identifiers. Daybreak re-reads the original question for display when available. It does not save the question, options or your answer in this file.
- `attention.json` stores up to 512 reviewed items by agent ID, category and timestamp. It contains no message text.
- `reply-status.json` stores question fingerprints and delivery states after a send attempt. Daybreak does not save drafts or answers. Codex stores a submitted message, including the original question and your answer, in its own queue and conversation history.
- `answered-questions.json` stores up to 512 local acknowledgements as fingerprints of the thread, request, question index and timestamp. No question or answer text is saved here.

In **Settings → Command Centre → My Attention on the desktop**, choose **Always** (default), **Only when needed** or **Sidebar only**. The last option hides the agent widget and leaves the bell and Start available. Clearing the Pulse selection turns off both agent widgets.

## Arrange your desktop

Drag the weekday, calendar, weather, system meters, Agent Pulse, My Attention, reminders, note or dock with the left mouse button. The meters move as a set, as do the dock controls. In Pulse or My Attention, drag the heading to move the panel and use the edge grips to resize. A click without dragging still opens the usual action.

Positions save locally as you drop each widget in Preview or desktop mode. The preview shows a single canvas. In desktop mode you can drop a widget on another display. Daybreak remembers the display and the relative position within its work area. It falls back to the primary display if a saved screen is missing. To reposition the expanded Pulse list, drag its title bar and close it.

Drop Calendar or Weather within five logical pixels of the other tile’s top edge to line them up on the same display. They will keep their row when the available desktop height changes. Drag either tile farther away to position it independently.

To recover a hidden or overlapping widget, right-click the sunrise tray icon and select **Reset widget positions**. You can also choose **Settings → Reset widget positions → Save settings**. This leaves sizes, the thread selection, notes and wallpaper intact.

## Agent Search

Open **Daybreak Start → Chats → Enable Agent Search**. Or launch with `Harten.Daybreak.exe --desktop --agent-search` to open that tab. After you opt in, typing at least two characters in **All** shows up to two matching messages alongside other results. Choose **All matches** or switch to **Chats** to keep the query and see up to 100 matches. An empty Chats search shows the latest message from each thread.

Search covers local Codex conversations, their archives and subagent replies across workspaces, including conversations you do not follow in Pulse. Choose a match to read the full message. Press **Esc** to return to results. **Open in Codex** opens the conversation in Command Centre. In the independent shell, **Copy Codex link** provides the same conversation link without launching an external app.

| Try this query | What it finds |
| --- | --- |
| `delivery process` | Both terms in a message or its title. Exact phrases, close spellings and recency influence ordering. |
| `"delivery process"` | A literal phrase, ignoring case. |
| `agent:"Studio 1" from:me` | Your messages in threads with a matching title. Use `from:codex` for replies and updates. |
| `project:studio after:2026-12-01 before:2027-01-01` | Substrings of the session’s working folder name, from the first local date up to but excluding the second. Use `on:2026-12-15` for one day. |
| `is:decision release` | Messages with decision wording, such as approved or declined. Check the original context before relying on it. |
| `is:archived` or `is:subagent` | Archived conversations or subagent messages. |

Daybreak reads completed local messages under `CODEX_HOME` (normally `%USERPROFILE%\.codex`). It skips automatic Guardian reviews, tool logs, reasoning and internal context. Images are not searched. Missing or inaccessible files, incomplete records and individual records over 16 MiB can leave gaps. This is local text matching. It does not send queries to a provider or generate an answer.

The first scan runs in the background. Subsequent searches check for changes about every six seconds while open. **F5** refreshes. The local `agent-search` folder under Daybreak’s settings holds an opt-in marker and per-thread positions, with no message bodies or query history. Closing search releases its in-memory text cache after 90 seconds. **Private display** suspends search. **Turn off and clear** removes the index and opt-in marker without changing Codex or the Agent Pulse selection. Preview and timed shell trials use a session-only index.

## Agent Pulse for Codex

Follow up to 100 agents across Codex, Claude Code, VS Code and local feeds. The tile shows totals above a scrollable list with priority updates first. Click the **Agent Pulse** heading or **Open** for longer updates, timestamps and a search field. The list refreshes while open. Choose **Activity** for the [timeline and local rules](#agent-activity).

**Other tools** can report status through an optional [local JSON feed](docs/agent-providers.md). Try the [example file](examples/agents.json) without a Codex account. Feed entries only display activity. Daybreak never runs commands or follows links supplied by a feed.

**Codex** needs at least one conversation saved locally under your Windows account. No API key, hooks or plugins are required. If the picker is empty, start a local Codex conversation and reopen the picker. If you use a custom `CODEX_HOME`, start Daybreak with the same local directory configured.

1. Press **Ctrl+P** in Preview to choose agents the first time. Once configured, **Ctrl+P** opens the activity list. Select **Choose agents** there to edit the selection. The sunrise tray menu also has **Choose agents**, and Settings has **Agent Pulse → Choose agents**.
2. **Threads** opens with conversations and local feeds sorted by **Recent first**. Use the menu beside search for **Oldest first** or **Name A–Z**. Search by name and select rows individually or in the order shown. Each selection uses a unique ID, so renaming a thread keeps it selected.
3. Select **Private display** for counts only, particularly when sharing your screen. The picker itself shows titles so you can choose threads.
4. Choose **Save**. If you opened the picker from Settings, also choose **Save settings**. **Clear shown** affects only visible matches. To disable Pulse, clear the search field, choose **Selected → Clear all** and save.

**Selected** shows your choices across tabs. **Subagents** lists helpers started by other conversations. **Reviews** lists automatic [Codex Guardian checks](https://github.com/openai/codex/blob/main/codex-rs/core/src/guardian/review.rs) of proposed actions for risk and authorisation. **All** searches across all categories.

![Agent Pulse thread picker with example conversations sorted by recent activity](docs/thread-picker.png)

Pulse checks files roughly every six seconds and refreshes the list of local names about once a minute. You can start the application directly in desktop mode with `Harten.Daybreak.exe --desktop`.

### Export a Codex conversation

When starting Daybreak with agents already selected, `Harten.Daybreak.exe --desktop --pulse` opens Agent Pulse alongside the desktop.

Right-click a Codex thread in **Agent Pulse** and choose **Export as HTML…** or **Export as Markdown…**. With the row focused you can also press **Shift+F10**. To export a conversation you do not follow, open **Choose agents**, search for it and right-click the row. You can leave its checkbox untouched. The desktop Pulse widget and Codex sidebar offer the same menu. Left-click still uses the usual conversation action.

| Format | What you get |
| --- | --- |
| HTML | One offline file with a light or dark reader, a progress toggle, a link to the latest message and screenshots embedded in the session. |
| Markdown | UTF-8 text with headings, timestamps, questions, answers, progress updates and fenced code. Embedded images are marked as omitted. |

Pick a new filename in a local folder outside Codex storage. Daybreak reads a snapshot in the background and reports how many messages it saved. Cancel to discard the unfinished file. For an active thread, export again under a new name to include later messages.

The exporter reads local Codex session files on demand. It checks the thread ID and prefers completed user and assistant messages. It skips internal instructions, reasoning, tool calls and tool output. Incomplete or oversized records (over 16 MiB each) may be skipped. Only supported image data already embedded in the conversation can be included. Daybreak never fetches images or reads files named in a message.

Private display hides the export commands. Automatic Guardian checks have their own **Inspect** view. Other providers, missing sessions and status feeds do not provide a Codex transcript. Review the saved file before sharing it. Visible text, links and screenshots may contain sensitive information.

### Inspect Guardian reviews

In **Agent Pulse → Choose agents → Reviews**, search by the parent conversation title when available. Click a review name or **Inspect** to see its history. The checkbox controls whether you follow that session. You can also focus a review and press **Enter** to inspect it or **Space** to toggle the selection.

One session can contain many actions. The newest appear first. **Allowed** and **Blocked** reflect explicit Guardian decisions. **No decision** covers errors, interruptions and missing or unreadable results. An approval alone doesn't establish that the action ran. Daybreak shows the recorded reason, risk level and user authorisation when available.

![Example Guardian decisions in a fictional release checklist](docs/guardian-reviews.png)

Inspection is read-only and local. Daybreak reads the session header and up to the latest 16 MiB of the chosen file, showing up to 200 entries. It matches actions to decisions by turn ID. It shows a command or tool summary and omits scripts, raw tool arguments and embedded conversations. Reasons and titles can still contain sensitive details. **Private display** disables inspection. Close and reopen a review to refresh it.

### Open a conversation

Click a Codex row on the tile or in the expanded list to open that exact conversation in Codex. In the list, you can also filter by name, press **Tab** to focus a row, then press **Enter**. Private display hides the rows and their links.

Daybreak uses the [desktop app’s local chat link](https://learn.chatgpt.com/docs/app/commands#deep-links) with the thread ID. It sends no prompt or message. If Windows cannot launch the link, check the default app for the `codex` protocol. Daybreak offers to copy the link if the launch fails. The conversation must be available to the installed desktop app.

### Resize Agent Pulse

- Drag the **horizontal line at the top centre** up to show more agents at the same width. Drag it down to shorten the list. Scroll the rows to reach the rest. The heading stays in place while scrolling.
- Drag the **vertical line on the left** to change just the width. Use the **top-left corner** to adjust both dimensions freely. Double-click that corner to reset the tile.
- **Settings → Agent Pulse** also has independent sliders for width (75–250%) and height (75–600%). The tile grows into the available space without covering other widgets. Its text size follows the general desktop widget zoom. Existing v0.3 sizes carry over as the starting width and height.
- Drag any edge or the **bottom-right corner** of the expanded list to change its width and height. Close the list to save the size. The counts-only privacy window stays compact.

| State | What the local record indicates |
| --- | --- |
| Active | Recent activity in an open turn. A scheduled sleep also counts as active until its expected wake time. |
| Waiting | A recent recognised input or approval request. Confirm any action in Codex. |
| Idle | Last turn ended or was interrupted. This includes unloaded threads. |
| Stale | An open turn or input request has no new activity for over ten minutes, allowing for scheduled sleeps. |
| Error | A failed turn was recorded. |
| Unknown | The selected file or a readable activity record is missing. |

Updates are short excerpts of visible assistant messages. If the most recent turn ended silently, a previous report may appear with its own date and an **Earlier update** label. The timestamp on the row refers to the latest activity. A status is an estimate from local records. Check Codex for authoritative approvals, runtime state and job completion.

### Local data and compatibility

Pulse uses the local `sessions` directory and optional `session_index.jsonl` under `CODEX_HOME`, defaulting to `%USERPROFILE%\.codex`. When you open **Choose agents**, Daybreak reads up to 64 KiB at each end of each local session file to identify the session type and latest complete event timestamp. Unknown types stay visible in **Threads**. If no timestamp is available, Daybreak uses the file’s modification time.

For current status Pulse reads up to the last 1 MiB of each selected changed file and caches a small result in memory. [Question tracking](#how-daybreak-tracks-replies) separately follows new records. The layout and event formats are implementation details that may change across Codex versions. Archived, cloud-only and unsaved sessions without local rollouts are outside its scope.

Daybreak saves the selection, privacy preference and widget dimensions in the existing settings file. Monitoring reads local files and does not make model requests. The [answer dialog](#answer-from-my-attention) uses Codex’s local app server for deliberate sends and queue checks. Daybreak does not edit Codex session files. The reader excludes prompts, reasoning and tool output from display. Filters reduce common sensitive text in excerpts, but titles and assistant messages can still contain confidential information. The answer dialog shows the original question and suggested choices. Use **Private display** to hide individual activity.

## What works

| Control | Action |
| --- | --- |
| Weekday and calendar | Follow local time. Click the calendar or clock for Windows date settings. |
| System meters | Show CPU, physical memory, system drive space used and the busiest network adapter's link usage. Click to open [Daybreak Task Manager](#daybreak-task-manager). |
| Reminders and notes | Store a checklist and one multiline note locally. **Done** removes a reminder when you save. There are no timed notifications. |
| Daybreak Start | Open apps, selected threads, projects, folders or tools. **Ctrl+K** opens it in Preview. |
| Dock | Open File Explorer, Notepad, Calculator, network settings or sound settings. **Ctrl+,** opens Daybreak settings in the preview. |

Daybreak keeps the desktop widgets low in the [Windows stacking order](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos). The optional Command Centre toolbar stays above normal windows. Daybreak only hides Explorer’s taskbar while the replacement is running. It does not inject code into Explorer, install a service or add itself to startup. The Classic dock launches apps. Command Centre can also switch between open windows. Windows still handles system notifications.

[Show Desktop](https://devblogs.microsoft.com/oldnewthing/20040527-00/?p=39153) can temporarily cover the widgets. Use **Show desktop widgets** from the tray to bring them back. The preview simulates frosted glass using the bundled picture. Desktop mode uses translucent panels without taking screenshots.

## Data and privacy

Daybreak Start stores your selected paths, place labels, links to thread IDs, pin keys and recent item keys in plain text in `%LOCALAPPDATA%\Harten\Daybreak\start.json`. It does not save your search terms, conversation excerpts or the application catalogue there. The catalogue is cached in memory for three minutes. Private display hides linked items without deleting them. Ordinary folder names and non-linked places remain visible.

Settings, notes and checklist items are stored in plain text under `%LOCALAPPDATA%\Harten\Daybreak\state.json`. Keep sensitive information out of desktop widgets. Applying the wallpaper also saves the bundled PNG and a local undo record in that folder. Restore your preferred wallpaper before removing those files. No account, telemetry or sync is required.

Weather is optional. Enter a label and decimal latitude and longitude. London is the editable example. While enabled, the app sends the coordinates rounded to three decimal places to [Open-Meteo](https://open-meteo.com/) on startup, when settings are saved and every 30 minutes. It does not request your device location. The [free endpoint](https://open-meteo.com/en/terms) is for noncommercial use. Displayed weather data is [attributed to Open-Meteo](https://open-meteo.com/en/licence) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Temperatures are rounded to whole degrees Celsius and weather codes are converted to short labels and icons.

## Build and verify

The project uses the Windows desktop framework with no third-party UI libraries. The .NET 10 SDK targets .NET 10. A .NET 9 SDK compatibility build can also run on the .NET 10 Desktop Runtime.

The ordinary .NET build uses the standard matcher. See [Building the native engine](docs/file-search.md#building-the-native-engine) to embed Rust in a development build. Published x64 releases include it.

```powershell
dotnet build Daybreak.csproj -c Release
dotnet run --project tests/Checks.csproj -c Release
dotnet publish Daybreak.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts
.\artifacts\Harten.Daybreak.exe --render example.png
.\artifacts\Harten.Daybreak.exe --render harten-preview.png Harten
.\artifacts\Harten.Daybreak.exe --render attention-preview.png Harten attention
```

The offline checks cover workspace persistence, display remapping, window matching, profile persistence, synthetic Codex sessions, privacy, malformed weather responses and simulated wallpaper changes. They do not move real windows. The render command writes a new PNG with sample data without loading your profile or Codex sessions. Use a fresh output filename. The executable requires a compatible [Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Contributing

See the [contributor guide](CONTRIBUTING.md) for a private test setup, a Pulse benchmark with 20 and 100 fictional threads, and how to send a pull request. The [provider guide](docs/agent-providers.md) covers both the JSON feed and adding a compiled adapter. [Windows checks](.github/workflows/windows.yml) run on pushes to main and pull requests.

The code is available under the [MIT licence](LICENSE). See [artwork details](Assets/README.md) for the generated wallpaper, icon and font information.
