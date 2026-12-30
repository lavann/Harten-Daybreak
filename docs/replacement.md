# Use Daybreak as the Windows desktop

Daybreak 3.0 includes an optional sign-in shell for **a separate test account in a disposable Windows 11 VM**. Windows starts the Daybreak launcher for that user. The desktop, Start, Files, taskbar, tray and switcher run on the normal interactive desktop with no Explorer desktop underneath. There is no trial timer. The regular Daybreak executable still opens Classic or Command Centre.

Keep a VM checkpoint, console access and another administrator account with its usual desktop. Use Windows 11 Pro, Education, Enterprise or IoT Enterprise. Install the [.NET 10 Desktop Runtime for x64](https://dotnet.microsoft.com/download/dotnet/10.0) and test the app first. The separate Rust recovery launcher works independently of the .NET runtime. For an upgrade, disable the shell and return to Explorer before replacing the complete portable package.

## Try it

1. Download the portable ZIP and SHA256SUMS.txt from [GitHub Releases](https://github.com/lavann/Harten-Daybreak/releases). Compare the ZIP hash with `Get-FileHash` and extract the complete package to a permanent, local folder under your test account. Use a folder other users cannot modify. Both executables are unsigned.
2. Run `.\Harten.Daybreak.exe --shell-preview Harten` and close the preview. Read the included setup script. Open PowerShell in the extracted folder as the test account. Confirm the account and launcher path shown by the first two commands.
3. Run the third command only if you intend to replace Explorer at sign-in. Confirming it changes that account’s [Custom User Interface policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-winlogon#customshell). Windows can restrict policy writes. If setup fails or the computer is managed, stop and check Status before signing out. Leave existing policies and PowerShell protections intact.

```powershell
.\Set-DaybreakShell.ps1 -Action Status
.\Set-DaybreakShell.ps1 -Action Enable -WhatIf
.\Set-DaybreakShell.ps1 -Action Enable
```

4. Save work, sign out of the test account and sign back in. Verify that **Independent desktop** appears. Choose **Start → Installed apps** to launch Character Map. Try moving, minimising and restoring it. Check Start, Files, the tray, your display layout and the recovery steps below before relying on this desktop.

The script sets just the **Shell** string under `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System` to the quoted full path of `Daybreak.Shell.exe`. It refuses to overwrite other settings. It leaves the machine-wide shell, the Run key, Command Centre profile and other accounts alone. Keep this folder intact until you disable replacement. Deleting the launcher can leave a blank desktop at the next login.

## Return to Explorer

- **Normal return** — Save your work and choose **Return to Explorer**. Confirm to close Daybreak tools. Other applications stay open. Unsaved Daybreak edits can be lost.
- **Emergency** — Press **Ctrl+Shift+F11**. The launcher also requests recovery if the worker exits, fails to start within 45 seconds or misses its 12-second heartbeat. Recovery gives the worker five seconds to exit, then can end that worker. Incomplete file operations and unsaved edits are at risk.
- **Blank screen** — Press **Ctrl+Alt+Delete**, open Windows Task Manager and run `explorer.exe` using **Run new task**. Open PowerShell in the extracted folder and disable the policy. If the launcher or script was deleted, restore the package at its original location from the verified ZIP. Use the VM checkpoint or the other account if necessary.
- **Disable permanently** — In the original folder run the commands below. Ensure Status says **Disabled** before moving the folder or installing a newer release. Verify a normal Explorer sign-in.

```powershell
.\Set-DaybreakShell.ps1 -Action Disable
.\Set-DaybreakShell.ps1 -Action Status
```

Returning or recovering sets `%LOCALAPPDATA%\Harten\Daybreak\explorer-only.flag`. While the policy is still enabled the launcher uses Explorer at subsequent sign-ins. Running **Enable** again clears this safety override after confirmation. A normal Windows sign-out should leave the chosen shell in place.

## What to expect

Use **Win** for Start, **Win+E** for Files, **Alt+Tab** to switch apps and **Ctrl+Shift+Esc** for the Daybreak process viewer. Change shortcuts and previews in **Shell settings**. **Ctrl+Alt+Delete** remains available through Windows. **Start → Sessions** saves named built-in layouts and Files tabs. Automatic Command Centre recovery is separate. Files opens supported documents in their default apps. Desktop shortcuts ask for confirmation.

App discovery uses the Windows app catalogue and eligible local Start menu shortcuts. Some packaged applications, folder shortcuts, elevated apps, Explorer plug-ins and legacy tray clients may depend on Explorer. Opening an app that starts Explorer’s desktop causes Daybreak to yield. Tray registrations are live and local. Windows toast history, the complete Windows startup sequence and all Explorer integrations are outside this release. The agent tools retain the independent shell's privacy limits.

## Verification boundary

The release workflow runs the packaged x64 app on an interactive GitHub-hosted Windows 11 Arm64 VM. It verifies the per-user policy, releases Explorer through Restart Manager, reads back and launches the registered command on the default desktop, exercises application and tray behaviour, verifies Explorer recovery and removes the policy. Tests cover normal return, the recovery override, worker exit, loss of the supervisor, a stalled UI and a missing app executable. A separate hosted check covers the restricted three-minute desktop trial.

The hosted client stays signed in so its runner can observe recovery. Actual sign-out and sign-in, reboot, sleep and resume, Narrator, physical monitor changes and all-day use need separate validation. Keep the VM checkpoint until you have verified recovery on your own Windows build.
