using System.IO;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Native;

namespace ToppingEnhanced.App;

internal sealed class DspMetering(bool readOnly)
{
    private long nextPoll;
    private bool enabled;

    public (bool Enabled, string? Error) Refresh(PlaybackRouting routing, long now, bool newConnection, bool requested)
    {
        if (!newConnection && !requested && now < nextPoll) return (enabled, null);
        nextPoll = now + 1200;

        bool allowEnable = !readOnly && (newConnection || requested);
        try
        {
            enabled = routing.RefreshMetering(allowEnable);
            return (enabled, null);
        }
        catch (IOException error) when (allowEnable &&
            error is not TusbAudioException { IsDisconnected: true })
        {
            // A metering error must not take an otherwise usable mixer offline.
            enabled = false;
            return (false, error.Message);
        }
    }
}
