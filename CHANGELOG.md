# Changelog

Historical entries were backfilled from the source history. Each date is the UTC date of that version’s source commit.

## Unreleased

## 4.1.0 - 2027-01-01

### Added

- Files offers optional source content checks for recovery. This reads local selections before transfer and rechecks remaining items on recovery. Normal transfers skip this scan.

### Fixed

- A missing progress file no longer rewinds recovery to the first selection. Older jobs without progress records require manual review.

## 4.0.0 - 2027-01-01

Desktop 4.0 brings together file recovery, Explorer interoperability, device controls, window management and per-user MSI upgrades. Explorer replacement stays opt-in. Finish transfers and exit Daybreak before upgrading. When moving from portable to MSI, update existing startup and provider hook paths. [Coverage and remaining differences](https://github.com/lavann/Harten-Daybreak/blob/v4.0.0/docs/desktop-4.md).

### Added

- Open a standalone Files window with --files or highlight an item with --select. Windows folder associations remain unchanged.
- View can save sort, grouping and thumbnail size per folder. Folder identifiers are hashed locally. Ctrl+Shift+1–4 and 6 switch sizes or details.
- Drag column edges to resize, cycle focus with F6, use Ctrl+F6 for split view and Backspace for history. Details summarises multi-selection.
- The Files taskbar button shows selected-item transfer progress. Windows can also display progress on the Files window.

### Fixed

- Tab management and disk usage share a single context menu, including on shares where local disk scanning is unavailable.

## 3.37.0 - 2027-01-01

### Added

- The native recovery tests now run as console processes so a failed test stops packaging. The shell waits briefly for a previous instance handle to drain, still refuses duplicates and rechecks Explorer ownership. Tray recovery distinguishes renewed ownership from contention. Files coalesces bursts without waiting indefinitely. Keyboard navigation and screen reader labels improved.

## 3.36.0 - 2027-01-01

### Added

- Windows x64 releases include a per-user MSI with a Start shortcut, major upgrades, downgrade protection and uninstall. The portable ZIP remains the route for opt-in Explorer replacement.

## 3.35.0 - 2027-01-01

### Added

- Mixer lists available playback devices for confirmed per-output volume and mute changes. Displays offers on-demand DDC brightness for eligible monitors. System tools links to network selection and device settings.

## 3.34.0 - 2027-01-01

### Added

- Task Manager → Manage opens per-service controls, shared-host membership and process trees. Current-account service changes and per-process CPU affinity require confirmation. No automatic elevation or dependent-service shutdown.

## 3.33.0 - 2027-01-01

### Added

- Organise pinned Start entries into named groups and change order. Shell groups last for the session. Win+Z opens Arrange and Win+R opens Run when Daybreak handles the Windows key. Left and right layout choices offer another window for the other half.

## 3.32.0 - 2027-01-01

### Added

- Sort desktop icons by name, type, date or size. Reorder or hide hosted tray icons for their current registration session. Win+number selects a taskbar slot when Daybreak owns Windows key handling.

## 3.31.0 - 2027-01-01

### Added

- Create folders and rename individual items on writable network shares without overwriting. Copy cloud selections through Windows, with a download warning. Select multiple portable items or send files to a writable device folder with confirmation.

## 3.30.0 - 2027-01-01

### Added

- Files gains selection-following preview and details panes, tab reordering and folder detachment, closed folder recall, new documents and shortcuts, type grouping, Ctrl+wheel zoom and additional Explorer shortcuts.

## 3.29.0 - 2027-01-01

### Added

- File and desktop transfer recovery validates top-level identities, locks jobs across windows and prevents automatic replay after an uncertain interruption. Verify older jobs manually. Desktop paste also participates in exit checks.

## 3.28.0 - 2027-01-01

### Added

- Open System tools from Start or Control Centre for searchable process and service snapshots, memory by host, settings and management consoles. No background sampling.
- Lock, sign out, restart and shut down require confirmation. Daybreak does not force applications closed.

### Fixed

- Additional Files windows now appear on the independent taskbar and in keyboard cycling.
- Files refreshes pending changes when you return to a tab or dismiss a dialog. Session recovery now recognises active Windows transfers.

## 3.27.0 - 2027-01-01

### Added

- Recall the last snapped pair or save four session window groups under Arrange windows → Desks. Command Centre can also open Windows Task View and create or switch desktops.
- Notifications includes text and unread filters, media controls and a Windows history shortcut when Explorer is available.

## 3.26.0 - 2027-01-01

### Added

- The desktop supports copy, cut, paste, rename, properties and recycling personal icons. Double-click uses Windows associations.
- Drag files over running apps to switch, then drop into the app. Middle-click requests a new instance of supported apps. Right-click the clock for a calendar and use number keys on a focused taskbar. The Command Centre jump menu can request window or group closure.

## 3.25.0 - 2027-01-01

### Added

- Pin shared folders, map and disconnect drives with Windows, open registered WSL distributions and refresh drive meters after device changes.
- Browse phones and cameras through the Windows shell and request a file copy. Cloud files have offline and online-only actions with confirmation.

## 3.24.0 - 2027-01-01

### Added

- Files opens Windows associations on Enter or double-click. Use Open with, Windows properties, registered shell actions, Run as administrator for programs and PowerShell here. Space previews files.
- Ctrl+N opens another Files window. Expand the folder tree, use mouse back and forward, or press Alt+P for preview. Visible local folders refresh after changes.

## 3.23.0 - 2027-01-01

### Added

- Copy and cut files between Explorer and Daybreak Files. Windows handles merge, replacement, skip and retry prompts. Choose Keep both to rename incoming conflicts.
- Pause or stop between selected items. Use More → Recover transfer to review unfinished jobs, or forget a record without deleting files.

### Fixed

- Open windows checks the actual foreground result after a switch request. In Daybreak-only mode a failed switch offers to restore the Windows taskbar without quitting Daybreak.

## 3.22.5 - 2027-01-01

### Fixed

- Laptop Control saves CPU and GPU curves directly from the sliders. Saving makes the profile the default for its mode and reopens the last saved editor without applying hardware settings.

## 3.22.4 - 2027-01-01

### Fixed

- Disk Usage now has its own taskbar entry. Minimising either window, hiding or closing Files, or using Show in Files leaves the inventory running. Reopening the same location restores its map, zoom, filter and tags without another scan.
- Starting a different inventory while a scan is active asks before replacing it. Closing Disk Usage or exiting Daybreak still ends the inventory.

## 3.22.3 - 2027-01-01

### Fixed

- After confirmation, Shift+Delete starts removing files as it encounters them. It no longer scans the entire tree before starting. Progress shows how many items have already been removed. Cancellation or failure stops further work and cannot undo completed deletions.

## 3.22.2 - 2027-01-01

### Added

- Use **Shift+Delete** or **Delete permanently** for selected files and folders on local drives and writable SMB shares. Confirm the paths carefully. Hidden, system and read-only contents are included. **No Recycle Bin or Undo.** Ordinary Delete continues to use the Recycle Bin.

### Fixed

- The permanent deletion result clears on navigation so the next folder error remains visible.

## 3.22.1 - 2027-01-01

### Added

- The initial permanent deletion build was held back after a shell navigation test failed. The feature shipped in 3.22.2.

## 3.22.0 - 2027-01-01

### Added

- Edit Silent, Balanced and Turbo directly in Laptop Control. Drag CPU or GPU points vertically or use arrow keys. The editor keeps ASUS temperature points, minimum speeds and non-decreasing curves.
- Adjust sustained and boost limits from 15 to 30 W. Save each mode locally without writing to hardware, or apply once without saving. Saved choices survive restarts. Charging, lighting and XG Mobile settings stay separate.

## 3.21.2 - 2027-01-01

### Fixed

- Selecting a performance mode now previews the matching saved profile, CPU limits and laptop fan curves in one review. The graph uses that mode’s firmware temperature points and minimum duties. Choose ASUS defaults to send just the mode.
- Saved limits above 30 W require an explicit one-time cap. The original draft is unchanged. Hardware requests stop at the first failure and report any earlier acknowledgements. Charge limit, lighting, XG fan and graphics routing stay separate. Hardware writes were tested with simulated devices.

## 3.21.1 - 2027-01-01

### Fixed

- Laptop Control highlights the selected performance mode and charge limit separately after firmware acknowledgement. A reported charge limit takes priority. When readback is unavailable, **Last set** shows the last accepted choice in this Daybreak session. Nothing is reapplied on restart.

## 3.21.0 - 2027-01-01

### Added

- Laptop Control can import standard G-Helper settings as local Daybreak drafts and save named power profiles. Original settings remain untouched. Out-of-range power values and dock fan tables are retained for reference.
- **Ctrl+Alt+L** opens Laptop Control where available. Use **Alt+1–9** to select drafts and **Alt+H** to switch between live and saved thermal views.
- Optional 24-hour temperature history stores one-minute CPU and GPU peaks locally while the page is visible. Disabling history removes the file.
- Experimental Flow X13 keyboard brightness and original XG Mobile lighting require compatible devices, confirmation and no competing controller. Device detection was tested without sending physical lighting commands.

## 3.20.0 - 2027-01-01

### Added

- Laptop Control plots CPU and GPU temperature history for up to 30 minutes while visible. History stays in this window and can be cleared.
- Flow X13 GV301QH users can draft laptop fan curves and separate sustained and boost CPU limits. Applying a draft requires explicit confirmation. The controller checks hardware support again before writing. Limits may be applied only partially and firmware changes may persist.
- Experimental XG Mobile activation and deactivation for the original Flow X13 dock require AC power, the internal display alone, matching hardware state and confirmation. Daybreak never closes GPU apps. Keep the dock locked until the physical indicator turns white. No automatic ejection or unplugging.
- Changes remain disabled when G-Helper or Armoury Crate is detected. Tests simulate firmware changes. Physical switching, fan and power writes are unverified.

## 3.19.0 - 2027-01-01

### Added

- **Laptop Control** reads CPU and GPU temperatures and fan channels from supported ASUS firmware. **ROG XG Mobile** reports connection and activation separately, with USB and graphics adapter details where identified. GPU switching and ejection remain external.
- On the Flow X13 GV301QH, supported performance presets and battery limits require confirmation. Daybreak blocks changes while G-Helper or Armoury Crate is detected. Hardware settings may persist after closing Daybreak. The release tests exercise command selection without changing a physical laptop.

## 3.18.0 - 2027-01-01

### Added

- **Control Centre → Laptop Control** shows battery charge, estimated health, voltage, battery flow, power plan and available temperature or fan readings. Both desktop modes use the same read-only page.
- ASUS laptops get a separate driver and interface check and a warning when G-Helper and Armoury Crate are both detected. Daybreak leaves firmware, drivers and services unchanged.

## 3.17.2 - 2026-12-31

### Added

- **Show Codex quota on the taskbar** adds a remaining-usage ring in Command Centre and the independent desktop. Hover or click to see percentages, reset times and the timestamp of the last local Codex report. The optional display uses recent local session logs and makes no network requests.

## 3.17.1 - 2026-12-31

### Fixed

- Daybreak Files now launches a selected Windows application (`.exe`) with double-click, **Enter** or right-click **Open**. Windows handles its normal security prompts. **Space** shows application details. Search results and preview desktops stay non-executing.

## 3.17.0 - 2026-12-31

### Added

- In **Arrange windows**, select a left and a right window and choose **Side by side**. Each placement has its own Undo. Files, Disk usage and Search in folder can be arranged alongside other windows.
- Turn on **Edge snapping** and **Sides without Shift** to drag a window to either side of a display. Shift still selects corners, top and bottom. Existing Shift-only preferences are preserved.
- In Files, choose **View → Small thumbnails** or **Large thumbnails** for a picture grid. Visible tiles load in the background, including on an open network share. Switch back to **Details** for columns.
- **View → Show hidden and system items** reveals accessible protected folders. OneDrive locations and online-only entries appear in Files. Thumbnails skip online-only files. Opening one in its default app can download it. View choices do not change Windows permissions, attributes or the hidden-file setting for transfers.

## 3.16.1 - 2026-12-31

### Fixed

- Daybreak Files can transfer a folder tree to a network share even when it contains more than 50,000 items or more than 32 levels. The list display limit no longer stops the transfer. Large plans use temporary local storage for paths and file identities, released when the operation ends.
- Progress shows the number of items checked and bytes copied. The entire upload finishes before any verified local originals are removed. A cancelled or interrupted move can leave files at both locations.

### Added

- For a local-to-share move, tick **Include hidden items** to include hidden project folders such as `.git` and allow verified read-only files to move. This choice applies to one move. The default still skips hidden items. System entries, links and offline placeholders remain excluded. **Network moves permanently remove verified originals and have no Undo.**

## 3.16.0 - 2026-12-31

### Added

- **Reconcile** lets you compare two files or folders before confirming a move. Select a conflict in the preview, or right-click two selected items in Files. You can also select one item in each pane. Comparisons are read-only and run on demand without cloud processing.
- Folder comparisons show shared names and items found on only one side. Choose a pair to inspect its contents. **Exact content match** means every byte of the main file contents matched.
- For supported DOCX files, compare word and character counts, text overlap and examples of changed passages. Word save dates appear separately from file modification times when both documents provide them.
- Compare photos visually or check a video's duration and five sampled frames where Windows can decode them. Similarity is a guide for review. Audio and edits between frames can differ.

### Changed

- **Move and keep both** gives the incoming item the next available number. For example, `dev` becomes `dev-1-reconcile` and `Studio.CV.docx` becomes `Studio.CV-1-reconcile.docx`. Existing folders stay separate. Copy still refuses a name conflict.
- Daybreak rechecks the proposed names when you confirm. If a name is taken in the meantime, review the move again. Local Undo and Redo use the reviewed names.
- Verified moves to network shares also use the new names. **Network moves permanently remove verified local originals and have no Undo.** Opening Reconcile alone changes neither version.

See [Move conflicts and Reconcile](https://github.com/lavann/Harten-Daybreak/blob/v3.16.0/README.md#move-conflicts-and-reconcile) for supported formats and comparison limits.

## 3.15.3 - 2026-12-31

### Fixed

- In Daybreak Files, enter a server such as `\\server` or a plain IPv4 address to see its visible shared folders using your existing Windows access. Open a share to transfer files. Up returns to the server, and full paths still work.
- Copying folders to or from a share now skips hidden, linked and unavailable entries omitted from the listing. Daybreak reports the skipped count. It still stops on incomplete listings, conflicts or transfer errors.
- Move local files or folders to an open network share with Cut and Paste, **Move to other pane** or Shift-drag within Daybreak. This includes FAT and exFAT sources. After confirmation Daybreak uploads the selection, compares each file byte for byte and removes verified local originals. Skipped items and their parent folders stay at the source. **Network moves bypass the Recycle Bin and have no Undo.** Cancelling during verification can leave a partial move.

## 3.15.2 - 2026-12-31

### Added

- In Daybreak Files, open **… → Show folder sizes** or right-click the **Size** heading. This starts off and remembers your choice across restarts in Command Centre and the independent desktop.
- Visible local folders update in the background after scrolling stops. Sorting by Size measures the filtered list, with folders grouped first. Press **F5** to refresh. **≥** marks incomplete totals and **—** means unavailable.
- Daybreak saves the setting locally without folder names or totals. Turn it off to stop size calculations and clear the displayed totals. Network shares, linked folders and online-only placeholders are skipped.

## 3.15.1 - 2026-12-31

### Added

- Right-click a local folder in Daybreak Files and choose **Explore disk usage** to scan only that folder and its contents. This works in both desktops, including split panes, tabs, breadcrumbs, sidebar locations and favourites. Right-click empty space to scan the open folder.
- The map shows the folder’s allocated size alongside the drive’s free space. **Up**, **Alt+Up** and **Top folder** stay within the selected folder. Right-click the drive separately for a whole-drive scan. Existing permissions, link exclusions and temporary tags are unchanged.

## 3.15.0 - 2026-12-31

### Added

- Daybreak Files shows the free percentage, free and total capacity and a meter beside each local drive in Command Centre and the independent shell.
- Right-click a drive and choose **Explore disk usage** to see the map fill in. Free space has a striped tile. Unscanned and unmeasured storage stays separate. Zoom into folders, filter by name or size, tag items for review and reveal them in Files.
- Maps run on demand using local directory metadata and your current Windows permissions. Stop at any time. Closing the window discards the map and tags. No elevation, file deletion, permanent index or background drive scan.

## 3.14.0 - 2026-12-31

### Changed

- Start in Command Centre and the independent shell now draws categories and visible results with Win32. Installed apps in the shell use the same renderer. Search boxes, chat reading and dialogs retain their WPF controls.
- Use the arrow keys and Enter to navigate. Right-click a result or press Shift+F10 for available actions. Start keeps existing shortcuts, app icons, themes, pins and privacy settings. High contrast or a graphics failure uses compatibility drawing.
- Start loads the conversation reader only when needed and releases its native drawing buffers on close. **Daybreak memory** reports the estimated Start buffer size and session peak. No new permissions or profile changes are required.

### Fixed

- Screen readers receive fresh actions when a search changes. Closing the desktop while Start is still drawing safely detaches the native windows.

## 3.13.0 - 2026-12-31

### Changed

- Command Centre and the independent shell now lay out, draw and hit-test the taskbar on a single surface. App icons, pins, badges, the clock and overflow arrows no longer keep individual WPF controls in memory.
- Use the arrow keys to move focus, Enter or Space to invoke, Shift+F10 for actions, or Ctrl+Shift+Left/Right to reorder apps. Virtual buttons expose the commands to Windows UI Automation.
- Direct2D and compatibility drawing share one layout. Existing renderer choices and pin order are preserved. Start, previews and menus still open as separate surfaces.

## 3.12.0 - 2026-12-30

### Added

- Command Centre and the independent shell draw their taskbars using a native Win32 surface, Direct2D and DirectWrite. Existing keyboard controls, previews, pins and taskbar placement still use Daybreak's shared controls.
- Right-click the taskbar and toggle **Use Direct2D taskbars** to switch renderers. Command Centre remembers your choice. The shell keeps it for the session. High contrast and graphics failures use WPF.
- **Daybreak memory** shows renderer status. Auto-hide releases native drawing buffers. App buttons use a smaller visual tree and build their context menus on demand. Direct2D can increase total private RAM on small taskbars.

## 3.11.0 - 2026-12-30

### Added

- **Task Manager → Resources → Daybreak memory** shows private RAM, working set and commit for the desktop and its recovery process. Track changes from a baseline, see a sampled peak and inspect .NET allocations, heap generations and collections. Readings stay in memory.
- **Command Centre** uses a verified Rust recovery helper in Daybreak-only mode. The portable **independent shell** uses a Rust sign-in supervisor. Existing recovery shortcuts, Explorer fallback and sign-in choices stay the same. The managed taskbar guard remains available if the native helper cannot launch.
- Open the report with `--desktop --memory`. To update an existing independent shell installation, replace the complete portable folder while the shell is disabled.

## 3.10.0 - 2026-12-30

### Added

- **Agent Search** in Daybreak Start searches visible messages across local Codex conversations, including archives and subagents outside your Agent Pulse selection. See matches in **All** or open **Chats** for filters and a message reader.
- Find exact phrases, similar spellings, decision language, dates, project folders and named threads. Command Centre can open the conversation in Codex. The independent shell lets you read the passage and copy the link.
- Search is opt-in. Daybreak saves message positions locally and refreshes changed sessions while searching. **Turn off and clear** removes the search index without changing conversations. Private display hides search. Shell previews and timed trials use memory only.
- Launch with `--desktop --agent-search` to open the Chats tab. This does not enable indexing by itself.

## 3.9.0 - 2026-12-30

### Added

- Right-click a local Codex conversation in **Agent Pulse**, **Choose agents**, the desktop widget or the Codex sidebar to export it as HTML or Markdown. Both desktops support export.
- HTML includes embedded screenshots and a switch to hide progress updates. Markdown keeps text, code and timestamps. Both formats omit tool logs, hidden instructions and reasoning.
- Choose a new file in a local folder. Export takes a snapshot, can be cancelled and never overwrites an existing file. Private display disables export. No new hooks, services or permissions are needed.
- Launch with `--desktop --pulse` to open Agent Pulse when you already have agents selected.

## 3.8.1 - 2026-12-30

### Fixed

- **Daybreak CPU** keeps measured rendering, maintenance and shortcut work under its original label when a thread exits. **Measure from now** still clears the interval.
- Desktop meters can detect a foreground window covering them even when many hidden windows sit between the two.

## 3.8.0 - 2026-12-30

### Added

- **Daybreak CPU** now separates identified WPF rendering, .NET maintenance and desktop shortcut threads. Work Windows cannot identify stays in **Other threads**. The counters use only Daybreak’s own process and require no new permissions.
- **Live**, **Idle** and **Covered** labels show the current refresh interval in Performance and Daybreak Task Manager.

### Changed

- Command Centre and the independent shell sample meters and diagnostics less often after a minute of inactivity or when a foreground window covers them. Input, agent decisions, alerts and recovery checks keep their existing timing.
- The CPU panel reuses its rows and bars. Memory growth history accounts for intentionally slower samples while covered.

## 3.7.0 - 2026-12-29

### Added

- **Resource Intelligence II** in Command Centre and the independent shell shows which apps and service hosts use the most private RAM and commit. Separate warnings show when physical RAM is low or Windows is approaching its commit limit.
- **Daybreak CPU** in Resources and Performance shows processor time, cycle share and worker calls by activity. Choose **Measure from now** to isolate a workload. Counters stay in memory and require no new permissions.

### Changed

- Resources opens on **Memory**. Select a group to see changes and peaks over up to five minutes. **Growth** now watches private RAM as well as commit and starts a fresh history when processes change.
- **For Codex** still offers optional apps to review. Reading diagnostics leaves processes, services and priorities unchanged.

## 3.6.0 - 2026-12-29

This release includes the window and sidebar improvements from the local 3.5 preview.

### Added

- **Performance → Search index** shows the space used by packed filename records in Command Centre, Daybreak Files and the independent shell.
- Performance now reports window event counts, scans, changed lists, scheduled checks and the latest update time. These counters stay in memory.
- Contributors can measure desktop event delivery and window list latency using the optional Windows benchmark.

### Changed

- Filename search shares folder data, stores only the word boundaries it uses and prepares large indexes in parallel. Ordinary edits and renames reuse unchanged blocks. The Unicode fallback can release its additional index under memory pressure.
- Existing search folders, exclusions, content opt-ins and privacy settings carry over. No new drive access, service or administrator rights are required.
- Command Centre and the independent shell update running apps from Windows events. Short bursts share a scan and unchanged results reuse existing buttons and icons. A periodic check catches missed events. Polling remains available automatically if notifications cannot be registered.
- The independent desktop updates its clock only when the displayed minute changes. Command Centre skips meter updates for the hidden full toolbar when the compact sidebar is in use.
- The compact Codex sidebar can sit on either edge when the Daybreak taskbar is visible. Right-click the sidebar to move it without changing auto-hide. The independent shell also remembers the edge in sessions saved with appearance.

## 3.4.7 - 2026-12-29

### Fixed

- Hovering over an auto-hidden Daybreak taskbar works again when a maximised app’s invisible window border overlaps the reveal strip. Daybreak restores the strip above ordinary windows without moving them or taking focus.

## 3.4.6 - 2026-12-29

### Fixed

- Switching the Daybreak taskbar to auto-hide now gives maximised windows the released space. Switching back to fixed makes room for the full bar.
- Daybreak updates Windows when it takes over the tray. Hovering over the reveal strip now moves only the visible controls, leaving maximised windows in place.
- This release includes the work-area fixes from the unpublished 3.4.3–3.4.5 builds. No settings changes are required.

## 3.4.5 - 2026-12-29

### Fixed

- Maximised windows reclaim space when the Daybreak taskbar switches to auto-hide and make room when it returns to fixed. Hovering over the strip leaves windows in place.
- Daybreak recalculates the work area when it takes over the tray so the Windows taskbar’s former height does not leave a second gap. This release includes the fixes from the unpublished 3.4.3 and 3.4.4 builds.

## 3.4.4 - 2026-12-29

### Fixed

- In Daybreak-only mode, switching the taskbar to auto-hide gives maximised windows the released space. Switching to fixed restores the full reservation. Hovering reveals the bar without resizing apps.
- The Windows check now opens a maximised test window with a supported activation setting. The 3.4.3 build stopped at this check before publication.

## 3.4.3 - 2026-12-29

### Fixed

- Maximised windows now gain the space released when you switch the Daybreak taskbar to auto-hide in Daybreak-only mode. Switching back to fixed reserves the full height again. Hovering over the reveal strip leaves the work area unchanged.

## 3.4.2 - 2026-12-29

### Added

- Right-click empty space on a Daybreak taskbar and choose **Auto-hide Daybreak taskbar**. Move to its screen edge to reveal it. Choose the same item again to keep it visible. All Daybreak taskbars follow the setting, independently of the sidebar and Windows taskbar.
- Command Centre remembers the choice in desktop personalisation. The independent shell keeps it with its own session.

## 3.4.1 - 2026-12-29

### Fixed

- Closing an active taskbar preview could close Daybreak unexpectedly if the preview lost focus during dismissal. Repeated close requests now release its thumbnails once.

## 3.4.0 - 2026-12-29

### Added

- **Task Manager → Resources** brings Resource Intelligence to Command Centre and the independent shell. Review optional apps while working in Codex, see available RAM and system commit, inspect read-only service hosts and spot rising memory use.
- **Coding focus** lets you choose eligible background processes and confirm a temporary change to Below normal CPU priority. Use **Undo focus** or close Task Manager normally to request restoration. This leaves services, startup settings and saved profiles alone. The preview and timed shell trial stay read-only.

- Estimates use private RAM. Actual savings depend on what exits. Lowering priority does not free memory. After a crash or a denied restore, a process can retain its lower priority until it exits.
- Sampling runs only while the Resources tab is visible. No administrator access, account or AI service is required.

## 3.3.1 - 2026-12-29

### Changed

- Daybreak Start, the independent shell’s installed app list and its taskbar pins now show Windows app icons. Icons load as you browse. A small cache keeps repeat searches fast and a symbol remains available when an icon is missing.
- Agent Pulse reuses cleared buffers when reading long Codex sessions, reducing temporary memory allocations during live updates.

## 3.3.0 - 2026-12-27

### Added

- **Live updates** for selected Codex and Claude Code sessions in Command Centre and the independent shell. Daybreak batches local file changes and keeps scheduled checks for missed events.
- **Start → Agent connections** adds optional user-level PermissionRequest hooks. Supported live requests appear in My Attention with the provider, session, directory and full tool input available for review. Allow once requires confirmation. Deny or leave the decision to the provider. No automatic or permanent approvals.
- The independent sign-in shell can also answer verified asynchronous Codex questions. The preview and timed trial retain copy-only drafts.

### Changed

- Hooks are off by default. Choose each provider separately. Review the Codex hook in `/hooks` and restart Claude Code after changing its settings. Private display, unselected sessions, unsupported requests, disconnects and timeouts return control to the provider. Disconnect before moving the executable.

[Setup, privacy and limitations](https://github.com/lavann/Harten-Daybreak/blob/v3.3.0/docs/agent-connections.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v3.3.0)

## 3.2.0 - 2026-12-27

### Added

- **Native filename search** in Command Centre, Daybreak Files and the independent shell. The Windows x64 release embeds a Rust matcher and keeps the standard engine for compatibility. No extra installer, service or administrator access is needed.
- Search and Performance now show the active engine and name matching time. See the [100,000-file comparison with WinRust](https://github.com/lavann/Harten-Daybreak/blob/v3.2.0/docs/search-comparison.md) for results, limits and reproducible tests.

### Changed

- Warm searches start after about 40 ms. The independent shell shows filename results before document reads finish, refreshes names on local changes and drops outdated excerpts. Press **F5** to refresh contents.
- Existing folder selections and opt-in content settings are preserved. The native code cache in `%TEMP%\Harten.Daybreak.Native` contains the verified library. File names, queries and document text stay out of this cache. Set `DAYBREAK_STANDARD_SEARCH=1` before starting Daybreak to use the standard matcher.

### Fixed

- Shell search can now display matched excerpts and keeps results visible at smaller window sizes.

[Search guide](https://github.com/lavann/Harten-Daybreak/blob/v3.2.0/docs/file-search.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v3.2.0)

## 3.1.1 - 2026-12-27

### Added

- Drag an app left or right on the Daybreak taskbar. Drop it at the highlighted line, or press **Esc** to cancel. You can also right-click an app to move it or use **Ctrl+Shift+Left/Right** while its button has focus.
- Mix pinned and running apps in any order. Command Centre saves the relative order of pins across restarts, including separate workspace layouts. Moving an unpinned app never pins it.
- In the independent shell, arrange built-in tools and native app buttons together. Saved shell looks retain the order of built-in pins. Installed app pins remain session-only.

[Taskbar guide](https://github.com/lavann/Harten-Daybreak/blob/v3.1.1/README.md#organise-taskbar-apps) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v3.1.1)

## 3.1.0 - 2026-12-27

### Added

- **Daily briefing** brings outstanding decisions, errors, reports and recent progress together. Click the desktop summary, **Brief** on the agent sidebar or **Daily briefing** in Start. The full view opens on demand.
- **Overnight** shows activity from the latest local 6 pm. **Mark caught up** advances the progress checkpoint. It leaves questions, errors and reports in My Attention. **Reset** restores the 24-hour default.
- **Resume** returns to a recent source. Command Centre opens verified Codex conversations or locates other sources in Activity. The independent shell keeps navigation inside Daybreak.
- Classic and Command Centre keep up to 512 observations for seven days in local `briefing.json`. Only source IDs, states and times are saved. Private display pauses collection. The independent shell keeps briefing history in memory for its session.

### Fixed

- The sidebar menu shows the Start and Switch windows shortcuts on the correct commands. Turning off window switching leaves Agent Activity available.

[Briefing guide](https://github.com/lavann/Harten-Daybreak/blob/v3.1.0/README.md#daily-briefing) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v3.1.0)

## 3.0.1 - 2026-12-27

### Fixed

- Click the active app on the Daybreak taskbar to minimise its window. Click again to restore it. An inactive app comes forward, and a numbered group still lets you choose a window.
- The Files button and independent shell tools follow the same behaviour. Selecting a window through a preview, jump list or Alt+Tab still brings it forward.

## 3.0.0 - 2026-12-27

### Added

- **Independent desktop** in the portable ZIP. A separate Windows 11 VM test account can opt into Daybreak as its shell using the per-user Custom User Interface policy. Classic, Command Centre and existing sign-in recovery stay unchanged on upgrade.
- Open **Installed apps** from Start, switch and arrange native windows, right-click eligible apps to pin them for the session and use the independent tray. Open supported files and confirm desktop shortcuts. The preview and three-minute trial retain their restrictions.
- **Return to Explorer** suspends replacement for future sign-ins. A separate launcher handles emergency **Ctrl+Shift+F11**, a failed start, a crash or an unresponsive desktop. Disable the policy before moving or deleting the portable folder.
- The release workflow checks the packaged desktop and recovery on Windows 11 Arm64 using x64 emulation. The guest stays signed in. Real sign-in, reboot and long-term use still need validation. Keep a VM checkpoint.

[Setup, limits and recovery](https://github.com/lavann/Harten-Daybreak/blob/v3.0.0/docs/replacement.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v3.0.0)

## 2.12.0 - 2026-12-27

### Added

- **Daybreak Shell** gains a searchable Start menu, recent tools, taskbar pins, live previews, window switching and an optional agent sidebar. In a supervised trial you can opt into Win, Win+E, Ctrl+Shift+Esc and Alt+Tab.
- Use **Agent Pulse**, **My Attention**, **Project Centre** and work profiles in the shell. Drafts can be copied for review. Direct replies and host process controls remain in Command Centre.
- **File search** supports local folder selection and optional content search. The desktop gains draggable widgets, Calendar, Notes, Reminders, weather and an on-screen keyboard for Daybreak fields.
- Save separate shell projects and a notebook explicitly. Shell session appearance can include widget positions, sidebar and pins. Existing Command Centre sign-in choices are unchanged.
- VM checks cover independent shell tools, accessibility and recovery. Test reports identify the last worker stage. The manual workflow also tests the full three-minute timeout. The independent desktop remains a supervised trial with a restricted Windows app catalogue.

### Fixed

- Switching to a selected window no longer closes the switcher twice during focus changes. The shell also keeps its previous widget layout while the display is temporarily too narrow to measure.

[Shell guide and limits](https://github.com/lavann/Harten-Daybreak/blob/v2.12.0/docs/shell-readiness.md) · [Project Centre](https://github.com/lavann/Harten-Daybreak/blob/v2.12.0/docs/shell-projects.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.12.0)

## 2.11.0 - 2026-12-27

### Added

- **Sessions** saves named collections of app windows, display layouts and local Daybreak Files tabs. Review individual apps and tabs before restoring. Existing matching windows are reused and unrelated windows stay open.
- **Sessions → Sign-in** offers manual recovery, a checklist at Windows sign-in or automatic restore. Sign-in is off by default. Enabling it registers this executable for the current user and saves local checkpoints. **Manual only** removes its startup entry.
- **Daybreak Files** remembers split panes, the active tab and pane, sorting and thumbnail mode. Network locations, document contents and pending operations are excluded.
- Link a named session to a workspace for its Files tabs, with optional separate taskbar pins and gallery widgets. Daybreak keeps recent layouts from other virtual desktops and can flag an observed app exit with an error code.
- In the **independent shell** and preview, save tools, Files tabs and optional appearance separately. Only the supervised VM can reopen its approved native apps. The independent shell never starts at sign-in.

[Sessions guide](https://github.com/lavann/Harten-Daybreak/blob/v2.11.0/README.md#sessions) · [Files](https://github.com/lavann/Harten-Daybreak/blob/v2.11.0/README.md#daybreak-files) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.11.0)

## 2.10.0 - 2026-12-27

### Added

- **Agent Activity** brings Codex, Claude Code, VS Code and local feeds into one searchable timeline in Command Centre and Daybreak Shell. Use **Activity** on the right sidebar or **Ctrl+0** in the shell. Choose **Now** for live status or **Saved** for bookmarks. **Ctrl+K** finds local commands.
- **Claude Code** can follow the latest session or individual local sessions. The optional **Daybreak Activity** extension for VS Code reports task outcomes and debug activity. Install **Harten.Daybreak.Code.vsix** from the release ZIP, then select the source. The extension does not read editor text, prompts or terminal output.
- **Rules** can notify you, bookmark matching updates or suggest a tool to open. Suggested tools require a click. Rules start disabled until you create one. Private display clears the timeline and suspends automation.
- Command Centre stores the selection and rules locally. The independent shell starts with no selected sources, keeps choices in memory and never launches a conversation. Monitoring and automation make no model calls.

[Activity guide](https://github.com/lavann/Harten-Daybreak/blob/v2.10.0/README.md#agent-activity) · [Claude Code](https://github.com/lavann/Harten-Daybreak/blob/v2.10.0/docs/claude-code.md) · [VS Code](https://github.com/lavann/Harten-Daybreak/blob/v2.10.0/docs/vs-code.md) · [Local automation](https://github.com/lavann/Harten-Daybreak/blob/v2.10.0/docs/automation.md)

## 2.9.0 - 2026-12-27

### Added

- **Performance** shows Daybreak and whole-PC CPU and memory, guard overhead, open handles and local search activity. Open it from Start or the tray in Command Centre and Daybreak Shell. The shell also has a read-only Task Manager.
- **Control Centre** adds app volume and mute, Wi-Fi and Bluetooth switches on supported devices, and display identification. Radio changes require confirmation. Hardware changes affect Windows and may outlast the shell trial.
- Enable **Ctrl+Shift+Esc** for Daybreak Task Manager under **Daybreak only**. This starts off. Windows Task Manager remains accessible from Start. Turn the option off or return to Companion to release the shortcut.
- **Ctrl+Shift+F** searches subfolders by name in Daybreak Files. Local indexes can refresh individual file changes. Offline checks now monitor search and dashboard performance.

### Fixed

- Clicking the desktop keeps the weekday and widgets above the wallpaper. Right-click a blank area to **Hide desktop icons** or **Show desktop icons** without moving any files.
- Tray icons keep focus through updates. Daybreak recognises more older icons and can request fresh registrations after resume.

[Performance guide](https://github.com/lavann/Harten-Daybreak/blob/v2.9.0/README.md#performance) · [Device controls](https://github.com/lavann/Harten-Daybreak/blob/v2.9.0/docs/devices.md) · [Tray compatibility](https://github.com/lavann/Harten-Daybreak/blob/v2.9.0/docs/tray-compatibility.md)

## 2.8.0 - 2026-12-27

### Added

- **Personalise** brings desktop icons, wallpapers, taskbar styles, widgets and custom shortcuts to Command Centre and Daybreak Shell. Command Centre starts with the existing desktop. Choose **Use the Daybreak desktop** to put a reversible layer above Explorer.
- Arrange items from your own Desktop and the shared Windows Public Desktop, including when Windows hides the Public Desktop folder. Right-click to refresh, create a folder, open Daybreak Files or reset icon positions. Creating a folder writes to your Desktop. Dragging icons only changes their layout.
- Choose a wallpaper per display and workspace, move the taskbar to the top or bottom, choose one of three sizes and optionally hide it until you reach the edge.
- Open the **Widget gallery** for a focus timer, UTC clock, week view and locally imported JSON cards. Assign custom Ctrl+Alt shortcuts to Daybreak actions.
- Command Centre saves preferences locally. The shell preview and temporary VM desktop keep personalisation in memory and open desktop items through Daybreak Files.

[Desktop guide](https://github.com/lavann/Harten-Daybreak/blob/v2.8.0/README.md#desktop-and-personalisation) · [Create a widget](https://github.com/lavann/Harten-Daybreak/blob/v2.8.0/docs/widgets.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.8.0)

## 2.7.1 - 2026-12-26

### Fixed

- **Daybreak Files** now opens local exFAT and FAT drives that previously reported an unavailable folder. Existing permissions and hidden-file rules still apply.
- If a folder fails to open, Files identifies the folder still on screen. If refreshing the current folder fails, Files clears stale rows and disables file actions until you retry with **F5** or choose another location.
- Use **Copy** to transfer between drives when either is FAT or exFAT. Daybreak disables Recycle Bin actions on these drives, so new copies, folders and archive outputs there have no undo.

[Daybreak Files guide](https://github.com/lavann/Harten-Daybreak/blob/v2.7.1/README.md#daybreak-files) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.7.1)

## 2.7.0 - 2026-12-26

### Added

- **Daybreak Files** can copy and move selections and folder trees, preview numbered renames, and accept drag and drop. Review the destination and confirm before writing. Existing items are never overwritten.
- Delete to the Windows Recycle Bin on supported local drives, browse deleted items and restore a selection. Use **Ctrl+Z** and **Ctrl+Y** for undo and redo in the current Files window. Copies to a network share have no undo.
- Create ZIP files, inspect and extract archives, browse mapped drives and trusted network shares, see local image thumbnails and open **Properties** with **Alt+Enter**.
- In **Daybreak only**, enable **Open Daybreak Files with Win+E**. The setting starts off on upgrades. Turn it off or return to Companion to restore the Windows shortcut.

[Daybreak Files guide](https://github.com/lavann/Harten-Daybreak/blob/v2.7.0/README.md#daybreak-files) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.7.0)

## 2.6.2 - 2026-12-26

### Fixed

- A reply saved as ordinary chat can leave a question in My Attention. Choose **Already answered** on the matching question to clear it locally without sending another reply. **Restore question** reverses that action, even after restarting.
- The correction applies to one question in one conversation. Approvals, pending deliveries, reports and other questions stay separate. Project Centre uses the same corrected attention count.

[Tracking replies](https://github.com/lavann/Harten-Daybreak/blob/v2.6.2/README.md#how-daybreak-tracks-replies) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.6.2)

## 2.6.1 - 2026-12-26

### Fixed

- **My Attention** displays and searches filtered questions up to 4,096 characters. The desktop tile keeps its short preview. The full inbox no longer cuts off longer questions after 240 characters.
- Secret or oversized questions direct you to Codex. Existing pending questions and answer tracking carry over.

[My Attention guide](https://github.com/lavann/Harten-Daybreak/blob/v2.6.1/README.md#my-attention) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.6.1)

## 2.6.0 - 2026-12-26

### Added

- In **Daybreak only**, opt into tapping either Windows key for Daybreak Start and using Daybreak for **Alt+Tab**. Hold Alt to cycle, use Shift to reverse and Esc to cancel. Returning to Companion gives the shortcuts back to Windows.
- Hover over a running app on a Daybreak taskbar to preview its windows and select one. Live thumbnails use the Windows compositor. Minimized or unavailable windows have an icon fallback.
- Right-click an app for jump lists with open windows, supported launch actions and up to six recent or frequent local items when Windows provides them. **Pin** and **Unpin** stay available with jump lists off.
- Private display and numbered windows suppress live previews and recent destinations. Keyboard replacements start off on upgrades.

[Shortcut and preview guide](https://github.com/lavann/Harten-Daybreak/blob/v2.6.0/README.md#daybreak-shortcuts-and-previews) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.6.0)

## 2.5.0 - 2026-12-26

### Added

- Choose **Windows**, **Companion** or **Daybreak only** under Command Centre. Daybreak only hides Explorer’s taskbar on displays covered by Daybreak. It keeps the desktop and Explorer running. Existing layouts stay as they are until you opt in.
- **Right-click an app → Pin to taskbar** keeps it available after closing its windows. Click to switch or reopen it. Choose **Unpin from taskbar** to remove the shortcut.
- The Daybreak tray hosts compatible app icons directly, including clicks and context menus. Some apps need to restart or use the Windows tray.
- A separate recovery process restores Windows if Daybreak exits or stops responding. Use **Ctrl+Alt+Shift+F11** or **Restore Windows taskbar** to return to Companion. Daybreak preserves a pre-existing Windows auto-hide preference.

[Taskbar guide](https://github.com/lavann/Harten-Daybreak/blob/v2.5.0/README.md#taskbar-and-notifications) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.5.0)

## 2.4.5 - 2026-12-26

### Fixed

- My Attention now uses one live notification. A newer report replaces its predecessor, resolved items drop out and distinct unanswered questions count separately. Earlier reports no longer inflate the unread badge.
- Opening the full My Attention inbox marks its alert read. Reports still need **Mark reviewed** and questions still need an answer. Other notifications keep their read state.

[Notification centre](https://github.com/lavann/Harten-Daybreak/blob/v2.4.5/README.md#notification-centre) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.5)

## 2.4.4 - 2026-12-26

### Added

- In **Agent Pulse → Choose agents → Reviews**, click a Guardian session to inspect its proposed actions, decisions and recorded reasons. Filter by **Allowed**, **Blocked** or **No decision**. Search by the parent conversation title when available.
- Inspection reads the selected local session on demand and leaves your Pulse selection unchanged. **Private display** disables inspection. A missing explanation stays marked as missing.

[Guardian review guide](https://github.com/lavann/Harten-Daybreak/blob/v2.4.4/README.md#inspect-guardian-reviews) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.4)

## 2.4.3 - 2026-12-26

### Fixed

- Agent Pulse opens **Choose agents** with conversations and local feeds first. **Recent first** uses the latest recorded activity when available. You can also sort by oldest activity or name.
- Codex subagents and automatic Guardian reviews have separate tabs. **Selected** shows your choices across tabs. Sorting, filtering and clearing the visible results preserve selections outside the filter. Your existing selection carries over.

[Agent Pulse guide](https://github.com/lavann/Harten-Daybreak/blob/v2.4.3/README.md#agent-pulse-for-codex) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.3)

## 2.4.2 - 2026-12-26

### Fixed

- Daybreak Start opens above the Start button on the taskbar you clicked. The menu follows the bar when Windows auto-hide moves it. With the Codex sidebar active, the Start shortcut opens above the primary taskbar.

[Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.2)

## 2.4.1 - 2026-12-26

### Fixed

- The fixed sidebar now fills the corner beside the Daybreak taskbar, including when Windows reveals its auto-hidden taskbar. The available space for apps and the Windows reveal edge stay unchanged.

[Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.1)

## 2.4.0 - 2026-12-26

### Added

- Open **Arrange windows** from the Command Centre taskbar, Start or sidebar menu, or from the independent shell. Select a window and display, then snap to one of 15 zones, centre, minimise, maximise, restore or move between monitors. **Undo** restores the last placement for that window.
- Enable **Shift-drag to snap** to preview halves, corners or the full usable display when dragging a title bar. It starts off. Normal Windows shortcuts stay available.
- Command Centre can add a taskbar to each additional display in Settings. The independent VM desktop adds a background and controls to each connected screen. Primary recovery controls stay available.
- When the bottom taskbar is visible, the right sidebar focuses on Codex. Open Agent Pulse, My Attention or a selected thread directly. The On-Screen Keyboard moves to the taskbar. Hiding the taskbar brings back the full sidebar.

### Fixed

- The Daybreak bottom taskbar moves above the primary Windows auto-hide taskbar while it is visible, then returns without resizing your work area.
- Drop the calendar or weather tile within five logical pixels of the other’s top edge to align them. The aligned row survives layout changes. Drag farther away to place the tile independently.

[Window management guide](https://github.com/lavann/Harten-Daybreak/blob/v2.4.0/README.md#arrange-windows) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.4.0)

## 2.3.0 - 2026-12-26

### Added

- Enable the **Daybreak bottom taskbar** from the Command Centre sidebar menu or Settings. Start, Files, running apps, the system tray and the notification bell stay within reach. Windows taskbar settings are unchanged.
- The independent desktop now keeps its own taskbar above maximised apps. Both modes include a Daybreak tray with network and power status, audio and supported brightness controls.
- Open **Notifications** for a session history with unread counts, quiet mode, mark read and dismiss actions. Command Centre reports new My Attention items without including conversations. Shell notifications include application activity.
- Windows still hosts third-party icons. Command Centre can show accessible Windows tray icons on request or focus the Windows tray. Daybreak does not import other apps’ Windows notification messages.

[Taskbar and tray guide](https://github.com/lavann/Harten-Daybreak/blob/v2.3.0/README.md#taskbar-and-notifications) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.3.0)

## 2.2.0 - 2026-12-26

### Added

- **Daybreak Files** opens from the Command Centre folder button, Start, the tray and the independent shell. Windows File Explorer remains available from the sidebar menu. No Windows defaults change.
- Browse local folders in tabs or side by side. Save favourites, sort the list, filter names as you type and preview supported text and documents. Start search and Project Centre can reveal a file in Daybreak Files.
- Create and rename folders, rename files, copy a single file or move one item within a drive. Review the destination before confirming. Existing items are never overwritten.
- The disposable VM check now exercises Files through the shell’s Start menu and dock and verifies a copy between panes. The shell uses temporary favourites. Filesystem changes can persist beyond a trial.

[Daybreak Files guide](https://github.com/lavann/Harten-Daybreak/blob/v2.2.0/README.md#daybreak-files) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.2.0)

## 2.1.0 - 2026-12-26

### Added

- The three-minute **VM shell trial** can open real Windows apps from Start and the dock. Try Character Map, About Windows and, on Windows Server, classic Notepad where installed. Switch between apps, minimise, restore or right-click a dock button to close.
- Returning to Explorer or timing out ends the trial apps. Unsaved work is lost. Use a disposable VM with test data. The regular desktop and windowed preview are unchanged.
- Windows release checks now exercise Notepad and Character Map on the trial desktop and verify that no trial processes remain after recovery.

[Shell trial guide](https://github.com/lavann/Harten-Daybreak/blob/v2.1.0/README.md#daybreak-shell) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.1.0)

## 2.0.2 - 2026-12-22

### Fixed

- In **Open windows**, click **↑** or **↓** to select a window, **Switch** to bring it forward or **Close** to dismiss the list. The keyboard shortcuts still work.
- If the selected window closes, **Switch** stays disabled until you choose another window.

[Application switching guide](https://github.com/lavann/Harten-Daybreak/blob/v2.0.2/README.md#application-switching) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.0.2)

## 2.0.1 - 2026-12-22

### Fixed

- The Command Centre sidebar adapts to display scaling and the number of open apps. Buttons stay at least 40 logical pixels tall. Extra shortcuts move to **… More** and long app lists scroll independently.
- Use the new **On-Screen Keyboard** button below the meters to open or restore the Windows accessibility keyboard. It stays available even when running apps are hidden. You can also search for **OSK** in Daybreak Start.

[Command Centre guide](https://github.com/lavann/Harten-Daybreak/blob/v2.0.1/README.md#command-centre) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.0.1)

## 2.0.0 - 2026-12-22

### Added

- Open **Daybreak Shell preview** from Start, the tray or the sidebar menu. The windowed prototype includes a Start menu, dock, live meters, Scratchpad, Calculator and System monitor. Scratchpad text is temporary.
- The optional **VM lab** runs the prototype on a separate Windows desktop for up to three minutes. Explorer stays on the original desktop. Return using the visible button or **Ctrl+Shift+F11**. No sign-in shell, startup entry or Windows policy changes are made.
- Windows release checks require the packaged shell to launch and switch tools and return to the original Explorer desktop after normal exit, unexpected worker exit, a stalled interface and a simulated supervisor disconnect.
- A separate startup timeout check verifies that an unready shell leaves Explorer in front and shuts down.

[Shell preview and VM guide](https://github.com/lavann/Harten-Daybreak/blob/v2.0.0/README.md#daybreak-shell) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v2.0.0)

## 1.9.0 - 2026-12-22

### Added

- Open **Control Centre** from the sliders icon on the sidebar, its right-click menu, Daybreak Start or the tray. Use the default output’s volume and mute controls and adjust brightness where a built-in panel supports it.
- Check network, Bluetooth, display, battery and power status. Open the corresponding Windows settings or the volume mixer for more controls. Unavailable readings stay unavailable.
- Start Control Centre on its own with `--controls`. Opening or refreshing the panel does not change device settings. Changes you make are Windows settings and remain in effect when Daybreak closes.

[Control Centre guide](https://github.com/lavann/Harten-Daybreak/blob/v1.9.0/README.md#control-centre) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.9.0)

## 1.8.0 - 2026-12-22

### Added

- Choose **Daybreak Start → Files → Choose folders** and tick **Contents** beside the folders you want to search inside. Existing folders stay names-only. Untick a subfolder’s Contents box to leave its names searchable.
- Switch between **Names**, **Both** and **Contents**. Filename matches appear first. Content results can show a short excerpt. Search supported local text, source code, Word, Excel, PowerPoint and OpenDocument files using literal words and quoted phrases.
- Content search runs on demand in Files after you pause typing. It starts with recent files, reports partial scans and keeps document text out of the index. **All** continues to search filenames only.

### Changed

- Saving content choices uses version 2 of `search.json`. Turn off all Contents boxes and save to return to the previous format before downgrading.

[Content search guide](https://github.com/lavann/Harten-Daybreak/blob/v1.8.0/README.md#search-inside-files) · [Performance limits](https://github.com/lavann/Harten-Daybreak/blob/v1.8.0/docs/file-search.md#content-search) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.8.0)

## 1.7.0 - 2026-12-22

### Added

- Open **Daybreak Start → Files → Choose folders** to select folders in an Explorer-style checkbox tree. Local Documents is the default. Untick a subfolder to exclude it or use **Clear all → Save** to turn off file search.
- Find files by partial names, initials, spelling mistakes, unordered words, quoted phrases, extensions and folders. The **All** tab includes up to eight file results. The **Files** tab shows up to 100 and explains each match.
- Search stays local and uses filenames and paths. Daybreak saves folder choices only. Private display releases the index. Press **Ctrl+Enter** to show a result in Explorer or **F5** to rebuild.
- Start also recognises misspellings and initials in app names.

[File search guide](https://github.com/lavann/Harten-Daybreak/blob/v1.7.0/README.md#file-search) · [Ranking research and benchmarks](https://github.com/lavann/Harten-Daybreak/blob/v1.7.0/docs/file-search.md) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.7.0)

## 1.6.0 - 2026-12-22

### Added

- Open **Project Centre** from the sidebar briefcase, the work switcher’s **Projects** button or Daybreak Start. Choose a saved workspace or Start project folder to see its details without opening windows. Restore remains a separate action.
- Filter linked agents by status or attention, open a Codex conversation, and compare the linked and active work profiles. Application rows show matched windows and their local host CPU and memory readings. Shared hosts count once.
- Keep separate notes, checklist reminders and folder links for each project. Inspect recent files, the Git branch, outstanding change count and three recent local commits where available.
- Project journals are plain text in Daybreak’s local settings folder. Linking a folder in Project Centre does not add a launch action. Private display hides Project Centre.

[Project Centre guide](https://github.com/lavann/Harten-Daybreak/blob/v1.6.0/README.md#project-centre) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.6.0)

## 1.5.0 - 2026-12-22

### Added

- The Command Centre sidebar shows the current workspace and active work profile below **Start**. Hover for full names or click to switch either one. **Private display** hides both names.
- Restore saved workspaces, review project launches, undo a layout or apply a profile from the same panel. Switching only the profile leaves windows and saved links alone. **Default** resets the profile and **Manage** opens Workspaces in Daybreak Start.
- The workspace indicator follows successful restores in this session, even without linked agents. It starts empty after a restart.

[Work switcher guide](https://github.com/lavann/Harten-Daybreak/blob/v1.5.0/README.md#sidebar-work-switcher) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.5.0)

## 1.4.0 - 2026-12-22

### Added

- Choose **Work profiles** in Daybreak Start → Workspaces. Edit Coding, Gaming or Deep work, or create a profile with your own meter and Agent Pulse intervals, weather preference and optional background priority rules.
- Choose **… → Work profile** beside a workspace to apply it automatically after a successful restore. **Restore layout only** skips the profile. **Undo restore** can bring the previous profile back with your windows.
- **Reset** returns Daybreak to normal updates and releases its temporary priority changes. Profiles never close apps or change Windows startup settings.

### Changed

- Linking or customising profiles uses workspace library format 3. Back up your local workspace file before downgrading. Earlier versions cannot edit a format 3 library.

[Work profiles guide](https://github.com/lavann/Harten-Daybreak/blob/v1.4.0/README.md#work-profiles) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.4.0)

## 1.3.0 - 2026-12-22

### Added

- Open **Startup** in Daybreak Task Manager to review sign-in apps. Enable or disable supported entries for your account after confirmation. The original command or shortcut stays in place. Shared entries are read-only, with a link to Windows Startup Apps.
- Use **Background** to inspect eligible processes without windows. You can lower the CPU priority of one running process, restore it to Normal or end it after confirmation. Ending a helper can interrupt an open app or lose unsaved work. These controls leave startup settings alone.

[Startup and background controls](https://github.com/lavann/Harten-Daybreak/blob/v1.3.0/README.md#startup-and-background-controls) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.3.0)

## 1.2.0 - 2026-12-22

### Added

- **Close app** and **End task** are available for individual desktop apps in Daybreak Task Manager. Both ask for confirmation and recheck the selected process and window. End task can lose unsaved work. Groups, elevated apps, protected processes and apps with multiple windows are excluded.
- The **Codex** tab shows local Codex resource use alongside Agent Pulse counts for selected conversations. Open Agent Pulse from the tab to see what needs attention. Conversations can share a process, so resource figures stay at process level.
- The **GPU** chart and sortable column use local Windows GPU counters where available. Pause, minimise or close the window to stop sampling.

[Task Manager guide](https://github.com/lavann/Harten-Daybreak/blob/v1.2.0/README.md#daybreak-task-manager) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.2.0)

## 1.1.0 - 2026-12-22

### Added

- Open **Daybreak Task Manager** from the CPU and memory meters, Daybreak Start, the sidebar menu or the tray. You can also enable **Ctrl+Alt+T** in Settings.
- See the last minute of CPU and memory use. Search by name or process ID, sort the columns and expand groups to inspect individual processes. Pause the list to keep a reading on screen.
- Run the monitor on its own with `--tasks`. It works locally without administrator rights. Closing or minimising it stops sampling. Windows Task Manager remains available for actions such as ending a process.

### Fixed

- If Windows denies a normal restore of a minimised Windows Task Manager, the switcher can now ask Windows to show it and check that the selected window came forward.

[Task Manager guide](https://github.com/lavann/Harten-Daybreak/blob/v1.1.0/README.md#daybreak-task-manager) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.1.0)

## 1.0.2 - 2026-12-22

### Fixed

- Changing **Auto-hide Windows taskbar** no longer rebuilds Daybreak’s desktop or changes the sidebar mode. A rejected Windows request leaves the setting off and shows a message explaining what happened.
- Settings now flags taskbar positions where Windows may require the bottom edge for auto-hide. If Windows already manages auto-hide, Daybreak shows that status and leaves the Windows preference alone.
- A fixed sidebar can recover after a full-screen app exits even if Windows misses the end notification.

[Windows taskbar guide](https://github.com/lavann/Harten-Daybreak/blob/v1.0.2/README.md#windows-taskbar-and-system-tray) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.0.2)

## 1.0.1 - 2026-12-22

### Added

- Right-click the Command Centre sidebar and choose **Auto-hide Windows taskbar**, or enable it in Daybreak Settings. This is off by default and independent of the sidebar’s own auto-hide setting.
- Use the chevron above the network button to focus the Windows system tray with **Win+B**. Explorer continues to host the tray icons and menus.
- Daybreak restores the taskbar setting it changed when you turn the option off, enter Classic or Preview, or quit normally. If Windows already used auto-hide, it stays on. After an interrupted session, Daybreak offers recovery at the next launch.

[Taskbar and tray guide](https://github.com/lavann/Harten-Daybreak/blob/v1.0.1/README.md#windows-taskbar-and-system-tray) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.0.1)

## 1.0.0 - 2026-12-22

### Added

- Switch to running apps from the Command Centre sidebar. Click an icon to bring its window forward, including a minimised window. A numbered badge opens a picker for that app’s windows.
- Select the overlapping windows button or press **Ctrl+Alt+W** to search all eligible windows on the current virtual desktop. Use **↑** and **↓** to select, **Enter** to switch and **Esc** to close.
- The sidebar marks the active app and lets you scroll through running apps. Fixed and auto-hide modes work on either edge. The Windows taskbar and Alt+Tab remain available.
- In **Settings → Command Centre → Application switching**, turn off the icons or shortcut, or replace titles with window numbers. Private display always hides titles. Daybreak keeps the switch list in memory only.

[Application switching guide](https://github.com/lavann/Harten-Daybreak/blob/v1.0.0/README.md#application-switching) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v1.0.0)

## 0.9.4 - 2026-12-22

### Added

- Save up to 24 websites, local folders and PowerShell starting directories alongside your window layout and selected agents. You can also save a project without any windows.
- Open pages in the default browser or a specific Chrome Stable profile. Daybreak groups pages for the same profile and skips unavailable profiles.
- Review the items before opening a project. Untick anything you want to skip this time, or choose **… → Restore layout only** to move existing windows without launching anything.

### Changed

- **Private display** hides project items and prevents them from opening. Saving a project stores its addresses and paths as plain text locally. Keep credentials and tokens out of saved links.
- Existing layouts keep working. Once a workspace contains project items, the workspace library needs Daybreak 0.9.4 or later. Removing all project items and saving returns it to the earlier format.

[Project workspace guide](https://github.com/lavann/Harten-Daybreak/blob/v0.9.4/README.md#project-workspaces) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v0.9.4)

## 0.9.3 - 2026-12-22

### Added

- In **My Attention**, select **Decisions**, **Errors** or **To review** to narrow the list. The counts, desktop widget and sidebar still show the full inbox.
- Press **Ctrl+F** to search agent names, questions and updates. Combine words or use a short name such as `H12` for Hart 12. **Esc** clears the filters. Search text stays in the window and is never saved.
- If a filter hides a decision, **Show hidden decisions** takes you to the full decisions list. Opening a question from the desktop also reveals it in My Attention.

### Fixed

- Keep the same agent labels when filtering conversations with identical names. Keep keyboard focus on the answer action when a reply changes to **Queued**.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.9.3) · [Source](https://github.com/lavann/Harten-Daybreak/tree/v0.9.3)

## 0.9.2 - 2026-12-22

### Added

- Answer supported asynchronous Codex questions in **My Attention**. Edit a suggestion or write your own reply, then select **Send answer** to queue it in the original chat. Sending can resume work and use the chat’s model.
- Use **Check queue** to look for a pending answer without resending. After you queue an answer, the question stays visible until Daybreak sees a matching reply or cancellation. Daybreak never retries automatically.
- **Private display** disables direct replies. Approvals, permission requests and blocking questions remain in Codex.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.9.2) · [Source](https://github.com/lavann/Harten-Daybreak/commit/a38f016e6e08580673efee722eae7b49a5315442)

## 0.9.1 - 2026-12-22

### Fixed

- Tracked Codex questions now stay in **My Attention** as work continues, when a turn ends and across Daybreak restarts. Answering one question leaves the others open.

### Changed

- The bell counts individual items. One agent can have several unanswered questions alongside an error or a report.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.9.1) · [Source](https://github.com/lavann/Harten-Daybreak/commit/f885de01c8d4d17a058dd81a86a26b4ca4436644)

## 0.9.0 - 2026-12-22

### Added

- **My Attention** brings decisions, errors and recent completed reports together across all selected agents, even when Agent Pulse is focused on one workspace.
- Mark errors and reports as reviewed or undo the latest mark. Opening a conversation leaves its item in the list.

### Changed

- Command Centre shows My Attention on the desktop. Choose **Always**, **Only when needed** or **Sidebar only**. Classic keeps the full Agent Pulse widget.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.9.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/a4320747a7831c1f1e18a078fc4807123185830d)

## 0.8.2 - 2026-12-22

### Added

- Link selected agents to a workspace. A fully verified restore focuses Agent Pulse and can open one chosen Codex conversation. **Focus Agent Pulse only** changes the view without moving windows.
- Follow other tools through a local JSON feed. Feed entries show read-only status in Pulse and Daybreak Start.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.8.2) · [Source](https://github.com/lavann/Harten-Daybreak/commit/7ede95f7a742a6e180d1704b44c46dc800309c22)

## 0.8.1 - 2026-12-22

### Added

- **Reopen missing apps when possible** can request one blank window per missing Chrome Stable profile in the standard profile directory. This also works with layouts saved in 0.8.0. Open windows count even when minimised.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.8.1) · [Source](https://github.com/lavann/Harten-Daybreak/commit/5a3bb76d991ae15b89e06208c70aa692ffe6869c)

## 0.8.0 - 2026-12-22

### Added

- Save, name and restore window layouts from **Workspaces** in Daybreak Start. Daybreak adapts positions to available displays and reports windows it could not restore.
- Optionally reopen missing apps that match the Windows catalogue. **Undo restore** moves the same windows back and leaves reopened apps running.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.8.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/4ff86efd96c549d7eb406c5f75c17a62d99c700d)

## 0.7.0 - 2026-12-22

### Added

- Open **Daybreak Start** with **Ctrl+Alt+Space** to search apps, selected Codex threads, projects, folders and tools. Pin favourites or revisit the last 20 items.
- Link a project folder to a Codex conversation and open both together.
- Choose **Daybreak**, **Harten**, **Light** or **Dark** in Settings without changing the Windows theme.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.7.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/d15aada88a3bbeba4d0f0eb131d550ec3b0872e1)

## 0.6.0 - 2026-12-22

### Added

- **Command Centre** puts a vertical toolbar beside maximised apps. Choose either edge of the primary display and switch between fixed and auto-hide modes.
- Toggle the Agent Pulse panel with **Ctrl+Alt+P** when available. Classic and Command Centre remember separate widget positions.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.6.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/428da1b10a7fe460b92331ce1d65d5335df2259b)

## 0.5.0 - 2026-12-22

### Added

- Drag widgets in Preview or on the desktop. Daybreak remembers their positions across displays and moves them to the primary display if a monitor is missing.
- Use **Reset widget positions** to recover misplaced widgets while keeping sizes and content.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.5.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/ff042936e39fd3f10cce8d02f65a75a8570240dc)

## 0.4.0 - 2026-12-22

### Changed

- Resize the Agent Pulse tile’s width and height independently. Scroll through all selected threads under a fixed heading. Existing tile sizes carry over.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.4.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/09cbf9981bdeefc797f6c0534695affbc9228206)

## 0.3.0 - 2026-12-22

### Added

- Open the exact Codex conversation from an Agent Pulse row. If Windows cannot open the chat, Daybreak offers to copy its link.
- Resize the Pulse tile and expanded list. Daybreak remembers both sizes.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.3.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/71c09f524a6314dedd2751ed45fa03aacd0264da)

## 0.2.0 - 2026-12-22

### Added

- **Agent Pulse** can follow up to 100 selected local Codex threads. Filter the expanded list by name to see status, timestamps and short updates.
- Switch to **Private display** to show counts only.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.2.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/42617190c0998c06d2d0822582be279e6645e2a2)

## 0.1.0 - 2026-12-21

### Added

- Preview and place a weekday heading, calendar, optional weather, system meters, reminders, a note and an app dock on Windows 11. Explorer and the Windows taskbar stay in place.
- Search local app shortcuts and open common Windows tools from the dock.
- Apply the bundled sunrise wallpaper and restore the previous picture when its file is still available.

[Release](https://github.com/lavann/Harten-Daybreak/releases/tag/v0.1.0) · [Source](https://github.com/lavann/Harten-Daybreak/commit/534b78cdcf73f6b47c59eae861a09b933332e511)
