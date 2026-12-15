using System.Diagnostics;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Endpoints;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class LoopbackDiagnosticsTests
{
    [Fact]
    public void NormalPacketsKeepContinuityAcrossIntervalsAndIgnoreStartupFlag()
    {
        var observer = new LoopbackCounters(44100);
        long tick = Stopwatch.GetTimestamp();
        observer.Add(441, 1, 0, 100000, tick);
        Assert.Equal(0, observer.Take().Discontinuities);
        observer.Add(441, 2, 441, 200000, tick + Stopwatch.Frequency / 100);
        var result = observer.Take();
        Assert.Equal(1, result.Packets);
        Assert.Equal(441, result.Frames);
        Assert.Null(result.FirstIssueUtc);
        Assert.Equal(10, result.MaxDeliveryGapMs, 3);
        Assert.Equal(0, observer.Take().Packets);
    }

    [Fact]
    public void FramePositionAndClockJumpsRemainIndependent()
    {
        var observer = new LoopbackCounters(48000);
        observer.Add(480, 0, 0, 200000, 0);
        observer.Take();
        observer.Add(480, 1, 500, 300000, 1);
        observer.Add(480, 0, 960, 400000, 2);
        var frames = observer.Take();
        Assert.Equal(1, frames.Discontinuities);
        Assert.Equal(20, frames.Skipped);
        Assert.Equal(20, frames.Repeated);
        Assert.Equal(0, frames.ClockJumps);
        observer.Add(480, 0, 1440, 399000, 3);
        var clock = observer.Take();
        Assert.Equal(1, clock.ClockJumps);
        Assert.Equal(10.1, clock.MaxClockErrorMs, 3);
        Assert.Equal(0, clock.Skipped + clock.Repeated);
        Assert.NotNull(clock.FirstIssueUtc);
    }

    [Fact]
    public void TimestampErrorsDoNotInventLostFrames()
    {
        var observer = new LoopbackCounters(48000);
        observer.Add(480, 0, 0, 100000, 0);
        observer.Add(480, 4, 9000, 800000, 1);
        observer.Add(480, 0, 10000, 300000, 2);
        var result = observer.Take();
        Assert.Equal(1, result.InvalidTimes);
        Assert.Equal(0, result.ClockJumps);
        Assert.Equal(0, result.Skipped + result.Repeated);
    }

    [Fact]
    public async Task CancellationBeforeStartingDoesNotOpenInputsOrCreateLog()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new LoopbackDiagnostics().RunAsync(path, new CancellationToken(true), () => Assert.Fail("Unexpected capture.")));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void OnlyActiveHardwareLoopbacksOnOneDeviceAreEligible()
    {
        static VirtualEndpointState Input(int profile, string unit = "UNIT")
        {
            const string id = "{0.0.1.00000000}.{11111111-1111-4111-8111-111111111111}";
            string instance = @"{1}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\" + unit;
            string pin = @"{2}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#" + unit +
                @"#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\pcm_in_01_" +
                (profile <= 5 ? $"c_{(profile - 1) * 2:00}" : $"v_{(profile - 6) * 2:00}") + $"_sd{profile}_44100";
            var endpoint = new AudioEndpoint(id, "Renamed", null, null, null, instance, pin);
            Assert.Equal(new EndpointKey(AudioFlow.Capture, profile), endpoint.Key);
            return new(endpoint, EndpointState.Active);
        }
        var disabled = Input(4) with { State = EndpointState.Disabled };
        var selected = LoopbackDiagnostics.SelectInputs([Input(5), Input(1), Input(2), disabled, Input(3), Input(6), Input(18)]);
        Assert.Equal(new[] { "rec/sd3", "rec/sd5" }, selected.Select(e => e.Key!.Value.StorageKey));
        Assert.Throws<InvalidOperationException>(() => LoopbackDiagnostics.SelectInputs([Input(1), disabled]));
        Assert.Throws<InvalidOperationException>(() => LoopbackDiagnostics.SelectInputs([Input(3), Input(3)]));
        Assert.Throws<InvalidOperationException>(() => LoopbackDiagnostics.SelectInputs([Input(3), Input(4, "OTHER")]));
    }
}
