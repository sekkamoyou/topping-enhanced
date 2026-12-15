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
    if ($LASTEXITCODE) { throw "Probe failed in $case" }
}
```

## Interpret the output

- Each trial measures from just before the writer submits the first marker frame to the matching frame in the capture stream. The probe uses [WASAPI packet timestamps](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) plus the sample offset. A 127-frame deterministic pattern peaks at about −54 dBFS. It is sent on both channels and detected on the left. The search covers the first 120 ms.
- Compare the actual engine period at both ends of the run with the requested value. The writer fills all available space at each callback. A game's own queue depth and scheduling can differ. Event intervals describe writer wakeups. An empty buffer observation alone does not prove an audible dropout.
- Inspect missing matches, capture discontinuities and invalid timestamps before trusting the distribution. Percentiles use nearest rank on matched markers. Repeat suspect runs. Compare B with A on a **common downstream tap** to estimate the extra delay of virtual routing. Compare C with B to test the helper. Comparing two separate `endpoint` runs cannot establish DSP delay.
- The measured interval excludes input handling and game logic. Internal loopback also excludes the final analog output. A measurement through an external cable would include the return path and would require separate calibration to establish one-way analog latency.
