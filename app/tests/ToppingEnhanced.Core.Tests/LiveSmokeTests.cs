using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace ToppingEnhanced.Core.Tests;

public sealed class LiveSmokeAttribute : FactAttribute
{
    public LiveSmokeAttribute()
    {
        if (Environment.GetEnvironmentVariable("TOPPING_LIVE_SMOKE") != "1")
            Skip = "Set TOPPING_LIVE_SMOKE=1 to run the read-only DSP and HID check.";
    }
}

public sealed class LiveSmokeTests(ITestOutputHelper output)
{
    // Match the stereo pools accepted by Get-VirtualPoolLayout in deployment.ps1.
    // Detect() alone deliberately tolerates incomplete or oversized driver reports.
    internal static bool SupportedPool(int inputs, int outputs) =>
        inputs % 2 == 0 && VirtualChannels.ValidCount(inputs / 2) &&
        (outputs == inputs || VirtualChannels.HasStreamMix(inputs, outputs));

    [LiveSmoke]
    public async Task LiveSmoke()
    {
        using var native = new LiveTusbMixerBackend(readOnly: true);
        using var driver = new ReadOnlyMixer(native);
        Assert.Equal(2UL, driver.ProtocolVersion);
        var counts = driver.Counts;
        Assert.Equal((8, 10, 8, 10), (counts.DevOut, counts.DevIn, counts.AppIn, counts.AppOut));
        Assert.True(SupportedPool(counts.VirtIn, counts.VirtOut), $"Unsupported virtual pool: {counts}");
        var routing = new PlaybackRouting(driver);
        Assert.Equal(counts.VirtIn / 2, routing.PairCount);
        Assert.Equal(counts.VirtOut > counts.VirtIn, routing.StreamMixAvailable);
        var state = routing.Read(PlaybackState.Starter(routing.PairCount));
        var enabled = driver.ReadMetering();
        var level = routing.ReadMeters();
        // The write-counting wrapper uses the generic path. Exercise the native
        // read-only query twice as well, including reuse of the response buffer.
        var direct = new PlaybackRouting(native);
        for (int i = 0; i < 2; i++)
        {
            var frame = direct.ReadMeters();
            Assert.Equal(routing.PairCount, frame.Channels.Length);
            Assert.Equal(routing.PairCount, frame.Loopbacks.Length);
            Assert.Equal(PlaybackState.BusCount, frame.Buses.Length);
            Assert.Equal(level.StreamMix is not null, frame.StreamMix is not null);
        }
        var map = routing.ReadMap();
        output.WriteLine($"{driver.InstanceId} / API {driver.DriverVersion} / protocol {driver.ProtocolVersion} / {driver.Counts}");
        output.WriteLine($"ID 200: bus assignments {string.Join(", ", state.Channels.Select(c => c.Bus + 1))}; {map.Length} nonzero routes.");
        output.WriteLine($"ID 200: Playback 7/8 AppIn 6/7 diagonal weights: {string.Join(", ", driver.ReadRoutes(PlaybackRouting.Passthrough(3)).Select(gain => $"0x{gain:X8}"))}.");
        output.WriteLine($"ID 201: {string.Join(", ", state.Masters.Select(m => $"{DecibelDisplay.FormatDb(m.Db, m.Off)} (muted {m.Muted})"))}");
        output.WriteLine($"ID 300 enabled: {enabled}; ID 301 accepted; Playback 1/2: {level.Buses[0]}.");

        var hid = new ReadOnlyHid(new Win32HidTransport(readOnly: true));
        var hardwareDriver = new TusbHardwareDriver();
        await using var hardware = new ToppingE2x2OtgHardwareBackend(hid, hardwareDriver, readOnly: true);
        await hardware.RefreshAsync();
        Assert.Equal(2UL, driver.ProtocolVersion);
        Assert.Equal(enabled, driver.ReadMetering());
        var start = hardware.Read();
        Assert.True(start.Connected);
        Assert.False(start.Armed);
        Assert.Equal(driver.InstanceId, start.Driver.InstanceId, ignoreCase: true);
        await Task.Delay(2000);
        var end = hardware.Read();
        Assert.True(end.Connected);
        Assert.False(end.Armed);
        Assert.Equal(enabled, driver.ReadMetering());
        output.WriteLine($"HID path: {end.DevicePath}; sample rate {end.Driver.SampleRate}, ASIO buffer {end.Driver.BufferSize}.");
        output.WriteLine($"Passive HID reports: {hid.Reports}; valid framed reports: {hid.Framed}; fresh meter selectors: {end.Meters.Count}.");
        Assert.Equal(0, hid.Writes);
        Assert.Equal(0, driver.Writes);
        output.WriteLine("HID writes: 0; DSP writes: 0.");
    }

