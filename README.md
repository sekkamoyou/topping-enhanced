[English](README.md) | [한국어](README.ko.md)

# TOPPING Enhanced Mixer

> **TOPPING Enhanced Mixer is not an official TOPPING product.** It is an independent open-source project.

A Windows mixer for the TOPPING E2x2 OTG. Route virtual audio to four Playback buses, reserve a bus for a DAW, or adjust Mix A–D and the interface's hardware loopbacks from the same window.

![Playback buses and the hardware deck](docs/screenshots/main-en.png)

## Before installing

- Use Windows 10 or 11 x64 and the TOPPING E2x2 OTG USB driver 5.74. The app checks the TOPPING API DLL against the 5.74.0.0 build it supports.
- Install the [Microsoft .NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/9.0). Microsoft has ended support for .NET 9. This build still requires that runtime.
- For a new driver setup, supply your own WHQL-signed x64 `tusbaudiodsp_mixer.sys` or a signed `.msi` that contains it. Its four-part file version must match the installed USB driver, for example `5.74.0.0`. The ZIP contains no vendor drivers.

## Install

1. Connect the E2x2 OTG to the USB port you normally use.
2. Download `ToppingEnhanced-win-x64.zip` from the [latest release](https://github.com/sekkamoyou/topping-enhanced/releases/latest) and extract the entire ZIP.
3. Run `setup.cmd` from the extracted folder. For a new setup, select your mixer driver and approve the administrator prompt. If the mixer is already installed, choose the app-only update.
4. If Windows blocks the initial driver restart, close audio apps using the device and retry. If software retry fails, reconnect to the same USB port. Open **TOPPING Enhanced Mixer** from Start.

Run `setup.cmd -CheckOnly` for a status check. To choose the installer language, pass `-Lang en` or `-Lang ko`.

## Virtual channels

Full setup provisions 12 stereo `Virt Out` playback pairs, 12 matching `Virt In` recording pairs, and one dedicated Stream Mix recording pair. A fresh app configuration starts with six ordinary pairs active.

Use **Add Virtual Channel** in **Multi-Bus**, a Playback bus menu, or the empty-lane menu. Use **Restore Virtual Channel** in the bus or empty-lane menu to bring back a pair and its saved settings. To remove a pair, hover over its card and click **×**, or use **Remove channel** in its right-click menu.

Add or remove pairs within the installed pool without UAC or a device restart. Removing a pair can stop streams using its endpoints. Active pairs expose `Virt Out` in Windows Sound. **Virtual Loopback** starts off at 0 dB. Enable it per pair to expose `Virt In`. Removing a pair disables both endpoints. The app still updates its mixer if Windows rejects a visibility change.

Renaming either side gives both Windows endpoints the same name. Clear the name to restore their separate numbered defaults. Windows may request administrator approval. Use **Settings → Restore Windows Names** to reapply a saved name after reconnecting.

## Stream Mix for OBS

Turn on **Settings → Stream Mix** to show the fifth lane. Its master and stereo sends are independent of the four Playback buses, DAW mode, and individual loopbacks. **New sends start muted.** Unmute the channels you want to send, then add an **Audio Input Capture** source in OBS and select **Stream Mix**. The app waits for Windows to make the recording endpoint available before sending audio.

![Independent Stream Mix and stereo sends](docs/screenshots/stream-mix-en.png)

Stream Mix starts off. Its master, send levels, and mutes are saved in app settings and JSON presets. Turning it off or removing a normal channel keeps its saved send settings.

Existing pools continue to support their ordinary channels and loopbacks. To use Stream Mix on a 12+12 or smaller pool, select **Stream Mix** and approve the one-time expansion. This preserves existing channels and settings, requires administrator approval, and can briefly interrupt audio. Once the 12+13 layout is detected, turn on Stream Mix in **Settings**. Settings changes, Stream Mix toggles on an active pool, and app-only updates run without a device restart.

If Windows blocks a topology restart, close the audio app using the device. The app names it when Windows identifies the blocker. Choose **Settings → Retry Stream Mix driver restart…** and confirm. Reconnect to the original USB port only if software retry fails. If Windows is still finding the endpoint, the app checks again automatically.

If an expansion does not work with your driver, quit the app, open an administrator terminal in the extracted package folder, and run `setup.cmd -RestoreLegacyPool`. This restores the pool recorded before the expansion. It requires a matching expansion backup for the same device and USB port. A fresh full installation has no prior pool to restore.

## Hardware and presets

Hardware controls start locked. Use the padlock to edit them. Every 48V change asks for confirmation. Sample rate and ASIO buffer are in the shared hardware deck header.

| Tab | Controls |
| --- | --- |
| **Hardware Inputs** | Analog IN 1/2 and Mobile IN levels and input controls. Analog LINK applies gain, mute, solo, MON, and phase to both inputs. INST and 48V stay per input. |
| **Hardware Outputs** | Main, Mobile (OTG), and optical S/PDIF outputs, plus Monitor Mix and headphone gain. |
| **Hardware Mixer** | Input and Playback levels in Mix A–D. |
| **HW Loopback** | Hardware loopback sources and levels. |
| **Virtual Loopback** | Individual `Virt In` recording routes. |

The output strips have a source selector, stereo meters, mute, and linked or separate L/R faders from off to 0 dB. Turning LINK on aligns both sides to the quieter level and mutes both if either side was muted. The Main strip also has Headphones, TRS, and AUX switches. Strip names come from the Control Center workspace. Hover over a custom name to see its physical output. Optical controls require an output section in that workspace.

![Main, Mobile, and optical output controls](docs/screenshots/hardware-outputs-en.png)

![Hardware Mixer with Mix A–D](docs/screenshots/hardware-mixer-en.png)

Hardware edits are saved in `%APPDATA%\topping-enhanced\hardware-state.json`. At startup the app loads the displayed settings and leaves device settings alone. It reads Control Center's `.TPwork` files. When Control Center saves, the app updates changed fields and preserves unrelated local edits. HID does not report unsaved fader moves from Control Center.

Use **Settings** to import or export JSON presets for routing, levels, loopbacks, Stream Mix, and endpoint names. Import asks separately before applying names to Windows. The menu also controls tray behavior, startup, and language. **Follow Windows** uses Korean for Korean display languages and English otherwise.

## Uninstall or roll back

Quit from **Settings → Quit** or the tray menu, then run `uninstall.cmd`. Choose stock restoration to undo the driver changes, or decline it to remove only the app. You can request rollback directly with `uninstall.cmd -Rollback`.

For driver restoration, use the original USB port and approve the administrator prompt. Setup keeps its registry backup in `%LOCALAPPDATA%\ToppingEnhanced\backups`. Run `uninstall.cmd -CheckOnly` to check for a usable backup.

## Build and test

Install the [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) on Windows x64. The offline registry-plan tests also need Node.js.

```powershell
$env:TOPPING_LIVE_SMOKE = '0'
dotnet build app/ToppingEnhanced.sln -c Release
dotnet test app/ToppingEnhanced.sln -c Release --filter 'FullyQualifiedName!~LiveSmokeTests'
node --test
.\launch-mixer.cmd --mock --read-only
.\scripts\package-release.ps1
```

Run `launch-mixer.cmd` without flags to use a connected interface. Packaging runs an offline preview and writes `dist/ToppingEnhanced-win-x64.zip`. See [Architecture](docs/ARCHITECTURE.md) for the signal paths and state files.

## License

The project’s code, scripts, and documentation are licensed under [GNU GPL version 3](LICENSE). The official TOPPING wordmark is a TOPPING trademark and is excluded from the project’s GPL license. This project has no affiliation with TOPPING or Thesycon. Obtain vendor software under its own terms. The matching source for each release is available from its GitHub release tag. [TOPPING wordmark source](https://www.toppingaudio.com/images/logo@2x.png)
