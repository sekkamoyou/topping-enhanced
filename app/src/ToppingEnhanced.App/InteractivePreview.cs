using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Storage;

namespace ToppingEnhanced.App;

internal static class InteractivePreview
{
    private const int Width = 1560;
    private const int Height = 920;

    public static async Task Capture(string location, string scene, int width, int height, string? language, int pairs)
    {
        var window = new MainWindow(preview: true, previewLanguage: language, previewPairs: pairs)
        {
            Width = width, Height = height, ShowInTaskbar = false, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.WorkArea.Left, Top = SystemParameters.WorkArea.Top
        };
        nint foreground = GetForegroundWindow();
        GetCursorPos(out NativePoint cursor);
        NativePoint? hoverPoint = null;
        try
        {
            window.Show();
            window.Activate();
            await Idle(window);
            FrameworkElement? overlay = null;
            switch (scene)
            {
                case "dropbtn-hover-align":
                    window.QaShowFullPlaybackLane();
                    await Idle(window);
                    var hovered = window.QaAddChannelButton(2);
                    hoverPoint = CursorAt(hovered, hovered.ActualWidth / 2, hovered.ActualHeight / 2);
                    await Idle(window);
                    CaptureDropAlignment(window, location);
                    return;
                case "scrollbar-spacing":
                    window.QaShowFullPlaybackLane();
                    await Idle(window);
                    var scroller = window.QaChannelList(0);
                    scroller.ScrollToEnd();
                    await Idle(window);
                    CaptureScrollSpacing(window, location);
                    return;
                case "io-alignment":
                    window.QaShowFullPlaybackLane();
                    await Idle(window);
                    RecordMixerAlignment(window, location);
                    Save(window.PreviewContent, null, scene, location);
                    return;
                case "io-gain-layout":
                    window.QaEnableDaw();
                    await Idle(window);
                    VerifyUnity(window);
                    string inputMetrics = MeasureInputAlignment(window) + Environment.NewLine + MeasureInputGainLayout(window);
                    window.SelectHardwareTab(HardwareTab.Outputs);
                    await Idle(window);
                    VerifyUnity(window);
                    string outputMetrics = MeasureMonitorLayout(window);
                    window.SelectHardwareTab(HardwareTab.Inputs);
                    await Idle(window);
                    WriteMetrics(location, inputMetrics + Environment.NewLine + outputMetrics +
                        Environment.NewLine + MeasureCardMeterClearance(window));
                    break;
                case "mix-action-layout":
                    window.QaEnableDaw();
                    window.SelectHardwareTab(HardwareTab.Mixer);
                    await Idle(window);
                    WriteMetrics(location, MeasureActionRows((FrameworkElement)window.FindName("HardwareHost"), "SOLO", 2));
                    break;
                case "io":
                    window.QaEnableDaw();
                    break;
                case "io-armed":
                    window.QaEnableDaw();
                    var protection = window.QaProtectionButton;
                    ((IToggleProvider)new ToggleButtonAutomationPeer(protection)).Toggle();
                    if (protection.IsChecked != true || AutomationProperties.GetName(protection) != L10n.Text("HardwareUnlocked"))
                        throw new InvalidOperationException("The hardware padlock did not unlock in preview.");
                    break;
                case "paired-rename":
                    window.QaEnableDaw();
                    await window.QaRenameEndpoint(EndpointKey.VirtualPlayback(1), "Game", inlineEdit: true);
                    window.SelectHardwareTab(HardwareTab.VirtualLoopback);
                    break;
                case "direct-loopback":
                case "direct-loopback-bottom":
                case "sparse-loopback":
                case "empty-loopback":
                    window.QaEnableDaw();
                    if (scene is "sparse-loopback" or "empty-loopback")
                    {
                        int[] kept = scene == "sparse-loopback" ? [0, 3, 5] : [];
                        foreach (int slot in window.QaVisibleSlots.Where(slot => !kept.Contains(slot))) window.QaSetSlot(slot, false);
                        pairs = kept.Length;
                    }
                    window.SelectHardwareTab(HardwareTab.VirtualLoopback);
                    await Idle(window);
                    if (pairs == 0)
                    {
                        if (!Descendants(window.PreviewContent).OfType<TextBlock>().Any(text =>
                            text.Text == L10n.Text("NoActiveVirtualChannels")))
                            throw new InvalidOperationException("The empty virtual loopback state is missing.");
                        break;
                    }
                    var virtualList = VirtualLoopbackViewer(window);
                    if (scene == "direct-loopback-bottom")
                    {
                        virtualList.ScrollToBottom();
                        await Idle(window);
                        if (virtualList.ScrollableHeight > 0 && Math.Abs(virtualList.VerticalOffset - virtualList.ScrollableHeight) > .5)
                            throw new InvalidOperationException("The last virtual row could not be reached.");
                    }
                    WriteMetrics(location, MeasureVirtualLoopbacks(window, pairs));
                    break;
                case "remove-channel-hover":
                {
                    window.QaEnableDaw();
                    var removableCard = window.QaFirstPlaybackCard;
                    var remove = window.QaRemoveButton(0);
                    var pencil = Descendants(removableCard).OfType<Button>().Single(item => Equals(item.Style, window.FindResource("RenamePencil")));
                    hoverPoint = CursorAt(window.PreviewContent, 10, 475);
                    await Idle(window);
                    var restingCardBounds = Bounds(removableCard, window.PreviewContent);
                    var removeBounds = Bounds(remove, window.PreviewContent);
                    if (remove.Opacity != 0 || remove.IsHitTestVisible || pencil.Opacity != 0)
                        throw new InvalidOperationException("Channel header actions must be invisible at rest.");
                    hoverPoint = CursorAt(remove, remove.ActualWidth / 2, remove.ActualHeight / 2);
                    await Task.Delay(160);
                    await Idle(window);
                    if (!remove.IsMouseOver || remove.Opacity != 1 || !remove.IsHitTestVisible || pencil.Opacity < .99 ||
                        Bounds(removableCard, window.PreviewContent) != restingCardBounds || Bounds(remove, window.PreviewContent) != removeBounds)
                        throw new InvalidOperationException("Channel header hover did not reveal both actions without moving the card.");
                    WriteMetrics(location, "Remove and rename are hidden at rest. The card and remove button keep identical bounds on hover.");
                    break;
                }
                case "daw-loopback-menu":
                    window.QaEnableDaw();
                    await Idle(window);
                    var loopback = DawLoopbackPicker(window);
                    loopback.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, loopback));
                    overlay = loopback.ContextMenu is { IsOpen: true } loopMenu &&
                        loopMenu.Items.OfType<MenuItem>().Count(item => item.IsChecked) == 1 ? loopMenu :
                        throw new InvalidOperationException("The DAW loopback menu did not show the active tap.");
                    break;
                case "menu-toggle":
                    window.QaEnableDaw();
                    await Idle(window);
                    await VerifyMenuToggles(window, point => hoverPoint = point);
                    WriteMetrics(location, "Pointer open, re-click, reopen, switch, outside click, and Escape passed.");
                    break;
                case "loopback-alias":
                    window.QaEnableDaw();
                    await window.QaRenameEndpoint(EndpointKey.Bus(3), language == "ko" ? "DAW 마이크" : "DAW Mic");
                    window.SelectHardwareTab(HardwareTab.HardwareLoopback);
                    break;
                case "maximized-io":
                    window.QaEnableDaw();
                    window.WindowState = WindowState.Maximized;
                    await Idle(window);
                    CaptureMaximizedIo(window, location, width, height);
                    return;
                case "mix":
                    window.QaEnableDaw();
                    window.QaMixStrips(armed: true);
                    break;
                case "popovers":
                    window.QaEnableDaw();
                    window.QaAnalogIo(armed: true);
                    var (input, pan) = window.QaPopovers();
                    var phantomBadge = Descendants(window.PreviewContent).OfType<Button>()
                        .Single(button => AutomationProperties.GetName(button) == L10n.Format("InputBadgeName", "48V"));
                    phantomBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, phantomBadge));
                    pan.IsOpen = true;
                    await Idle(window);
                    Save(window.PreviewContent, (FrameworkElement)input.Child, scene, location, (FrameworkElement)pan.Child);
                    return;
                case "app-menu":
                case "settings-menu":
                    var topbarButton = scene == "settings-menu" ? window.QaSettingsButton : window.QaModeButton;
                    topbarButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, topbarButton));
                    overlay = topbarButton.ContextMenu is { IsOpen: true } appMenu ? appMenu :
                        throw new InvalidOperationException("The topbar menu did not open.");
                    if (!window.QaHasWordmark || window.Icon is null || topbarButton.Focusable || topbarButton.IsKeyboardFocused ||
                        topbarButton.FocusVisualStyle is not null)
                        throw new InvalidOperationException("The topbar branding or button focus state is incorrect.");
                    break;
                case "bus-menu":
                    overlay = window.QaBusMenu() is { IsOpen: true } busMenu ? busMenu :
                        throw new InvalidOperationException("The bus context menu did not open.");
                    break;
                case "contextmenu":
                    window.QaAddChannelButton(1).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, window.QaAddChannelButton(1)));
                    overlay = window.QaAddChannelButton(1).ContextMenu is { IsOpen: true } menu ? menu :
                        throw new InvalidOperationException("The Add Channel context menu did not open.");
                    break;
                case "route-tooltip":
                case "caption-tooltip":
                    FrameworkElement target = window.QaCaption;
                    if (scene == "route-tooltip")
                    {
                        window.QaEnableDaw();
                        await Idle(window);
                        target = Descendants(window.PreviewContent).OfType<Grid>().First(route =>
                            route.ToolTip is ToolTip { Content: string details } && details.Contains("Loopback 1+2") &&
                            details.Contains("Mix A (0 dB)"));
                    }
                    var tip = (ToolTip)target.ToolTip;
                    ToolTipService.SetInitialShowDelay(target, 0);
                    ToolTipService.SetShowDuration(target, 10000);
                    hoverPoint = CursorAt(target, target.ActualWidth / 2, target.ActualHeight / 2);
                    for (int i = 0; i < 12 && !tip.IsOpen; i++) await Task.Delay(100);
                    if (!target.IsMouseOver || !tip.IsOpen || !Equals(tip.Background, window.FindResource("PopupTone")))
                        throw new InvalidOperationException($"The {scene} did not open with the dark style on hover.");
                    overlay = tip;
                    break;
                case "combobox":
                    window.QaHardwareOutputs();
                    await Idle(window);
                    var picker = window.QaOutputPicker;
                    picker.Focus();
                    picker.IsDropDownOpen = true;
                    await Idle(window);
                    overlay = (picker.Template.FindName("PART_Popup", picker) as Popup)?.Child as FrameworkElement ??
                        throw new InvalidOperationException("The Output 1+2 combo popup did not open.");
                    break;
                case "daw":
                    window.QaEnableDaw();
                    break;
                case "routing-map":
                case "routing-map-bottom":
                    window.QaEnableDaw();
                    overlay = window.QaRoutingMap();
                    if (scene == "routing-map-bottom")
                    {
                        await Idle(window);
                        var mapList = Descendants(overlay).OfType<ScrollViewer>().First();
                        mapList.ScrollToBottom();
                        await Idle(window);
                        if (mapList.ScrollableHeight <= 0 || Math.Abs(mapList.VerticalOffset - mapList.ScrollableHeight) > .5)
                            throw new InvalidOperationException("The routing map did not reach the last row.");
                    }
                    break;
                case "phantom":
                    CaptureConfirmation(window, location, scene,
                        () => DarkWindow.ConfirmPhantom(window, L10n.Format("ConfirmPhantomOn", "Analog IN 1")));
                    return;
                case "preset-confirm":
                    CaptureConfirmation(window, location, scene, () => DarkWindow.ConfirmPresetNames(window, PortablePreset.KeysFor(pairs).Count));
                    return;
                case "preset-import":
                case "preset-export":
                    var preset = PresetFilePicker.Create(window, scene == "preset-export", Directory.GetCurrentDirectory(), out _);
                    preset.Show();
                    overlay = preset;
                    break;
                case "bus-menu-button":
                    window.QaEnableDaw();
                    await Idle(window);
                    var options = window.QaBusMenuButton;
                    var buttonOrigin = options.TranslatePoint(new Point(), window.PreviewContent);
                    var area = new Int32Rect((int)Math.Round(buttonOrigin.X) - 324, (int)Math.Round(buttonOrigin.Y) - 6, 360, 36);
                    if (options.IsMouseOver)
                    {
                        var away = window.PreviewContent.PointToScreen(new Point(800, 360));
                        if (!SetCursorPos((int)away.X, (int)away.Y)) throw new InvalidOperationException("Could not clear the bus-button hover.");
                        await Idle(window);
                    }
                    var resting = Crop(window.PreviewContent, area);
                    var buttonCenter = options.PointToScreen(new Point(options.ActualWidth / 2, options.ActualHeight / 2));
                    var hover = new NativePoint { X = (int)Math.Round(buttonCenter.X), Y = (int)Math.Round(buttonCenter.Y) };
                    hoverPoint = hover;
                    if (!SetCursorPos(hover.X, hover.Y)) throw new InvalidOperationException("Could not hover over the bus button.");
                    await Idle(window);
                    if (!options.IsMouseOver || options.Focusable || options.IsKeyboardFocused || options.FocusVisualStyle is not null ||
                        options.ActualWidth != 26 || options.ActualHeight != 26 ||
                        options.Template.FindName("Surface", options) is not Border surface || surface.CornerRadius != new CornerRadius(6) ||
                        surface.BorderThickness != new Thickness(0) ||
                        !Equals(surface.Background, MixerUi.Tone("ControlHoverTone")))
                        throw new InvalidOperationException("The bus button does not show the expected geometry and hover/focus state.");
                    SaveComparison(location, resting, "Resting", Crop(window.PreviewContent, area), "Hovered", horizontal: true);
                    return;
                case "mixad-strips":
                    var strips = new Int32Rect(656, 687, 674, 204);
                    window.QaMixStrips(armed: true);
                    await Idle(window);
                    var armed = Crop(window.PreviewContent, strips);
                    window.QaMixStrips(armed: false);
                    await Idle(window);
                    SaveComparison(location, armed, "Armed preview", Crop(window.PreviewContent, strips), "Read-only preview", horizontal: false);
                    return;
                case "maximized-chrome":
                    await CaptureMaximizedChrome(window, location, point => hoverPoint = point);
                    return;
                case "caption-leave":
                    var maximize = window.QaCaption;
                    var over = CursorAt(maximize, maximize.ActualWidth / 2, maximize.ActualHeight / 2);
                    hoverPoint = over;
                    await Idle(window);
                    if (!maximize.IsMouseOver || maximize.Focusable) throw new InvalidOperationException("Caption hover did not activate.");
                    maximize.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, maximize));
                    await Idle(window);
                    hoverPoint = CursorAt(window.PreviewContent, 480, 300);
                    await Idle(window);
                    if (window.WindowState != WindowState.Maximized || maximize.IsMouseOver || maximize.IsKeyboardFocused ||
                        maximize.Template.FindName("Surface", maximize) is not Border captionSurface ||
                        (captionSurface.Background as SolidColorBrush)?.Color.A != 0)
                        throw new InvalidOperationException("Maximize retained hover or focus after the pointer left.");
                    var captionOrigin = maximize.TranslatePoint(new Point(), window.PreviewContent);
                    int fullWidth = (int)Math.Round(window.PreviewContent.ActualWidth);
                    int fullHeight = (int)Math.Round(window.PreviewContent.ActualHeight);
                    var captionCrop = new Int32Rect((int)captionOrigin.X - 175, 0, fullWidth - ((int)captionOrigin.X - 175), 44);
                    SavePng(new CroppedBitmap(Rasterize(window.PreviewContent, fullWidth, fullHeight), captionCrop), location);
                    return;
                case "unity-zero":
                    foreach (var tab in Enum.GetValues<HardwareTab>())
                    {
                        window.SelectHardwareTab(tab);
                        VerifyUnity(window);
                    }
                    window.QaEnableDaw();
                    VerifyUnity(window);
                    window.SelectHardwareTab(HardwareTab.Inputs);
                    window.QaFirstPlaybackSlider.Value = window.QaFirstPlaybackSlider.Unity!.Value;
                    window.QaFirstPlaybackSlider.Focus();
                    await Idle(window);
                    var card = window.QaFirstPlaybackCard;
                    var cardOrigin = card.TranslatePoint(new Point(), window.PreviewContent);
                    var cardBounds = new Int32Rect((int)cardOrigin.X, (int)cardOrigin.Y, (int)card.ActualWidth, (int)card.ActualHeight);
                    var zoomed = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(zoomed, BitmapScalingMode.NearestNeighbor);
                    using (var dc = zoomed.RenderOpen())
                        dc.DrawImage(Crop(window.PreviewContent, cardBounds), new Rect(0, 0, cardBounds.Width * 2, cardBounds.Height * 2));
                    SavePng(Rasterize(zoomed, cardBounds.Width * 2, cardBounds.Height * 2), location);
                    return;
                case "pencil-hug":
                    await CapturePencils(window, location, point => hoverPoint = point);
                    return;
                case "pencil-hover":
                    await CapturePencilHover(window, location, point => hoverPoint = point);
                    return;
                case "rename-io":
                case "rename-loopback":
                case "rename-virtual":
                    window.QaEndpointNames();
                    window.SelectHardwareTab(scene switch
                    {
                        "rename-io" => HardwareTab.Inputs,
                        "rename-loopback" => HardwareTab.HardwareLoopback,
                        _ => HardwareTab.VirtualLoopback
                    });
                    if (scene == "rename-io") window.QaBeginBusRename();
                    break;
                default:
                    throw new ArgumentException("Unknown interactive preview.", nameof(scene));
            }
            await Idle(window);
            Save(window.PreviewContent, overlay, scene, location);
        }
        finally
        {
            window.Close();
            if (foreground != 0) SetForegroundWindow(foreground);
            if (hoverPoint is { } hover && GetCursorPos(out var current) && current.X == hover.X && current.Y == hover.Y)
                SetCursorPos(cursor.X, cursor.Y);
        }
    }

    private static void CaptureDropAlignment(MainWindow window, string location)
    {
        var root = window.PreviewContent;
        var resting = window.QaAddChannelButton(1);
        var hovered = window.QaAddChannelButton(2);
        var daw = window.QaDawCard(3);
        var a = Bounds(resting, root);
        var b = Bounds(hovered, root);
        var c = Bounds(daw, root);
        _ = MeasureLaneAlignment(window);
        if (resting.IsMouseOver || !hovered.IsMouseOver || resting.Focusable || hovered.Focusable ||
            resting.Template.FindName("Surface", resting) is not System.Windows.Shapes.Rectangle restFace ||
            hovered.Template.FindName("Surface", hovered) is not System.Windows.Shapes.Rectangle hoverFace ||
            !Equals(restFace.Fill, Brushes.Transparent) || !Equals(restFace.Stroke, MixerUi.Tone("DropBorderTone")) ||
            !Equals(hoverFace.Fill, MixerUi.Tone("CardTone")) || !Equals(hoverFace.Stroke, MixerUi.Tone("DimTone")) ||
            !Equals(hovered.Foreground, MixerUi.Tone("TextTone")))
            throw new InvalidOperationException("The empty-lane resting and hover styles did not render as expected.");
        SaveZoomed(root, new Rect(a.Left - 8, a.Top - 144, c.Right - a.Left + 16, c.Bottom - a.Top + 152), location);
        WriteMetrics(location, $"Empty lane resting Y {a.Top:F1} DIP, hovered Y {b.Top:F1} DIP, DAW card Y {c.Top:F1} DIP. Hover fill {hoverFace.Fill}.");
    }

    private static void CaptureScrollSpacing(MainWindow window, string location)
    {
        var root = window.PreviewContent;
        var viewer = window.QaChannelList(0);
        var flow = (Panel)viewer.Content;
        if (viewer.VerticalOffset <= 0 || viewer.ComputedVerticalScrollBarVisibility != Visibility.Visible ||
            viewer.Template.FindName("PART_VerticalScrollBar", viewer) is not ScrollBar bar ||
            bar.Template.FindName("PART_Track", bar) is not Track track ||
            VisualTreeHelper.GetChild(track.Thumb, 0) is not Border thumb)
            throw new InvalidOperationException("The populated lane did not scroll or display its styled vertical thumb.");
        var last = Bounds((FrameworkElement)flow.Children[^1], root);
        var thumbBounds = Bounds(thumb, root);
        var slot = Bounds(window.QaAddChannelButton(0), root);
        double gap = thumbBounds.Left - last.Right;
        double footerGap = slot.Top - last.Bottom;
        if (gap is < 8 or > 10 || footerGap is < 8 or > 10 || Math.Abs(thumbBounds.Width - 6) > .5)
            throw new InvalidOperationException($"Unexpected scrolled lane spacing: thumb {gap:F1}, footer {footerGap:F1}, width {thumbBounds.Width:F1}.");
        var viewport = Bounds(viewer, root);
        SaveZoomed(root, new Rect(slot.Left - 8, viewport.Top - 144, slot.Width + 16, slot.Bottom - viewport.Top + 152), location);
        WriteMetrics(location, $"{flow.Children.Count} cards. Vertical offset {viewer.VerticalOffset:F1} DIP. Thumb width {thumbBounds.Width:F1} DIP. Card-to-thumb gap {gap:F1} DIP. Last card-to-button gap {footerGap:F1} DIP.");
    }

    internal static string MeasureLaneAlignment(MainWindow window)
    {
        var root = window.PreviewContent;
        var measured = new[] { Bounds(window.QaFirstPlaybackCard, root).Top, Bounds(window.QaAddChannelButton(1), root).Top,
            Bounds(window.QaAddChannelButton(2), root).Top, Bounds(window.QaDawCard(3), root).Top };
        return EqualBaseline("Lane top Y", ["Virt Out 1/2", "empty Playback 3/4", "empty Playback 5/6", "DAW / ASIO"], measured);
    }

    internal static string MeasureInputAlignment(MainWindow window)
    {
        var root = window.PreviewContent;
        var hardware = (FrameworkElement)window.FindName("HardwareHost");
        var tray = (Grid)((ContentControl)hardware).Content;
        var body = tray.Children.OfType<Border>().Single(border => border.Child is ContentControl);
        var frame = Descendants(body).OfType<Border>().Single(border =>
            border.Padding == new Thickness(24, 0, 24, 0) && border.Child is Grid grid && grid.ColumnDefinitions.Count == 3);
        var columns = (Grid)frame.Child;
        var strips = columns.Children.OfType<Border>().Where(border => border.Child is Grid).OrderBy(Grid.GetColumn).ToArray();
        var dividers = columns.Children.OfType<Border>().Where(border => border.Child is null).OrderBy(Grid.GetColumn).ToArray();
        if (strips.Length != 2 || dividers.Length != 1) throw new InvalidOperationException("The input column geometry is incomplete.");
        var measurements = new List<string>();
        string[] titles = ["Analog IN 1/2", "Mobile IN"];
        var titleY = strips.Select((strip, i) =>
        {
            var title = Descendants(strip).OfType<TextBlock>().Single(label => label.Text == titles[i]);
            var text = new FormattedText(title.Text, CultureInfo.InvariantCulture, title.FlowDirection,
                new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch), title.FontSize,
                title.Foreground, VisualTreeHelper.GetDpi(title).PixelsPerDip);
            if (title.ActualWidth + .5 < text.WidthIncludingTrailingWhitespace)
                throw new InvalidOperationException($"Input title {title.Text} is clipped.");
            return Bounds(title, root).Top;
        }).ToArray();
        measurements.Add(EqualBaseline("Input title Y", titles, titleY, tolerance: .5));
        var headerMutes = strips.Select(strip =>
            Descendants(strip).OfType<ToggleButton>().Single(button => Equals(button.Content, "M"))).ToArray();
        measurements.Add(EqualBaseline("Input mute Y", titles, headerMutes.Select(mute => Bounds(mute, root).Top).ToArray(), tolerance: .5));
        var frameBounds = Bounds(frame, root);
        var content = strips.Select(strip => Bounds((FrameworkElement)strip.Child, root)).ToArray();
        measurements.Add("I/O content widths: " + string.Join(", ", content.Select(bounds => bounds.Width.ToString("F1"))) + " DIP.");
        double leftEdge = content[0].Left - frameBounds.Left;
        double rightEdge = frameBounds.Right - content[^1].Right;
        if (Math.Abs(leftEdge - 24) > .5 || Math.Abs(rightEdge - 24) > .5)
            throw new InvalidOperationException($"The I/O outside edges are {leftEdge:F1} / {rightEdge:F1} DIP.");
        measurements.Add($"Outside edges: left {leftEdge:F1}, right {rightEdge:F1} DIP.");
        for (int i = 0; i < dividers.Length; i++)
        {
            var line = Bounds(dividers[i], root);
            double left = line.Left - content[i].Right;
            double right = content[i + 1].Left - line.Right;
            if (Math.Abs(left - 18) > 1 || Math.Abs(right - 18) > 1 || Math.Abs(left - right) > .5)
                throw new InvalidOperationException($"Divider {i + 1}: left {left:F1}, right {right:F1} DIP.");
            measurements.Add($"Divider {i + 1}: left {left:F1}, right {right:F1} DIP.");
        }
        var controls = strips.Select(strip => Descendants(strip).OfType<ToggleButton>().Single(button => Equals(button.Content, "MON")));
        measurements.Add(EqualBaseline("Input control Y", ["Analog MON", "Mobile MON"],
            controls.Select(control => Bounds(control, root).Top).ToArray(), tolerance: .5));
        return string.Join(Environment.NewLine, measurements);
    }

    private static void RecordMixerAlignment(MainWindow window, string location) =>
        WriteMetrics(location, MeasureInputAlignment(window) + Environment.NewLine + MeasureLaneAlignment(window));

    private static Button DawLoopbackPicker(MainWindow window) =>
        Descendants(window.QaDawCard(3)).OfType<Button>().Single(button => Equals(button.Style, window.FindResource("LoopbackPickerButton")));

    private static async Task VerifyMenuToggles(MainWindow window, Action<NativePoint> trackCursor)
    {
        async Task Click(FrameworkElement target, double? x = null, double? y = null)
        {
            trackCursor(CursorAt(target, x ?? target.ActualWidth / 2, y ?? target.ActualHeight / 2));
            await Idle(window);
            mouse_event(0x0002, 0, 0, 0, 0);
            mouse_event(0x0004, 0, 0, 0, 0);
            await Idle(window);
        }
        async Task Escape()
        {
            keybd_event(0x1b, 0, 0, 0);
            keybd_event(0x1b, 0, 2, 0);
            await Idle(window);
        }
        async Task Check(Button button, Func<bool> open)
        {
            for (int press = 0; press < 3; press++)
            {
                await Click(button);
                if (open() != (press % 2 == 0))
                    throw new InvalidOperationException($"{AutomationProperties.GetName(button)} failed on pointer press {press + 1}.");
            }
            await Escape();
            if (open()) throw new InvalidOperationException($"{AutomationProperties.GetName(button)} stayed open on Escape.");
        }
        bool MenuOpen(Button button) => button.ContextMenu?.IsOpen == true;
        var mode = window.QaModeButton;
        var settings = window.QaSettingsButton;
        await Check(mode, () => MenuOpen(mode));
        await Check(settings, () => MenuOpen(settings));
        for (int bus = 0; bus < 4; bus++)
        {
            var button = window.QaBusMenuButtonAt(bus);
            await Check(button, () => MenuOpen(button));
        }
        var daw = DawLoopbackPicker(window);
        await Check(daw, () => MenuOpen(daw));
        await Click(mode);
        await Click(settings);
        if (MenuOpen(mode) || !MenuOpen(settings)) throw new InvalidOperationException("Clicking Settings did not switch menus.");
        await Click(window.PreviewContent, 8, 44);
        if (MenuOpen(settings)) throw new InvalidOperationException("A background click did not close Settings.");

        var hardware = (FrameworkElement)window.FindName("HardwareHost");
        var ioButtons = Descendants(hardware).OfType<Button>().Where(button =>
            Equals(button.Content, L10n.Text("InputSetup")) || Equals(button.Content, L10n.Text("PanCenter"))).ToArray();
        var (input, pan) = window.QaPopovers();
        await Check((Button)input.PlacementTarget, () => input.IsOpen);
        await Check((Button)pan.PlacementTarget, () => pan.IsOpen);
        foreach (var button in ioButtons.Except(new[] { (Button)input.PlacementTarget, (Button)pan.PlacementTarget }))
            await Check(button, () => window.QaIsPopoverOpen(button));

        await Click((Button)input.PlacementTarget);
        await Click((Button)pan.PlacementTarget);
        if (input.IsOpen || !pan.IsOpen) throw new InvalidOperationException("Clicking Pan did not switch popovers.");
        await Click(window.PreviewContent, 8, 44);
        if (pan.IsOpen) throw new InvalidOperationException("A background click did not close Pan.");
        window.SelectHardwareTab(HardwareTab.Mixer);
        await Idle(window);
        for (int source = 0; source < 6; source++)
        {
            var popup = window.QaMixPan(source);
            await Check((Button)popup.PlacementTarget, () => popup.IsOpen);
        }
        window.SelectHardwareTab(HardwareTab.Inputs);
    }

    internal static ScrollViewer VirtualLoopbackViewer(MainWindow window)
    {
        var deck = (FrameworkElement)window.FindName("HardwareHost");
        return Descendants(deck).OfType<ScrollViewer>().Single(viewer => viewer.Content is Border frame &&
            Equals(frame.Style, window.FindResource("VirtualLoopbackFrame")));
    }

    internal static string MeasureVirtualLoopbacks(MainWindow window, int pairs = 6)
    {
        var viewer = VirtualLoopbackViewer(window);
        var frame = (Border)viewer.Content;
        var grid = (Grid)frame.Child;
        int rows = (pairs + 2) / 3;
        var cells = grid.Children.OfType<Border>().Where(cell => cell.Child is StackPanel).ToArray();
        var dividers = grid.Children.OfType<Border>().Where(divider => divider.Child is null).ToArray();
        if (cells.Length != pairs || dividers.Length != rows + 1 || grid.ColumnDefinitions.Count != 5 ||
            grid.RowDefinitions.Count != rows * 2 - 1 || grid.RowDefinitions.Where((_, i) => i % 2 == 1).Any(row => row.ActualHeight != 12))
            throw new InvalidOperationException("Virtual Loopback rows or dividers do not match the active pair count.");
        if ((viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible) != (rows > 2))
            throw new InvalidOperationException($"Unexpected scrollbar for {pairs} virtual pairs.");
        var deck = (FrameworkElement)window.FindName("HardwareHost");
        double inset = (deck.ActualWidth - Math.Min(deck.ActualWidth, 1680)) / 2 + 24;
        var viewerBounds = Bounds(viewer, deck);
        if (Math.Abs(viewerBounds.Left - inset) > .5 || Math.Abs(deck.ActualWidth - viewerBounds.Right - inset) > .5)
            throw new InvalidOperationException("The Virtual Loopback viewer does not align with the hardware tray.");
        if (rows > 2)
        {
            var rail = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
            if (Bounds(rail, deck).Right > deck.ActualWidth - inset + .5)
                throw new InvalidOperationException("The Virtual Loopback scrollbar extends past the tray inset.");
            var track = (Track)rail.Template.FindName("PART_Track", rail);
            var thumb = (FrameworkElement)VisualTreeHelper.GetChild(track.Thumb, 0);
            var bounds = Bounds(thumb, viewer);
            var lastColumn = cells.First(cell => Grid.GetColumn(cell) == 4);
            double gap = bounds.Left - Bounds(lastColumn, viewer).Right;
            if (Math.Abs(gap - 10) > .5 || Math.Abs(bounds.Width - 6) > .5)
                throw new InvalidOperationException($"Virtual Loopback thumb width {bounds.Width:F1} DIP, gap {gap:F1} DIP.");
        }
        for (int index = 0; index < cells.Length; index++)
        {
            var cell = cells[index];
            var strip = (StackPanel)cell.Child;
            var header = (Grid)strip.Children[0];
            var fader = (Grid)strip.Children[1];
            var meter = (LedMeter)strip.Children[2];
            Rect headerBounds = Bounds(header, strip), faderBounds = Bounds(fader, strip), meterBounds = Bounds(meter, strip);
            if (Grid.GetColumn(cell) != index % 3 * 2 || Grid.GetRow(cell) != index / 3 * 2 ||
                headerBounds.Height != 22 || faderBounds.Height != 28 || meterBounds.Height != 6 ||
                Math.Abs(faderBounds.Top - headerBounds.Bottom - 10) > .5 ||
                Math.Abs(meterBounds.Top - faderBounds.Bottom - 10) > .5 ||
                Math.Abs(faderBounds.Width - meterBounds.Width) > .5)
                throw new InvalidOperationException($"Virtual Loopback strip {index + 1} does not match the layout.");
        }
        return $"Virtual Loopback 3×{rows}, {pairs} pairs, {viewer.ComputedVerticalScrollBarVisibility} scrollbar at {viewer.VerticalOffset:F1}/{viewer.ScrollableHeight:F1} DIP. " +
            "Vertical gap 12 DIP. Each cell uses a 22 DIP header, 28 DIP fader, and 6 DIP meter with 10 DIP gaps.";
    }

    internal static string MeasureMonitorLayout(MainWindow window)
    {
        var deck = (FrameworkElement)window.FindName("HardwareHost");
        var dial = Descendants(deck).OfType<MonitorDial>().Single();
        var monitor = (Grid)dial.Parent;
        var header = (FrameworkElement)monitor.Children[0];
        var phoneGain = (FrameworkElement)monitor.Children[2];
        var dialBounds = Bounds(dial, monitor);
        double above = dialBounds.Top - Bounds(header, monitor).Bottom;
        double below = Bounds(phoneGain, monitor).Top - dialBounds.Bottom;
        if (Math.Min(above, below) < 13.99)
            throw new InvalidOperationException("The Monitor Mix dial needs at least 14 DIP of space on each side.");
        return $"Monitor Mix dial clearance: {above:F1} DIP above, {below:F1} DIP below.";
    }

    internal static string MeasureInputGainLayout(MainWindow window)
    {
        var deck = (FrameworkElement)window.FindName("HardwareHost");
        var metrics = new List<string>();
        foreach (var meter in Descendants(deck).OfType<LedMeter>())
        {
            var strip = (Grid)((Grid)meter.Parent).Parent;
            var slider = Descendants(strip).OfType<GainSlider>().Single(slider => slider.Unity.HasValue);
            var railBounds = Bounds(slider, strip);
            var meterBounds = Bounds(meter, strip);
            if (Math.Abs(railBounds.Left - meterBounds.Left) > .5 || Math.Abs(railBounds.Right - meterBounds.Right) > .5)
                throw new InvalidOperationException("The input fader and meter edges do not align.");
            metrics.Add($"{AutomationProperties.GetName(slider)}: matching fader and meter width {railBounds.Width:F1} DIP.");
        }

        metrics.Add(MeasureActionRows(deck, "MON", 4));
        return string.Join(Environment.NewLine, metrics);
    }

    internal static string MeasureActionRows(FrameworkElement deck, string firstLabel, int count)
    {
        var metrics = new List<string>();
        foreach (var first in Descendants(deck).OfType<ToggleButton>().Where(button => Equals(button.Content, firstLabel)))
        {
            var row = (StackPanel)first.Parent;
            var strip = (FrameworkElement)row.Parent;
            var buttons = row.Children.OfType<ButtonBase>().ToArray();
            var edges = buttons.Select(button => Bounds(button, strip)).ToArray();
            if (buttons.Length != count || Math.Abs(edges[0].Left) > .5 || edges[^1].Right > strip.ActualWidth + .5 ||
                edges.Zip(edges.Skip(1), (left, right) => right.Left - left.Right).Any(gap => Math.Abs(gap - 8) > .5))
                throw new InvalidOperationException($"The {firstLabel} row does not fit its {strip.ActualWidth:F1} DIP strip with 8 DIP gaps (needs {edges[^1].Right:F1} DIP).");
            foreach (var button in buttons)
            {
                var label = (string)button.Content;
                var text = new FormattedText(label, CultureInfo.InvariantCulture, button.FlowDirection,
                    new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch), button.FontSize,
                    button.Foreground, VisualTreeHelper.GetDpi(button).PixelsPerDip);
                if (button.Height != 32 || button.Padding != new Thickness(14, 0, 14, 0) ||
                    button.Template.FindName("Face", button) is not Border { CornerRadius: { TopLeft: 7 } } ||
                    Math.Abs(text.WidthIncludingTrailingWhitespace + 28 + button.BorderThickness.Left + button.BorderThickness.Right -
                        button.ActualWidth) > 1)
                    throw new InvalidOperationException(
                        $"The input control {label} has {button.ActualWidth:F1} DIP for {text.WidthIncludingTrailingWhitespace:F1} DIP of text and {button.Padding} padding.");
            }
            metrics.Add($"Action row: {row.ActualWidth:F1} of {strip.ActualWidth:F1} DIP, {count} auto-width buttons with 8 DIP gaps and 14 DIP text padding.");
        }
        return string.Join(Environment.NewLine, metrics);
    }

    internal static string MeasureCardMeterClearance(MainWindow window)
    {
        var root = (Grid)window.FindName("BusGrid");
        var metrics = new List<string>();
        foreach (var meter in Descendants(root).OfType<LedMeter>())
        {
            var group = (StackPanel)meter.Parent;
            if (group.Children[group.Children.IndexOf(meter) - 1] is not Grid fader) continue;
            var mute = fader.Children.OfType<ToggleButton>().Single();
            var face = (Border)mute.Template.FindName("Face", mute);
            double gap = Bounds(meter, group).Top - Bounds(face, group).Bottom;
            if (gap is < 10 or > 12)
                throw new InvalidOperationException($"The mute-to-meter gap is {gap:F1} DIP.");
            metrics.Add($"{AutomationProperties.GetName(mute)} to meter: {gap:F1} DIP.");
        }
        return string.Join(Environment.NewLine, metrics);
    }

    private static string EqualBaseline(string label, string[] names, double[] values, double tolerance = 1)
    {
        string report = label + ": " + string.Join(", ", names.Zip(values, (name, y) => $"{name} {y:F1}")) + " DIP.";
        if (values.Max() - values.Min() > tolerance) throw new InvalidOperationException(report);
        return report;
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement root) =>
        new(element.TranslatePoint(new Point(), root), new Size(element.ActualWidth, element.ActualHeight));

    private static void WriteMetrics(string location, string report)
    {
        Console.WriteLine(report);
        File.WriteAllText(Path.ChangeExtension(location, ".txt"), report + Environment.NewLine);
    }

    private static void SaveZoomed(FrameworkElement root, Rect region, string location)
    {
        var bounds = new Int32Rect((int)Math.Floor(region.X), (int)Math.Floor(region.Y), (int)Math.Ceiling(region.Width), (int)Math.Ceiling(region.Height));
        var zoomed = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(zoomed, BitmapScalingMode.NearestNeighbor);
        using (var dc = zoomed.RenderOpen())
            dc.DrawImage(Crop(root, bounds), new Rect(0, 0, bounds.Width * 2, bounds.Height * 2));
        SavePng(Rasterize(zoomed, bounds.Width * 2, bounds.Height * 2), location);
    }

    private static void CaptureMaximizedIo(MainWindow window, string location, int width, int height)
    {
        var content = window.PreviewContent;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (window.WindowState != WindowState.Maximized || !MainWindowChrome.TryGetBounds(hwnd, out var client, out var work))
            throw new InvalidOperationException("The maximized client and work area bounds are unavailable.");
        var dpi = VisualTreeHelper.GetDpi(content);
        var start = content.PointToScreen(new Point());
        var end = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
        if (Math.Abs(start.X - work.X) > .51 || Math.Abs(start.Y - work.Y) > .51 ||
            Math.Abs(end.X - work.X - work.Width) > .51 || Math.Abs(end.Y - work.Y - work.Height) > .51 ||
            work.Width != width || work.Height != height)
            throw new InvalidOperationException("The maximized content differs from the requested monitor work area.");
        var pixels = new RenderTargetBitmap(client.Width, client.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        pixels.Render(window);
        var bitmap = new CroppedBitmap(pixels, new Int32Rect(work.X - client.X, work.Y - client.Y, work.Width, work.Height));
        byte[] corner = new byte[4];
        foreach (int x in new[] { 0, width - 1 })
        foreach (int y in new[] { 0, height - 1 })
        {
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), corner, 4, 0);
            if (corner[3] != 255) throw new InvalidOperationException("A work area corner is outside the painted window.");
        }
        SavePng(bitmap, location);
        File.WriteAllText(location + ".bounds.txt", $"Work area: {work}. Visible content: {start} to {end}. Client: {client}. Inset: {content.Margin}.");
    }

    private static async Task CaptureMaximizedChrome(MainWindow window, string location, Action<NativePoint> trackCursor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var caption = window.PreviewCaptionBar;
        var content = window.PreviewContent;
        var close = (Button)window.FindName("CloseCaption");
        var maximize = window.QaCaption;
        double captionX = caption.ActualWidth * .45;
        var original = new Size(content.ActualWidth, content.ActualHeight);

        string normalButtons = VerifyCaptionHitTests();
        await CaptureCorner("normal");
        await DoubleClickCaption(WindowState.Maximized);
        await DoubleClickCaption(WindowState.Normal);
        await DoubleClickCaption(WindowState.Maximized);

        string maximizedButtons = VerifyCaptionHitTests();
        await CaptureCorner("maximized");
        if (!MainWindowChrome.TryGetBounds(hwnd, out var client, out var work))
            throw new InvalidOperationException("The maximized client and monitor work area could not be read.");
        var topLeft = content.PointToScreen(new Point());
        var bottomRight = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
        var inner = new Int32Rect((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y),
            (int)Math.Round(bottomRight.X) - (int)Math.Round(topLeft.X), (int)Math.Round(bottomRight.Y) - (int)Math.Round(topLeft.Y));
        if (inner != work)
            throw new InvalidOperationException($"The maximized content {inner} does not match the monitor work area {work}.");

        var dpi = VisualTreeHelper.GetDpi(content);
        var expectedMargin = MainWindowChrome.ContentMargin(WindowState.Maximized, client, work, dpi);
        if (content.Margin != expectedMargin)
            throw new InvalidOperationException($"The maximized inset was {content.Margin}, expected {expectedMargin}.");
        var pixels = new RenderTargetBitmap(client.Width, client.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        pixels.Render(window);
        var visible = new CroppedBitmap(pixels, new Int32Rect(work.X - client.X, work.Y - client.Y, work.Width, work.Height));
        byte[] pixel = new byte[4];
        foreach (var x in new[] { 0, visible.PixelWidth - 1 })
        foreach (var y in new[] { 0, visible.PixelHeight - 1 })
        {
            visible.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            if (pixel[3] != 255) throw new InvalidOperationException($"The visible work area corner ({x}, {y}) is not painted.");
        }
        SavePng(visible, location);

        window.Activate();
        await Idle(window);
        var start = CursorAt(caption, caption.ActualWidth * .45, 25);
        trackCursor(start);
        if (WindowFromPoint(start) == hwnd && GetForegroundWindow() != hwnd)
        {
            // Windows can decline programmatic foreground activation for a
            // background-launched QA window. Click its verified caption first.
            mouse_event(0x0002, 0, 0, 0, 0);
            mouse_event(0x0004, 0, 0, 0, 0);
            await Task.Delay((int)GetDoubleClickTime() + 50);
            await Idle(window);
        }
        if (GetForegroundWindow() != hwnd || WindowFromPoint(start) != hwnd)
            throw new InvalidOperationException($"The preview does not own native caption drag input (foreground: {GetForegroundWindow() == hwnd}, pointer target: {WindowFromPoint(start) == hwnd}).");
        if (window.WindowState != WindowState.Maximized)
            throw new InvalidOperationException("The preview left maximized state before the caption drag.");
        var end = new NativePoint { X = start.X, Y = Math.Min(start.Y + 240, work.Y + work.Height - 30) };
        await Task.Run(async () =>
        {
            mouse_event(0x0002, 0, 0, 0, 0); // MOUSEEVENTF_LEFTDOWN
            try
            {
                await Task.Delay(180);
                for (int step = 1; step <= 4; step++)
                {
                    if (!SetCursorPos(end.X, start.Y + (end.Y - start.Y) * step / 4))
                        throw new InvalidOperationException("The native caption drag could not move the pointer.");
                    await Task.Delay(65);
                }
            }
            finally { mouse_event(0x0004, 0, 0, 0, 0); } // MOUSEEVENTF_LEFTUP
        });
        trackCursor(end);
        await Idle(window);
        if (window.WindowState != WindowState.Normal || content.Margin != default ||
            Math.Abs(content.ActualWidth - original.Width) > 1 || Math.Abs(content.ActualHeight - original.Height) > 1)
            throw new InvalidOperationException($"Native drag-down did not restore the original window size ({window.WindowState}, {content.Margin}).");
        VerifyCaptionHitTests();
        File.WriteAllText(location + ".bounds.txt",
            $"Work area: {work}. Visible content: {inner}. DPI: {dpi.PixelsPerInchX}×{dpi.PixelsPerInchY}. " +
            $"Native client: {client}. Compensating inset (DIP): {expectedMargin}. " +
            $"Normal: {original.Width}×{original.Height}, zero inset. All four work-area corners painted. " +
            $"Per-Monitor V2: {AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(hwnd), -4)}. " +
            "Native double-click maximize/restore and drag-down restore passed. " +
            "All five buttons and the outer caption-button edges returned HTCLIENT, blank caption returned HTCAPTION, and the first row below the caption returned HTCLIENT." +
            Environment.NewLine + normalButtons + Environment.NewLine + maximizedButtons);

        async Task DoubleClickCaption(WindowState expected)
        {
            var point = caption.PointToScreen(new Point(captionX, 25));
            SendMessageW(hwnd, 0x00A3, MainWindowChrome.HtCaption, PackPoint(point)); // WM_NCLBUTTONDBLCLK
            await Idle(window);
            if (window.WindowState != expected)
                throw new InvalidOperationException($"A native caption double-click did not enter {expected}.");
        }

        async Task CaptureCorner(string state)
        {
            trackCursor(CursorAt(maximize, maximize.ActualWidth / 2, 1));
            await Idle(window);
            VerifyHover(maximize, "#FF26282D");
            trackCursor(CursorAt(close, close.ActualWidth - 1, 1));
            await Idle(window);
            VerifyHover(close, "#FFD13438");
            if (!MainWindowChrome.TryGetBounds(hwnd, out var nativeClient, out _))
                throw new InvalidOperationException("The native caption client bounds could not be read.");
            var dpi = VisualTreeHelper.GetDpi(content);
            var right = content.PointToScreen(new Point(content.ActualWidth, 0));
            int width = (int)Math.Round(380 * dpi.DpiScaleX);
            int height = (int)Math.Round(caption.ActualHeight * dpi.DpiScaleY);
            var bounds = new Int32Rect((int)Math.Round(right.X) - nativeClient.X - width,
                (int)Math.Round(right.Y) - nativeClient.Y, width, height);
            var raster = new RenderTargetBitmap(nativeClient.Width, nativeClient.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            raster.Render(window);
            var corner = new CroppedBitmap(raster, bounds);
            string directory = Path.GetDirectoryName(location) ?? "";
            SavePng(corner, Path.Combine(directory, Path.GetFileNameWithoutExtension(location) + $".{state}.png"));
            byte[] pixel = new byte[4];
            corner.CopyPixels(new Int32Rect(corner.PixelWidth - 1, 0, 1, 1), pixel, 4, 0);
            if (!pixel.SequenceEqual(new byte[] { 0x38, 0x34, 0xD1, 0xFF }))
                throw new InvalidOperationException($"The {state} Close hover did not paint the top-right pixel ({Convert.ToHexString(pixel)}).");
            trackCursor(CursorAt(caption, caption.ActualWidth * .4, 25));
            await Idle(window);
        }

        static void VerifyHover(Button button, string color)
        {
            if (!button.IsMouseOver || button.Template.FindName("Surface", button) is not Border surface ||
                surface.Background is not SolidColorBrush brush || brush.Color.ToString() != color)
                throw new InvalidOperationException($"The edge hover on {button.Name} did not show {color}.");
        }

        string VerifyCaptionHitTests()
        {
            double x = caption.ActualWidth * .45;
            ExpectHit(caption, x, 25, MainWindowChrome.HtCaption);
            ExpectHit(caption, x, caption.ActualHeight - 1, MainWindowChrome.HtCaption);
            ExpectHit(caption, x, caption.ActualHeight + 1, MainWindowChrome.HtClient);
            var buttons = Descendants(caption).OfType<ButtonBase>().ToArray();
            if (buttons.Length != 5) throw new InvalidOperationException($"The preview contains {buttons.Length} caption buttons.");
            foreach (var button in buttons)
            {
                if (!WindowChrome.GetIsHitTestVisibleInChrome(button))
                    throw new InvalidOperationException($"Caption control {button.Name} is missing its WindowChrome hit-test exemption.");
                ExpectHit(button, button.ActualWidth / 2, button.ActualHeight / 2, MainWindowChrome.HtClient);
            }
            var commands = buttons.Skip(2).ToArray();
            var positions = commands.Select(button => Bounds(button, content)).ToArray();
            for (int index = 0; index < commands.Length; index++)
            {
                var bounds = positions[index];
                double right = content.ActualWidth - 46 * (commands.Length - index - 1);
                if (bounds.Top != 0 || bounds.Right != right || bounds.Width != 46 || bounds.Height != 44)
                    throw new InvalidOperationException($"{commands[index].Name} bounds {bounds} do not meet the {content.ActualWidth}-DIP client edge.");
                ExpectHit(commands[index], 0, 0, MainWindowChrome.HtClient);
                ExpectHit(commands[index], 45, 0, MainWindowChrome.HtClient);
                ExpectHit(commands[index], 45, 43, MainWindowChrome.HtClient);
            }
            return $"{window.WindowState} {content.ActualWidth}×{content.ActualHeight}. " +
                string.Join("; ", commands.Zip(positions, (button, bounds) => $"{button.Name} {bounds}")) + ".";
        }

        void ExpectHit(FrameworkElement element, double x, double y, int expected)
        {
            Point screen = element.PointToScreen(new Point(x, y));
            nint result = SendMessageW(hwnd, 0x0084, 0, PackPoint(screen)); // WM_NCHITTEST
            if (result != expected)
                throw new InvalidOperationException($"Native hit test at {screen} returned {result}, expected {expected} ({window.WindowState}).");
        }

        static nint PackPoint(Point point) =>
            unchecked((int)((uint)(ushort)(int)Math.Round(point.X) | ((uint)(ushort)(int)Math.Round(point.Y) << 16)));
    }

    private static NativePoint CursorAt(FrameworkElement target, double x, double y)
    {
        Point destination = target.PointToScreen(new(x, y));
        var point = new NativePoint { X = (int)Math.Round(destination.X), Y = (int)Math.Round(destination.Y) };
        if (!SetCursorPos(point.X, point.Y)) throw new InvalidOperationException("Could not move the preview pointer.");
        return point;
    }

    private static async Task CapturePencils(MainWindow window, string location, Action<NativePoint> trackCursor)
    {
        var frames = new List<BitmapSource>();
        await Check("Virt Out 1/2", capture: true);
        await Check("Playback 1/2", capture: true);
        await Check("Analog IN 1/2", capture: true);
        await Check("Mobile IN");
        window.QaEnableDaw();
        await Check("DAW / ASIO");
        window.SelectHardwareTab(HardwareTab.HardwareLoopback);
        await Check("Loopback 1+2");
        window.SelectHardwareTab(HardwareTab.VirtualLoopback);
        await Check("Virt In 1/2");

        window.SelectHardwareTab(HardwareTab.Inputs);
        const string longName = "Stereo playback return for studio monitoring and desktop applications";
        await window.QaRenameEndpoint(EndpointKey.VirtualPlayback(0), longName);
        await Check(longName, capture: true, edit: true);

        const int zoom = 2, gap = 8;
        int width = frames.Max(frame => frame.PixelWidth) * zoom + gap * 2;
        int height = frames.Sum(frame => frame.PixelHeight * zoom + gap) + gap;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(MixerUi.Tone("CanvasTone"), null, new Rect(0, 0, width, height));
            int y = gap;
            foreach (var frame in frames)
            {
                draw.DrawImage(frame, new Rect(gap, y, frame.PixelWidth * zoom, frame.PixelHeight * zoom));
                y += frame.PixelHeight * zoom + gap;
            }
        }
        SavePng(Rasterize(visual, width, height), location);

        async Task Check(string name, bool capture = false, bool edit = false)
        {
            window.UpdateLayout();
            var control = Descendants(window.PreviewContent).OfType<InlineEndpointName>().Where(item => item.IsVisible)
                .First(item => ((Grid)item.Children[0]).Children.OfType<TextBlock>().Single().Text == name);
            var row = (Grid)control.Children[0];
            var title = row.Children.OfType<TextBlock>().Single();
            var pencil = row.Children.OfType<Button>().Single();
            trackCursor(CursorAt(title, Math.Min(8, title.ActualWidth / 2), title.ActualHeight / 2));
            await Idle(window);
            double start = pencil.TranslatePoint(new Point(), title).X;
            double end = pencil.TranslatePoint(new Point(pencil.ActualWidth, 0), control).X;
            var text = new FormattedText(name, CultureInfo.CurrentUICulture, title.FlowDirection,
                new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch),
                title.FontSize, title.Foreground, VisualTreeHelper.GetDpi(title).PixelsPerDip);
            if (pencil.Opacity != 1 || !pencil.IsHitTestVisible || Math.Abs(start - title.ActualWidth - 5) > .51 ||
                title.ActualWidth > title.DesiredSize.Width + .51 || end > control.ActualWidth + .51 ||
                edit && (title.TextTrimming != TextTrimming.CharacterEllipsis || title.ActualWidth >= text.Width))
                throw new InvalidOperationException($"The rename pencil is outside its expected bounds for {name}. " +
                    $"Title {title.ActualWidth}/{title.DesiredSize.Width}, pencil {start}–{end} in {control.ActualWidth}, opacity {pencil.Opacity}.");
            var header = control.Parent as FrameworkElement ?? control;
            var origin = header.TranslatePoint(new Point(), window.PreviewContent);
            var bounds = new Int32Rect((int)origin.X - 4, (int)origin.Y - 3, (int)Math.Ceiling(header.ActualWidth) + 8, 34);
            if (capture) frames.Add(Crop(window.PreviewContent, bounds));
            if (!edit) return;

            trackCursor(CursorAt(pencil, pencil.ActualWidth / 2, pencil.ActualHeight / 2));
            await Idle(window);
            if (!pencil.IsMouseOver) throw new InvalidOperationException("The pencil is unreachable from the title.");
            pencil.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, pencil));
            await Idle(window);
            var editor = control.Children.OfType<TextBox>().Single();
            if (!editor.IsVisible || !editor.IsKeyboardFocused || editor.ActualWidth < 112 ||
                editor.ActualWidth > control.ActualWidth + .51 || Math.Abs(editor.TranslatePoint(new Point(), control).X) > .51)
                throw new InvalidOperationException("The inline text box does not fit its title slot.");
            frames.Add(Crop(window.PreviewContent, bounds));

            control.MaxWidth = 88;
            window.UpdateLayout();
            window.UpdateLayout();
            if (editor.ActualWidth > 88.51 || Math.Abs(editor.MinWidth - 88) > .51)
                throw new InvalidOperationException("The text box minimum width did not shrink with the title slot.");
        }
    }

    private static void VerifyUnity(MainWindow window)
    {
        window.UpdateLayout();
        var sliders = Descendants(window.PreviewContent).OfType<GainSlider>()
            .Where(slider => slider.IsVisible && slider.Unity.HasValue).ToArray();
        if (sliders.Length == 0) throw new InvalidOperationException("There are no gain sliders to inspect.");
        foreach (var slider in sliders)
        {
            var track = slider.Template.FindName("PART_Track", slider) as Track ??
                throw new InvalidOperationException("The gain slider track is missing.");
            double before = slider.Value;
            double unity = slider.Unity!.Value;
            slider.Value = unity;
            window.UpdateLayout();
            double center = track.Thumb.TranslatePoint(new Point(track.Thumb.ActualWidth / 2, 0), slider).X;
            double expected = GainRail.PositionX(slider, slider.ActualWidth, unity);
            bool centered = unity > slider.Minimum && unity < slider.Maximum;
            if (Math.Abs(center - expected) > .51 || centered && Math.Abs(expected - slider.ActualWidth / 2) > .01 ||
                track.Thumb.ActualWidth != slider.ThumbWidth || slider.FocusVisualStyle is not null)
                throw new InvalidOperationException($"Gain thumb center {center:F2} does not match unity tick {expected:F2}.");
            slider.Value = before;
        }
    }

    private static async Task CapturePencilHover(MainWindow window, string location, Action<NativePoint> trackCursor)
    {
        window.QaEnableDaw();
        var checkedPencils = new HashSet<Button>();
        foreach (var tab in Enum.GetValues<HardwareTab>())
        {
            window.SelectHardwareTab(tab);
            await MoveAway();
            foreach (var (title, pencil) in VisiblePencils())
            {
                if (!checkedPencils.Add(pencil)) continue;
                trackCursor(CursorAt(title, 6, title.ActualHeight / 2));
                await Idle(window);
                AssertVisiblePencils(pencil);
                var start = pencil.TranslatePoint(new Point(), title);
                if (Math.Abs(start.X - title.ActualWidth - 5) > .51)
                    throw new InvalidOperationException($"The pencil did not follow the title {title.Text}.");
                trackCursor(CursorAt(pencil, pencil.ActualWidth / 2, pencil.ActualHeight / 2));
                await Idle(window);
                if (!pencil.IsMouseOver) throw new InvalidOperationException($"The pencil for {title.Text} cannot be hovered.");
                AssertVisiblePencils(pencil);
                await MoveAway();
            }
        }
        if (checkedPencils.Count != 22) throw new InvalidOperationException($"Only {checkedPencils.Count} editable titles were checked.");

        window.SelectHardwareTab(HardwareTab.Inputs);
        await MoveAway();
        var resting = Rasterize(window.PreviewContent, Width, Height);
        var (_, analogPencil) = VisiblePencils().Single(item => item.Title.Text == "Analog IN 1/2");
        var header = (FrameworkElement)analogPencil.Tag;
        trackCursor(CursorAt(header, header.ActualWidth * .65, header.ActualHeight / 2));
        await Idle(window);
        AssertVisiblePencils(analogPencil);
        var hovered = Rasterize(window.PreviewContent, Width, Height);
        Point origin = analogPencil.TranslatePoint(new Point(), window.PreviewContent);
        var pencilBounds = new Int32Rect((int)Math.Floor(origin.X), (int)Math.Floor(origin.Y),
            (int)Math.Ceiling(analogPencil.ActualWidth) + 1, (int)Math.Ceiling(analogPencil.ActualHeight) + 1);
        VerifyPencilPixels(resting, hovered, pencilBounds);
        SavePng(resting, location + "-resting.png");
        SavePng(hovered, location + "-hovered.png");

        (TextBlock Title, Button Pencil)[] VisiblePencils() => Descendants(window.PreviewContent).OfType<InlineEndpointName>()
            .Where(control => control.IsVisible)
            .Select(control => (Grid)control.Children[0])
            .Where(row => row.IsVisible)
            .Select(row => (row.Children.OfType<TextBlock>().Single(), row.Children.OfType<Button>().Single()))
            .ToArray();

        async Task MoveAway()
        {
            trackCursor(CursorAt(window.PreviewContent, 10, 420));
            await Idle(window);
            AssertVisiblePencils();
        }

        void AssertVisiblePencils(Button? hoveredPencil = null)
        {
            foreach (var (title, pencil) in VisiblePencils())
            {
                bool expected = pencil == hoveredPencil;
                if (pencil.Opacity != (expected ? 1 : 0) || pencil.IsHitTestVisible != expected)
                    throw new InvalidOperationException($"Unexpected pencil visibility for {title.Text}: {pencil.Opacity}.");
            }
        }
    }

    private static void VerifyPencilPixels(BitmapSource resting, BitmapSource hovered, Int32Rect pencil)
    {
        const int stride = Width * 4;
        var before = new byte[Height * stride];
        var after = new byte[before.Length];
        resting.CopyPixels(before, stride, 0);
        hovered.CopyPixels(after, stride, 0);
        bool changed = false;
        for (int y = 0; y < Height; y++)
        {
            var row = before.AsSpan(y * stride, stride);
            var other = after.AsSpan(y * stride, stride);
            if (y < pencil.Y || y >= pencil.Y + pencil.Height)
            {
                if (!row.SequenceEqual(other)) throw new InvalidOperationException($"Hover changed the layout at row {y}.");
                continue;
            }
            int start = pencil.X * 4, end = (pencil.X + pencil.Width) * 4;
            if (!row[..start].SequenceEqual(other[..start]) || !row[end..].SequenceEqual(other[end..]))
                throw new InvalidOperationException($"Hover changed the layout outside the pencil at row {y}.");
            changed |= !row[start..end].SequenceEqual(other[start..end]);
        }
        if (!changed) throw new InvalidOperationException("The hovered screenshot does not contain the pencil.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static BitmapSource Crop(Visual visual, Int32Rect bounds) =>
        new CroppedBitmap(Rasterize(visual, Width, Height), bounds);

    private static void SaveComparison(string location, BitmapSource first, string firstLabel, BitmapSource second, string secondLabel, bool horizontal)
    {
        const int gap = 12, labelHeight = 24;
        int w = first.PixelWidth, h = first.PixelHeight + labelHeight;
        int canvasWidth = horizontal ? 2 * w + 3 * gap : w + 2 * gap;
        int canvasHeight = horizontal ? h + 2 * gap : 2 * h + 3 * gap;
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(MixerUi.Tone("CanvasTone"), null, new Rect(0, 0, canvasWidth, canvasHeight));
            Draw(first, firstLabel, gap, gap);
            Draw(second, secondLabel, horizontal ? w + 2 * gap : gap, horizontal ? gap : h + 2 * gap);

            void Draw(BitmapSource snapshot, string label, int x, int y)
            {
                var caption = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 12, MixerUi.Tone("MutedTone"), 1);
                draw.DrawText(caption, new Point(x + 4, y));
                draw.DrawImage(snapshot, new Rect(x, y + labelHeight, w, snapshot.PixelHeight));
            }
        }
        SavePng(Rasterize(visual, canvasWidth, canvasHeight), location);
    }

    private static void CaptureConfirmation(MainWindow owner, string location, string scene, Func<bool> confirm)
    {
        Exception? failure = null;
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var dialog = Application.Current.Windows.Cast<Window>().Single(window => window.Owner == owner);
            try { Save(owner.PreviewContent, dialog, scene, location); }
            catch (Exception error) { failure = error; }
            finally { dialog.Close(); }
        };
        timer.Start();
        if (confirm()) throw new InvalidOperationException($"Closing the {scene} dialog unexpectedly approved the action.");
        if (failure is not null) throw new InvalidOperationException($"The {scene} dialog could not be captured.", failure);
    }

    private static void Save(FrameworkElement main, FrameworkElement? overlay, string scene, string location,
        params FrameworkElement[] extraOverlays)
    {
        int width = (int)Math.Round(main.ActualWidth);
        int height = (int)Math.Round(main.ActualHeight);
        var composite = new DrawingVisual();
        List<Rect> bounds = [];
        using (var dc = composite.RenderOpen())
        {
            dc.DrawImage(Rasterize(main, width, height), new Rect(0, 0, width, height));
            if (overlay is not null) DrawOverlay(overlay);
            foreach (var extra in extraOverlays) DrawOverlay(extra);

            void DrawOverlay(FrameworkElement element)
            {
                var popupRoot = PresentationSource.FromVisual(element)?.RootVisual as FrameworkElement ??
                    throw new InvalidOperationException("The popup is not on a WPF presentation source.");
                var origin = main.PointToScreen(new Point());
                var topLeft = popupRoot.PointToScreen(new Point());
                var dpi = VisualTreeHelper.GetDpi(main);
                int w = (int)Math.Ceiling(popupRoot.ActualWidth);
                int h = (int)Math.Ceiling(popupRoot.ActualHeight);
                var region = new Rect(Math.Round((topLeft.X - origin.X) / dpi.DpiScaleX),
                    Math.Round((topLeft.Y - origin.Y) / dpi.DpiScaleY), w, h);
                if (!new Rect(0, 0, width, height).Contains(region) || w < 20 || h < 15)
                    throw new InvalidDataException($"The popup bounds are outside the {width}×{height} preview: {region}.");
                bounds.Add(region);
                dc.DrawImage(Rasterize(popupRoot, w, h), region);
            }
        }
        var frame = Rasterize(composite, width, height);
        for (int i = 0; i < bounds.Count; i++)
            VerifyPopup(frame, bounds[i], scene, i == 0 ? location : $"{location}.{i + 1}");
        SavePng(frame, location);
    }


    private static void SavePng(BitmapSource image, string location)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(location);
        encoder.Save(stream);
    }

    private static async Task Idle(Window window)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        await Task.Delay(140); // Let the popup window finish the WPF placement and animation.
    }

    private static RenderTargetBitmap Rasterize(Visual visual, int width, int height)
    {
        var pixels = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        pixels.Render(visual);
        return pixels;
    }

    private static void VerifyPopup(BitmapSource screenshot, Rect bounds, string scene, string location)
    {
        var region = new Int32Rect((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
        int stride = region.Width * 4;
        byte[] bgra = new byte[region.Height * stride];
        screenshot.CopyPixels(region, bgra, stride, 0);
        int dark = 0;
        int solidWhiteSquares = 0;
        var integral = new int[(region.Width + 1) * (region.Height + 1)];
        int pitch = region.Width + 1;
        for (int y = 1; y <= region.Height; y++)
        for (int x = 1; x <= region.Width; x++)
        {
            int pixel = (y - 1) * stride + (x - 1) * 4;
            int b = bgra[pixel], g = bgra[pixel + 1], r = bgra[pixel + 2];
            if (r < 60 && g < 65 && b < 70) dark++;
            int current = y * pitch + x;
            int white = r >= 248 && g >= 248 && b >= 248 ? 1 : 0;
            integral[current] = white + integral[current - 1] + integral[current - pitch] - integral[current - pitch - 1];
            if (x >= 16 && y >= 16 && integral[current] - integral[current - 16] -
                integral[current - 16 * pitch] + integral[current - 16 * pitch - 16] == 256)
                solidWhiteSquares++;
        }
        string report = $"{scene}: bounds ({region.X}, {region.Y}) {region.Width}×{region.Height}; " +
            $"solid white 16×16 squares: {solidWhiteSquares}; dark pixels: {dark:N0}/{region.Width * region.Height:N0}.";
        File.WriteAllText(location + ".bounds.txt", report);
        if (solidWhiteSquares > 0 || dark < region.Width * region.Height / 2) throw new InvalidDataException(report);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extraInfo);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extraInfo);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
}
