using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.App;

internal enum EndpointState : uint
{
    Active = 1,
    Disabled = 2
}

internal readonly record struct VirtualEndpointState(AudioEndpoint Endpoint, EndpointState State);

internal interface IEndpointVisibilityController
{
    IReadOnlyList<VirtualEndpointState> ReadVirtualEndpoints(string deviceInstance);
    int SetVisibility(AudioEndpoint endpoint, bool visible);
}

// Schedule and stop from the UI thread. A single worker owns the last attempted state of each endpoint.
internal sealed class VirtualEndpointVisibility(IEndpointVisibilityController? controller, bool readOnly, bool preview, bool mock)
{
    private readonly IEndpointVisibilityController? access = readOnly || preview || mock ? null : controller;
    private readonly Dictionary<EndpointKey, bool> attempted = [];
    private Task pending = Task.CompletedTask;
    private long generation;
    private long fullSync;
    private long processedFullSync = -1;

    public Task<EndpointKey[]> Schedule(string deviceInstance, PlaybackState playback, int[] activeSlots, bool reconcileAll = false)
    {
        if (access is null) return Task.FromResult(Array.Empty<EndpointKey>());
        var targets = new Dictionary<EndpointKey, bool>();
        for (int slot = 0; slot < playback.Channels.Length; slot++)
        {
            bool active = activeSlots.Contains(slot);
            targets.Add(EndpointKey.VirtualPlayback(slot), active);
            targets.Add(EndpointKey.VirtualCapture(slot), active && playback.Channels[slot].LoopbackEnabled);
        }

        if (reconcileAll) fullSync++;
        long current = Interlocked.Increment(ref generation);
        var next = ApplyAfterAsync(pending, access, deviceInstance, targets, current, fullSync);
        pending = next;
        return next;
    }

    public Task WaitForIdleAsync() => pending;

    public Task StopAsync()
    {
        Interlocked.Increment(ref generation);
        fullSync++;
        return pending;
    }

    private async Task<EndpointKey[]> ApplyAfterAsync(Task previous, IEndpointVisibilityController controller, string instance,
        Dictionary<EndpointKey, bool> targets, long current, long sync)
    {
        await previous.ConfigureAwait(false);
        if (Volatile.Read(ref generation) != current) return [];
        return await Task.Run(async () =>
        {
            var enabledCaptures = new List<EndpointKey>();
            try
            {
                if (processedFullSync != sync)
                {
                    attempted.Clear();
                    processedFullSync = sync;
                }
                // The driver can reconnect before Windows finishes enumerating its endpoint pins.
                for (int attempt = 0; attempt < 6 && Volatile.Read(ref generation) == current; attempt++)
                {
                    var remaining = targets.Where(target => !attempted.TryGetValue(target.Key, out bool state) ||
                        state != target.Value).ToArray();
                    if (remaining.Length == 0) break;
                    var matches = controller.ReadVirtualEndpoints(instance)
                        .Where(entry => entry.Endpoint.Key.HasValue).ToLookup(entry => entry.Endpoint.Key!.Value);
                    foreach (var (key, visible) in remaining)
                    {
                        if (Volatile.Read(ref generation) != current) return enabledCaptures.ToArray();
                        var candidates = matches[key].Take(2).ToArray();
                        if (candidates.Length != 1) continue;
                        var candidate = candidates[0];
                        var desired = visible ? EndpointState.Active : EndpointState.Disabled;
                        bool applied = candidate.State == desired || controller.SetVisibility(candidate.Endpoint, visible) == 0;
                        attempted[key] = visible;
                        if (applied && visible && key.Flow == AudioFlow.Capture) enabledCaptures.Add(key);
                    }
                    if (remaining.All(target => attempted.TryGetValue(target.Key, out bool state) && state == target.Value) ||
                        attempt == 5) break;
                    await Task.Delay(350).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                CrashLog.Write("Windows virtual endpoint visibility", error);
            }
            return enabledCaptures.ToArray();
        }).ConfigureAwait(false);
    }
}
