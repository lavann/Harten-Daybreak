# Harten Daybreak

A sunrise wallpaper, desktop widgets and an optional [Agent Pulse](#agent-pulse-for-codex) for following local Codex threads on Windows 11. Built with C# and WPF. Runs as a normal user and keeps Explorer and the Windows taskbar in place.

![Harten Daybreak preview with Agent Pulse, a calendar, weather, four usage meters, reminders, a note and an app dock over a sunrise](docs/preview.png)

*The preview is rendered by the app with fictional activity. Agent Pulse and weather start off. Notes and reminders start empty.*

## Try it

Use Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Run the following in PowerShell.

```powershell
git clone https://github.com/lavann/Harten-Daybreak.git
Set-Location Harten-Daybreak
dotnet run --project Daybreak.csproj -c Release
```

1. Start in **Preview**. Select a note or reminder to edit it. Use **Ctrl+Enter** to save and **Esc** to cancel.
2. Open the gear for **Settings**. Choose widget size, light or dark desktop lettering and dock visibility. Save the settings.
3. Select **Desktop mode** to place widgets on your primary display. Your existing wallpaper stays in place. Double-click the sunrise icon in the system tray to get back. Right-click it to open settings, show the widgets again or quit.
4. For the matching background, choose a static **Picture** in Windows Background settings, then select **Apply sunrise** in Daybreak. That button changes the wallpaper immediately. **Restore previous** uses the original file on disk. Keep that file in place.

The optional wallpaper stays after closing Daybreak. Its [source PNG](Assets/Daybreak.png) is also available separately. Use Windows Background settings for slideshows, Spotlight, spanning displays or a manual reset. Daybreak cannot reliably identify every Spotlight configuration or restore a slideshow. It checks the display and image path before restoring a previous picture.

## Agent Pulse for Codex

Follow up to 100 local Codex threads from the desktop. The tile shows totals above a scrollable list with priority updates first. Click the **Agent Pulse** heading or **Open** for longer updates, timestamps and a search field. The list refreshes while open.

1. Press **Ctrl+P** in Preview or right-click the sunrise tray icon and select **Choose Codex threads**. You can also open **Settings → Agent Pulse → Choose threads**.
2. Search for a name and select threads individually or in bulk. Each selection uses a unique thread ID, so renaming a thread keeps it selected. Threads without a local title use a short ID.
3. Select **Private display** for counts only, particularly when sharing your screen. The picker itself shows titles so you can choose threads.
4. Choose **Save**. If you opened the picker from Settings, also choose **Save settings**. Use **Clear** and save to disable the widget.

Pulse checks files roughly every six seconds and refreshes the list of local names about once a minute. You can start the application directly in desktop mode with `Harten.Daybreak.exe --desktop`.

### Open a conversation

Click an agent row on the tile or in the expanded list to open that exact conversation in Codex. In the list, you can also filter by name, press **Tab** to focus a row, then press **Enter**. Private display hides the rows and their links.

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

Pulse uses the local `sessions` directory and optional `session_index.jsonl` under `CODEX_HOME`, defaulting to `%USERPROFILE%\.codex`. It discovers local rollout files by ID. For the selected threads it reads up to the last 1 MiB of each changed file and caches a small result in memory. The layout and event formats are implementation details that may change across Codex versions. Archived, cloud-only and unsaved sessions without local rollouts are outside its scope.

Daybreak saves the selection, privacy preference and widget dimensions in the existing settings file. It sends no session data to a network service, makes no model requests and does not modify Codex files or control agents. The reader excludes prompts, reasoning and tool output from display. Filters reduce common sensitive text in excerpts, but titles and assistant messages can still contain confidential information. Use **Private display** to hide them.

## What works

| Control | Action |
| --- | --- |
| Weekday and calendar | Follow local time. Click the calendar or clock for Windows date settings. |
| System meters | Show CPU, physical memory, system drive space used and the busiest network adapter's link usage. Click to open Task Manager. |
| Reminders and notes | Store a checklist and one multiline note locally. **Done** removes a reminder when you save. There are no timed notifications. |
| Search apps | Type part of an app name, use the arrow keys and press **Enter**. Searches local Start menu shortcuts and a few built-in apps. **Ctrl+K** opens search in the preview. |
| Dock | Open File Explorer, Notepad, Calculator, network settings or sound settings. **Ctrl+,** opens Daybreak settings in the preview. |

Daybreak places ordinary tool windows low in the [Windows stacking order](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos). It does not inject code into Explorer, replace the taskbar, install a service or add itself to startup. The dock is a launcher. Windows still handles switching tasks and system notifications. For a cleaner desktop, the **Taskbar settings** link opens Windows' own auto-hide controls.

[Show Desktop](https://devblogs.microsoft.com/oldnewthing/20040527-00/?p=39153) can temporarily cover the widgets. Use **Show desktop widgets** from the tray to bring them back. Widget positions are fixed relative to the work area. The preview simulates frosted glass using the bundled picture. Desktop mode uses translucent panels without taking screenshots.

## Data and privacy

Settings, notes and checklist items are stored in plain text under `%LOCALAPPDATA%\Harten\Daybreak\state.json`. Keep sensitive information out of desktop widgets. Applying the wallpaper also saves the bundled PNG and a local undo record in that folder. Restore your preferred wallpaper before removing those files. No account, telemetry or sync is required.

Weather is optional. Enter a label and decimal latitude and longitude. London is the editable example. While enabled, the app sends the coordinates rounded to three decimal places to [Open-Meteo](https://open-meteo.com/) on startup, when settings are saved and every 30 minutes. It does not request your device location. The [free endpoint](https://open-meteo.com/en/terms) is for noncommercial use. Displayed weather data is [attributed to Open-Meteo](https://open-meteo.com/en/licence) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Temperatures are rounded to whole degrees Celsius and weather codes are converted to short labels and icons.

## Build and verify

The project uses the Windows desktop framework with no third-party UI libraries. The .NET 10 SDK targets .NET 10. A .NET 9 SDK compatibility build can also run on the .NET 10 Desktop Runtime.

```powershell
dotnet build Daybreak.csproj -c Release
dotnet run --project tests/Checks.csproj -c Release
dotnet publish Daybreak.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts
.\artifacts\Harten.Daybreak.exe --render example.png
```

The offline checks cover profile persistence, synthetic Codex sessions, privacy, malformed weather responses and simulated wallpaper changes. The render command writes a new PNG with sample data without loading your profile or Codex sessions. Use a fresh output filename. The executable requires a compatible [Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Contributing

Issues and pull requests are welcome. For layout changes, include your screen size, Windows scale and a preview with sample data. For shell changes, describe how you tested return to preview, exit and recovery. Keep desktop changes opt-in and avoid including personal settings files or screenshots of private notes.

The code is available under the [MIT licence](LICENSE). See [artwork details](Assets/README.md) for the generated wallpaper, icon and font information.
