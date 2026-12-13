using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Dsp;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

internal static class StreamDeckWpfTests
{
    internal static void Verify()
    {
        var frame = new DispatcherFrame();
        Task? run = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            run = VerifyAsync();
            try { await run; }
            catch { /* Reflect the exception back to the STA test. */ }
            finally { frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        run!.GetAwaiter().GetResult();
    }

    private static async Task VerifyAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        var window = new MainWindow(preview: true, previewLanguage: "en", previewPairs: 12);
        using var driver = new DeckMixerFixture { ObservePeaks = true };
        using var replacement = new DeckMixerFixture();
        string pipeName = DeckTestClient.NewPipeName();
        try
        {
            Assert.Throws<InvalidOperationException>(() => window.QaStartStreamDeck(StreamDeckProtocol.PipeName));
            await window.QaConnectStreamDeckDevice(() => driver);
            using var server = window.QaStartStreamDeck(pipeName);
            using (var client = await DeckTestClient.OpenAsync(pipeName, token))
            {
                var first = await client.ReadAsync(token);
                Assert.True(first.GetProperty("online").GetBoolean());
                Assert.True(first.GetProperty("locked").GetBoolean());
                var targets = first.GetProperty("targets").EnumerateArray().ToArray();
                Assert.Equal(targets.Length, targets.Select(item => item.GetProperty("id").GetString()).Distinct().Count());
                Assert.True(Target(first, "virtual:11").GetProperty("available").GetBoolean());
                Assert.True(Target(first, "loopback:0").GetProperty("available").GetBoolean());
                Assert.False(Target(first, "loopback:1").GetProperty("available").GetBoolean());
                Assert.False(Target(first, "stream").GetProperty("available").GetBoolean());
                Assert.False(Target(first, "gate:aux").GetProperty("writable").GetBoolean());

                await window.QaConnectStreamDeckDevice(() => driver);
                await client.SendAsync("{\"v\":1,\"id\":\"force-meters\",\"op\":\"snapshot\"}\n", token);
                var measured = await client.SnapshotAsync(snapshot => Target(snapshot, "bus:0").TryGetProperty("peakL", out _), token);
                foreach (var targetId in new[] { "virtual:0", "loopback:0", "bus:0" })
                    AssertStereo(Target(measured, targetId));
                AssertUnmetered(Target(measured, "loopback:1"));
                var expired = await client.SnapshotAsync(snapshot =>
                    Target(snapshot, "bus:0").GetProperty("peak").ValueKind == JsonValueKind.Null, token);
                AssertUnmetered(Target(expired, "bus:0"));

                await Command("loopback-off", "toggleMute", "loopback:1", error: "unavailable");
                await Command("loopback-on", "toggleMute", "loopback:0");

                var bus = Target(first, "bus:0");
                Assert.Equal(-60, bus.GetProperty("minDb").GetInt32());
                Assert.Equal(12, bus.GetProperty("maxDb").GetInt32());
                await Command("set-bus", "set", "bus:0", ",\"value\":-8");
                Assert.Equal(DspMixerProtocol.DbToGain(-8),
                    driver.ReadOutputs([new(ChannelGroup.Device, 0)])[0]);
                await Command("step-bus", "adjust", "bus:0", ",\"value\":-1");
                await client.SnapshotAsync(state => Target(state, "bus:0").GetProperty("db").GetDouble() == -9, token);
                await Command("mute-bus", "toggleMute", "bus:0");
                Assert.Equal(0u, driver.ReadOutputs([new(ChannelGroup.Device, 0)])[0]);

                window.QaShowStreamMix();
                await window.QaConnectStreamDeckDevice(() => driver);
                var stream = await client.SnapshotAsync(state => Target(state, "stream").GetProperty("available").GetBoolean(), token);
                AssertStereo(Target(stream, "stream"));
                await Command("mute-send", "mute", "send:0", ",\"value\":true");
                var muted = await client.SnapshotAsync(state => Target(state, "send:0").GetProperty("muted").GetBoolean(), token);
                AssertUnmetered(Target(muted, "send:0"));
                window.QaSetSlot(0, false);
                await Command("inactive-send", "toggleMute", "send:0", error: "unavailable");

                await window.QaConnectStreamDeckDevice(() => driver);
                driver.FailNextWrite = true;
                await Command("dies-before-write", "set", "bus:1", ",\"value\":-12", "offline");
                var disconnected = await client.SnapshotAsync(snapshot => !snapshot.GetProperty("online").GetBoolean(), token);
                Assert.False(Target(disconnected, "bus:1").GetProperty("writable").GetBoolean());
                AssertUnmetered(Target(disconnected, "bus:1"));
                await window.QaConnectStreamDeckDevice(() => replacement);
                var reconnected = await client.SnapshotAsync(snapshot => snapshot.GetProperty("online").GetBoolean(), token);
                Assert.Equal(0, Target(reconnected, "bus:1").GetProperty("db").GetDouble());
                AssertUnmetered(Target(reconnected, "bus:1"));

                async Task Command(string id, string op, string target, string value = "", string? error = null)
                {
                    await client.SendAsync($"{{\"v\":1,\"id\":\"{id}\",\"op\":\"{op}\",\"target\":\"{target}\"{value}}}\n", token);
                    var result = await client.ResultAsync(id, token);
                    Assert.Equal(error is null, result.GetProperty("ok").GetBoolean());
                    if (error is not null) Assert.Equal(error, result.GetProperty("error").GetString());
                }
            }
            if (Environment.GetEnvironmentVariable("TOPPING_STREAMDECK_NODE_TEST") == "1")
                await ProbeNodeAsync(pipeName, token);
        }
        finally { window.Close(); }

        var readOnly = new MainWindow(preview: true, readOnly: true, previewLanguage: "ko");
        try
        {
            await readOnly.QaConnectStreamDeckDevice(() => new MockMixerBackend());
            using var server = readOnly.QaStartStreamDeck(pipeName = DeckTestClient.NewPipeName());
            using var client = await DeckTestClient.OpenAsync(pipeName, token);
            Assert.False(Target(await client.ReadAsync(token), "virtual:0").GetProperty("writable").GetBoolean());
            await client.SendAsync("{\"v\":1,\"id\":\"read-only\",\"op\":\"toggleMute\",\"target\":\"bus:0\"}\n", token);
            Assert.Equal("read_only", (await client.ResultAsync("read-only", token)).GetProperty("error").GetString());
        }
        finally { readOnly.Close(); }
        await VerifyPreferenceSaveFailureAsync("en");
        await VerifyPreferenceSaveFailureAsync("ko");
    }

