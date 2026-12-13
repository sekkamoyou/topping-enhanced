# Branches and releases

Develop on a `dev/**` branch, such as `dev/feat/streamdeck`, and merge into `beta` for user testing. Promote the tested changes from `beta` to `main` after user approval. CI runs the `windows` check for pushes to those branches and for pull requests targeting `beta` or `main`.

| Tag | Required history | GitHub Release |
| --- | --- | --- |
| `vX.Y.Z-beta.N` | `beta` | Prerelease, excluded from Latest |
| `vX.Y.Z` | `main` | Stable, marked Latest |

Releases require a tag. CI checks the tag format, its commit's branch ancestry, and the mixer project version before packaging. The release job rechecks the remote tag and branch before publishing. Each release includes the mixer ZIP, the independently versioned Stream Deck installer, and `SHA256SUMS.txt`. The plugin's package and manifest determine its version.

For a local beta package, use the version that matches the mixer project. The check-only command validates the version and PowerShell syntax. The packaging command publishes the mixer and runs the offline package smoke test.

```powershell
$env:TOPPING_LIVE_SMOKE = '0'
.\scripts\package-release.ps1 -CheckOnly -ReleaseVersion 1.2.0-beta.1
.\scripts\package-release.ps1 -ReleaseVersion 1.2.0-beta.1
(Get-Item '.\dist\ToppingEnhanced-win-x64\ToppingEnhanced.App.exe').VersionInfo |
    Select-Object ProductVersion, FileVersion
```

The beta executable reports product version `1.2.0-beta.1` and file version `1.2.0.0`. For a normal package, run the script without `-ReleaseVersion`.
