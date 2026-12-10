# Architecture

## Driver setup

The app uses the stock TOPPING E2x2 OTG driver and a user-supplied Thesycon mixer. Setup locates the USB device through Plug and Play, checks the mixer's x64 architecture, signature and four-part file version, then saves a scoped registry backup. The app separately checks the installed TOPPING API DLL against the supported 5.74.0.0 build by version and hash.

The stock driver has four stereo playback endpoints and five stereo recording endpoints. Setup provisions twelve virtual pairs in each direction by default. Each pair has a deterministic pin GUID. A pool expansion keeps existing profiles and in-range settings. It requires elevation and restarts the device. Stock rollback checks its backup, scope and original USB port.

## Playback and recording

The driver backend reads the provisioned channel counts from DSP properties 104 and 105. `PlaybackRouting` maps virtual playback to the four Playback buses and can send an active pair to its own virtual recording endpoint. DAW mode blocks virtual routes into that bus. The app checks the DSP matrix before allowing a hardware loopback tap.

The app matches Windows endpoints by direction, driver profile and pin identity. It enables virtual Render for an active slot and virtual Capture for an active slot with loopback on. Visibility updates run without elevation, after the DSP route changes. Windows can reject the request. Removing a slot can interrupt audio using that endpoint.

Renaming one side of a virtual pair saves the name for both and tries to update both Windows endpoints. The app can request elevation for an explicit rename. Clearing the name resets the separate numbered Render and Capture defaults. Presets can still contain distinct names for the two endpoints.

## Hardware and workspace files

The app uses HID for E2x2 OTG hardware edits, meters and supported feedback. The driver API handles sample rate and ASIO buffer size. Control Center's unsaved fader moves are outside the feedback the app receives.

The app reads the Control Center workspace pointer and the selected `.TPwork` file. It keeps its overrides in `%APPDATA%\topping-enhanced\hardware-state.json`. Newer workspace saves replace changed fields and preserve unrelated local overrides. The app restores the view on startup with hardware controls locked. Changing 48V requires explicit confirmation.

## Local state and builds

`%APPDATA%\topping-enhanced\channel-config.json` stores active slots, endpoint names, DSP layout and preferences. Portable JSON presets carry DSP settings and endpoint names. Applying preset names to Windows requires separate confirmation.

WPF loads English and Korean strings from resource dictionaries. The window rebuilds its controls when the language changes and keeps the current device and mixer state.

The [build commands](../README.md#build-and-test) run offline .NET and Node tests and package a framework-dependent app. The release ZIP contains the app, setup and rollback scripts, quick start and license. Use `<YOUR_INSTANCE_ID>` in shared diagnostics that call for a USB device instance ID.
