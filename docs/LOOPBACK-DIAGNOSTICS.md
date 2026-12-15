# Individual hardware loopback diagnostics

Use this mode when viewers hear a pop but local monitoring sounds clean. Leave the separate OBS sources and broadcast tracks in place. The diagnostic session neither combines sources nor routes audio. It starts only on request, does not persist across restarts, and requires no administrator access.

## Run during a session

In **Settings → Hardware loopback diagnostics** select **Start diagnostics**. After confirmation the app opens one additional event-driven WASAPI shared client per active TOPPING hardware loopback. Exclusive access by another application, a disabled device, privacy settings or an unsupported format may limit availability. The app skips disabled endpoints and stops on an open or read error. It does not switch to another input or change Windows settings. A disconnect requires a new diagnostic session.

Use **Mark an audio issue** when a listener reports trouble. Ask which sources sounded distorted and whether other listeners heard the same thing. Record the approximate broadcast time too. The button marks the local observation time and viewer feedback can lag the actual problem. Multiple clicks within a reporting interval keep the last mark.

Use **Stop and save → Open log folder**. The directory is `%LOCALAPPDATA%\topping-enhanced\diagnostics`. Each session creates a separate `loopback-*.csv`. Logging continues when hidden in the tray. Quitting or reaching four hours stops capture and flushes the log. Sessions leave their CSVs on the local computer.

## What is measured

The observer discards the data pointer returned by WASAPI. It reads frame counts, positions, timestamps and flags and writes statistics from a separate background task. It never reads sample values or stores audio. There is no microphone, virtual capture, Stream Mix or desktop fallback. The hardware loopbacks themselves may be carrying microphone audio through your existing routes. The operating system may indicate active recording while the shared clients are open.

Each row covers roughly one second for one source. The final interval can be shorter.

| CSV field | Meaning |
| --- | --- |
| `utc_end`, `profile`, `rate_hz` | UTC interval end, capture profile and mix rate. Profiles `rec/sd3`, `rec/sd4`, `rec/sd5` correspond to Loopback 1+2, 3+4 and 5+6. |
| `packets`, `frames` | Packets and frames received, including silent packets. A row with no packets indicates a delivery stall during that interval. |
| `position_forward_frames`, `position_backward_frames` | Size of reported frame position jumps versus the next expected position. A device reset can also cause a jump. |
| `discontinuities` | Capture discontinuity flags after the opening packet. |
| `invalid_timestamps`, `clock_jumps`, `max_clock_error_ms` | Invalid or absent timestamps, spacing errors of at least 1 ms, and maximum absolute spacing error. A bad timestamp resets the comparison baseline. |
| `max_delivery_gap_ms` | Longest gap seen by the observer between calls to retrieve packets. Scheduling the observer late can increase this value. |
| `first_issue_utc` | First observed frame position, discontinuity or clock issue in this interval. |
| `max_exchange_ms` | Slowest completed mixer update across the interval, including worker scheduling and UI work. This is shared across the rows for that interval. |
| `mark_utc` | Most recent manual mark during that interval. |

### Find intervals of interest in PowerShell

Run after stopping. The example reads only the newest log and prints flagged intervals. To focus on a viewer report, inspect earlier rows too.

```powershell
$log = Get-ChildItem "$env:LOCALAPPDATA\topping-enhanced\diagnostics" -Filter 'loopback-*.csv' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$rows = Import-Csv -LiteralPath $log.FullName
$rows | Where-Object {
    $_.mark_utc -or $_.first_issue_utc -or [int]$_.packets -eq 0
} | Format-Table utc_end,profile,position_forward_frames,position_backward_frames,discontinuities,clock_jumps,mark_utc
```

## Interpret conservatively

- Check the three rows around a mark together. Shared position gaps or discontinuities warrant comparison with driver and system scheduling traces. A repeated problem on only one input suggests investigating that source first.
- Clock jumps alone cannot establish a click, missing samples or an OBS fault. Compare with frame positions, the OBS log and the separate audio tracks at the same time. Convert UTC to the time zone used by each log.
- Clean rows do not rule out clipping, distortion already present in the audio, an ASIO processing overrun upstream, or a problem downstream of this separate client. The mixer does not read Cantabile's plugin timings, OBS buffers or the viewer's stream.
- For a controlled test, use a known synthetic signal and examine the recorded waveforms. Do not play test tones during a broadcast.

## Check an OBS recording offline

In the [three-track test](LOOPBACK-TRIALS.md), OBS recordings contained simultaneous silent intervals while the independent inputs stayed clean. For a separate offline check, the repository includes a small Node.js utility. It requires Node.js 24 and the `ffmpeg` and `ffprobe` command-line tools on PATH. The mixer itself does not need these tools.

Use a local Matroska recording with two or more separately recorded stereo PCM signed 16-bit little-endian tracks, all starting together at the same sample rate. For a controlled test, keep a different continuous signal on each track. Run from the repository root.

```powershell
node scripts/check-obs-pcm.mjs recording.mkv
# If the file also contains a mix, select only the desired container stream indexes.
node scripts/check-obs-pcm.mjs recording.mkv 1 2 3
```

The script reads one track at a time without decoding, resampling or writing extracted audio. It reports interior runs of at least 32 consecutive all-zero stereo frames that have **exactly the same frame index and length on every selected track**. It excludes leading and trailing padding. Positions are relative to each track's first PCM frame. The check compares payloads in order and does not check container timestamp continuity. A gap in a timestamp alone will not appear.

An intentional simultaneous mute can also produce this pattern. Real speech, noise processing or a silent source can mask a common boundary. A negative result does not rule out distortion. Lossy recordings such as AAC are unsuitable for this exact-zero test, even if later converted to PCM.
