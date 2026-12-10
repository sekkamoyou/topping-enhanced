using ToppingEnhanced.App;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class PairedEndpointNameTests
{
    [Theory]
    [InlineData(1, AudioFlow.Render, "Game", "plb/sd6", "rec/sd7")]
    [InlineData(6, AudioFlow.Capture, "Music", "plb/sd11", "rec/sd12")]
    public async Task InlineEditPersistsBothNamesAndDispatchesBothWindowsTargets(int slot, AudioFlow flow, string name,
        string renderKey, string captureKey)
    {
        var playback = EndpointKey.VirtualPlayback(slot);
        var capture = EndpointKey.VirtualCapture(slot);
        var targets = EndpointNameEdit.Targets(flow == AudioFlow.Render ? playback : capture, name, inlineEdit: true);
        var config = EndpointNameEdit.Save(ChannelConfiguration.Default(12), targets, inlineEdit: true);
        var dispatched = new List<(string Key, string Name)>();
        var results = await EndpointNameEdit.ApplyAsync(targets, async (key, value) =>
        {
            await Task.Yield();
            dispatched.Add((key.StorageKey, value));
            return key.Flow == AudioFlow.Render ? EndpointRenameResult.Success : EndpointRenameResult.LiveOnly;
        });
        Assert.Equal(new[] { (renderKey, name), (captureKey, name) }, dispatched);
        Assert.Equal(name, config.EndpointName(playback));
        Assert.Equal(name, config.EndpointName(capture));
        Assert.All(targets, target => Assert.True(config.IsNamePending(target.Key)));
        var applied = EndpointNameEdit.ClearApplied(config, results);
        Assert.All(targets, target => Assert.False(applied.IsNamePending(target.Key)));

        string directory = Directory.CreateTempSubdirectory("topping-paired-names-").FullName;
        try
        {
            var store = new ChannelConfigStore(directory);
            store.Save(applied);
            string path = Path.Combine(directory, "portable.json");
            var reloaded = store.Load();
            Assert.True(reloaded.ApplyNameOnEnable(capture));
            PortablePreset.Export(path, reloaded);
            var imported = PortablePreset.Import(path, ChannelConfiguration.Default());
            Assert.Equal(name, imported.EndpointName(playback));
            Assert.Equal(name, imported.EndpointName(capture));
            Assert.False(imported.ApplyNameOnEnable(capture));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(AudioFlow.Render, "")]
    [InlineData(AudioFlow.Capture, "")]
    [InlineData(AudioFlow.Render, "Virt Out 3/4")]
    [InlineData(AudioFlow.Capture, "Virt In 3/4")]
    [InlineData(AudioFlow.Capture, "virt out 3/4")]
    public void EmptyOrNeutralNameRestoresSeparateDefaults(AudioFlow flow, string name)
    {
        var playback = EndpointKey.VirtualPlayback(1);
        var capture = EndpointKey.VirtualCapture(1);
        var config = ChannelConfiguration.Default()
            .WithLocalName(playback, "Game").WithLocalName(capture, "Game");
        var targets = EndpointNameEdit.Targets(flow == AudioFlow.Render ? playback : capture, name, inlineEdit: true);
        Assert.Equal(new EndpointNameEdit.Target[] { new(playback, "Virt Out 3/4"), new(capture, "Virt In 3/4") }, targets);
        var reset = EndpointNameEdit.Save(config, targets);
        Assert.Equal("Virt Out 3/4", reset.EndpointName(playback));
        Assert.Equal("Virt In 3/4", reset.EndpointName(capture));
    }

    [Fact]
    public async Task FailedTargetRemainsPendingAndRestoreKeepsDistinctNames()
    {
        var playback = EndpointKey.VirtualPlayback(1);
        var capture = EndpointKey.VirtualCapture(1);
        var config = ChannelConfiguration.Default()
            .WithLocalName(playback, "Game").WithLocalName(capture, "Capture Mix");
        var restore = EndpointNameEdit.Targets(capture, config.EndpointName(capture), inlineEdit: false);
        Assert.Equal(new EndpointNameEdit.Target(capture, "Capture Mix"), Assert.Single(restore));
        Assert.Equal("Game", EndpointNameEdit.Save(config, restore).EndpointName(playback));

        var edit = EndpointNameEdit.Targets(playback, "Game", inlineEdit: true);
        var results = await EndpointNameEdit.ApplyAsync(edit, (key, _) => Task.FromResult(key == playback
            ? EndpointRenameResult.Success : EndpointRenameResult.AccessDenied));
        var partial = EndpointNameEdit.ClearApplied(EndpointNameEdit.Save(config, edit), results);
        Assert.False(partial.IsNamePending(playback));
        Assert.True(partial.IsNamePending(capture));
        Assert.Equal("Game", partial.EndpointName(capture));
    }
}
