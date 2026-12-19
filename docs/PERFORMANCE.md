# Windows mixer performance

The original connected-device comparison uses `beta` and `7aa5ebe`. The mock benchmark also includes an intermediate revision. The baseline is `beta` at `e4cfec4`. The first pass at `4dd39cb` separates meter updates from other controls, redraws LEDs only when the number of lit segments changes, and reuses unchanged DSP routing calculations. The remaining commits add hardware snapshot reuse, background polling changes, DSP and routing optimizations, Stream Deck caching, and duplicate-save detection.

## What changes during use

- The visible window requests DSP updates every 34 ms and hardware updates every 65 ms. When hidden or minimized with Stream Deck integration disabled, both timers run every 250 ms. Device checks continue, and the app skips DSP meter reads. Background state changes can take up to one additional polling interval to appear.
- Enabling Stream Deck keeps the foreground polling periods even when the window is hidden. The server still checks meter expiry, sends changed state, answers explicit snapshot requests, and sends heartbeats. It reuses encoded state when every reported field is unchanged. Commands check current hardware state.
- A meter reading stays valid through 500 ms. Repeated HID reports refresh its timestamp even if the level is identical. Once the last reading expires, the next sample clears that meter independently.
- Multiple lane moves share a stereo read. Map and DAW checks reuse selector addresses but read current gains. The app still reconciles every input to the reserved Stream Mix pair so stale routes can be cleared.
- The first save of a new setting remains immediate. An identical follow-up save checks the file contents before skipping replacement. A missing or different file is rewritten atomically.

## Scope

Tests used Windows x64 and .NET 9.0.23 Release with tiered compilation disabled. The connected-device runs below are separate from the earlier mock benchmarks. Results characterize the WPF app and managed code on one host. They do not establish USB round-trip latency, driver CPU cost, or battery life.

## HID reader trials

The later HID trials use the already optimized `72b724c` as their common baseline. The sections below this comparison describe the earlier revisions through `7aa5ebe`.

