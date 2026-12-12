using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Hardware;
using Xunit;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Tests;

internal static class HardwareOutputsWpfTests
{
    // Uses the WPF suite's STA and an in-memory workspace and edit observer.
    internal static void VerifyDeck(HardwareSnapshot legacy)
    {
        var file = HardwareWorkspaceDisplayTests.VendorFile();
        file["OUT12"]!["OUTParmeter_text"] = "Studio Outputs";
        file["OUT56"] = ((JsonObject)file["OUT34"]!).DeepClone();
        file["OUT56"]!["OUTParmeter_text"] = "Optical DAC";
        file["OUT56"]!["ChannelOUT_mode"] = 11;
        file["OUT56"]!["OUT_volume_L"] = 74;
        file["OUT56"]!["OUT_volume_R"] = 62;

        // The vendor's OUT56 selectors are separate from Monitoring Mix and Loopback 5+6.
        Assert.Equal(5, (int)HardwareOutput.Optical);
        Assert.Equal((ushort)0x5C01, OutputSource(HardwareOutput.Optical));
        Assert.Equal((ushort)0x5A03, OutputGain(HardwareOutput.Optical, 0));
        Assert.Equal((ushort)0x5B03, OutputGain(HardwareOutput.Optical, 1));
        Assert.Equal((ushort)0x5A02, OutputMeter(HardwareOutput.Optical, 0));
        Assert.Equal((ushort)0x5B02, OutputMeter(HardwareOutput.Optical, 1));
        Assert.Equal((ushort)0x3503, MonitorBlend);
        Assert.Equal((ushort)0x5503, OutputGain(HardwareOutput.Loopback56, 0));
        Assert.Equal((ushort)0x5603, OutputGain(HardwareOutput.Loopback56, 1));
        Assert.Equal((ushort)0x3701, MainGate(HardwareField.Headphones));
        Assert.Equal((ushort)0x3703, MainGate(HardwareField.LineOut));
        Assert.Equal((ushort)0x3705, MainGate(HardwareField.Aux));

        var workspace = ControlCenterWorkspace.Parse(file.ToJsonString(), "Outputs test");
        var snapshot = legacy with { Workspace = workspace, Values = workspace.Values };
        var edits = new List<HardwareEdit>();
        var window = new MainWindow(preview: true, previewLanguage: "en");
        try
        {
            window.QaObserveOutputEdits(Apply);
            window.QaHardware(snapshot);
            window.QaEnableDaw();
            window.SelectHardwareTab(HardwareTab.Outputs);
            var root = window.PreviewContent;
            var deck = (ContentControl)window.FindName("HardwareHost");

            foreach (string language in new[] { "en", "ko" })
            {
                window.ChangeLanguage(language);
                foreach (var (width, height) in new[] { (1080, 640), (1320, 800) })
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                    var frame = Assert.Single(Descendants(deck).OfType<Border>(), b => b.Child is ContentControl && b.ActualHeight == 224);
                    var center = Assert.Single(Descendants(frame).OfType<Border>(), b => b.Padding == new Thickness(24, 0, 24, 0));
                    var columns = Assert.IsType<Grid>(center.Child);
                    Assert.Equal(3, columns.Children.OfType<Border>().Count(b => b.Child is StackPanel));
                    Assert.Equal(3, Descendants(frame).OfType<LedMeter>().Count(m => m.ActualHeight == 16));
                    Assert.Equal(3, Descendants(frame).OfType<ComboBox>().Count());
                    Assert.All(Descendants(frame).OfType<GainSlider>(), fader =>
                    {
                        Assert.Equal(-90, fader.Minimum); // The minimum is off; -89 is the first audible step.
                        Assert.Equal(0, fader.Maximum);
                        Assert.False(fader.IsEnabled);
                    });
                    var title = Assert.Single(Descendants(frame).OfType<TextBlock>(), text => text.Text == "Optical DAC");
                    string hint = language == "ko" ? "페이더는 저장된 설정값을, 미터는 실시간 신호 레벨을 표시합니다." :
                        "Faders show saved settings. Meters show live signal levels.";
                    Assert.Equal("Optical DAC · SPDIF OUT" + Environment.NewLine + hint, title.ToolTip);
                    Assert.DoesNotContain(Descendants(frame).OfType<TextBlock>(), text => text.Text is "저장 레벨" or "Saved levels");
                    var opticalStrip = Strip("Optical DAC");
                    var noticeBand = Assert.IsType<Grid>(opticalStrip.Children[1]);
                    var status = Assert.Single(noticeBand.Children.OfType<TextBlock>());
                    Assert.Equal(Visibility.Collapsed, status.Visibility);
                    Assert.Equal(0, noticeBand.ActualHeight);
                    if (width == 1080)
                    {
                        window.QaHardware(legacy);
                        root.UpdateLayout();
                        Assert.Equal(Visibility.Visible, status.Visibility);
                        Assert.Equal(language == "ko" ? "출력 작업공간 데이터 대기 중" : "Waiting for output workspace data", status.Text);
                        AssertAligned();
                        window.QaHardware(snapshot);
                        root.UpdateLayout();
                        Assert.Equal(Visibility.Collapsed, status.Visibility);
                        Assert.Empty(status.Text);
                        Assert.Equal(0, noticeBand.ActualHeight);
                    }
                    AssertAligned();

                    void AssertAligned()
                    {
                        var rails = Descendants(frame).OfType<GainSlider>().ToArray();
                        Assert.All(rails, slider => Assert.Equal(rails[0].TranslatePoint(new Point(), frame).Y,
                            slider.TranslatePoint(new Point(), frame).Y, 1));
                    }
                    foreach (var control in Descendants(frame).OfType<Control>().Where(control => IsVisibleIn(control, frame)))
                    {
                        if (control is not (GainSlider or ComboBox or ToggleButton)) continue;
                        Point end = control.TranslatePoint(new Point(control.ActualWidth, control.ActualHeight), frame);
                        Assert.InRange(end.X, 0, frame.ActualWidth);
                        Assert.InRange(end.Y, 0, frame.ActualHeight - 20);
                    }
                    var tab = Assert.Single(Descendants(deck).OfType<ToggleButton>(), t =>
                        Equals(t.Content, language == "ko" ? "하드웨어 출력" : "Hardware Outputs"));
                    Assert.True(tab.IsChecked);
                    Assert.False(tab.Focusable);
                    var nav = Assert.IsType<Grid>(Assert.IsType<StackPanel>(tab.Parent).Parent);
                    var tools = Assert.IsType<StackPanel>(nav.Children[1]);
                    Assert.True(((FrameworkElement)tab.Parent).TranslatePoint(
                        new Point(((FrameworkElement)tab.Parent).ActualWidth, 0), nav).X <= tools.TranslatePoint(new Point(), nav).X);
                    VerifyTabs(root, nav, frame, language);
                    Assert.Equal("73%", AutomationProperties.GetItemStatus(Assert.Single(Descendants(frame).OfType<MonitorDial>())));
                }
            }

            window.ChangeLanguage("en");
            root.UpdateLayout();
            var optical = Strip("Optical DAC");
            var link = Button(optical, "LINK");
            var sideTrack = Assert.Single(Descendants(optical).OfType<Border>(), border =>
                Equals(border.Style, window.FindResource("HeaderSegmentTrack")));
            Assert.Equal(24, sideTrack.ActualHeight);
            Assert.Equal(new CornerRadius(12), sideTrack.CornerRadius);
            Assert.Equal(new[] { "L", "R" }, Descendants(sideTrack).OfType<ToggleButton>().Select(button => (string)button.Content));
            var source = Assert.Single(Descendants(optical).OfType<ComboBox>());
            var fader = Assert.Single(Descendants(optical).OfType<GainSlider>());
            Assert.False(link.IsEnabled);
            Assert.False(source.IsEnabled);
            Assert.Equal(11, source.SelectedValue);
            Assert.Contains("quieter level", Assert.IsType<string>(link.ToolTip));
            HardwareStereo[] split = [.. workspace.Outputs];
            split[(int)HardwareOutput.Optical] = new(new(-16), new(-89, Muted: true), Linked: true);
            window.QaHardware(snapshot with { Workspace = workspace with { Outputs = split } });
            Assert.Equal(-89, fader.Value);
            var splitReadout = Assert.Single(Descendants(optical).OfType<TextBlock>(), label => label.Text == "L/R");
            Assert.Contains("L -16 dB / R -89 dB", Assert.IsType<string>(splitReadout.ToolTip));
            window.QaHardware(snapshot);
            Assert.Empty(edits);

            window.QaProtectionButton.IsChecked = true;
            snapshot = snapshot with { Armed = true }; // Mirror the preview lock transition in the fixture.
            Assert.True(link.IsEnabled);
            Assert.True(source.IsEnabled);
            Click(Button(optical, "R"), true);
            Assert.Equal(-28, fader.Value);
            fader.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            Assert.Equal((HardwareOutput.Optical, HardwareField.Level, -27, 1),
                ((HardwareOutput)edits[^1].Index, edits[^1].Field, edits[^1].Value, edits[^1].Side));
            source.SelectedValue = 10; // Route Playback 7/8 independently of the existing DAW loopback tap.
            Assert.Equal(new HardwareEdit(HardwareSection.Output, HardwareField.Source, 10, (int)HardwareOutput.Optical), edits[^1]);
            Click(link, true);
            Assert.False(IsVisibleIn(Button(optical, "R"), optical));
            Assert.Equal(-27, fader.Value);
            Click(Button(optical, "M"), false);
            Assert.False(snapshot.Workspace!.Outputs[(int)HardwareOutput.Optical].Left.Muted);
            Assert.False(snapshot.Workspace.Outputs[(int)HardwareOutput.Optical].Right.Muted);
            Click(Button(Strip("Studio Outputs"), "AUX"), true);
            Assert.Equal(new HardwareEdit(HardwareSection.Output, HardwareField.Aux, 1, (int)HardwareOutput.Main), edits[^1]);

            var main = Strip("Studio Outputs");
            var mainFader = Fader(main);
            Assert.Equal(-4, mainFader.Value);
            mainFader.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            Assert.Equal(-5, mainFader.Value);
            var sourceMain = Assert.Single(Descendants(main).OfType<ComboBox>());
            sourceMain.SelectedValue = 12;
            Assert.Equal(12, window.QaOutputPicker.SelectedValue);
            window.SelectHardwareTab(HardwareTab.Inputs);
            root.UpdateLayout();
            Assert.DoesNotContain(Descendants(deck), item => ReferenceEquals(item, sourceMain) || ReferenceEquals(item, mainFader));
            window.SelectHardwareTab(HardwareTab.Outputs);
            root.UpdateLayout();
            Assert.Same(sourceMain, window.QaOutputPicker);
            Assert.Equal(12, sourceMain.SelectedValue);
            Assert.Equal(-5, mainFader.Value);
            window.SelectHardwareTab(HardwareTab.HardwareLoopback);
            root.UpdateLayout();
            Assert.Equal(3, Descendants(deck).OfType<ComboBox>().Count(c => AutomationProperties.GetName(c).Contains("Loopback")));
            int editCount = edits.Count;

            window.QaHardware(legacy with { Armed = true });
            window.SelectHardwareTab(HardwareTab.Outputs);
            root.UpdateLayout();
            var absent = Strip("SPDIF OUT");
            Assert.False(Fader(absent).IsEnabled);
            Assert.False(Assert.Single(Descendants(absent).OfType<ComboBox>()).IsEnabled);
            Assert.False(Button(absent, "LINK").IsEnabled);
            Assert.False(Button(absent, "M").IsEnabled);
            Assert.Equal(editCount, edits.Count);

            var readOnly = new MainWindow(preview: true, readOnly: true, previewLanguage: "en");
            try
            {
                readOnly.QaHardware(snapshot);
                readOnly.SelectHardwareTab(HardwareTab.Outputs);
                readOnly.PreviewContent.Measure(new Size(1080, 640));
                readOnly.PreviewContent.Arrange(new Rect(0, 0, 1080, 640));
                readOnly.PreviewContent.UpdateLayout();
                var readOnlyDeck = (ContentControl)readOnly.FindName("HardwareHost");
                Assert.All(Descendants(readOnlyDeck).OfType<GainSlider>(), slider => Assert.False(slider.IsEnabled));
                Assert.False(Assert.Single(Descendants(readOnlyDeck).OfType<ComboBox>(),
                    combo => AutomationProperties.GetName(combo).StartsWith("SPDIF OUT", StringComparison.Ordinal)).IsEnabled);
            }
            finally { readOnly.Close(); }
        }
        finally { window.Close(); }

