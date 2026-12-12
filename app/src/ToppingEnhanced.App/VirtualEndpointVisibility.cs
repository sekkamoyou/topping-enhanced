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
internal sealed record VirtualEndpointSyncResult(EndpointKey[] EnabledCaptures, bool? StreamMixResolved = null,
    bool ActiveStreamObserved = false, string? StreamIssue = null, int? VisibilityHResult = null);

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
    private CancellationTokenSource? requestCancellation;
    private long generation;
    private long fullSync;
    private long processedFullSync = -1;

    public async Task<EndpointKey[]> Schedule(string deviceInstance, PlaybackState playback, int[] activeSlots, bool reconcileAll = false,
        bool streamMixEnabled = false, bool streamMixAvailable = false) =>
        (await SynchronizeAsync(deviceInstance, playback, activeSlots, reconcileAll, streamMixEnabled, streamMixAvailable)
            .ConfigureAwait(false)).EnabledCaptures;

    internal Task<VirtualEndpointSyncResult> SynchronizeAsync(string deviceInstance, PlaybackState playback, int[] activeSlots,
        bool reconcileAll, bool streamMixEnabled, bool streamMixAvailable, bool background = false, bool observeStream = false)
    {
        if (access is null) return Task.FromResult(new VirtualEndpointSyncResult([]));
        var targets = VirtualEndpointTargets.ForPlayback(playback, activeSlots, streamMixEnabled, streamMixAvailable);
        bool? streamMixVisible = targets.Remove(EndpointKey.StreamMix, out bool visible) ? visible : null;

        // Keep the normal targets on every pass. The attempted cache skips completed work, while
        // late ordinary captures survive supersession by a stream toggle or background poll.
        if (reconcileAll) fullSync++;
        long current = Interlocked.Increment(ref generation);
        CancelPending();
        var cancellation = requestCancellation = new CancellationTokenSource();
        var next = ApplyAfterAsync(pending, access, deviceInstance, targets, current, fullSync,
            streamMixVisible, observeStream, background, cancellation.Token);
        pending = next;
        return next;
    }

    public Task WaitForIdleAsync() => pending;

    public Task StopAsync(bool reconcileAll = true)
    {
        Interlocked.Increment(ref generation);
        if (reconcileAll) fullSync++;
        CancelPending();
        return pending;
    }

    private void CancelPending()
    {
        var cancellation = requestCancellation;
        requestCancellation = null;
        if (cancellation is null) return;
        cancellation.Cancel();
        // The pending worker may still register a delay with this token until it observes cancellation.
        _ = pending.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
    }

    private async Task<VirtualEndpointSyncResult> ApplyAfterAsync(Task previous, IEndpointVisibilityController controller, string instance,
        Dictionary<EndpointKey, bool> targets, long current, long sync, bool? streamMixVisible,
        bool observeStream, bool background, CancellationToken cancellation)
    {
        await previous.ConfigureAwait(false);
        if (Volatile.Read(ref generation) != current) return new([]);
        return await Task.Run(async () =>
        {
            var enabledCaptures = new List<EndpointKey>();
            bool? streamMixResolved = null;
            string? acceptedStreamEndpointId = null;
            bool activeStreamObserved = false;
            string? streamIssue = null;
            int? visibilityHResult = null;
            try
            {
                if (processedFullSync != sync)
                {
                    attempted.Clear();
                    processedFullSync = sync;
                }
                // The driver can reconnect before Windows finishes enumerating its endpoint pins.
                int attempts = background && observeStream ? 1 : 6;
                for (int attempt = 0; attempt < attempts && Volatile.Read(ref generation) == current; attempt++)
                {
                    var remaining = targets.Where(target => !attempted.TryGetValue(target.Key, out bool state) ||
                        state != target.Value).ToArray();
                    bool pendingStreamMix = streamMixVisible.HasValue && !streamMixResolved.HasValue;
                    if (remaining.Length == 0 && !pendingStreamMix) break;
                    var matches = controller.ReadVirtualEndpoints(instance)
                        .Where(entry => entry.Endpoint.Key.HasValue).ToLookup(entry => entry.Endpoint.Key!.Value);
                    if (pendingStreamMix && Volatile.Read(ref generation) == current)
                    {
                        var candidates = matches[EndpointKey.StreamMix].ToArray();
                        bool visible = streamMixVisible == true;
                        activeStreamObserved = candidates.Any(entry => entry.State == EndpointState.Active);
                        var desired = visible ? EndpointState.Active : EndpointState.Disabled;
                        if (candidates.Length == 0)
                        {
                            streamIssue = "missing";
                            // There is no active endpoint to hide. A later poll will catch delayed enumeration.
                            if (!visible) streamMixResolved = true;
                        }
                        else if (candidates.Length != 1)
                        {
                            streamIssue = "ambiguous";
                        }
                        else
                        {
                            var candidate = candidates[0];
                            streamIssue = "state not confirmed";
                            if (candidate.State == desired) streamMixResolved = true;
                            else if (!observeStream && acceptedStreamEndpointId != candidate.Endpoint.Id &&
                                Volatile.Read(ref generation) == current)
                            {
                                visibilityHResult = controller.SetVisibility(candidate.Endpoint, visible);
                                if (visibilityHResult == 0) acceptedStreamEndpointId = candidate.Endpoint.Id;
                                else streamIssue = "visibility request failed";
                            }
                        }
                        // If an already confirmed capture disappears, gate the DSP before attempting to expose it again.
                        if (observeStream && !streamMixResolved.HasValue) streamMixResolved = false;
                    }
                    foreach (var (key, visible) in remaining)
                    {
                        if (Volatile.Read(ref generation) != current) return new VirtualEndpointSyncResult(enabledCaptures.ToArray());
                        var candidates = matches[key].Take(2).ToArray();
                        if (candidates.Length != 1) continue;
                        var candidate = candidates[0];
                        var desired = visible ? EndpointState.Active : EndpointState.Disabled;
                        bool applied = candidate.State == desired || controller.SetVisibility(candidate.Endpoint, visible) == 0;
                        attempted[key] = visible;
                        if (applied && visible && key.Flow == AudioFlow.Capture) enabledCaptures.Add(key);
                    }
                    if ((!pendingStreamMix || streamMixResolved.HasValue) &&
                        remaining.All(target => attempted.TryGetValue(target.Key, out bool state) && state == target.Value) ||
                        attempt == attempts - 1) break;
                    await Task.Delay(350, cancellation).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return new VirtualEndpointSyncResult(enabledCaptures.ToArray());
            }
            catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                if (!background) CrashLog.Write("Windows virtual endpoint visibility", error);
                if (streamMixVisible.HasValue)
                {
                    streamIssue = "endpoint enumeration failed";
                    visibilityHResult = error.HResult;
                }
            }
            bool? resolved = streamMixVisible.HasValue && Volatile.Read(ref generation) == current ? streamMixResolved == true : null;
            return new VirtualEndpointSyncResult(enabledCaptures.ToArray(), resolved, activeStreamObserved,
                resolved == false ? streamIssue : null, resolved == false ? visibilityHResult : null);
        }).ConfigureAwait(false);
    }
}
