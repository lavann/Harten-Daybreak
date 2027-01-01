# Desktop 4.0 · scope and acceptance checks

Command Centre can run on top of Explorer and hide its taskbar. The independent sign-in shell is a separate choice with a recovery guard. Windows continues to provide the kernel, device drivers and security model.

## Choosing a package

| Package | Intended use |
|---|---|
| Per-user MSI | Desktop installation, Start shortcut, major upgrades and uninstall in Windows |
| Portable EXE | Stable local folder with a previous working copy for rollback |
| Portable ZIP | Optional replacement shell, recovery instructions and VS Code extension alongside the desktop |

Finish Files jobs, disk inventories and unsaved edits before switching versions. See [Getting started](../README.md#getting-started) for startup and agent-hook migration. Keep the shell package available while the account policy points to it.

## Acceptance checklist

1. Copy a disposable folder with a hidden file, then paste into an existing destination. Compare Replace, Skip and Keep both. Check Windows and verified transfers separately.
2. With two Files windows open, change an item in a third program. Check refresh and selection after switching tabs or dismissing a dialog. Verify preview, details, closed-folder recall, per-folder views and explicit selection handoff.
3. Interrupt a synthetic copy before the completion record. Verify that only one window can own the job. Replace a pending source and a destination with different identities. Confirm neither is used for recovery.
4. In a guest account, check shell startup, window switching, tray loss, missing worker and Explorer return. Test elevated applications, keyboard focus, mixed scaling and taskbar visibility separately.
5. Compare service and process snapshots with Windows. Test permission handling on a disposable service. Validate hardware controls and cloud workflows on supported devices.
6. Verify a per-user upgrade, blocked downgrade, removal and reinstall. Check startup, provider trust and settings separately. The automated MSI fixture varies the package version while keeping the same app payload.

## Remaining differences

- **Files.** Registered shell actions cover only part of Explorer's context menus, virtual namespaces and archive workflows. Moving a folder to a new window leaves its history and split state behind. The selection handoff needs a calling app that accepts an alternate file manager.
- **Recovery.** Checkpoints cover top-level selections. They do not identify every descendant or resume at byte offsets. Uncertain jobs require manual reconciliation. Daybreak Undo does not cover standard Windows transfers.
- **Desktop.** Hosted tray order lasts for the registration session. Files shows progress by selected item. Other apps' taskbar overlays, custom Jump List tasks and Windows notifications are not universally available. Start groups use labels.
- **Windows.** Session desks restore and minimise windows without Windows virtual-desktop isolation. Windows owns default routing, app pickers, pairing and several settings surfaces. Some depend on Explorer.
- **Hardware.** Portable devices, cloud storage and monitor controls depend on provider support. Service changes use current account permissions. CPU affinity requires an eligible app and a single processor group.
- **Servicing.** Packages are unsigned. Updates are explicit. Setup leaves Codex trust, startup registration and Explorer policy under user control. The VM checks cannot certify every device, assistive technology or long-running workload.
