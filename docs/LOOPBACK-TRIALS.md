# Concurrent ASIO, WASAPI and OBS tests

## Scope

The Windows test host used the TOPPING E2x2 OTG at its existing 44.1 kHz and 512-frame ASIO setting. There was no CPU or GPU load generator, external broadcast, microphone recording or desktop capture. OBS Studio 33.0.3 ran in a separate [portable configuration](https://obsproject.com/kb/portable-mode) with a black scene, three individual audio inputs and three separate stereo PCM s16le tracks. No Stream Mix was involved.

A test client sent a different continuous tone on each of six channels at approximately −55 dBFS. The driver mixer temporarily isolated the three recording pairs from the physical inputs and fed them these signals. The test checked the matrix before opening capture and restored it after testing. This exercised the actual Windows recording endpoints and driver mixer. It bypassed the physical device's playback-to-loopback taps, whose current source selections could not be confirmed.

| Windows input | Source | Left / right frequency |
| --- | --- | ---: |
| Loopback 1+2 · rec/sd3 | TOPPING ASIO virtual 19/20 | 367 / 439 Hz |
| Loopback 3+4 · rec/sd4 | WASAPI virtual 21/22 | 691 / 773 Hz |
| Loopback 5+6 · rec/sd5 | WASAPI virtual 23/24 | 1103 / 1259 Hz |

Cantabile was started with a separate configuration and automatic engine startup disabled. Initial setup required interaction, so it was closed without starting the engine. The ASIO client exercised the actual driver. The user's Cantabile project, plugin chain and game were outside the test.

## Independent observer

| Run | Duration | ASIO callbacks | Frame gaps or repeats | Waveform / phase errors |
| --- | ---: | ---: | ---: | ---: |
| Independent capture only | 125 s | 10,768 | 0 | 0 |
| OBS plus independent capture | 125 s | 10,769 | 0 | 0 |
| OBS, read-only mixer diagnostics and independent capture | 150 s | 12,922 | 0 | 0 |

No ASIO errors, capture discontinuities or clipping were observed in these runs. Timestamp spacing errors reached 10.409 ms without corresponding waveform damage. A timestamp anomaly by itself is insufficient evidence of an audible glitch.

The separate test harness checked the synthetic waveforms. With its 0.00014 residual threshold, offline fault injection found a −80 dBFS click and 32-frame mute on all six channels and missed a −86 dBFS click on all six. It flagged a one-frame deletion or repeat immediately on three channels and measured the correct cumulative phase shift on all six. None of the six clean signals triggered a false positive. These checks apply to the known test tones. The real-time mixer diagnostic does not analyze samples.

## OBS recordings with device timestamps enabled

All three sources used device timing with dynamic buffering and a 1,044 ms maximum. The two recordings used different mixer states.

| Mixer | MKV duration | Common silence onset | Zero frames per track | Split across packets |
| --- | ---: | ---: | ---: | ---: |
| Closed | 121.812 s | 87.347098 s | 1,024 | 281 + 743 |
| Read-only, diagnostics on | 146.727 s | 70.261406 s | 1,024 | 96 + 928 |

FFmpeg packet extraction and independent EBML parsing gave identical hashes for each track. The original packet payloads contained exact zeros on all six channels. Packet timestamps were continuous. Removing the 1,024-frame silent interval restored the original periodic signal bit for bit. The record is consistent with inserting silence, as opposed to simply muting 1,024 frames of a progressing signal. OBS logged no coincident restart, delay or buffer increase. No sample-rate conversion was used in this comparison.

The interval containing the second incident had 44,100 frames per diagnostic input, no position gaps, clock jumps or discontinuities and a maximum reported timestamp spacing error of 0.402 ms. For the first recording, capture did not retain the absolute time of each callback, limiting precise alignment. The independent capture had no signal break across the entire run.

At 44.1 kHz, 1,024 frames last 23.220 ms. This agrees with [the OBS 33.0.3 audio block size](https://github.com/obsproject/obs-studio/blob/33.0.3/libobs/media-io/audio-io.h#L28). The block size does not identify the failing component. The two runs establish that the mixer application need not be running for this signature to occur.

## Same recordings with device timestamps disabled

Both trials used the same dynamic buffer limit, three audio sources, separate track masks 1, 2 and 4, and monitoring off. The OBS log and saved settings confirmed that all three sources had device timestamps disabled. Each run had a simultaneous independent capture.

| Mixer | MKV duration | Common silence onset | Zero frames per track | Independent capture |
| --- | ---: | ---: | ---: | --- |
| Closed | 122.300 s | None | 0 | 125 s, 10,769 ASIO callbacks |
| Read-only, diagnostics on | 146.564 s | 49.123 s | 1,024 | 150 s, 12,922 ASIO callbacks |

The second recording contained 440 and 584 consecutive zero frames across a packet boundary on every track. Both extraction methods agreed. Timestamps were continuous and removing the zero run restored the expected waveform. In the corresponding diagnostic interval all three inputs had no position gaps, discontinuities or clock jumps. Maximum clock spacing error in the interval was 0.070 ms. OBS logged no corresponding buffer increase or restart. The two independent captures had no frame gaps, repeats, waveform or phase errors, underruns or ASIO errors. Their largest timestamp spacing errors across the full runs were 10.297 and 10.368 ms.

The [offline checker](LOOPBACK-DIAGNOSTICS.md#check-an-obs-recording-offline) identified the same three events and the one clean recording from the four sets of raw PCM buffers extracted on Windows. The Windows host used Node.js 20 and the EBML extractor because the FFmpeg command-line programs were unavailable. The CLI was separately tested with Node.js 24 and a synthetic three-track MKV on macOS.

## Conclusions and limits

The shared silence reproduced with device timestamps enabled and disabled, with the mixer closed and with diagnostics active. Turning off device timestamps did not eliminate the event. Two trials per setting cannot establish an effect on frequency. The recordings point to a common stage on the OBS side, including its own capture clients, timing, mixing or recording. No test isolated an exact code path or ruled out a driver interaction. No test established that this was the same problem viewers heard during live games.

The test host returned to 44.1 kHz, 512 frames and metering off. The 1,848 routing entries, 44 gains and Windows default roles matched their original hashes. Both temporary OBS and Cantabile sessions exited. Only test signals were recorded.

## Mixer diagnostics verification

The Windows Release build passed 372 tests with live smoke and Node checks enabled, plus the latency probe self-test. Testing covered start, mark, stop and save, restart, app exit during capture, and concurrent OBS capture. Only rec/sd3 through rec/sd5 appeared in the 15-column CSV.

One short 15-second comparison observed 190,226 B/s of process allocations when disabled and 194,467 B/s when enabled. Process CPU time was 2.083 and 4.167 ms/s respectively. The interval and timer resolution do not support a precise CPU overhead estimate. Diagnostics are off by default.
