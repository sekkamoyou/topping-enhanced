using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class EndpointRenameTests
{
    private const string Id = "{0.0.0.00000000}.{11111111-1111-4111-8111-111111111111}";
    private const string Instance = @"{1}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\SYNTHETIC_AUDIO_A";

    [Theory]
    [InlineData(0, "00", "sd5")]
    [InlineData(1, "02", "sd6")]
    [InlineData(2, "04", "sd7")]
    [InlineData(3, "06", "sd8")]
    [InlineData(4, "08", "sd9")]
    [InlineData(5, "10", "sd10")]
    public void PinIdentitySurvivesRenameAndRateChange(int index, string pin, string key)
    {
        var endpoint = Fixture() with { PinPath = Pin(pin, key, "192000"), Description = "User custom · 효과" };
        Assert.Equal(EndpointKey.VirtualPlayback(index), endpoint.Key);
        Assert.Equal(key, endpoint.ProfileKey);
        Assert.Equal("User custom · 효과", endpoint.DisplayName);
        Assert.Null(AudioEndpointMatcher.Match(Id, Instance.Replace("8756", "8757"), endpoint.PinPath));
        Assert.Null(AudioEndpointMatcher.Match(Id, Instance.Replace("SYNTHETIC_AUDIO_A", "SYNTHETIC_AUDIO_B"), endpoint.PinPath));
        Assert.Null(AudioEndpointMatcher.Match(Id, Instance, endpoint.PinPath!.Replace("_out_", "_in_")));
        Assert.Null(AudioEndpointMatcher.Match(Id, Instance, Pin(pin, "sd11", "44100")));
    }

    [Fact]
    public void DefaultsNamesAndPendingNamesReconcileWithLiveProperty()
    {
        Assert.Equal("Virt Out 1/2", Fixture().DisplayName);
        Assert.Equal("Virt Out 1/2", AudioEndpointMatcher.DisplayName(EndpointKey.VirtualPlayback(0), "Virt Out 1/2"));
        Assert.Equal("Virt In 1/2", AudioEndpointMatcher.DisplayName(EndpointKey.VirtualCapture(0), "Virt In 1/2 (System)"));
        Assert.Equal("Virt Out 1/2 (Studio Return)", (Fixture() with { Description = "Virt Out 1/2 (Studio Return)" }).DisplayName);
        Assert.Equal("System", (Fixture() with { Description = "System" }).DisplayName);
        var config = ChannelConfiguration.Default().WithLocalName(0, "게임 · \"Game\"");
        var stale = config.WithLiveName(0, "Windows stock");
        Assert.Equal("게임 · \"Game\"", stale.Playback.Channels[0].Name);
        Assert.True(stale.PendingNames[0]);
        var synced = stale.WithLiveName(0, "게임 · \"Game\"");
        Assert.False(synced.PendingNames[0]);
        var replugged = synced.WithLiveName(0, "Windows stock");
        Assert.True(replugged.PendingNames[0]);
        Assert.Equal("게임 · \"Game\"", replugged.Playback.Channels[0].Name);
        Assert.True(synced.WithLiveName(0, null).PendingNames[0]);
        Assert.True(synced.WithLiveName(0, "Virt Out 1/2 (게임 · \"Game\")").PendingNames[0]);
        Assert.Equal("Changed in Windows", config.WithLiveName(1, "Changed in Windows").Playback.Channels[1].Name);
        Assert.Throws<ArgumentException>(() => config.WithLocalName(0, "Invalid\nName"));
    }

    [Fact]
    public void ChannelConfigRoundTripsNamesPendingStatusAndPlaybackAssignments()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, $"channel-config-{Guid.NewGuid():N}");
        string file = Path.Combine(directory, "channel-config.json");
        var store = new ChannelConfigStore(directory);
        try
        {
            var config = store.Load().WithLocalName(4, "Music · 音楽");
            config = config with { Playback = config.Playback.Move(4, 3), HasLayout = true };
            store.Save(config);
            Assert.True(File.Exists(file));
            var read = store.Load();
            Assert.True(read.PendingNames[4]);
            Assert.True(read.HasLayout);
            Assert.True(read.CustomNames![4]);
            Assert.Equal("Music · 音楽", read.Playback.Channels[4].Name);
            Assert.Equal(3, read.Playback.Channels[4].Bus);

            var previousFormat = config.WithPending(4, false) with { CustomNames = null };
            store.Save(previousFormat);
            var migrated = store.Load().WithLiveName(4, "Music");
            Assert.True(migrated.PendingNames[4]);
            Assert.Equal("Music · 音楽", migrated.Playback.Channels[4].Name);
            Assert.False(migrated.CustomNames![0]);
        }
        finally
        {
            File.Delete(file);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyDefaultsMigrateWithoutChangingSavedOrSubsequentlyObservedNames(bool trackCustomNames)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            var config = ChannelConfiguration.Default().WithLocalName(1, "Game");
            var playback = config.Playback.WithChannel(0, config.Playback.Channels[0] with { Name = "System" })
                .WithChannel(2, config.Playback.Channels[2] with { Name = "Voice / Discord" });
            store.Save(config with
            {
                Playback = playback,
                CustomNames = trackCustomNames ? config.CustomNames : null,
                UsesNeutralPlaybackDefaults = false
            });

            var migrated = store.Load();
            Assert.Equal("Virt Out 1/2", migrated.EndpointName(EndpointKey.VirtualPlayback(0)));
            Assert.Equal("Game", migrated.EndpointName(EndpointKey.VirtualPlayback(1)));
            Assert.True(migrated.IsNamePending(EndpointKey.VirtualPlayback(1)));
            Assert.Equal("Virt Out 5/6", migrated.EndpointName(EndpointKey.VirtualPlayback(2)));
            var observed = migrated.WithLiveName(0, "System");
            store.Save(observed with { Language = "ko" });
            Assert.Equal("System", store.Load().EndpointName(EndpointKey.VirtualPlayback(0)));
            Assert.False(store.Load().HasLocalName(0));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void CliAcceptsBothDirectionsAndRejectsTraversalAndMalformedNames()
    {
        Assert.True(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "ゲーム \"Game\" \\ live", "--sd-key", "sd5"], out var command));
        Assert.Equal("ゲーム \"Game\" \\ live", command!.Name);
        Assert.Equal("sd5", command.ProfileKey);
        Assert.True(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "Game"], out command));
        Assert.Null(command!.ProfileKey);
        Assert.True(EndpointRenameCommand.TryParse(["--rename-endpoint", Id.Replace("0.0.0.0", "0.0.1.0"), "Game"], out _));
        Assert.False(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "Game", "--sd-key", "..\\sd6"], out _));
        Assert.False(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "  "], out _));
        Assert.False(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "name\0"], out _));
        Assert.False(EndpointRenameCommand.TryParse(["--rename-endpoint", Id, "Name", "--sd-key", "sd17"], out _));
        Assert.True(EndpointRenameCommand.TryParse(["--rename-endpoint", Id.Replace("0.0.0.0", "0.0.1.0"), "Capture", "--sd-key", "sd11"], out _));
    }

    [Fact]
    public async Task MediumTokenElevationIsScopedAndCancellationIsReported()
    {
        const int accessDenied = unchecked((int)0x80070005);
        var fake = new Access { Result = new(accessDenied, accessDenied), ElevatedResult = EndpointRenameResult.Cancelled };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.Cancelled, await renamer.RenameAsync(EndpointKey.VirtualPlayback(0), "Game"));
        Assert.Equal(new EndpointRenameCommand(Id, "Game", "sd5"), fake.Command);
        Assert.Equal(1, fake.WriteCount);
        Assert.Equal(0, fake.PersistCount);
    }

    [Fact]
    public async Task MediumTokenLiveSuccessDoesNotWriteTheDriverProfile()
    {
        var fake = new Access();
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.LiveOnly, await renamer.RenameAsync(EndpointKey.VirtualPlayback(0), "Game"));
        Assert.Null(fake.Command);
        Assert.Equal(1, fake.WriteCount);
        Assert.Equal(0, fake.PersistCount);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070005), 0, EndpointRenameResult.AccessDenied)]
    [InlineData(unchecked((int)0x80030005), 0, EndpointRenameResult.AccessDenied)]
    [InlineData(unchecked((int)0x80004005), 0, EndpointRenameResult.Failed)]
    [InlineData(unchecked((int)0x80030005), unchecked((int)0x80030005), EndpointRenameResult.AccessDenied)]
    [InlineData(unchecked((int)0x80070005), null, EndpointRenameResult.AccessDenied)]
    public async Task WriteCommitAndOtherOpenFailuresDoNotTriggerUac(int hr, int? openHr, EndpointRenameResult expected)
    {
        var fake = new Access { Result = new(hr, openHr) };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(expected, await renamer.RenameAsync(EndpointKey.VirtualPlayback(0), "Game"));
        Assert.Null(fake.Command);
        Assert.Equal(1, fake.WriteCount);
        Assert.Equal(0, fake.PersistCount);
    }

    [Theory]
    [InlineData(true, EndpointRenameResult.Success)]
    [InlineData(false, EndpointRenameResult.LiveOnly)]
    public void HelperRevalidatesTargetAndPersistsOnElevatedLiveSuccess(bool persist, EndpointRenameResult expected)
    {
        var fake = new Access { IsElevated = true, Persist = persist };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.InvalidCommand, renamer.RunHelper(new(Id, "Game", "sd6")));
        Assert.Equal(0, fake.WriteCount);
        Assert.Equal(expected, renamer.RunHelper(new(Id, "Game", "sd5")));
        Assert.Equal(1, fake.WriteCount);
        Assert.Equal(1, fake.PersistCount);
        Assert.Null(fake.Command);
    }

    [Fact]
    public async Task MissingOrAmbiguousEndpointNeverWritesOrElevates()
    {
        var fake = new Access { Devices = [] };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.NotFound, await renamer.RenameAsync(EndpointKey.VirtualPlayback(0), "Game"));
        fake.Devices = [Fixture(), Fixture() with { Id = Id.Replace("e318", "e319") }];
        Assert.Equal(EndpointRenameResult.NotFound, await renamer.RenameAsync(EndpointKey.VirtualPlayback(0), "Game"));
        Assert.Null(fake.Command);
        Assert.Equal(0, fake.WriteCount);
    }

    private static string Pin(string index, string key, string rate) =>
        $@"{{2}}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#synthetic_audio_a#{{6994ad04-93ef-11d0-a3cc-00a0c9223196}}\pcm_out_01_v_{index}_{key}_{rate}";

    public static IEnumerable<object[]> AllEndpointProfiles() => Enum.GetValues<AudioFlow>()
        .SelectMany(flow => Enumerable.Range(1, flow == AudioFlow.Render ? 10 : 11)
            .Select(profile => new object[] { flow, profile }));

    [Theory]
    [MemberData(nameof(AllEndpointProfiles))]
    public void MatchesEveryRenderAndCapturePin(AudioFlow flow, int profile)
    {
        var fixture = EndpointFixture(flow, profile);
        Assert.Equal(new EndpointKey(flow, profile), fixture.Key);
        var wrongId = EndpointFixture(flow == AudioFlow.Render ? AudioFlow.Capture : AudioFlow.Render, 1).Id;
        Assert.Null((fixture with { Id = wrongId }).Key);
    }

    [Fact]
    public async Task CaptureAndRenderProfilesSharingAnSdNumberUseTheirOwnEndpoints()
    {
        var render = EndpointFixture(AudioFlow.Render, 3);
        var capture = EndpointFixture(AudioFlow.Capture, 3);
        var fake = new Access { Devices = [render, capture], IsElevated = true, Persist = true };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.Success, await renamer.RenameAsync(EndpointKey.Loopback(0), "Processed Mic"));
        Assert.Equal(capture, fake.Written);
        Assert.Equal(capture, fake.Persisted);
        Assert.Equal(EndpointRenameResult.InvalidCommand, renamer.RunHelper(new(capture.Id, "Mic", "sd4")));
        Assert.Equal(EndpointRenameResult.Success, renamer.RunHelper(new(capture.Id, "Mic", "sd3")));
    }

    [Fact]
    public void CaptureNamesAndPhysicalPlaybackAliasShareTheSameSavedRoutingNames()
    {
        var bus = EndpointKey.Bus(3);
        var loopback = EndpointKey.Loopback(0);
        var config = ChannelConfiguration.Default().WithLocalName(bus, "DAW 마이크")
            .WithLocalName(EndpointKey.Analog, "Studio Mic")
            .WithLocalName(EndpointKey.Mobile, "Mobile Feed")
            .WithLocalName(loopback, "Processed Mic").WithLocalName(EndpointKey.VirtualCapture(0), "System Capture")
            .WithLocalName(EndpointKey.VirtualPlayback(0), "System Render");
        var restored = System.Text.Json.JsonSerializer.Deserialize<ChannelConfiguration>(
            System.Text.Json.JsonSerializer.Serialize(config))!;
        restored.Validate();
        Assert.Equal("DAW 마이크", restored.Playback.BusSettings(3).Alias);
        Assert.Equal("DAW 마이크", restored.EndpointName(EndpointKey.HardwareSource(10)!.Value));
        Assert.Equal("Studio Mic", restored.EndpointName(EndpointKey.HardwareSource(5)!.Value));
        Assert.Equal("Mobile Feed", restored.EndpointName(EndpointKey.HardwareSource(2)!.Value));
        Assert.Equal("Processed Mic", restored.EndpointName(EndpointKey.DeviceInput(4)));
        Assert.Equal("System Capture", restored.EndpointName(EndpointKey.VirtualCapture(0)));
        Assert.Equal("System Render", restored.EndpointName(EndpointKey.VirtualPlayback(0)));
        var stale = restored.WithPending(loopback, false).WithLiveName(loopback, "Loopback 1/2");
        Assert.True(stale.IsNamePending(loopback));
        Assert.Equal("Processed Mic", stale.EndpointName(loopback));
        Assert.False(stale.WithLiveName(loopback, "Processed Mic").IsNamePending(loopback));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(12)]
    public async Task RenamesTheLastProvisionedPinInBothDirections(int pairs)
    {
        var render = EndpointFixture(AudioFlow.Render, 4 + pairs);
        var capture = EndpointFixture(AudioFlow.Capture, 5 + pairs);
        var fake = new Access { Devices = [render, capture], IsElevated = true, Persist = true };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.Success, await renamer.RenameAsync(EndpointKey.VirtualPlayback(pairs - 1), "Monitor feed"));
        Assert.Equal(render, fake.Persisted);
        Assert.Equal(EndpointRenameResult.Success, await renamer.RenameAsync(EndpointKey.VirtualCapture(pairs - 1), "Recording feed"));
        Assert.Equal(capture, fake.Persisted);
        Assert.Equal(EndpointKey.StreamMix, EndpointFixture(AudioFlow.Capture, 18).Key);
        Assert.Null(EndpointFixture(AudioFlow.Render, 17).Key);
    }

    [Fact]
    public async Task AutomaticRestoreDoesNotRequestElevationWhenWindowsDeniesWrite()
    {
        int denied = unchecked((int)0x80070005);
        var capture = EndpointFixture(AudioFlow.Capture, 6);
        var fake = new Access { Devices = [capture], Result = new(denied, denied) };
        var renamer = new WindowsAudioEndpointRenamer(fake);
        Assert.Equal(EndpointRenameResult.AccessDenied,
            await renamer.RenameAsync(EndpointKey.VirtualCapture(0), "Game", allowElevation: false));
        Assert.Null(fake.Command);
        Assert.Equal(0, fake.PersistCount);
    }

    private static AudioEndpoint EndpointFixture(AudioFlow flow, int profile)
    {
        int physical = flow == AudioFlow.Render ? 4 : 5;
        bool virtualPin = profile > physical;
        int offset = 2 * (profile - (virtualPin ? physical + 1 : 1));
        string pin = Pin($"{offset:00}", $"sd{profile}", "44100").Replace("_out_01_v_",
            $"_{(flow == AudioFlow.Render ? "out" : "in")}_01_{(virtualPin ? "v" : "c")}_");
        return Fixture() with { Id = Id.Replace("0.0.0.0", $"0.0.{(int)flow}.0"), PinPath = pin };
    }

    private static AudioEndpoint Fixture() => new(Id, "Virt Out 1/2 (System)", "Virt Out 1/2 (System)(2- E2x2 OTG)",
        "2- E2x2 OTG", Guid.Empty.ToString("B"), Instance, Pin("00", "sd5", "44100"));

    private sealed class Access : IAudioEndpointAccess
    {
        public AudioEndpoint[] Devices { get; set; } = [Fixture()];
        public bool IsElevated { get; init; }
        public bool Persist { get; init; }
        public EndpointWriteResult Result { get; init; } = new(0, 0);
        public EndpointRenameResult ElevatedResult { get; init; }
        public int WriteCount { get; private set; }
        public int PersistCount { get; private set; }
        public EndpointRenameCommand? Command { get; private set; }
        public AudioEndpoint? Written { get; private set; }
        public AudioEndpoint? Persisted { get; private set; }
        public IReadOnlyList<AudioEndpoint> ReadEndpoints() => Devices;
        public EndpointWriteResult SetDescription(AudioEndpoint endpoint, string name) { WriteCount++; Written = endpoint; return Result; }
        public bool PersistDescription(AudioEndpoint endpoint, string name) { PersistCount++; Persisted = endpoint; return Persist; }
        public Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command)
        {
            Command = command;
            return Task.FromResult(ElevatedResult);
        }
    }
}
