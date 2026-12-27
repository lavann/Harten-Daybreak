# Daybreak tray

Select **System tray** on the Daybreak taskbar. **Performance**, **Tasks** and **Controls** are the first three app buttons. **Notifications** shows Daybreak activity for the current session.

## Independent shell

On the main Windows desktop, Daybreak starts its own notification area when Explorer and other taskbars are absent. It releases the notification area if Explorer or another taskbar appears. The **Explorer** tile returns to Windows. The windowed preview and temporary desktop trial keep their own tool links and leave the original notification area alone.

When a compatible app requests a legacy balloon, Daybreak shows a **Tray app activity** card. Select the card to open the system tray. Daybreak groups requests within five seconds, discards the supplied text and ignores requests in private display. Quiet mode keeps the history and pauses banners. Windows toast history stays separate.

## Tray apps in the independent shell and Daybreak only

**Tray apps** shows compatible app icons. Select an icon to open it or use the right mouse button for its menu. On a focused icon, press **Enter** or **Space** to activate it and **Shift+F10** or the menu key to open its menu. Icons without an action are disabled.

- **Missing an icon?** Use the refresh arrow beside **Tray apps** to ask apps to register again. Requests are limited to one every ten seconds. The arrow beside the network status refreshes system readings separately.
- **Still missing?** Some apps register only when launched or need Windows’ own tray. Try reopening the app. In Command Centre, choose **Restore taskbar** to return to Companion mode or press **Ctrl+Alt+Shift+F11**.
- **In Companion mode**, **Show Windows icons** requests the currently exposed icons from Windows. **Windows tray** opens the native notification area. The icons that Windows exposes vary by app and system configuration.

The tray keeps icon labels and images in memory. Private display hides hosted and Windows icons. Updating an existing label or image preserves its button. A closed app or replaced registration invalidates the old target. After resume, Daybreak checks the host before requesting fresh icons. The recovery process remains responsible for restoring Explorer if the replacement fails.

## Compatibility checks

The native host follows the Windows [notification icon interface](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shell_notifyiconw) and [versioned icon fields](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-notifyicondataw). The underlying window messages are Windows compatibility behaviour and can change across Windows builds.

Offline tests cover bounded decoding of short and current Unicode packets, GUID updates, keyboard selection, hidden state, balloon signals and tray ownership. The hosted Windows test exercises a separate tray client registering, updating and removing its icon and receiving click and menu callbacks. The independent shell exercise also requests a legacy balloon, refreshes the registration and checks that the old target can no longer receive clicks.
