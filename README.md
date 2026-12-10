[English](README.md) | [한국어](README.ko.md)

# TOPPING Enhanced Mixer

A Windows mixer for the TOPPING E2x2 OTG. Route virtual audio to four Playback buses, reserve a bus for a DAW, or adjust Mix A–D and the interface's hardware loopbacks from the same window.

![Four Playback buses above the I/O Setup tab](docs/screenshots/main-en.png)

## Before installing

- Use Windows 10 or 11 x64 and the TOPPING E2x2 OTG USB driver 5.74. The app checks the TOPPING API DLL against the 5.74.0.0 build it supports.
- Install the [Microsoft .NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/9.0). Microsoft has ended support for .NET 9. This build still requires that runtime.
- For a new driver setup, supply your own WHQL-signed x64 `tusbaudiodsp_mixer.sys` or a signed `.msi` that contains it. Its four-part file version must match the installed USB driver, for example `5.74.0.0`. The ZIP contains no vendor drivers.

## Install

1. Connect the E2x2 OTG to the USB port you normally use.
2. Download `ToppingEnhanced-win-x64.zip` from the [latest release](https://github.com/sekkamoyou/topping-enhanced/releases/latest) and extract the entire ZIP.
3. Run `setup.cmd` from the extracted folder. For a new setup, select your mixer driver and approve the administrator prompt. If the mixer is already installed, choose the app-only update.
4. If setup asks you to reconnect, use the same USB port. Open **TOPPING Enhanced Mixer** from Start.

Run `setup.cmd -CheckOnly` for a status check. To choose the installer language, pass `-Lang en` or `-Lang ko`.

## Virtual channels

Setup provisions 12 stereo pairs by default. The app starts with six active pairs. Use **Add Virtual Channel** in **Multi-Bus**, a Playback bus menu, or the empty-lane menu. Use **Restore Virtual Channel** in the bus or empty-lane menu to bring back a specific pair with its saved settings. Hover over a card and click **×**, or choose **Remove channel** from its right-click menu.

You can use anywhere from zero to 12 pairs with the default pool. Changes within that pool take effect while the interface is running, with no UAC prompt or device restart. Removing a pair can stop streams that use it. If an older pool is full, **Multi-Bus → Expand Driver Pool to 12 Pairs…** runs a one-time upgrade that needs administrator approval and briefly interrupts audio.

The app enables `Virt Out` in Windows Sound for active pairs. Virtual Loopback starts off, with the fader at 0 dB. Turn on a pair's loopback to enable `Virt In`. Removing a pair disables both Windows endpoints. If Windows denies a visibility change, the app still updates the channel in the mixer.

Rename either side of a pair in the app to give both Windows endpoints the same name. Clearing the name restores the two numbered defaults. Windows may ask for administrator approval. Use **Settings → Restore Windows Names** if saved names need to be reapplied after reconnecting.

## Hardware and presets

Hardware controls start locked. Use the padlock to edit them. Every 48V change requires confirmation. Analog LINK applies gain, mute, solo, MON and phase changes to both inputs. INST and 48V are set per input.

Hardware edits are saved in `%APPDATA%\topping-enhanced\hardware-state.json`. At startup the app loads the displayed settings and leaves the device settings alone. It only reads Control Center's `.TPwork` files. A Control Center save updates changed fields and leaves unrelated local edits intact. HID does not report unsaved fader moves from Control Center.

Use **Settings** to import or export a JSON preset for routing, levels, virtual loopback settings and endpoint names. Import asks separately before applying names to Windows. The menu also controls tray behavior, startup and language. **Follow Windows** uses Korean for Korean display languages and English otherwise.

[Hardware Mixer screenshot](docs/screenshots/hardware-mixer-en.png)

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

The app, scripts and docs are licensed under [GNU GPL version 3](LICENSE). This is an independent project with no affiliation with TOPPING or Thesycon. Obtain vendor software under its own terms. The matching source for each release is available from the same GitHub release tag.
