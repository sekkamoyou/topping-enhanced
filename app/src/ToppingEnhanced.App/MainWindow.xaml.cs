using System;
using System.ComponentModel;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Native;
using ToppingEnhanced.Core.Storage;
using Forms = System.Windows.Forms;
using static ToppingEnhanced.App.MixerUi;
using static ToppingEnhanced.Core.Dsp.DecibelDisplay;

namespace ToppingEnhanced.App;

public partial class MainWindow : Window
{
    private const string DefaultDawAlias = "DAW / ASIO";
    private const string SupportedDeviceModel = "E2x2 OTG";
    private const string PlaybackDragFormat = "ToppingEnhanced.PlaybackChannel";
    private sealed record StatusNotice(string Key, params object?[] Arguments)
    {
        public string Render() => L10n.Format(Key, Arguments.Select(value =>
            value is StatusNotice nested ? nested.Render() : value).ToArray());
    }
    private const int NoticeLifetimeMs = 5000;
    private readonly DispatcherTimer noticeTimer;
    private StatusNotice? persistentNotice;
    private StatusNotice? transientNotice;
    private StatusNotice? notice => persistentNotice ?? transientNotice;
    private bool persistentNoticeDismissed;
    private long? noticeDeadline;
    private string? connectionIssue;
    private readonly HashSet<string> reportedConnectionIssues = [];
    private sealed record ChannelView(Border Card, FaderControl Fader, LedMeter Meter, TextBlock EndpointTag, Button Remove);
    private sealed record DawView(Border Card, ContentControl Lock);
    private sealed record BusView(Grid Lane, StackPanel Cards, TextBlock Count, TextBlock Path, ToolTip RouteTip, Border Subtitle,
        InlineEndpointName Title, Button Options, Button Slot, ScrollViewer ChannelList, FaderControl Master, LedMeter Meter, DockPanel Body, DawView Daw);
    private sealed record Frame(string? Version, PlaybackState? Read, bool Applied, bool Metering, PlaybackMeters? Meters,
        RouteWeight[]? Map, Exception? Error = null, bool[]? Isolation = null, string? MeteringError = null,
        bool StreamMixAvailable = false, StreamPoolProvisioning? StreamPool = null, bool DeckSkipped = false,
        long? MeterSampleAt = null);
    private sealed record StreamSend(TextBlock Name, FaderControl Fader);
    private sealed record StreamView(FaderControl Master, LedMeter Meter, TextBlock EndpointStatus, ScrollViewer Sends,
        Dictionary<int, StreamSend> Channels);
    private readonly Dictionary<int, ChannelView> channels = [];
    private StreamView? streamView;
    private bool streamMixAvailable;
    private readonly StreamEndpointConfirmation streamEndpoint = new();
    private bool streamPreferencesDirty;
    private Action<ChannelConfiguration>? previewStreamPersistence;
    private bool rebuilding;
    private readonly BusView[] buses = new BusView[PlaybackState.BusCount];
    private readonly DispatcherTimer? timer;
    private readonly HardwareWorkspaceView hardware;
    private readonly IAudioEndpointRenamer? endpoints;
    private readonly WindowsEndpointAccess? endpointAccess;
    private readonly VirtualEndpointVisibility endpointVisibility;
    private readonly ChannelConfigStore? store;
    private readonly PresetStore? presets;
    private readonly Forms.NotifyIcon? tray;
    private readonly bool mock;
    private readonly bool preview;
    private readonly bool readOnly;
    private readonly DspMetering metering;
    private readonly HashSet<EndpointKey> renaming = [];
    private readonly HashSet<EndpointKey> endpointAvailable = [];
    private readonly List<InlineEndpointName> nameEditors = [];
    private bool readingEndpointNames;
    private bool refreshEndpointNames;
    private int connectionEpoch;
    private Func<IMixerBackend>? previewDevice;
    private HardwareSnapshot? previewRebuildSnapshot;

    // The exchange task is the only owner of these objects.
    private IMixerBackend? backend;
    private PlaybackRouting? routing;
    private long retryAt;
    private long topologyCheckAt;
    private bool deviceChanged;
    private bool resetDeviceSession;
    private bool recovering;
    private DeviceNotifications? deviceNotifications;
    private int provisionedPairs = VirtualChannels.DefaultVirtualPairs;
    private int[] appliedSlots = [];
    private bool activityPending;
    private long lastMapRead;
    private bool meterEnabled;
    private long nextIsolationRead;
    private bool enableMeters;
    private Task<Frame>? exchange;

    private ChannelConfiguration config = ChannelConfiguration.Default();
    private System.Drawing.Icon? trayIcon;
    private bool applyPreset;
    private bool applyingNames;
    private bool changingPairs;
    private bool resizeNoticePinned;
    private bool awaitingPoolUpgrade;
    private string? restartBlocker;
    private string? resizeBackupRoot;
    private StreamPoolProvisioning streamPool;
    private bool exchanged;
    private PlaybackState state = PlaybackState.Starter();
    private PlaybackState applied = PlaybackState.Starter();
    private ExchangePlan? exchangePlan;
    private bool rendering = true;
    private bool online;
    private bool closing;
    private bool exiting;
    private bool allowClose;
    private bool reread;
    private bool applyLayout;
    private bool[] dawIsolated = new bool[PlaybackState.BusCount];
    private Window? map;
    private TextBlock? mapKernel;
    private TextBlock? mapHardware;
    private RouteWeight[]? lastMap;
    private PlaybackMeters? lastMeters;
    private string? driverVersion;
    private bool allToFirstBus;

    private bool CanEditDsp => online && !readOnly && !changingPairs;
    private bool UsesWindowsStreamEndpoint => !readOnly && !preview && !mock;

    public MainWindow(bool mock = false, bool preview = false, bool readOnly = false, string? previewLanguage = null,
        int previewPairs = VirtualChannels.DefaultVirtualPairs)
        : this(mock, preview, readOnly, previewLanguage, previewPairs, null, null) { }

    internal MainWindow(ChannelConfigStore previewStore, IAudioEndpointRenamer previewRenamer, string previewLanguage)
        : this(false, true, false, previewLanguage, VirtualChannels.DefaultVirtualPairs, previewStore, previewRenamer) { }

    private MainWindow(bool mock, bool preview, bool readOnly, string? previewLanguage, int previewPairs,
        ChannelConfigStore? previewStore, IAudioEndpointRenamer? previewRenamer)
    {
        this.mock = mock;
        this.preview = preview;
        this.readOnly = readOnly;
        metering = new DspMetering(readOnly || preview);
        InitializeComponent();
        noticeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        noticeTimer.Tick += (_, _) => ExpireNotice(Environment.TickCount64);
        Closed += (_, _) =>
        {
            noticeTimer.Stop();
            StopStreamDeck();
        };
        endpointAccess = mock || preview ? null : new WindowsEndpointAccess();
        streamDeckAllowed = !readOnly && endpointAccess is { IsElevated: false };
        endpointVisibility = new VirtualEndpointVisibility(endpointAccess, readOnly, preview, mock);
        if (!preview)
        {
            var initial = MainWindowChrome.InitialSize(new(Width, Height), new(MinWidth, MinHeight), SystemParameters.WorkArea.Size);
            Width = initial.Width;
            Height = initial.Height;
            string? folder = mock ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "topping-enhanced", "mock") : null;
            store = new ChannelConfigStore(folder);
            presets = new PresetStore(folder);
            endpoints = endpointAccess is null ? null : new WindowsAudioEndpointRenamer(endpointAccess);
            try
            {
                config = store.Load();
                if (!store.Exists && presets.LoadState() is { } legacy) config = config.SaveActivePlayback(ImportLegacy(legacy));
                SynchronizeStartup();
            }
            catch (Exception error) when (Expected(error)) { Report("ConfigLoadFailed", error); }
        }

        if (preview)
        {
            store = previewStore;
            endpoints = previewRenamer;
            config = previewStore?.Load() ?? ChannelConfiguration.Default(previewPairs).EnsurePairs(VirtualChannels.MaxVirtualPairs);
        }
        ApplyLanguage(previewLanguage ?? config.Language);
        RefreshConnectionText();
        RenderNotice();
        state = preview && previewStore is null ? PreviewState(previewPairs).WithPairCount(VirtualChannels.MaxVirtualPairs) : config.Playback;
        applied = state;
        provisionedPairs = state.Channels.Length;
        streamMixAvailable = preview && previewPairs == VirtualChannels.MaxVirtualPairs;
        online = preview;
        hardware = new HardwareWorkspaceView(this, mock, preview, readOnly, Notify, LayoutChanged, HardwareDisconnected,
            VisibleSlots, slot => IsVisibleSlot(slot) ? state.Channels[slot] : null, UpdateChannel, () => CanEditDsp, bus => !state.IsDaw(bus) || dawIsolated[bus],
            EndpointName, CustomBusAlias, (key, size) => CreateNameEditor(key, size));
        BuildMixerView();
        WindowContent.SizeChanged += (_, _) => UpdateMixerSpacing();
        if (preview)
        {
            SetConnection("5.74");
            int[] sample = [-18, -8, -26, -15, -11, -31];
            var levels = Enumerable.Range(0, previewPairs).Select(i => PreviewLevel(sample[i % sample.Length])).ToArray();
            PushMeters(new(levels, new[] { -8, -15, -11, -31 }.Select(PreviewLevel).ToArray(), levels));
            return;
        }

