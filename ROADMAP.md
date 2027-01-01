# Harten Daybreak roadmap

Daybreak aims to be an open-source, agent-first desktop environment. Its job is to surface decisions and errors, connect them with the right projects and help you resume work quickly. See the [README](README.md) for what you can use today.

The [changelog](CHANGELOG.md) covers each published version and upcoming changes. [GitHub Releases](https://github.com/lavann/Harten-Daybreak/releases) has the Windows downloads.

## Guiding principles

1. Open source and extensible.
2. Local-first, with no mandatory cloud subscription.
3. No unnecessary AI inference costs.
4. Lightweight and measurable resource consumption.
5. Reversible Windows customisation.
6. Support multiple AI providers.
7. Keep the user in control of consequential actions.

## Version history

| Version | What changed |
| --- | --- |
| 0.1–0.5 | Desktop widgets, a launcher, optional Agent Pulse for local Codex threads, conversation links, resizing and saved widget positions |
| 0.6 | Command Centre with a fixed or auto-hiding toolbar |
| 0.7 | Daybreak Start, app and project search, pins, recent items and four themes |
| 0.8.0 | Named window layouts with restore and one level of undo |
| 0.8.1 | Optional reopening of missing Chrome Stable profiles for saved layouts |
| 0.8.2 | Workspace links to agents, an optional Codex conversation to open on restore, and a [local JSON feed](docs/agent-providers.md) for other tools |
| 0.9.0 | [My Attention](README.md#my-attention) lists decisions, errors and new reports. Command Centre gets a dedicated bell and attention widget. Classic keeps Agent Pulse. |
| 0.9.1 | [Unanswered Codex questions](README.md#how-daybreak-tracks-replies) stay visible across new activity and restarts. Each answer clears its matching question. |
| 0.9.2 | [Answer asynchronous questions](README.md#answer-from-my-attention) from the widget or the bell, with editable drafts and delivery tracking. |
| 0.9.3 | [Filter My Attention](README.md#filter-my-attention) by category, agent or message and see when a decision is hidden by a filter. |
| 0.9.4 | [Project Workspaces](README.md#project-workspaces) combine websites, Chrome profiles, folders and PowerShell starting directories with optional window layouts and agents. |
| 1.0.0 | [Application switching](README.md#application-switching) adds running app icons, grouped windows and a searchable picker to the Command Centre sidebar. |
| 1.0.1 | [Windows taskbar and system tray](README.md#windows-taskbar-and-system-tray) adds opt-in taskbar auto-hide, restoration and a shortcut to the Windows tray. |
| 1.0.2 | Changing Windows taskbar auto-hide preserves the Daybreak sidebar and explains unsupported positions and existing Windows preferences. |
| 1.1.0 | [Daybreak Task Manager](README.md#daybreak-task-manager) adds local CPU and memory history, process groups and a searchable, sortable process list. |
| 1.2.0 | Manage individual desktop apps with confirmation, view GPU usage and compare local Codex resource use with selected Agent Pulse counts. |
| 1.3.0 | [Startup and Background](README.md#startup-and-background-controls) add reversible sign-in choices and controls for individual background apps. |
| 1.4.0 | [Work profiles](README.md#work-profiles) link Daybreak refresh intervals, weather and temporary background priorities to workspace restores. |
| 1.5.0 | The [sidebar work switcher](README.md#sidebar-work-switcher) shows and switches workspaces and work profiles directly from Command Centre. |
| 1.6.0 | [Project Centre](README.md#project-centre) gathers workspaces, profiles, agent status, windows, resource use, local Git activity, files, notes and reminders. |
| 1.7.0 | [File search](README.md#file-search) adds a folder selection tree, local filename indexing, typo correction, initials and search filters in Daybreak Start. |
| 1.8.0 | [Search inside files](README.md#search-inside-files) adds optional per-folder content search with text excerpts, exclusions and limits on resource use. |
| 1.9.0 | [Control Centre](README.md#control-centre) adds sound and supported brightness controls, system status and shortcuts to Windows settings. |
| 2.0.0 | [Daybreak Shell](README.md#daybreak-shell) adds a windowed preview and a temporary Windows desktop trial with a VM recovery gate. |
| 2.0.1 | The [Command Centre sidebar](README.md#command-centre) adapts to available space and opens or restores the Windows On-Screen Keyboard. |
| 2.0.2 | [Open windows](README.md#application-switching) adds clickable arrows, Switch and Close buttons alongside keyboard shortcuts. |
| 2.1.0 | [Independent shell in a VM](README.md#disposable-vm-trial) runs real Windows applications with its own Start and dock, supervised recovery and verified application cleanup. |
| 2.2.0 | [Daybreak Files](README.md#daybreak-files) brings tabs, split view, favourites, folder search, previews and file operations to Command Centre and the independent desktop. |
| 2.3.0 | [Taskbar, system tray and notifications](README.md#taskbar-and-notifications) in Command Centre and the independent shell, including VM checks for both modes. |
| 2.4.0 | [Arrange windows](README.md#arrange-windows) adds snapping, per-window undo, display selection and additional taskbars in both modes. |
| 2.4.1 | The fixed sidebar and bottom taskbar meet at the corner as the Windows taskbar appears and hides. |
| 2.4.2 | Daybreak Start follows the clicked taskbar button on its own display. |
| 2.4.3 | Agent Pulse sorts conversations by recent activity and separates subagents and Guardian reviews. |
| 2.4.4 | Open a Guardian review to see its actions, decisions and recorded reasons. |
| 2.4.5 | My Attention keeps one live notification and retires superseded or resolved alerts. |
| 2.5.0 | Optional Daybreak-only taskbar, native tray icons, crash recovery and persistent taskbar pins. |
| 2.6.0 | Windows key for Daybreak Start, live taskbar previews, jump lists and an optional Daybreak Alt+Tab switcher. |
| 2.6.1 | My Attention shows and searches longer questions while keeping desktop previews compact. |
| 2.6.2 | Clear a question answered in ordinary chat with a reversible local acknowledgement. |
| 2.7.0 | Daybreak Files gains multi-selection, recursive transfers, drag and drop, the Recycle Bin, undo and redo, batch rename, archives, network shares, thumbnails, properties and optional Win+E. |
| 2.7.1 | Files opens local exFAT and FAT drives and handles unavailable folders without leaving stale actions enabled. |
| 2.8.0 | [Desktop and personalisation](README.md#desktop-and-personalisation) brings desktop icons, wallpaper choices, taskbar position and auto-hide, shortcuts and a [widget gallery](docs/widgets.md) to both desktops. |
| 2.9.0 | [Performance](README.md#performance), [system controls](docs/devices.md), incremental file search, optional Task Manager shortcut, tray compatibility and desktop icon visibility. |
| 2.10.0 | [Agent Activity](README.md#agent-activity) combines local Codex and Claude Code sessions, VS Code tasks, debugging, status feeds and [automation rules](docs/automation.md) in both desktops. |
| 2.11.0 | [Sessions](README.md#sessions) saves app layouts, Files tabs, optional workspace pins and gallery widgets, and supports opt-in recovery at Windows sign-in. Preview and VM sessions stay separate. |
| 2.12.0 | [Shell readiness](docs/shell-readiness.md) brings project tools, agents, desktop cards, search, pinning and switching to the independent desktop, with packaged accessibility and timeout tests. |
| 3.0.0 | [Opt-in Explorer replacement](docs/replacement.md) for a VM account with installed apps, window management, independent tray, supervised recovery and a Windows 11 release check. |
| 3.0.1 | Taskbar clicks minimise the active app and restore its window on the next click. |
| 3.1.0 | [Daily briefing](README.md#daily-briefing) shows overnight progress, decisions, errors and reports with links back to the work. |
| 3.1.1 | [Arrange taskbar apps](README.md#organise-taskbar-apps) by dragging, using the context menu or pressing Ctrl+Shift+Left or Right. |
| 3.2.0 | [Native Rust filename search](docs/file-search.md) across both desktops, visible engine and query timings, and a [reproducible WinRust comparison](docs/search-comparison.md). |
| 3.3.0 | [Live agent updates and interactive decisions](docs/agent-connections.md) for Codex and Claude Code, with provider fallback and user-confirmed choices. |
| 3.3.1 | Windows app icons in both desktops and lower allocation during large Codex session updates. |
| 3.4.0 | [Resource Intelligence](README.md#resource-intelligence) groups optional apps, tracks memory growth, explains service use and offers temporary Coding focus in both desktops. |
| 3.4.1 | Taskbar previews ignore duplicate dismissal requests during window close. |
| 3.4.2 | Toggle auto-hide directly from the Daybreak taskbar’s right-click menu in both desktops. |
| 3.4.6 | Maximised windows reclaim the available space on taskbar auto-hide and tray handoff. |
| 3.4.7 | Restore hover access when a maximised window covers the auto-hide strip. |
| 3.5 preview | [Event-driven window updates](docs/window-updates.md), selective redraws, Performance counters and a choice of sidebar edge on both desktops. Included in 3.6.0. |
| 3.6.0 | [Compact filename index](docs/index-comparison-3.6.md), shared directory prefixes, incremental block updates and visible index size. |
| 3.7.0 | [Resource Intelligence II](README.md#resource-intelligence) ranks memory use, separates RAM and commit pressure and measures Daybreak CPU by activity in both desktops. |
| 3.8.0 | [Adaptive refresh](README.md#adaptive-refresh) and CPU reporting for WPF rendering, runtime maintenance and desktop shortcuts across both desktops. |
| 3.8.1 | Daybreak CPU retains the measured work of threads that have exited. Desktop meters detect covering windows more reliably. |
| 3.9.0 | [Local conversation export](README.md#export-a-codex-conversation) from Agent Pulse to HTML and Markdown. |
| 3.10.0 | [Agent Search](README.md#agent-search) across local Codex conversations and archives from both Start menus. |
| 3.11.0 | Native Rust recovery and detailed memory diagnostics. |
| 3.12.0 | Win32 and Direct2D taskbar rendering. |
| 3.13.0 | [Single-surface taskbars](docs/native-taskbar.md) and virtual accessible buttons. |
| 3.14.0 | [Native Start](docs/native-start.md) in both desktops and on-demand loading of the conversation reader. |
| 3.15.0 | [Drive space and storage maps](README.md#drive-space-and-storage-maps) in both versions of Daybreak Files. |
| 3.15.1 | [Explore disk usage](README.md#drive-space-and-storage-maps) scans a selected local folder and its descendants. Zoom and Up stay within that folder. |
| 3.15.2 | [Show folder sizes](README.md#folder-sizes) measures visible folders in the background, supports sorting by size and remembers your choice across restarts. |
| 3.15.3 | [Network shares](README.md#archives-and-network-shares) open from a server name or IPv4 address. Transfers skip hidden entries and verify uploads before removing local originals on a move. |
| 3.16.0 | [Move and keep both](README.md#move-conflicts-and-reconcile) numbers incoming files and folders on name conflicts. Reconcile compares folders, exact file contents, document revisions, photos and video samples. |
| 3.16.1 | [Large network transfers](README.md#archives-and-network-shares) can exceed the file list limit and optionally include hidden project data and read-only files. |
| 3.17.0 | [Side by side and edge snapping](README.md#arrange-windows) in both desktops. Files adds picture grids, OneDrive locations and a hidden and system item toggle. |
| 3.18.0 | [Laptop Control](README.md#control-centre) adds read-only battery, power and cooling diagnostics with ASUS interface and controller checks. |
| 3.19.0 | Native ASUS temperature and fan readings, XG Mobile status and confirmation-based Flow X13 performance and charging presets. |
| 3.20.0 | [Laptop Control](README.md#control-centre) adds thermal history, laptop fan and power drafts and experimental XG Mobile transitions with confirmation and readback. |
| 3.21.0 | Review G-Helper profiles, save local power drafts, inspect 24-hour temperature peaks and control supported keyboard and XG Mobile lights. |
| 3.22.0 | Drag fan points, adjust CPU limits and save settings per performance mode in [Laptop Control](README.md#control-centre). |

## Where we’re heading

We prioritise everyday desktop use. As features grow, we document the parts contributors can reuse and extend.

| Target | Direction |
| --- | --- |
| Ongoing | Measure idle and active resource use, then reduce the largest costs |
| Contributions | Share small, tested components across both desktops. Document permissions and local data boundaries when adding providers or widgets. |
| Windows integration | Use measured workloads to decide where native code helps. Test broader indexing and event-driven updates against the current scoped search before expanding access. |
| Shell validation | Verify actual sign-in and reboot, updates, sleep and resume, extended workloads, more app and tray clients, assistive technology and physical display changes before recommending daily use. |

Linux and operating-system research are longer-term questions. [Contributions](CONTRIBUTING.md) can start with a small improvement to the Windows app.