        void VerifyTabs(FrameworkElement root, Grid nav, Border frame, string language)
        {
            var buttons = Assert.IsType<StackPanel>(nav.Children[0]).Children.OfType<ToggleButton>().ToArray();
            string[] labels = language == "ko"
                ? ["하드웨어 입력", "하드웨어 출력", "하드웨어 믹서", "하드웨어 루프백", "가상채널 루프백"]
                : ["Hardware Inputs", "Hardware Outputs", "Hardware Mixer", "HW Loopback", "Virtual Loopback"];
            Assert.Equal(labels, buttons.Select(button => Assert.IsType<string>(button.Content)));

            var pickers = Descendants(nav).OfType<ComboBox>().ToArray();
            Assert.Equal(new[] { L10n.Text("SampleRate"), L10n.Text("AsioBuffer") }, pickers.Select(AutomationProperties.GetName));
            var protection = window.QaProtectionButton;
            var headerControls = pickers.Cast<FrameworkElement>().Append(protection).ToArray();
            Rect Bounds(FrameworkElement control) => new(control.TranslatePoint(new Point(), root), control.RenderSize);
            var bounds = headerControls.Select(Bounds).ToArray();

            foreach (var tab in Enum.GetValues<HardwareTab>())
            {
                Click(buttons[(int)tab], true);
                root.UpdateLayout();
                Assert.Same(buttons[(int)tab], Assert.Single(buttons, button => button.IsChecked == true));
                Assert.Equal(pickers, Descendants(nav).OfType<ComboBox>());
                Assert.Same(protection, window.QaProtectionButton);
                Assert.Equal(bounds, headerControls.Select(Bounds));
                Assert.DoesNotContain(Descendants(frame).OfType<ComboBox>(), combo =>
                    pickers.Any(picker => AutomationProperties.GetName(combo) == AutomationProperties.GetName(picker)));

                bool inputs = tab == HardwareTab.Inputs;
                bool outputs = tab == HardwareTab.Outputs;
                Assert.Equal(inputs ? 2 : 0, Descendants(frame).OfType<Button>().Count(button =>
                    Equals(button.Content, L10n.Text("InputSetup"))));
                Assert.Equal(inputs ? 2 : 0, Descendants(frame).OfType<ToggleButton>().Count(button => Equals(button.Content, "MON")));
                Assert.Equal(outputs ? 1 : 0, Descendants(frame).OfType<MonitorDial>().Count());
                foreach (var label in new[] { "Low", "+17 dBu", L10n.Text("OutputHeadphones"), "TRS", "AUX" })
                    Assert.Equal(outputs ? 1 : 0, Descendants(frame).OfType<ToggleButton>().Count(button => Equals(button.Content, label)));
                foreach (var name in new[] { "Output 1+2", "Mobile OUT", "SPDIF OUT" })
                    Assert.Equal(outputs ? 1 : 0, Descendants(frame).OfType<ComboBox>().Count(combo =>
                        AutomationProperties.GetName(combo) == L10n.Format("SourceName", name)));
                if (inputs)
                {
                    Assert.Equal(2, Descendants(frame).OfType<GainSlider>().Count());
                    Assert.Equal(2, Descendants(frame).OfType<LedMeter>().Count());
                    Assert.Empty(Descendants(frame).OfType<ScrollViewer>());
                    Assert.Contains("Divider 1", InteractivePreview.MeasureInputAlignment(window));
                }
            }
            Click(buttons[(int)HardwareTab.Outputs], true);
            root.UpdateLayout();
        }

