namespace ToppingEnhanced.Core.Models;

public static class VirtualChannels
{
    public const int DefaultVirtualPairs = 6;
    public const int MinVirtualPairs = 1;
    public const int MaxVirtualPairs = 12;
    public const int StreamMixFirstOutput = MaxVirtualPairs * 2;
    public const int StreamMixCaptureProfile = 5 + MaxVirtualPairs + 1;

    public static bool ValidCount(int count) => count is >= MinVirtualPairs and <= MaxVirtualPairs;

    public static bool ValidSlots(int[] slots, int provisioned) => slots.Length <= provisioned &&
        slots.Distinct().Count() == slots.Length && slots.All(slot => slot >= 0 && slot < provisioned);

    public static PlaybackState ForDriver(PlaybackState playback, int provisioned, IReadOnlyCollection<int> activeSlots)
    {
        var expanded = playback.WithPairCount(provisioned);
        return expanded with
        {
            Channels = expanded.Channels.Select((pair, i) => activeSlots.Contains(i) ? pair :
                pair with { Bus = -1, Gain = pair.Gain with { Muted = true }, LoopbackEnabled = false }).ToArray(),
            StreamMix = expanded.StreamMix with { Sends = expanded.StreamMix.Sends.Select((send, i) =>
                activeSlots.Contains(i) ? send : send with { Muted = true }).ToArray() }
        };
    }

    public static int Detect(int inputs, int outputs)
    {
        if (inputs < 2 || outputs < 2) throw new IOException("No provisioned stereo virtual channels were found.");
        return Math.Clamp(Math.Min(inputs, outputs) / 2, MinVirtualPairs, MaxVirtualPairs);
    }

    public static bool HasStreamMix(int inputs, int outputs) =>
        inputs == StreamMixFirstOutput && outputs == StreamMixFirstOutput + 2;
}
