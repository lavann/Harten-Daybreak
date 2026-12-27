# Daybreak Activity for VS Code

See build, test and debug activity in Harten Daybreak on Windows. The extension runs in desktop VS Code 1.85 or newer. It works locally without a server or a model call.

## Connect

1. Download the [Harten Daybreak release ZIP](https://github.com/lavann/Harten-Daybreak/releases/latest) and extract **Harten.Daybreak.Code.vsix**.
2. In VS Code, open the Command Palette with **Ctrl+Shift+P**, select **Extensions: Install from VSIX…** and choose the file. Check the source before accepting the unsigned local extension. Reload VS Code if prompted.
3. Open Daybreak’s agent picker. Select **VS Code · All windows** to follow future tasks automatically. To follow one workspace, run **Daybreak: Show Workspace Code** in that editor and choose its eight-character code in Daybreak. Selecting both scopes can display the same event twice.
4. In a workspace you trust, run a task through **Terminal → Run Task…** or start a debug session. Daybreak picks up changes at the next activity refresh. A zero exit code indicates success. A non-zero code indicates an error. Without a reported exit code, Daybreak only shows that the task or debugger stopped. Some debuggers create nested sessions.

You can also [install the local VSIX from the command line](https://code.visualstudio.com/docs/configure/command-line#_working-with-extensions) with `code --install-extension "C:\Downloads\Harten.Daybreak.Code.vsix"` using your extracted file’s actual path.

## What Daybreak sees

The extension listens for [task events](https://code.visualstudio.com/api/references/vscode-api#tasks), [debug sessions](https://code.visualstudio.com/api/references/vscode-api#debug) and [window focus](https://code.visualstudio.com/api/references/vscode-api#window). A focused window alone does not count as a running task. Tasks already running at startup and the active debugger are included. Debuggers already in the background may be missed until a new start. Arbitrary commands typed in a terminal, other extensions’ conversations and Copilot chat responses are outside this feed.

Each workspace uses a random identifier stored in VS Code’s local workspace state. A window with no open folder gets a temporary identifier. The extension publishes only the identifier, activity types, timestamps, focus and counts. No project paths, task names, command lines, code, prompts, terminal text or debug output are included. It does not launch tasks, control debuggers or send data to a network service.

The extension writes a separate snapshot per window under `%LOCALAPPDATA%\Harten\Daybreak\vscode`. A heartbeat updates every 20 seconds without changing event timestamps. A missed heartbeat for over 90 seconds makes that window stale. Daybreak reads up to 64 recent window snapshots, each with up to 48 events. Old snapshots are eligible for cleanup on later extension starts after 24 hours. Treat this local status feed as informational. Other programs running as your user can edit these files.

## Disconnect

Deselect VS Code in Daybreak to stop displaying its activity. Disable or uninstall **Daybreak Activity** in VS Code to stop publishing. When the extension is stopped, you can remove the files it created in the folder above. Your projects and Daybreak’s other providers remain untouched.

## Build from source

From the [repository](https://github.com/lavann/Harten-Daybreak), run `./extensions/vscode/Pack.ps1 -OutputPath ./Harten.Daybreak.Code.vsix` in PowerShell 7.3 or newer. Use an unused filename. No package downloads are required. Run `node --test extensions/vscode/test.js` for the extension tests.
