using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Storage;

namespace ToppingEnhanced.App;

internal static class EndpointNameEdit
{
    internal readonly record struct Target(EndpointKey Key, string Name);
    internal readonly record struct Outcome(EndpointKey Key, EndpointRenameResult Result);

    public static Target[] Targets(EndpointKey key, string name, bool inlineEdit)
    {
        if (!inlineEdit || key.VirtualChannel is not int slot) return [new(key, name)];
        var playback = EndpointKey.VirtualPlayback(slot);
        var capture = EndpointKey.VirtualCapture(slot);
        bool reset = name.Length == 0 ||
            name.Equals(playback.DefaultName, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(capture.DefaultName, StringComparison.OrdinalIgnoreCase);
        return [new(playback, reset ? playback.DefaultName : name), new(capture, reset ? capture.DefaultName : name)];
    }

    public static ChannelConfiguration Save(ChannelConfiguration config, IEnumerable<Target> targets, bool inlineEdit = false) =>
        targets.Aggregate(config, (current, target) => current.WithLocalName(target.Key, target.Name, applyOnEnable: inlineEdit));

    public static async Task<Outcome[]> ApplyAsync(Target[] targets, Func<EndpointKey, string, Task<EndpointRenameResult>> rename)
    {
        var results = new Outcome[targets.Length];
        for (int i = 0; i < targets.Length; i++)
        {
            var (key, name) = targets[i];
            results[i] = new(key, await rename(key, name).ConfigureAwait(false));
        }
        return results;
    }

    public static bool Applied(EndpointRenameResult result) => result is EndpointRenameResult.Success or EndpointRenameResult.LiveOnly;

    public static ChannelConfiguration ClearApplied(ChannelConfiguration config, IEnumerable<Outcome> results) =>
        results.Where(result => Applied(result.Result))
            .Aggregate(config, (current, result) => current.WithPending(result.Key, false));
}
