using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class StreamMixWpfTests
{
    // Runs on the existing WPF Application's STA.
    internal static void VerifyDeck()
    {
        var unsupported = new MainWindow(preview: true, previewLanguage: "en", previewPairs: 6);
        var unsupportedItem = SettingsToggle(unsupported, "Stream Mix");
        Assert.False(unsupportedItem.IsEnabled);
        Assert.False(unsupportedItem.IsChecked);
        Assert.Contains("13 recording pairs", Assert.IsType<string>(unsupportedItem.ToolTip));
        Assert.Equal(Visibility.Collapsed, unsupported.QaStreamMixPane.Visibility);

        foreach (var (language, settingsTitle, oldSubtitle, captureHint) in new[]
        {
            ("en", "Stream Mix", "Windows recording · OBS", "In OBS, add an Audio Input Capture source and select Stream Mix."),
            ("ko", "스트림 믹스", "Windows 녹음 · OBS", "OBS에서 오디오 입력 캡처 장치로 Stream Mix를 선택하세요.")
        })
        {
            var window = new MainWindow(preview: true, previewLanguage: language, previewPairs: 12);
            Assert.Equal(Visibility.Collapsed, window.QaStreamMixPane.Visibility);
            Assert.All(window.QaStreamMix.Sends, send => Assert.True(send.Muted));
            var ordinarySlider = window.QaFirstPlaybackSlider;
            window.QaEnableDaw();
            var dawCard = window.QaDawCard(3);
            var item = SettingsToggle(window, settingsTitle);
            Assert.True(item.IsEnabled);
            Assert.False(item.IsChecked);
            Click(item);
            Assert.True(item.IsChecked);
            Assert.Same(ordinarySlider, window.QaFirstPlaybackSlider);
            Assert.Same(dawCard, window.QaDawCard(3));

            Layout(window, 1080, 640);
            var pane = window.QaStreamMixPane;
            Assert.Equal(Visibility.Visible, pane.Visibility);
            var sliders = Descendants(pane).OfType<GainSlider>().ToArray();
            Assert.Equal(13, sliders.Length);
            Assert.DoesNotContain(Descendants(pane).OfType<TextBlock>(), label => label.Text == oldSubtitle);
            var title = Assert.Single(Descendants(pane).OfType<TextBlock>(), label => label.Text == "Stream Mix");
            Assert.Equal(captureHint, title.ToolTip);
            var header = Assert.IsType<StackPanel>(Assert.IsType<Border>(title.Parent).Parent);
            var status = Assert.Single(Assert.IsType<Grid>(header.Children[1]).Children.OfType<TextBlock>());
            Assert.Equal(Visibility.Collapsed, status.Visibility);
            VerifyEndpointNotice(window, pane, status, sliders[0], language);
            var mutes = Descendants(pane).OfType<ToggleButton>().Where(button => Equals(button.Content, "M")).ToArray();
            Assert.Equal(13, mutes.Length);
            Assert.False(mutes[0].IsChecked);
            Assert.All(mutes.Skip(1), button => Assert.True(button.IsChecked));
            Assert.All(sliders, slider =>
            {
                Assert.True(slider.ActualWidth > slider.ThumbWidth);
                Assert.False(slider.IsMoveToPointEnabled);
                Assert.InRange(slider.TranslatePoint(new Point(slider.ActualWidth, 0), pane).X, 0, pane.ActualWidth);
            });
            Assert.All(mutes, button =>
            {
                Assert.False(button.Focusable);
                Assert.Equal(32, button.ActualWidth);
                Assert.InRange(button.TranslatePoint(new Point(button.ActualWidth, 0), pane).X, 0, pane.ActualWidth);
            });
            Assert.Equal(Enumerable.Range(0, 12), window.QaVisibleSlots);
            var scroll = Assert.Single(Descendants(pane).OfType<ScrollViewer>());
            Assert.True(scroll.ExtentHeight > scroll.ViewportHeight);
            Assert.Equal(Visibility.Visible, scroll.ComputedVerticalScrollBarVisibility);
            var cards = Assert.IsType<StackPanel>(scroll.Content);
            var firstCard = Assert.IsType<Border>(cards.Children[0]);
            double cardRight = firstCard.TranslatePoint(new Point(firstCard.ActualWidth, 0), scroll).X;
            var rail = Assert.IsType<ScrollBar>(scroll.Template.FindName("PART_VerticalScrollBar", scroll));
            var track = Assert.IsType<Track>(rail.Template.FindName("PART_Track", rail));
            var thumb = Assert.IsType<Border>(VisualTreeHelper.GetChild(track.Thumb, 0));
            Assert.Equal(8, rail.TranslatePoint(new Point(), scroll).X - cardRight);
            Assert.Equal(10, thumb.TranslatePoint(new Point(), scroll).X - cardRight);
            sliders[0].Value = -9;
            sliders[1].Value = -6;
            mutes[1].IsChecked = false;
            mutes[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(new FaderState(-6, false), window.QaStreamMix.Sends[0]);
            Assert.Equal(-9, window.QaStreamMix.Master.Db);
            Assert.Equal(0, ordinarySlider.Value);

            Click(SettingsToggle(window, settingsTitle));
            Assert.False(window.QaStreamMix.Enabled);
            Assert.Equal(Visibility.Collapsed, pane.Visibility);
            window.QaSetSlot(0, false);
            Click(SettingsToggle(window, settingsTitle));
            Layout(window, 1320, 800);
            Assert.Equal(12, Descendants(pane).OfType<GainSlider>().Count());
            Assert.Equal(new FaderState(-6, false), window.QaStreamMix.Sends[0]);
            window.QaSetSlot(0, true);
            Layout(window, 1320, 800);
            Assert.Equal(13, Descendants(pane).OfType<GainSlider>().Count());
            Assert.Contains(Descendants(pane).OfType<GainSlider>(), slider => slider.Value == -6);

            foreach (int slot in window.QaVisibleSlots.Skip(1)) window.QaSetSlot(slot, false);
            Layout(window, 1320, 800);
            scroll = Assert.Single(Descendants(pane).OfType<ScrollViewer>());
            Assert.Equal(Visibility.Collapsed, scroll.ComputedVerticalScrollBarVisibility);
            Assert.Equal(new Thickness(), scroll.Padding);
            var onlyCard = Assert.Single(Assert.IsType<StackPanel>(scroll.Content).Children.OfType<Border>());
            Assert.Equal(scroll.ActualWidth, onlyCard.ActualWidth);
            Assert.Equal(scroll.ActualWidth, onlyCard.TranslatePoint(new Point(onlyCard.ActualWidth, 0), scroll).X);
        }

        var readOnly = new MainWindow(preview: true, readOnly: true, previewLanguage: "en", previewPairs: 12);
        readOnly.QaShowStreamMix();
        Layout(readOnly, 1080, 640);
        Assert.False(SettingsToggle(readOnly, "Stream Mix").IsEnabled);
        Assert.All(Descendants(readOnly.QaStreamMixPane).OfType<GainSlider>(), slider => Assert.False(slider.IsEnabled));

        var frame = new DispatcherFrame();
        using var legacy = new MockMixerBackend(12);
        var detection = readOnly.Dispatcher.InvokeAsync(async () =>
        {
            try { await readOnly.QaExchangeDevice(() => legacy); }
            finally { frame.Continue = false; }
        }).Task.Unwrap();
        Dispatcher.PushFrame(frame);
        detection.GetAwaiter().GetResult();
        Assert.Equal(12, readOnly.QaDeviceStatus.Provisioned);
        Assert.Contains("13 recording pairs", readOnly.QaDeviceStatus.Toast);
        Assert.Equal(Visibility.Collapsed, readOnly.QaStreamMixPane.Visibility);
        Assert.True(readOnly.QaStreamMix.Enabled);
        Assert.Equal(0, legacy.RouteWriteCount);

        VerifyPreferencesSurviveDisconnect(disable: false);
        VerifyPreferencesSurviveDisconnect(disable: true);
    }

    private static void VerifyPreferencesSurviveDisconnect(bool disable)
    {
        var directory = Directory.CreateTempSubdirectory("ToppingStreamWpf-");
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            var window = new MainWindow(preview: true, previewLanguage: "en", previewPairs: 12);
            window.QaObserveStreamPersistence(store.Save);
            window.ChangeLanguage("ko");
            window.QaSetSlot(2, false);
            Click(SettingsToggle(window, "스트림 믹스"));
            Layout(window, 1080, 640);
            var pane = window.QaStreamMixPane;
            var send = Descendants(pane).OfType<ToggleButton>().Where(button => Equals(button.Content, "M")).Skip(1).First();
            send.IsChecked = false;
            send.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var unmuted = store.Load();
            Assert.False(unmuted.Playback.StreamMix.Sends[0].Muted);

            send.IsChecked = true;
            send.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (disable) Click(SettingsToggle(window, "스트림 믹스"));
            // Preview has no exchange timer, so these preferences cannot have been saved by a DSP acknowledgment.
            window.QaShowDisconnected();
            window.Close();
            var latest = store.Load();
            Assert.Equal(!disable, latest.Playback.StreamMix.Enabled);
            Assert.True(latest.Playback.StreamMix.Sends[0].Muted);
            Assert.Equal(unmuted.ActiveVirtualSlots, latest.ActiveVirtualSlots);
            Assert.Equal("ko", latest.Language);
            Assert.DoesNotContain(2, latest.VisibleSlots(12));
            Assert.Equal(unmuted.Playback.Channels, latest.Playback.Channels);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void LiveProjectionKeepsTheCaptureSilentUntilWindowsConfirmsIt()
    {
        using var mixer = new MockMixerBackend(12, streamMix: true);
        var router = new PlaybackRouting(mixer);
        var initial = PlaybackState.Starter(12);
        var requested = initial with
        {
            StreamMix = initial.StreamMix.WithSend(0, FaderState.Unity) with { Enabled = true }
        };
        MatrixRoute[] stream =
        [
            new(new(ChannelGroup.Virtual, 0), new(ChannelGroup.Virtual, 24)),
            new(new(ChannelGroup.Virtual, 1), new(ChannelGroup.Virtual, 25))
        ];
        var missing = MainWindow.ProjectForDevice(requested, 12, [0], available: true, endpointReady: false);
        router.ApplyChanges(initial, missing);
        Assert.False(missing.StreamMix.Enabled);
        Assert.True(requested.StreamMix.Enabled);
        Assert.Equal(new uint[] { 0, 0 }, mixer.ReadRoutes(stream));
        Assert.False(MainWindow.ProjectForDevice(requested, 12, [0], available: false, endpointReady: true).StreamMix.Enabled);

        var ready = MainWindow.ProjectForDevice(requested, 12, [0], available: true, endpointReady: true);
        router.ApplyChanges(missing, ready);
        Assert.Equal(new[] { DspMixerProtocol.Unity, DspMixerProtocol.Unity }, mixer.ReadRoutes(stream));
        router.ApplyChanges(ready, missing);
        Assert.Equal(new uint[] { 0, 0 }, mixer.ReadRoutes(stream));
    }

    [Fact]
    public async Task WindowsVisibilitySynchronizesReservedCaptureWithoutRenamingOrTouchingNormalCaptures()
    {
        var controller = new FakeVisibility();
        var visibility = new VirtualEndpointVisibility(controller, readOnly: false, preview: false, mock: false);
        var state = PlaybackState.Starter(12);
        int[] all = Enumerable.Range(0, 12).ToArray();
        var off = await visibility.SynchronizeAsync("fixture", state, all, true, false, true);
        Assert.True(off.StreamMixResolved);
        Assert.Empty(off.EnabledCaptures);
        Assert.Equal((EndpointKey.StreamMix, false), Assert.Single(controller.Writes));

        controller.Writes.Clear();
        var on = await visibility.SynchronizeAsync("fixture", state, all, false, true, true);
        Assert.True(on.StreamMixResolved);
        Assert.Empty(on.EnabledCaptures);
        Assert.Equal((EndpointKey.StreamMix, true), Assert.Single(controller.Writes));

        controller.Writes.Clear();
        var unsupported = await visibility.SynchronizeAsync("fixture", state, all, true, true, false);
        Assert.Null(unsupported.StreamMixResolved);
        Assert.Empty(controller.Writes);

        await visibility.StopAsync();
        controller.FailuresRemaining = 2;
        var retried = await visibility.SynchronizeAsync("fixture", state, all, true, false, true);
        Assert.True(retried.StreamMixResolved);
        Assert.Equal(3, controller.Writes.Count);
        Assert.All(controller.Writes, write => Assert.Equal((EndpointKey.StreamMix, false), write));

        controller.Writes.Clear();
        controller.Reject = true;
        var failed = await visibility.SynchronizeAsync("fixture", state, all, true, true, true);
        Assert.False(failed.StreamMixResolved);
        Assert.Equal(6, controller.Writes.Count);
        Assert.All(controller.Writes, write => Assert.Equal((EndpointKey.StreamMix, true), write));

        controller.Writes.Clear();
        controller.Present = false;
        var missing = await visibility.SynchronizeAsync("fixture", state, all, true, true, true);
        Assert.False(missing.StreamMixResolved);
        Assert.Empty(controller.Writes);

        foreach (var (readOnly, preview, mock) in new[] { (true, false, false), (false, true, false), (false, false, true) })
        {
            var locked = new VirtualEndpointVisibility(controller, readOnly, preview, mock);
            Assert.Null((await locked.SynchronizeAsync("fixture", state, all, true, true, true)).StreamMixResolved);
        }
        Assert.Empty(controller.Writes);
    }

    [Fact]
    public async Task SupersededStreamVisibilityStopsRetrying()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new FakeVisibility { Reject = true, BeforeWrite = () =>
        {
            entered.TrySetResult();
            continueWrite.Task.GetAwaiter().GetResult();
        } };
        var visibility = new VirtualEndpointVisibility(controller, readOnly: false, preview: false, mock: false);
        var state = PlaybackState.Starter(12);
        int[] all = Enumerable.Range(0, 12).ToArray();
        var previous = visibility.SynchronizeAsync("fixture", state, all, true, false, true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latest = visibility.SynchronizeAsync("fixture", state, all, true, true, true);
        continueWrite.SetResult();
        Assert.Null((await previous).StreamMixResolved);
        Assert.True((await latest).StreamMixResolved);
        Assert.Equal((EndpointKey.StreamMix, false), Assert.Single(controller.Writes));
    }

    [Fact]
    public async Task LateCaptureRecoversAfterInitialWindowAndMissingConfirmedCaptureGatesBeforeRepair()
    {
        var controller = new FakeVisibility { Present = false };
        var worker = new VirtualEndpointVisibility(controller, readOnly: false, preview: false, mock: false);
        var confirmation = new StreamEndpointConfirmation();
        var state = PlaybackState.Starter(12);
        int[] active = Enumerable.Range(0, 12).ToArray();
        var first = confirmation.Begin(visible: true);
        var missing = await worker.SynchronizeAsync("fixture", state, active, false, true, true, background: true);
        Assert.False(missing.StreamMixResolved);
        Assert.True(confirmation.Complete(first, missing, 2000, out bool failed));
        Assert.True(failed);
        Assert.Equal("StreamMixEndpointUnavailable", confirmation.Warning);
        Assert.False(confirmation.Ready);
        Assert.False(confirmation.IsDue(2999));

        controller.Present = true;
        Assert.True(confirmation.IsDue(3000));
        var second = confirmation.Begin(visible: true);
        var confirmed = await worker.SynchronizeAsync("fixture", state, active, false, true, true, background: true);
        Assert.True(confirmation.Complete(second, confirmed, 3001, out failed));
        Assert.False(failed);
        Assert.Null(confirmation.Warning);
        Assert.True(confirmation.Ready);
        Assert.False(confirmation.IsDue(13000));
        Assert.True(confirmation.IsDue(13001));

        controller.StreamState = EndpointState.Disabled;
        var observation = confirmation.Begin(visible: true);
        Assert.True(observation.ObserveOnly);
        var lost = await worker.SynchronizeAsync("fixture", state, active, false, true, true,
            background: true, observeStream: observation.ObserveOnly);
        Assert.Empty(controller.Writes);
        Assert.True(confirmation.Complete(observation, lost, 13002, out failed));
        Assert.False(confirmation.Ready);
        Assert.True(failed);

        var repair = confirmation.Begin(visible: true);
        Assert.False(repair.ObserveOnly);
        controller.KeepReportedState = true;
        var unconfirmed = await worker.SynchronizeAsync("fixture", state, active, false, true, true, background: true);
        Assert.Equal((EndpointKey.StreamMix, true), Assert.Single(controller.Writes));
        Assert.False(unconfirmed.StreamMixResolved);
        Assert.True(confirmation.Complete(repair, unconfirmed, 15000, out failed));
        Assert.False(confirmation.Ready);
        Assert.False(failed); // One diagnostic per uninterrupted failure.
    }

    [Fact]
    public async Task MissingWhileOffIsSilentAndActiveThatCannotBeHiddenStillWarns()
    {
        var controller = new FakeVisibility { Present = false, Reject = true };
        var worker = new VirtualEndpointVisibility(controller, readOnly: false, preview: false, mock: false);
        var confirmation = new StreamEndpointConfirmation();
        var state = PlaybackState.Starter(12);
        int[] active = Enumerable.Range(0, 12).ToArray();
        var hiding = confirmation.Begin(visible: false);
        var absent = await worker.SynchronizeAsync("fixture", state, active, false, false, true, background: true);
        Assert.True(confirmation.Complete(hiding, absent, 10, out bool log));
        Assert.False(log);
        Assert.Null(confirmation.Warning);

        controller.Present = true;
        var later = confirmation.Begin(visible: false);
        var stuck = await worker.SynchronizeAsync("fixture", state, active, false, false, true, background: true);
        Assert.True(confirmation.Complete(later, stuck, 12000, out log));
        Assert.True(log);
        Assert.Equal("StreamMixHideFailed", confirmation.Warning);
        Assert.False(confirmation.Ready);
        Assert.Equal(unchecked((int)0x80070005), stuck.VisibilityHResult);
    }

    [Fact]
    public void RapidToggleOrDisconnectDiscardsStaleConfirmationsAndWarnings()
    {
        var confirmation = new StreamEndpointConfirmation();
        var olderEnable = confirmation.Begin(visible: true);
        confirmation.Reset();
        var newerDisable = confirmation.Begin(visible: false);
        Assert.False(confirmation.Complete(olderEnable, new([], true), 1, out _));
        Assert.False(confirmation.Ready);
        Assert.True(confirmation.Pending);

        confirmation.Reset(); // Session disconnects before the old hide finishes.
        Assert.False(confirmation.Complete(newerDisable, new([], false, ActiveStreamObserved: true), 2, out _));
        Assert.Null(confirmation.Warning);
        var reconnect = confirmation.Begin(visible: true);
        Assert.True(confirmation.Complete(reconnect, new([], true), 3, out _));
        Assert.True(confirmation.Ready);
        Assert.Null(confirmation.Warning);
    }

    [Fact]
    public async Task StreamToggleCarriesLateOrdinaryCaptureAndItsRenameCandidateForward()
    {
        var snapshotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new FakeVisibility { OrdinaryCapturePresent = false, StreamState = EndpointState.Disabled };
        controller.AfterSnapshot = () =>
        {
            snapshotTaken.TrySetResult();
            continueRead.Task.GetAwaiter().GetResult();
        };
        var worker = new VirtualEndpointVisibility(controller, readOnly: false, preview: false, mock: false);
        var initial = PlaybackState.Starter(12);
        var playback = initial.WithChannel(0, initial.Channels[0] with { LoopbackEnabled = true });
        int[] active = Enumerable.Range(0, 12).ToArray();
        var reconnect = worker.SynchronizeAsync("fixture", playback, active, true, true, true);
        await snapshotTaken.Task.WaitAsync(TimeSpan.FromSeconds(5));

        controller.OrdinaryCapturePresent = true;
        _ = worker.StopAsync(reconcileAll: false);
        var toggle = worker.SynchronizeAsync("fixture", playback, active, false, false, true, background: true);
        continueRead.SetResult();
        Assert.Empty((await reconnect).EnabledCaptures);
        var replacement = await toggle;
        Assert.True(replacement.StreamMixResolved);
        Assert.Equal(EndpointKey.VirtualCapture(0), Assert.Single(replacement.EnabledCaptures));
        Assert.Equal((EndpointKey.VirtualCapture(0), true), Assert.Single(controller.Writes));
    }

    [Fact]
    public void OnlyConfirmedPendingReceiptsEnableASoftwareRetry()
    {
        var directory = Directory.CreateTempSubdirectory("ToppingPendingReceipt-");
        try
        {
            string payload = Path.Combine(directory.FullName, "active.json");
            const string instance = "fixture";
            const string computer = "testhost";
            File.WriteAllText(payload, """{"instanceId":"fixture","computer":"testhost","registryRequested":true}""");
            Assert.True(VirtualPairDeployment.MatchesReceipt(directory.FullName, instance, computer));
            Assert.False(VirtualPairDeployment.MatchesReceipt(directory.FullName, instance, computer, requirePendingRestart: true));
            File.WriteAllText(payload, """{"instanceId":"fixture","computer":"testhost","registryRequested":true,"restartPending":false}""");
            Assert.False(VirtualPairDeployment.MatchesReceipt(directory.FullName, instance, computer, requirePendingRestart: true));
            File.WriteAllText(payload, """{"instanceId":"fixture","computer":"testhost","registryRequested":true,"restartPending":true}""");
            Assert.True(VirtualPairDeployment.MatchesReceipt(directory.FullName, instance, computer, requirePendingRestart: true));
            Assert.False(VirtualPairDeployment.MatchesReceipt(directory.FullName, "other", computer, requirePendingRestart: true));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("StreamMixUpgradeFailed", null, true)]
    [InlineData("StreamMixRestartBlocked", null, true)]
    [InlineData("StatusWithDetail", "StreamMixUpgradeFailed", true)]
    [InlineData("StatusWithDetail", "EndpointReadFailed", false)]
    [InlineData("ConfigSaveFailed", null, false)]
    public void RecoveryClassifiesOnlyRelatedStandaloneAndWrappedNotices(string key, string? detail, bool clears)
    {
        Assert.Equal(clears, MainWindow.IsStreamPoolNotice(key, detail));
    }

    [Theory]
    [InlineData(false, "Unknown", "None")]
    [InlineData(false, "Legacy", "Expand")]
    [InlineData(false, "RestartPending", "RetryRestart")]
    [InlineData(false, "WindowsReady", "None")]
    [InlineData(false, "AwaitingPins", "None")]
    [InlineData(true, "RestartPending", "None")]
    [InlineData(true, "Legacy", "None")]
    public void HealthyOrStillEnumeratingPoolsDoNotOfferAnotherRestart(bool dspReady, string pool, string action)
    {
        Assert.Equal(action, VirtualResizeLifecycle.PoolAction(dspReady, Enum.Parse<StreamPoolProvisioning>(pool)).ToString());
    }

    [Theory]
    [InlineData("Applied", 0, "Applied", null)]
    [InlineData("Applied\r\n", 0, "Applied", null)]
    [InlineData("RestartRequired", 0, "RestartRequired", null)]
    [InlineData("RestartRequired|AudioHost.exe\r\n", 0, "RestartRequired", "AudioHost.exe")]
    [InlineData("RestartRequired|C:\\Apps\\AudioHost.exe", 0, "Failed", null)]
    [InlineData("RestartRequired|AudioHost.exe\r\nother.exe", 0, "Failed", null)]
    [InlineData("RestartRequired|AudioHost.exe\n\n", 0, "Failed", null)]
    [InlineData("Applied|AudioHost.exe", 0, "Failed", null)]
    [InlineData("Applied", 1, "Failed", null)]
    [InlineData("2", 0, "Failed", null)]
    public void ParsesOnlyTheSanitizedRestartContract(string stdout, int code, string outcome, string? blocker)
    {
        var status = VirtualPairDeployment.ParseOutput(stdout, "", code);
        Assert.Equal(outcome, status.Outcome.ToString());
        Assert.Equal(blocker, status.Blocker);
    }

    [Theory]
    [InlineData("RestartRequired")]
    [InlineData("Cancelled")]
    public async Task LifecycleDoesNotIssueAnotherRequestOnVetoOrCancellation(string name)
    {
        int requests = 0, resumes = 0;
        var outcome = Enum.Parse<VirtualPairOutcome>(name);
        var result = await VirtualResizeLifecycle.RunAsync(() => Task.CompletedTask,
            () => { requests++; return Task.FromResult(new VirtualPairStatus(outcome)); },
            () => throw new InvalidOperationException("Only Applied should start the immediate DSP probe."),
            () => resumes++);
        Assert.Equal(1, requests);
        Assert.Equal(1, resumes);
        Assert.Equal(outcome, result.Status.Outcome);
        Assert.False(result.Reconnected);
    }

    private static void VerifyEndpointNotice(MainWindow window, FrameworkElement pane, TextBlock status, GainSlider streamMaster, string language)
    {
        var busGrid = (Grid)window.FindName("BusGrid");
        var master = Descendants(busGrid).OfType<GainSlider>().First();
        var meter = Descendants(busGrid).OfType<LedMeter>().First();
        var streamMeter = Descendants(pane).OfType<LedMeter>().First();
        var root = window.PreviewContent;
        void AssertAlignment()
        {
            Assert.Equal(master.TranslatePoint(new Point(), root).Y, streamMaster.TranslatePoint(new Point(), root).Y, 1);
            Assert.Equal(meter.TranslatePoint(new Point(), root).Y, streamMeter.TranslatePoint(new Point(), root).Y, 1);
        }

        AssertAlignment();
        var endpoint = new StreamEndpointConfirmation();
        var pending = endpoint.Begin(visible: true);
        MainWindow.RenderStreamEndpointStatus(status, endpoint, verifyEndpoint: true);
        Layout(window, 1080, 640);
        Assert.Equal(Visibility.Visible, status.Visibility);
        Assert.Equal(language == "ko" ? "Windows 녹음 장치 확인 중…" : "Checking Windows recording endpoint…", status.Text);
        AssertAlignment();

        Assert.True(endpoint.Complete(pending, new([], false), 0, out _));
        MainWindow.RenderStreamEndpointStatus(status, endpoint, verifyEndpoint: true);
        Layout(window, 1080, 640);
        Assert.Equal(Visibility.Visible, status.Visibility);
        Assert.Equal(language == "ko" ? "녹음 장치를 사용할 수 없음" : "Recording endpoint unavailable", status.Text);
        Assert.Equal(L10n.Text("StreamMixEndpointUnavailable"), status.ToolTip);
        AssertAlignment();

        var retry = endpoint.Begin(visible: true);
        Assert.True(endpoint.Complete(retry, new([], true), 1000, out _));
        MainWindow.RenderStreamEndpointStatus(status, endpoint, verifyEndpoint: true);
        Layout(window, 1080, 640);
        Assert.Equal(Visibility.Collapsed, status.Visibility);
        Assert.Empty(status.Text);
        Assert.Null(status.ToolTip);
        AssertAlignment();
        Layout(window, 1320, 800);
        AssertAlignment();
        Layout(window, 1080, 640);
    }

    private static MenuItem SettingsToggle(MainWindow window, string label) =>
        Assert.Single(window.QaSettingsMenu().Items.OfType<MenuItem>(), item => Equals(item.Header, label));

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void Layout(MainWindow window, int width, int height)
    {
        var root = window.PreviewContent;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject visual)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
        {
            var child = VisualTreeHelper.GetChild(visual, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class FakeVisibility : IEndpointVisibilityController
    {
        public EndpointState StreamState { get; set; } = EndpointState.Active;
        public bool KeepReportedState { get; set; }
        public bool OrdinaryCapturePresent { get; set; } = true;
        private EndpointState ordinaryCaptureState = EndpointState.Disabled;
        public Action? AfterSnapshot { get; set; }
        public List<(EndpointKey Key, bool Visible)> Writes { get; } = [];
        public bool Reject { get; set; }
        public int FailuresRemaining { get; set; }
        public Action? BeforeWrite { get; set; }
        public bool Present { get; set; } = true;

        public IReadOnlyList<VirtualEndpointState> ReadVirtualEndpoints(string deviceInstance)
        {
            Assert.Equal("fixture", deviceInstance);
            var ordinary = Enumerable.Range(0, 12).SelectMany(i => new[]
            {
                new VirtualEndpointState(Fixture(EndpointKey.VirtualPlayback(i), i), EndpointState.Active),
                new VirtualEndpointState(Fixture(EndpointKey.VirtualCapture(i), i), i == 0 ? ordinaryCaptureState : EndpointState.Disabled)
            }).Where(entry => OrdinaryCapturePresent || entry.Endpoint.Key != EndpointKey.VirtualCapture(0));
            var snapshot = (Present ? ordinary.Append(new(Fixture(EndpointKey.StreamMix, 12), StreamState)) : ordinary).ToArray();
            var after = AfterSnapshot;
            AfterSnapshot = null;
            after?.Invoke();
            return snapshot;
        }

        public int SetVisibility(AudioEndpoint endpoint, bool visible)
        {
            if (endpoint.Key == EndpointKey.VirtualCapture(0))
            {
                ordinaryCaptureState = visible ? EndpointState.Active : EndpointState.Disabled;
                Writes.Add((EndpointKey.VirtualCapture(0), visible));
                return 0;
            }
            Assert.Equal(EndpointKey.StreamMix, endpoint.Key);
            Writes.Add((endpoint.Key!.Value, visible));
            BeforeWrite?.Invoke();
            if (Reject) return unchecked((int)0x80070005);
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                return unchecked((int)0x80070490);
            }
            if (!KeepReportedState) StreamState = visible ? EndpointState.Active : EndpointState.Disabled;
            return 0;
        }

        private static AudioEndpoint Fixture(EndpointKey key, int slot)
        {
            bool render = key.Flow == AudioFlow.Render;
            string id = $"{{0.0.{(render ? 0 : 1)}.00000000}}.{{11111111-1111-1111-1111-{key.Profile:000000000000}}}";
            string direction = render ? "out" : "in";
            string pin = $@"{{2}}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#fixture#{{6994ad04-93ef-11d0-a3cc-00a0c9223196}}\pcm_{direction}_01_v_{slot * 2:00}_{key.ProfileKey}_48000";
            return new(id, key.DefaultName, null, null, null, @"{2}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\fixture", pin);
        }
    }
}