    [LiveSmoke]
    public async Task NativeReaderCancelsDuringStartupAndReopensForReports()
    {
        // A decorator selects the generic transport path. Exercise the same direct
        // connection as the desktop app, including shutdown before the first read.
        foreach (bool waitForInput in new[] { false, true, false, true })
        {
            var hid = new Win32HidTransport(readOnly: true);
            var hardware = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), readOnly: true);
            try
            {
                if (!waitForInput) continue;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                while (hardware.Read() is { Connected: true, Meters.Count: 0 })
                    await Task.Delay(10, timeout.Token);
                var state = hardware.Read();
                Assert.True(state.Connected);
                Assert.False(state.Armed);
                Assert.NotEmpty(state.Meters);
            }
            finally
            {
                await hardware.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                // Disposal must await the inner reader task, including asynchronous cleanup.
                Assert.False(hardware.Read().Connected);
            }
        }
    }

    private sealed class ReadOnlyHid(IHidTransport transport) : IHidTransport
    {
        private int reports, framed;
        public int Reports => Volatile.Read(ref reports);
        public int Framed => Volatile.Read(ref framed);
        public int Writes { get; private set; }
        public string DevicePath => transport.DevicePath;
        public async ValueTask<int> ReadAsync(Memory<byte> report, CancellationToken cancellationToken)
        {
            int bytes = await transport.ReadAsync(report, cancellationToken);
            if (bytes > 0) Interlocked.Increment(ref reports);
            if (E2x2OtgHidProtocol.TryDecode(report.Span[..bytes], out _)) Interlocked.Increment(ref framed);
            return bytes;
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken)
        {
            Writes++;
            throw new InvalidOperationException("The live probe rejects HID writes.");
        }
        public ValueTask DisposeAsync() => transport.DisposeAsync();
    }

    private sealed class ReadOnlyMixer(IMixerBackend backend) : IMixerBackend
    {
        public int Writes { get; private set; }
        public string InstanceId => backend.InstanceId;
        public string DriverVersion => backend.DriverVersion;
        public ulong ProtocolVersion => backend.ProtocolVersion;
        public MixerCounts Counts => backend.Counts;
        public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes) => backend.ReadRoutes(routes);
        public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs) => backend.ReadOutputs(outputs);
        public bool ReadMetering() => backend.ReadMetering();
        public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses) => backend.ReadMeters(addresses);
        public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains) => Reject();
        public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains) => Reject();
        public void SetMetering(bool enabled) => Reject();
        public void Dispose() { }
        private void Reject()
        {
            Writes++;
            throw new InvalidOperationException("The live probe rejects DSP writes.");
        }
    }
}

public sealed class LivePoolTests
{
    [Theory]
    [InlineData(2, 2, true)]
    [InlineData(12, 12, true)]
    [InlineData(24, 24, true)]
    [InlineData(24, 26, true)]
    [InlineData(0, 0, false)]
    [InlineData(11, 11, false)]
    [InlineData(12, 14, false)]
    [InlineData(24, 22, false)]
    [InlineData(24, 25, false)]
    [InlineData(26, 26, false)]
    public void OnlySupportedStereoPoolsPass(int inputs, int outputs, bool expected) =>
        Assert.Equal(expected, LiveSmokeTests.SupportedPool(inputs, outputs));
}
