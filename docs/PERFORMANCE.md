# Windows mixer performance

The process comparison uses three local revisions, ending at `7aa5ebe`. The baseline is `beta` at `e4cfec4`. The first pass at `4dd39cb` separates meter updates from other controls, redraws LEDs only when the number of lit segments changes, and reuses unchanged DSP routing calculations. The remaining commits add hardware snapshot reuse, background polling changes, DSP and routing optimizations, Stream Deck caching, and duplicate-save detection.

## What changes during use

- The visible window requests DSP updates every 34 ms and hardware updates every 65 ms. When hidden or minimized with Stream Deck integration disabled, both timers run every 250 ms. Device checks continue, and the app skips DSP meter reads. Background state changes can take up to one additional polling interval to appear.
- Enabling Stream Deck keeps the foreground polling periods even when the window is hidden. The server still checks meter expiry, sends changed state, answers explicit snapshot requests, and sends heartbeats. It reuses encoded state when every reported field is unchanged. Commands check current hardware state.
- A meter reading stays valid through 500 ms. Repeated HID reports refresh its timestamp even if the level is identical. Once the last reading expires, the next sample clears that meter independently.
- Multiple lane moves share a stereo read. Map and DAW checks reuse selector addresses but read current gains. The app still reconciles every input to the reserved Stream Mix pair so stale routes can be cleared.
- The first save of a new setting remains immediate. An identical follow-up save checks the file contents before skipping replacement. A missing or different file is rewritten atomically.

## Scope

Tests used Windows x64 and .NET 9.0.23 Release with tiered compilation disabled and mock hardware. Results characterize the WPF app and managed code on one host. They do not establish USB round-trip latency, driver CPU cost, or battery life.

## Whole WPF process

With Stream Deck disabled, the final build allocated **89.98% fewer managed bytes per second while visible** and **95.74% fewer while hidden** than beta. The hidden window allocated 60.13% fewer bytes per second than the first pass. Allocation rate measures how much managed memory is allocated over time. It does not measure retained memory or working set.

Each revision ran in a separate process with a 1320 × 800 offscreen WPF window and a running STA dispatcher. The harness isolated settings and logs and suppressed the tray icon. The three states ran in order, with 10 seconds of warm-up for the visible window and 5 seconds each for hide and restore. Each row aggregates three 5-second samples using the actual elapsed time. Rates count calls to `ExchangeAsync`, `TickAsync` and `PushMeters`, including dispatcher scheduling effects.

| Revision | Window | Managed B/s | DSP calls/s | Hardware calls/s | Meter pushes/s |
| --- | --- | ---: | ---: | ---: | ---: |
| Beta | Visible | 2,389,281 | 21.33 | 12.80 | 21.33 |
| First pass | Visible | 264,508 | 21.33 | 12.87 | 21.33 |
| Final | Visible | 239,498 | 21.33 | 12.87 | 21.33 |
| Beta | Hidden | 2,388,994 | 21.33 | 12.80 | 21.33 |
| First pass | Hidden | 255,452 | 21.33 | 12.80 | 21.33 |
| Final | Hidden | 101,858 | 4.00 | 4.00 | 0 |
| Beta | Restored | 2,388,987 | 21.33 | 12.80 | 21.33 |
| First pass | Restored | 255,478 | 21.33 | 12.80 | 21.33 |
| Final | Restored | 239,659 | 21.40 | 12.80 | 21.40 |

The harness used deltas of `GC.GetTotalAllocatedBytes(true)` and `Process.TotalProcessorTime`. In each state the baseline accumulated 15.625 ms of CPU time and both optimized builds registered below the counter resolution. The difference was one timer increment, so the **CPU comparison is inconclusive**.

## Isolated hardware UI tick

The same STA thread ran 1,000 warm-up calls to `HardwareWorkspaceView.TickAsync`, then seven batches of 2,000 calls each with a populated mock workspace and 23 stable HID levels. The table gives batch medians. It excludes periodic driver refresh, window composition and GPU work.

| Revision | Time per tick | Managed allocation per tick | Backend reads | Full control passes |
| --- | ---: | ---: | ---: | ---: |
| `beta` | 210.150 µs | 137,618 B | 3 | 1 |
| First pass | 1.3953 µs | 3,016 B | 1 | 0 |
| Snapshot reuse and background polling (`e0012a1`) | 0.25095 µs | 24 B | 1 | 0 |
| Final | 0.25125 µs | 24 B | 1 | 0 |

All rows measure steady input with unchanged control values and meter levels. A separate test changed mock HID input in an offscreen WPF window, checked the number of lit segments in the drawing, hid the window, and restored it with updated levels. The drawing changed from 9 to 13 lit segments, then showed 6 after restore. No meter pushes occurred while hidden.

## Focused comparisons

Numbers are medians of seven warmed batches. Time and current-thread allocation are per operation. The DSP rows compare `e0012a1` and `93d49a1`. The other rows compare beta and the final build.

| Operation | Batch size | Before µs | After µs | Before B | After B |
| --- | ---: | ---: | ---: | ---: | ---: |
| Query 58 DSP levels | 50,000 | 0.5372 | 0.1215 | 984 | 0 |
| Read routing map | 1,000 | 38.390 | 11.430 | 21,616 | 8,016 |
| Move 12 stereo pairs | 4,000 | 4.770 | 4.432 | 9,880 | 8,008 |
| Stream Deck, equal state | 1,000 | 29.824 | 0.157 | 43,696 | 1,328 |
| Stream Deck, changed state | 1,000 | 30.160 | 28.819 | 43,696 | 27,336 |
| Immediate and acknowledgment saves | 100 | 1,723.790 | 957.418 | 30,344 | 17,117 |

- Meter packet timing used the same scripted response for 58 selectors and excludes one-time query setup and the published UI frame. The map had 24 active routes out of 1,764. Moving 12 pairs read the same 24 gains in one call instead of 12 and preserved asymmetric levels.
- Stream Deck used 65 targets, fresh stereo objects and 200 warm-up calls. The test covered snapshot creation, comparison and serialization, excluding pipe transport. Repeated equal samples required no further encoding after the initial frame. Every changed sample was encoded, and the output hashes matched the baseline in both cases.
- The save test used real temporary files with 100 different master values per batch and two saves per value after 100 warm-up pairs. File replacements dropped from 1,400 to 700 across the timed batches. Final file hashes matched.

## Verification

The Release test run at `7aa5ebe` passed 354 offline tests. Run from the repository root on Windows with the .NET 9 SDK.

```powershell
$env:TOPPING_LIVE_SMOKE = '0'
dotnet test app/ToppingEnhanced.sln -c Release --filter 'FullyQualifiedName!~LiveSmokeTests' -warnaserror
```