**Decision.** Use A for the direct Windows reader with the [A2 shutdown change](#a2-reader-shutdown). The tables in this trial measure the original A. It had the lowest visible process cycle rate and virtually the same hidden rate as B. B had shorter worst-case disposal in this sample, but required unsafe native buffer management. C alone left the main scheduling cost in place. The trials were independent. No combinations were benchmarked.

| Build | Read strategy |
| --- | --- |
| Baseline · `72b724c` | Asynchronous FileStream with ThreadPool continuations |
| A · `190318d` | Dedicated thread with synchronous FileStream reads and one reusable 17-byte buffer |
| B · `f5732c2` | Dedicated thread with native overlapped reads, a reusable event and one outstanding request |
| C · `579c833` | Baseline reader with the last validated feedback per selector applied on snapshot reads or relevant edits |

The E2x2 OTG ran at 44.1 kHz with a 512-frame buffer. The WPF harness used the real read-only Win32 transport directly. It recorded timestamps into preallocated storage. After warm-up each process ran visible and hidden for 10 seconds each. The first pass ran baseline, A, B, C. The second reversed both the build order and the window order. Processes ran sequentially. The reference reader ran separately from the timing tests.

| Build | Window | Process Mcycles/s | UI Mcycles/s | CPU ms/s | Allocated B/s | ThreadPool completions/s |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Baseline | Visible | 155.51 | 19.80 | 30.47 | 228,492 | 1,022.0 |
| A | Visible | 42.74 | 20.32 | 3.12 | 232,275 | 22.0 |
| B | Visible | 45.73 | 22.49 | 1.56 | 254,546 | 22.0 |
| C | Visible | 154.91 | 17.44 | 27.34 | 205,980 | 1,022.0 |
| Baseline | Hidden | 118.73 | 3.95 | 25.78 | 142,828 | 1,004.7 |
| A | Hidden | 19.37 | 4.06 | 4.69 | 142,860 | 4.7 |
| B | Hidden | 19.33 | 4.16 | 3.12 | 142,692 | 4.6 |
| C | Hidden | 121.47 | 4.05 | 28.12 | 142,895 | 1,004.7 |

A reduced total process cycles by 72.5% visible and 83.7% hidden. Its visible allocation rate was 1.7% higher. No GC occurred during any timed interval. The Windows CPU time counter advanced in 15.625 ms increments, so these short runs give limited precision for small differences between A and B. Neither the cycle count nor the allocation rate measures audio latency.

### Read integrity and lifecycle

| Build | Reports in 40 s | Highest interval p99 | Maximum interval | Reference matches | Close p95 | Maximum close |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Baseline | 20,000 | 2.164 ms | 2.308 ms | 2,911/2,911 | 0.238 ms | 1.081 ms |
| A | 20,001 | 2.125 ms | 2.346 ms | 2,902/2,902 | 0.453 ms | 2.157 ms |
| B | 19,999 | 2.205 ms | 2.548 ms | 2,902/2,902 | 0.288 ms | 0.430 ms |
| C | 20,000 | 2.216 ms | 2.328 ms | 2,911/2,911 | 0.231 ms | 0.374 ms |

All four builds received about 500 reports/s. No interval exceeded 5 ms. Byte comparisons against an independent shared handle found no mismatches in the aligned samples. A one-report difference across timed windows is consistent with sampling boundaries. These checks cannot establish indefinite lossless operation.

Each build passed 365 tests, 96 cancellation and disposal trials across four timing cases, and a reopen check. No sustained handle growth or post-close reports were observed. The device remained plugged in. Meter checks covered the 500 ms lifetime, expiry at 501 ms and recovery. No live non-meter state changes occurred during the trial, so automated tests covered that feedback path. The matrix, output gains, metering setting, sample rate and buffer matched after the trials.

A uses a separate validated synchronous input handle for the lifetime of the dedicated reader. The generic asynchronous path remains in use for wrapped transports. Cancellation targets the dedicated thread and waits for the read loop to leave before releasing its resources. See [Microsoft's synchronous I/O cancellation guidance](https://learn.microsoft.com/en-us/windows/win32/fileio/canceling-pending-i-o-operations).

### Selected reader verification

Commit `93a7f5e` added two regression tests to A. The first exercises immediate cancellation and reopen with the actual HID transport and an isolated driver stub. The second checks that a repeated meter reading extends only its own lifetime and that invalid feedback cannot replace a valid value. All 367 Release tests passed with both live smoke and Node checks enabled.

An additional WPF run with actual E2x2 OTG input verified dynamic meters on display and restore. With the window hidden, the app kept reading HID reports and stopped pushing UI updates. With a temporary Deck client connected, live levels continued to change while hidden. This client received 68 state frames for 65 targets, including 60 distinct frames and no errors. The test restored property 300 and verified all 1,848 routes and 44 output gains. It used no physical Deck buttons and issued no HID writes.

### A2 reader shutdown

In a separate instrumented run, 34 of 384 shutdowns of A took over 1 ms. In all 34, the reader entered `CancellationTokenRegistration.Dispose()` while the cancellation callback was still running. Registration cleanup alone took a median of 1.92 ms in those cases. Every first attempt to cancel the read succeeded.

A2 (`e7f5024`) keeps the synchronous reads on the dedicated thread and the 10 ms retry for cancellation just before a read starts. After signaling that the loop has stopped, the reader asynchronously awaits callback completion before releasing the event and handles. `Unwrap()` makes the backend wait for that cleanup before completing disposal.

The E2x2 OTG comparison ran A, A2, A2, A in separate processes, excluding eight warm-ups per process. Each build had 144 trials per condition. Only cancellation before reader entry required an instrumented copy. The other 432 trials per build timed the unmodified Core externally, closing immediately after construction, 1 ms later or after receiving reports. Across those 432 trials, p95 fell from 2.1849 to 0.3822 ms.

| Build, all four conditions | Median | p95 | p99 | Maximum | Over 1 ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| A | 0.2182 ms | 2.1638 ms | 2.2283 ms | 2.2513 ms | 33/576 |
| A2 | 0.2238 ms | 0.3538 ms | 0.4958 ms | 1.6763 ms | 1/576 |

The one A2 outlier occurred when closing 1 ms after construction. All 1,152 shutdowns completed and both builds reopened successfully. A2 received 2,000 reports in 4.0005 seconds on one dedicated thread, with no reports in the 300 ms after disposal. A separate silent-pipe test delayed read entry by 24 ms. The fourth cancellation attempt released the blocked read in all 24 trials. All 367 Release tests passed with live smoke and Node checks enabled.

## Connected E2x2 OTG and Stream Deck Neo

In the initial read-only comparison, both builds opened the E2x2 OTG at 44.1 kHz with a 512-frame buffer, driver 5.74.0.18179, API 5.74.0.0 and DSP protocol 2. The device exposed 24 virtual inputs and 26 virtual outputs. Of 1,848 matrix routes, 42 were active. Hashes of the full matrix and 44 output gains matched across both builds, before and after the checks. Those initial probes issued no DSP or HID writes.

### Live WPF process

Each build ran with an offscreen 1320 × 800 window, isolated settings and logs, no tray icon and no Deck connection for this measurement. Each state used three 5-second samples following 6 seconds of warm-up for the visible window and 3 seconds for each subsequent state. CPU times are process milliseconds per elapsed second.

| Window | Beta B/s | Final B/s | Allocation reduction | Beta CPU ms/s | Final CPU ms/s |
| --- | ---: | ---: | ---: | ---: | ---: |
| Visible | 2,958,696 | 253,823 | 91.42% | 29.166 | 31.249 |
| Hidden | 2,944,700 | 157,372 | 94.66% | 23.957 | 31.248 |
| Restored | 2,959,853 | 240,673 | 91.87% | 21.874 | 31.248 |

The optimized process used more CPU time in this first run. While hidden, it ran about four DSP exchanges and four hardware ticks per second, with zero meter pushes. After restore, it returned to about 21.33 DSP exchanges and 12.80 hardware ticks per second.

### CPU follow-up

To check the higher CPU times, four independent processes ran in the order below. Each process warmed up for 6 seconds visible and 3 seconds hidden before the corresponding 6-second visible and 15-second hidden samples. Each hidden sample received exactly 7,500 HID reports.

| Run | Build | Visible CPU ms/s | Hidden CPU ms/s | Visible million cycles/s | Hidden million cycles/s | Hidden managed B/s |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 1 | Final | 36.453 | 35.415 | 152.850 | 113.427 | 157,251 |
| 2 | Beta | 26.040 | 22.917 | 207.526 | 174.834 | 2,952,622 |
| 3 | Beta | 33.854 | 27.084 | 209.787 | 173.777 | 2,955,485 |
| 4 | Final | 39.068 | 20.833 | 160.597 | 121.595 | 157,257 |

The optimized build used more visible CPU time in both paired comparisons. Hidden CPU time varied with run order. Process cycles measured with `QueryProcessCycleTime` fell in both states in both comparisons. The allocation reduction reproduced, but these runs do not establish a CPU time improvement.

### Separating UI work from HID input

A follow-up compared the two builds twice per condition in opposite orders. It measured process and UI thread cycles separately. The normal condition used the original meter setting (off). For the diagnostic condition, the harness kept the device handle and polling timers but replaced pending HID reads with a 250 ms wait. The third condition temporarily enabled DSP meters through property 300 and kept HID reads active.

| Condition | Window | Process Mcycles/s, beta → optimized | UI Mcycles/s, beta → optimized | CPU ms/s, beta → optimized |
| --- | --- | ---: | ---: | ---: |
| Normal | Visible | 196.53 → 155.47 | 54.13 → 21.64 | 33.20 → 31.25 |
| Normal | Hidden | 181.92 → 115.44 | 56.74 → 4.06 | 34.37 → 23.44 |
| HID reads paused | Visible | 53.45 → 22.81 | 45.66 → 15.10 | 0.98 → below resolution |
| HID reads paused | Hidden | 50.42 → 8.07 | 42.67 → 4.45 | 1.56 → 1.56 |
| DSP meters enabled | Visible | 206.82 → 150.26 | 63.31 → 19.26 | 36.13 → 33.20 |
| DSP meters enabled | Hidden | 173.91 → 117.74 | 52.98 → 4.20 | 23.44 → 21.10 |

The earlier increase in visible CPU time did not repeat. Process and UI cycles fell in all six comparisons. CPU times are sums of measured kernel and user time, with 15.625 ms counter increments. The short runs do not establish a consistent change in CPU time.

With the optimized window hidden, pausing 500 HID reports/s reduced completed ThreadPool work items from 1,004.74 to 8.75 per second. Process cycles fell by 93%, while UI cycles changed from 4.06 to 4.45 million/s. Decoding took about 0.11 µs per report. This points to the asynchronous input and completion path as the main remaining cost. The experiment cannot separate kernel I/O, scheduling and managed completion costs. The production reader still runs continuously to receive hardware changes and disconnects.

With DSP meters enabled, the visible window received 341 frames on beta and 342 on the optimized build. Levels changed in 334 and 336 frames respectively. While hidden with no Deck connection, beta read 426 frames and the optimized build read zero. Visible allocations fell from 3,039,703 to 253,049 B/s and hidden allocations from 3,050,039 to 153,747 B/s.

### Initial read-only data and plugin checks

- Both builds returned 58 meter values on each of 176 requests over six seconds after a 1.2-second warm-up. The mean property 301 read fell from 9.628 to 3.961 µs and allocated 2,920 versus 1,272 bytes per call. Property 300 was off in both read-only sessions, so every DSP value was −120 dB. This measures response handling only. Both builds had fresh HID meter data in 92 of 92 hardware samples.
- The installed plugin (1.2.0.2, Stream Deck 7.6.1.23033) differs from the repository manifest (0.8.0.0). For each build, a temporary read-only server used the configured pipe while the installed mixer was closed. The client process ID matched the installed plugin. Both servers sent an initial frame and two heartbeats without errors, with 65 targets, 10 available and none writable. The pipe closed after each run. This checks connectivity and transmission. The test did not observe the physical display, press buttons, change audio levels or measure moving DSP peaks.
- The original `LiveSmokeTests` assumed 12/12 virtual channels. Commit `5b120fb` checks the fixed physical counts and accepts symmetric pools of 1–12 stereo pairs or the 24/26 Stream Mix layout. It also exercises two successive prepared native meter queries on a read-only connection. Ten offline cases cover both supported and malformed pools.

### Active signal checks

Both builds ran the WPF `ApplyStreamDeckAsync` command handler and `PlaybackRouting.ApplyChanges` against an idle virtual 23/24 pair. The test blocked physical sends before playing the low-level stereo marker, scoped writes to the two virtual loopback routes, and checked each gain by reading the driver. Meter readings below are from the DSP output, in dBFS.

| Command | Beta L / R | Optimized L / R | Driver gain, both builds |
| --- | ---: | ---: | ---: |
| Unity | −50.73 / −56.73 | −50.66 / −56.80 | 16,777,216 |
| Attenuate 12 dB | −62.68 / −68.67 | −62.70 / −68.79 | 4,214,246 |
| Mute | −120 / −120 | −120 / −120 | 0 |
| Unmute | −62.68 / −68.75 | −62.70 / −68.84 | 4,214,246 |
| Return to unity | −50.71 / −56.63 | −50.71 / −56.75 | 16,777,216 |

Both builds preserved separate −12 and −18 dB gains when moving a silent stereo pair to another bus and back. While the signal played, disabling property 300 held the reported levels at −120 dB. Enabling it restored changing levels.

The installed Neo plugin automatically connected twice to each build. The client PID matched the plugin on each connection. The server published 65 targets and 10 targets had changing peaks. State updates continued through hide and restore, with 100 frames on beta and 97 on the optimized build, and no transmission errors. The live plugin connection was read-only. An isolated WPF command path drove the gain and mute tests. Physical key presses and the actual Neo display were outside the automated checks.

### Marker timing

These early measurements compare two revisions using one virtual endpoint. The [shared-mode latency probe](LATENCY.md) compares direct and virtual playback and records actual engine periods.

| Median | Beta | Optimized | Trials per build |
| --- | ---: | ---: | ---: |
| WASAPI render loopback | 9.600 ms | 9.997 ms | 7 |
| DSP input meter first rise | 15.728 ms | 15.046 ms | 6 |
| DSP output meter first rise | 15.869 ms | 15.477 ms | 5 |

The WASAPI measurement uses marker cross-correlation and capture packet QPC timestamps at the virtual render endpoint, upstream of the driver mix. The other two measurements time the first positive meter detection relative to the scheduled marker. Polling affects those results. These small samples do not demonstrate a latency change.

All 12 ordinary virtual recording pairs were disabled. Temporarily enabling capture 23/24 changed the Windows default device automatically, so the probe reversed the change before sending any signal. Stream Mix was the default recording endpoint and was left alone. The driver exposed both directions of virtual 23/24 to ASIO, but Cantabile already had the TOPPING ASIO DLL loaded. The tests did not open a competing session. Neither a post-mix recording round trip nor a physical analog round trip was measured.

After the tests, a fresh connection confirmed matching hashes for 1,848 routes and 44 output gains, all six Windows default endpoint roles, endpoint visibility, metering off, 44.1 kHz and a 512-frame buffer. No test audio was saved.

## Mock hardware — whole WPF process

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

## Mock hardware — isolated hardware UI tick

The same STA thread ran 1,000 warm-up calls to `HardwareWorkspaceView.TickAsync`, then seven batches of 2,000 calls each with a populated mock workspace and 23 stable HID levels. The table gives batch medians. It excludes periodic driver refresh, window composition and GPU work.

| Revision | Time per tick | Managed allocation per tick | Backend reads | Full control passes |
| --- | ---: | ---: | ---: | ---: |
| `beta` | 210.150 µs | 137,618 B | 3 | 1 |
| First pass | 1.3953 µs | 3,016 B | 1 | 0 |
| Snapshot reuse and background polling (`e0012a1`) | 0.25095 µs | 24 B | 1 | 0 |
| Final | 0.25125 µs | 24 B | 1 | 0 |

All rows measure steady input with unchanged control values and meter levels. A separate test changed mock HID input in an offscreen WPF window, checked the number of lit segments in the drawing, hid the window, and restored it with updated levels. The drawing changed from 9 to 13 lit segments, then showed 6 after restore. No meter pushes occurred while hidden.

## Mock hardware — focused comparisons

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

The original run at `7aa5ebe` passed 354 offline tests. After the test update at `5b120fb`, all 365 tests passed on Windows with no filter, including the real 24/26 device and the Node client test. The Node test uses an isolated WPF fixture. Run from the repository root on Windows with the .NET 9 SDK, Node.js and a connected E2x2 OTG.

```powershell
$env:TOPPING_LIVE_SMOKE = '1'
$env:TOPPING_STREAMDECK_NODE_TEST = '1'
dotnet test app/ToppingEnhanced.sln -c Release -warnaserror
```
