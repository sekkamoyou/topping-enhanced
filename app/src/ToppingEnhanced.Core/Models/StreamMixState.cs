namespace ToppingEnhanced.Core.Models;

public sealed record StreamMixState(bool Enabled, FaderState Master, FaderState[] Sends)
{
    private static readonly FaderState MutedSend = new(0, true);

    public static StreamMixState Default(int pairs) =>
        new(false, FaderState.Unity, Enumerable.Repeat(MutedSend, pairs).ToArray());

    public StreamMixState WithSend(int slot, FaderState send)
    {
        FaderState[] sends = [.. Sends];
        sends[slot] = send;
        return this with { Sends = sends };
    }

    internal StreamMixState WithPairCount(int pairs) => pairs == Sends.Length ? this : this with
    {
        Sends = Enumerable.Range(0, pairs).Select(slot => slot < Sends.Length ? Sends[slot] : MutedSend).ToArray()
    };

    internal bool IsValid(int pairs) => MixerState.IsValidFader(Master) && Sends?.Length == pairs &&
        Sends.All(MixerState.IsValidFader);
}
