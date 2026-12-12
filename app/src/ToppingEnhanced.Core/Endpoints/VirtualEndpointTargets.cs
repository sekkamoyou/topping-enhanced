using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Endpoints;

public static class VirtualEndpointTargets
{
    public static Dictionary<EndpointKey, bool> ForPlayback(PlaybackState playback, IReadOnlyCollection<int> activeSlots,
        bool streamMixEnabled = false, bool streamMixAvailable = false)
    {
        var targets = new Dictionary<EndpointKey, bool>();
        for (int slot = 0; slot < playback.Channels.Length; slot++)
        {
            bool active = activeSlots.Contains(slot);
            targets.Add(EndpointKey.VirtualPlayback(slot), active);
            targets.Add(EndpointKey.VirtualCapture(slot), active && playback.Channels[slot].LoopbackEnabled);
        }
        if (streamMixAvailable) targets.Add(EndpointKey.StreamMix, streamMixEnabled);
        return targets;
    }
}
