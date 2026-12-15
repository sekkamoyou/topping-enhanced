# Measuring playback latency on the E2x2 OTG

The probe is a standalone Windows x64 .NET 9 console tool. It uses the mixer's endpoint matcher to resolve TOPPING profile keys even when a device was renamed. It does not install a driver, change the default device, enable inputs, set ASIO buffers or edit the DSP matrix.

## Build and inspect

Run from the repository root in PowerShell.

```powershell
dotnet build app/tools/LatencyProbe -c Release -warnaserror
$probe = 'app/tools/LatencyProbe/bin/Release/net9.0-windows/LatencyProbe.dll'
dotnet $probe self-test
dotnet $probe list
```

The offline self-test checks known delays, signal inversion, silence, ambiguous matches and timestamp gaps at 44.1, 48 and 96 kHz. The inventory queries each render endpoint. Periods and buffer capacities are in frames. Multiply a period by 1,000 and divide by the reported sample rate for milliseconds. A driver can accept its minimum period even when it equals the default.

## Compare routes

Use an idle, isolated output at low volume. The following commands **play short audible markers**. Check the routing in the mixer before running them. The probe assumes you have selected the same bus and capture tap for both routes. It cannot identify external wiring, other listeners or a live broadcast. It records no audio files.

| Argument | Meaning |
| --- | --- |
| `plb/sd1` … `plb/sd4` | Direct Playback pairs 1/2 through 7/8 |
| `plb/sd5` … `plb/sd16` | Virtual playback pairs 1/2 through 23/24 |
| `endpoint` | WASAPI render loopback for that endpoint, upstream of driver mixing |
| `rec/sd3` … `rec/sd5` | Hardware Loopback 1+2, 3+4 or 5+6, subject to the device's tap selection |
| `rec/sd6` … `rec/sd17` | Ordinary virtual captures, only if already enabled and routed |
| `default` | Standard shared-mode event-driven writer |
| `min` or frame count | Start a separate silent shared stream requesting this period, then use the same standard writer |
| Last argument | 1 to 300 markers spaced 200 ms apart |

For example, if Playback 1/2 and virtual 23/24 both feed the bus captured by Loopback 1+2, first confirm a clean match with a short run on each. Measure in both orders to reduce drift.

```powershell
dotnet $probe measure plb/sd1 rec/sd3 default 5
dotnet $probe measure plb/sd16 rec/sd3 default 5
foreach ($case in 'A','B','C','C','B','A') {
    $play = if ($case -eq 'A') { 'plb/sd1' } else { 'plb/sd16' }
    $period = if ($case -eq 'C') { 'min' } else { 'default' }
    dotnet $probe measure $play rec/sd3 $period 60
    if ($LASTEXITCODE -eq 2) { Write-Warning "Inspect missing or suspect markers in $case" }
    elseif ($LASTEXITCODE) { throw "Probe failed in $case" }
}
```

## Interpret the output

- Each trial measures from just before the writer submits the first marker frame to the matching frame in the capture stream. The probe uses [WASAPI packet timestamps](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) plus the sample offset. A 127-frame deterministic pattern peaks at about −54 dBFS. It is sent on both channels and detected on the left. The search covers the first 120 ms.
- Compare the actual engine period at both ends of the run with the requested value. The writer fills all available space at each callback. A game's own queue depth and scheduling can differ. Event intervals describe writer wakeups. An empty buffer observation alone does not prove an audible dropout.
- Percentiles use nearest rank on matched markers. Compare B with A on a **common downstream tap** to estimate the extra delay of virtual routing. Compare C with B to test the helper. Comparing two separate `endpoint` runs cannot establish DSP delay.
- The measured interval excludes input handling and game logic. Internal loopback also excludes the final analog output. A measurement through an external cable would include the return path and would require separate calibration to establish one-way analog latency.

### Capture quality

The device can report a packet timestamp slightly earlier than the preceding packet's extrapolated last sample. In one preliminary run the overlap reached 10.17 ms. The detector finds markers in frame order, uses the original timestamp of the packet containing the onset, and rejects matches across a reported discontinuity, a missing packet or a device position gap.

The JSON includes all matched delays in `samples`, with null for failed matches. The probe marks both neighboring packets when their start times differ from the expected spacing by at least 1 ms, the clock reverses, or there is a stream gap. A marker touching either packet sets its `suspect` flag. The `stable*` statistics exclude these samples. The 1 ms threshold is a diagnostic filter, not a bound on timestamp accuracy. Report both the full and filtered results. Exit 2 means at least one marker is missing or suspect. Exit 1 indicates a command or device error.

## E2x2 OTG results

### Shared-mode period request

The Windows host used TOPPING API 5.74.0.0 and started at 44,100 Hz with a preferred ASIO buffer of 512 frames. All four physical and twelve virtual playback endpoints exposed stereo float32. The default, minimum, fundamental, maximum and current periods were all 441 frames (10 ms). The [shared-mode API](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient3-initializesharedaudiostream) only accepts supported multiples in the reported range.

