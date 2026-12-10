using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Native;
using static ToppingEnhanced.App.MixerUi;
using static ToppingEnhanced.Core.Dsp.DecibelDisplay;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.App;

internal sealed class HardwareWorkspaceView : IAsyncDisposable
{
    private const double TrayMaxWidth = 1680;
    private const double TrayInset = 24;
    private const int IoHeaderHeight = 28;
    private const int IoTitleHeight = 18;
    private const int IoSelectorHeight = 24;
    private const int IoActionsRow = 5;
    private const int MeterLabelWidth = 11;
    private sealed record Option(int Id, string Name);
    private static readonly Option[] OutputSources =
    [
        new(11, "Mix A"), new(12, "Mix B"), new(13, "Mix C"), new(14, "Mix D"),
        new(7, "Playback 1/2"), new(8, "Playback 3/4"), new(9, "Playback 5/6"), new(10, "Playback 7/8"),
        new(5, "Analog IN 1/2"), new(2, "Mobile IN"), new(1, "Analog IN 1"), new(3, "Analog IN 2")
    ];
    private static readonly string[] Destinations = ["Output 1+2", "Mobile OUT", "Loopback 1+2", "Loopback 3+4", "Loopback 5+6"];
    private static readonly HardwareOutput[] LoopbackOutputs = Enum.GetValues<HardwareOutput>()
        .Where(output => output >= HardwareOutput.Loopback12).ToArray();
    private static readonly string[] TabKeys = ["IoSetup", "HardwareMixer", "HardwareLoopbackTab", "VirtualLoopback"];
    private readonly Window window;
    private ToggleButton protection = null!;
    private readonly bool mock;
    private readonly bool preview;
    private readonly bool readOnly;
    private readonly Action<string, object?[]> notify;
    private readonly Action routingChanged;
    private readonly Action deviceLost;
    private readonly Func<int[]> activeSlots;
    private readonly Func<int, PlaybackChannel?> channel;
    private readonly Action<int, PlaybackChannel> changeChannel;
    private readonly Func<bool> dspOnline;
    private readonly Func<int, bool> canTapBus;
    private readonly Func<EndpointKey, string> endpointName;
    private readonly Func<int, string?> customBusAlias;
    private readonly Func<EndpointKey, double, InlineEndpointName> nameEditor;
    private readonly DispatcherTimer timer;
    private readonly List<Action<HardwareSnapshot?>> renderers = [];
    private readonly List<Action> assignmentRenderers = [];
    private readonly ToggleButton[] tabs = new ToggleButton[4];
    private readonly FrameworkElement[] contents = new FrameworkElement[4];
    private readonly Dictionary<int, LedMeter> loopbackMeters = [];
    private ContentControl body = null!;
    private Border bodyFrame = null!;
    private TextBlock collapseText = null!;
    private System.Windows.Shapes.Path collapseChevron = null!;
    private readonly List<(Popup Popup, List<FrameworkElement> Anchors)> popovers = [];
    private Popup analogSettings = null!;
    private Popup mobilePan = null!;
    private readonly Popup[] mixPans = new Popup[6];
    private IHardwareControlBackend? backend;
    private HardwareSnapshot? latest;
    private Task? work;
    private string[][] assignments = [[], [], [], []];
    private long nextConnect;
    private long nextRefresh;
    private bool rendering;
    private bool closing;
    private bool resizeSuspended;
    private bool expanded = true;
    private bool editingHardware;
    private HardwareWorkspace? savedWorkspace;
    private bool workspaceError;
    private bool connectionError;
    private long nextWorkspace;
    private readonly System.Threading.SemaphoreSlim workspaceRefresh = new(1);
    private long workspaceRequest;
    private static readonly HardwareDriverState UnknownDriver = new("", "", 0, 0, [], []);
    private int analogSide;
    private int mixBus;
    private int tabIndex;
    private (int Id, bool Observed)[] lastSources = new (int, bool)[5];
    private HardwareWorkspace? lastWorkspace;

    public FrameworkElement Root { get; private set; } = null!;
    public ToggleButton ProtectionButton => protection;
    public bool CanImport => !preview && !mock && !closing && !resizeSuspended;
    public ComboBox MainOutputPicker { get; private set; } = null!;

