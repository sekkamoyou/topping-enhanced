using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Hardware;

public sealed class ToppingE2x2OtgHardwareBackend : IHardwareControlBackend
{
    private readonly IHidTransport hid;
    private readonly IHardwareDriver driver;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim serial = new(1);
    private readonly Lock gate = new();
    private readonly Task reader;
    private readonly bool readOnly;
    private readonly HardwareStateStore? stateStore;
    private readonly TimeProvider clock;
    private static readonly TimeSpan MeterLifetime = TimeSpan.FromMilliseconds(500);
    private static readonly HardwareWorkspace EmptyWorkspace = new("", [], [], [], new Dictionary<ushort, int>());
    private readonly Dictionary<ushort, int> observed = new();
    private readonly Dictionary<ushort, (int Level, long ReceivedAt)> meters = new();
    private HardwareSnapshot? published;
    private HardwareWorkspace? publishedSource;
    private HardwareDriverState driverState;
    private HardwareWorkspace? workspace;
    private HardwareWorkspace? vendorWorkspace;
    private HardwareWorkspace scalarFallback;
    private bool connected = true;
    private bool armed;
    private long armRevision;
    private bool disposed;

    public ToppingE2x2OtgHardwareBackend(IHidTransport hid, IHardwareDriver driver, bool readOnly = false,
        HardwareStateStore? stateStore = null)
        : this(hid, driver, TimeProvider.System, readOnly, stateStore) { }

    internal ToppingE2x2OtgHardwareBackend(IHidTransport hid, IHardwareDriver driver, TimeProvider clock,
        bool readOnly = false, HardwareStateStore? stateStore = null)
    {
        this.hid = hid;
        this.driver = driver;
        this.readOnly = readOnly;
        this.stateStore = stateStore;
        this.clock = clock;
        driverState = driver.Read();
        scalarFallback = stateStore?.Merge(driverState.InstanceId, EmptyWorkspace, prune: false) ?? EmptyWorkspace;
        // No connect/handshake packet. Opening the shared input pipe is enough to observe traffic.
        reader = hid is Win32HidTransport device
            ? Task.Factory.StartNew(() => ReadBlockingAsync(device), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()
            : Task.Run(ReadReportsAsync);
    }

    public HardwareSnapshot Read()
    {
        lock (gate)
        {
            var source = workspace ?? scalarFallback;
            long now = clock.GetTimestamp();
            if (published is null || !ReferenceEquals(source, publishedSource) ||
                !ReferenceEquals(workspace, published.Workspace) || !ReferenceEquals(driverState, published.Driver) ||
                connected != published.Connected || armed != published.Armed || hid.DevicePath != published.DevicePath)
            {
                var values = new Dictionary<ushort, int>(source.Values);
                foreach (var entry in observed) values[entry.Key] = entry.Value;
                published = new(hid.DevicePath, connected, armed, driverState, workspace, values.AsReadOnly(), MeterLevels(now))
                {
                    Observed = new Dictionary<ushort, int>(observed).AsReadOnly()
                };
                publishedSource = source;
            }
            else if (!MetersMatch(published.Meters, now))
                published = published with { Meters = MeterLevels(now) };
            return published;
        }
    }

    // Equal levels may have newer timestamps. Check expiry even without a new HID report.
    private bool MetersMatch(IReadOnlyDictionary<ushort, int> levels, long now)
    {
        int count = 0;
        foreach (var (key, sample) in meters)
        {
            if (clock.GetElapsedTime(sample.ReceivedAt, now) > MeterLifetime) continue;
            if (!levels.TryGetValue(key, out int level) || sample.Level != level) return false;
            count++;
        }
        return count == levels.Count;
    }

    private IReadOnlyDictionary<ushort, int> MeterLevels(long now)
    {
        var levels = new Dictionary<ushort, int>(meters.Count);
        foreach (var (key, sample) in meters)
            if (clock.GetElapsedTime(sample.ReceivedAt, now) <= MeterLifetime) levels.Add(key, sample.Level);
        return levels.AsReadOnly();
    }

    public void Arm(bool enabled)
    {
        lock (gate)
        {
            if (enabled && readOnly) throw new InvalidOperationException("The hardware connection is read-only.");
            if (enabled && (!connected || disposed)) throw new IOException("The hardware is disconnected.");
            if (armed != enabled) armRevision++;
            armed = enabled;
        }
    }

    public void Import(HardwareWorkspace seed)
    {
        serial.Wait();
        try
        {
            lock (gate)
                if (armed) throw new InvalidOperationException("Turn off Hardware Control Mode before importing.");
            MergeWorkspace(seed);
        }
        finally { serial.Release(); }
    }

    public async ValueTask MergeWorkspaceAsync(HardwareWorkspace seed, CancellationToken cancellationToken = default)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { MergeWorkspace(seed); }
        finally { serial.Release(); }
    }

