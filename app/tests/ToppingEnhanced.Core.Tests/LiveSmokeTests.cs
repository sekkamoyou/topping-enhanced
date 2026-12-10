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
    [LiveSmoke]
    public async Task LiveSmoke()
    {
        using var native = new LiveTusbMixerBackend(readOnly: true);
        using var driver = new ReadOnlyMixer(native);
        Assert.Equal(2UL, driver.ProtocolVersion);
        Assert.Equal(new MixerCounts(8, 10, 8, 10, 12, 12), driver.Counts);
        var routing = new PlaybackRouting(driver);
        var state = routing.Read(PlaybackState.Starter());
        var enabled = driver.ReadMetering();
        var level = routing.ReadMeters();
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