A separate two-client test on idle virtual 23/24 measured each state for about two seconds after 300 ms of settling. Both streams had 970 frames of buffer capacity. The minimum-period request succeeded in either start order.

| Ordinary writer | Mean event interval | p95 |
| --- | ---: | ---: |
| Alone | 10.0037 ms | 10.0185 ms |
| Helper started second | 10.0003 ms | 10.0207 ms |
| After helper exit | 10.0002 ms | 10.0149 ms |
| Helper started first | 10.0002 ms | 10.0143 ms |

Every active-period query still returned 441 frames. The mixer therefore keeps its existing control-only design. An always-on silent stream would add work without shortening this device's observed shared-mode period.

### Common driver mixer output

Probe revision `74f481c` used shared playback and a single internal recording pair on the E2x2 OTG. A separate test harness backed up the matrix, isolated the unused non-default `rec/sd3` pair (AppOut 4/5, zero based), and verified that its only four incoming connections were the left and right channels of Playback 1/2 and virtual 23/24. The probe never changed routing itself. This compares the two sources through the driver matrix. It excludes the USB playback bus, headphone output and physical input. The measurement includes the writer queue and internal recording path.

The order was A, B, C, C, B, A with 60 markers per run. Durations are milliseconds. The tables show the filtered percentiles. Every marker was detected.

| Source | Retained / sent | Median | p95 | p99 |
| --- | ---: | ---: | ---: | ---: |
| A · Playback 1/2 | 119/120 | 34.818 | 34.835 | 34.865 |
| B · Virtual 23/24 | 120/120 | 34.819 | 34.842 | 35.784 |
| C · Virtual 23/24 with minimum-period helper | 120/120 | 34.829 | 34.841 | 34.844 |

One marker on A touched a suspect boundary. Including it changes only A's rounded p95 to 34.833 ms. The largest packet boundary error was 10.353 ms. The median difference B minus A was 0.001 ms. This does not establish microsecond accuracy. The higher p99 on B did not repeat under load. Differences between independent percentiles are not percentiles of paired extra delay.

### Load on the same driver output

Each run used 300 markers over 60 seconds. Below-normal priority CPU workers used 22 of 32 logical processors for high load and 4 for light load. System CPU time was measured with GetSystemTimes. These synthetic runs do not cover a real game, GPU contention or a long session.

| Source | CPU | Retained / sent | Median ms | p95 ms | p99 ms | All-marker p99 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| A · High load | 70.28% | 299/300 | 34.817 | 34.833 | 35.777 | 35.777 |
| B · High load | 70.22% | 299/300 | 34.842 | 34.860 | 34.878 | 34.874 |
| B · Light load | 14.05% | 299/300 | 34.840 | 34.859 | 34.867 | 34.866 |
| C · Light load | 14.27% | 300/300 | 34.830 | 34.955 | 34.995 | 34.995 |

All-marker medians and p95 values round to the same values as above. The largest boundary error under load was 10.256 ms. All 1,560 common-path markers were detected and 1,556 passed the timing filter. No capture discontinuity, frame position gap, invalid timestamp flag or empty render buffer was observed. The high-load median difference B minus A was 0.025 ms. The runs show no consistent material extra median delay through this matrix. They cannot establish a worst-case bound or a 5 ms game-to-headphone delay.

### Separate render endpoints and buffer sweep

With WASAPI loopback on each source's own render endpoint, 120/120 markers per condition passed the timing filter. Medians were 33.427 ms (A), 31.967 ms (B) and 31.967 ms (C). The apparent advantage of virtual playback disappeared at the common driver output. An independent high-load virtual endpoint run flagged a 42.113 ms sample. The [earlier marker test](PERFORMANCE.md#marker-timing) used a different writer and reference point. Its times are not a baseline for this probe.

The driver read back each preferred ASIO setting below at 44.1 kHz. Each cell is a median of six markers using endpoint loopback. All 60 markers passed. All 80 period queries across 16 render endpoints and five settings still reported 441 frames, including the minimum. This tests Windows shared playback, not ASIO client performance.

| Preferred ASIO frames | Playback 1/2 ms | Virtual 23/24 ms |
| ---: | ---: | ---: |
| 512 | 33.419 | 31.970 |
| 256 | 33.421 | 31.978 |
| 128 | 33.423 | 31.969 |
| 64 | 33.420 | 31.964 |
| 32 | 33.420 | 31.973 |

The 48 kHz transition caused a Windows default-device lookup failure (`0x80070490`). On retry the driver reported 48 kHz but the default endpoint identities still differed after 17 seconds. The run restored the original configuration without playing markers at 48 kHz. No 96 kHz transition was attempted. With the device at 44.1 kHz, read-only 48/96 kHz format queries returned `0x88890008` in both ordinary and RAW mode. RAW at 44.1 kHz returned 441 frames. These checks do not establish performance at other device rates.

Final verification matched the original 44.1 kHz / 512 frames, all 1,848 matrix routes, 44 output gains and six Windows default-device roles. No test audio sessions remained. The existing mixer settings and playback behavior were retained.