        HardwareSnapshot Apply(HardwareEdit command)
        {
            edits.Add(command);
            var updated = snapshot.Workspace!;
            var output = (HardwareOutput)command.Index;
            if (command.Field == HardwareField.Source || SupportsMainGate(command.Field))
            {
                ushort key = command.Field == HardwareField.Source ? OutputSource(output) : MainGate(command.Field);
                var values = new Dictionary<ushort, int>(snapshot.Values) { [key] = command.Value };
                snapshot = snapshot with { Values = values };
            }
            else
            {
                HardwareStereo[] levels = [.. updated.Outputs];
                var previous = levels[command.Index];
                levels[command.Index] = command is { Field: HardwareField.Link, Value: 1 }
                    ? previous.LinkPhysicalOutput() : previous.Change(command);
                snapshot = snapshot with { Workspace = updated with { Outputs = levels } };
            }
            return snapshot;
        }

        StackPanel Strip(string title) => Assert.Single(Descendants(window.PreviewContent).OfType<StackPanel>(),
            panel => panel.Children.Count > 0 && panel.Children[0] is Grid heading &&
                heading.Children.OfType<TextBlock>().Any(text => text.Text == title));
        static GainSlider Fader(DependencyObject root) => Assert.Single(Descendants(root).OfType<GainSlider>());
        static ToggleButton Button(DependencyObject root, string label) =>
            Assert.Single(Descendants(root).OfType<ToggleButton>(), button => Equals(button.Content, label));
        static void Click(ToggleButton button, bool value)
        {
            button.IsChecked = value;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        }
    }

    private static bool IsVisibleIn(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current is not null && current != ancestor;
            current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