    private static async Task VerifyPreferenceSaveFailureAsync(string language)
    {
        var window = new MainWindow(preview: true, previewLanguage: language);
        string name = DeckTestClient.NewPipeName();
        bool savedEnabled = false;
        bool failSave = true;
        window.QaObserveStreamPersistence(config =>
        {
            if (failSave) throw new IOException("The mock configuration file is unwritable.");
            savedEnabled = config.StreamDeckEnabled;
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            // A failed opt-in leaves both the listener and saved preference off.
            Assert.False(window.QaSetStreamDeckEnabled(true, name));
            Assert.False(savedEnabled);
            using (var cannotConnect = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeckTestClient.OpenAsync(name, cannotConnect.Token));

            failSave = false;
            Assert.True(window.QaSetStreamDeckEnabled(true, name));
            Assert.True(savedEnabled);
            using var client = await DeckTestClient.OpenAsync(name, timeout.Token);
            Assert.Equal("state", (await client.ReadAsync(timeout.Token)).GetProperty("type").GetString());

            failSave = true;
            Assert.False(window.QaSetStreamDeckEnabled(false, name));
            Assert.True(savedEnabled);
            Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(async () =>
            {
                while (true) await client.ReadAsync(timeout.Token);
            }));
            string warning = language == "ko"
                ? "현재 실행 중인 앱에서는 Stream Deck 연동을 껐습니다. 변경 사항을 저장하지 못해 앱을 다시 시작하면 이전 설정에 따라 연동이 켜질 수 있습니다."
                : "Stream Deck integration is off for this session. The app could not save this change. The previous setting may turn it on the next time you start the app.";
            Assert.Equal(warning, window.QaDeviceStatus.Toast);
            Assert.Null(window.QaNoticeDeadline);
            window.QaExpireNotice(long.MaxValue);
            Assert.Equal(warning, window.QaDeviceStatus.Toast);

            failSave = false;
            Assert.False(window.QaSetStreamDeckEnabled(false, name));
            Assert.False(savedEnabled);
            Assert.Empty(window.QaDeviceStatus.Toast);
        }
        finally { window.Close(); }
    }

