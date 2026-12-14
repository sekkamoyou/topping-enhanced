using System.Text.Json;
using System.Text.Json.Nodes;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class PortablePresetTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ToppingEnhancedTests-").FullName;
    private string PresetFile => Path.Combine(directory, "portable.json");

    [Fact]
    public void RepeatedConfigSavePreservesIdenticalFilesButRepairsDeletionOrReplacement()
    {
        var store = new ChannelConfigStore(directory);
        string path = Path.Combine(directory, "channel-config.json");
        var config = ChannelConfiguration.Default(12) with { Language = "en" };
        store.Save(config);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        var stamp = File.GetLastWriteTimeUtc(path);
        store.Save(config with { });
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
        new ChannelConfigStore(directory).Save(config with { Language = "ko" });
        store.Save(config);
        Assert.Equal("en", store.Load().Language);
        File.Delete(path);
        store.Save(config);
        Assert.Equal("en", store.Load().Language);
        Assert.Throws<InvalidDataException>(() => store.Save(config with { Language = "invalid" }));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(12)]
    public void DiscoversAndRoundTripsTheEntireActiveTopology(int pairs)
    {
        int index = pairs - 1;
        var render = EndpointKey.VirtualPlayback(index);
        var capture = EndpointKey.VirtualCapture(index);
        var config = ChannelConfiguration.Default(pairs)
            .WithLiveName(render, "Windows custom output")
            .WithLocalName(capture, "Saved capture");
        var original = config.Playback.SetDaw(3, true).Move(index, 2);
        original = original.WithChannel(index, original.Channels[index] with
        {
            Gain = new(-3, false), LoopbackEnabled = true, Loopback = new(-7, false)
        });
        config = config.SaveActivePlayback(original);
        var store = new ChannelConfigStore(directory);
        store.Save(config);
        PortablePreset.Export(PresetFile, store.Load());
        var imported = PortablePreset.Import(PresetFile, ChannelConfiguration.Default(), out int importedPairs);
        Assert.Equal(pairs, importedPairs);
        Assert.Equal(pairs * 2 + 9, PortablePreset.KeysFor(pairs).Count);
        Assert.Equal($"Virt Out {2 * pairs - 1}/{2 * pairs}", render.HardwareLabel);
        Assert.Equal("Windows custom output", imported.EndpointName(render));
        Assert.Equal("Saved capture", imported.EndpointName(capture));
        Assert.Equal(original.Channels, imported.Playback.Channels);
        Assert.Equal(original.Channels, imported.SaveActivePlayback(original.WithPairCount(1)).Playback.Channels);

        using var backend = new MockMixerBackend(pairs);
        var router = new PlaybackRouting(backend);
        Assert.Equal(pairs, router.PairCount);
        Assert.Equal(pairs, router.Read(PlaybackState.Starter()).Channels.Length);
        Assert.Equal(0, backend.RouteWriteCount);
        router.ApplyChanges(original, imported.Playback, restorePreset: true);
        var channel = router.Read(original).Channels[index];
        Assert.Equal(2, channel.Bus);
        Assert.Equal(-3, channel.Gain.Db, 4);
        Assert.True(channel.LoopbackEnabled);
        Assert.Equal(-7, channel.Loopback.Db, 4);
        Assert.Equal(pairs, router.ReadMeters().Loopbacks.Length);
        Assert.Contains(router.ReadMap(), route => route.Route.Output == new ChannelAddress(ChannelGroup.Virtual, (byte)(2 * pairs - 1)));
        Assert.True(router.ReadDawIsolation(original)[3]);
    }

    [Fact]
    public void ImportingA6PairPresetKeepsDormantNamesAndRouting()
    {
        var current = ChannelConfiguration.Default(12)
            .WithLocalName(EndpointKey.VirtualPlayback(11), "Studio return")
            .WithLiveName(EndpointKey.VirtualCapture(11), "Windows capture");
        current = current.SaveActivePlayback(current.Playback.Move(11, 2));
        PortablePreset.Export(PresetFile, ChannelConfiguration.Default());
        var restored = PortablePreset.Import(PresetFile, current);
        Assert.Equal(current.Playback.Channels[11], restored.Playback.Channels[11]);
        Assert.Equal("Windows capture", restored.EndpointName(EndpointKey.VirtualCapture(11)));
    }

    [Fact]
    public void RoundTripKeepsMixerAndAllEndpointNamesWithoutOverwritingPreferences()
    {
        var config = ChannelConfiguration.Default();
        foreach (var key in PortablePreset.EndpointKeys)
            config = config.WithLocalName(key, $"스튜디오 {key.StorageKey}");

        var state = config.Playback.SetDaw(3, true).SetDaw(1, true).Move(0, 2).Move(1, -1);
        state = state.WithChannel(0, state.Channels[0] with { Gain = new(-9, true), Loopback = new(-12, false), LoopbackEnabled = true });
        state = state.WithMaster(2, new(-14, false) { Off = true });
        PortablePreset.Export(PresetFile, config with { Playback = state });

        var preferences = ChannelConfiguration.Default() with { StartWithWindows = true, MinimizeToTrayOnClose = false };
        var imported = PortablePreset.Import(PresetFile, preferences);

        Assert.True(imported.HasLayout);
        Assert.True(imported.StartWithWindows);
        Assert.False(imported.MinimizeToTrayOnClose);
        Assert.Equal(state.Channels, imported.Playback.Channels);
        Assert.Equal(state.Masters, imported.Playback.Masters);
        Assert.Equal(state.Buses, imported.Playback.Buses);
        Assert.Equal(21, PortablePreset.EndpointKeys.Count);
        Assert.All(PortablePreset.EndpointKeys, key =>
        {
            Assert.Equal(config.EndpointName(key), imported.EndpointName(key));
            Assert.True(imported.IsNamePending(key));
        });
        using var json = JsonDocument.Parse(File.ReadAllText(PresetFile));
        Assert.Equal(3, json.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("DAW", json.RootElement.GetProperty("playbackBuses")[3].GetProperty("mode").GetString());
        Assert.False(json.RootElement.TryGetProperty("startWithWindows", out _));
    }

    [Fact]
    public void ReadsLegacyPrefixAndRoundTripsSparseOrEmptySelections()
    {
        var config = ChannelConfiguration.Default(12).WithLocalName(2, "Dormant");
        foreach (int[] slots in new[] { new[] { 0, 5, 11 }, Array.Empty<int>() })
        {
            PortablePreset.Export(PresetFile, config with { ActiveVirtualSlots = slots });
            var restored = PortablePreset.Import(PresetFile, ChannelConfiguration.Default());
            Assert.Equal(slots, restored.VisibleSlots(12));
            Assert.Equal("Dormant", restored.Playback.Channels[2].Name);
        }
        PortablePreset.Export(PresetFile, ChannelConfiguration.Default(2));
        var legacy = JsonNode.Parse(File.ReadAllText(PresetFile))!.AsObject();
        legacy["version"] = 1;
        legacy.Remove("activeVirtualSlots");
        legacy.Remove("streamMix");
        File.WriteAllText(PresetFile, legacy.ToJsonString());
        Assert.Equal(new[] { 0, 1 }, PortablePreset.Import(PresetFile, config).VisibleSlots(12));
    }

    [Fact]
    public void ClampsChannelLoopbackAndMasterLevels()
    {
        PortablePreset.Export(PresetFile, ChannelConfiguration.Default());
        var json = JsonNode.Parse(File.ReadAllText(PresetFile))!;
        json["virtualChannels"]![0]!["gain"]!["db"] = -999;
        json["virtualChannels"]![0]!["loopback"]!["db"] = 999;
        json["playbackBuses"]![0]!["master"]!["db"] = 999;
        File.WriteAllText(PresetFile, json.ToJsonString());

        var playback = PortablePreset.Import(PresetFile, ChannelConfiguration.Default()).Playback;
        Assert.Equal(DspMixerProtocol.MinFaderDb, playback.Channels[0].Gain.Db);
        Assert.Equal(DspMixerProtocol.MaxFaderDb, playback.Channels[0].Loopback.Db);
        Assert.Equal(DspMixerProtocol.MaxFaderDb, playback.Masters[0].Db);
    }

    [Fact]
    public void RejectsBrokenJsonWrongVersionMissingNamesAndDawRoutes()
    {
        var config = ChannelConfiguration.Default();
        File.WriteAllText(PresetFile, "{\"version\":");
        Assert.Throws<JsonException>(() => PortablePreset.Import(PresetFile, config));

        PortablePreset.Export(PresetFile, config);
        string valid = File.ReadAllText(PresetFile);
        var json = JsonNode.Parse(valid)!;
        json["version"] = 999;
        File.WriteAllText(PresetFile, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => PortablePreset.Import(PresetFile, config));

        json = JsonNode.Parse(valid)!;
        json["endpointNames"]!.AsObject().Remove(EndpointKey.Analog.StorageKey);
        File.WriteAllText(PresetFile, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => PortablePreset.Import(PresetFile, config));

        json = JsonNode.Parse(valid)!;
        json["playbackBuses"]![0]!["mode"] = "DAW";
        File.WriteAllText(PresetFile, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => PortablePreset.Import(PresetFile, config));
    }

    [Fact]
    public void ApplyingPresetWritesFullStereoMastersRouteGainsAndDawIsolationToMock()
    {
        using var mixer = new MockMixerBackend();
        var routing = new PlaybackRouting(mixer);
        var before = PlaybackState.Starter();
        var state = before.Move(0, 2).SetDaw(3, true).WithMaster(2, new(-7, false));
        var config = ChannelConfiguration.Default() with { Playback = state };
        PortablePreset.Export(PresetFile, config);
        var restored = PortablePreset.Import(PresetFile, config).Playback;

        routing.ApplyChanges(before, restored, restorePreset: true);

        Assert.True(routing.ReadDawIsolation(restored)[3]);
        var read = routing.Read(restored);
        Assert.Equal(2, read.Channels[0].Bus);
        Assert.Equal(-7, read.Masters[2].Db, precision: 4);
        Assert.Equal(0, read.Channels[0].Gain.Db, precision: 4);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