    private void MergeWorkspace(HardwareWorkspace seed)
    {
        var merged = seed;
        try { merged = stateStore?.Merge(driverState.InstanceId, seed, prune: !readOnly) ?? seed; }
        finally
        {
            lock (gate)
            {
                vendorWorkspace = seed;
                workspace = merged;
            }
        }
    }

    public async ValueTask RefreshAsync(CancellationToken cancellationToken = default)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = driver.Read();
            lock (gate) driverState = state;
        }
        finally { serial.Release(); }
    }

    public async ValueTask EditAsync(HardwareEdit edit, CancellationToken cancellationToken = default)
    {
        long authorization;
        lock (gate)
        {
            RequireArmed();
            authorization = armRevision;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await serial.WaitAsync(request.Token).ConfigureAwait(false);
        bool sending = false;
        bool committed = false;
        try
        {
            HardwareWorkspace? before;
            int? loopbackSource = null;
            lock (gate)
            {
                RequireArmed(authorization);
                before = workspace;
                if (edit.Section == HardwareSection.Output)
                {
                    var output = (HardwareOutput)edit.Index;
                    if (!Enum.IsDefined(output) || edit.Side is < -1 or > 1 ||
                        (edit.Field == HardwareField.LoopbackTap ? !IsLoopbackOutput(output) : edit.Bus != 0))
                        throw new ArgumentOutOfRangeException(nameof(edit));
                    if (output == HardwareOutput.Optical && (before is null || before.Outputs.Length <= edit.Index))
                        throw new InvalidOperationException("Import a workspace with S/PDIF OUT before editing this output.");
                    if (edit.Field == HardwareField.LoopbackTap && observed.TryGetValue(OutputSource(output), out int source))
                        loopbackSource = source;
                }
            }

            if (edit.Section == HardwareSection.Device && edit.Field is HardwareField.SampleRate or HardwareField.BufferSize)
            {
                lock (gate)
                {
                    RequireArmed(authorization);
                    if (edit.Field == HardwareField.SampleRate) driver.SetSampleRate(edit.Value);
                    else driver.SetBufferSize(edit.Value);
                }
                var state = driver.Read();
                lock (gate) driverState = state;
                return;
            }

            if (TryScalar(edit, out var scalar))
            {
                HidMessage? other = edit.Section == HardwareSection.Input && edit.Side == -1
                    ? new HidMessage(InputSwitch(HardwareInput.Analog2, (HardwareInputSwitch)(scalar.Selector & 0xff)), scalar.Value)
                    : null;
                var current = before ?? scalarFallback;
                var values = new Dictionary<ushort, int>(current.Values) { [scalar.Selector] = scalar.Value };
                sending = true;
                await SendAsync(scalar, authorization, request.Token).ConfigureAwait(false);
                if (other is { } packet && packet.Selector != scalar.Selector)
                {
                    await SendAsync(packet, authorization, request.Token).ConfigureAwait(false);
                    values[packet.Selector] = packet.Value;
                }
                var updated = current with { Values = values };
                lock (gate)
                {
                    if (before is null) scalarFallback = updated;
                    else workspace = updated;
                }
                committed = true;
                stateStore?.Save(driverState.InstanceId, before is null ? EmptyWorkspace : vendorWorkspace ?? before, current, updated);
                return;
            }

            if (before is null) throw new InvalidOperationException("Import a workspace before editing faders or linked controls.");
            var (changed, packets) = PlanEdit(before, edit, loopbackSource);
            foreach (var packet in packets)
            {
                sending = true;
                await SendAsync(packet, authorization, request.Token).ConfigureAwait(false);
            }
            lock (gate)
            {
                if (!sending) RequireArmed(authorization);
                workspace = changed;
            }
            committed = true;
            stateStore?.Save(driverState.InstanceId, vendorWorkspace ?? before, before, changed);
        }
        catch (Exception error) when (!committed && (error is IOException || sending && error is OperationCanceledException or InvalidOperationException))
        {
            lock (gate) { armRevision++; armed = false; workspace = null; }
            throw;
        }
        finally { serial.Release(); }
    }

    private static bool TryScalar(HardwareEdit edit, out HidMessage packet)
    {
        packet = default;
        ushort selector;
        if (edit.Section == HardwareSection.Input && edit.Field is HardwareField.Monitor or HardwareField.Phantom or HardwareField.Instrument)
        {
            if (edit.Side == -1 && edit.Index != (int)HardwareInput.Analog1)
                throw new ArgumentOutOfRangeException(nameof(edit));
            if (edit.Field == HardwareField.Phantom && !edit.Confirmed)
                throw new InvalidOperationException("Explicit phantom-power confirmation is required.");
            var control = edit.Field switch
            {
                HardwareField.Monitor => HardwareInputSwitch.Monitor,
                HardwareField.Phantom => HardwareInputSwitch.Phantom,
                _ => HardwareInputSwitch.Instrument
            };
            selector = InputSwitch((HardwareInput)edit.Index, control);
        }
        else if (edit.Section == HardwareSection.Output)
        {
            var output = (HardwareOutput)edit.Index;
            if (edit.Field == HardwareField.Source)
            {
                if (!SupportsOutputSource(output) || !SourceIds.Contains(edit.Value)) throw new ArgumentOutOfRangeException(nameof(edit));
                packet = new(OutputSource(output), edit.Value);
                return true;
            }
            if (edit.Field != HardwareField.PhoneGain && !SupportsMainGate(edit.Field)) return false;
            if (output != HardwareOutput.Main) throw new ArgumentOutOfRangeException(nameof(edit));
            selector = edit.Field == HardwareField.PhoneGain ? PhoneGain : MainGate(edit.Field);
        }
        else return false;

        if (edit.Value is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(edit));
        packet = new(selector, edit.Value);
        return true;
    }

    private static (HardwareWorkspace Changed, IEnumerable<HidMessage> Packets) PlanEdit(HardwareWorkspace state, HardwareEdit edit,
        int? loopbackSource)
    {
        switch (edit.Section)
        {
            case HardwareSection.Input when edit.Field is HardwareField.Level or HardwareField.Mute or HardwareField.Solo or HardwareField.Phase:
            {
                HardwareLevel[] changed = [.. state.Inputs];
                changed[edit.Index] = changed[edit.Index].Change(edit.Field, edit.Value);
                if (edit.Side == -1)
                {
                    if (edit.Index != (int)HardwareInput.Analog1) throw new ArgumentOutOfRangeException(nameof(edit));
                    int other = (int)HardwareInput.Analog2;
                    changed[other] = changed[other].Change(edit.Field, edit.Value);
                }
                var packets = InputPackets(state.Inputs).Zip(InputPackets(changed))
                    .Where(pair => pair.First.Value != pair.Second.Value || edit.Side == -1 &&
                        (pair.Second.Selector == InputGain(HardwareInput.Analog1) || pair.Second.Selector == InputGain(HardwareInput.Analog2)))
                    .Select(pair => pair.Second);
                return (state with { Inputs = changed }, packets);
            }
            case HardwareSection.Mix:
            {
                HardwareStereo[][] changed = [.. state.Mixes];
                HardwareStereo[] strip = [.. changed[edit.Bus]];
                strip[edit.Index] = strip[edit.Index].Change(edit);
                changed[edit.Bus] = strip;
                if (edit.Field == HardwareField.Mute && edit.Side == -1)
                    return (state with { Mixes = changed }, MixPackets(strip, edit.Bus).Skip(edit.Index * 4).Take(4));
                return (state with { Mixes = changed }, Delta(MixPackets(state.Mixes[edit.Bus], edit.Bus), MixPackets(strip, edit.Bus)));
            }
            case HardwareSection.Output when edit.Field == HardwareField.LoopbackTap:
                return PlanLoopbackTap(state, edit, loopbackSource);
            case HardwareSection.Output when edit.Field is HardwareField.Level or HardwareField.Link or HardwareField.Mute or HardwareField.Phase:
            {
                var output = (HardwareOutput)edit.Index;
                if (!SupportsOutputGain(output) || edit.Index >= state.Outputs.Length ||
                    edit.Field == HardwareField.Level && edit.Value != BoundOutputDb(output, edit.Value))
                    throw new ArgumentOutOfRangeException(nameof(edit));
                HardwareStereo[] changed = [.. state.Outputs];
                var previous = changed[edit.Index];
                bool physical = !IsLoopbackOutput(output);
                // Vendor OUT56 handler 0x11BA20 sends both coefficients when linking.
                bool linkPhysical = physical && edit is { Field: HardwareField.Link, Value: 1 };
                var current = linkPhysical ? previous.LinkPhysicalOutput() : previous.Change(edit);
                changed[edit.Index] = current;
                var updated = state with { Outputs = changed };
                bool bothSides = edit.Side == -1 || previous.Linked && edit.Field is HardwareField.Level or HardwareField.Mute;
                var packets = OutputPackets(current, output);
                if (edit.Field == HardwareField.Link) return (updated, linkPhysical ? packets : []);
                // Saved zero gain cannot establish that the selected hardware channel is silent.
                if (physical && edit is { Field: HardwareField.Mute, Value: 1 })
                    return (updated, bothSides ? packets : [OutputPacket(current, output, edit.Side)]);
                if (edit.Field == HardwareField.Mute && edit.Side == -1 || bothSides && previous != current)
                    return (updated, packets);
                return (updated, Delta(OutputPackets(previous, output), packets));
            }
            default: throw new ArgumentOutOfRangeException(nameof(edit));
        }
    }

    private static (HardwareWorkspace Changed, IEnumerable<HidMessage> Packets) PlanLoopbackTap(HardwareWorkspace state,
        HardwareEdit edit, int? observedSource)
    {
        var output = (HardwareOutput)edit.Index;
        if (!IsLoopbackOutput(output) || edit.Index >= state.Outputs.Length || edit.Bus is < 0 or > 3 || edit.Value is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(edit));

        int source = 7 + edit.Bus;
        ushort selector = OutputSource(output);
        int current = observedSource ?? state.Values.GetValueOrDefault(selector);
        if (edit.Value == 0 && current != source) return (state, []);

        HardwareStereo[] outputs = [.. state.Outputs];
        var strip = outputs[edit.Index];
        if (edit.Value == 0 || strip.Left.Muted && strip.Right.Muted)
            outputs[edit.Index] = strip.Change(edit with { Field = HardwareField.Mute, Side = -1, Value = 1 - edit.Value });

        // The hardware has no disconnected source selector. End a tap by muting
        // its output pair, and when assigning, set the source before restoring gain.
        List<HidMessage> packets = [];
        if (edit.Value == 1 && current != source) packets.Add(new(selector, source));
        packets.AddRange(Delta(OutputPackets(strip, output), OutputPackets(outputs[edit.Index], output)));
        var values = new Dictionary<ushort, int>(state.Values) { [selector] = source };
        return (state with { Outputs = outputs, Values = values }, packets);
    }

    private static IEnumerable<HidMessage> Delta(IEnumerable<HidMessage> before, IEnumerable<HidMessage> after) =>
        before.Zip(after).Where(pair => pair.First.Value != pair.Second.Value).Select(pair => pair.Second);

    private static IEnumerable<HidMessage> InputPackets(HardwareLevel[] inputs)
    {
        bool anySolo = inputs.Any(level => level.Solo);
        return inputs.Select((input, i) => new HidMessage(InputGain((HardwareInput)i),
            (anySolo ? input.Solo : !input.Muted) ? LinearGain(input.Db, input.Phase) : 0));
    }

    private static IEnumerable<HidMessage> MixPackets(HardwareStereo[] strips, int bus)
    {
        bool anySolo = strips.Any(strip => strip.Left.Solo || strip.Right.Solo);
        for (int source = 0; source < strips.Length; source++)
        for (int side = 0; side < 2; side++)
        {
            var level = strips[source].Side(side);
            for (int destination = 0; destination < 2; destination++)
                yield return new(MixGain(bus, source, side, destination), HardwareStereo.Audible(level, anySolo)
                    ? MatrixGain(level.Db, level.Pan, side, destination, level.Phase) : 0);
        }
    }

    private static IEnumerable<HidMessage> OutputPackets(HardwareStereo strip, HardwareOutput output)
    {
        for (int side = 0; side < 2; side++)
            yield return OutputPacket(strip, output, side);
    }

    private static HidMessage OutputPacket(HardwareStereo strip, HardwareOutput output, int side)
    {
        var level = strip.Side(side);
        return new(OutputGain(output, side), level.Muted ? 0 : LinearGain(BoundOutputDb(output, level.Db), level.Phase));
    }

    private async ValueTask SendAsync(HidMessage message, long authorization, CancellationToken token)
    {
        ValueTask write;
        lock (gate)
        {
            RequireArmed(authorization);
            observed.Remove(message.Selector);
            write = hid.WriteAsync(Encode(message), token);
        }
        await write.ConfigureAwait(false);
    }

    private void RequireArmed(long? authorization = null)
    {
        if (!connected || disposed) throw new IOException("The hardware is disconnected.");
        if (!armed) throw new InvalidOperationException("Turn on Hardware Control Mode before changing the device.");
        if (authorization.HasValue && authorization.Value != armRevision)
            throw new InvalidOperationException("Hardware Control Mode changed before the edit was sent. Try the control again.");
    }

    private async Task ReadBlockingAsync(Win32HidTransport device)
    {
        try { await device.ReadBlockingAsync(ProcessReport, lifetime.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException) { }
        finally { lock (gate) { connected = false; armed = false; } }
    }

    private void ProcessReport(ReadOnlySpan<byte> report)
    {
        if (!TryDecode(report, out var message)) return;
        lock (gate)
        {
            if (IsMeter(message.Selector)) meters[message.Selector] = (MeterDb(message.Value), clock.GetTimestamp());
            else if (IsStateFeedback(message) &&
                (!observed.TryGetValue(message.Selector, out int old) || old != message.Value))
            {
                observed[message.Selector] = message.Value;
                published = null;
            }
        }
    }

    private async Task ReadReportsAsync()
    {
        byte[] buffer = new byte[ReportLength];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                int length = await hid.ReadAsync(buffer, lifetime.Token).ConfigureAwait(false);
                if (length == 0) break;
                ProcessReport(buffer.AsSpan(0, length));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException) { }
        finally { lock (gate) { connected = false; armed = false; } }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            armed = false;
        }
        try
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            await reader.ConfigureAwait(false);
        }
        finally
        {
            await serial.WaitAsync().ConfigureAwait(false);
            try
            {
                try { await hid.DisposeAsync().ConfigureAwait(false); }
                finally { driver.Dispose(); }
            }
            finally { serial.Release(); lifetime.Dispose(); }
        }
    }
}
