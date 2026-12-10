using System.Text.Json.Serialization;
using ToppingEnhanced.Core.Dsp;

namespace ToppingEnhanced.Core.Models;

public enum MixBus { Monitor, Stream }
public sealed record FaderState(double Db, bool Muted)
{
    public static FaderState Unity { get; } = new(0, false);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Off { get; init; }
    public uint Gain => Muted || Off ? 0 : DspMixerProtocol.DbToGain(Db);
    public static FaderState FromGain(uint gain, FaderState fallback)
    {
        if (gain == 0) return fallback.Off ? fallback : fallback with { Muted = true };
        return new(Math.Clamp(DspMixerProtocol.GainToDb(gain), DspMixerProtocol.MinFaderDb, DspMixerProtocol.MaxFaderDb), false);
    }
}

public sealed record ChannelState(string Label, FaderState Monitor, FaderState Stream, bool Linked, bool DirectLoopback)
{
    public ChannelState WithLevel(MixBus bus, double requested, bool off = false)
    {
        double newLevel = Math.Clamp(requested, DspMixerProtocol.MinFaderDb, DspMixerProtocol.MaxFaderDb);
        if (!Linked) return bus == MixBus.Monitor
            ? this with { Monitor = Monitor with { Db = newLevel, Off = off } }
            : this with { Stream = Stream with { Db = newLevel, Off = off } };

        double current = bus == MixBus.Monitor ? Monitor.Db : Stream.Db;
        double lowest = Math.Min(Monitor.Db, Stream.Db);
        double lowerDelta = DspMixerProtocol.MinFaderDb - lowest;
        double delta = Math.Clamp(newLevel - current, lowerDelta,
            DspMixerProtocol.MaxFaderDb - Math.Max(Monitor.Db, Stream.Db));
        // Applying the shared delta can round one fader a few ULPs past a stop.
        FaderState Shift(FaderState fader)
        {
            double db = delta == lowerDelta && fader.Db == lowest ? DspMixerProtocol.MinFaderDb
                : Math.Clamp(fader.Db + delta, DspMixerProtocol.MinFaderDb, DspMixerProtocol.MaxFaderDb);
            return fader with { Db = db, Off = off && db == DspMixerProtocol.MinFaderDb };
        }
        return this with { Monitor = Shift(Monitor), Stream = Shift(Stream) };
    }
}

public sealed record MixerState(int MonitorOutputPair, int StreamOutputPair,
    FaderState MonitorMaster, FaderState StreamMaster, ChannelState[] Channels)
{
    public const int MonitorPairs = 4;

    public bool CanUseDirectLoopback(int channelIndex) => channelIndex > 0 && channelIndex != StreamOutputPair;

    public static MixerState Starter(int pairs = VirtualChannels.DefaultVirtualPairs) => new(0, 0, FaderState.Unity, FaderState.Unity,
        Enumerable.Range(0, pairs)
            .Select(i => new ChannelState(RoutingDisplay.PlaybackEndpoint(i), new(-18, false), new(0, i != 0), false, i != 0)).ToArray());

    public MixerState WithChannel(int index, ChannelState state)
    {
        var copy = (ChannelState[])Channels.Clone();
        copy[index] = state;
        return this with { Channels = copy };
    }

    public MixerState WithFaderPosition(MixBus bus, int? channelIndex, double position)
    {
        double db = DspMixerProtocol.SliderToDb(position);
        bool off = position < 0;
        if (channelIndex is int index) return WithChannel(index, Channels[index].WithLevel(bus, db, off));
        return bus == MixBus.Monitor
            ? this with { MonitorMaster = MonitorMaster with { Db = db, Off = off } }
            : this with { StreamMaster = StreamMaster with { Db = db, Off = off } };
    }

    public MixerState AtLevel(double db) => this with
    {
        MonitorMaster = FaderState.Unity,
        StreamMaster = FaderState.Unity,
        Channels = Channels.Select(channel => channel with { Monitor = new(db, false), Stream = new(db, false) }).ToArray()
    };

    public MixerState Balanced() => AtLevel(-6) with
    {
        Channels = Channels.Select(c => c with { Monitor = new(0, false), Stream = new(-6, false) }).ToArray()
    };

    public void Validate()
    {
        if (MonitorOutputPair is < 0 or >= MonitorPairs || Channels is null || StreamOutputPair < 0 || StreamOutputPair >= Channels.Length ||
            !VirtualChannels.ValidCount(Channels.Length) || !IsValidFader(MonitorMaster) || !IsValidFader(StreamMaster) ||
            Channels.Where((c, i) => c is null || string.IsNullOrWhiteSpace(c.Label) || c.Label.Length > 32 ||
                    !IsValidFader(c.Monitor) || !IsValidFader(c.Stream) || (i == 0 && c.DirectLoopback)).Any())
            throw new InvalidDataException("The preset contains an invalid route, label, or fader value.");
    }

    internal static bool IsValidFader(FaderState? value) => value is not null && double.IsFinite(value.Db) &&
        value.Db >= DspMixerProtocol.MinFaderDb && value.Db <= DspMixerProtocol.MaxFaderDb;
}