        using (var iconResource = Application.GetResourceStream(new Uri("Assets/app.ico", UriKind.Relative)).Stream)
        using (var icon = new System.Drawing.Icon(iconResource, Forms.SystemInformation.SmallIconSize))
            trayIcon = (System.Drawing.Icon)icon.Clone();
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon,
            Text = L10n.Text("TrayTooltip"),
            Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip
            {
                ShowImageMargin = false, BackColor = DarkTrayRenderer.Surface,
                ForeColor = DarkTrayRenderer.Text,
                Renderer = new DarkTrayRenderer()
            }
        };
        tray.ContextMenuStrip.Opening += (_, _) => BuildTrayMenu();
        tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) RestoreWindow(); };
        tray.MouseDoubleClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) RestoreWindow(); };
        Closing += WindowClosing;
        timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) => _ = ExchangeAsync();
        IsVisibleChanged += (_, _) => UpdatePolling();
        StateChanged += (_, _) => UpdatePolling();
        if (streamDeckAllowed && config.StreamDeckEnabled) StartStreamDeck(StreamDeckProtocol.PipeName);
        UpdatePolling();
        timer.Start();
        hardware.Start();
    }

    private bool MixerVisible => IsVisible && WindowState != WindowState.Minimized;

    internal static (int DspMs, int HardwareMs, bool Sample) Polling(bool visible, bool deck) =>
        (visible || deck ? 34 : 250, visible || deck ? 65 : 250, visible || deck);

    private void UpdatePolling()
    {
        if (timer is null || closing || exiting) return;
        var poll = Polling(MixerVisible, streamDeck is not null);
        timer.Interval = TimeSpan.FromMilliseconds(poll.DspMs);
        hardware.SetPolling(poll.HardwareMs, MixerVisible);
    }

    private void BuildMixerView()
    {
        channels.Clear();
        streamView = null;
        StreamHost.Child = null;
        StreamHost.Visibility = Visibility.Collapsed;
        StreamDividerColumn.Width = StreamColumn.Width = new GridLength(0);
        HardwareHost.Content = hardware.Root;
        BusGrid.Children.Clear();
        BusGrid.ColumnDefinitions.Clear();
        AddMixerColumns(BusGrid, Enumerable.Repeat(new GridLength(1, GridUnitType.Star), buses.Length).ToArray());
        for (int i = 0; i < buses.Length; i++) buses[i] = CreateBus(i);
        foreach (int slot in VisibleSlots()) channels.Add(slot, CreateChannel(slot));
        Render(organize: true);
        UpdateMixerSpacing();
    }

    private void DisplayPlayback(PlaybackState next)
    {
        state = next;
        if (!channels.Keys.SequenceEqual(VisibleSlots())) RebuildMixer();
        else Render(organize: true);
        if (mapKernel is not null && lastMap is { } weights) mapKernel.Text = FormatMap(weights);
    }

    private int[] VisibleSlots() => config.VisibleSlots(Math.Min(provisionedPairs, state.Channels.Length));
    private bool IsVisibleSlot(int slot) => slot >= 0 && slot < provisionedPairs && slot < state.Channels.Length &&
        (config.ActiveVirtualSlots?.Contains(slot) ?? slot < VirtualChannels.DefaultVirtualPairs);

    private void RebuildMixer()
    {
        rebuilding = true;
        try
        {
            if (previewRebuildSnapshot is { } snapshot)
            {
                previewRebuildSnapshot = null;
                hardware.PreviewHardware(snapshot);
            }
            nameEditors.Clear();
            hardware.RebuildControls();
            BuildMixerView();
        }
        finally { rebuilding = false; }
        LayoutChanged();
    }

    private void HardwareDisconnected()
    {
        if (changingPairs || closing || mock || preview) return;
        resetDeviceSession |= online;
        retryAt = 0;
    }

    private void UpdateMixerSpacing()
    {
        bool compact = WindowContent.ActualHeight is > 0 and < 700;
        bool narrowStream = streamView is not null && WindowContent.ActualWidth is > 0 and < 1240;
        StreamColumn.Width = streamView is null ? new GridLength(0) :
            new GridLength(narrowStream ? .84 : 1, GridUnitType.Star);
        for (int i = 0; i < buses.Length; i++)
        {
            var bus = buses[i];
            // With Stream Mix visible, share only the height that routing text or a status needs.
            bus.Subtitle.Height = streamView is null ? 32 : double.NaN;
            bus.Master.Root.Margin = new Thickness(0, compact ? 2 : 13, 0, 0);
            bus.Meter.Margin = new Thickness(0, 8, 0, compact ? 3 : 14);
            bus.Body.Margin = new Thickness(0, compact ? 4 : 14, 0, 0);
            var column = (Border)bus.Lane.Parent;
            double gap = narrowStream ? 5 : 18;
            column.Padding = new Thickness(i == 0 ? 0 : gap, 16, i == buses.Length - 1 ? (streamView is null ? 0 : gap) : gap, 20);
        }
        if (streamView is { } stream)
        {
            stream.Master.Root.Margin = new Thickness(0, compact ? 2 : 13, 0, 0);
            stream.Meter.Margin = new Thickness(0, 8, 0, compact ? 3 : 14);
            stream.Sends.Margin = new Thickness(0, compact ? 4 : 14, 0, 0);
        }
    }

    private void ApplyLanguage(string preference)
    {
        var app = Application.Current;
        var resources = app is DesktopApp && app.Dispatcher == Dispatcher ? app.Resources : Resources;
        L10n.Apply(resources, preference, CultureInfo.CurrentUICulture);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(L10n.Language);
    }

    internal void ChangeLanguage(string preference)
    {
        if (preference is not ("auto" or "en" or "ko") || readOnly && !preview || config.Language == preference &&
            L10n.Language == L10n.Resolve(preference, CultureInfo.CurrentUICulture)) return;
        var previous = config;
        config = config with { Language = preference };
        if (!preview && !SaveConfig())
        {
            config = previous;
            return;
        }
        if (SettingsButton.ContextMenu is { } menu) menu.IsOpen = false;
        ApplyLanguage(preference);
        RenderNotice();
        RebuildMixer();
        RefreshConnectionText();
        SetModeLabel(allToFirstBus);
        PushMeters(lastMeters);
        if (tray is not null)
        {
            tray.Text = L10n.Text("TrayTooltip");
            BuildTrayMenu();
        }
        if (map is not null)
        {
            map.Close();
            ShowRoutingMap();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        // Register after WindowChrome so the caption correction can run before its hit test.
        base.OnSourceInitialized(e);
        if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is { } source)
        {
            MainWindowChrome.Attach(this, source, WindowContent, CaptionBar);
            if (!preview && !mock)
                deviceNotifications = new DeviceNotifications(source, () => { deviceChanged = true; retryAt = 0; });
        }
    }

    internal FrameworkElement PreviewContent => WindowContent;
    internal void QaShowDisconnected(bool reconnecting = true)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        recovering = reconnecting;
        online = false;
        SetConnection(null);
        ShowConnectionIssue(reconnecting ? "DeviceReconnectingNotice" : "DeviceOfflineNotice");
        var quietBuses = Enumerable.Repeat(StereoLevel.Quiet, PlaybackState.BusCount).ToArray();
        var quietChannels = Enumerable.Repeat(StereoLevel.Quiet, state.Channels.Length).ToArray();
        PushMeters(new(quietChannels, quietBuses, quietChannels));
        Render();
    }

    internal Task QaExchangeDevice(Func<IMixerBackend> connect)
    {
        if (!preview || !readOnly) throw new InvalidOperationException("A read-only preview window is required.");
        previewDevice = connect;
        retryAt = 0;
        reread = true;
        return ExchangeAsync();
    }

    internal void QaSetSlot(int slot, bool active)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        if (active) AddVirtualSlot(slot, state.FirstVirtualBus(), restore: true);
        else RemoveVirtualSlot(slot);
    }

    internal int[] QaVisibleSlots => channels.Keys.ToArray();
    internal ContextMenu QaModeMenu() => BuildModeMenu();
    internal Button QaRemoveButton(int slot) => channels[slot].Remove;
    internal void QaLoadLegacy(MixerState preset)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        ApplyLegacyPreset(preset);
    }

    internal void QaSnapshotOnNextRebuild(HardwareSnapshot snapshot)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        previewRebuildSnapshot = snapshot;
    }

    internal (string Label, string Toast, int Active, int Provisioned) QaDeviceStatus =>
        (ConnectionText.Text, ToastText.Text, channels.Count, provisionedPairs);

    internal void QaShowReconnected()
    {
        var levels = lastMeters;
        QaShowDisconnected();
        online = true;
        SetConnection("5.74");
        CompleteConnection();
        PushMeters(levels);
    }

    internal void QaShowNotice(string key, params object?[] arguments)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        Notify(key, arguments);
    }

    internal long? QaNoticeDeadline => noticeDeadline;
    internal void QaExpireNotice(long now)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        ExpireNotice(now);
    }
    internal FrameworkElement PreviewCaptionBar => CaptionBar;
    internal void SelectHardwareTab(HardwareTab tab) => hardware.SelectTab(tab);
    internal void SetHardwareExpanded(bool expanded) => hardware.Expand(expanded);
    internal Button QaAddChannelButton(int bus) => buses[bus].Slot;
    internal ScrollViewer QaChannelList(int bus) => buses[bus].ChannelList;
    internal FrameworkElement QaDawCard(int bus) => buses[bus].Daw.Card;
    internal ComboBox QaOutputPicker => hardware.MainOutputPicker;
    internal Button QaCaption => MaximizeCaption;
    internal ToolTip QaCaptionTip => MaximizeTip;
    internal Button QaBusMenuButton => buses[3].Options;
    internal Button QaBusMenuButtonAt(int bus) => buses[bus].Options;
    internal ContextMenu QaBusMenu() => ToggleMenu(buses[3].Options, () => BusMenu(3, buses[3].Options));
    internal Button QaModeButton => ModeButton;
    internal Button QaSettingsButton => SettingsButton;
    internal ContextMenu QaSettingsMenu() => BuildSettingsMenu();
    internal StreamMixState QaStreamMix => state.StreamMix;
    internal void QaObserveStreamPersistence(Action<ChannelConfiguration> save)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        previewStreamPersistence = save;
    }
    internal FrameworkElement QaStreamMixPane => StreamHost;
    internal void QaShowStreamMix()
    {
        if (!preview || !streamMixAvailable) throw new InvalidOperationException("A full preview pool is required.");
        QaEnableDaw();
        state = state with { StreamMix = state.StreamMix.WithSend(0, new(-6, false)).WithSend(1, new(2, false)) with { Enabled = true } };
        Render();
        if (lastMeters is { } levels) PushMeters(levels with { StreamMix = PreviewLevel(-14) });
    }
    internal ToggleButton QaProtectionButton => hardware.ProtectionButton;
    internal bool QaHasWordmark => CaptionWordmark.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: 280, PixelHeight: 36 };
    internal FrameworkElement QaFirstPlaybackCard => channels.Values.First().Card;
    internal GainSlider QaFirstPlaybackSlider => channels.Values.First().Fader.Slider;
    internal void QaBeginBusRename() => buses[3].Title.Begin();
    internal Task QaRenameEndpoint(EndpointKey key, string name, bool inlineEdit = false) => preview
        ? RenameEndpoint(key, name, inlineEdit)
        : throw new InvalidOperationException("The QA name is available only in preview.");
    internal void QaObserveEndpointName(EndpointKey key, string name)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        config = config.WithLiveName(key, AudioEndpointMatcher.DisplayName(key, name));
        state = WithCurrentAliases(WithCurrentNames(state));
        Render();
    }
    internal void QaAnalogIo(bool armed, bool linked = true, bool phantom = false) => hardware.PreviewAnalogIo(armed, linked, phantom);
    internal void QaMixStrips(bool armed) => hardware.PreviewMixStrips(armed);
    internal void QaHardware(HardwareSnapshot snapshot) => hardware.PreviewHardware(snapshot);
    internal void QaHardwareOutputs() => hardware.PreviewOutputs();
    internal void QaObserveOutputEdits(Func<HardwareEdit, HardwareSnapshot> apply) => hardware.ObservePreviewOutputEdits(apply);
    internal (Popup Input, Popup Pan) QaPopovers() => hardware.PreviewPopovers();
    internal Popup QaMixPan(int source) => hardware.PreviewMixPan(source);
    internal bool QaIsPopoverOpen(Button button) => hardware.PreviewPopoverIsOpen(button);
    internal Window QaRoutingMap()
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        using var memory = new MockMixerBackend(state.Channels.Length);
        var routes = new PlaybackRouting(memory);
        var projected = VirtualChannels.ForDriver(state, state.Channels.Length, VisibleSlots());
        routes.ApplyChanges(projected, projected, restorePreset: true);
        lastMap = routes.ReadMap();
        ShowRoutingMap();
        return map ?? throw new InvalidOperationException("The routing map did not open.");
    }
    internal void QaShowFullPlaybackLane()
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        state = state with { Channels = state.Channels.Select(channel => channel with { Bus = 0 }).ToArray() };
        QaEnableDaw();
    }

    internal void QaEnableDaw()
    {
        state = state.SetDaw(3, true);
        dawIsolated[3] = true;
        Render(organize: true);
    }

    internal void QaEndpointNames()
    {
        config = config.WithLocalName(EndpointKey.Analog, "Studio Mic")
            .WithLocalName(EndpointKey.Mobile, "Mobile Feed")
            .WithLocalName(EndpointKey.Loopback(1), "Processed Mic")
            .WithLocalName(EndpointKey.VirtualCapture(0), "Studio Capture");
        QaEnableDaw();
    }

    private static StereoLevel PreviewLevel(int db) => new(db, db - 4);
    private static PlaybackState PreviewState(int pairs)
    {
        var state = PlaybackState.Starter(pairs);
        double[] db = [0, 2, -4, -8, -3, -12];
        int[] buses = [0, 0, 1, 1, 2, 2];
        return state with
        {
            Channels = state.Channels.Select((channel, index) => channel with
            {
                Bus = buses[index % buses.Length],
                Gain = new(db[index % db.Length], index == 5),
                LoopbackEnabled = index % 2 == 0
            }).ToArray(),
            Masters = [FaderState.Unity, new(-0.0111, false), FaderState.Unity, new(-4, false)]
        };
    }

    private static PlaybackState ImportLegacy(MixerState legacy)
    {
        var result = PlaybackState.Starter(legacy.Channels.Length);
        for (int i = 0; i < result.Channels.Length; i++)
        {
            var channel = legacy.Channels[i];
            var playback = new PlaybackChannel(channel.Label, legacy.MonitorOutputPair, channel.Monitor,
                channel.DirectLoopback && legacy.CanUseDirectLoopback(i) || i == legacy.StreamOutputPair && channel.Stream.Gain > 0,
                i == legacy.StreamOutputPair ? channel.Stream : FaderState.Unity);
            result = result.WithChannel(i, playback);
        }
        return result.WithMaster(legacy.MonitorOutputPair, legacy.MonitorMaster);
    }

    private BusView CreateBus(int index)
    {
        var lane = new Grid { AllowDrop = true, Background = Brushes.Transparent };
        lane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lane.RowDefinitions.Add(new RowDefinition());
        PutMixerColumn(BusGrid, index, lane);

        var header = new StackPanel();
        var heading = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        heading.Height = 26;
        var key = EndpointKey.Bus(index);
        var busTitle = CreateNameEditor(key, 16);
        busTitle.RevealOnHover(heading);
        busTitle.Margin = new Thickness(0, 0, 5, 0);
        Put(heading, busTitle);
        var count = Text("", 12, "MutedTone");
        Put(heading, count, 1);
        var options = new Button { Style = (Style)FindResource("IconButton"),
            Content = new System.Windows.Shapes.Path
            {
                Width = 14, Height = 10, Fill = Tone("MutedTone"), Data = (Geometry)FindResource("BusMenuIcon")
            },
            Margin = new Thickness(5, 0, 0, 0), ToolTip = L10n.Text("BusOptions") };
        Accessible(options, L10n.Format("BusOptionsName", Bus(index)));
        options.Click += (_, _) => ToggleMenu(options, () => BusMenu(index, options));
        Put(heading, options, 2);
        header.Children.Add(heading);

        var path = Text("", 11, "MutedTone");
        path.TextWrapping = TextWrapping.Wrap;
        path.LineHeight = 14;
        path.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        path.VerticalAlignment = VerticalAlignment.Top;
        var routeTip = new ToolTip();
        var routeIcon = new System.Windows.Shapes.Path { Style = (Style)FindResource("BusRouteIcon") };
        var route = GridWithColumns(GridLength.Auto, new(1, GridUnitType.Star));
        route.VerticalAlignment = VerticalAlignment.Top;
        route.Margin = new Thickness(0, 3, 0, 0);
        route.ToolTip = routeTip;
        Put(route, routeIcon);
        Put(route, path, 1);
        var subtitle = new Border { Height = 32, MaxHeight = 32, Child = route };
        header.Children.Add(MixerRouteBand(subtitle));

        var fader = new FaderControl(L10n.Format("BusMaster", Bus(index)), readingGap: 12);
        fader.Root.Margin = new Thickness(0, 13, 0, 0);
        Wire(fader, () => state.Masters[index], gain => SetState(state.WithMaster(index, gain)));
        header.Children.Add(fader.Root);
        var masterMeter = new LedMeter(segmentHeight: 6) { Margin = new Thickness(0, 8, 0, 14) };
        header.Children.Add(masterMeter);
        header.Children.Add(Divider());
        Put(lane, header);


        var flow = new StackPanel();
        var slot = new Button { Content = L10n.Text("AddChannel"), Style = (Style)FindResource("AddChannelButton") };
        slot.Click += (_, _) => ToggleMenu(slot, () =>
        {
            var menu = Menu(slot);
            AddVirtualChannelMenu(menu, index);
            foreach (int channel in VisibleSlots().Where(i => state.Channels[i].Bus != index))
                Item(menu, PlaybackEndpointLabel(channel), () => Move(channel, index), CanEditDsp);
            return menu;
        });

        bool IsChannelDrag(DragEventArgs args) => CanEditDsp && !state.IsDaw(index) && args.Data.GetDataPresent(PlaybackDragFormat, false) &&
            args.Data.GetData(PlaybackDragFormat, false) is int i && IsVisibleSlot(i) && state.Channels[i].Bus != index;
        lane.DragOver += (_, args) =>
        {
            bool valid = IsChannelDrag(args);
            args.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
            slot.Tag = valid;
            args.Handled = true;
        };
        lane.DragLeave += (_, _) => slot.Tag = false;
        lane.Drop += (_, args) =>
        {
            slot.Tag = false;
            if (IsChannelDrag(args) && args.Data.GetData(PlaybackDragFormat, false) is int channel) Move(channel, index);
            args.Handled = true;
        };
        var list = new ScrollViewer { Content = flow, Style = (Style)FindResource("VirtualChannelList"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(slot, Dock.Bottom);
        content.Children.Add(slot);
        content.Children.Add(list);
        Put(lane, content, row: 1);
        return new(lane, flow, count, path, routeTip, subtitle, busTitle, options, slot, list, fader, masterMeter, content, CreateDawCard(index));
    }

    private static Grid MixerRouteBand(FrameworkElement content)
    {
        var band = new Grid();
        band.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = "MixerRoute" });
        band.Children.Add(content);
        return band;
    }

    private StreamView CreateStreamView()
    {
        var lane = new Grid();
        lane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lane.RowDefinitions.Add(new RowDefinition());
        var header = new StackPanel();
        var title = Text(L10n.Text("StreamMixTitle"), 16, bold: true);
        title.ToolTip = L10n.Text("StreamMixCaptureHint");
        header.Children.Add(new Border { Height = 26, Child = title });
        var endpointStatus = Text("", 11, "MutedTone");
        endpointStatus.TextWrapping = TextWrapping.Wrap;
        endpointStatus.LineHeight = 14;
        endpointStatus.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        endpointStatus.MaxHeight = 29;
        endpointStatus.Margin = new Thickness(0, 3, 0, 0);
        endpointStatus.Visibility = Visibility.Collapsed;
        header.Children.Add(MixerRouteBand(endpointStatus));
        var master = new FaderControl(L10n.Text("StreamMixMaster"), readingGap: 12);
        Wire(master, () => streamMixAvailable && state.StreamMix.Enabled ? state.StreamMix.Master : null,
            gain => SetStreamPreferences(state.StreamMix with { Master = gain }));
        header.Children.Add(master.Root);
        var meter = new LedMeter(segmentHeight: 6);
        header.Children.Add(meter);
        header.Children.Add(Divider());
        Put(lane, header);
        var list = new StackPanel();
        var scroll = new ScrollViewer { Content = list, Style = (Style)FindResource("VirtualChannelList"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false };
        Accessible(scroll, L10n.Text("StreamMixSends"));
        Put(lane, scroll, row: 1);

        var sends = new Dictionary<int, StreamSend>();
        foreach (int slot in VisibleSlots())
        {
            var card = CreateMixerCard();
            card.Margin = new Thickness(0, 0, 0, 8);
            var body = new StackPanel();
            card.Child = body;
            var name = Text("", 13, bold: true);
            body.Children.Add(name);
            var fader = new FaderControl(L10n.Format("StreamMixSend", Endpoint(slot)));
            body.Children.Add(fader.Root);
            Wire(fader, () => streamMixAvailable && state.StreamMix.Enabled && IsVisibleSlot(slot) ? state.StreamMix.Sends[slot] : null,
                gain => SetStreamPreferences(state.StreamMix.WithSend(slot, gain)));
            list.Children.Add(card);
            sends.Add(slot, new(name, fader));
        }
        if (list.Children.Count == 0) list.Children.Add(Text(L10n.Text("StreamMixEmpty"), 12, "MutedTone"));
        StreamHost.Child = lane;
        return new(master, meter, endpointStatus, scroll, sends);
    }

    private void RenderStreamMix()
    {
        bool show = streamMixAvailable && state.StreamMix.Enabled;
        bool structureChanged = show != (streamView is not null);
        if (structureChanged)
        {
            streamView = show ? CreateStreamView() : null;
            if (!show) StreamHost.Child = null;
            StreamHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            StreamDividerColumn.Width = new GridLength(show ? 1 : 0);
            UpdateMixerSpacing();
        }
        if (streamView is not { } stream) return;
        RenderStreamEndpointStatus(stream.EndpointStatus, streamEndpoint, UsesWindowsStreamEndpoint);
        stream.Master.Display(state.StreamMix.Master);
        stream.Master.Root.IsEnabled = CanEditDsp;
        stream.Meter.Push(lastMeters?.StreamMix ?? StereoLevel.Quiet);
        foreach (var (slot, send) in stream.Channels)
        {
            send.Name.Text = EndpointName(EndpointKey.VirtualPlayback(slot));
            send.Name.ToolTip = send.Name.Text;
            send.Fader.Display(state.StreamMix.Sends[slot]);
            send.Fader.Root.IsEnabled = CanEditDsp;
        }
    }

    internal static void RenderStreamEndpointStatus(TextBlock status, StreamEndpointConfirmation endpoint, bool verifyEndpoint)
    {
        bool failed = endpoint.Warning is not null;
        bool checking = verifyEndpoint && !endpoint.Ready;
        status.Visibility = failed || checking ? Visibility.Visible : Visibility.Collapsed;
        status.Text = failed ? L10n.Text("StreamMixEndpointProblem") :
            checking ? L10n.Text("StreamMixEndpointChecking") : "";
        status.ToolTip = failed ? L10n.Text(endpoint.Warning!) : checking ? status.Text : null;
        status.Foreground = Tone(failed ? "AmberTone" : "MutedTone");
    }

    private Border CreateMixerCard() => new() { Style = (Style)FindResource("MixerCard") };

    private DawView CreateDawCard(int bus)
    {
        var card = CreateMixerCard();
        var content = new StackPanel();
        card.Child = content;
        var heading = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        var title = Text(DefaultDawAlias, 14, bold: true);
        title.MinHeight = 24;
        Put(heading, title);
        var badge = new ContentControl { Content = L10n.Text("DawLocked"), Style = (Style)FindResource("DawLockBadge") };
        Put(heading, badge, 1);
        content.Children.Add(heading);
        var controls = hardware.DawControls(bus, () => state.IsDaw(bus) && dawIsolated[bus]);
        controls.Margin = new Thickness(0, 8, 0, 0);
        content.Children.Add(controls);
        return new(card, badge);
    }


    private ContextMenu BusMenu(int bus, Button anchor)
    {
        var menu = Menu(anchor);
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (popup, target, _) =>
        [
            new(new Point(target.Width - popup.Width, target.Height), PopupPrimaryAxis.Horizontal),
            new(new Point(target.Width - popup.Width, -popup.Height), PopupPrimaryAxis.Horizontal)
        ];
        bool daw = state.IsDaw(bus);
        Item(menu, L10n.Text("SwitchVirtualMix"), () => SetState(state.SetDaw(bus, false), organize: true), CanEditDsp && daw);
        Item(menu, L10n.Text("SwitchDaw"), () => SetState(state.SetDaw(bus, true), organize: true), CanEditDsp && !daw);
        if (!daw) AddVirtualChannelMenu(menu, bus);
        var key = EndpointKey.Bus(bus);
        Item(menu, L10n.Text("RenameBus"), buses[bus].Title.Begin, CanRename(key));
        if (CanRestoreName(key)) Item(menu, L10n.Text("RestoreWindowsName"), () => _ = RenameEndpoint(key, EndpointName(key)));
        if (daw)
        {
            menu.Items.Add(MenuSeparator());
            Item(menu, L10n.Text("UnblockVirtualChannels"), () => SetState(state.SetDaw(bus, false), organize: true), CanEditDsp);
            if (!dawIsolated[bus]) Item(menu, L10n.Text("ReapplyIsolation"), () => applyLayout = true, CanEditDsp);
        }
        return menu;
    }

    private InlineEndpointName CreateNameEditor(EndpointKey key, double size)
    {
        var view = new InlineEndpointName(key, size, () => EndpointName(key), () => CanEditName(key),
            name => RenameEndpoint(key, name, inlineEdit: true), message => Notify(message), readOnly);
        nameEditors.Add(view);
        return view;
    }

    private ChannelView CreateChannel(int index)
    {
        var frame = CreateMixerCard();
        var content = new StackPanel();
        frame.Child = content;

        frame.Margin = new Thickness(0, 0, 0, 8);
        var heading = GridWithColumns(new(16), new(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        content.Children.Add(heading);
        var grip = new UniformGrid { Columns = 2, Rows = 3, Width = 8, Height = 14,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.SizeAll,
            Background = Brushes.Transparent, ToolTip = L10n.Text("DragChannel") };
        for (int i = 0; i < 6; i++) grip.Children.Add(new Ellipse { Width = 2, Height = 2, Fill = Tone("MutedTone") });
        Put(heading, grip);
        var key = EndpointKey.VirtualPlayback(index);
        var name = CreateNameEditor(key, 14);
        name.ReservesPencilSpace = true;
        name.RevealOnHover(frame);
        Put(heading, name, 1);
        var endpoint = Number(Endpoint(index), 11.5, "TertiaryTone");
        endpoint.Margin = new Thickness(5, 0, 2, 0);
        Put(heading, endpoint, 2);
        var remove = new Button { Style = (Style)FindResource("RemoveVirtualChannelButton"), ToolTip = L10n.Text("RemoveVirtualChannel"), Tag = frame };
        Accessible(remove, L10n.Text("RemoveVirtualChannel"));
        remove.Click += (_, _) => RemoveVirtualSlot(index);
        Put(heading, remove, 3);
        frame.MouseRightButtonUp += (_, args) =>
        {
            if (!IsVisibleSlot(index)) return;
            var menu = Menu(frame);
            menu.Placement = PlacementMode.MousePoint;
            Item(menu, L10n.Text("RenameEndpoint"), name.Begin, CanEditName(key));
            if (CanRestoreName(key)) Item(menu, L10n.Text("RestoreWindowsName"), () => _ = RenameEndpoint(key, EndpointName(key)));
            var move = new MenuItem { Header = L10n.Text("MoveVirtualChannel"), IsEnabled = CanEditDsp };
            for (int bus = 0; bus < buses.Length; bus++)
            {
                int destination = bus;
                if (!state.IsDaw(bus) && state.Channels[index].Bus != bus)
                    Item(move, EndpointName(EndpointKey.Bus(bus)), () => Move(index, destination));
            }
            move.IsEnabled &= move.HasItems;
            menu.Items.Add(move);
            Item(menu, L10n.Text("RemoveVirtualChannel"), () => RemoveVirtualSlot(index), CanEditDsp);
            menu.IsOpen = true;
            args.Handled = true;
        };

        Point? dragStart = null;
        grip.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (CanEditDsp) { dragStart = args.GetPosition(this); grip.CaptureMouse(); }
        };
        grip.PreviewMouseLeftButtonUp += (_, _) => { dragStart = null; grip.ReleaseMouseCapture(); };
        grip.LostMouseCapture += (_, _) => dragStart = null;
        grip.PreviewMouseMove += (_, args) =>
        {
            if (dragStart is not Point start || args.LeftButton != MouseButtonState.Pressed) return;
            Point now = args.GetPosition(this);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragStart = null;
            grip.ReleaseMouseCapture();
            DragDrop.DoDragDrop(grip, new DataObject(PlaybackDragFormat, index), DragDropEffects.Move);
        };

        var fader = new FaderControl(Endpoint(index), readingGap: 12);
        Wire(fader, () => IsVisibleSlot(index) ? state.Channels[index].Gain : null,
            gain => UpdateChannel(index, state.Channels[index] with { Gain = gain }));
        content.Children.Add(fader.Root);
        var meter = new LedMeter { Margin = new Thickness(0, 8, 0, 0) };
        content.Children.Add(meter);
        return new(frame, fader, meter, endpoint, remove);
    }

    private void Wire(FaderControl control, Func<FaderState?> read, Action<FaderState> change)
    {
        control.Slider.ValueChanged += (_, _) =>
        {
            if (!rendering && CanEditDsp && read() is { } gain) change(PlaybackState.AtDb(gain, control.Slider.Value));
        };
        control.Mute!.Click += (_, _) =>
        {
            if (!rendering && CanEditDsp && read() is { } gain) change(gain with { Muted = control.Mute.IsChecked == true });
        };
    }

    private void Move(int index, int bus)
    {
        if (!CanEditDsp || !IsVisibleSlot(index) || state.IsDaw(bus)) return;
        // Retain mute/off for a muted channel moved between lanes. Assigning an unused
        // channel is also an explicit request to connect it.
        var next = state.Move(index, bus);
        if (state.Channels[index].Bus == -1 && bus != -1)
            next = next.WithChannel(index, next.Channels[index] with { Gain = next.Channels[index].Gain with { Muted = false } });
        SetModeLabel(false);
        SetState(next, organize: true);
    }

    private void UpdateChannel(int index, PlaybackChannel channel)
    {
        if (IsVisibleSlot(index)) SetState(state.WithChannel(index, channel));
    }
    private void SetState(PlaybackState changed, bool organize = false)
    {
        if (closing || !CanEditDsp) return;
        try { changed.Validate(); }
        catch (InvalidDataException error)
        {
            CrashLog.Write("Mixer state update rejected", error);
            Notify("InvalidMixerState");
            Render();
            return;
        }
        for (int bus = 0; bus < buses.Length; bus++)
            if (state.IsDaw(bus) != changed.IsDaw(bus)) dawIsolated[bus] = false;
        if (changed.Channels.Length != state.Channels.Length || !channels.Keys.SequenceEqual(VisibleSlots()))
            DisplayPlayback(changed);
        else
        {
            state = changed;
            Render(organize);
        }
    }

    private void Render(bool organize = false)
    {
        rendering = true;
        try
        {
            if (organize)
            {
                foreach (var bus in buses) bus.Cards.Children.Clear();
                foreach (var (slot, view) in channels)
                {
                    if (!IsVisibleSlot(slot)) continue;
                    int bus = state.Channels[slot].Bus;
                    view.Card.Margin = new Thickness(0, 0, 0, 8);
                    if (bus >= 0) buses[bus].Cards.Children.Add(view.Card);
                }
                for (int i = 0; i < buses.Length; i++)
                {
                    var bus = buses[i];
                    bool daw = state.IsDaw(i);
                    if (daw) bus.Cards.Children.Add(bus.Daw.Card);
                    if (bus.Cards.Children.Count > 0 && bus.Cards.Children[^1] is FrameworkElement last)
                        last.Margin = new Thickness(0);
                    bus.Slot.Visibility = daw ? Visibility.Collapsed : Visibility.Visible;
                    bus.ChannelList.Margin = !daw && bus.Cards.Children.Count > 0 ? new Thickness(0, 0, 0, 8) : new Thickness(0);
                    bus.Lane.AllowDrop = !daw;
                }
            }
            foreach (var (slot, view) in channels)
            {
                if (!IsVisibleSlot(slot)) continue;
                var channel = state.Channels[slot];
                view.Fader.Display(channel.Gain);
                view.Fader.Root.IsEnabled = CanEditDsp;
                view.Remove.IsEnabled = CanEditDsp;
                view.EndpointTag.Visibility = HasDistinctName(EndpointName(EndpointKey.VirtualPlayback(slot)), view.EndpointTag.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            for (int i = 0; i < buses.Length; i++)
            {
                buses[i].Master.Display(state.Masters[i]);
                buses[i].Master.Root.IsEnabled = CanEditDsp;
                var daw = buses[i].Daw;
                daw.Lock.Content = dawIsolated[i] ? L10n.Text("DawLocked") : L10n.Text("VerifyIsolation");
                daw.Lock.Foreground = Tone(dawIsolated[i] ? "TextTone" : "AmberTone");
            }
            RenderStreamMix();
            foreach (var editor in nameEditors) editor.RefreshName();
            LayoutChanged();
        }
        finally { rendering = false; }
    }

    private void LayoutChanged()
    {
        if (rebuilding || hardware is null || buses[0] is null) return;
        var slots = VisibleSlots();
        var assigned = Enumerable.Range(0, buses.Length)
            .Select(bus => state.IsDaw(bus) ? [BusAlias(bus)] : slots
                .Where(i => state.Channels[i].Bus == bus).Select(i => EndpointName(EndpointKey.VirtualPlayback(i))).ToArray()).ToArray();
        for (int i = 0; i < buses.Length; i++)
        {
            var (summary, details) = hardware.BusPath(i);
            buses[i].Count.Text = state.IsDaw(i) ? L10n.Text("DropLocked") : L10n.Format("ChannelCount", assigned[i].Length);
            buses[i].Count.ToolTip = state.IsDaw(i) ? L10n.Text("DawMode") : null;
            buses[i].Path.Text = summary;
            buses[i].RouteTip.Content = details;
        }
        hardware.ShowAssignments(assigned);
        if (mapHardware is not null) mapHardware.Text = DescribeSignalFlow();
    }

    private string BusAlias(int bus) => state.BusSettings(bus).Alias is { Length: > 0 } alias ? alias : DefaultDawAlias;

    private string? CustomBusAlias(int bus)
    {
        var key = EndpointKey.Bus(bus);
        string name = EndpointName(key);
        return config.HasLocalName(key) && name != key.HardwareLabel ? name : null;
    }

    private string DescribeSignalFlow()
    {
        var daw = Enumerable.Range(0, buses.Length).Where(state.IsDaw);
        var paths = daw.Select(bus =>
        {
            string tap = hardware.DawLoopbacks(bus);
            string alias = BusAlias(bus);
            string label = alias == DefaultDawAlias ? alias : $"ASIO / DAW · {alias}";
            return $"{label}   │   {Bus(bus)}   │   {tap}" +
                (dawIsolated[bus] ? "" : " · " + L10n.Text("IsolationNotice"));
        });
        return string.Join(Environment.NewLine, paths.Append(hardware.DescribeSignalFlow()));
    }

    private async Task ReadEndpointNames()
    {
        if (endpoints is null || !online || closing || changingPairs) return;
        if (readingEndpointNames) { refreshEndpointNames = true; return; }
        int generation = connectionEpoch;
        readingEndpointNames = true;
        try
        {
            var live = await Task.Run(endpoints.ReadEndpoints);
            if (closing || changingPairs || !online || generation != connectionEpoch) return;
            endpointAvailable.Clear();
            var keys = PortablePreset.KeysFor(provisionedPairs).ToHashSet();
            foreach (var group in live.Where(endpoint => endpoint.Key is { } key && keys.Contains(key)).GroupBy(endpoint => endpoint.Key!.Value))
            {
                if (group.Count() != 1) continue;
                endpointAvailable.Add(group.Key);
                if (applyingNames || renaming.Contains(group.Key)) continue;
                var endpoint = group.Single();
                string? name = config.HasLocalName(group.Key) ? endpoint.Description : endpoint.DisplayName;
                config = config.WithLiveName(group.Key, name);
            }
            state = WithCurrentAliases(WithCurrentNames(state));
            Render();
            if (!resizeNoticePinned)
            {
                if (endpointAvailable.Any(CanRestoreName))
                {
                    if (persistentNotice is null || persistentNotice.Key == "RestoreNamesNotice") Notify("RestoreNamesNotice");
                }
                else if (notice?.Key == "RestoreNamesNotice") Notify("");
            }
        }
        catch (Exception error) when (Expected(error))
        {
            if (!resizeNoticePinned && online) Report("EndpointReadFailed", error);
        }
        finally
        {
            readingEndpointNames = false;
            if (refreshEndpointNames)
            {
                refreshEndpointNames = false;
                _ = ReadEndpointNames();
            }
        }
    }

    private string EndpointName(EndpointKey key) => config.EndpointName(key);

    private string PlaybackEndpointLabel(int channel)
    {
        var key = EndpointKey.VirtualPlayback(channel);
        string name = EndpointName(key);
        return HasDistinctName(name, key.HardwareLabel) ? $"{name} · {key.HardwareLabel}" : name;
    }

    private static bool HasDistinctName(string name, string hardwareLabel) =>
        !string.Equals(name, hardwareLabel, StringComparison.OrdinalIgnoreCase);

    private bool CanRename(EndpointKey key) =>
        !key.IsStreamMix && !readOnly && !closing && !changingPairs && !applyingNames && !renaming.Contains(key);
    private bool CanEditName(EndpointKey key) => CanRename(key) && (key.VirtualChannel is not int slot ||
        CanRename(EndpointKey.VirtualPlayback(slot)) && CanRename(EndpointKey.VirtualCapture(slot)));

    private bool CanRestoreName(EndpointKey key) =>
        IsVisibleEndpoint(key) && CanRename(key) && endpointAvailable.Contains(key) && config.IsNamePending(key);

    private bool IsVisibleEndpoint(EndpointKey key)
    {
        int slot = key.Profile - (key.Flow == AudioFlow.Render ? 5 : 6);
        return slot < 0 || IsVisibleSlot(slot);
    }

    private async Task RenameEndpoint(EndpointKey key, string requested, bool inlineEdit = false)
    {
        var targets = EndpointNameEdit.Targets(key, requested, inlineEdit);
        if (targets.Any(target => !CanRename(target.Key)) || targets.All(target =>
            target.Name == EndpointName(target.Key) && config.HasLocalName(target.Key) && !config.IsNamePending(target.Key))) return;

        foreach (var target in targets) renaming.Add(target.Key);
        try
        {
            config = EndpointNameEdit.Save(config, targets, inlineEdit);
            state = WithCurrentAliases(WithCurrentNames(state));
            bool saved = SaveConfig();
            Render();
            if (endpoints is null) { if (saved) Notify("NameSaved"); return; }

            var results = await Task.Run(() => EndpointNameEdit.ApplyAsync(targets, RenameWindowsEndpoint));
            if (closing) return;
            int applied = results.Count(result => EndpointNameEdit.Applied(result.Result));
            if (applied > 0)
            {
                config = EndpointNameEdit.ClearApplied(config, results);
                saved = SaveConfig();
            }

            var failure = results.FirstOrDefault(result => !EndpointNameEdit.Applied(result.Result));
            string message = applied < results.Length ? RenameMessage(failure.Result) :
                results.Any(result => result.Result == EndpointRenameResult.LiveOnly) ? "EndpointRenamedLive" : "EndpointRenamed";
            var notice = applied > 0 && applied < results.Length
                ? new StatusNotice("EndpointPairRenamePartial", new StatusNotice(message))
                : new StatusNotice(message);
            if (!saved) Notify("StatusWithDetail", notice, new StatusNotice("NameSaveFailed"));
            else if (applied < results.Length) Notify("StatusWithDetail", notice, new StatusNotice("NameSavedLocally"));
            else Notify(message);

            async Task<EndpointRenameResult> RenameWindowsEndpoint(EndpointKey endpoint, string name)
            {
                try { return await endpoints.RenameAsync(endpoint, name).ConfigureAwait(false); }
                catch (Exception error) when (Expected(error))
                {
                    CrashLog.Write("EndpointRenameError", error);
                    return EndpointRenameResult.Failed;
                }
            }
        }
        catch (Exception error) when (Expected(error))
        {
            Report("EndpointRenameError", error);
        }
        finally
        {
            foreach (var target in targets) renaming.Remove(target.Key);
        }
    }

    private static string RenameMessage(EndpointRenameResult result) => result switch
    {
        EndpointRenameResult.Cancelled => "AdminCancelled",
        EndpointRenameResult.NotFound => "EndpointNotFound",
        EndpointRenameResult.AccessDenied => "EndpointAccessDenied",
        _ => "EndpointRenameFailed"
    };

    private PlaybackState WithCurrentNames(PlaybackState value) => value with
    {
        Channels = value.Channels.Select((channel, i) => channel with { Name = config.Playback.Channels[i].Name }).ToArray()
    };

    private bool SaveConfig()
    {
        if (readOnly) return false;
        try
        {
            if (store is not null) store.Save(config);
            else if (preview) previewStreamPersistence?.Invoke(config);
            streamPreferencesDirty = false;
            ClearUnsavedStreamDeckOptOut();
            return true;
        }
        catch (Exception error) when (Expected(error))
        {
            string noticeKey = streamDeckOptOutUnsaved ? StreamDeckDisableSaveFailed : "ConfigSaveFailed";
            if (preview && previewStreamPersistence is not null) Notify(noticeKey);
            else Report(noticeKey, error);
            return false;
        }
    }

    // UI edits replace these records. Reuse only the pure routing calculation, never a device
    // read or a write result. Endpoint confirmation can change without a playback edit.
    internal sealed record ExchangePlan(PlaybackState Model, PlaybackState Baseline, ChannelConfiguration Config,
        int Pairs, bool Available, bool EndpointReady, int[] DesiredSlots, int[] VisibleSlots, PlaybackState Requested, bool Changed)
    {
        internal static ExchangePlan Prepare(ExchangePlan? previous, PlaybackState model, PlaybackState baseline,
            ChannelConfiguration config, int pairs, bool available, bool endpointReady)
        {
            if (previous is not null && ReferenceEquals(previous.Model, model) &&
                ReferenceEquals(previous.Baseline, baseline) && ReferenceEquals(previous.Config, config) &&
                previous.Pairs == pairs && previous.Available == available && previous.EndpointReady == endpointReady)
                return previous;

            var desired = config.VisibleSlots(VirtualChannels.MaxVirtualPairs);
            var visible = config.VisibleSlots(Math.Min(pairs, model.Channels.Length));
            var requested = ProjectForDevice(model, pairs, visible, available, endpointReady);
            return new(model, baseline, config, pairs, available, endpointReady, desired, visible, requested,
                HasDspChanges(baseline, requested));
        }
    }

    private async Task ExchangeAsync(CancellationToken deckCancellation = default)
    {
        if (closing || changingPairs || exchange is not null) return;
        long now = Environment.TickCount64;
        if (!online && now < retryAt) return;
        bool checkDevice = deviceChanged || now >= topologyCheckAt;
        deviceChanged = false;
        if (checkDevice) topologyCheckAt = now + 2000;
        bool reset = resetDeviceSession;
        resetDeviceSession = false;
        var model = state;
        var baseline = applied;
        var plan = exchangePlan = ExchangePlan.Prepare(exchangePlan, model, baseline, config, provisionedPairs,
            streamMixAvailable, !UsesWindowsStreamEndpoint || streamEndpoint.Ready);
        var desiredSlots = plan.DesiredSlots;
        var visibleSlots = plan.VisibleSlots;
        var requested = plan.Requested;
        bool layout = applyLayout;
        bool preset = applyPreset;
        bool apply = CanEditDsp && (preset || layout || plan.Changed);
        bool activityChanged = CanEditDsp && !appliedSlots.SequenceEqual(visibleSlots);
        bool sync = reread;
        bool activate = enableMeters;
        bool readMap = map is not null;
        bool sampleMeters = preview || Polling(MixerVisible, streamDeck is not null).Sample;
        reread = false;
        enableMeters = false;
        applyLayout = false;
        applyPreset = false;
        var diagnostic = loopbackDiagnostics;
        long started = diagnostic is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        var current = Task.Run(() =>
        {
            if (deckCancellation.IsCancellationRequested) return new Frame(null, null, false, false, null, null, DeckSkipped: true);
            return RunExchange(baseline, model, requested, desiredSlots, apply, layout, preset,
                sync && !apply && !activityChanged, activate, readMap, checkDevice, reset, activityChanged, sampleMeters);
        });
        exchange = current;
        try
        {
            var frame = await current;
            if (frame.DeckSkipped)
            {
                deviceChanged |= checkDevice;
                resetDeviceSession |= reset;
                reread |= sync;
                enableMeters |= activate;
                applyLayout |= layout;
                applyPreset |= preset;
                return;
            }
            exchanged = true;
            if (closing) return;
            bool wasOnline = online;
            int previousPairs = provisionedPairs;
            bool availabilityChanged = streamMixAvailable != frame.StreamMixAvailable;
            streamMixAvailable = frame.StreamMixAvailable;
            if (availabilityChanged && !streamMixAvailable) ResetStreamEndpoint(resetOrdinary: true);
            var previousSlots = appliedSlots;
            online = frame.Version is not null;
            if (!online) streamPool = StreamPoolProvisioning.Unknown;
            else if (frame.StreamPool is { } observedPool) streamPool = observedPool;
            if (wasOnline && !online && !availabilityChanged) _ = endpointVisibility.StopAsync();
            bool connectionChanged = !wasOnline || !online || driverVersion != frame.Version || meterEnabled != frame.Metering;
            meterEnabled = frame.Metering;
            if (connectionChanged) SetConnection(frame.Version);
            if (online && !wasOnline) CompleteConnection();
            if (frame.Error is { } error)
            {
                retryAt = Environment.TickCount64 + 2000;
                recovering |= wasOnline;
                if (!preview && (wasOnline || connectionIssue is null))
                    CrashLog.Write("TOPPING DSP connection", error);
                string issue = error is TusbDriverUnavailableException or FileNotFoundException or DllNotFoundException or BadImageFormatException
                    ? "DriverUnavailableNotice" : recovering ? "DeviceReconnectingNotice" : "DeviceOfflineNotice";
                ShowConnectionIssue(issue);
                if (wasOnline || reset || hardware.IsConnected ||
                    error is TusbAudioException { IsDisconnected: true })
                {
                    try { await hardware.SuspendForResizeAsync(); }
                    catch (Exception cleanupError) when (Expected(cleanupError)) { CrashLog.Write("Hardware disconnect", cleanupError); }
                    finally { hardware.ResumeAfterResize(); }
                }
            }
            if (frame.MeteringError is { } meterError && !resizeNoticePinned)
            {
                CrashLog.Write("DSP metering", meterError);
                Notify("DspMeterUnavailable");
            }
            bool isolationChanged = false;
            if (!online && wasOnline)
            {
                Array.Clear(dawIsolated);
                connectionEpoch++;
                endpointAvailable.Clear();
                lastMap = null;
                if (mapKernel is not null) mapKernel.Text = L10n.Text("KernelMapLoading");
            }
            else if (frame.Isolation is { } checkedBuses)
            {
                for (int i = 0; i < buses.Length; i++)
                {
                    bool verified = requested.IsDaw(i) && state.IsDaw(i) && checkedBuses[i];
                    isolationChanged |= dawIsolated[i] != verified;
                    dawIsolated[i] = verified;
                }
            }
            if (frame.Read is { } read)
            {
                provisionedPairs = read.Channels.Length;
                config = config.EnsurePairs(provisionedPairs);
                var actual = WithCurrentAliases(WithCurrentNames(read));
                appliedSlots = desiredSlots.Where(slot => slot < provisionedPairs).ToArray();
                applied = readOnly ? actual : ForDevice(actual, appliedSlots);
                if (!wasOnline || !HasDspChanges(state, model))
                {
                    var retained = state.WithPairCount(Math.Max(state.Channels.Length, provisionedPairs));
                    var shown = !wasOnline && activityPending ? retained : retained with
                    {
                        Channels = retained.Channels.Select((channel, slot) => appliedSlots.Contains(slot)
                            ? actual.Channels[slot] : channel).ToArray(),
                        Masters = actual.Masters
                    };
                    DisplayPlayback(shown);
                }
                if (state.StreamMix.Enabled && !streamMixAvailable && !awaitingPoolUpgrade && persistentNotice is null)
                    Notify("StreamMixUnavailable");
                if (activityPending && !HasDspChanges(applied, ForDevice(state, VisibleSlots())))
                    activityPending = false;
                if (!readOnly && !frame.Metering && persistentNotice is null)
                    Notify("MeterOffNotice");
            }
            else if (frame.Applied || activityChanged && online)
            {
                applied = requested;
                appliedSlots = visibleSlots;
                bool sameSelection = appliedSlots.SequenceEqual(VisibleSlots());
                if (sameSelection && !HasDspChanges(state, model)) activityPending = false;
                // An older worker must never overwrite settings saved by a newer UI selection.
                if (sameSelection && !HasDspChanges(state, model))
                {
                    bool changedLayout = preset || layout || RolesChanged(baseline, requested) ||
                        baseline.Channels.Where((channel, i) => channel.Bus != requested.Channels[i].Bus).Any();
                    var saved = WithCurrentAliases(WithCurrentNames(model)) with
                    {
                        StreamMix = config.Playback.WithPairCount(model.Channels.Length).StreamMix
                    };
                    if (config.HasLayout && !changedLayout && !activityChanged)
                        saved = saved with { Channels = saved.Channels.Select((c, i) =>
                            c with { Bus = saved.VirtualDestination(config.Playback.Channels[i].Bus) }).ToArray() };
                    config = config.SaveActivePlayback(saved) with { HasLayout = config.HasLayout || changedLayout };
                    SaveConfig();
                }
                if (preset && !applyingNames) Notify("PresetApplied");
            }
            else if (!online && wasOnline) Render(organize: true);
            if (online) UpdateStreamPoolNotice();
            if (availabilityChanged || isolationChanged && frame.Read is null) Render();
            if (frame.Metering && notice?.Key is "MeterOffNotice" or "DspMeterUnavailable") Notify("");
            deckMeterSampleAt = frame.MeterSampleAt;
            if (preview || MixerVisible) PushMeters(frame.Meters);
            else lastMeters = frame.Meters; // Stream Deck still consumes samples with the mixer hidden.
            if (frame.Map is { } weights)
            {
                lastMap = weights;
                if (mapKernel is not null) mapKernel.Text = FormatMap(weights);
            }
            // Publish visibility only after the DSP exchange has applied the corresponding routes.
            bool reconcileAll = !wasOnline || provisionedPairs != previousPairs || availabilityChanged || preset && frame.Applied;
            bool ordinarySync = reconcileAll || !appliedSlots.SequenceEqual(previousSlots) ||
                (!ReferenceEquals(baseline, applied) && LoopbackSelectionChanged(baseline, applied));
            bool syncStream = UsesWindowsStreamEndpoint && streamMixAvailable && model.StreamMix.Enabled == state.StreamMix.Enabled &&
                (reconcileAll || streamEndpoint.IsDue(Environment.TickCount64) || (ordinarySync && streamEndpoint.Pending));
            if (!exiting && online && backend?.InstanceId is { } instance && (ordinarySync || syncStream))
            {
                StreamEndpointConfirmation.Request? streamRequest = syncStream ? streamEndpoint.Begin(model.StreamMix.Enabled) : null;
                _ = SyncEndpointVisibilityAsync(instance, applied, appliedSlots, reconcileAll, ordinarySync, streamRequest);
            }
            if (online && !wasOnline) _ = ReadEndpointNames();
        }
        finally
        {
            exchange = null;
            diagnostic?.ExchangeCompleted(started);
        }
    }

    private async Task SyncEndpointVisibilityAsync(string instance, PlaybackState playback, int[] slots, bool reconcileAll,
        bool ordinarySync, StreamEndpointConfirmation.Request? streamRequest)
    {
        if (endpoints is null || !UsesWindowsStreamEndpoint) return;
        int epoch = connectionEpoch;
        var syncResult = await endpointVisibility.SynchronizeAsync(instance, playback, slots, reconcileAll,
            streamRequest?.Visible == true, streamRequest.HasValue, !ordinarySync, streamRequest?.ObserveOnly == true);
        if (epoch != connectionEpoch || !online || closing || changingPairs || exiting) return;
        bool wasReady = streamEndpoint.Ready;
        string? previousWarning = streamEndpoint.Warning;
        if (streamRequest is { } request && request.Visible == state.StreamMix.Enabled &&
            streamEndpoint.Complete(request, syncResult, Environment.TickCount64, out bool logFailure))
        {
            if (logFailure)
            {
                string status = syncResult.VisibilityHResult is int code ? $" (HRESULT 0x{code:X8})" : "";
                CrashLog.Write("Windows Stream Mix visibility", $"{(request.Visible ? "Show" : "Hide")}: {syncResult.StreamIssue ?? "unconfirmed"}{status}; retry scheduled.");
            }
            if (streamEndpoint.Warning is { } warning)
            {
                if (persistentNotice is null || IsStreamEndpointNotice(persistentNotice.Key)) Notify(warning);
            }
            else ClearStreamEndpointNotice();
            if (wasReady != streamEndpoint.Ready || previousWarning != streamEndpoint.Warning) Render();
        }
        foreach (var key in syncResult.EnabledCaptures)
        {
            if (epoch != connectionEpoch || !online || closing || changingPairs || exiting) return;
            if (key.VirtualChannel is not int slot || !IsVisibleSlot(slot) || !state.Channels[slot].LoopbackEnabled ||
                !config.ApplyNameOnEnable(key) || !CanRename(key)) continue;

            string name = EndpointName(key);
            renaming.Add(key);
            try
            {
                var result = await Task.Run(() => endpoints.RenameAsync(key, name, allowElevation: false));
                if (!closing && epoch == connectionEpoch && EndpointNameEdit.Applied(result) &&
                    config.IsNamePending(key) && name == EndpointName(key))
                {
                    config = config.WithPending(key, false);
                    SaveConfig();
                }
            }
            catch (Exception error) when (Expected(error)) { CrashLog.Write("Virtual capture name restore", error); }
            finally { renaming.Remove(key); }
        }
    }

    private static bool LoopbackSelectionChanged(PlaybackState before, PlaybackState after) =>
        !before.Channels.Select(channel => channel.LoopbackEnabled)
            .SequenceEqual(after.Channels.Select(channel => channel.LoopbackEnabled));

    private PlaybackState ForDevice(PlaybackState playback, int[] slots) =>
        ProjectForDevice(playback, provisionedPairs, slots, streamMixAvailable, !UsesWindowsStreamEndpoint || streamEndpoint.Ready);

    internal static PlaybackState ProjectForDevice(PlaybackState playback, int pairs, int[] slots, bool available, bool endpointReady)
    {
        var projected = VirtualChannels.ForDriver(playback, pairs, slots);
        return available && endpointReady ? projected : projected with { StreamMix = projected.StreamMix with { Enabled = false } };
    }

    private static bool HasDspChanges(PlaybackState before, PlaybackState after) =>
        before.Channels.Length != after.Channels.Length || RolesChanged(before, after) || !before.Masters.SequenceEqual(after.Masters) ||
        before.StreamMix.Enabled != after.StreamMix.Enabled || before.StreamMix.Master != after.StreamMix.Master ||
        !before.StreamMix.Sends.SequenceEqual(after.StreamMix.Sends) ||
        before.Channels.Where((old, i) => old with { Name = after.Channels[i].Name } != after.Channels[i]).Any();

    private static bool RolesChanged(PlaybackState before, PlaybackState after) =>
        Enumerable.Range(0, PlaybackState.BusCount).Any(bus => before.IsDaw(bus) != after.IsDaw(bus));

    private PlaybackState WithCurrentAliases(PlaybackState value) => value with
    {
        Buses = Enumerable.Range(0, buses.Length)
            .Select(i => value.BusSettings(i) with { Alias = config.Playback.BusSettings(i).Alias }).ToArray()
    };

    private Frame RunExchange(PlaybackState baseline, PlaybackState model, PlaybackState requested, int[] desiredSlots,
        bool apply, bool layout, bool preset, bool sync, bool activate, bool readMap, bool checkDevice, bool reset, bool activityChanged, bool sampleMeters)
    {
        try
        {
            if (reset || checkDevice && backend is LiveTusbMixerBackend live && !live.HasCurrentTopology())
                throw new IOException("TOPPING device session changed.");
            bool newConnection = routing is null;
            if (newConnection)
            {
                backend = previewDevice?.Invoke() ?? (mock ? new MockMixerBackend(VirtualChannels.MaxVirtualPairs, streamMix: true)
                    : preview ? new MockMixerBackend(requested.Channels.Length, streamMix: streamMixAvailable)
                    : new LiveTusbMixerBackend(readOnly: readOnly));
                routing = new PlaybackRouting(backend);
                nextIsolationRead = 0;
                lastMapRead = 0;
            }
            var driver = backend!;
            var router = routing!;
            // A stale UI edit cannot be replayed into a newly opened connection.
            PlaybackState? read = newConnection || sync ? router.Read(model) : null;
            if (newConnection && !readOnly && read is not null)
            {
                // Clear stale routes first. Windows visibility is reconciled after this exchange
                // and the live send levels are applied only after the endpoint is confirmed.
                var restore = UsesWindowsStreamEndpoint
                    ? model with { StreamMix = model.StreamMix with { Enabled = false } }
                    : model;
                read = router.RestoreActiveLoopbacks(read, restore, desiredSlots);
            }
            bool didApply = apply && !newConnection && !sync;
            if (didApply) router.ApplyChanges(baseline, requested, layout, preset);
            if (!readOnly && (newConnection || activityChanged))
                router.MuteInactivePairs(desiredSlots);
            long now = Environment.TickCount64;
            var (meteringActive, meteringError) = metering.Refresh(router, now, newConnection, activate);
            var meters = meteringActive && sampleMeters ? router.ReadMeters() : null;
            long? meterSampleAt = meters is null ? null : Environment.TickCount64;
            bool[]? isolation = null;
            if (newConnection || sync || didApply || now >= nextIsolationRead)
            {
                isolation = router.ReadDawIsolation(requested);
                nextIsolationRead = now + 900;
            }
            RouteWeight[]? weights = null;
            if (readMap && (lastMapRead == 0 || now - lastMapRead >= 700 || didApply))
            {
                weights = router.ReadMap();
                lastMapRead = now;
            }
            var pool = !router.StreamMixAvailable && !readOnly && (newConnection || checkDevice)
                ? endpointAccess?.ReadStreamPool(driver.InstanceId, resizeBackupRoot) : null;
            return new(driver.DriverVersion, read, didApply, meteringActive, meters, weights,
                Isolation: isolation, MeteringError: meteringError, StreamMixAvailable: router.StreamMixAvailable, StreamPool: pool,
                MeterSampleAt: meterSampleAt);
        }
        catch (Exception error) when (Expected(error))
        {
            if (backend is LiveTusbMixerBackend live) live.Invalidate();
            Disconnect();
            return new(null, null, false, false, null, null, error);
        }
    }

    private void PushMeters(PlaybackMeters? levels)
    {
        lastMeters = levels;
        foreach (var (slot, view) in channels)
            view.Meter.Push(levels is not null && slot < levels.Channels.Length ? levels.Channels[slot] : StereoLevel.Quiet);
        for (int i = 0; i < buses.Length; i++)
        {
            var level = levels?.Buses[i] ?? hardware.ReadPlaybackMeter(i);
            buses[i].Meter.Push(level);
        }
        hardware.PushLoopbackMeters(levels?.Loopbacks);
        streamView?.Meter.Push(levels?.StreamMix ?? StereoLevel.Quiet);
    }

    private void SetConnection(string? version)
    {
        driverVersion = version;
        ConnectionDot.Fill = Tone(version is null ? "DimTone" : "GreenTone");
        RefreshConnectionText();
    }

    private void RefreshConnectionText()
    {
        string? version = driverVersion;
        string family = version is null ? "" : string.Join(".", version.Split('.').Take(2));
        bool checking = version is null && !preview && !exchanged;
        string status = L10n.Text(version is not null ? "DeviceConnected" : checking ? "ConnectionChecking" :
            recovering || changingPairs ? "Reconnecting" : "Disconnected");
        ConnectionText.Text = SupportedDeviceModel;
        string help = version is not null ? L10n.Format("ConnectedDetails", SupportedDeviceModel, family) :
            L10n.Text(checking ? "ConnectionChecking" : changingPairs ? "Reconnecting" : connectionIssue ?? "DeviceOfflineNotice");
        ConnectionText.ToolTip = help;
        AutomationProperties.SetHelpText(ConnectionText, help);
        AutomationProperties.SetItemStatus(ConnectionText, status);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(ConnectionText, true);
        AutomationProperties.SetItemStatus(this, version is null ? status :
            L10n.Text(meterEnabled ? "DspMeteringActive" : "DspMeteringInactive"));
    }

    private void ShowConnectionIssue(string key)
    {
        if (connectionIssue != key)
        {
            ClearConnectionNotices();
            connectionIssue = key;
            if (reportedConnectionIssues.Add(key) && persistentNotice is null) Notify(key);
        }
        RefreshConnectionText();
    }

    private void CompleteConnection()
    {
        bool reconnected = recovering;
        recovering = false;
        connectionIssue = null;
        reportedConnectionIssues.Clear();
        ClearConnectionNotices();
        if (reconnected) Notify("DeviceReconnectedNotice");
        RefreshConnectionText();
    }

    private static bool IsConnectionNotice(string key) =>
        key is "DriverUnavailableNotice" or "DeviceOfflineNotice" or "DeviceReconnectingNotice" or "DeviceReconnectedNotice";

    private void ClearConnectionNotices()
    {
        if (persistentNotice is { } persistent && IsConnectionNotice(persistent.Key)) ClearPersistentNotice();
        if (transientNotice is { } transient && IsConnectionNotice(transient.Key)) ClearTransientNotice();
        RenderNotice();
    }

    private void SetModeLabel(bool allToFirst)
    {
        allToFirstBus = allToFirst;
        string label = L10n.Text(allToFirst ? "RouteAllMode" : "ModeMultiBus");
        ModeLabel.Text = label;
        Accessible(ModeButton, label);
    }

    private void ModeMenu(object sender, RoutedEventArgs args) => ToggleMenu(ModeButton, BuildModeMenu);

    private ContextMenu BuildModeMenu()
    {
        var menu = Menu(ModeButton);
        void Assign(bool allToFirst, Func<int, int> pick)
        {
            var target = state;
            var slots = VisibleSlots();
            for (int i = 0; i < slots.Length; i++)
            {
                int bus = state.VirtualDestination(pick(i));
                int slot = slots[i];
                target = target.Move(slot, bus);
                if (state.Channels[slot].Bus == -1 && bus != -1)
                    target = target.WithChannel(slot, target.Channels[slot] with { Gain = target.Channels[slot].Gain with { Muted = false } });
            }
            applyLayout = true;
            SetModeLabel(allToFirst);
            SetState(target, organize: true);
        }
        Item(menu, L10n.Text("DistributeMultiBus"), () => Assign(false, i => PlaybackState.SplitBus(i, channels.Count)), CanEditDsp && channels.Count > 0);
        Item(menu, L10n.Text("RouteAllPlayback"), () => Assign(true, _ => 0), CanEditDsp && channels.Count > 0 && !state.IsDaw(0));
        AddVirtualChannelMenu(menu, state.FirstVirtualBus(), includeRestore: false);
        if (!preview && !mock && provisionedPairs < VirtualChannels.MaxVirtualPairs && channels.Count == provisionedPairs)
            Item(menu, L10n.Text("ExpandDriverPool"), () => _ = ExpandDriverPoolAsync(), CanExpandDriverPool);
        return menu;
    }

    private void AddVirtualChannelMenu(ContextMenu menu, int bus, bool includeRestore = true)
    {
        var inactive = Enumerable.Range(0, provisionedPairs).Where(slot => !IsVisibleSlot(slot)).ToArray();
        bool canAdd = CanEditDsp && bus >= 0 && inactive.Length > 0;
        int next = inactive.FirstOrDefault(-1);
        Item(menu, next < 0 ? L10n.Text("AddVirtualChannel") :
            L10n.Format("AddNamedVirtualChannel", EndpointName(EndpointKey.VirtualPlayback(next))),
            () => AddVirtualSlot(next, bus, restore: false), canAdd);
        if (includeRestore && inactive.Length > 0)
        {
            var restore = new MenuItem { Header = L10n.Text("RestoreVirtualChannel"), IsEnabled = canAdd };
            foreach (int slot in inactive)
            {
                var key = EndpointKey.VirtualPlayback(slot);
                string name = EndpointName(key);
                string label = HasDistinctName(name, key.HardwareLabel) ? $"{name} ({key.HardwareLabel})" : name;
                Item(restore, label, () => AddVirtualSlot(slot, bus, restore: true));
            }
            menu.Items.Add(restore);
        }
    }

    private StreamPoolAction PoolAction => CanEditDsp && !closing && !exiting && !applyingNames && renaming.Count == 0 &&
        UsesWindowsStreamEndpoint ? VirtualResizeLifecycle.PoolAction(streamMixAvailable, streamPool) : StreamPoolAction.None;
    private bool CanExpandDriverPool => PoolAction == StreamPoolAction.Expand;

    private static bool IsPoolNotice(StatusNotice notice) =>
        IsStreamPoolNotice(notice.Key, (notice.Arguments.FirstOrDefault() as StatusNotice)?.Key);

    internal static bool IsStreamPoolNotice(string key, string? detailKey = null) =>
        (key == "StatusWithDetail" ? detailKey : key) is "StreamMixRestartRequired" or "StreamMixRestartBlocked"
            or "StreamMixWaitingForDsp" or "StreamMixUnavailable" or "StreamMixUpgradeFailed";

    private void UpdateStreamPoolNotice()
    {
        if (streamMixAvailable)
        {
            if (notice is { } current && IsPoolNotice(current))
                Notify(awaitingPoolUpgrade && !state.StreamMix.Enabled ? "StreamMixUpgradeReady" : "");
            awaitingPoolUpgrade = false;
            restartBlocker = null;
            return;
        }
        if (persistentNotice is { } shown && !IsPoolNotice(shown)) return;
        if (streamPool is StreamPoolProvisioning.WindowsReady or StreamPoolProvisioning.AwaitingPins)
        {
            if (notice?.Key != "StreamMixWaitingForDsp") ShowResizeNotice("StreamMixWaitingForDsp");
        }
        else if (awaitingPoolUpgrade && streamPool == StreamPoolProvisioning.RestartPending)
        {
            string key = restartBlocker is null ? "StreamMixRestartRequired" : "StreamMixRestartBlocked";
            if (notice?.Key != key) ShowResizeNotice(key, restartBlocker);
        }
    }

    private async Task ExpandDriverPoolAsync(bool forStreamMix = false, bool retryRestart = false)
    {
        var action = retryRestart ? StreamPoolAction.RetryRestart : StreamPoolAction.Expand;
        if (PoolAction != action || backend?.InstanceId is not { } instance || endpointAccess is null) return;
        bool confirmed = retryRestart ? DarkWindow.ConfirmStreamMixRestart(this, restartBlocker) :
            DarkWindow.ConfirmVirtualPairs(this, forStreamMix);
        if (!confirmed || PoolAction != action || backend?.InstanceId != instance) return;
        const int target = VirtualChannels.MaxVirtualPairs;
        changingPairs = true;
        timer?.Stop();
        try
        {
            while (exchange is { } inFlight)
            {
                await inFlight;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            while (readingEndpointNames) await Task.Delay(25);
            if (backend?.InstanceId != instance || !online || streamMixAvailable) return;
            // Recheck Windows after confirmation. A reconnect may already have activated the requested profile.
            streamPool = await Task.Run(() => endpointAccess.ReadStreamPool(instance, resizeBackupRoot));
            if (VirtualResizeLifecycle.PoolAction(streamMixAvailable, streamPool) != action)
            {
                UpdateStreamPoolNotice();
                return;
            }
            string? backup = await FindResizeBackupAsync(instance);
            if (backup is null) { ShowResizeNotice("VirtualPairBackupMissing"); return; }
            resizeBackupRoot = backup;

            config = config.SaveActivePlayback(state) with { HasLayout = true };
            var saved = config;
            await Task.Run(() => store?.Save(saved));
            if (!ReferenceEquals(saved, config)) SaveConfig();
            ShowResizeNotice(retryRestart ? "StreamMixRestarting" : "VirtualPairResizing", target);
            ResetStreamEndpoint(resetOrdinary: true);
            await endpointVisibility.WaitForIdleAsync();
            online = false;
            SetConnection(null);
            string language = L10n.Language;
            var result = await VirtualResizeLifecycle.RunAsync(
                () => Task.WhenAll(hardware.SuspendForResizeAsync(), Task.Run(Disconnect)),
                () => VirtualPairDeployment.ApplyAsync(target, backup, language),
                () => VirtualResizeLifecycle.WaitForReconnectAsync(() => HasResizedDsp(instance), TimeSpan.FromSeconds(10)),
                hardware.ResumeAfterResize);
            if (result.Status.Outcome is VirtualPairOutcome.Applied or VirtualPairOutcome.RestartRequired)
            {
                awaitingPoolUpgrade = true;
                restartBlocker = result.Status.Blocker;
            }
            string key = result.Status.Outcome switch
            {
                VirtualPairOutcome.Cancelled => "AdminCancelled",
                VirtualPairOutcome.RestartRequired when restartBlocker is not null => "StreamMixRestartBlocked",
                VirtualPairOutcome.RestartRequired => "StreamMixWaitingForDsp",
                VirtualPairOutcome.Applied when result.Reconnected => "StreamMixUpgradeReady",
                VirtualPairOutcome.Applied => "StreamMixWaitingForDsp",
                _ => "StreamMixUpgradeFailed"
            };
            if (result.Status.Outcome == VirtualPairOutcome.Failed)
            {
                CrashLog.Write("Virtual channel pool upgrade", result.Status.Detail ?? $"Helper exit {result.Status.HelperExitCode}");
                if (result.Status.HelperExitCode is int code)
                    ShowResizeNotice("StatusWithDetail", new StatusNotice(key), new StatusNotice("VirtualPairNoStatus", code));
                else ShowResizeNotice(key);
            }
            else if (result.Status.Outcome == VirtualPairOutcome.Cancelled && retryRestart && awaitingPoolUpgrade)
            {
                if (restartBlocker is { } blocker) ShowResizeNotice("StreamMixRestartBlocked", blocker);
                else ShowResizeNotice("StreamMixRestartRequired");
            }
            else if (result.Reconnected) Notify(state.StreamMix.Enabled ? "" : key);
            else if (result.Status.Outcome == VirtualPairOutcome.Cancelled) Notify(key);
            else if (result.Status.Blocker is { } blocker) ShowResizeNotice(key, blocker);
            else ShowResizeNotice(key);
        }
        catch (Exception error) when (Expected(error))
        {
            CrashLog.Write("Virtual channel pool upgrade", error);
            ShowResizeNotice("StreamMixUpgradeFailed");
        }
        finally
        {
            changingPairs = false;
            retryAt = 0;
            RefreshConnectionText();
            if (!closing) timer?.Start();
        }
    }

    private void AddVirtualSlot(int slot, int bus, bool restore)
    {
        if (!CanEditDsp || bus < 0 || state.IsDaw(bus) || slot < 0 || slot >= provisionedPairs || IsVisibleSlot(slot)) return;
        var playback = state.WithPairCount(Math.Max(state.Channels.Length, provisionedPairs));
        int savedBus = playback.Channels[slot].Bus;
        int destination = restore && savedBus >= 0 && !playback.IsDaw(savedBus) ? savedBus : bus;
        SetVirtualSlot(playback.Move(slot, destination), slot, active: true);
    }

    private void RemoveVirtualSlot(int slot)
    {
        if (CanEditDsp && IsVisibleSlot(slot)) SetVirtualSlot(state, slot, active: false);
    }

    private void SetVirtualSlot(PlaybackState playback, int slot, bool active)
    {
        activityPending = true;
        config = config.WithActiveSlot(playback, slot, active);
        DisplayPlayback(config.Playback);
        if (preview) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => SaveConfig()));
    }

    private async Task<string?> FindResizeBackupAsync(string instance)
    {
        string computer = Environment.MachineName;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string executable = Environment.ProcessPath!;
        string working = Environment.CurrentDirectory;
        var root = await Task.Run(() => VirtualPairDeployment.FindBackupRoot(local, executable, working, instance, computer));
        if (root is not null) return root;
        var picker = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L10n.Text("VirtualPairChooseBackup"),
            InitialDirectory = Path.GetDirectoryName(executable)
        };
        return picker.ShowDialog(this) == true &&
            VirtualPairDeployment.MatchesReceipt(picker.FolderName, instance, computer) ? picker.FolderName : null;
    }

    private static bool HasResizedDsp(string instance)
    {
        try
        {
            using var probe = new LiveTusbMixerBackend(expectedInstance: instance, readOnly: true);
            return VirtualChannels.HasStreamMix(probe.Counts.VirtIn, probe.Counts.VirtOut);
        }
        catch (Exception error) when (Expected(error)) { return false; }
    }

    private void OpenSettingsMenu(object sender, RoutedEventArgs args) => ToggleMenu(SettingsButton, () =>
    {
        SynchronizeStartup();
        return BuildSettingsMenu();
    });

    private ContextMenu BuildSettingsMenu()
    {
        var menu = Menu(SettingsButton);
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (popup, target, _) =>
            [new(new Point(target.Width - popup.Width, target.Height), PopupPrimaryAxis.Horizontal)];
        Item(menu, L10n.Text("RoutingMap"), ShowRoutingMap);
        var stream = new MenuItem { Header = L10n.Text("StreamMixSetting"), IsCheckable = true, IsChecked = state.StreamMix.Enabled,
            IsEnabled = CanEditDsp && (streamMixAvailable || state.StreamMix.Enabled || CanExpandDriverPool),
            ToolTip = L10n.Text(!streamMixAvailable ? StreamPoolTooltip() : streamEndpoint.Warning ?? "StreamMixHelp") };
        stream.Click += async (_, _) =>
        {
            await ToggleStreamMixAsync();
            stream.IsChecked = state.StreamMix.Enabled;
        };
        ToolTipService.SetShowOnDisabled(stream, true);
        menu.Items.Add(stream);
        AddStreamDeckSetting(menu);
        if (!streamMixAvailable && state.StreamMix.Enabled && CanExpandDriverPool)
            Item(menu, L10n.Text("StreamMixUpgrade"), () => _ = ExpandDriverPoolAsync(forStreamMix: true));
        if (PoolAction == StreamPoolAction.RetryRestart)
        {
            var retry = new MenuItem { Header = L10n.Text("StreamMixRetryRestart"),
                ToolTip = restartBlocker is { } blocker ? L10n.Format("StreamMixRestartBlocked", blocker) :
                    L10n.Text("StreamMixRestartRequired") };
            retry.Click += (_, _) => _ = ExpandDriverPoolAsync(forStreamMix: true, retryRestart: true);
            menu.Items.Add(retry);
        }
        Item(menu, L10n.Text("ExportPresetMenu"), ExportPreset);
        Item(menu, L10n.Text("ImportPresetMenu"), () => _ = ImportPresetAsync(), CanEditDsp && !applyingNames && renaming.Count == 0);
        var restore = new MenuItem { Header = L10n.Text("RestoreWindowsNames") };
        foreach (var key in endpointAvailable.Where(CanRestoreName).OrderBy(key => key.Flow).ThenBy(key => key.Profile))
        {
            var item = new MenuItem { Header = key.HardwareLabel };
            item.Click += (_, args) => { args.Handled = true; _ = RenameEndpoint(key, EndpointName(key)); };
            restore.Items.Add(item);
        }
        restore.IsEnabled = restore.HasItems;
        menu.Items.Add(restore);
        if (!preview)
        {
            if (!mock) AddLoopbackDiagnostics(menu);
            Item(menu, L10n.Text("ReadDsp"), () => reread = true, online);
            if (!mock) Item(menu, L10n.Text("ReadWorkspace"), () => _ = hardware.ImportWorkspace(), hardware.CanImport);
            if (CanEditDsp && !meterEnabled) Item(menu, L10n.Text("EnableDspMeters"), () => enableMeters = true);
        }
        if (presets is not null)
        {
            var legacyPresets = presets;
            try
            {
                foreach (string name in legacyPresets.ListPresets())
                    Item(menu, L10n.Format("LegacyPreset", name), () =>
                    {
                        try
                        {
                            ApplyLegacyPreset(legacyPresets.LoadPreset(name));
                        }
                        catch (Exception error) when (Expected(error)) { Report("PresetImportFailed", error); }
                    }, CanEditDsp);
            }
            catch (Exception error) when (Expected(error)) { Report("PresetListFailed", error); }
        }
        menu.Items.Add(MenuSeparator());
        Item(menu, L10n.Text("MinimizeToTray"), ToggleClosePreference, !readOnly, config.MinimizeToTrayOnClose);
        Item(menu, L10n.Text("StartWithWindows"), ToggleStartup, !readOnly && !mock, config.StartWithWindows);
        var languages = new MenuItem { Header = L10n.Text("Language") };
        foreach (var (preference, key) in new[] { ("auto", "LanguageAuto"), ("en", "LanguageEnglish"), ("ko", "LanguageKorean") })
        {
            var choice = new MenuItem { Header = L10n.Text(key), IsCheckable = true, IsChecked = config.Language == preference };
            choice.Click += (_, args) =>
            {
                args.Handled = true;
                ChangeLanguage(preference);
                choice.IsChecked = config.Language == preference;
            };
            languages.Items.Add(choice);
        }
        languages.IsEnabled = !readOnly || preview;
        menu.Items.Add(languages);
        menu.Items.Add(MenuSeparator());
        Item(menu, L10n.Text("Quit"), () => _ = ExitAsync());
        return menu;
    }

    private string StreamPoolTooltip() => streamPool switch
    {
        StreamPoolProvisioning.WindowsReady or StreamPoolProvisioning.AwaitingPins => "StreamMixWaitingForDsp",
        StreamPoolProvisioning.RestartPending => "StreamMixRestartRequired",
        _ => "StreamMixUnavailable"
    };

    private static bool IsStreamEndpointNotice(string key) => key is "StreamMixEndpointUnavailable" or "StreamMixHideFailed";

    private void ClearStreamEndpointNotice()
    {
        if (notice is { } current && IsStreamEndpointNotice(current.Key)) Notify("");
    }

    private void ResetStreamEndpoint(bool resetOrdinary = false)
    {
        streamEndpoint.Reset();
        _ = endpointVisibility.StopAsync(reconcileAll: resetOrdinary);
        ClearStreamEndpointNotice();
    }

    private void SetStreamPreferences(StreamMixState mix)
    {
        if (!CanEditDsp || closing) return;
        var updated = state with { StreamMix = mix };
        SetState(updated);
        if (state != updated) return;

        // Save the user's send settings even if the device disconnects before the next exchange.
        config = config.EnsurePairs(mix.Sends.Length);
        var saved = mix with { Sends = [.. mix.Sends, .. config.Playback.StreamMix.Sends.Skip(mix.Sends.Length)] };
        config = config with { Playback = config.Playback with { StreamMix = saved } };
        streamPreferencesDirty = true;
        SaveConfig();
    }

    private async Task ToggleStreamMixAsync()
    {
        if (!CanEditDsp) return;
        bool enabled = !state.StreamMix.Enabled;
        if (enabled && !streamMixAvailable)
        {
            if (CanExpandDriverPool) await ExpandDriverPoolAsync(forStreamMix: true);
            return;
        }
        if (UsesWindowsStreamEndpoint) ResetStreamEndpoint();
        if (!enabled && !streamMixAvailable && notice?.Key == "StreamMixUnavailable") Notify("");
        SetStreamPreferences(state.StreamMix with { Enabled = enabled });
    }

    private void ShowRoutingMap()
    {
        if (map is not null) { map.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(Text(L10n.Text("KernelMixerHeading"), 17, bold: true));
        mapKernel = Number(preview ? L10n.Text("KernelMapPreview") : L10n.Text("KernelMapLoading"), 12, "TextTone");
        if (lastMap is { } weights) mapKernel.Text = FormatMap(weights);
        mapKernel.TextWrapping = TextWrapping.Wrap;
        mapKernel.Margin = new Thickness(0, 10, 0, 20);
        panel.Children.Add(mapKernel);
        panel.Children.Add(Divider());
        var heading = Text(L10n.Text("HardwareSignalPath"), 17, bold: true);
        heading.Margin = new Thickness(0, 16, 0, 8);
        panel.Children.Add(heading);
        mapHardware = Text(DescribeSignalFlow(), 13, "MutedTone");
        mapHardware.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(mapHardware);
        map = DarkWindow.Create(this, L10n.Text("RoutingMap"), new ScrollViewer { Content = panel }, 780, 640);
        map.Closed += (_, _) => { map = null; mapKernel = null; mapHardware = null; };
        map.Show();
    }

    private string FormatMap(RouteWeight[] weights)
    {
        weights = weights.Where(weight => Visible(weight.Route.Input) && Visible(weight.Route.Output)).ToArray();
        bool Visible(ChannelAddress address) => address.Group != ChannelGroup.Virtual || IsVisibleSlot(address.Index / 2);
        string Source(ChannelAddress address) => address.Group switch
        {
            ChannelGroup.Virtual => $"{PlaybackEndpointLabel(address.Index / 2)} · {Side(address)}",
            ChannelGroup.App => $"ASIO / DAW {address.Index + 1}",
            _ => $"{EndpointName(EndpointKey.DeviceInput(address.Index))} · {Side(address)}"
        };
        static string Side(ChannelAddress address) => address.Index % 2 == 0 ? "L" : "R";
        string Destination(ChannelAddress address) => address.Group switch
        {
            ChannelGroup.Device => $"{EndpointName(EndpointKey.Bus(address.Index / 2))} · {Side(address)}",
            ChannelGroup.Virtual => $"{EndpointName(EndpointKey.VirtualCapture(address.Index / 2))} · {Side(address)}",
            _ => L10n.Format("AppOutputLabel", address.Index + 1)
        };
        return weights.Length == 0 ? L10n.Text("NoKernelRoutes") : string.Join(Environment.NewLine,
            weights.GroupBy(weight => weight.Route.Input)
                .Select(group => $"{Source(group.Key)}   │   {string.Join(", ", group.Select(weight =>
                    $"{Destination(weight.Route.Output)} {FormatGain(weight.Gain)}"))}"));
    }

    private void Notify(string key, params object?[] arguments)
    {
        if (key.Length == 0)
        {
            if (persistentNotice is not null) ClearPersistentNotice();
            else ClearTransientNotice();
        }
        else if (IsTimedNotice(key))
        {
            if (persistentNotice is not null && !persistentNoticeDismissed) return;
            transientNotice = new(key, arguments);
            noticeDeadline = Environment.TickCount64 + NoticeLifetimeMs;
            noticeTimer.Start();
        }
        else
        {
            ShowPersistentNotice(new(key, arguments), pinned: false);
            return;
        }
        RenderNotice();
    }

    private static bool IsTimedNotice(string key) =>
        key is "DeviceOfflineNotice" or "DeviceReconnectingNotice" or "DeviceReconnectedNotice"
            or "NameSaved" or "EndpointRenamed" or "EndpointRenamedLive" or "InvalidEndpointName"
            or "PresetApplied" or "PresetExported" or "PresetNamesApplied" or "WorkspaceRead"
            or "StreamMixUpgradeReady" or "AdminCancelled"
            or "DiagnosticStarted" or "DiagnosticStopped" or "DiagnosticMarked";

    private void ShowResizeNotice(string key, params object?[] arguments) =>
        ShowPersistentNotice(new(key, arguments), pinned: true);

    private void ShowPersistentNotice(StatusNotice next, bool pinned)
    {
        resizeNoticePinned = pinned;
        if (persistentNotice is { } current && current.Key == next.Key && current.Render() == next.Render()) return;
        ClearTransientNotice();
        persistentNotice = next;
        persistentNoticeDismissed = false;
        RenderNotice();
    }

    private void ClearPersistentNotice()
    {
        persistentNotice = null;
        persistentNoticeDismissed = false;
        resizeNoticePinned = false;
    }

    private void ClearTransientNotice()
    {
        transientNotice = null;
        noticeDeadline = null;
        noticeTimer.Stop();
    }

    private void ExpireNotice(long now)
    {
        // A tick queued for an earlier toast must respect the current deadline.
        if (noticeDeadline is not long deadline || now < deadline) return;
        ClearTransientNotice();
        RenderNotice();
    }

    private void DismissNoticeClick(object sender, RoutedEventArgs args)
    {
        if (persistentNotice is not null && !persistentNoticeDismissed)
            persistentNoticeDismissed = true;
        else ClearTransientNotice();
        RenderNotice();
    }

    private void RenderNotice()
    {
        var shown = persistentNoticeDismissed ? transientNotice : persistentNotice ?? transientNotice;
        string text = shown?.Render() ?? "";
        bool announce = text.Length != 0 && (NoticeToast.Visibility != Visibility.Visible || ToastText.Text != text);
        ToastText.Text = text;
        NoticeToast.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToastAccent.Fill = Tone(shown == persistentNotice ? "AmberTone" :
            shown?.Key == "DeviceReconnectedNotice" ? "GreenTone" :
            shown?.Key is "DeviceOfflineNotice" or "DeviceReconnectingNotice" ? "AmberTone" : "MutedTone");
        if (announce && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(ToastText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Report(string key, Exception error)
    {
        CrashLog.Write(key, error);
        Notify(key);
    }
    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException
        or JsonException or COMException or ArgumentException or InvalidOperationException or System.Security.SecurityException
        or EntryPointNotFoundException or BadImageFormatException or DllNotFoundException;

    private void ExportPreset()
    {
        string? file = PresetFilePicker.Select(this, save: true);
        if (file is null) return;
        try
        {
            var playback = online ? state : config.Playback;
            PortablePreset.Export(file, config.SaveActivePlayback(WithCurrentAliases(WithCurrentNames(playback))));
            Notify("PresetExported");
        }
        catch (Exception error) when (Expected(error)) { Report("PresetExportFailed", error); }
    }

    private async Task ImportPresetAsync()
    {
        if (!CanEditDsp || applyingNames || renaming.Count != 0) return;
        string? file = PresetFilePicker.Select(this);
        if (file is null) return;
        try
        {
            // Finish any earlier exchange before replacing the persisted profile.
            while (exchange is { } inFlight)
            {
                await inFlight;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            if (!CanEditDsp || exiting) return;
            var imported = PortablePreset.Import(file, config, out int importedPairs);
            store?.Save(imported);
            config = imported;
            streamPreferencesDirty = false;
            QueuePreset(imported.Playback);
            if (endpoints is null) return;
            var keys = PortablePreset.WindowsNameKeys(imported, importedPairs, provisionedPairs);
            var names = keys.ToDictionary(key => key.StorageKey, imported.EndpointName);
            applyingNames = true;
            if (!DarkWindow.ConfirmPresetNames(this, names.Count)) return;
            long mask = await EndpointNameBatch.ApplyAsync(names);
            if (closing) return;
            if (mask < 0)
            {
                Notify("PresetNamesPartial");
                return;
            }
            int changed = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if ((mask & (1L << i)) == 0) continue;
                config = config.WithPending(keys[i], false);
                changed++;
            }
            if (SaveConfig()) Notify("PresetNamesApplied", changed, keys.Length);
            Render();
        }
        catch (Exception error) when (Expected(error)) { Report("PresetImportFailed", error); }
        finally { applyingNames = false; }
    }

    private void QueuePreset(PlaybackState playback)
    {
        if (!CanEditDsp || closing) return;
        applyPreset = true;
        Array.Clear(dawIsolated);
        SetModeLabel(false);
        activityPending = true;
        if (playback.StreamMix.Enabled != state.StreamMix.Enabled && UsesWindowsStreamEndpoint) ResetStreamEndpoint();
        DisplayPlayback(playback.WithPairCount(Math.Max(playback.Channels.Length, provisionedPairs)));
        if (playback.StreamMix.Enabled && !streamMixAvailable) Notify("StreamMixUnavailable");
    }

    private void ApplyLegacyPreset(MixerState legacy)
    {
        var input = ImportLegacy(legacy);
        config = config.SaveActivePlayback(state).EnsurePairs(input.Channels.Length);
        var playback = WithCurrentNames(input with
        {
            Buses = state.Buses,
            StreamMix = state.WithPairCount(input.Channels.Length).StreamMix,
            Channels = input.Channels.Select(channel => channel with { Bus = state.VirtualDestination(channel.Bus) }).ToArray()
        });
        config = config.SaveActivePlayback(playback) with
        {
            ActiveVirtualSlots = Enumerable.Range(0, input.Channels.Length).ToArray(),
            HasLayout = true
        };
        QueuePreset(config.Playback);
        if (!preview) SaveConfig();
    }

    private void BuildTrayMenu()
    {
        var items = tray!.ContextMenuStrip!.Items;
        while (items.Count != 0) items[0].Dispose();
        void Action(string label, Action command) => items.Add(label, null, (_, _) => Dispatcher.InvokeAsync(command));
        Action(L10n.Text("Open"), RestoreWindow);
        items.Add(hardware.IsArmed ? L10n.Text("TrayArmed") : L10n.Text("TrayDisarmed")).Enabled = false;
        SynchronizeStartup();
        bool startupEnabled = config.StartWithWindows;
        var startup = new Forms.ToolStripMenuItem(L10n.Text("StartWithWindows"))
        {
            Checked = startupEnabled, Enabled = !readOnly && !mock,
            ShortcutKeyDisplayString = startupEnabled ? "✓" : ""
        };
        startup.Click += (_, _) => Dispatcher.InvokeAsync(ToggleStartup);
        items.Add(startup);
        items.Add(new Forms.ToolStripSeparator());
        Action(L10n.Text("Quit"), () => _ = ExitAsync());
    }

    private void ToggleClosePreference()
    {
        if (readOnly || preview) return;
        var before = config;
        config = config with { MinimizeToTrayOnClose = !config.MinimizeToTrayOnClose };
        if (!SaveConfig()) config = before;
    }

    private void SynchronizeStartup()
    {
        if (mock || preview) return;
        try
        {
            bool enabled = WindowsStartup.Enabled;
            if (config.StartWithWindows == enabled) return;
            config = config with { StartWithWindows = enabled };
            if (!readOnly) SaveConfig();
        }
        catch (Exception error) when (Expected(error)) { Report("StartupReadFailed", error); }
    }

    private void ToggleStartup()
    {
        if (readOnly || mock || preview) return;
        try
        {
            bool enabled = !WindowsStartup.Enabled;
            WindowsStartup.Set(enabled);
            config = config with { StartWithWindows = enabled };
            SaveConfig();
        }
        catch (Exception error) when (Expected(error)) { Report("StartupUpdateFailed", error); }
    }

    internal void RestoreWindow()
    {
        if (exiting || changingPairs) return;
        WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
    }
    private void MinimizeWindow(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void MaximizeWindow(object sender, RoutedEventArgs args)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(Mouse.Synchronize));
    }
    private void CloseWindow(object sender, RoutedEventArgs args) => Close();

    private async void WindowClosing(object? sender, CancelEventArgs args)
    {
        if (allowClose) return;
        args.Cancel = true;
        if (config.MinimizeToTrayOnClose && !closing) { Hide(); return; }
        await ExitAsync();
    }

    internal async Task SmokeTestAsync()
    {
        Show();
        var deadline = Environment.TickCount64 + 4500;
        while ((!exchanged || !online || !hardware.IsConnected) && Environment.TickCount64 < deadline)
            await Task.Delay(100);
        int code = exchanged && IsLoaded && IsVisible && !hardware.ProtectionButton.IsEnabled && !hardware.IsArmed &&
            Icon is not null && tray?.Visible == true ? 0 : 1;
        await ExitAsync(code);
    }

    private async Task ExitAsync(int exitCode = 0)
    {
        if (exiting || changingPairs) return;
        exiting = true;
        StopStreamDeck();
        timer?.Stop();
        _ = endpointVisibility.StopAsync();
        hardware.Disarm();
        try
        {
            diagnosticStop?.Cancel();
            if (diagnosticTask is { } stopping) await stopping;
            while (exchange is { } inFlight)
            {
                await inFlight;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            var slots = VisibleSlots();
            if (CanEditDsp && (applyPreset || applyLayout || !appliedSlots.SequenceEqual(slots) ||
                HasDspChanges(applied, ForDevice(state, slots)))) await ExchangeAsync();
            if (streamPreferencesDirty) SaveConfig();
            closing = true;
            await endpointVisibility.StopAsync();
            deviceNotifications?.Dispose();
            await hardware.DisposeAsync();
        }
        finally
        {
            try { await Task.Run(Disconnect); }
            finally
            {
                if (tray is not null)
                {
                    tray.Visible = false;
                    tray.ContextMenuStrip?.Dispose();
                    tray.Dispose();
                    trayIcon?.Dispose();
                }
                allowClose = true;
                Application.Current.Shutdown(exitCode);
            }
        }
    }

    private void Disconnect()
    {
        backend?.Dispose();
        backend = null;
        routing = null;
    }
}