    public HardwareWorkspaceView(Window window, bool mock, bool preview, bool readOnly,
        Action<string, object?[]> notify, Action routingChanged, Action deviceLost, Func<int[]> activeSlots, Func<int, PlaybackChannel?> channel,
        Action<int, PlaybackChannel> changeChannel, Func<bool> dspOnline, Func<int, bool> canTapBus,
        Func<EndpointKey, string> endpointName, Func<int, string?> customBusAlias,
        Func<EndpointKey, double, InlineEndpointName> nameEditor)
    {
        this.window = window;
        this.mock = mock;
        this.preview = preview;
        this.readOnly = readOnly;
        this.notify = notify;
        this.routingChanged = routingChanged;
        this.deviceLost = deviceLost;
        this.activeSlots = activeSlots;
        this.channel = channel;
        this.changeChannel = changeChannel;
        this.dspOnline = dspOnline;
        this.canTapBus = canTapBus;
        this.endpointName = endpointName;
        this.customBusAlias = customBusAlias;
        this.nameEditor = nameEditor;

        window.PreviewMouseDown += (_, _) =>
        {
            foreach (var (popup, anchors) in popovers)
                if (popup.IsOpen && !popup.Child.IsMouseOver && !anchors.Any(anchor => anchor.IsMouseOver)) popup.IsOpen = false;
        };
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape && popovers.Any(item => item.Popup.IsOpen)) ClosePopovers();
        };
        window.Deactivated += (_, _) => ClosePopovers();

        if (preview) latest = PreviewSnapshot();
        RebuildControls();
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(65) };
        timer.Tick += (_, _) =>
        {
            if (work is null || work.IsCompleted) work = TickAsync();
        };
    }

    // Keep the backend and its lock state while rebuilding language-dependent controls.
    public void RebuildControls()
    {
        ClosePopovers();
        popovers.Clear();
        renderers.Clear();
        assignmentRenderers.Clear();
        var deck = new Grid { Background = Tone("TrayTone") };
        Root = deck;
        deck.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var nav = GridWithColumns(GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto);
        var navFrame = new Border { Padding = new Thickness(TrayInset, 0, TrayInset, 0), Child = nav };
        CenterTrayContent(navFrame);
        Put(deck, navFrame);
        var topDivider = Divider();
        topDivider.VerticalAlignment = VerticalAlignment.Top;
        Put(deck, topDivider);

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal };
        Put(nav, tabBar);
        for (int i = 0; i < tabs.Length; i++)
        {
            int index = i;
            var button = new ToggleButton { Content = L10n.Text(TabKeys[i]), Style = (Style)window.FindResource("HardwareTab") };
            if (i == 0) button.Padding = new Thickness(0, 0, 12, 0);
            button.Click += (_, _) =>
            {
                if (!expanded) Expand(true);
                SelectTab(index);
            };
            tabBar.Children.Add(button);
            tabs[i] = button;
        }

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Put(nav, right, 2);
        const double lockGap = 12;
        protection = new ToggleButton
        {
            Style = (Style)window.FindResource("ProtectionSwitch"),
            Margin = new Thickness(0, 0, lockGap, 0)
        };

        right.Children.Add(DriverPicker(L10n.Text("SampleRate"), HardwareField.SampleRate, d => d.SampleRates, d => d.SampleRate, n => $"{n:N0} Hz", 16));
        right.Children.Add(DriverPicker(L10n.Text("AsioBuffer"), HardwareField.BufferSize, d => d.BufferSizes, d => d.BufferSize, n => L10n.Format("SampleCount", n), lockGap));
        right.Children.Add(protection);
        var collapseFace = new StackPanel { Orientation = Orientation.Horizontal };
        collapseText = Text("", 12);
        collapseChevron = new System.Windows.Shapes.Path
        {
            Style = (Style)window.FindResource("ChevronIcon"), Margin = new Thickness(8, 0, 0, 0)
        };
        collapseFace.Children.Add(collapseText);
        collapseFace.Children.Add(collapseChevron);
        var collapse = new Button { Content = collapseFace, Style = (Style)window.FindResource("TrayActionButton") };
        collapse.SetBinding(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = collapseText });
        collapse.Click += (_, _) => Expand(!expanded);
        right.Children.Add(collapse);

        // The content keeps the centered mixer width while both dividers span the tray.
        body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        CenterTrayContent(body);
        bodyFrame = new Border
        {
            Height = 224, Child = body, BorderBrush = Tone("HairlineTone"), BorderThickness = new Thickness(0, 1, 0, 0)
        };
        Put(deck, bodyFrame, row: 1);

        void CenterTrayContent(FrameworkElement element)
        {
            element.MaxWidth = TrayMaxWidth;
            element.HorizontalAlignment = HorizontalAlignment.Center;
            element.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth)) { Source = deck });
        }

        contents[0] = BuildIo();
        contents[1] = BuildMix();
        contents[2] = BuildHardwareLoopback();
        contents[3] = BuildDirectLoopbacks();
        SelectTab(tabIndex);
        Expand(expanded);
        protection.Checked += SetProtection;
        protection.Unchecked += SetProtection;
        void SetProtection(object sender, RoutedEventArgs args)
        {
            if (!protection.IsEnabled || rendering) return;
            bool armed = protection.IsChecked == true;
            try
            {
                if (preview && latest is { } snapshot) latest = snapshot with { Armed = armed };
                else backend?.Arm(armed);
            }
            catch (Exception error) when (Expected(error)) { Report("HardwareAccessFailed", error); }
            Render();
        }

        Render();
    }

    public void Start() { if (!preview) timer.Start(); }

    public void Expand(bool value)
    {
        expanded = value;
        bodyFrame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        if (!value) ClosePopovers();
        collapseText.Text = value ? L10n.Text("Collapse") : L10n.Text("Expand");
        collapseChevron.Data = (Geometry)window.FindResource(value ? "ChevronDownIcon" : "ChevronUpIcon");
    }

    public void SelectTab(int index)
    {
        ClosePopovers();
        tabIndex = index;
        for (int i = 0; i < tabs.Length; i++) tabs[i].IsChecked = i == tabIndex;
        body.Content = contents[index];
        Render();
    }

    private FrameworkElement BuildIo()
    {
        var grid = MixerColumnGrid(new(1.5, GridUnitType.Star), new(1.15, GridUnitType.Star),
            new(1.15, GridUnitType.Star), new(1.15, GridUnitType.Star), new(1, GridUnitType.Star));
        // Keep the fixed rows on the same baseline across independently measured strips.
        grid.UseLayoutRounding = false;
        double[] minimumWidths = [420, 326, 190, 190, 134];
        for (int i = 0; i < minimumWidths.Length; i++) grid.ColumnDefinitions[i * 2].MinWidth = minimumWidths[i];

        var analog = IoStrip(grid, 0);
        bool? AnalogLinked(HardwareSnapshot? s) => s?.Workspace?.Mixes[mixBus][0].Linked;
        int AnalogSide() => AnalogLinked(latest) == true ? 0 : analogSide;
        var analogName = nameEditor(EndpointKey.Analog, 14);
        analogName.ReservesPencilSpace = true;
        analogName.TitleHeight = IoTitleHeight;
        var analogHeader = new AnalogInputHeader(analogName);
        analogName.RevealOnHover(analogHeader);
        BindSwitch(analogHeader.LinkButton, () => new(HardwareSection.Mix, HardwareField.Link, 0, 0, Bus: mixBus),
            s => AnalogLinked(s) is bool linked ? linked ? 1 : 0 : null, L10n.Text("AnalogLink"));
        SidePicker("IN 1", "IN 2", AnalogSide, side => analogSide = side, analogHeader.ChannelSelector);
        renderers.Add(s => analogHeader.ChannelSelector.Visibility = AnalogLinked(s) == true ? Visibility.Collapsed : Visibility.Visible);
        Put(analog, analogHeader);

        HardwareInput AnalogInput(int side) => side == 0 ? HardwareInput.Analog1 : HardwareInput.Analog2;
        HardwareEdit Analog(HardwareField field, int side) => AnalogInputEdit(field, side, AnalogLinked(latest) == true);
        HardwareLevel? AnalogLevel(HardwareSnapshot? s, int side) => s?.Workspace?.Inputs[(int)AnalogInput(side)];
        int? AnalogFlag(HardwareSnapshot? s, Func<HardwareLevel, bool> flag) => Flag(AnalogLevel(s, AnalogSide()), flag);
        int? AnalogMute(HardwareSnapshot? s) => AnalogFlag(s, level => level.Muted);
        var gain = LevelControl(() => Analog(HardwareField.Level, AnalogSide()), s => AnalogLevel(s, AnalogSide())?.Db,
            () => Analog(HardwareField.Mute, AnalogSide()), AnalogMute, minimum: OffDb);
        gain.Reading.Width = double.NaN;
        gain.Mute!.Height = IoHeaderHeight;
        analogHeader.ReadingHost.Child = gain.Reading;
        analogHeader.MuteHost.Child = gain.Mute;
        var analogMeter = HardwareMeter("1", "2", InputMeter(HardwareInput.Analog1), InputMeter(HardwareInput.Analog2));
        AddIoLevels(analog, gain, analogMeter);

        int settingsSide = 0;
        int? Phantom(HardwareSnapshot? s, int side) => Value(s, InputSwitch(AnalogInput(side), HardwareInputSwitch.Phantom));
        int? Instrument(HardwareSnapshot? s, int side) => Value(s, InputSwitch(AnalogInput(side), HardwareInputSwitch.Instrument));
        int? Phase(HardwareSnapshot? s, int side) => Flag(AnalogLevel(s, side), level => level.Phase);
        var analogButton = ActionButton(L10n.Text("InputSetup"));
        Accessible(analogButton, L10n.Text("AnalogInputSetup"));
        var analogOptions = InputSettings(analogButton, out analogSettings);
        var settingsSides = SidePicker("IN 1", "IN 2", () => settingsSide, side => settingsSide = side);
        settingsSides.Margin = new Thickness(0, 0, 0, 6);
        analogOptions.Children.Add(settingsSides);
        analogButton.Click += (_, _) => { settingsSide = AnalogSide(); Render(); };
        AddSetting(analogOptions, L10n.Text("PhantomPower"), () => Analog(HardwareField.Phantom, settingsSide),
            s => Phantom(s, settingsSide), L10n.Text("ConfirmRequired"), s => !IsObserved(s, InputSwitch(AnalogInput(settingsSide), HardwareInputSwitch.Phantom)));
        AddSetting(analogOptions, "INST (Hi-Z)", () => Analog(HardwareField.Instrument, settingsSide), s => Instrument(s, settingsSide));
        AddSetting(analogOptions, L10n.Text("PhaseInvert"), () => Analog(HardwareField.Phase, settingsSide), s => Phase(s, settingsSide));
        AddAnalogBadge("48V", Phantom);
        AddAnalogBadge("INST", Instrument);
        AddAnalogBadge("Ø", Phase);
        void AddAnalogBadge(string text, Func<HardwareSnapshot?, int, int?> read)
        {
            AddInputBadge(analogHeader.BadgesHost, text, analogSettings, s => read(s, 0) == 1 || read(s, 1) == 1,
                () =>
                {
                    settingsSide = read(latest, AnalogSide()) == 1 ? AnalogSide() : 1 - AnalogSide();
                    Render();
                });
        }

        Put(analog, ControlRow(
            Switch("MON", () => Analog(HardwareField.Monitor, AnalogSide()),
                s => Value(s, InputSwitch(AnalogInput(AnalogSide()), HardwareInputSwitch.Monitor))),
            Switch("SOLO", () => Analog(HardwareField.Solo, AnalogSide()), s => AnalogFlag(s, level => level.Solo)),
            InputPan(0, AnalogSide, AnalogMute, out _), analogButton), row: IoActionsRow);

        var mobile = IoStrip(grid, 1);
        HardwareEdit Mobile(HardwareField field) => new(HardwareSection.Input, field, 0, (int)HardwareInput.Mobile);
        HardwareLevel? MobileLevel(HardwareSnapshot? s) => s?.Workspace?.Inputs[(int)HardwareInput.Mobile];
        int? MobileMute(HardwareSnapshot? s) => Flag(MobileLevel(s), level => level.Muted);
        int? MobilePhase(HardwareSnapshot? s) => Flag(MobileLevel(s), level => level.Phase);
        var mobileGain = LevelControl(() => Mobile(HardwareField.Level), s => MobileLevel(s)?.Db,
            () => Mobile(HardwareField.Mute), MobileMute, minimum: OffDb);
        var otg = new ContentControl { Content = "OTG", Style = (Style)window.FindResource("OtgHeaderBadge"), Margin = new Thickness(0, 0, 8, 0) };
        var mobileButton = ActionButton(L10n.Text("InputSetup"));
        Accessible(mobileButton, L10n.Text("MobileInputSetup"));
        var mobileOptions = InputSettings(mobileButton, out _);
        AddSetting(mobileOptions, L10n.Text("PhaseInvert"), () => Mobile(HardwareField.Phase), MobilePhase);
        var mobileName = nameEditor(EndpointKey.Mobile, 14);
        mobileName.ReservesPencilSpace = true;
        mobileName.TitleHeight = IoTitleHeight;
        mobileName.Margin = new Thickness(0, 0, 6, 0);
        mobileGain.Reading.Width = double.NaN;
        mobileGain.Mute!.Height = IoHeaderHeight;
        Put(mobile, Header(mobileName, IoHeaderHeight, otg, mobileGain.Reading, mobileGain.Mute));
        var mobileMeter = HardwareMeter("L", "R", InputMeter(HardwareInput.Mobile), InputMeter(HardwareInput.Mobile));
        mobileMeter.ToolTip = L10n.Text("SharedMobileMeter");
        AddIoLevels(mobile, mobileGain, mobileMeter);
        int mobileSide = 0;
        var mobilePanChip = InputPan(1, () => mobileSide, MobileMute, out mobilePan,
            SidePicker("L", "R", () => mobileSide, side => mobileSide = side));
        var mobileActions = ControlRow(
            Switch("MON", () => Mobile(HardwareField.Monitor), s => Value(s, InputSwitch(HardwareInput.Mobile, HardwareInputSwitch.Monitor))),
            Switch("SOLO", () => Mobile(HardwareField.Solo), s => Flag(MobileLevel(s), level => level.Solo)),
            mobilePanChip, mobileButton);
        Put(mobile, mobileActions, row: IoActionsRow);

        BuildOutput(IoStrip(grid, 2), HardwareOutput.Main);
        BuildOutput(IoStrip(grid, 3), HardwareOutput.Mobile);
        var monitor = IoStrip(grid, 4);
        var monitorTitle = IoTitle("Monitor Mix");
        monitorTitle.TextTrimming = TextTrimming.None;
        monitorTitle.ToolTip = L10n.Text("MonitorKnobHint");
        Put(monitor, Header(monitorTitle, IoHeaderHeight));
        var dial = new MonitorDial { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRowSpan(dial, IoActionsRow - 1);
        Put(monitor, dial, row: 1);
        renderers.Add(s =>
        {
            dial.Push(Value(s, MonitorBlend));
            string hint = L10n.Text("MonitorKnobHint");
            dial.ToolTip = IsObserved(s, MonitorBlend) ? hint :
                hint + Environment.NewLine + L10n.Text(Value(s, MonitorBlend).HasValue ? "MonitorMixSaved" : "MonitorMixWaiting");
        });
        var phones = GridWithColumns(new(1, GridUnitType.Star), new(1, GridUnitType.Star));
        var phoneStyle = (Style)window.FindResource("PhoneGainSegment");
        var low = new ToggleButton { Content = "Low", Style = phoneStyle };
        var high = new ToggleButton { Content = "+17 dBu", Style = phoneStyle };
        Put(phones, low);
        Put(phones, high, 1);
        Put(monitor, new Border
        {
            Child = phones, Style = (Style)window.FindResource("PhoneGainTrack"), HorizontalAlignment = HorizontalAlignment.Stretch
        }, row: IoActionsRow);
        low.Click += async (_, _) => await Commit(new(HardwareSection.Output, HardwareField.PhoneGain, 0));
        high.Click += async (_, _) => await Commit(new(HardwareSection.Output, HardwareField.PhoneGain, 1));
        renderers.Add(s =>
        {
            int? gain = Value(s, PhoneGain);
            low.IsChecked = gain == 0;
            high.IsChecked = gain == 1;
            low.IsEnabled = high.IsEnabled = CanEdit(s);
            phones.ToolTip = gain is null ? L10n.Text("HeadphoneGainWaiting") : null;
        });
        var frame = ColumnFrame(grid);
        void UpdateMinimumWidth() => frame.MinWidth = grid.ColumnDefinitions.Sum(column =>
            column.Width.IsAbsolute ? column.Width.Value : column.MinWidth) + frame.Padding.Left + frame.Padding.Right;
        UpdateMinimumWidth();
        analogHeader.Controls.SizeChanged += (_, args) =>
        {
            // Reserve room for the stock title, pencil, and divider padding when every badge is active.
            grid.ColumnDefinitions[0].MinWidth = Math.Max(minimumWidths[0], Math.Ceiling(args.NewSize.Width) + 139);
            UpdateMinimumWidth();
        };
        mobileActions.SizeChanged += (_, args) =>
        {
            grid.ColumnDefinitions[2].MinWidth = Math.Max(minimumWidths[1], Math.Ceiling(args.NewSize.Width) + 36);
            UpdateMinimumWidth();
        };
        var viewport = new ScrollViewer
        {
            Content = frame, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        frame.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportWidth)) { Source = viewport });
        return viewport;
    }

    private FrameworkElement BuildMix()
    {
        GridLength star = new(1, GridUnitType.Star);
        var deck = new Grid();
        deck.RowDefinitions.Add(new RowDefinition { Height = new GridLength(43) });
        deck.RowDefinitions.Add(new RowDefinition());
        var segments = new UniformGrid { Rows = 1 };
        var selector = new Border { CornerRadius = new CornerRadius(8), Background = Tone("WellTone"),
            Padding = new Thickness(2), Margin = new Thickness(0, 11, 0, 0), Child = segments };
        Put(deck, selector);
        Accessible(segments, L10n.Text("SelectMix"));
        for (int i = 0; i < 4; i++)
        {
            int current = i;
            var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            var pick = new ToggleButton { Content = label, Height = 28, Padding = new Thickness(7, 0, 7, 0),
                Style = (Style)window.FindResource("MixSelector"), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Accessible(pick, Mix(i));
            pick.Click += (_, _) => { mixBus = current; ClosePopovers(); Render(); };
            segments.Children.Add(pick);
            renderers.Add(s =>
            {
                pick.IsChecked = mixBus == current;
                string used = ListDestinations(11 + current, s, out bool observed);
                string route = used.Length > 0 ? $"{Mix(current)} · {used}" : Mix(current);
                label.Text = current < 2 ? route : Mix(current);
                pick.ToolTip = used.Length > 0 && !observed ? L10n.Format("SavedStatus", route) : route;
            });
        }

        var grid = MixerColumnGrid(star, star, star, star, star, star);
        Put(deck, grid, row: 1);
        for (int i = 0; i < 6; i++)
        {
            int source = i;
            var strip = Strip(grid, i);
            var key = source switch { 0 => EndpointKey.Analog, 1 => EndpointKey.Mobile, _ => EndpointKey.Bus(source - 2) };
            var title = Text("", 14, bold: true);
            var assigned = Text("", 12, "MutedTone");
            assigned.Height = 16;
            assignmentRenderers.Add(() =>
            {
                SetText(title, key.HardwareLabel);
                string name = endpointName(key);
                string feed = source >= 2 ? FromBus(source - 2) : "";
                SetText(assigned, name != key.HardwareLabel ? name : feed);
            });
            var (l, r) = i switch
            {
                0 => (InputMeter(HardwareInput.Analog1), InputMeter(HardwareInput.Analog2)),
                1 => (InputMeter(HardwareInput.Mobile), InputMeter(HardwareInput.Mobile)),
                _ => (PlaybackMeter(i - 2, 0), PlaybackMeter(i - 2, 1))
            };
            HardwareStereo? Current(HardwareSnapshot? s) => s?.Workspace?.Mixes[mixBus][source];
            int side = 0;
            int? Muted(HardwareSnapshot? s) => Flag(Current(s)?.Side(side), level => level.Muted);
            HardwareEdit Edit(HardwareField field) => new(HardwareSection.Mix, field, 0, source, side, mixBus);
            var fader = LevelControl(() => Edit(HardwareField.Level), s => Current(s)?.Side(side).Db,
                () => Edit(HardwareField.Mute), Muted, name: key.HardwareLabel);
            strip.Children.Add(Header(title, 28, fader.Reading, fader.Mute!));
            strip.SizeChanged += (_, args) =>
            {
                bool compact = args.NewSize.Width < 154;
                title.FontSize = compact ? 11.5 : 14;
                fader.Reading.FontSize = compact ? 11 : 13;
                fader.Reading.Width = compact ? double.NaN : 44;
            };
            strip.Children.Add(assigned);
            fader.Slider.Height = 24;
            fader.Root.Margin = new Thickness(0, 6, 0, 0);
            strip.Children.Add(fader.Root);
            var meter = new LedMeter { Margin = new Thickness(0, 6, 0, 0) };
            strip.Children.Add(meter);
            renderers.Add(s => meter.Push(new(s?.Meters.GetValueOrDefault(l, -120) ?? -120, s?.Meters.GetValueOrDefault(r, -120) ?? -120)));

            var solo = Switch("SOLO", () => Edit(HardwareField.Solo), s => Flag(Current(s)?.Side(side), x => x.Solo));
            var pan = PanControl(() => Edit(HardwareField.Pan), Current, () => side, source != 0,
                s => Muted(s) == 1, out mixPans[i],
                SidePicker("L", "R", () => side, value => side = value), key.HardwareLabel);
            var controls = ControlRow(solo, pan);
            controls.Margin = new Thickness(0, 14, 0, 0);
            strip.Children.Add(controls);
        }
        return ColumnFrame(deck);
    }


    private FrameworkElement BuildHardwareLoopback()
    {
        GridLength star = new(1, GridUnitType.Star);
        var grid = MixerColumnGrid(star, star, star);
        for (int i = 0; i < 3; i++) BuildOutput(Strip(grid, i), (HardwareOutput)(i + 2));
        return ColumnFrame(grid);
    }

    private FrameworkElement BuildDirectLoopbacks()
    {
        const int columns = 3;
        const double rowHeight = 93.5;
        var slots = activeSlots();
        int count = slots.Length;
        loopbackMeters.Clear();
        if (count == 0)
        {
            var empty = Text(L10n.Text("NoActiveVirtualChannels"), 13, "MutedTone");
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            return empty;
        }
        int rows = (count + columns - 1) / columns;
        GridLength star = new(1, GridUnitType.Star);
        var grid = MixerColumnGrid(star, star, star);
        for (int row = 0; row < rows; row++)
        {
            if (row > 0)
            {
                var divider = Divider();
                divider.Background = Tone("LoopbackDividerTone");
                divider.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumnSpan(divider, grid.ColumnDefinitions.Count);
                Put(grid, divider, row: grid.RowDefinitions.Count);
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowHeight) });
        }
        for (int col = 1; col < columns; col++)
        {
            var divider = Divider(vertical: true);
            divider.Background = Tone("LoopbackDividerTone");
            Grid.SetRowSpan(divider, grid.RowDefinitions.Count);
            Put(grid, divider, col * 2 - 1);
        }
        for (int i = 0; i < count; i++)
        {
            int current = slots[i];
            int column = i % columns;
            var strip = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var cell = new Border
            {
                Padding = new Thickness(column == 0 ? 0 : 18, 0, column == columns - 1 ? 0 : 18, 0),
                Child = strip
            };
            Put(grid, cell, column * 2, i / columns * 2);
            var capture = EndpointKey.VirtualCapture(current);
            var toggle = new ToggleButton { Style = (Style)window.FindResource("LoopbackSwitch"), VerticalAlignment = VerticalAlignment.Center };
            Accessible(toggle, L10n.Format("LoopbackName", capture.HardwareLabel));
            toggle.ToolTip = $"{Endpoint(current)} · {capture.HardwareLabel}";
            var header = GridWithColumns(GridLength.Auto, star, GridLength.Auto);
            header.Height = 22;
            var name = nameEditor(capture, 14);
            name.RevealOnHover(header);
            header.SizeChanged += (_, args) => name.MaxWidth = args.NewSize.Width * .48;
            var sourceName = Text("", 12, "LoopbackPairTone");
            sourceName.Margin = new Thickness(8, 0, 8, 0);
            Put(header, name);
            Put(header, sourceName, 1);
            Put(header, toggle, 2);
            strip.Children.Add(header);
            var meter = new LedMeter(segmentHeight: 6) { Margin = new Thickness(0, 10, 0, 0) };
            loopbackMeters.Add(current, meter);
            var fader = new FaderControl(capture.HardwareLabel, readingGap: 12);
            fader.Slider.DimWhenDisabled = true;
            fader.Slider.Height = 28;
            fader.Mute!.Height = 28;
            fader.Root.Height = 28;
            fader.Root.Margin = new Thickness(0, 10, 0, 0);
            strip.Children.Add(fader.Root);
            strip.Children.Add(meter);

            toggle.Click += (_, _) =>
            {
                if (!rendering && dspOnline() && !preview && channel(current) is { } item)
                    changeChannel(current, item with { LoopbackEnabled = toggle.IsChecked == true });
            };
            fader.Mute!.Click += (_, _) =>
            {
                if (!rendering && dspOnline() && !preview && channel(current) is { } item)
                    changeChannel(current, item with { Loopback = item.Loopback with { Muted = fader.Mute.IsChecked == true } });
            };
            fader.Slider.ValueChanged += (_, _) =>
            {
                if (!rendering && dspOnline() && !preview && channel(current) is { } item)
                    changeChannel(current, item with { Loopback = PlaybackState.AtDb(item.Loopback, fader.Slider.Value) });
            };
            assignmentRenderers.Add(() =>
            {
                string playback = endpointName(EndpointKey.VirtualPlayback(current));
                string subtitle = playback == endpointName(capture) ? capture.HardwareLabel : playback;
                SetText(sourceName, subtitle);
                sourceName.ToolTip = subtitle;
            });
            renderers.Add(_ =>
            {
                if (channel(current) is not { } item) return;
                toggle.IsChecked = item.LoopbackEnabled;
                AutomationProperties.SetItemStatus(toggle, item.LoopbackEnabled ? L10n.Text("On") : L10n.Text("Off"));
                toggle.IsEnabled = dspOnline() && !preview;
                fader.Root.IsEnabled = dspOnline() && !preview;
                fader.Display(item.Loopback);
            });
        }
        var frame = new Border { Style = (Style)window.FindResource("VirtualLoopbackFrame"), Child = grid };
        return new ScrollViewer
        {
            Style = (Style)window.FindResource("VirtualChannelList"),
            Margin = new Thickness(TrayInset, 0, TrayInset, 0),
            Content = frame, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
    }

    private void BuildOutput(Panel strip, HardwareOutput output)
    {
        bool io = strip is Grid;
        int index = (int)output;
        int side = 0;
        HardwareStereo? Current(HardwareSnapshot? s) => s?.Workspace?.Outputs[index];
        int SelectedSide() => Current(latest)?.Linked == true ? 0 : side;
        HardwareEdit Edit(HardwareField field) => new(HardwareSection.Output, field, 0, index, SelectedSide());
        var meter = HardwareMeter("L", "R", OutputMeter(output, 0), OutputMeter(output, 1));
        if (strip is Grid ioStrip)
        {
            var sides = SidePicker("L", "R", SelectedSide, value => side = value);
            renderers.Add(s => sides.Visibility = Current(s)?.Linked == false ? Visibility.Visible : Visibility.Collapsed);
            var levels = LevelControl(() => Edit(HardwareField.Level), s => Current(s)?.Side(SelectedSide()).Db,
                () => Edit(HardwareField.Mute), s => Flag(Current(s)?.Side(SelectedSide()), x => x.Muted));
            AddIoOutputLevels(ioStrip, Destinations[index], levels, meter, sides);
        }
        else
        {
            var sides = SidePicker("L", "R", SelectedSide, value => side = value);
            sides.Margin = new Thickness(0, 0, 8, 0);
            renderers.Add(s => sides.Visibility = Current(s)?.Linked == false ? Visibility.Visible : Visibility.Collapsed);
            var level = LevelControl(() => Edit(HardwareField.Level), s => Current(s)?.Side(SelectedSide()).Db,
                () => Edit(HardwareField.Mute), s => Flag(Current(s)?.Side(SelectedSide()), x => x.Muted),
                minimum: OffDb, name: Destinations[index]);
            strip.Children.Add(Header(nameEditor(EndpointKey.Loopback(index - 2), 15), 28, sides, level.Reading, level.Mute!));
            level.Root.Margin = new Thickness(0, 8, 0, 0);
            strip.Children.Add(level.Root);
            var sourceLabel = Text(L10n.Text("Source"), 12, "TertiaryTone");
            sourceLabel.Height = 16;
            sourceLabel.Margin = new Thickness(0, 10, 0, 6);
            strip.Children.Add(sourceLabel);
        }

        var select = Picker(L10n.Format("SourceName", Destinations[index]), OutputSources);
        if (output == HardwareOutput.Main) MainOutputPicker = select;
        select.Height = 32;
        if (io) Grid.SetRow(select, IoActionsRow);
        strip.Children.Add(select);

        assignmentRenderers.Add(() =>
        {
            var sources = OutputSources.AsEnumerable();
            if (Value(latest, OutputSource(output)) is 4 or 6)
                sources = sources.Append(new Option(4, "IN 4")).Append(new Option(6, "IN 3+4"));
            var items = sources.Select(source => new Option(source.Id,
                !io && source.Id is >= 7 and <= 10 ? Bus(source.Id - 7) : SourceName(source.Id))).ToArray();
            if (select.ItemsSource is IEnumerable<Option> current && current.SequenceEqual(items)) return;
            select.ItemsSource = items;
            select.SelectedValue = Value(latest, OutputSource(output));
        });
        select.SelectionChanged += async (_, _) =>
        {
            if (rendering || select.SelectedValue is not int value) return;
            if (!SourceIds.Contains(value)) { Render(); return; }
            if (output >= HardwareOutput.Loopback12 && value is >= 7 and <= 10 && !canTapBus(value - 7))
            {
                notify("VerifyDawIsolation", []);
                Render();
                return;
            }
            await Commit(new(HardwareSection.Output, HardwareField.Source, value, index));
        };
        TextBlock? alias = null;
        if (!io)
        {
            alias = Text("", 12, "MutedTone");
            alias.Margin = new Thickness(0, 8, 0, 0);
            alias.Height = 18;
            strip.Children.Add(alias);
            meter.Margin = new Thickness(0, 8, 0, 0);
            strip.Children.Add(meter);
        }
        void UpdateDescription()
        {
            int? source = Value(latest, OutputSource(output));
            select.ToolTip = OutputDescription(output, source);
            if (alias is null) return;
            string? name = source is >= 7 and <= 10 ? customBusAlias(source.Value - 7) : null;
            alias.Text = name ?? "";
            alias.Visibility = name is null ? Visibility.Hidden : Visibility.Visible;
            alias.ToolTip = name;
        }
        renderers.Add(s =>
        {
            select.IsEnabled = preview || CanEdit(s);
            if (!select.IsDropDownOpen) select.SelectedValue = Value(s, OutputSource(output));
            UpdateDescription();
        });
    }

    private string OutputDescription(HardwareOutput output, int? source)
    {
        string details = source switch
        {
            >= 7 and <= 10 => BusSourceHint(source.Value - 7),
            >= 11 and <= 14 => MixHint(source.Value - 11),
            null => L10n.Text("SourceWaiting"),
            _ => SourceName(source.Value)
        };
        string basis = source.HasValue && !IsObserved(latest, OutputSource(output)) ? " · " + L10n.Text("Saved") : "";
        string title = output == HardwareOutput.Main ? L10n.Format("LineHeadphone", details) : details;
        return title + basis;
    }

    private string BusSourceHint(int bus)
    {
        string name = endpointName(EndpointKey.Bus(bus));
        string channels = FromBus(bus);
        return channels == name ? name : $"{name} · {channels}";
    }

    private string MixHint(int mix)
    {
        var strips = latest?.Workspace?.Mixes[mix];
        if (strips is null) return L10n.Format("MixLevelsWaiting", Mix(mix));
        var names = Enumerable.Range(0, 6).Where(source => HardwareStereo.Passes(strips, source))
            .SelectMany(source => source switch
            {
                0 => new[] { endpointName(EndpointKey.Analog) }, 1 => [endpointName(EndpointKey.Mobile)], _ => assignments[source - 2]
            }).ToArray();
        return names.Length == 0 ? L10n.Format("NoConnectedChannels", Mix(mix)) : $"{Mix(mix)} · {string.Join(", ", names)}";
    }

    public void ShowAssignments(string[][] value)
    {
        assignments = value;
        rendering = true;
        try
        {
            foreach (var update in assignmentRenderers) update();
        }
        finally { rendering = false; }
        Render();
    }

    private string FromBus(int index) => assignments[index].Length == 0 ? L10n.Text("NoVirtualChannels") : string.Join(", ", assignments[index]);
    private static void SetText(TextBlock label, string text) { label.Text = text; label.ToolTip = text; }

    public (string Summary, string Details) BusPath(int bus)
    {
        var paths = new List<string>();
        var details = new List<string>();
        if (latest?.Workspace is { } workspace)
        {
            for (int mix = 0; mix < workspace.Mixes.Length; mix++)
            {
                var strips = workspace.Mixes[mix];
                var (left, right) = HardwareStereo.PassingSides(strips, bus + 2);
                if (!left && !right) continue;
                var targets = FindDestinations(11 + mix, latest, out _);
                if (targets.Count == 0) continue;

                string destinations = string.Join(", ", targets);
                var strip = strips[bus + 2];
                string levels = (left, right) switch
                {
                    (true, true) when strip.Left.Db == strip.Right.Db => FormatDb(strip.Left.Db),
                    (true, true) => $"L {FormatDb(strip.Left.Db)}, R {FormatDb(strip.Right.Db)}",
                    (true, false) => $"L {FormatDb(strip.Left.Db)}",
                    _ => $"R {FormatDb(strip.Right.Db)}"
                };
                paths.Add($"{Mix(mix)} ({destinations})");
                details.Add($"{Mix(mix)} ({levels}) → {destinations}");
            }
        }
        var direct = FindDestinations(7 + bus, latest, out _);
        paths.AddRange(direct);
        details.AddRange(direct);
        if (paths.Count > 0) return (string.Join(" · ", paths), string.Join(Environment.NewLine, details));

        bool routesKnown = Enumerable.Range(0, Destinations.Length).All(i =>
            Value(latest, OutputSource((HardwareOutput)i)) is int source && (source < 11 || latest?.Workspace is not null));
        string fallback = routesKnown
            ? L10n.Text("BusUnassigned") : L10n.Text("HardwareRoutesWaiting");
        return (fallback, fallback);
    }

    private static bool LoopbackMuted(HardwareSnapshot? snapshot, HardwareOutput output) =>
        snapshot?.Workspace?.Outputs[(int)output] is { Left.Muted: true, Right.Muted: true };

    private bool IsDawTap(HardwareSnapshot? snapshot, HardwareOutput output, int bus) =>
        Value(snapshot, OutputSource(output)) == 7 + bus && !LoopbackMuted(snapshot, output);

    public string DawLoopbacks(int bus)
    {
        var matches = LoopbackOutputs.Where(output => IsDawTap(latest, output, bus)).ToArray();
        if (matches.Length > 0) return string.Join(" · ", matches.Select(output => DestinationName((int)output)));
        return LoopbackOutputs.All(output => Value(latest, OutputSource(output)).HasValue)
            ? L10n.Text("Unrouted") : L10n.Text("WaitingForStatus");
    }

    private string LoopbackDescription(HardwareOutput output)
    {
        int index = (int)output;
        string name = DestinationName(index);
        return name == Destinations[index] ? name : $"{name} ({Destinations[index]})";
    }

    public FrameworkElement DawControls(int bus, Func<bool> isolated)
    {
        int source = bus + 2;
        var rows = new StackPanel();
        rows.Children.Add(Text(L10n.Text("HardwareLoopback"), 11, "MutedTone"));
        var selected = Text(L10n.Text("LoopbackNone"), 12);
        var selectionTip = new ToolTip();
        var picker = new Button
        {
            Style = (Style)window.FindResource("LoopbackPickerButton"), Content = selected,
            Margin = new Thickness(0, 5, 0, 0), ToolTip = selectionTip
        };
        Accessible(picker, L10n.Format("HardwareLoopbackName", Bus(bus)));
        rows.Children.Add(picker);
        picker.Click += (_, _) => ToggleMenu(picker, () =>
        {
            var menu = Menu(picker);
            menu.MinWidth = picker.ActualWidth;
            bool editable = CanEdit(latest) && isolated() && latest?.Workspace is not null;
            foreach (var output in LoopbackOutputs)
            {
                var item = new MenuItem
                {
                    Header = DestinationName((int)output), ToolTip = LoopbackDescription(output),
                    IsCheckable = true, IsChecked = IsDawTap(latest, output, bus), IsEnabled = editable
                };
                item.Click += async (_, _) =>
                {
                    if (isolated())
                        await Commit(new HardwareEdit(HardwareSection.Output, HardwareField.LoopbackTap,
                            item.IsChecked ? 1 : 0, Index: (int)output, Bus: bus));
                };
                menu.Items.Add(item);
            }
            return menu;
        });
        var monitorRow = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        monitorRow.Margin = new Thickness(0, 12, 0, 0);
        var monitor = new ToggleButton { Style = (Style)window.FindResource("LoopbackSwitch"), VerticalAlignment = VerticalAlignment.Center };
        Accessible(monitor, L10n.Text("HeadphoneMonitorName"));
        Put(monitorRow, Text(L10n.Text("HeadphoneMonitor"), 11, "MutedTone"));
        Put(monitorRow, monitor, 1);
        rows.Children.Add(monitorRow);
        monitor.Click += async (_, _) =>
        {
            if (isolated() && latest?.Workspace?.Mixes[0] is { } mix)
            {
                bool audible = HardwareStereo.Passes(mix, source);
                if (audible || HardwareStereo.Passes(mix, source, unmute: true))
                    await Commit(new HardwareEdit(HardwareSection.Mix, HardwareField.Mute, audible ? 1 : 0, Index: source, Side: -1));
            }
            Render();
        };
        renderers.Add(s =>
        {
            var routes = LoopbackOutputs.Where(output => IsDawTap(s, output, bus)).ToArray();
            string? first = routes.Length == 0 ? null : DestinationName((int)routes[0]);
            selected.Text = routes.Length switch
            {
                0 => L10n.Text("LoopbackNone"),
                1 => first!,
                _ => L10n.Format("LoopbackMore", first!, routes.Length - 1)
            };
            selectionTip.Content = routes.Length == 0 ? DawLoopbacks(bus) :
                string.Join(Environment.NewLine, routes.Select(LoopbackDescription));
            AutomationProperties.SetItemStatus(picker, selected.Text);
            var mix = s?.Workspace?.Mixes[0];
            bool? audible = mix is null ? null : HardwareStereo.Passes(mix, source);
            monitor.IsChecked = audible;
            AutomationProperties.SetItemStatus(monitor, audible switch { true => L10n.Text("On"), false => L10n.Text("Off"), _ => L10n.Text("WaitingForStatus") });
            bool monitorAvailable = mix is not null && HardwareStereo.Passes(mix, source, unmute: true);
            monitor.ToolTip = mix is not null && !monitorAvailable ? L10n.Text("MonitorBlocked") :
                L10n.Text("MonitorToggle");
            monitor.IsEnabled = CanEdit(s) && isolated() && monitorAvailable;
        });
        return rows;
    }

    public string DescribeSignalFlow()
    {
        var outputs = Destinations.Select((dest, i) =>
        {
            ushort key = OutputSource((HardwareOutput)i);
            int? source = Value(latest, key);
            string known = source.HasValue ? SourceName(source.Value) : L10n.Text("Waiting");
            string origin = source.HasValue && !IsObserved(latest, key) ? $" ({L10n.Text("Saved")})" : "";
            return $"{DestinationName(i)}  │  {known}{origin}";
        });
        var paths = Enumerable.Range(0, 4).Select(i => $"{endpointName(EndpointKey.Bus(i))}  │  {BusPath(i).Summary}");
        var mixInputs = Enumerable.Range(0, 4).Select(i => L10n.Format("MixInputs", Mix(i), MixHint(i)));
        var knobs = Value(latest, MonitorBlend) is int percent
            ? $"Monitor Mix · {percent}%" + (IsObserved(latest, MonitorBlend) ? "" : " · " + L10n.Text("Saved"))
            : L10n.Text("MonitorKnobWaiting");
        return string.Join(Environment.NewLine, outputs.Concat(paths).Concat(mixInputs).Append(knobs));
    }

    private string SourceName(int id)
    {
        string stock = id switch
        {
            4 => "IN 4",
            6 => "IN 3+4",
            _ => OutputSources.FirstOrDefault(source => source.Id == id)?.Name ?? L10n.Text("Waiting")
        };
        if (EndpointKey.HardwareSource(id) is not { } key) return stock;
        string name = endpointName(key);
        return id is 1 or 3 ? name == key.HardwareLabel ? stock : $"{name} · IN {(id == 1 ? 1 : 2)}" : name;
    }

    private string DestinationName(int index) => index < 2 ? Destinations[index] : endpointName(EndpointKey.Loopback(index - 2));

    private string ListDestinations(int source, HardwareSnapshot? snapshot, out bool observed) =>
        string.Join(" · ", FindDestinations(source, snapshot, out observed));

    private List<string> FindDestinations(int source, HardwareSnapshot? snapshot, out bool observed)
    {
        bool allLive = true;
        var matches = new List<string>();
        for (int i = 0; i < Destinations.Length; i++)
        {
            ushort key = OutputSource((HardwareOutput)i);
            if (Value(snapshot, key) != source || i >= (int)HardwareOutput.Loopback12 && LoopbackMuted(snapshot, (HardwareOutput)i)) continue;
            matches.Add(DestinationName(i));
            allLive &= IsObserved(snapshot, key);
        }
        observed = allLive;
        return matches;
    }

    public void PushLoopbackMeters(StereoLevel[]? levels)
    {
        foreach (var (slot, meter) in loopbackMeters)
            meter.Push(levels is not null && slot < levels.Length ? levels[slot] : StereoLevel.Quiet);
    }

    public StereoLevel ReadPlaybackMeter(int bus) => latest is { } snapshot
        ? new(snapshot.Meters.GetValueOrDefault(PlaybackMeter(bus, 0), -120),
            snapshot.Meters.GetValueOrDefault(PlaybackMeter(bus, 1), -120))
        : StereoLevel.Quiet;

    private static Border ColumnFrame(Grid grid) => new()
    {
        Style = (Style)Application.Current.FindResource("MixerColumnFrame"), Child = grid
    };

    private static StackPanel Strip(Grid grid, int column)
    {
        var strip = new StackPanel();
        PutMixerColumn(grid, column, strip);
        return strip;
    }

    private static Grid IoStrip(Grid grid, int column)
    {
        var strip = new Grid { VerticalAlignment = VerticalAlignment.Top };
        foreach (double height in new[] { IoHeaderHeight, IoSelectorHeight, 24d, 16, 40, 32 })
            strip.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        PutMixerColumn(grid, column, strip);
        return strip;
    }

    private static TextBlock IoTitle(string caption)
    {
        var title = Text(caption, 14, bold: true);
        title.Height = IoTitleHeight;
        return title;
    }

    private static void AddIoLevels(Grid strip, FaderControl fader, FrameworkElement meter)
    {
        fader.Slider.Height = 24;
        // Match the LED rail, leaving the same gutter as the meter lane labels.
        fader.Root.Margin = new Thickness(MeterLabelWidth, 0, 0, 0);
        Put(strip, fader.Root, row: 2);
        Put(strip, meter, row: 3);
    }

    private static void AddIoOutputLevels(Grid strip, string label, FaderControl fader, FrameworkElement meter, Border sides)
    {
        var title = IoTitle(label);
        fader.Reading.Width = double.NaN;
        fader.Reading.FontSize = 12;
        var mute = fader.Mute!;
        mute.Height = IoHeaderHeight;
        Put(strip, Header(title, IoHeaderHeight, fader.Reading, mute));
        sides.HorizontalAlignment = HorizontalAlignment.Right;
        Put(strip, sides, row: 1);
        AddIoLevels(strip, fader, meter);
    }

    private static Grid Header(FrameworkElement title, double height, params FrameworkElement[] controls)
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, -2)
        };
        foreach (var control in controls)
        {
            if (control is ToggleButton { Content: not "M" }) control.Margin = new Thickness(3, 0, 0, 0);
            actions.Children.Add(control);
        }
        var row = HeaderRow(title, actions);
        row.Height = height;
        return row;
    }


    private static Grid HeaderRow(FrameworkElement title, FrameworkElement actions)
    {
        var row = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        row.MinHeight = 24;
        if (title is InlineEndpointName name) name.RevealOnHover(row);
        Put(row, title);
        Put(row, actions, 1);
        return row;
    }

    private static StackPanel ControlRow(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var control in controls)
        {
            control.Margin = new Thickness(row.Children.Count == 0 ? 0 : 8, 0, 0, 0);
            row.Children.Add(control);
        }
        return row;
    }

    private Button DeckButton(string caption) => new() { Content = caption, Padding = new Thickness(4, 0, 4, 0), Style = (Style)window.FindResource("DeckButton") };
    private Button ActionButton(string caption) => new() { Content = caption, Style = (Style)window.FindResource("HardwareAction") };

    private void ClosePopovers()
    {
        foreach (var (popup, _) in popovers) popup.IsOpen = false;
    }

    private Popup CreatePopover(FrameworkElement anchor, StackPanel content)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, VerticalOffset = -6,
            AllowsTransparency = true, StaysOpen = true, Focusable = false,
            Child = new Border
            {
                Background = Tone("PopupTone"), BorderBrush = Tone("TrayBorderTone"), BorderThickness = new Thickness(1),
                Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Child = content
            }
        };
        popovers.Add((popup, [anchor]));
        return popup;
    }

    private void TogglePopover(Popup popup, FrameworkElement anchor, double horizontalOffset = 0)
    {
        bool open = !popup.IsOpen || popup.PlacementTarget != anchor;
        ClosePopovers();
        if (!open) return;
        popup.PlacementTarget = anchor;
        popup.HorizontalOffset = horizontalOffset;
        popup.IsOpen = true;
    }

    private StackPanel InputSettings(Button anchor, out Popup popup)
    {
        var rows = new StackPanel { Width = 192 };
        var heading = Text(L10n.Text("InputSetup"), 13, bold: true);
        heading.Margin = new Thickness(0, 0, 0, 6);
        rows.Children.Add(heading);
        var panel = CreatePopover(anchor, rows);
        panel.HorizontalOffset = -104;
        popup = panel;
        anchor.Click += (_, _) => TogglePopover(panel, anchor, -104);
        return rows;
    }

    private void AddInputBadge(Panel badges, string label, Popup popup, Func<HardwareSnapshot?, bool> active, Action? select = null)
    {
        var badge = new Button
        {
            Content = label, Style = (Style)window.FindResource("InputBadge"), Margin = new Thickness(6, 0, 0, 0),
            ToolTip = L10n.Format("InputSetupLabel", label)
        };
        if (label == "48V")
        {
            badge.Background = Tone("AlertTone");
            badge.Foreground = Tone("AlertTextTone");
            badge.FontWeight = FontWeights.Bold;
        }
        Accessible(badge, L10n.Format("InputBadgeName", label));
        badge.Click += (_, _) =>
        {
            select?.Invoke();
            TogglePopover(popup, badge);
        };
        popovers.Find(item => item.Popup == popup).Anchors.Add(badge);
        renderers.Add(s => badge.Visibility = active(s) ? Visibility.Visible : Visibility.Collapsed);
        badges.Children.Add(badge);
    }

    private void AddSetting(StackPanel rows, string caption, Func<HardwareEdit> edit, Func<HardwareSnapshot?, int?> read,
        string? note = null, Func<HardwareSnapshot?, bool>? saved = null)
    {
        var row = GridWithColumns(new(1, GridUnitType.Star), GridLength.Auto);
        row.MinHeight = 36;
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Text(caption, 12);
        var annotation = note is null ? null : Text(note, 11, "AmberTone");
        labels.Children.Add(title);
        if (annotation is not null) labels.Children.Add(annotation);
        Put(row, labels);
        bool phantom = edit().Field == HardwareField.Phantom;
        var toggle = new ToggleButton { Style = (Style)window.FindResource(phantom ? "PhantomInputSwitch" : "LoopbackSwitch") };
        BindSwitch(toggle, edit, read, caption, saved);
        if (phantom)
        {
            renderers.Add(s =>
            {
                bool active = read(s) == 1;
                title.Foreground = Tone(active ? "AlertTextTone" : "TextTone");
                if (annotation is not null) annotation.Foreground = Tone(active ? "AlertTextTone" : "AmberTone");
            });
        }
        Put(row, toggle, 1);
        rows.Children.Add(row);
    }

    private ToggleButton Switch(string label, Func<HardwareEdit> edit, Func<HardwareSnapshot?, int?> read)
    {
        var button = new ToggleButton
        {
            Content = label,
            Style = (Style)window.FindResource(label == "SOLO" ? "SoloHardwareSwitch" : "HardwareSwitch")
        };
        BindSwitch(button, edit, read, label);
        return button;
    }


    private void BindSwitch(ToggleButton button, Func<HardwareEdit> edit, Func<HardwareSnapshot?, int?> read,
        string title, Func<HardwareSnapshot?, bool>? saved = null)
    {
        Accessible(button, title);
        button.Click += async (_, _) =>
        {
            if (rendering || !CanEdit(latest)) return;
            var command = edit();
            bool next = button.IsChecked == true;
            if (command.Field == HardwareField.Phantom)
            {
                if (ConfirmPhantomEdit(command, next, message => DarkWindow.ConfirmPhantom(window, message)) is not { } confirmed)
                {
                    Render();
                    return;
                }
                command = confirmed;
            }

            await Commit(command with { Value = next ? 1 : 0 });
        };
        renderers.Add(s =>
        {
            int? value = read(s);
            button.IsChecked = value.HasValue ? value == 1 : null;
            bool needsWorkspace = edit().Field is HardwareField.Mute or HardwareField.Solo or HardwareField.Phase or HardwareField.Link;
            button.IsEnabled = ControlsEnabled(s) && (!needsWorkspace || s!.Workspace is not null);
            bool isSaved = value.HasValue && saved?.Invoke(s) == true;
            button.ToolTip = value.HasValue ? (isSaved ? L10n.Format("SavedStatus", title) : title) : L10n.Format("StatusPending", title);
            AutomationProperties.SetItemStatus(button, isSaved ? L10n.Text("Saved") : "");
        });
    }

    internal static HardwareEdit AnalogInputEdit(HardwareField field, int side, bool linked)
    {
        if (linked && field is HardwareField.Level or HardwareField.Mute or HardwareField.Solo or HardwareField.Monitor or HardwareField.Phase)
            return new(HardwareSection.Input, field, 0, (int)HardwareInput.Analog1, Side: -1);
        return new(HardwareSection.Input, field, 0, (int)(side == 0 ? HardwareInput.Analog1 : HardwareInput.Analog2), side);
    }

    internal static HardwareEdit? ConfirmPhantomEdit(HardwareEdit command, bool enabled, Func<string, bool> confirm)
    {
        string input = command.Side == -1 ? "Analog IN 1/2" :
            command.Index == (int)HardwareInput.Analog1 ? "Analog IN 1" : "Analog IN 2";
        return confirm(L10n.Format(enabled ? "ConfirmPhantomOn" : "ConfirmPhantomOff", input)) ? command with { Confirmed = true } : null;
    }

    private FaderControl LevelControl(Func<HardwareEdit> edit, Func<HardwareSnapshot?, int?> read,
        Func<HardwareEdit> muteEdit, Func<HardwareSnapshot?, int?> muted, int minimum = -90, string? name = null)
    {
        var fader = new FaderControl(name ?? L10n.Text("HardwareLevel"), displayReading: false, minimum: minimum, maximum: 20, displayMute: false);
        var slider = fader.Slider;
        var toggle = fader.Mute!;
        slider.DimWhenDisabled = true;
        int Decode(double position) => position == slider.Minimum ? OffDb : (int)Math.Round(position, 0);
        var active = WireGesture(slider, value => Commit(edit() with { Value = Decode(value) }));
        slider.ValueChanged += (_, _) =>
        {
            if (active()) FaderControl.DisplayReading(fader.Reading, Decode(slider.Value), slider.Value == slider.Minimum, slider.IsMuted);
        };
        toggle.Click += async (_, _) =>
        {
            if (!rendering) await Commit(muteEdit() with { Value = toggle.IsChecked == true ? 1 : 0 });
        };
        renderers.Add(s =>
        {
            int? value = read(s);
            int? flag = muted(s);
            slider.IsEnabled = ControlsEnabled(s) && value.HasValue;
            slider.IsMuted = flag == 1;
            if (!active())
            {
                slider.Value = value is int db && db != OffDb ? db : slider.Minimum;
                if (value.HasValue) FaderControl.DisplayReading(fader.Reading, value.Value, value.Value == OffDb, flag == 1);
                else fader.Reading.Text = "—";
            }
            toggle.IsEnabled = ControlsEnabled(s) && s!.Workspace is not null;
            toggle.IsChecked = flag.HasValue ? flag == 1 : null;
        });
        return fader;
    }


    private Border SidePicker(string left, string right, Func<int> selected, Action<int> choose, Border? track = null)
    {
        var segments = new UniformGrid { Columns = 2, Rows = 1 };
        var style = (Style)window.FindResource("ChannelSegment");
        var first = new ToggleButton { Content = left, Style = style };
        var second = new ToggleButton { Content = right, Style = style };
        segments.Children.Add(first);
        segments.Children.Add(second);
        first.Click += (_, _) => { choose(0); Render(); };
        second.Click += (_, _) => { choose(1); Render(); };
        renderers.Add(_ =>
        {
            bool leftSelected = selected() == 0;
            first.IsChecked = leftSelected;
            second.IsChecked = !leftSelected;
        });
        track ??= new Border { Style = (Style)window.FindResource("HeaderSegmentTrack") };
        track.Child = segments;
        return track;
    }

    private Button InputPan(int source, Func<int> side, Func<HardwareSnapshot?, int?> muted, out Popup popup,
        FrameworkElement? selector = null) =>
        PanControl(() => new(HardwareSection.Mix, HardwareField.Pan, 0, source, side(), mixBus),
            s => s?.Workspace?.Mixes[mixBus][source], side, source != 0,
            s => muted(s) == 1, out popup, selector,
            source == 0 ? "Analog IN" : "Mobile IN");

    internal static string PanLabel(double position)
    {
        int offset = (int)Math.Round(position - 50, MidpointRounding.AwayFromZero);
        return offset == 0 ? L10n.Text("PanCenter") : offset < 0 ? L10n.Format("PanLeft", -offset) : L10n.Format("PanRight", offset);
    }

    private Button PanControl(Func<HardwareEdit> edit, Func<HardwareSnapshot?, HardwareStereo?> read,
        Func<int> side, bool stereo, Func<HardwareSnapshot?, bool> isMuted, out Popup popup,
        FrameworkElement? selector, string channelLabel)
    {
        var chip = ActionButton(PanLabel(50));
        chip.ToolTip = L10n.Text("PanReset");
        Accessible(chip, L10n.Format("ChannelPan", channelLabel));
        var rows = new StackPanel();
        var heading = Text(L10n.Text("Pan"), 13, bold: true);
        heading.Margin = new Thickness(0, 0, 0, 5);
        rows.Children.Add(heading);
        if (selector is not null) rows.Children.Add(selector);
        var row = GridWithColumns(new(13), new(160), new(13));
        var slider = new GainSlider { Minimum = 0, Maximum = 100, Value = 50, Style = (Style)window.FindResource("PanSliderStyle") };
        Accessible(slider, L10n.Format("ChannelPanPosition", channelLabel));
        Put(row, Number("L", 11, "TertiaryTone"));
        Put(row, slider, 1);
        Put(row, Number("R", 11, "TertiaryTone"), 2);
        rows.Children.Add(row);
        var presets = new UniformGrid { Rows = 1 };
        rows.Children.Add(presets);
        var panel = CreatePopover(chip, rows);
        popup = panel;
        chip.Click += (_, _) => TogglePopover(panel, chip);
        void Display()
        {
            double position = slider.Value;
            // The vendor values measure outward from the opposite end for each side.
            // Use both legs for the chip while the popup slider edits the selected leg.
            if (stereo && read(latest) is { } pair)
                position = (position + pair.PanPosition(1 - side())) / 2;
            ShowPan(position);
        }

        void ShowPan(double position)
        {
            chip.Content = PanLabel(position);
            AutomationProperties.SetItemStatus(chip, (string)chip.Content);
        }

        async Task Apply(double position)
        {
            if (!ControlsEnabled(latest) || !slider.IsEnabled) return;
            int value = (int)Math.Round(position, MidpointRounding.AwayFromZero);
            slider.Value = position;
            Display();
            await Commit(edit() with { Value = side() == 0 ? 100 - value : value });
        }

        foreach (var (caption, position) in new[] { (L10n.Text("Left"), 0d), (L10n.Text("Center"), 50d), (L10n.Text("Right"), 100d) })
        {
            var preset = DeckButton(caption);
            preset.Margin = new Thickness(2, 0, 2, 0);
            preset.Click += async (_, _) => await Apply(position);
            presets.Children.Add(preset);
        }
        chip.PreviewMouseLeftButtonDown += async (_, args) =>
        {
            if (args.ClickCount != 2) return;
            args.Handled = true;
            panel.IsOpen = false;
            if (!stereo) { await Apply(50); return; }
            if (!ControlsEnabled(latest) || !slider.IsEnabled) return;
            slider.Value = side() == 0 ? 0 : 100;
            ShowPan(50);
            await Commit(edit() with { Side = -1, Value = 50 });
        };
        var active = WireGesture(slider, Apply, allowPreview: true);
        slider.ValueChanged += (_, _) => { if (active()) Display(); };
        renderers.Add(s =>
        {
            int? value = read(s)?.PanPosition(side());
            slider.IsEnabled = ControlsEnabled(s) && value.HasValue;
            presets.IsEnabled = slider.IsEnabled;
            slider.IsMuted = isMuted(s);
            if (!active()) slider.Value = value ?? 50;
            Display();
        });
        return chip;
    }


    private Func<bool> WireGesture(GainSlider slider, Func<double, Task> commit, bool allowPreview = false)
    {
        bool active = false;
        double start = 0;
        bool CanInteract() => allowPreview ? ControlsEnabled(latest) : CanEdit(latest);
        void Begin()
        {
            active = !rendering && CanInteract();
            start = slider.Value;
        }

        slider.PreviewMouseLeftButtonDown += (_, _) => Begin();
        slider.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler(async (_, _) =>
        {
            if (!active) return;
            active = false;
            if (slider.Value != start) await commit(slider.Value);
        }), true);
        slider.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                if (!active) Begin();
        };
        slider.KeyUp += async (_, _) =>
        {
            if (!active || slider.IsMouseCaptureWithin) return;
            active = false;
            if (slider.Value != start) await commit(slider.Value);
        };
        slider.LostKeyboardFocus += (_, _) => active = false;
        slider.StepCompleted += async (_, _) =>
        {
            active = false;
            if (!rendering && CanInteract()) await commit(slider.Value);
        };
        return () => active;
    }

    private FrameworkElement HardwareMeter(string left, string right, ushort leftKey, ushort rightKey)
    {
        var row = GridWithColumns(new(MeterLabelWidth), new(1, GridUnitType.Star));
        row.Height = 16;
        var labels = new Canvas { Height = 16, VerticalAlignment = VerticalAlignment.Center };
        AddLane(left, -4);
        AddLane(right, 8);
        void AddLane(string caption, double top)
        {
            var label = Number(caption, 10, "TertiaryTone");
            label.Width = 6;
            label.TextAlignment = TextAlignment.Center;
            Canvas.SetTop(label, top);
            labels.Children.Add(label);
        }
        Put(row, labels);
        var meter = new LedMeter(stereo: true);
        Put(row, meter, 1);

        renderers.Add(s => meter.Push(new(Level(leftKey), Level(rightKey))));
        double Level(ushort key) => latest?.Meters.GetValueOrDefault(key, -120) ?? -120;
        return row;
    }

    private static ComboBox Picker(string name, Option[]? source = null)
    {
        var combo = new ComboBox { ItemsSource = source, DisplayMemberPath = nameof(Option.Name), SelectedValuePath = nameof(Option.Id) };
        Accessible(combo, name);
        return combo;
    }

    private FrameworkElement DriverPicker(string label, HardwareField field, Func<HardwareDriverState, IReadOnlyList<int>> choices,
        Func<HardwareDriverState, int> read, Func<int, string> display, double groupGap)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, groupGap, 0) };
        var text = Text(label, 12, "DriverLabelTone");
        text.Margin = new Thickness(0, 0, 8, 0);
        group.Children.Add(text);
        var picker = Picker(label);
        picker.Style = (Style)window.FindResource("TrayPicker");
        group.Children.Add(picker);
        picker.SelectionChanged += async (_, _) =>
        {
            if (!rendering && picker.SelectedValue is int value) await Commit(new(HardwareSection.Device, field, value));
        };
        IReadOnlyList<int>? offered = null;
        renderers.Add(s =>
        {
            picker.IsEnabled = CanEdit(s);
            if (s is null) { if (offered is not null) { offered = null; picker.ItemsSource = null; } return; }
            var available = choices(s.Driver);
            if (offered is null || !available.SequenceEqual(offered))
            {
                offered = available;
                picker.ItemsSource = offered.Select(value => new Option(value, display(value))).ToArray();
            }
            if (!picker.IsDropDownOpen) picker.SelectedValue = read(s.Driver);
        });
        return group;
    }

    private int? Value(HardwareSnapshot? s, ushort key)
    {
        if (readOnly && key != MonitorBlend && s?.Workspace?.Values.TryGetValue(key, out int saved) == true)
            return saved;
        return s?.Values.TryGetValue(key, out int value) == true ? value : null;
    }

    private bool IsObserved(HardwareSnapshot? s, ushort key) => s?.Observed.ContainsKey(key) == true &&
        (!readOnly || key == MonitorBlend || s.Workspace?.Values.ContainsKey(key) != true);
    private static int? Flag(HardwareLevel? value, Func<HardwareLevel, bool> read) => value is null ? null : read(value) ? 1 : 0;
    private bool CanEdit(HardwareSnapshot? s) => !preview && !readOnly && !resizeSuspended && !editingHardware && s?.Armed == true;
    private bool ControlsEnabled(HardwareSnapshot? s) => CanEdit(s) || preview && s?.Armed == true;

    private async Task Commit(HardwareEdit edit)
    {
        var current = backend;
        if (current is null || closing || !CanEdit(latest)) return;
        editingHardware = true;
        try { await Task.Run(async () => await current.EditAsync(edit)); }
        catch (Exception error) when (Expected(error)) { if (backend == current) Report("HardwareEditFailed", error); }
        finally { editingHardware = false; Render(); }
        if (edit.Field is HardwareField.Level or HardwareField.Solo or HardwareField.Mute)
            routingChanged();
    }

    private async Task TickAsync()
    {
        if (closing || resizeSuspended) return;
        long now = Environment.TickCount64;
        try
        {
            if (now >= nextWorkspace && CanImport)
            {
                nextWorkspace = now + 1500;
                await RefreshWorkspace();
            }
            if (resizeSuspended) return;
            if (backend is { } stale && !stale.Read().Connected)
            {
                backend = null;
                await Task.Run(async () => await stale.DisposeAsync());
                nextConnect = now + 2000;
                deviceLost();
            }
            else if (backend is null && now >= nextConnect)
            {
                nextConnect = now + 2000;
                await workspaceRefresh.WaitAsync();
                try
                {
                    var current = backend = await Task.Run(OpenBackend);
                    if (savedWorkspace is { } saved)
                        await Task.Run(async () => await current.MergeWorkspaceAsync(saved));
                }
                finally { workspaceRefresh.Release(); }
                connectionError = false;
                nextRefresh = now + 1500;
            }
            else if (backend?.Read().Connected == true && now >= nextRefresh)
            {
                nextRefresh = now + 1500;
                var current = backend;
                try { await Task.Run(async () => await current.RefreshAsync()); }
                catch (Exception error) when (Expected(error))
                {
                    backend = null;
                    await Task.Run(async () => await current.DisposeAsync());
                    nextConnect = now + 2000;
                    if (error is TusbAudioException { IsDisconnected: true }) deviceLost();
                    throw;
                }
            }
        }
        catch (Exception error) when (Expected(error))
        {
            if (!connectionError) CrashLog.Write("Hardware connection", error);
            connectionError = true;
        }
        Render();
    }

    public async Task ImportWorkspace()
    {
        if (!CanImport) return;
        var seed = await RefreshWorkspace(force: true);
        if (!closing)
        {
            if (seed is not null) notify("WorkspaceRead", [seed.Name]);
            else notify(workspaceError ? "WorkspaceReadFailed" : "WorkspaceUnavailable", []);
        }
        Render();
    }

    private async Task<HardwareWorkspace?> RefreshWorkspace(bool force = false)
    {
        long request = ++workspaceRequest;
        await workspaceRefresh.WaitAsync();
        try
        {
            if (!CanImport || request != workspaceRequest) return null;
            var previous = force ? null : savedWorkspace;
            var seed = await Task.Run(() => ControlCenterWorkspace.ReadCurrent(ControlCenterWorkspace.SettingsPath, previous));
            if (!CanImport || request != workspaceRequest) return null;
            if (!ReferenceEquals(seed, savedWorkspace))
            {
                var current = backend;
                if (current is not null)
                    await Task.Run(async () => await current.MergeWorkspaceAsync(seed));
                if (!CanImport || request != workspaceRequest) return null;
                savedWorkspace = seed;
            }
            workspaceError = false;
            return seed;
        }
        catch (Exception error) when (Expected(error))
        {
            if (request == workspaceRequest)
            {
                if (!workspaceError || force) CrashLog.Write("TOPPING workspace read", error);
                workspaceError = true;
            }
            return null;
        }
        finally { workspaceRefresh.Release(); }
    }

    private async Task<IHardwareControlBackend> OpenBackend()
    {
        IHidTransport hid = mock ? new MockHidTransport() : new Win32HidTransport(readOnly);
        IHardwareDriver? driver = null;
        try
        {
            driver = mock ? new MockHardwareDriver() : new TusbHardwareDriver();
            var result = new ToppingE2x2OtgHardwareBackend(hid, driver, readOnly, mock ? null : new HardwareStateStore());
            if (mock) result.Import(PreviewSnapshot().Workspace!);
            return result;
        }
        catch
        {
            driver?.Dispose();
            await hid.DisposeAsync();
            throw;
        }
    }

    private void Render()
    {
        if (closing) return;
        if (!preview)
        {
            latest = backend?.Read() is { Connected: true } current ? current :
                savedWorkspace is { } seed ? new("", false, false, UnknownDriver, seed, seed.Values, new Dictionary<ushort, int>()) : null;
        }
        rendering = true;
        try
        {
            protection.IsChecked = IsArmed;
            protection.IsEnabled = !readOnly && !resizeSuspended && latest?.Connected == true;
            AutomationProperties.SetItemStatus(protection, readOnly ? L10n.Text("ReadOnly") : IsArmed ? L10n.Text("Armed") : L10n.Text("Disarmed"));
            if (protection.IsEnabled)
                protection.ClearValue(FrameworkElement.ToolTipProperty);
            else
                protection.ToolTip = string.Join(Environment.NewLine, new[]
                {
                    L10n.Text("HardwareLocked"),
                    workspaceError ? L10n.Text("WorkspaceReadFailed") : null,
                    connectionError ? L10n.Text("HardwareAccessFailed") : null
                }.Where(line => !string.IsNullOrEmpty(line)));

            foreach (var update in renderers) update(latest);
        }
        finally { rendering = false; }
        var sources = Destinations.Select((_, i) =>
        {
            ushort key = OutputSource((HardwareOutput)i);
            return (Value(latest, key) ?? 0, IsObserved(latest, key));
        }).ToArray();
        if (!sources.SequenceEqual(lastSources) || !ReferenceEquals(lastWorkspace, latest?.Workspace))
        {
            lastSources = sources;
            lastWorkspace = latest?.Workspace;
            routingChanged();
        }
    }

    private static HardwareSnapshot PreviewSnapshot()
    {
        var driver = new MockHardwareDriver().Read();
        HardwareLevel[] inputs = [new(-3), new(0), new(-12)];
        HardwareStereo Stereo(int db, bool muted = false, int pan = 100) =>
            new(new(db, Pan: pan, Muted: muted), new(db, Pan: pan, Muted: muted), true);
        HardwareStereo[] outputs = [Stereo(0) with { Linked = false }, Stereo(-6), Stereo(-4), Stereo(-6), Stereo(0)];
        HardwareStereo[][] mixes = Enumerable.Range(0, 4).Select(bus => Enumerable.Range(0, 6)
            .Select(source => Stereo(source < 2 ? -12 : 0, source >= 2 && source - 2 != bus, source == 0 ? 50 : 100)).ToArray()).ToArray();
        mixes[0][0] = mixes[0][0] with { Linked = false };
        mixes[0][3] = Stereo(0);
        mixes[0][4] = Stereo(0);
        int[] sources = [11, 11, 8, 9, 10];
        var values = Destinations.Select((_, i) => (OutputSource((HardwareOutput)i), sources[i])).ToDictionary(x => x.Item1, x => x.Item2);
        values[InputSwitch(HardwareInput.Analog1, HardwareInputSwitch.Monitor)] = 1;
        values[InputSwitch(HardwareInput.Analog2, HardwareInputSwitch.Monitor)] = 1;
        values[InputSwitch(HardwareInput.Analog1, HardwareInputSwitch.Phantom)] = 0;
        values[InputSwitch(HardwareInput.Analog2, HardwareInputSwitch.Phantom)] = 0;
        values[InputSwitch(HardwareInput.Analog1, HardwareInputSwitch.Instrument)] = 1;
        values[InputSwitch(HardwareInput.Analog2, HardwareInputSwitch.Instrument)] = 1;
        values[InputSwitch(HardwareInput.Mobile, HardwareInputSwitch.Monitor)] = 0;
        values[MonitorBlend] = 100;
        values[PhoneGain] = 0;
        var meters = new Dictionary<ushort, int>
        {
            [InputMeter(HardwareInput.Analog1)] = -18, [InputMeter(HardwareInput.Analog2)] = -30,
            [InputMeter(HardwareInput.Mobile)] = -26
        };
        for (int i = 0; i < Destinations.Length; i++)
        {
            meters[OutputMeter((HardwareOutput)i, 0)] = -2 - i * 7;
            meters[OutputMeter((HardwareOutput)i, 1)] = -14 - i * 5;
        }
        for (int i = 0; i < 4; i++)
        {
            meters[PlaybackMeter(i, 0)] = -9 - i * 4;
            meters[PlaybackMeter(i, 1)] = -13 - i * 4;
        }
        return new("WPF preview", true, false, driver, new("Preview", inputs, mixes, outputs, values), values, meters) { Observed = values };
    }

    internal void PreviewAnalogIo(bool armed, bool linked, bool phantom)
    {
        var snapshot = PreviewSnapshot();
        var workspace = snapshot.Workspace!;
        var mix = workspace.Mixes[mixBus];
        mix[0] = mix[0] with { Linked = linked };
        if (armed || phantom)
        {
            var values = new Dictionary<ushort, int>(snapshot.Values)
            {
                [InputSwitch(HardwareInput.Analog1, HardwareInputSwitch.Phantom)] = 1
            };
            workspace.Inputs[(int)HardwareInput.Analog1] = new HardwareLevel(-3, Muted: true, Solo: true, Phase: true);
            snapshot = snapshot with { Armed = armed, Values = values, Observed = values };
        }
        PreviewHardware(snapshot);
    }

    internal void PreviewMixStrips(bool armed)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        var snapshot = PreviewSnapshot();
        var workspace = snapshot.Workspace!;
        workspace.Mixes[0][2] = new(new(-18, Pan: 46), new(-18), true);
        workspace.Mixes[0][3] = new(new(-12, Muted: true), new(-12, Pan: 52, Muted: true), true);
        workspace.Mixes[0][4] = new(new(-6, Pan: 62, Solo: true), new(-6, Solo: true), true);
        latest = snapshot with { Armed = armed };
        SelectTab(1);
    }

    internal (Popup Input, Popup Pan) PreviewPopovers() => (analogSettings, mobilePan);
    internal Popup PreviewMixPan(int source) => mixPans[source];
    internal bool PreviewPopoverIsOpen(Button anchor) => popovers.Any(item => item.Popup.IsOpen && item.Popup.PlacementTarget == anchor);

    internal void PreviewHardware(HardwareSnapshot snapshot)
    {
        if (!preview) throw new InvalidOperationException("A preview window is required.");
        latest = snapshot;
        Render();
    }

    public bool IsArmed => latest?.Armed == true;
    public bool IsConnected => latest?.Connected == true;
    public void Disarm() => backend?.Arm(false);

    public async Task SuspendForResizeAsync()
    {
        resizeSuspended = true;
        timer.Stop();
        ClosePopovers();
        Disarm();
        Render();
        if (work is { } active) await active;
        var current = backend;
        backend = null;
        if (current is not null) await Task.Run(async () => await current.DisposeAsync());
        Render();
    }

    public void ResumeAfterResize()
    {
        resizeSuspended = false;
        nextConnect = nextRefresh = nextWorkspace = 0;
        if (!closing) Start();
    }

    private void Report(string key, Exception error)
    {
        CrashLog.Write(key, error);
        notify(key, []);
    }

    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or InvalidOperationException or OperationCanceledException or KeyNotFoundException or JsonException
        or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or FormatException;

    public async ValueTask DisposeAsync()
    {
        closing = true;
        timer.Stop();
        if (work is not null) await work;
        if (backend is not null) await backend.DisposeAsync();
    }
}
