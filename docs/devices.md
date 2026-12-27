# Control Centre

Open **Control Centre** from Daybreak Start. Command Centre and the independent shell use the same controls. **Performance** opens the resource dashboard. **F5** refreshes the current page and **Esc** closes the window.

The independent shell keeps Windows Settings links hidden. Hardware changes made here still affect Windows and can outlast a temporary shell session.

## Sound and brightness

**Overview** shows the master level and mute button for the default playback device. On supported built-in displays, the brightness slider uses the nearest available hardware setting. Press the arrow keys for smaller changes. A slider sends one request on release. Cancelling a drag or leaving the window during a preview discards that preview.

## Mixer

![Daybreak Mixer with fictional playback sessions](mixer.png)

**Mixer** shows one row per playback session on the default output. An app may have more than one. Set the level or mute each independently. Lowering an app’s volume leaves master volume and other sessions untouched. Play audio, then **Refresh** if a newly opened app is missing. The [Windows volume interface](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nn-audioclient-isimpleaudiovolume) controls individual playback sessions.

Daybreak checks the endpoint and [session instance](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getsessioninstanceidentifier) again before a change and reads back the result. When an app closes, switches output or changes a setting during a drag, check the refreshed list and try again. The mixer reads process names only when you open or refresh it. It never samples audio or changes microphone settings.

## Wi-Fi and Bluetooth

**Overview → Wireless** shows each radio that Windows reports. Select **Turn on** or **Turn off**, review the effect and confirm. Switching off Wi-Fi can disconnect a remote session. Switching off Bluetooth can disconnect your keyboard, mouse or headphones. Cancel to keep the current setting.

Windows may request [radio access](https://learn.microsoft.com/en-us/uwp/api/windows.devices.radios.radio.requestaccessasync). Daybreak requests it only after you confirm a change, then checks the original radio and verifies the [resulting state](https://learn.microsoft.com/en-us/uwp/api/windows.devices.radios.radio.setstateasync). A hardware switch, a policy, missing support or multiple adapters of one type can prevent changes. Command Centre also offers Windows Settings links for choosing networks and pairing devices. Daybreak never asks for network credentials or pairing codes.

## Displays

Choose **Displays** to check resolutions. **Identify** briefly labels a screen. **Move controls here** centres Control Centre on that screen. Refresh the list after connecting or disconnecting a display. For resolution, scaling, orientation or external monitor settings, use **Windows display settings** from Command Centre.

## Local processing

Device readings stay in memory. Minimise or hide Control Centre to pause its overview updates. An unavailable device leaves the other controls usable. Hardware permissions and driver behaviour can vary, so Daybreak reports a change only after checking its result.

[Back to Daybreak](../README.md)
