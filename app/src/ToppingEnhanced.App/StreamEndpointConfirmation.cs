using System;

namespace ToppingEnhanced.App;

internal sealed class StreamEndpointConfirmation
{
    internal readonly record struct Request(long Revision, bool Visible, bool ObserveOnly);

    private long revision;
    private long nextCheck;
    private int failures;
    private bool loggedFailure;

    public bool Pending { get; private set; }
    public bool Ready { get; private set; }
    public string? Warning { get; private set; }

    public bool IsDue(long now) => !Pending && now >= nextCheck;

    public Request Begin(bool visible)
    {
        Pending = true;
        return new(++revision, visible, visible && Ready);
    }

    public void Reset()
    {
        revision++;
        Pending = Ready = loggedFailure = false;
        Warning = null;
        failures = 0;
        nextCheck = 0;
    }

    public bool Complete(Request request, VirtualEndpointSyncResult result, long now, out bool logFailure)
    {
        logFailure = false;
        if (request.Revision != revision || !Pending) return false;
        Pending = false;
        if (result.StreamMixResolved is null)
        {
            nextCheck = now;
            return false;
        }

        bool confirmed = result.StreamMixResolved == true;
        Ready = confirmed && request.Visible;
        if (confirmed)
        {
            failures = 0;
            loggedFailure = false;
            nextCheck = now + 10000;
            Warning = null;
            return true;
        }

        failures = Math.Min(failures + 1, 5);
        nextCheck = now + Math.Min(1000 << (failures - 1), 10000);
        Warning = request.Visible ? "StreamMixEndpointUnavailable" :
            result.ActiveStreamObserved ? "StreamMixHideFailed" : null;
        logFailure = Warning is not null && !loggedFailure;
        loggedFailure |= logFailure;
        return true;
    }
}
