using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;

namespace ToppingEnhanced.App;

public partial class MainWindow
{
    private const long DeckMeterLifetimeMs = 500;
    private long? deckMeterSampleAt;
    private readonly bool streamDeckAllowed;
    private StreamDeckPipe? streamDeck;
    private int streamDeckGeneration;
    private bool streamDeckOptOutUnsaved;

    private void AddStreamDeckSetting(ContextMenu menu)
    {
        if (!streamDeckAllowed) return;
        var item = new MenuItem
        {
            Header = L10n.Text("StreamDeckSetting"),
            IsCheckable = true,
            IsChecked = streamDeck is not null,
            ToolTip = L10n.Text(StreamDeckPreferenceHelp)
        };
        item.Click += (_, _) =>
        {
            SetStreamDeckEnabled(item.IsChecked, StreamDeckProtocol.PipeName);
            item.IsChecked = streamDeck is not null;
            item.ToolTip = L10n.Text(StreamDeckPreferenceHelp);
        };
        menu.Items.Add(item);
    }

    private const string StreamDeckDisableSaveFailed = "StreamDeckDisableSaveFailed";
    private string StreamDeckPreferenceHelp => streamDeckOptOutUnsaved ? StreamDeckDisableSaveFailed : "StreamDeckHelp";

    private void SetStreamDeckEnabled(bool enabled, string pipeName)
    {
        if ((!streamDeckAllowed && !IsDeckPreviewPipe(pipeName)) || readOnly || closing || exiting) return;
        if (!enabled)
        {
            StopStreamDeck();
            streamDeckOptOutUnsaved = true;
        }
        else if (!StartStreamDeck(pipeName)) return;

        var previous = config;
        config = config with { StreamDeckEnabled = enabled };
        if (!SaveConfig() && enabled)
        {
            config = previous;
            StopStreamDeck();
        }
    }

    private void ClearUnsavedStreamDeckOptOut()
    {
        if (!streamDeckOptOutUnsaved) return;
        streamDeckOptOutUnsaved = false;
        if (persistentNotice?.Key != StreamDeckDisableSaveFailed) return;
        ClearPersistentNotice();
        RenderNotice();
    }

