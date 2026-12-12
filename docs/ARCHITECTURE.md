# Architecture

## Driver setup

The app uses the stock TOPPING E2x2 OTG driver and a user-supplied Thesycon mixer. Setup locates the USB device through Plug and Play, checks the mixer's x64 architecture, signature and four-part file version, then saves a scoped registry backup. The app separately checks the installed TOPPING API DLL against the supported 5.74.0.0 build by version and hash.

The stock driver has four stereo playback endpoints and five stereo recording endpoints. Full setup adds 12 ordinary virtual stereo pairs in each direction and a capture-only Stream Mix pair. The resulting driver layout has 16 playback and 18 recording pins. Each virtual pair has a deterministic pin GUID.

Setup distinguishes the validated registry profile from the present Windows sound devices and the enabled kernel-streaming interfaces under the current USB instance. Hidden Windows endpoints can still have live driver pins. The exact live pin layout confirms activation after a topology change. Older symmetric pools remain usable for ordinary playback and loopbacks. Expanding a pool preserves existing profiles and settings and requires explicit approval and elevation. Settings, app-only updates, and Stream Mix toggles on an active pool require no restart.

If Windows defers a software restart, the helper records the pending state in the scoped receipt. It can report a blocker by executable basename when a PnP event matches the same device and attempt. The user can explicitly retry after closing the blocking audio app. An already-verified layout bypasses the restart. After a successful restart, the app rechecks readiness as Windows publishes the driver pins and the DSP reconnects. A physical reconnect is a fallback if software retry fails.

`setup.cmd -RestoreLegacyPool` uses the scoped receipt from a prior expansion to restore the previous layout. A fresh full installation has no previous pool. Stock rollback restores the original driver profile and checks the backup scope and original USB port.

## Playback and recording

The driver backend reads the provisioned channel counts from DSP properties 104 and 105. `PlaybackRouting` maps virtual playback to the four Playback buses and can send an active pair to its own virtual recording endpoint. DAW mode blocks virtual routes into that bus. The app checks the DSP matrix before allowing a hardware loopback tap.

The app matches Windows endpoints by direction, driver profile and pin identity. It enables virtual Render for an active slot and virtual Capture for an active slot with loopback on. Visibility updates run without elevation, after the DSP route changes. Windows can reject the request. Removing a slot can interrupt audio using that endpoint.

Stream Mix requires DSP counts of exactly 24 virtual inputs and 26 virtual outputs. It sums active ordinary playback pairs into zero-based virtual outputs 24 and 25 and uses recording profile `rec/sd18` with the Windows name `Stream Mix`. Its master and per-slot stereo sends are independent of the Playback buses and individual recording pairs. New sends default to muted. The reserved endpoint is outside the active-slot, rename, and preset endpoint-name lists.

The app clears stale stream routes, reconciles Windows visibility after a successful DSP exchange, and applies send levels once Windows reports the recording endpoint active. Temporary endpoint failures are retried with capped backoff. Disconnect, a change of intent, and shutdown cancel pending visibility work.

Renaming one side of a virtual pair saves the name for both and tries to update both Windows endpoints. The app can request elevation for an explicit rename. Clearing the name resets the separate numbered Render and Capture defaults. Presets can still contain distinct names for the two endpoints.

## Hardware and workspace files

The app uses HID for E2x2 OTG hardware edits, meters and supported feedback. The driver API handles sample rate and ASIO buffer size. Control Center's unsaved fader moves are outside the feedback the app receives.

The app reads the Control Center workspace pointer and the selected `.TPwork` file. It keeps its overrides in `%APPDATA%\topping-enhanced\hardware-state.json`. Newer workspace saves replace changed fields and preserve unrelated local overrides. The app restores the view on startup with hardware controls locked. Changing 48V requires explicit confirmation.

The five hardware deck tabs are Hardware Inputs, Hardware Outputs, Hardware Mixer, HW Loopback, and Virtual Loopback. Inputs and Outputs read the same hardware snapshot. Sample rate and ASIO buffer stay in the shared header. Analog input LINK couples gain, mute, solo, monitor, and phase. INST and phantom power stay per input.

Hardware Outputs contains the Main, Mobile (OTG), and optical S/PDIF strips, Monitor Mix, and headphone gain. The strips read `OUT12`, `OUT34`, and optional `OUT56` from the workspace. Optical uses index 5 so the existing hardware-loopback indices stay stable. Strip names come from the workspace, and meters come from hardware feedback. Engaging an output LINK writes both sides at the quieter level and mutes both if either side was muted. Hardware edits require an unlocked deck.

## Local state and builds

`%APPDATA%\topping-enhanced\channel-config.json` stores active slots, endpoint names, DSP layout and preferences. Portable JSON presets carry DSP settings and endpoint names. Both persist the optional Stream Mix state, including the master and dormant send settings. Applying preset names to Windows requires separate confirmation.

WPF loads English and Korean strings from resource dictionaries. The window rebuilds its controls when the language changes and keeps the current device and mixer state.

The [build commands](../README.md#build-and-test) run offline .NET and Node tests and package a framework-dependent app. The release ZIP contains the app, setup and rollback scripts, quick start and license. Use `<YOUR_INSTANCE_ID>` in shared diagnostics that call for a USB device instance ID.