    private static JsonElement Target(JsonElement state, string id) =>
        state.GetProperty("targets").EnumerateArray().Single(target => target.GetProperty("id").GetString() == id);

    private static void AssertStereo(JsonElement target)
    {
        Assert.Equal(-24.5, target.GetProperty("peakL").GetDouble());
        Assert.Equal(-8.25, target.GetProperty("peakR").GetDouble());
        Assert.Equal(-8.25, target.GetProperty("peak").GetDouble());
    }

    private static void AssertUnmetered(JsonElement target)
    {
        Assert.Equal(JsonValueKind.Null, target.GetProperty("peak").ValueKind);
        Assert.False(target.TryGetProperty("peakL", out _));
        Assert.False(target.TryGetProperty("peakR", out _));
    }

    private static async Task ProbeNodeAsync(string pipeName, CancellationToken token)
    {
        const string source = """
            import { createConnection } from 'node:net';
            import { createInterface } from 'node:readline';
            import assert from 'node:assert/strict';
            const socket = createConnection('\\\\.\\pipe\\' + process.argv[1]);
            const timeout = setTimeout(() => process.exit(2), 8000);
            let sawResult = false;
            let sent = false;
            for await (const line of createInterface({ input: socket })) {
              const frame = JSON.parse(line);
              assert.equal(frame.v, 1);
              if (!sent) {
                assert.equal(frame.type, 'state');
                assert.equal(frame.online, true);
                socket.write(JSON.stringify({v:1, id:'node', op:'set', target:'bus:0', value:-6}) + '\n');
                sent = true;
              } else if (frame.type === 'result') {
                assert.deepEqual(frame, {v:1, type:'result', id:'node', ok:true});
                sawResult = true;
              } else if (sawResult && frame.targets.find(target => target.id === 'bus:0').db === -6) {
                clearTimeout(timeout);
                socket.end();
                break;
              }
            }
            assert.equal(sawResult, true);
            """;
        var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string arg in new[] { "--input-type=module", "-e", source, pipeName }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        string errors = await process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Assert.True(process.ExitCode == 0, errors);
    }

    private sealed class DeckMixerFixture : IMixerBackend
    {
        private readonly MockMixerBackend driver = new(12, streamMix: true);
        public bool FailNextWrite { get; set; }
        public bool ObservePeaks { get; init; }
        public string InstanceId => driver.InstanceId;
        public string DriverVersion => driver.DriverVersion;
        public ulong ProtocolVersion => driver.ProtocolVersion;
        public MixerCounts Counts => driver.Counts;
        public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes) => driver.ReadRoutes(routes);
        public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs) => driver.ReadOutputs(outputs);
        public bool ReadMetering() => ObservePeaks;
        public void SetMetering(bool enabled) => driver.SetMetering(enabled);
        public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses) =>
            addresses.Select(address => address.Channel.Index % 2 == 0 ? -24.5 : -8.25).ToArray();
        public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains)
        {
            RefuseIfDisconnected();
            driver.WriteRoutes(routes, gains);
        }
        public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains)
        {
            RefuseIfDisconnected();
            driver.WriteOutputs(outputs, gains);
        }
        private void RefuseIfDisconnected()
        {
            if (!FailNextWrite) return;
            FailNextWrite = false;
            throw new IOException("The mock device disconnected before writing.");
        }
        public void Dispose() => driver.Dispose();
    }
}
