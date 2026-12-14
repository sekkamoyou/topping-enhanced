using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class StreamDeckTests
{
    [Theory]
    [InlineData("""{"v":1,"id":"turn-1","op":"adjust","target":"output:0:l","value":5}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"set","target":"hwloop:2:r","value":-12}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"mute","target":"virtual:11","value":true}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"gate","target":"gate:aux","value":false}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"hide"}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"show"}""", null)]
    [InlineData("""{"v":1,"id":"turn-1","op":"snapshot"}""", null)]
    [InlineData("""{"v":2,"id":"turn-1","op":"show"}""", "invalid_version")]
    [InlineData("""{"v":1,"id":"turn-1","op":"adjust","target":"virtual:12","value":5}""", "invalid_target")]
    [InlineData("""{"v":1,"id":"turn-1","op":"set","target":"input:1:r","value":-3}""", "invalid_target")]
    [InlineData("""{"v":1,"id":"turn-1","op":"set","target":"bus:03","value":-3}""", "invalid_target")]
    [InlineData("""{"v":1,"id":"turn-1","op":"mute","target":"input:1","value":1}""", "invalid_value")]
    [InlineData("""{"v":1,"id":"turn-1","op":"adjust","target":"bus:0","value":1.25}""", "invalid_value")]
    [InlineData("""{"v":1,"id":"turn-1","op":"adjust","target":"bus:0","value":1000}""", "invalid_value")]
    [InlineData("""{"v":1,"id":"turn-1","op":"toggleMute","target":"bus:0","value":null}""", "invalid_request")]
    [InlineData("""{"v":1,"id":"turn-1","op":"show","target":null}""", "invalid_request")]
    [InlineData("""{"v":1,"id":"turn-1","op":"set","target":"gate:trs","value":0}""", "unsupported")]
    [InlineData("""{"v":1,"id":"turn-1","op":"arm"}""", "unsupported")]
    [InlineData("""{"v":1,"id":"turn-1","op":"show","op":"hide"}""", "invalid_request")]
    public void ValidatesExactCommandFieldsAndTargetRanges(string json, string? error)
    {
        var parsed = StreamDeckProtocol.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Equal("turn-1", parsed.Id);
        if (error is null) Assert.NotNull(parsed.Command);
        else
        {
            Assert.Null(parsed.Command);
            Assert.Equal(error, parsed.Error);
        }
    }

    [Fact]
    public void LegacyFilesDefaultOffAndLocalOptInSurvivesPlaybackChanges()
    {
        var old = JsonSerializer.SerializeToNode(ChannelConfiguration.Default())!.AsObject();
        Assert.True(old.Remove("StreamDeckEnabled"));
        var legacy = old.Deserialize<ChannelConfiguration>()!;
        legacy.Validate();
        Assert.False(legacy.StreamDeckEnabled);
        var preferred = legacy with { StreamDeckEnabled = true };
        var stored = preferred.SaveActivePlayback(legacy.Playback.WithMaster(0, new(-6, false)));
        Assert.True(JsonSerializer.Deserialize<ChannelConfiguration>(JsonSerializer.Serialize(stored))!.StreamDeckEnabled);
    }

    [Fact]
    public void DeckStateReuseChecksBothSidesExpiryNamesLocksAndAvailability()
    {
        var target = new DeckTarget("bus:0", "Mix", true, true).WithMeterPeaks(-10, -20);
        var frame = new DeckSnapshot(true, false, [target]);
        Assert.True(frame.SameState(new(true, false, [target with { }])));
        Assert.False(frame.SameState(frame with { Locked = true }));
        Assert.False(frame.SameState(frame with { Online = false }));
        Assert.False(frame.SameState(frame with { Targets = [target with { Name = "Renamed" }] }));
        Assert.False(frame.SameState(frame with { Targets = [target.WithMeterPeaks(-10, -21)] }));
        Assert.False(frame.SameState(frame with { Targets = [target.WithMeterPeaks()] }));
        var meters = new ToppingEnhanced.Core.Dsp.PlaybackMeters([new(-10, -20)], [], []);
        Assert.True(MainWindow.SameDeckMeters(meters, new([new(-10, -20)], [], [])));
        Assert.False(MainWindow.SameDeckMeters(meters, new([new(-10, -21)], [], [])));
        Assert.False(MainWindow.SameDeckMeters(meters, null));
    }

    [Fact]
    public void MeterFieldsAreAdditiveAndUnknownLevelsRemainUnknown()
    {
        var target = new DeckTarget("output:0", "Main", true, true);
        using var stereo = JsonDocument.Parse(StreamDeckProtocol.Encode(target.WithMeterPeaks(-29, -8)));
        Assert.Equal(-8, stereo.RootElement.GetProperty("peak").GetDouble());
        Assert.Equal(-29, stereo.RootElement.GetProperty("peakL").GetDouble());
        Assert.Equal(-8, stereo.RootElement.GetProperty("peakR").GetDouble());

        using var single = JsonDocument.Parse(StreamDeckProtocol.Encode(target.WithMeterPeaks(double.NaN, -20)));
        Assert.Equal(-20, single.RootElement.GetProperty("peak").GetDouble());
        Assert.False(single.RootElement.TryGetProperty("peakL", out _));
        Assert.Equal(-20, single.RootElement.GetProperty("peakR").GetDouble());

        using var absent = JsonDocument.Parse(StreamDeckProtocol.Encode((target with { Available = false }).WithMeterPeaks(-18, -5)));
        Assert.Equal(JsonValueKind.Null, absent.RootElement.GetProperty("peak").ValueKind);
        Assert.False(absent.RootElement.TryGetProperty("peakL", out _));
        Assert.False(absent.RootElement.TryGetProperty("peakR", out _));
    }

    [Fact]
    public async Task RealPipeSendsInitialSnapshotAndHeartbeatsAndAcceptsFragmentedFrames()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        string name = DeckTestClient.NewPipeName();
        var received = new List<DeckCommand>();
        using var server = new StreamDeckPipe(name,
            _ => Task.FromResult(new DeckSnapshot(true, true,
                [new("virtual:0", "테스트 믹스", true, true, -3, false, false, -60, 12, -14)])),
            (command, _) => { received.Add(command); return Task.FromResult<string?>(null); });
        using var client = await DeckTestClient.OpenAsync(name, timeout.Token);
        var initial = await client.ReadAsync(timeout.Token);
        Assert.Equal(1, initial.GetProperty("v").GetInt32());
        Assert.Equal("state", initial.GetProperty("type").GetString());
        Assert.Equal("테스트 믹스", initial.GetProperty("targets")[0].GetProperty("name").GetString());

        using (var secondTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeckTestClient.OpenAsync(name, secondTimeout.Token));

        await client.SendAsync("""{"v":1,"id":"abc","op":"adj""", timeout.Token);
        await client.SendAsync("ust\",\"target\":\"virtual:0\",\"value\":-1}\n" +
            "{\"v\":1,\"id\":\"refresh\",\"op\":\"snapshot\"}\r\n", timeout.Token);
        Assert.True((await client.ResultAsync("abc", timeout.Token)).GetProperty("ok").GetBoolean());
        Assert.True((await client.ResultAsync("refresh", timeout.Token)).GetProperty("ok").GetBoolean());
        Assert.Single(received);
        Assert.Equal(-1, received[0].Db);
        Assert.Equal(initial.ToString(), (await client.ReadAsync(timeout.Token)).ToString());
        Assert.Equal(initial.ToString(), (await client.ReadAsync(timeout.Token)).ToString());
        server.Dispose();
        await server.Completion.WaitAsync(timeout.Token);
    }

    [Fact]
    public async Task RealPipeCancelsQueuedCommandsAndRecoversFromOversizedFrames()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        string name = DeckTestClient.NewPipeName();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int replayed = 0;
        using var server = new StreamDeckPipe(name, _ => Task.FromResult(new DeckSnapshot(false, true, [])),
            async (command, token) =>
            {
                if (command.Id == "block")
                {
                    started.SetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    finally { canceled.SetResult(); }
                }
                if (command.Id == "stale") Interlocked.Increment(ref replayed);
                return null;
            });
        using (var first = await DeckTestClient.OpenAsync(name, timeout.Token))
        {
            await first.ReadAsync(timeout.Token);
            await first.SendAsync("{\"v\":1,\"id\":\"block\",\"op\":\"show\"}\n{\"v\":1,\"id\":\"stale\",\"op\":\"hide\"}\n",
                timeout.Token);
            await started.Task.WaitAsync(timeout.Token);
        }
        await canceled.Task.WaitAsync(timeout.Token);
        using (var bad = await DeckTestClient.OpenAsync(name, timeout.Token))
        {
            await bad.ReadAsync(timeout.Token);
            await bad.SendAsync(new string('x', StreamDeckProtocol.MaxRequestBytes + 1), timeout.Token);
            await Assert.ThrowsAsync<EndOfStreamException>(() => bad.ReadAsync(timeout.Token));
        }
        using var last = await DeckTestClient.OpenAsync(name, timeout.Token);
        Assert.Equal("state", (await last.ReadAsync(timeout.Token)).GetProperty("type").GetString());
        await last.SendAsync("{\"v\":1,\"id\":\"new\",\"op\":\"hide\"}\n", timeout.Token);
        Assert.True((await last.ResultAsync("new", timeout.Token)).GetProperty("ok").GetBoolean());
        Assert.Equal(0, replayed);
    }
}

