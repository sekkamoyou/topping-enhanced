using System.Text.Json.Nodes;
using System.Windows.Controls;
using System.Windows.Threading;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Native;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class VirtualPoolAndReconnectTests
{
    [Fact]
    public void ActiveCountRoundTripsWithoutDiscardingDormantRoutesOrNames()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            var config = store.Load();
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, config.VisibleSlots(12));
            config = config.EnsurePairs(12);
            Assert.Equal(0, config.Playback.Channels[11].Bus);
            Assert.Equal(FaderState.Unity, config.Playback.Channels[11].Gain);
            config = config.WithLocalName(2, "Studio Send").WithLocalName(EndpointKey.VirtualCapture(2), "Studio Return");
            var row = config.Playback.Channels[2] with { Bus = 2, Gain = new(-9, false), LoopbackEnabled = true };
            config = config.WithActiveSlot(config.Playback.WithChannel(2, row), 2, false);
            Assert.Equal(new[] { 0, 1, 3, 4, 5 }, config.VisibleSlots(12));
            foreach (int slot in new[] { 0, 1, 3, 4, 5 })
                config = config.WithActiveSlot(config.Playback, slot, false);
            Assert.Empty(config.VisibleSlots(12));
            Assert.Equal(12, config.Playback.Channels.Length);
            store.Save(config);
            config = store.Load();
            Assert.Empty(config.VisibleSlots(12));
            foreach (int slot in Enumerable.Range(0, 12))
                config = config.WithActiveSlot(config.Playback, slot, true);
            Assert.Equal(Enumerable.Range(0, 12), config.VisibleSlots(12));
            Assert.Equal(row, config.Playback.Channels[2]);
            Assert.Equal("Studio Return", config.EndpointName(EndpointKey.VirtualCapture(2)));
            Assert.Equal(new[] { 0, 1 }, config.VisibleSlots(2));

            string path = Path.Combine(directory.FullName, "channel-config.json");
            var legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            legacy.Remove("ActiveVirtualSlots");
            legacy["ActiveVirtualPairCount"] = 4;
            File.WriteAllText(path, legacy.ToJsonString());
            Assert.Equal(new[] { 0, 1, 2, 3 }, store.Load().VisibleSlots(12));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void MutingDormantPairsOnlyChangesRoutesThatTouchDormantChannels()
    {
        using var mixer = new MockMixerBackend(12);
        var router = new PlaybackRouting(mixer);
        var full = PlaybackState.Starter(12);
        MatrixRoute active = new(new(ChannelGroup.Virtual, 0), new(ChannelGroup.Device, 0));
        MatrixRoute dormantToActive = new(new(ChannelGroup.Virtual, 4), new(ChannelGroup.Device, 0));
        MatrixRoute activeToDormant = new(new(ChannelGroup.App, 0), new(ChannelGroup.Virtual, 4));
        MatrixRoute dormantLoop = new(new(ChannelGroup.Virtual, 4), new(ChannelGroup.Virtual, 4));
        MatrixRoute[] routes = [active, dormantToActive, activeToDormant, dormantLoop];
        mixer.WriteRoutes(routes, [17, 18, 19, 20]);
        int[] selected = [0, 1, 3, 4, 5];
        router.MuteInactivePairs(selected);
        Assert.Equal(new uint[] { 17, 0, 0, 0 }, mixer.ReadRoutes(routes));
        int writes = mixer.RouteWriteCount;
        router.MuteInactivePairs(selected);
        Assert.Equal(writes, mixer.RouteWriteCount);
        var muted = VirtualChannels.ForDriver(full, 12, selected);
        router.ApplyChanges(muted, VirtualChannels.ForDriver(full, 12, [.. selected, 2]));
        Assert.Equal(new uint[] { 17, DspMixerProtocol.Unity, 0, 0 }, mixer.ReadRoutes(routes));
        router.MuteInactivePairs([]);
        Assert.All(mixer.ReadRoutes(routes), gain => Assert.Equal(0u, gain));
    }

    internal static void VerifyPreviewSelectionAndReconnect(HardwareSnapshot snapshot)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var result = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                    var layout = new MainWindow(preview: true, previewLanguage: "en", previewPairs: 12);
                    foreach (int slot in Enumerable.Range(6, 6)) layout.QaSetSlot(slot, false);
                    layout.QaSnapshotOnNextRebuild(snapshot);
                    layout.QaSetSlot(2, false);
                    Assert.Equal(new[] { 0, 1, 3, 4, 5 }, layout.QaVisibleSlots);
                    layout.QaSetSlot(4, false);
                    layout.QaSetSlot(3, false);
                    layout.QaSetSlot(5, false);
                    Assert.Equal(new[] { 0, 1 }, layout.QaVisibleSlots);
                    layout.QaSetSlot(1, false);
                    Assert.Equal(new[] { 0 }, layout.QaVisibleSlots);
                    layout.QaSetSlot(0, false);
                    Assert.Empty(layout.QaVisibleSlots);
                    var headers = layout.QaModeMenu().Items.OfType<MenuItem>().Select(item => item.Header.ToString()).ToArray();
                    Assert.DoesNotContain("Virtual Channels", headers);
                    Assert.Contains("Add Virtual Channel (Virt Out 1/2)", headers);
                    foreach (int slot in Enumerable.Range(0, 12)) layout.QaSetSlot(slot, true);
                    Assert.Equal(12, layout.QaDeviceStatus.Active);
                    Assert.Equal(0, layout.QaRemoveButton(0).Opacity);
                    layout.QaLoadLegacy(MixerState.Starter(2));
                    Assert.Equal(new[] { 0, 1 }, layout.QaVisibleSlots);
                    foreach (int slot in Enumerable.Range(2, 4)) layout.QaSetSlot(slot, true);
                    layout.QaLoadLegacy(MixerState.Starter(2));
                    Assert.Equal(new[] { 0, 1 }, layout.QaVisibleSlots);
                    layout.Close();

                    var window = new MainWindow(preview: true, readOnly: true, previewLanguage: "en");
                    var original = new TestDevice(6);
                    await window.QaExchangeDevice(() => original);
                    original.Stale = true;
                    await window.QaExchangeDevice(() => throw new InvalidOperationException("Unexpected open before disposal"));
                    Assert.True(original.Disposed);
                    Assert.Equal("E2x2 OTG", window.QaDeviceStatus.Label);
                    string english = window.QaDeviceStatus.Toast;
                    Assert.Contains("disconnected", english);
                    window.ChangeLanguage("ko");
                    Assert.Equal("E2x2 OTG", window.QaDeviceStatus.Label);
                    Assert.Contains("다시 연결 중", window.QaDeviceStatus.Toast);
                    window.ChangeLanguage("en");
                    Assert.Equal(english, window.QaDeviceStatus.Toast);

                    var replacement = new TestDevice(12, "5.81.3.4");
                    await window.QaExchangeDevice(() => { Assert.True(original.Disposed); return replacement; });
                    Assert.Equal(12, window.QaDeviceStatus.Provisioned);
                    Assert.Equal(6, window.QaDeviceStatus.Active);
                    Assert.Equal("E2x2 OTG reconnected.", window.QaDeviceStatus.Toast);
                    Assert.Equal("E2x2 OTG", window.QaDeviceStatus.Label);
                    var connection = Assert.IsType<TextBlock>(window.FindName("ConnectionText"));
                    Assert.Contains("TUSBAudio 5.81", Assert.IsType<string>(connection.ToolTip));
                    window.ChangeLanguage("ko");
                    Assert.Equal("E2x2 OTG", window.QaDeviceStatus.Label);
                    Assert.Equal("E2x2 OTG가 다시 연결되었습니다.", window.QaDeviceStatus.Toast);
                    Assert.Contains("TUSBAudio 5.81", Assert.IsType<string>(connection.ToolTip));
                    window.ChangeLanguage("en");
                    replacement.Stale = true;
                    await window.QaExchangeDevice(() => throw new InvalidOperationException("Unexpected open before disposal"));
                    Assert.True(replacement.Disposed);
                    var smaller = new TestDevice(2);
                    window.QaSnapshotOnNextRebuild(snapshot);
                    await window.QaExchangeDevice(() => smaller);
                    Assert.Equal(new[] { 0, 1 }, window.QaVisibleSlots);
                    Assert.Equal(2, window.QaDeviceStatus.Provisioned);
                    Assert.Equal("E2x2 OTG reconnected.", window.QaDeviceStatus.Toast);
                    smaller.Stale = true;
                    await window.QaExchangeDevice(() => throw new InvalidOperationException("Unexpected open before disposal"));
                    window.Close();
            }
            finally { frame.Continue = false; }
        }).Task.Unwrap();
        Dispatcher.PushFrame(frame);
        result.GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData(0x0007, true)]
    [InlineData(0x8000, true)]
    [InlineData(0x8004, true)]
    [InlineData(0x8001, false)]
    public void OnlyRelevantDeviceBroadcastsWakeTheProbe(int reason, bool expected) =>
        Assert.Equal(expected, DeviceNotifications.IsTopologyEvent(reason));

    private sealed class TestDevice(int pairs, string version = "5.74.0.0") : IMixerBackend
    {
        public bool Stale { get; set; }
        public bool Disposed { get; private set; }
        public string InstanceId => "synthetic";
        public string DriverVersion => version;
        public ulong ProtocolVersion => 2;
        public MixerCounts Counts => new(8, 10, 8, 10, pairs * 2, pairs * 2);
        public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes) => Stale
            ? throw new TusbAudioException("Synthetic read", 0xEE000048) : new uint[routes.Count];
        public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs) =>
            Enumerable.Repeat(DspMixerProtocol.Unity, outputs.Count).ToArray();
        public bool ReadMetering() => false;
        public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses) => new double[addresses.Count];
        public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains) => throw new InvalidOperationException("Read only");
        public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains) => throw new InvalidOperationException("Read only");
        public void SetMetering(bool enabled) => throw new InvalidOperationException("Read only");
        public void Dispose() => Disposed = true;
    }
}
