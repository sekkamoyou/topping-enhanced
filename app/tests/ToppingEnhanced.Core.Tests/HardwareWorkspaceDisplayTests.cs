using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Tests;

public sealed class HardwareWorkspaceDisplayTests
{
    [Fact]
    public void ControlCenterPointerFollowsUnicodeFoldersAndReplacedWorkspaces()
    {
        string folder = Directory.CreateTempSubdirectory("topping-workspace-").FullName;
        try
        {
            string store = Directory.CreateDirectory(Path.Combine(folder, "문서", "E2X2_OTG")).FullName;
            string settings = Path.Combine(folder, "sound_card_workspace_file.TPconfig");
            string first = Path.Combine(store, "E2X2_OTG_Main.TPwork");
            string second = Path.Combine(store, "E2X2_OTG_Alternate.TPwork");
            void Select(string name) => File.WriteAllText(settings, new JsonObject
            {
                ["WS_DATA_PATH"] = Path.GetDirectoryName(store), ["LastWorkspaceOpened_E2x2_OTG"] = name,
                ["AutoSaveWorkspace"] = false
            }.ToJsonString());

            File.WriteAllText(first, VendorFile().ToJsonString());
            Select("Main");
            var loaded = ControlCenterWorkspace.ReadCurrent(settings);
            Assert.Equal(first, loaded.SourcePath);
            Assert.Same(loaded, ControlCenterWorkspace.ReadCurrent(settings, loaded));

            var modified = VendorFile();
            modified["OUT12"]!["ChannelOUT_mode"] = 13;
            string replacement = Path.Combine(store, "replacement");
            File.WriteAllText(replacement, modified.ToJsonString());
            File.Move(replacement, first, overwrite: true);
            var updated = ControlCenterWorkspace.ReadCurrent(settings, loaded);
            Assert.Equal(13, updated.Values[OutputSource(HardwareOutput.Main)]);
            File.WriteAllText(second, "{");
            Select("Alternate");
            var error = Assert.Throws<InvalidDataException>(() => ControlCenterWorkspace.ReadCurrent(settings, updated));
            Assert.Contains(second, error.Message);
            File.WriteAllText(second, VendorFile().ToJsonString());
            Assert.Equal("Alternate", ControlCenterWorkspace.ReadCurrent(settings, updated).Name);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void RealFormatWorkspaceReachesEveryHardwareTabAndChannelSide()
    {
        RunSta(() =>
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/ToppingEnhanced.App;component/Design.xaml", UriKind.Relative)
            });
            var file = VendorFile();
            var seed = ControlCenterWorkspace.Parse(file.ToJsonString(), "Main");
            var driver = new MockHardwareDriver().Read() with { SampleRate = 48000, BufferSize = 256 };
            var snapshot = new HardwareSnapshot("fixture", true, false, driver, seed, seed.Values, new Dictionary<ushort, int>());
            TopBarWpfTests.VerifyCaption();
            StreamDeckWpfTests.Verify();
            VirtualPoolAndReconnectTests.VerifyPreviewSelectionAndReconnect(snapshot);
            VerifyInactiveChannelMenuUsesInlineRename();
            VerifyPairedInlineRename();
            VerifyPhysicalBusNames();
            VerifySavedHardwareFaderDisplay();
            StreamMixWpfTests.VerifyDeck();
            HardwareOutputsWpfTests.VerifyDeck(snapshot);
            var window = new MainWindow(preview: true, previewLanguage: "ko");
            window.QaHardware(snapshot);
            var root = window.PreviewContent;
            var deck = (ContentControl)window.FindName("HardwareHost");
            void Layout(int width = 1320, int height = 800)
            {
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
            }
            T[] Find<T>() where T : DependencyObject => Descendants(deck).OfType<T>().ToArray();
            ToggleButton Toggle(string name) => Assert.Single(Find<ToggleButton>(), button => AutomationProperties.GetName(button) == name);
            int? Selected(string name) => (int?)Assert.Single(Find<ComboBox>(), box => AutomationProperties.GetName(box) == name).SelectedValue;
            GainSlider[] Levels() => Find<GainSlider>().Where(slider => slider.Unity.HasValue).ToArray();
            void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            T PopupChild<T>(Popup popup, Func<T, bool> match) where T : DependencyObject
            {
                var child = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
                child.Measure(new Size(300, 300));
                child.Arrange(new Rect(child.DesiredSize));
                child.UpdateLayout();
                return Assert.Single(Descendants(child).OfType<T>(), item => match(item));
            }

            Layout();
            AssertSettingsMenuAndProtection(window, deck);
            Assert.Equal(48000, Selected("샘플레이트"));
            Assert.Equal(256, Selected("ASIO 버퍼"));
            Assert.Equal([-6d, -3d], Levels().Select(slider => slider.Value).ToArray());

            var input = window.QaPopovers().Input;
            ToggleButton Setting(string name) => PopupChild<ToggleButton>(input, b => AutomationProperties.GetName(b) == name);
            var phantom = Setting("48V 팬텀 전원");
            Assert.True(phantom.IsChecked);
            Assert.False(phantom.IsEnabled);
            Assert.Contains("저장값", AutomationProperties.GetItemStatus(phantom));
            Assert.True(Setting("INST (Hi-Z)").IsChecked);
            Assert.False(Setting("Ø (위상 반전)").IsChecked);
            Assert.NotNull(PopupChild<TextBlock>(input, label => label.Text == "확인 필요"));
            var badges = Find<Button>().Where(b => AutomationProperties.GetName(b).EndsWith("상태 · 입력 설정", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, badges.Length);
            Assert.All(badges, b => Assert.Equal(Visibility.Visible, b.Visibility));
            Assert.Equal("#FF48282D", ColorOf(badges[0].Background));
            Assert.Equal("#FFF5696D", ColorOf(badges[0].Foreground));
            Assert.Equal("#FF48282D", ColorOf(phantom.Background));
            Assert.Equal("#FF7A343A", ColorOf(phantom.BorderBrush));
            Assert.Equal("#FFF5696D", ColorOf(phantom.Foreground));
            Assert.Equal("#FFF5696D", ColorOf(PopupChild<TextBlock>(input, label => label.Text == "48V 팬텀 전원").Foreground));
            Click(Assert.Single(Find<ToggleButton>(), b => Equals(b.Content, "IN 2")));
            Assert.Equal(2, Levels()[0].Value);
            Click(Assert.IsType<Button>(input.PlacementTarget));
            Assert.True(input.IsOpen);
            Assert.False(phantom.IsChecked);
            Assert.False(Setting("INST (Hi-Z)").IsChecked);
            Assert.True(Setting("Ø (위상 반전)").IsChecked);
            Click(badges[0]);
            Assert.True(input.IsOpen);
            Assert.True(phantom.IsChecked);
            input.IsOpen = false;

            var inputMutes = Find<ToggleButton>().Where(b => Equals(b.Content, "M")).ToArray();
            Assert.Equal([false, false], inputMutes.Select(b => b.IsChecked == true).ToArray());
            Assert.All(Find<ToggleButton>().Where(b => Equals(b.Content, "SOLO")), b => Assert.True(b.IsChecked));

            window.SelectHardwareTab(HardwareTab.Outputs);
            Layout();
            Assert.Equal(11, Selected("Output 1+2 소스"));
            Assert.Equal(7, Selected("Mobile OUT 소스"));
            foreach (var side in Find<ToggleButton>().Where(b => Equals(b.Content, "R"))) Click(side);
            Assert.Equal(MaxPhysicalOutputDb, Levels()[0].Value);
            Assert.Equal(-10, Levels()[1].Value);
            Assert.Equal([false, true], Find<ToggleButton>().Where(b => Equals(b.Content, "M"))
                .Take(2).Select(b => b.IsChecked == true).ToArray());
            var highGain = Assert.Single(Find<ToggleButton>(), b => Equals(b.Content, "+17 dBu"));
            Assert.True(highGain.IsChecked);
            Assert.False(highGain.IsEnabled);
            Assert.Equal("73%", AutomationProperties.GetItemStatus(Assert.Single(Find<MonitorDial>())));
            var routedMixes = seed.Mixes.Select(mix => mix.Select(_ =>
                new HardwareStereo(new(0, Muted: true), new(0, Muted: true), true)).ToArray()).ToArray();
            routedMixes[0][2] = new(new(0), new(0), true);
            routedMixes[0][3] = new(new(0, Muted: true), new(-3), false);
            int[] routingSources = [11, 11, 7, 8, 9];
            var routingValues = routingSources.Select((source, index) => (Key: OutputSource((HardwareOutput)index), source))
                .ToDictionary(route => route.Key, route => route.source);
            window.QaHardware(snapshot with { Workspace = seed with { Mixes = routedMixes }, Values = routingValues });
            Layout();
            AssertRoutes("미연결");
            window.ChangeLanguage("en");
            Layout();
            AssertRoutes("Unassigned");
            window.ChangeLanguage("ko");
            window.QaHardware(snapshot);
            Layout();

            void AssertRoutes(string unassigned)
            {
                var routes = Descendants(root).OfType<Grid>().Where(route => route.ToolTip is ToolTip).ToArray();
                var labels = routes.Select(route => Assert.Single(route.Children.OfType<TextBlock>())).ToArray();
                Assert.All(routes, route =>
                {
                    var icon = Assert.Single(route.Children.OfType<System.Windows.Shapes.Path>());
                    Assert.Equal((12d, 12d), (icon.ActualWidth, icon.ActualHeight));
                    Assert.Equal(new Thickness(0, 0, 6, 0), icon.Margin);
                    Assert.Equal("#FF8A8D96", ColorOf(icon.Stroke));
                });
                Assert.Equal(new[]
                {
                    "Mix A (Output 1+2, Mobile OUT) · Loopback 1+2",
                    "Mix A (Output 1+2, Mobile OUT) · Loopback 3+4",
                    "Loopback 5+6",
                    unassigned
                }, labels.Select(label => label.Text));
                Assert.Equal("Mix A (0 dB) → Output 1+2, Mobile OUT" + Environment.NewLine + "Loopback 1+2",
                    Assert.IsType<ToolTip>(routes[0].ToolTip).Content);
                Assert.Equal("Mix A (R -3 dB) → Output 1+2, Mobile OUT" + Environment.NewLine + "Loopback 3+4",
                    Assert.IsType<ToolTip>(routes[1].ToolTip).Content);
                Assert.Equal(unassigned, Assert.IsType<ToolTip>(routes[3].ToolTip).Content);
            }

            window.SelectHardwareTab(HardwareTab.Mixer);
            Layout();
            var segment = Assert.Single(Find<UniformGrid>(), b => AutomationProperties.GetName(b) == "Mix A–D 선택");
            var segmentTrack = Assert.IsType<Border>(segment.Parent);
            Assert.Equal(32, segmentTrack.ActualHeight);
            Assert.Equal(new CornerRadius(8), segmentTrack.CornerRadius);
            Assert.Equal("#FF141518", ColorOf(segmentTrack.Background));
            var selectors = segment.Children.OfType<ToggleButton>().ToArray();
            Assert.Equal(4, selectors.Length);
            Assert.Equal("Mix A · Output 1+2", Assert.IsType<TextBlock>(selectors[0].Content).Text);
            for (int bus = 0; bus < 4; bus++)
            {
                Click(Toggle($"Mix {(char)('A' + bus)}"));
                Assert.True(selectors[bus].IsChecked);
                Assert.Equal("#FFF0F1F3", ColorOf(selectors[bus].Background));
                Assert.Equal("#FF101113", ColorOf(selectors[bus].Foreground));
                var levels = Levels();
                var mutes = Find<ToggleButton>().Where(b => Equals(b.Content, "M")).ToArray();
                var solos = Find<ToggleButton>().Where(b => Equals(b.Content, "SOLO")).ToArray();
                Assert.Equal(6, levels.Length);
                Assert.Equal(6, mutes.Length);
                Assert.Equal(6, solos.Length);
                for (int source = 0; source < 6; source++)
                {
                    var pan = window.QaMixPan(source);
                    var slider = PopupChild<GainSlider>(pan, _ => true);
                    for (int side = 0; side < 2; side++)
                    {
                        Click(PopupChild<ToggleButton>(pan, b => Equals(b.Content, side == 0 ? "L" : "R")));
                        Assert.Equal(StripDb(bus, source, side), levels[source].Value);
                        Assert.Equal(side == 0 ? 100 - StripPan(source, side) : StripPan(source, side), slider.Value);
                        var chip = Assert.IsType<Button>(pan.PlacementTarget);
                        double balance = (100 - StripPan(source, 0) + StripPan(source, 1)) / 2d;
                        Assert.Equal(source == 0 ? HardwareWorkspaceView.PanLabel(slider.Value) : HardwareWorkspaceView.PanLabel(balance), chip.Content);
                        Assert.Equal(StripMute(source, side), mutes[source].IsChecked);
                        Assert.Equal(StripSolo(bus, source, side), solos[source].IsChecked);
                    }
                }
            }

            window.SelectHardwareTab(HardwareTab.HardwareLoopback);
            Layout();
            Assert.Equal(8, Selected("Loopback 1+2 소스"));
            Assert.Equal(9, Selected("Loopback 3+4 소스"));
            Assert.Equal(10, Selected("Loopback 5+6 소스"));
            Assert.Equal([0, -1, -2, -3, -4, -5],
                seed.Outputs.Skip(2).SelectMany(pair => new[] { pair.Left.Db, pair.Right.Db }).ToArray());
            var loopback = Assert.Single(Find<ComboBox>(), picker => Equals(picker.SelectedValue, 10));
            var loopbackStrip = Assert.IsType<StackPanel>(loopback.Parent);
            var alias = Assert.IsType<TextBlock>(loopbackStrip.Children[loopbackStrip.Children.IndexOf(loopback) + 1]);
            Assert.Equal(Visibility.Hidden, alias.Visibility);
            var busKey = EndpointKey.Bus(3);
            window.QaRenameEndpoint(busKey, "Studio Return").GetAwaiter().GetResult();
            Layout();
            Assert.Equal("Studio Return", alias.Text);
            Assert.Equal(Visibility.Visible, alias.Visibility);
            Assert.Equal(8, alias.TranslatePoint(new Point(), loopbackStrip).Y -
                loopback.TranslatePoint(new Point(0, loopback.ActualHeight), loopbackStrip).Y);
            window.QaEnableDaw();
            Layout();
            var busHeading = Assert.IsType<Grid>(window.QaBusMenuButton.Parent);
            var busTitle = Assert.Single(Descendants(busHeading).OfType<InlineEndpointName>());
            Assert.Equal("Studio Return", Assert.Single(Descendants(busTitle).OfType<TextBlock>()).Text);
            window.QaRenameEndpoint(busKey, busKey.HardwareLabel).GetAwaiter().GetResult();

            var dawPicker = Assert.Single(Descendants(window.QaDawCard(3)).OfType<Button>(),
                button => Equals(button.Style, window.FindResource("LoopbackPickerButton")));
            var selectedTap = Assert.IsType<TextBlock>(dawPicker.Content);
            Assert.Equal("Loopback 5+6", selectedTap.Text);
            Click(dawPicker);
            var dawMenu = Assert.IsType<ContextMenu>(dawPicker.ContextMenu);
            Assert.Equal(new[] { false, false, true }, dawMenu.Items.OfType<MenuItem>().Select(item => item.IsChecked));
            Assert.All(dawMenu.Items.OfType<MenuItem>(), item => Assert.False(item.IsEnabled));
            Click(dawPicker);
            Assert.False(dawMenu.IsOpen);

            var selection = new Dictionary<ushort, int>(seed.Values) { [OutputSource(HardwareOutput.Loopback12)] = 10 };
            window.QaHardware(snapshot with { Values = selection });
            Assert.Equal("Loopback 1+2 외 1", selectedTap.Text);
            Assert.Equal("Loopback 1+2" + Environment.NewLine + "Loopback 5+6", Assert.IsType<ToolTip>(dawPicker.ToolTip).Content);
            selection[OutputSource(HardwareOutput.Loopback12)] = 8;
            selection[OutputSource(HardwareOutput.Loopback56)] = 11;
            window.QaHardware(snapshot with { Values = selection });
            Assert.Equal("선택 안 함", selectedTap.Text);
            window.QaHardware(snapshot);
            var buses = (Grid)window.FindName("BusGrid");
            var busFrame = (Border)window.FindName("BusFrame");
            for (int viewport = 0; viewport < 3; viewport++)
            {
                var (width, height) = new[] { (1080, 640), (1320, 800), (2560, 1440) }[viewport];
                window.SelectHardwareTab(HardwareTab.Inputs);
                window.QaHardware(snapshot);
                Layout(width, height);
                Assert.Equal(width, root.ActualWidth);
                Assert.Equal(height, root.ActualHeight);
                Assert.Equal(width, deck.ActualWidth);
                Assert.Equal(Math.Min(1680, width), busFrame.ActualWidth);
                Assert.Equal((width - busFrame.ActualWidth) / 2, busFrame.TranslatePoint(new Point(), root).X);
                Assert.Equal(busFrame.ActualWidth - 48, buses.ActualWidth);
                AssertMixerInsets(buses, busFrame);
                Assert.Equal(268, deck.ActualHeight);
                AssertInputHeaderPills(deck);
                Assert.Contains("matching fader and meter width", InteractivePreview.MeasureInputGainLayout(window));
                var rails = Levels();
                Assert.Equal(2, rails.Length);
                Assert.All(rails, rail => Assert.Equal(rails[0].TranslatePoint(new Point(), deck).Y, rail.TranslatePoint(new Point(), deck).Y));
                AssertLinkPill(Toggle("선택한 믹스의 아날로그 입력 스테레오 링크"), linked: false);

                var laneMeters = Descendants(buses).OfType<LedMeter>().Where(meter => meter.Height == 6).ToArray();
                Assert.Equal(4, laneMeters.Length);
                double meterBottom = laneMeters[0].TranslatePoint(new Point(0, 6), buses).Y;
                Assert.All(laneMeters, meter => Assert.Equal(meterBottom, meter.TranslatePoint(new Point(0, 6), buses).Y));
                var cards = Descendants(buses).OfType<Border>().Where(card => card.Style == application.FindResource("MixerCard")).ToArray();
                Assert.Equal(7, cards.Length);
                var firstCards = cards.Where(card => card.TranslatePoint(new Point(), buses).Y < meterBottom + 40).ToArray();
                Assert.Equal(4, firstCards.Length);
                Assert.All(firstCards, card => Assert.Equal(meterBottom + (height < 700 ? 8 : 29), card.TranslatePoint(new Point(), buses).Y));
                Assert.All(cards, AssertMixerCard);
                Assert.Contains("to meter", InteractivePreview.MeasureCardMeterClearance(window));
                var daw = Assert.Single(cards, card => Descendants(card).OfType<ContentControl>().Any(b => Equals(b.Content, "전용 잠금")));
                Assert.DoesNotContain(Descendants(daw), child => child is GainSlider or LedMeter);
                var cardLevels = cards.SelectMany(card => Descendants(card).OfType<GainSlider>()).ToArray();
                Assert.Equal(6, cardLevels.Length);
                Assert.All(cardLevels, AssertUpperFader);
                var boosted = Assert.Single(cards, card => Descendants(card).OfType<TextBlock>().Any(b => b.Text == "+2 dB"));
                var boostedReading = Assert.Single(Descendants(boosted).OfType<TextBlock>(), b => b.Text == "+2 dB");
                Assert.Equal(44, boostedReading.Width);
                Assert.Equal("#FFF2B24C", ColorOf(boostedReading.Foreground));
                var graphics = Assert.Single(Descendants(boosted).OfType<GainRail>());
                var thumb = Assert.Single(VisualTreeHelper.GetDrawing(graphics).Children.OfType<GeometryDrawing>(), draw => draw.Geometry is EllipseGeometry);
                Assert.Equal("#FFF2B24C", ColorOf(thumb.Brush));
                Assert.Equal(8, Assert.IsType<EllipseGeometry>(thumb.Geometry).RadiusX);
                Assert.Null(thumb.Pen);

                var linkedMixes = seed.Mixes.Select(mix => mix.ToArray()).ToArray();
                linkedMixes[3][0] = linkedMixes[3][0] with { Linked = true };
                window.QaHardware(snapshot with { Workspace = seed with { Mixes = linkedMixes } });
                Layout(width, height);
                var link = Toggle("선택한 믹스의 아날로그 입력 스테레오 링크");
                AssertLinkPill(link, linked: true);
                Assert.Contains(Find<ToggleButton>(), button => Equals(button.Content, "IN 1") && !button.IsVisible);
                window.QaHardware(snapshot);

                var busOrigin = buses.TranslatePoint(new Point(), root);
                double busHeight = buses.ActualHeight;
                var headers = buses.Children.OfType<Border>().Select(frame => frame.Child).OfType<Grid>()
                    .Select(lane => Assert.IsType<StackPanel>(lane.Children[0])).ToArray();
                Assert.Equal(4, headers.Length);
                var faderRows = headers.Select(header => Assert.IsType<Grid>(header.Children[2])).ToArray();
                Assert.All(faderRows.SelectMany(row => row.Children.OfType<GainSlider>()), AssertUpperFader);
                Assert.All(faderRows, row => Assert.Equal(faderRows[0].TranslatePoint(new Point(), buses).Y,
                    row.TranslatePoint(new Point(), buses).Y));
                for (int i = 0; i < headers.Length; i++)
                {
                    var subtitle = Assert.IsType<Grid>(headers[i].Children[1]);
                    double bottom = subtitle.TranslatePoint(new Point(0, subtitle.ActualHeight), buses).Y;
                    Assert.Equal(height < 700 ? 2 : 13, faderRows[i].TranslatePoint(new Point(), buses).Y - bottom);
                }
                Assert.DoesNotContain(Descendants(buses).OfType<TextBlock>(), label => label.Text is "버스 마스터" or "DAW 출력");
                AssertMuteGaps(buses, 10);
                foreach (var tab in Enum.GetValues<HardwareTab>())
                {
                    window.SelectHardwareTab(tab);
                    Layout(width, height);
                    Assert.Equal(268, deck.ActualHeight);
                    Assert.Equal(busOrigin, buses.TranslatePoint(new Point(), root));
                    Assert.Equal(busHeight, buses.ActualHeight);
                    var body = Assert.Single(Find<Border>(), b => b.Child is ContentControl && b.ActualHeight == 224);
                    if (tab == HardwareTab.VirtualLoopback)
                        Assert.Contains("Virtual Loopback 3×2", InteractivePreview.MeasureVirtualLoopbacks(window));
                    else
                    {
                        var columnFrame = Assert.Single(Descendants(body).OfType<Border>(), b => b.Padding == new Thickness(24, 0, 24, 0));
                        var columnGrid = Assert.Single(Descendants(columnFrame).OfType<Grid>(), grid =>
                            grid.Children.OfType<Border>().Count(border => border.Child is not null && border.Padding.Top == 16) ==
                            new[] { 2, 4, 6, 3 }[(int)tab]);
                        AssertMixerInsets(columnGrid, columnFrame);
                    }
                    AssertHardwareTray(window, deck, width);
                    int tracks = new[] { 2, 3, 6, 3, 6 }[(int)tab];
                    AssertMuteGaps(body, tracks);
                    var bodyMeters = Descendants(body).OfType<LedMeter>().ToArray();
                    Assert.Equal(tracks, bodyMeters.Length);
                    double Bottom(FrameworkElement element) => element.TranslatePoint(new Point(0, element.ActualHeight), body).Y;
                    if (tab != HardwareTab.VirtualLoopback)
                    {
                        Assert.All(bodyMeters, meter => Assert.Equal(Bottom(bodyMeters[0]), Bottom(meter)));
                        Assert.All(bodyMeters, meter => Assert.True(Bottom(meter) <= body.ActualHeight - 22));
                    }
                    if (tab == HardwareTab.Outputs)
                    {
                        AssertMonitorStrip(Find<MonitorDial>());
                        Assert.Contains("Monitor Mix dial clearance", InteractivePreview.MeasureMonitorLayout(window));
                        var mainPicker = Assert.Single(Find<ComboBox>(), b => AutomationProperties.GetName(b) == "Output 1+2 소스");
                        Assert.StartsWith("라인/헤드폰 · ", Assert.IsType<string>(mainPicker.ToolTip));
                    }
                    if (tab == HardwareTab.Mixer)
                    {
                        Assert.All(Levels(), slider => Assert.Equal(24, slider.ActualHeight));
                        var controls = Descendants(body).OfType<ButtonBase>()
                            .Where(button => Equals(button.Content, "SOLO") || AutomationProperties.GetName(button).EndsWith(" 팬", StringComparison.Ordinal));
                        Assert.All(controls, button =>
                        {
                            Assert.Equal(32, button.ActualHeight);
                            Assert.Equal(Bottom(bodyMeters[0]) + 14, Bottom(button) - button.ActualHeight);
                            Assert.True(Bottom(button) <= body.ActualHeight - 20);
                        });
                        Assert.Contains("14 DIP", InteractivePreview.MeasureActionRows(deck, "SOLO", 2));
                    }
                    var appLabels = Descendants(root).OfType<TextBlock>().Select(b => b.Text).ToArray();
                    Assert.Contains("0 dB", appLabels);
                    Assert.All(appLabels, label => Assert.DoesNotMatch(@"\d[.,]\d+ dB|(?<!\d)-0 dB", label));
                    foreach (var meter in Descendants(root).OfType<LedMeter>())
                    {
                        var segments = VisualTreeHelper.GetDrawing(meter).Children.OfType<GeometryDrawing>().ToArray();
                        Assert.Contains(segments.Length, new[] { 14, 28 });
                        Assert.All(segments, segmentDrawing =>
                        {
                            var shape = Assert.IsType<RectangleGeometry>(segmentDrawing.Geometry);
                            Assert.Equal(meter.Height == 6 ? 6 : 4, shape.Rect.Height);
                            Assert.Equal(1.5, shape.RadiusX);
                            Assert.Contains(ColorOf(segmentDrawing.Brush), new[] { "#FF2C2F35", "#FF58C978", "#FFF2B24C", "#FFD13438" });
                        });
                        if (segments.Length == 28)
                        {
                            var first = Assert.IsType<RectangleGeometry>(segments[0].Geometry).Rect;
                            var second = Assert.IsType<RectangleGeometry>(segments[14].Geometry).Rect;
                            Assert.Equal(8, second.Top - first.Bottom);
                        }
                    }
                }

                var direct = Find<ToggleButton>().Where(b => AutomationProperties.GetName(b).StartsWith("Virt In ", StringComparison.Ordinal) &&
                    AutomationProperties.GetName(b).EndsWith(" 루프백", StringComparison.Ordinal)).ToArray();
                Assert.Equal(6, direct.Length);
                Assert.All(direct, button =>
                {
                    Assert.Equal(40, button.ActualWidth);
                    Assert.Equal(18, button.ActualHeight);
                    Assert.Equal(button.IsChecked == true ? "켜짐" : "꺼짐", AutomationProperties.GetItemStatus(button));
                });
                Assert.Contains(direct, b => b.IsChecked == true);
                Assert.Contains(direct, b => b.IsChecked == false);
                Assert.DoesNotContain(Find<TextBlock>(), b => b.Text is "켜짐" or "꺼짐" or "커짐");
                for (int i = 0; i < 6; i++)
                {
                    Assert.Single(Find<TextBlock>(), b => b.Text == EndpointKey.VirtualCapture(i).HardwareLabel);
                    Assert.Single(Find<TextBlock>(), b => b.Text == EndpointKey.VirtualPlayback(i).HardwareLabel);
                }
                window.SetHardwareExpanded(false);
                Layout(width, height);
                Assert.Equal(44, deck.ActualHeight);
                window.SetHardwareExpanded(true);
            }

            var defaultCard = Descendants(window.QaFirstPlaybackCard).OfType<TextBlock>()
                .Where(label => label.Text == "Virt Out 1/2").ToArray();
            Assert.Equal(2, defaultCard.Length);
            Assert.Single(defaultCard, label => label.Visibility == Visibility.Visible);
            Assert.Single(defaultCard, label => label.Visibility == Visibility.Collapsed);

            const string localPlayback = "Discord";
            const string windowsPlayback = "Virt Out 3/4 (Studio Return)";
            const string localCapture = "녹음 버스";
            window.QaRenameEndpoint(EndpointKey.VirtualPlayback(0), localPlayback).GetAwaiter().GetResult();
            window.QaRenameEndpoint(EndpointKey.VirtualCapture(0), localCapture).GetAwaiter().GetResult();
            window.QaObserveEndpointName(EndpointKey.VirtualPlayback(1), windowsPlayback);
            window.SelectHardwareTab(HardwareTab.Mixer);
            Click(window.QaSettingsButton);
            var language = Assert.Single(window.QaSettingsButton.ContextMenu.Items.OfType<MenuItem>(),
                item => Equals(item.Header, "언어"));
            var english = Assert.Single(language.Items.OfType<MenuItem>(), item => Equals(item.Header, "English"));
            english.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, english));
            Layout();
            Assert.Equal("Settings", AutomationProperties.GetName(window.QaSettingsButton));
            Assert.Equal("Hardware settings locked", AutomationProperties.GetName(window.QaProtectionButton));
            Assert.False(window.QaProtectionButton.IsChecked);
            Assert.Contains(Find<ToggleButton>(), button => Equals(button.Content, "Hardware Mixer") && button.IsChecked == true);
            Assert.Contains(Find<UniformGrid>(), grid => AutomationProperties.GetName(grid) == "Select Mix A–D");
            Assert.Contains(Descendants(root).OfType<TextBlock>(), text => text.Text == "DAW / ASIO");
            AssertEndpointNames();

            window.SelectHardwareTab(HardwareTab.Inputs);
            foreach (var (width, height) in new[] { (1080, 640), (1320, 800), (2560, 1440) })
            {
                Layout(width, height);
                AssertInputHeaderPills(deck);
                Assert.Contains("matching fader and meter width", InteractivePreview.MeasureInputGainLayout(window));
            }
            window.ChangeLanguage("ko");
            Layout();
            Assert.Equal("설정", AutomationProperties.GetName(window.QaSettingsButton));
            AssertEndpointNames();

            void AssertEndpointNames()
            {
                var labels = Descendants(window.QaFirstPlaybackCard).OfType<TextBlock>().ToArray();
                Assert.Single(labels, label => label.Text == localPlayback && label.Visibility == Visibility.Visible);
                Assert.Single(labels, label => label.Text == "Virt Out 1/2" && label.Visibility == Visibility.Visible);
                Assert.Contains(Descendants(buses).OfType<TextBlock>(), label => label.Text == windowsPlayback);
                window.SelectHardwareTab(HardwareTab.VirtualLoopback);
                Layout();
                Assert.Single(Find<TextBlock>(), label => label.Text == localCapture);
                Assert.Single(Find<TextBlock>(), label => label.Text == localPlayback);
                Assert.Single(Find<TextBlock>(), label => label.Text == windowsPlayback);
                Assert.DoesNotContain(Find<TextBlock>(), label => label.Text is "Virt Out 1/2" or "Virt In 1/2");
            }

            window.QaShowFullPlaybackLane();
            window.SelectHardwareTab(HardwareTab.Inputs);
            Layout();
            Assert.Contains("Divider 1", InteractivePreview.MeasureInputAlignment(window));
            Assert.Contains("Virt Out 1/2", InteractivePreview.MeasureLaneAlignment(window));
            var laneList = window.QaChannelList(0);
            laneList.ScrollToEnd();
            Layout();
            Assert.Equal(Visibility.Visible, laneList.ComputedVerticalScrollBarVisibility);
            var rail = Assert.IsType<ScrollBar>(laneList.Template.FindName("PART_VerticalScrollBar", laneList));
            var lastCard = Assert.IsAssignableFrom<FrameworkElement>(Assert.IsType<StackPanel>(laneList.Content).Children[^1]);
            Assert.Equal(8, rail.TranslatePoint(new Point(), root).X - lastCard.TranslatePoint(new Point(lastCard.ActualWidth, 0), root).X);
            Assert.Equal(8, window.QaAddChannelButton(0).TranslatePoint(new Point(), root).Y -
                lastCard.TranslatePoint(new Point(0, lastCard.ActualHeight), root).Y);

            var preview = new MainWindow(preview: true, previewLanguage: "ko");
            preview.QaAnalogIo(armed: true);
            var volume = preview.QaFirstPlaybackSlider;
            var previewRoot = preview.PreviewContent;
            previewRoot.Measure(new Size(1320, 800));
            previewRoot.Arrange(new Rect(0, 0, 1320, 800));
            previewRoot.UpdateLayout();
            Assert.Equal((-60d, 12d, 1d, true, false),
                (volume.Minimum, volume.Maximum, volume.TickFrequency, volume.IsSnapToTickEnabled, volume.IsMoveToPointEnabled));
            volume.Value = -3;
            Slider.IncreaseLarge.Execute(null, volume);
            Assert.Equal(-2, volume.Value);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            volume.RaiseEvent(wheel);
            Assert.True(wheel.Handled);
            Assert.Equal(-1, volume.Value);
            DoubleClick(volume);
            Assert.Equal(0, volume.Value);
            previewRoot.UpdateLayout();
            var track = Assert.IsType<GainTrack>(volume.Template.FindName("PART_Track", volume));
            double center = track.Thumb.TranslatePoint(new Point(track.Thumb.ActualWidth / 2, 0), volume).X;
            Assert.Equal(32, track.Thumb.ActualWidth);
            Assert.Equal(32, track.Thumb.ActualHeight);
            Assert.Equal(volume.ActualWidth / 2, center, 6);
            Assert.Equal(center, GainRail.PositionX(volume, volume.ActualWidth, 0), 6);
            var drag = new DragDeltaEventArgs((track.ActualWidth - 32) / 4, 0) { RoutedEvent = Thumb.DragDeltaEvent };
            track.Thumb.RaiseEvent(drag);
            Assert.Equal(6, volume.Value);

            var mobilePan = preview.QaPopovers().Pan;
            var panChip = Assert.IsType<Button>(mobilePan.PlacementTarget);
            var panSlider = PopupChild<GainSlider>(mobilePan, _ => true);
            Assert.Equal((0d, 100d, false, false, 160d), (panSlider.Minimum, panSlider.Maximum, panSlider.IsSnapToTickEnabled,
                panSlider.IsMoveToPointEnabled, panSlider.ActualWidth));
            panSlider.Value = 53.25;
            Assert.Equal(53.25, panSlider.Value);
            Click(panChip);
            Assert.True(mobilePan.IsOpen);
            Assert.Equal("팬 C", panChip.Content);
            foreach (var (label, value, chip) in new[] { ("좌", 0d, "팬 C"), ("우", 100d, "팬 R50"), ("중앙", 50d, "팬 R25") })
            {
                Click(PopupChild<Button>(mobilePan, b => Equals(b.Content, label)));
                Assert.Equal(value, panSlider.Value);
                Assert.Equal(chip, panChip.Content);
            }
            Click(PopupChild<Button>(mobilePan, b => Equals(b.Content, "우")));
            DoubleClick(panChip);
            Assert.Equal(0, panSlider.Value);
            Assert.Equal("팬 C", panChip.Content);
            Assert.False(mobilePan.IsOpen);
            Assert.Equal("팬 L24", HardwareWorkspaceView.PanLabel(26));
            Assert.Equal("팬 R15", HardwareWorkspaceView.PanLabel(65));

            var expanded = new MainWindow(preview: true, previewLanguage: "en", previewPairs: 12);
            expanded.SelectHardwareTab(HardwareTab.VirtualLoopback);
            var expandedRoot = expanded.PreviewContent;
            expandedRoot.Measure(new Size(1320, 800));
            expandedRoot.Arrange(new Rect(0, 0, 1320, 800));
            expandedRoot.UpdateLayout();
            var viewer = InteractivePreview.VirtualLoopbackViewer(expanded);
            Assert.Contains("3×4", InteractivePreview.MeasureVirtualLoopbacks(expanded, 12));
            Assert.Equal(Visibility.Visible, viewer.ComputedVerticalScrollBarVisibility);
            Assert.Contains(Descendants(viewer).OfType<TextBlock>(), label => label.Text == "Virt In 23/24");
            var captureGain = Descendants(viewer).OfType<GainSlider>().First();
            ((Grid)captureGain.Parent).IsEnabled = true;
            Assert.True(captureGain.IsEnabled);
            var levelWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            captureGain.RaiseEvent(levelWheel);
            Assert.True(levelWheel.Handled);
            Assert.Equal(1, captureGain.Value);
            Assert.Equal(0, viewer.VerticalOffset);
            var caption = Descendants(viewer).OfType<TextBlock>().First(label => label.Text == "Virt In 1/2");
            var scrollWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent };
            caption.RaiseEvent(scrollWheel);
            expandedRoot.UpdateLayout();
            Assert.True(viewer.VerticalOffset > 0);
            viewer.ScrollToBottom();
            expandedRoot.UpdateLayout();
            Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset);
            Assert.Contains("Visible scrollbar", InteractivePreview.MeasureVirtualLoopbacks(expanded, 12));
        });
    }

    private static void AssertSettingsMenuAndProtection(MainWindow window, ContentControl deck)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        static string[] Entries(ContextMenu menu) => menu.Items.Cast<object>()
            .Select(item => item is MenuItem entry ? Assert.IsType<string>(entry.Header) : Assert.IsType<Separator>(item).GetType().Name)
            .ToArray();

        var settings = window.QaSettingsButton;
        Assert.Equal("설정", AutomationProperties.GetName(settings));
        Assert.False(settings.Focusable);
        Click(settings);
        var settingsMenu = Assert.IsType<ContextMenu>(settings.ContextMenu);
        Assert.Equal(new[] { "라우팅 맵", "스트림 믹스", "프리셋 내보내기...", "프리셋 가져오기...", "Windows 이름 복원", "Separator",
            "닫기 시 트레이로 최소화", "Windows 시작 시 자동 실행", "언어", "Separator", "종료" }, Entries(settingsMenu));
        Assert.All(new[] { settingsMenu.Items[1], settingsMenu.Items[6], settingsMenu.Items[7] }, item => Assert.True(Assert.IsType<MenuItem>(item).IsCheckable));
        var languages = Assert.IsType<MenuItem>(settingsMenu.Items[8]);
        Assert.Equal(new[] { "Windows 설정 따름", "English", "한국어" }, languages.Items.OfType<MenuItem>().Select(item => item.Header));
        Click(settings);
        Assert.False(settingsMenu.IsOpen);
        Click(settings);
        var reopened = Assert.IsType<ContextMenu>(settings.ContextMenu);
        Assert.True(reopened.IsOpen);
        reopened.IsOpen = false;
        Click(window.QaModeButton);
        var modeMenu = Assert.IsType<ContextMenu>(window.QaModeButton.ContextMenu);
        Assert.Equal(new[] { "Multi-Bus 기본 분배", "모두 Playback 1/2", "가상 채널 추가 (Virt Out 13/14)" }, Entries(modeMenu));
        modeMenu.IsOpen = false;

        var protection = Assert.Single(Descendants(deck).OfType<ToggleButton>(), button => button == window.QaProtectionButton);
        var nav = Assert.IsType<StackPanel>(protection.Parent);
        Assert.Same(protection, nav.Children[2]);
        Assert.IsType<Button>(nav.Children[3]);
        foreach (var group in nav.Children.OfType<StackPanel>())
        {
            var label = Assert.Single(group.Children.OfType<TextBlock>());
            Assert.Equal(12, label.FontSize);
            Assert.Equal("#FFA4A7B0", ColorOf(label.Foreground));
        }
        var navBar = Assert.IsType<Grid>(nav.Parent);
        Assert.Equal(44, navBar.ActualHeight);
        var tabs = Assert.IsType<StackPanel>(navBar.Children[0]);
        Assert.Equal(new[] { "하드웨어 입력", "하드웨어 출력", "하드웨어 믹서", "하드웨어 루프백", "가상채널 루프백" },
            tabs.Children.OfType<ToggleButton>().Select(button => Assert.IsType<string>(button.Content)));
        Assert.False(protection.Focusable);
        Assert.Equal(28, protection.ActualWidth);
        Assert.Equal(28, protection.ActualHeight);
        var face = Assert.IsType<Border>(protection.Template.FindName("Face", protection));
        Assert.Equal(new CornerRadius(6), face.CornerRadius);
        Assert.Equal(new Thickness(1), face.BorderThickness);
        var icon = Assert.IsType<System.Windows.Shapes.Path>(face.Child);
        var iconCenter = new Point(icon.ActualWidth / 2, icon.ActualHeight / 2);
        Assert.Equal(new Point(14, 14), icon.TranslatePoint(iconCenter, protection));
        var peer = new ToggleButtonAutomationPeer(protection);
        var toggle = (IToggleProvider)peer;
        Assert.Equal(ToggleState.Off, toggle.ToggleState);
        Assert.Null(protection.Content);
        Assert.Equal("하드웨어 설정 잠김", peer.GetName());
        Assert.Equal("잠김", AutomationProperties.GetItemStatus(protection));
        Assert.Equal("하드웨어 설정 잠김 · 클릭하여 잠금 해제", protection.ToolTip);
        Assert.Same(window.FindResource("ProtectionLockIcon"), icon.Data);
        Assert.Equal("#FFF2B24C", ColorOf(icon.Stroke));
        Assert.Equal("#FF382D1E", ColorOf(face.Background));
        Assert.Equal("#66F2B24C", ColorOf(face.BorderBrush));
        toggle.Toggle();
        Assert.Equal(ToggleState.On, toggle.ToggleState);
        Assert.Null(protection.Content);
        Assert.Equal("하드웨어 설정 잠금 해제됨", peer.GetName());
        Assert.Equal("잠금 해제", AutomationProperties.GetItemStatus(protection));
        Assert.Equal("하드웨어 설정 잠금 해제됨 · 클릭하여 잠금", protection.ToolTip);
        Assert.Same(window.FindResource("ProtectionUnlockIcon"), icon.Data);
        Assert.Equal("#FF58C978", ColorOf(icon.Stroke));
        Assert.Equal("#FF25382E", ColorOf(face.Background));
        Assert.Equal("#FF3F6750", ColorOf(face.BorderBrush));
        toggle.Toggle();
        Assert.Equal(ToggleState.Off, toggle.ToggleState);
        Assert.Equal("하드웨어 설정 잠김", peer.GetName());

        var readOnly = new MainWindow(preview: true, readOnly: true, previewLanguage: "ko");
        Assert.False(readOnly.QaProtectionButton.IsEnabled);
        Assert.False(readOnly.QaProtectionButton.IsChecked);
        Assert.Equal("하드웨어 설정 잠김", readOnly.QaProtectionButton.ToolTip);
        Assert.Equal("읽기 전용", AutomationProperties.GetItemStatus(readOnly.QaProtectionButton));
    }

    private static void AssertMixerInsets(Grid grid, Border frame)
    {
        var columns = grid.Children.OfType<Border>().Where(border => border.Child is FrameworkElement).OrderBy(Grid.GetColumn).ToArray();
        var dividers = grid.Children.OfType<Border>().Where(border => border.Child is null).OrderBy(Grid.GetColumn).ToArray();
        Assert.Equal(columns.Length - 1, dividers.Length);
        var first = (FrameworkElement)columns[0].Child;
        var last = (FrameworkElement)columns[^1].Child;
        Assert.InRange(first.TranslatePoint(new Point(), frame).X, 23, 25);
        Assert.InRange(frame.ActualWidth - last.TranslatePoint(new Point(last.ActualWidth, 0), frame).X, 23, 25);
        for (int i = 0; i < dividers.Length; i++)
        {
            var left = (FrameworkElement)columns[i].Child;
            var right = (FrameworkElement)columns[i + 1].Child;
            var line = dividers[i];
            Assert.InRange(line.TranslatePoint(new Point(), frame).X - left.TranslatePoint(new Point(left.ActualWidth, 0), frame).X, 17, 19);
            Assert.InRange(right.TranslatePoint(new Point(), frame).X - line.TranslatePoint(new Point(line.ActualWidth, 0), frame).X, 17, 19);
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement relativeTo) =>
        new(element.TranslatePoint(new Point(), relativeTo), new Size(element.ActualWidth, element.ActualHeight));

    private static void AssertHardwareTray(MainWindow window, ContentControl host, int width)
    {
        var tray = Assert.IsType<Grid>(host.Content);
        var divider = Assert.Single(tray.Children.OfType<Border>(), border => border.Child is null);
        var body = Assert.Single(tray.Children.OfType<Border>(), border => border.Child is ContentControl);
        var first = Descendants(tray).OfType<ToggleButton>().First(tab => Equals(tab.Style, window.FindResource("HardwareTab")));
        var protection = window.QaProtectionButton;
        var right = Assert.IsType<StackPanel>(protection.Parent);
        var collapse = Assert.Single(right.Children.OfType<Button>());
        var groups = right.Children.OfType<StackPanel>().ToArray();
        double leftInset = (width - Math.Min(width, 1680)) / 2d + 24;
        Assert.Equal(width, tray.ActualWidth);
        Assert.Equal(width, divider.ActualWidth);
        Assert.Equal(width, body.ActualWidth);
        Assert.Equal(1, divider.ActualHeight);
        Assert.Equal(0, Bounds(divider, tray).Top);
        Assert.Equal(44, Bounds(body, tray).Top);
        Assert.Equal(new Thickness(0, 1, 0, 0), body.BorderThickness);
        Assert.Equal(Math.Min(width, 1680), Assert.IsType<ContentControl>(body.Child).ActualWidth);
        Assert.Equal(leftInset, Bounds(first, tray).Left);
        Assert.Equal(width - leftInset, Bounds(collapse, tray).Right);

        var pickers = groups.Select(group => Assert.Single(group.Children.OfType<ComboBox>())).ToArray();
        Assert.Equal(2, pickers.Length);
        Assert.Equal(16, Bounds(groups[1], tray).Left - Bounds(pickers[0], tray).Right);
        Assert.Equal(12, Bounds(protection, tray).Left - Bounds(pickers[1], tray).Right);
        Assert.Equal(12, Bounds(collapse, tray).Left - Bounds(protection, tray).Right);
        Assert.Equal(28, protection.ActualHeight);
        Assert.Equal(28, collapse.ActualHeight);

        for (int i = 0; i < pickers.Length; i++)
        {
            var picker = pickers[i];
            var label = Assert.Single(groups[i].Children.OfType<TextBlock>());
            Assert.Equal(8, Bounds(picker, tray).Left - Bounds(label, tray).Right);
            Assert.Equal(12, label.FontSize);
            Assert.Equal(28, picker.ActualHeight);
            var face = Assert.Single(Descendants(picker).OfType<Border>(), border => border.Name == "ComboFace");
            AssertFaceSpacing(face, Assert.IsType<DockPanel>(face.Child));
        }
        var collapseBorder = Assert.Single(Descendants(collapse).OfType<Border>(), border => border.Name == "Surface");
        AssertFaceSpacing(collapseBorder, Assert.IsType<StackPanel>(collapse.Content));

        static void AssertFaceSpacing(Border face, Panel content)
        {
            var chevron = Assert.Single(content.Children.OfType<System.Windows.Shapes.Path>());
            var label = Assert.Single(content.Children.OfType<FrameworkElement>(), child => child != chevron);
            Assert.Equal(new Thickness(10, 0, 10, 0), face.Padding);
            Assert.Equal(8, Bounds(chevron, face).Left - Bounds(label, face).Right);
            Assert.Equal(10 + face.BorderThickness.Right, face.ActualWidth - Bounds(chevron, face).Right);
        }
    }

    private static void AssertMuteGaps(FrameworkElement panel, int expectedControls)
    {
        var readouts = Descendants(panel).OfType<TextBlock>().Where(label =>
            label.TextAlignment == TextAlignment.Right ||
            label.Width == 44 && label.Parent is Grid row && row.Children.OfType<GainSlider>().Any()).ToArray();
        var mutes = Descendants(panel).OfType<ToggleButton>().Where(button => Equals(button.Content, "M")).ToArray();
        Assert.Equal(expectedControls, mutes.Length);
        Assert.All(mutes, mute =>
        {
            var face = Assert.IsType<Border>(mute.Template.FindName("Face", mute));
            Point faceOrigin = face.TranslatePoint(new Point(0, face.ActualHeight / 2), panel);
            var reading = readouts.Select(label => label.TranslatePoint(new Point(label.ActualWidth, label.ActualHeight / 2), panel))
                .Where(end => Math.Abs(end.Y - faceOrigin.Y) <= 1 && end.X <= faceOrigin.X).Max(end => end.X);
            Assert.InRange(faceOrigin.X - reading, 10, 12);
        });
    }

    private static void AssertUpperFader(GainSlider slider)
    {
        Assert.True(double.IsPositiveInfinity(slider.MaxWidth));
        Assert.Equal(HorizontalAlignment.Stretch, slider.HorizontalAlignment);
        var row = Assert.IsType<Grid>(slider.Parent);
        var reading = Assert.Single(row.Children.OfType<TextBlock>());
        Assert.Equal(TextAlignment.Left, reading.TextAlignment);
        double gap = reading.TranslatePoint(new Point(), row).X - slider.TranslatePoint(new Point(slider.ActualWidth, 0), row).X;
        Assert.InRange(gap, 11.5, 12.5);
        var rail = Assert.Single(Descendants(slider).OfType<GainRail>());
        var track = VisualTreeHelper.GetDrawing(rail).Children.OfType<GeometryDrawing>().First();
        var rectangle = Assert.IsType<RectangleGeometry>(track.Geometry).Rect;
        Assert.Equal(0, rectangle.Left);
        Assert.Equal(rail.ActualWidth, rectangle.Width);
    }

    [Fact]
    public void PhantomCommandsRequireExplicitConfirmationForBothDirections()
    {
        var edit = new HardwareEdit(HardwareSection.Input, HardwareField.Phantom, 0, (int)HardwareInput.Analog2, 1);
        Assert.Null(HardwareWorkspaceView.ConfirmPhantomEdit(edit, true, prompt =>
        {
            Assert.Contains("Analog IN 2", prompt);
            Assert.Contains("48V", prompt);
            Assert.Equal(L10n.Format("ConfirmPhantomOn", "Analog IN 2"), prompt);
            return false;
        }));
        var confirmed = HardwareWorkspaceView.ConfirmPhantomEdit(edit, false, prompt =>
        {
            Assert.Equal(L10n.Format("ConfirmPhantomOff", "Analog IN 2"), prompt);
            return true;
        });
        Assert.Equal(edit with { Confirmed = true }, confirmed);
    }

    private static void AssertMonitorStrip(MonitorDial[] dials)
    {
        var dial = Assert.Single(dials);
        var strip = Assert.IsType<Grid>(dial.Parent);
        var header = Assert.IsType<Grid>(strip.Children[0]);
        var title = Assert.Single(header.Children.OfType<TextBlock>());
        Assert.Equal("Monitor Mix", title.Text);
        Assert.Equal(TextWrapping.NoWrap, title.TextWrapping);
        Assert.Equal(TextTrimming.None, title.TextTrimming);
        Assert.Equal(L10n.Text("MonitorKnobHint"), title.ToolTip);
        Assert.DoesNotContain(Descendants(strip).OfType<TextBlock>(), label => label.Text is "Front Knob" or "전면 노브");
        var center = dial.TranslatePoint(new Point(dial.ActualWidth / 2, 0), strip);
        Assert.InRange(Math.Abs(center.X - strip.ActualWidth / 2), 0, 0.5);
        Assert.Equal(43, center.Y);
        Assert.Equal(new[] { "Low", "+17 dBu" }, Descendants(strip).OfType<ToggleButton>().Select(button => button.Content));
    }

    private static void VerifyInactiveChannelMenuUsesInlineRename()
    {
        var window = new MainWindow(preview: true, previewLanguage: "en");
        try
        {
            window.QaSetSlot(6, true);
            var card = Assert.IsType<Border>(window.QaRemoveButton(6).Tag);
            var editor = Assert.Single(Descendants(card).OfType<InlineEndpointName>());
            SubmitInlineName(window, editor, "Music");
            Assert.Contains(Descendants(card).OfType<TextBlock>(), label => label.Text == "Music");
            var remove = window.QaRemoveButton(6);
            remove.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, remove));
            Assert.DoesNotContain(6, window.QaVisibleSlots);

            VerifyMenus("Add Virtual Channel (Music)", "Restore Virtual Channel");
            window.ChangeLanguage("ko");
            VerifyMenus("가상 채널 추가 (Music)", "가상 채널 복원");

            void VerifyMenus(string add, string restoreLabel)
            {
                var mode = window.QaModeMenu();
                Assert.Contains(mode.Items.OfType<MenuItem>(), entry => Equals(entry.Header, add));
                foreach (var anchor in new[] { window.QaBusMenuButtonAt(3), window.QaAddChannelButton(3) })
                {
                    anchor.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, anchor));
                    var menu = Assert.IsType<ContextMenu>(anchor.ContextMenu);
                    Assert.Contains(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Header, add));
                    var restore = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, restoreLabel));
                    Assert.Contains(restore.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "Music (Virt Out 13/14)"));
                    menu.IsOpen = false;
                }
            }
        }
        finally { window.Close(); }
    }

    private static void VerifyPairedInlineRename()
    {
        var window = new MainWindow(preview: true, previewLanguage: "en");
        try
        {
            window.SelectHardwareTab(HardwareTab.VirtualLoopback);
            var root = window.PreviewContent;
            root.Measure(new Size(1320, 800));
            root.Arrange(new Rect(0, 0, 1320, 800));
            root.UpdateLayout();

            var deck = (ContentControl)window.FindName("HardwareHost");
            Border PlaybackCard() => Assert.IsType<Border>(window.QaRemoveButton(1).Tag);
            InlineEndpointName CaptureEditor(string title) => Assert.Single(Descendants(deck).OfType<InlineEndpointName>(), editor =>
                Descendants(editor).OfType<TextBlock>().Any(label => label.Text == title));

            var card = PlaybackCard();
            var capture = CaptureEditor("Virt In 3/4");
            var header = Assert.IsType<Grid>(capture.Parent);
            SubmitInlineName(window, Assert.Single(Descendants(card).OfType<InlineEndpointName>()), "Game");
            AssertLabels(card, "Game", "Virt Out 3/4");
            AssertLabels(header, "Game", "Virt In 3/4");

            window.ChangeLanguage("ko");
            root.UpdateLayout();
            card = PlaybackCard();
            capture = CaptureEditor("Game");
            header = Assert.IsType<Grid>(capture.Parent);
            AssertLabels(header, "Game", "Virt In 3/4");
            SubmitInlineName(window, capture, "Music");
            AssertLabels(card, "Music", "Virt Out 3/4");
            AssertLabels(header, "Music", "Virt In 3/4");

            SubmitInlineName(window, capture, "");
            AssertLabels(card, "Virt Out 3/4");
            AssertLabels(header, "Virt In 3/4", "Virt Out 3/4");
        }
        finally { window.Close(); }

        static void AssertLabels(DependencyObject item, params string[] expected) =>
            Assert.Equal(expected, Descendants(item).OfType<TextBlock>()
                .Where(label => label.Visibility == Visibility.Visible && !string.IsNullOrEmpty(label.Text) &&
                    (label.Text is "Game" or "Music" || label.Text.StartsWith("Virt ", StringComparison.Ordinal)))
                .Select(label => label.Text));
    }

    private static void VerifyPhysicalBusNames()
    {
        var directory = Directory.CreateTempSubdirectory("topping-daw-names-");
        try
        {
            var frame = new DispatcherFrame();
            var verification = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                try { VerifyPhysicalBusNames(new ChannelConfigStore(directory.FullName)); }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            verification.Task.GetAwaiter().GetResult();
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void VerifyPhysicalBusNames(ChannelConfigStore store)
    {
        var bus = EndpointKey.Bus(3);
        var capture = EndpointKey.Loopback(2);
        var virtualPlayback = EndpointKey.VirtualPlayback(0);
        const string captureName = "Recording Return";
        const string virtualName = "Game Audio";
        var config = ChannelConfiguration.Default().WithLocalName(bus, "Studio Return")
            .WithLocalName(capture, captureName).WithLocalName(virtualPlayback, virtualName);
        store.Save(config with { Playback = config.Playback.SetDaw(3, true) });
        var access = new BusNameEndpointAccess(
            BusNameEndpointAccess.Endpoint(bus, "Studio Return", "out_01_c_06_sd4"),
            BusNameEndpointAccess.Endpoint(capture, captureName, "in_01_c_08_sd5"),
            BusNameEndpointAccess.Endpoint(virtualPlayback, virtualName, "out_01_v_00_sd5"));
        var windowsNames = new WindowsAudioEndpointRenamer(access);
        var window = new MainWindow(store, windowsNames, "en");
        try
        {
            var root = window.PreviewContent;
            root.Measure(new Size(1320, 800));
            root.Arrange(new Rect(0, 0, 1320, 800));
            root.UpdateLayout();

            for (int index = 0; index < 3; index++)
                AssertHeader(window, index, EndpointKey.Bus(index).HardwareLabel);
            AssertHeader(window, 3, "Studio Return");
            ChooseBusOption("Switch to Virtual Mix Mode");
            AssertHeader(window, 3, "Studio Return");
            ChooseBusOption("Switch to DAW / Loopback Mode");
            AssertHeader(window, 3, "Studio Return");

            var card = window.QaDawCard(3);
            Assert.DoesNotContain(Descendants(card), item => item is InlineEndpointName);
            Assert.Contains(Descendants(card).OfType<TextBlock>(), label => label.Text == "DAW / ASIO");

            ChooseBusOption("Rename Bus");
            var editor = HeaderEditor(window, 3);
            var input = Assert.Single(Descendants(editor).OfType<TextBox>());
            Assert.Equal("Studio Return", input.Text);
            SubmitEditedName(window, editor, "Voice Return");
            AssertHeader(window, 3, "Voice Return");
            AwaitSavedName("Voice Return");
            Assert.Equal((bus, "Voice Return"), Assert.Single(access.Writes));

            var reloaded = new MainWindow(store, windowsNames, "en");
            try
            {
                AssertHeader(reloaded, 3, "Voice Return");
                Assert.Contains(Descendants(reloaded.QaDawCard(3)).OfType<TextBlock>(), label => label.Text == "DAW / ASIO");
            }
            finally { reloaded.Close(); }

            ChooseBusOption("Switch to Virtual Mix Mode");
            AssertHeader(window, 3, "Voice Return");
            ChooseBusOption("Switch to DAW / Loopback Mode");
            SubmitInlineName(window, HeaderEditor(window, 3), bus.HardwareLabel);
            AwaitSavedName(bus.HardwareLabel);
            AssertHeader(window, 3, bus.HardwareLabel);
            Assert.Equal(new[] { (bus, "Voice Return"), (bus, bus.HardwareLabel) }, access.Writes);
            Assert.Equal(captureName, store.Load().EndpointName(capture));
            Assert.Equal(virtualName, store.Load().EndpointName(virtualPlayback));
            Assert.Equal("", store.Load().Playback.BusSettings(3).Alias);
        }
        finally { window.Close(); }

        void ChooseBusOption(string text)
        {
            var menu = window.QaBusMenu();
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, text));
            Assert.True(item.IsEnabled);
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }

        void AwaitSavedName(string name)
        {
            bool Saved()
            {
                var saved = store.Load();
                return saved.EndpointName(bus) == name && !saved.IsNamePending(bus);
            }

            var frame = new DispatcherFrame();
            var deadline = Environment.TickCount64 + 5000;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => frame.Continue = !Saved() && Environment.TickCount64 < deadline;
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.True(Saved());
        }

        static InlineEndpointName HeaderEditor(MainWindow window, int bus) =>
            Assert.Single(Descendants(Assert.IsType<Grid>(window.QaBusMenuButtonAt(bus).Parent)).OfType<InlineEndpointName>());

        static void AssertHeader(MainWindow window, int bus, string name)
        {
            string physical = EndpointKey.Bus(bus).HardwareLabel;
            var title = Assert.Single(Descendants(HeaderEditor(window, bus)).OfType<TextBlock>());
            Assert.Equal(name, title.Text);
            Assert.Equal(name == physical ? physical : $"{name} · {physical}", title.ToolTip);
        }
    }

    private sealed class BusNameEndpointAccess(params AudioEndpoint[] endpoints) : IAudioEndpointAccess
    {
        public bool IsElevated => false;
        public List<(EndpointKey Key, string Name)> Writes { get; } = [];
        public IReadOnlyList<AudioEndpoint> ReadEndpoints() => endpoints;
        public EndpointWriteResult SetDescription(AudioEndpoint endpoint, string name)
        {
            Writes.Add((endpoint.Key!.Value, name));
            endpoints[Array.IndexOf(endpoints, endpoint)] = endpoint with { Description = name };
            return new(0, 0);
        }
        public bool PersistDescription(AudioEndpoint endpoint, string name) => throw new InvalidOperationException();
        public Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command) => throw new InvalidOperationException();

        public static AudioEndpoint Endpoint(EndpointKey key, string name, string pin) => new(
            $"{{0.0.{(int)key.Flow}.00000000}}.{{11111111-1111-4111-8111-111111111111}}",
            name, null, null, null, @"{1}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\SYNTHETIC_DAW",
            @"{1}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#SYNTHETIC_DAW#{11111111-1111-4111-8111-111111111111}\pcm_" + pin + "_44100");
    }

    private static void SubmitInlineName(MainWindow window, InlineEndpointName editor, string name)
    {
        var pencil = Assert.Single(Descendants(editor).OfType<Button>(), button => Equals(button.Content, "✎"));
        pencil.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, pencil));
        SubmitEditedName(window, editor, name);
    }

    private static void SubmitEditedName(MainWindow window, InlineEndpointName editor, string name)
    {
        var input = Assert.Single(Descendants(editor).OfType<TextBox>());
        Assert.Equal(Visibility.Visible, input.Visibility);
        input.Text = name;
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle());
        Assert.NotNull(source);
        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        });
    }

    private static void VerifySavedHardwareFaderDisplay()
    {
        var file = VendorFile();
        file["MixSaveA"]!["MixParmeter_4.Mix_volume_L"] = 60;
        file["MixSaveA"]!["MixParmeter_4.Mix_volume_R"] = 60;
        file["IN2"]!["IN_volume"] = -30;
        file["Loopback34"]!["OUT_volume_L"] = 60;
        var saved = ControlCenterWorkspace.Parse(file.ToJsonString(), "Fixture");
        var window = new MainWindow(preview: true, previewLanguage: "en");
        try
        {
            var driver = new MockHardwareDriver().Read();
            window.QaHardware(new("fixture", true, false, driver, saved, saved.Values, new Dictionary<ushort, int>()));
            var root = window.PreviewContent;
            var deck = (ContentControl)window.FindName("HardwareHost");

            GainSlider[] ShowTab(HardwareTab tab)
            {
                window.SelectHardwareTab(tab);
                root.Measure(new Size(1320, 800));
                root.Arrange(new Rect(0, 0, 1320, 800));
                root.UpdateLayout();
                return Descendants(deck).OfType<GainSlider>().Where(slider => slider.Unity.HasValue).ToArray();
            }

            var inputs = ShowTab(HardwareTab.Inputs);
            Assert.Equal(-6, inputs[0].Value);
            Assert.Equal(-30, inputs[1].Value);
            var mix = ShowTab(HardwareTab.Mixer);
            var playback34 = Assert.Single(mix, slider => AutomationProperties.GetName(slider) == "Playback 3/4");
            Assert.Equal(-30, playback34.Value);
            Assert.Contains(Descendants(deck).OfType<TextBlock>(), text => text.Text == "-30 dB");
            var loopbacks = ShowTab(HardwareTab.HardwareLoopback);
            Assert.Equal(new[] { 0d, -30d, -4d }, loopbacks.Select(slider => slider.Value));
        }
        finally { window.Close(); }
    }

    private static void DoubleClick(UIElement element)
    {
        var reset = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(reset, 2);
        element.RaiseEvent(reset);
        Assert.True(reset.Handled);
    }

    private static string ColorOf(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color.ToString();

    private static void AssertInputHeaderPills(ContentControl deck)
    {
        var header = Assert.Single(Descendants(deck).OfType<AnalogInputHeader>());
        var otg = Assert.Single(Descendants(deck).OfType<ContentControl>(), pill => Equals(pill.Content, "OTG"));
        var mobileActions = Assert.IsType<StackPanel>(otg.Parent);
        var mobileHeader = Assert.IsType<Grid>(mobileActions.Parent);
        var badges = header.BadgesHost.Children.OfType<Button>().ToArray();
        Assert.Equal(new[] { "48V", "INST", "Ø" }, badges.Select(badge => badge.Content));
        Assert.All(badges, badge => Assert.Equal(Visibility.Visible, badge.Visibility));
        FrameworkElement[] aligned = [header.ChannelSelector, header.LinkButton, otg, .. badges];
        double baseline = Bounds(header.ChannelSelector, deck).Top;
        Assert.All(aligned, pill =>
        {
            Assert.Equal(24, pill.ActualHeight);
            if (pill is Control control) Assert.Equal(10.5, control.FontSize);
            Assert.Equal(baseline, Bounds(pill, deck).Top);
        });
        var tracks = Descendants(deck).OfType<Border>().Where(border => border.Style == header.ChannelSelector.Style).ToArray();
        Assert.Equal(header.ChannelSelector, Assert.Single(tracks));
        foreach (var track in tracks)
        {
            Assert.Equal(24, track.ActualHeight);
            Assert.Equal(new CornerRadius(12), track.CornerRadius);
            Assert.Equal(new Thickness(2), track.Padding);
            Assert.Equal("#FF141518", ColorOf(track.Background));
            foreach (var segment in Descendants(track).OfType<ToggleButton>())
            {
                Assert.Equal(20, segment.ActualHeight);
                var face = Assert.IsType<Border>(segment.Template.FindName("Face", segment));
                Assert.Equal(new CornerRadius(10), face.CornerRadius);
            }
        }
        foreach (var badge in badges.Cast<ContentControl>().Append(otg))
            Assert.Equal(new CornerRadius(12), Assert.IsType<Border>(badge.Template.FindName("Face", badge)).CornerRadius);
        Assert.Equal("#FF48282D", ColorOf(badges[0].Background));
        Assert.Equal("#FFF5696D", ColorOf(badges[0].Foreground));
        Assert.Equal(FontWeights.Bold, badges[0].FontWeight);
        Assert.Equal("#FFA3A6AD", ColorOf(otg.Foreground));
        Assert.Equal(6, Gap(header.ChannelSelector, header.LinkButton));
        Assert.Equal(6, Gap(header.LinkButton, badges[0]));
        Assert.Equal(6, Gap(badges[0], badges[1]));
        Assert.Equal(6, Gap(badges[1], badges[2]));
        Assert.Equal(10, Gap(badges[2], Assert.IsType<TextBlock>(header.ReadingHost.Child)));
        Assert.Equal(8, Gap(otg, Assert.Single(mobileActions.Children.OfType<TextBlock>())));
        AssertTitleFits(header, "Analog IN 1/2");
        AssertTitleFits(mobileHeader, "Mobile IN");

        double Gap(FrameworkElement left, FrameworkElement right) => Math.Round(Bounds(right, deck).Left - Bounds(left, deck).Right, 3);
        static void AssertTitleFits(FrameworkElement row, string name)
        {
            var title = Assert.Single(Descendants(row).OfType<TextBlock>(), text => text.Text == name);
            var glyphs = new FormattedText(name, System.Globalization.CultureInfo.InvariantCulture, title.FlowDirection,
                new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch), title.FontSize,
                title.Foreground, VisualTreeHelper.GetDpi(title).PixelsPerDip);
            Assert.True(title.ActualWidth + 1 >= glyphs.WidthIncludingTrailingWhitespace,
                $"{name}: {title.ActualWidth} available, {glyphs.WidthIncludingTrailingWhitespace} required");
            Assert.Equal(TextWrapping.NoWrap, title.TextWrapping);
        }
    }

    private static void AssertLinkPill(ToggleButton button, bool linked)
    {
        Assert.Equal(24, button.ActualHeight);
        Assert.False(button.Focusable);
        var face = Assert.IsType<Border>(button.Template.FindName("Face", button));
        Assert.Equal(new CornerRadius(12), face.CornerRadius);
        Assert.Equal(new Thickness(0), face.BorderThickness);
        Assert.Equal("#FF27292E", ColorOf(face.Background));
        var dot = Assert.IsType<System.Windows.Shapes.Ellipse>(button.Template.FindName("Dot", button));
        Assert.Equal(5, dot.ActualWidth);
        Assert.Equal(5, dot.ActualHeight);
        Assert.Equal(linked ? "#FF58C978" : "#FF6C6F78", ColorOf(dot.Fill));
        var label = Assert.IsType<TextBlock>(button.Template.FindName("Label", button));
        Assert.Equal("LINK", label.Text);
        Assert.Equal("#FFF0F1F3", ColorOf(label.Foreground));
    }

    private static void AssertMixerCard(Border card)
    {
        Assert.Equal(new CornerRadius(10), card.CornerRadius);
        Assert.Equal(new Thickness(1), card.BorderThickness);
        Assert.Equal(new Thickness(14, 10, 14, 10), card.Padding);
        Assert.Equal("#FF1E2024", ColorOf(card.Background));
        Assert.Equal("#FF2B2D32", ColorOf(card.BorderBrush));
    }


    private static int StripDb(int bus, int source, int side) => 18 - bus * 8 - source - side * 20;
    private static int StripPan(int source, int side) => source is 1 or 5 ? 100 : 10 + source * 5 + side * 50;
    private static bool StripMute(int source, int side) => (source + side) % 3 == 0;
    private static bool StripSolo(int bus, int source, int side) => (bus + source + side) % 5 == 0;

    internal static JsonObject VendorFile()
    {
        static JsonObject Input(int db, bool phantom, bool inst, bool mon, bool solo, bool mute, bool phase) => new()
        {
            ["IN_volume"] = db, ["P48VEnable"] = phantom, ["INSTEnable"] = inst, ["MONIEnable"] = mon,
            ["SOLOEnable"] = solo, ["MUTEEnable"] = mute, ["ANTIEnable"] = phase
        };
        static JsonObject Output(int source, int left, int right, bool mutedLeft = false, bool mutedRight = false) => new()
        {
            ["ChannelOUT_mode"] = source, ["OUT_volume_L"] = 90 + left, ["OUT_volume_R"] = 90 + right,
            ["MUTEEnable_L"] = mutedLeft, ["MUTEEnable_R"] = mutedRight, ["LinkEnable"] = false,
            ["ANTIEnable"] = false, ["HPEnable"] = true, ["LINEOUTEnable"] = false, ["AUXEnable"] = false
        };
        var file = new JsonObject
        {
            ["IN1"] = Input(-6, true, true, true, false, true, false),
            ["IN2"] = Input(-3, false, false, false, true, false, true),
            ["IN3"] = Input(2, false, false, false, true, false, true),
            ["OUT12"] = Output(11, -4, 9), ["OUT34"] = Output(7, 0, -10, true, true),
            ["Loopback12"] = Output(8, 0, -1), ["Loopback34"] = Output(9, -2, -3),
            ["Loopback56"] = Output(10, -4, -5), ["Gain1_Enable"] = true, ["mix_percentage_om1"] = 73
        };
        for (int bus = 0; bus < 4; bus++)
        {
            var mix = new JsonObject();
            file[$"MixSave{(char)('A' + bus)}"] = mix;
            for (int source = 0; source < 6; source++)
            {
                string key = $"MixParmeter_{source + 1}.";
                mix[key + "LinkEnable"] = source != 0;
                for (int side = 0; side < 2; side++)
                {
                    string suffix = side == 0 ? "_L" : "_R";
                    mix[key + "Mix_volume" + suffix] = 90 + StripDb(bus, source, side);
                    mix[key + "Mix_channel" + suffix] = StripPan(source, side);
                    mix[key + "MUTEEnable" + suffix] = StripMute(source, side);
                    mix[key + "SOLOEnable" + suffix] = StripSolo(bus, source, side);
                    mix[key + "ANTIEnable" + suffix] = false;
                }
            }
        }
        return file;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }
}