internal sealed class DeckTestClient : IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly StreamReader reader;
    private DeckTestClient(NamedPipeClientStream pipe)
    {
        this.pipe = pipe;
        reader = new StreamReader(pipe, new UTF8Encoding(false, true));
    }

    public static string NewPipeName() => $"ToppingEnhanced.StreamDeck.test.{Guid.NewGuid():N}";

    public static async Task<DeckTestClient> OpenAsync(string name, CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(token);
            return new DeckTestClient(pipe);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public Task SendAsync(string frame, CancellationToken token) => pipe.WriteAsync(Encoding.UTF8.GetBytes(frame), token).AsTask();

    public async Task<JsonElement> ReadAsync(CancellationToken token)
    {
        string line = await reader.ReadLineAsync(token) ?? throw new EndOfStreamException();
        using var frame = JsonDocument.Parse(line);
        return frame.RootElement.Clone();
    }

    public async Task<JsonElement> ResultAsync(string id, CancellationToken token)
    {
        while (true)
        {
            var frame = await ReadAsync(token);
            if (frame.GetProperty("type").GetString() == "result" && frame.GetProperty("id").GetString() == id) return frame;
        }
    }

    public async Task<JsonElement> SnapshotAsync(Func<JsonElement, bool> predicate, CancellationToken token)
    {
        while (true)
        {
            var frame = await ReadAsync(token);
            if (frame.GetProperty("type").GetString() == "state" && predicate(frame)) return frame;
        }
    }

    public void Dispose() => reader.Dispose();
}
