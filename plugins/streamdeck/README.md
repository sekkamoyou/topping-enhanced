# Stream Deck plugin

This Windows plugin requires Stream Deck 7.6 or later and uses the Elgato SDK v3. Turn on **Stream Deck Integration** in Topping Enhanced Mixer Settings. The plugin connects through a local, same-user named pipe.

- **Volume**, **Mute**, **Select Target**, **Level Meter**, **Output Switch**, and **Mixer Window** work on keys. Choose a fixed target or follow the target last selected on that device.
- On Stream Deck Neo, add **Mixer Infobar** to the Infobar. It can follow the selected channel or display a fixed target. For keys set to **Auto**, the Neo uses the compact layout while the Mixer Infobar is visible. Volume, Mute and Output Switch keep their target name visible in Auto when the Infobar shows a different target. **Compact** and **Detail** override Auto per key.
- On mirrored Neo pages, a selection follows the same slot between virtual playback and Stream Mix sends. For example, playback slot 2 follows send slot 2. The Infobar and shared controls switch together once the new page settles. If there is no single available match, choose a target on the new page. Shared controls pause during the switch, and page navigation itself sends no mixer commands.
- A Select Target key can have a local label and icon. The Infobar uses the visible selector’s label for the selected target when it can identify one unambiguously. Mixer and Windows endpoint names stay the same.
- The Infobar and Level Meter use separate L/R readings when the mixer supplies them. An older mixer can still supply a single aggregate level.
- On Stream Deck +, turn a Volume dial for 1 dB steps or hold it while turning for 5 dB steps. Press and release without turning to toggle mute. Tap the dial display to return to its configured level.
- Linked hardware outputs and loopbacks use the pair target. Unlinked channels use the explicit left or right target. A binding is unavailable while its target cannot be controlled, and works again when that target returns.
- Mute and Output Switch can toggle once per Multi Action invocation. Choose **On** or **Off** for sequences that should leave a fixed state. The key or encoder shows an alert when the mixer cannot apply a command.

## Versioning

The plugin has its own version. From this directory, run `npm version <major.minor.patch> --no-git-tag-version` to update `package.json` and its lockfile. Set the Elgato manifest's `Version` to the same three numbers followed by a fourth build number, starting at `0`. The build checks that the three metadata files agree. A plugin-only build can increment that fourth number.

The repository's existing `v*` tag workflow attaches the plugin installer and mixer ZIP as separate files on the same GitHub Release. The plugin keeps the version from its manifest, and the mixer and pipe protocol keep their own versions.

## Build and test

Run these commands from the plugin directory with Node.js 24 and npm.

```sh
npm ci
npm test
npm run package
```

The tests use a fake Stream Deck service and an in-memory mixer connection. Packaging rebuilds the JavaScript, validates the manifest, layouts and assets, and writes `dist/com.sekkamoyou.topping-enhanced.streamDeckPlugin` with the Elgato CLI. The build and tests run without Stream Deck or TOPPING hardware.