    private bool StartStreamDeck(string name)
    {
        if (streamDeck is not null) return true;
        int generation = ++streamDeckGeneration;
        try
        {
            streamDeck = new StreamDeckPipe(name,
                token => Dispatcher.InvokeAsync(StreamDeckSnapshot, DispatcherPriority.Background, token).Task,
                (command, token) => Dispatcher.InvokeAsync(() => ApplyStreamDeckAsync(command, token),
                    DispatcherPriority.Background, token).Task.Unwrap(),
                error => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => StreamDeckFailed(name, generation, error))));
            UpdatePolling();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StreamDeckFailed(name, generation, error);
            return false;
        }
    }

    private void StreamDeckFailed(string name, int generation, Exception error)
    {
        if (generation != streamDeckGeneration || name != StreamDeckProtocol.PipeName || !streamDeckAllowed || exiting || closing) return;
        StopStreamDeck();
        Report("StreamDeckUnavailable", error);
    }

    private void StopStreamDeck()
    {
        streamDeckGeneration++;
        streamDeck?.Dispose();
        streamDeck = null;
        previousSnapshot = null;
        previousInputs = default;
        previousMeters = null;
        UpdatePolling();
    }

    private bool IsDeckPreviewPipe(string name) =>
        preview && name.StartsWith("ToppingEnhanced.StreamDeck.test.", StringComparison.Ordinal);

    internal StreamDeckPipe QaStartStreamDeck(string name)
    {
        if (!IsDeckPreviewPipe(name) || !StartStreamDeck(name))
            throw new InvalidOperationException("An isolated Stream Deck preview pipe is required.");
        return streamDeck!;
    }

    internal bool QaSetStreamDeckEnabled(bool enabled, string name)
    {
        if (!IsDeckPreviewPipe(name) || readOnly)
            throw new InvalidOperationException("An isolated writable Stream Deck preview pipe is required.");
        SetStreamDeckEnabled(enabled, name);
        return streamDeck is not null;
    }

    internal Task QaConnectStreamDeckDevice(Func<IMixerBackend> factory)
    {
        if (!preview) throw new InvalidOperationException("An isolated mixer preview is required.");
        previewDevice = factory;
        retryAt = 0;
        return ExchangeAsync();
    }

    private bool DeckBusy => closing || exiting || changingPairs;
    private bool DeckOnline => online && !DeckBusy;

    private readonly record struct DeckInputs(PlaybackState State, PlaybackState Applied, int[] AppliedSlots,
        ChannelConfiguration Config, int Pairs, bool Online, bool Armed, bool StreamAvailable, bool EndpointReady,
        string Language, HardwareWorkspaceView.DeckState Hardware);
    private DeckInputs previousInputs;
    private PlaybackMeters? previousMeters;
    private DeckSnapshot? previousSnapshot;

    private DeckSnapshot StreamDeckSnapshot()
    {
        var meters = deckMeterSampleAt is long sampled && Environment.TickCount64 - sampled <= DeckMeterLifetimeMs
            ? lastMeters : null;
        var inputs = new DeckInputs(state, applied, appliedSlots, config, provisionedPairs, DeckOnline,
            hardware.IsArmed, streamMixAvailable, streamEndpoint.Ready, L10n.Language, hardware.ReadDeckState());
        if (previousSnapshot is not null && previousInputs == inputs && SameDeckMeters(previousMeters, meters))
            return previousSnapshot;

        var targets = new List<DeckTarget>(65);
        for (int slot = 0; slot < VirtualChannels.MaxVirtualPairs; slot++)
        {
            targets.Add(DescribeDspTarget($"virtual:{slot}", "virtual", slot, meters));
            targets.Add(DescribeDspTarget($"loopback:{slot}", "loopback", slot, meters));
            targets.Add(DescribeDspTarget($"send:{slot}", "send", slot, meters));
        }
        for (int bus = 0; bus < PlaybackState.BusCount; bus++)
            targets.Add(DescribeDspTarget($"bus:{bus}", "bus", bus, meters));
        targets.Add(DescribeDspTarget("stream", "stream", 0, meters));
        foreach (var target in hardware.DeckTargets(inputs.Hardware))
        {
            bool available = inputs.Online && target.Available;
            bool writable = available && !readOnly && target.Writable && inputs.Armed;
            targets.Add(available == target.Available && writable == target.Writable ? target :
                (target with { Available = available, Writable = writable }).WithMeterPeaks(target.PeakL, target.PeakR, target.Peak));
        }
        previousInputs = inputs;
        previousMeters = meters;
        return previousSnapshot = new(inputs.Online, !inputs.Armed, targets);
    }

    internal static bool SameDeckMeters(PlaybackMeters? a, PlaybackMeters? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.StreamMix == b.StreamMix &&
        a.Channels.AsSpan().SequenceEqual(b.Channels) && a.Buses.AsSpan().SequenceEqual(b.Buses) &&
        a.Loopbacks.AsSpan().SequenceEqual(b.Loopbacks);

    private DeckTarget DescribeDspTarget(string target, string kind, int index, PlaybackMeters? meters)
    {
        string name = kind switch
        {
            "bus" => EndpointName(EndpointKey.Bus(index)),
            "loopback" => EndpointName(EndpointKey.VirtualCapture(index)),
            "stream" => L10n.Text("StreamMixMaster"),
            _ => index < config.Playback.Channels.Length ? EndpointName(EndpointKey.VirtualPlayback(index)) : EndpointKey.VirtualPlayback(index).DefaultName
        };
        bool ready = DeckOnline && DeckDspReady(kind, index);
        var fader = ready ? ReadDeckFader(applied, kind, index) : null;
        var level = fader is null || meters is null ? null : kind switch
        {
            "virtual" => meters.Channels.ElementAtOrDefault(index),
            "loopback" => meters.Loopbacks.ElementAtOrDefault(index),
            "bus" => meters.Buses.ElementAtOrDefault(index),
            "stream" => meters.StreamMix,
            _ => null
        };
        return new DeckTarget(target, name, fader is not null, fader is not null && !readOnly,
            fader?.Db, fader?.Muted, fader?.Off, PlaybackState.SliderFloorDb, PlaybackState.SliderCeilingDb)
            .WithMeterPeaks(level?.Left, level?.Right);
    }

    private bool DeckDspReady(string kind, int index)
    {
        if (kind == "bus") return true;
        bool streamReady = state.StreamMix.Enabled && applied.StreamMix.Enabled && streamMixAvailable &&
            (!UsesWindowsStreamEndpoint || streamEndpoint.Ready);
        if (kind == "stream") return streamReady;
        if (!IsVisibleSlot(index) || !appliedSlots.Contains(index) || index >= applied.Channels.Length) return false;
        return kind switch
        {
            "virtual" => true,
            "loopback" => state.Channels[index].LoopbackEnabled && applied.Channels[index].LoopbackEnabled,
            "send" => streamReady,
            _ => false
        };
    }

    private async Task<string?> ApplyStreamDeckAsync(DeckCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (readOnly) return "read_only";
        if (DeckBusy) return "busy";
        switch (command.Op)
        {
            case "show": RestoreWindow(); return null;
            case "hide": Hide(); return null;
        }

        string target = command.Target!;
        string[] parts = target.Split(':');
        string kind = parts[0];
        if (kind is "input" or "output" or "hwloop" or "gate")
        {
            if (!DeckOnline || !hardware.IsConnected) return "offline";
            var entry = hardware.DeckTargets(hardware.ReadDeckState()).FirstOrDefault(candidate => candidate.Id == target);
            if (entry is null || !entry.Available) return "unavailable";
            if (!hardware.IsArmed) return "locked";
            if (!entry.Writable) return "unavailable";
            token.ThrowIfCancellationRequested();
            return await hardware.ApplyDeckAsync(target, command.Op, command.Db, command.Flag, token);
        }

        int index = parts.Length == 1 ? 0 : int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        // Wait before editing rather than queueing a requested gain across an in-flight DSP exchange.
        long deadline = Environment.TickCount64 + 2000;
        int epoch = connectionEpoch;
        while (exchange is not null)
        {
            if (DeckBusy || Environment.TickCount64 >= deadline) return "busy";
            await Task.Delay(15, token);
        }
        token.ThrowIfCancellationRequested();
        if (DeckBusy || applyLayout || applyPreset) return "busy";
        if (!online || epoch != connectionEpoch || resetDeviceSession) return "offline";
        if (!DeckDspReady(kind, index)) return "unavailable";
        if (activityPending) return "busy";
        if (command.Op == "set" && command.Db is < PlaybackState.SliderFloorDb or > PlaybackState.SliderCeilingDb)
            return "invalid_value";

        var before = ReadDeckFader(state, kind, index);
        var confirmed = ReadDeckFader(applied, kind, index);
        // Preserve an unsent UI edit instead of merging it into a command from a remote control.
        if (before != confirmed) return "busy";
        var next = command.Op switch
        {
            "adjust" => PlaybackState.AtDb(before, before.Db + command.Db!.Value),
            "set" => PlaybackState.AtDb(before, command.Db!.Value),
            "toggleMute" => before with { Muted = !before.Muted },
            "mute" => before with { Muted = command.Flag!.Value },
            _ => before
        };
        if (next == before) return null;

        var updated = WriteDeckFader(state, kind, index, next);
        SetState(updated);
        if (!ReferenceEquals(state, updated)) return "failed";
        bool appliedEdit = false;
        try
        {
            // Capture the edit at this exchange boundary. A canceled session cannot submit a queued write.
            await ExchangeAsync(token);
            appliedEdit = online && connectionEpoch == epoch && DeckDspReady(kind, index) &&
                ReadDeckFader(applied, kind, index) == next;
            if (!appliedEdit) return online ? "failed" : "offline";
            if (kind is "stream" or "send" && ReadDeckFader(state, kind, index) == next)
                SetStreamPreferences(state.StreamMix);
            return null;
        }
        finally
        {
            // Do not replay an unconfirmed Deck edit after USB loss or overwrite a newer local edit.
            if (!appliedEdit && (kind is "bus" or "stream" || index < state.Channels.Length) &&
                ReadDeckFader(state, kind, index) == next)
                DisplayPlayback(WriteDeckFader(state, kind, index, before));
        }
    }

    private static FaderState ReadDeckFader(PlaybackState playback, string kind, int index) => kind switch
    {
        "virtual" => playback.Channels[index].Gain,
        "loopback" => playback.Channels[index].Loopback,
        "send" => playback.StreamMix.Sends[index],
        "bus" => playback.Masters[index],
        "stream" => playback.StreamMix.Master,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static PlaybackState WriteDeckFader(PlaybackState playback, string kind, int index, FaderState gain) => kind switch
    {
        "virtual" => playback.WithChannel(index, playback.Channels[index] with { Gain = gain }),
        "loopback" => playback.WithChannel(index, playback.Channels[index] with { Loopback = gain }),
        "send" => playback with { StreamMix = playback.StreamMix.WithSend(index, gain) },
        "bus" => playback.WithMaster(index, gain),
        "stream" => playback with { StreamMix = playback.StreamMix with { Master = gain } },
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
